using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using CotaFlow.Api;
using CotaFlow.Application;
using CotaFlow.Observability;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using StackExchange.Redis;
using Xunit;

namespace CotaFlow.CacheTests;

public sealed class ProposalCacheTests
{
    [Fact]
    public async Task Redis_is_shared_and_invalidates_committed_changes_even_when_temporarily_unavailable()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct = deadline.Token;
        var redisEndpoint = Environment.GetEnvironmentVariable("COTAFLOW_TEST_REDIS");
        Assert.Matches(@"\A127\.0\.0\.1:\d+\z", redisEndpoint ?? "");
        var db = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("COTAFLOW_TEST_DATABASE_URL"));
        Assert.Equal("cotaflow_test_cache", db.Database);
        Assert.Equal("127.0.0.1", db.Host);
        await using var source = NpgsqlDataSource.Create(db.ConnectionString);
        var labOptions = ConfigurationOptions.Parse(redisEndpoint!);
        labOptions.AllowAdmin = true; // CLIENT PAUSE is restricted to the disposable Redis in this test.
        using var redis = await ConnectionMultiplexer.ConnectAsync(labOptions);
        var events = new ConcurrentQueue<(string Operation, string State)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, observe) =>
        {
            if (instrument.Meter.Name == AppTelemetry.Name && instrument.Name == "cotaflow.proposal.cache.reads")
                observe.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            string operation = "", state = "";
            foreach (var tag in tags)
            {
                if (tag.Key == "operation") operation = (string)tag.Value!;
                if (tag.Key == "outcome") state = (string)tag.Value!;
            }
            events.Enqueue((operation, state));
        });
        listener.Start();

        using var writerApp = new CacheApi(db.ConnectionString, redisEndpoint!);
        using var readerApp = new CacheApi(db.ConnectionString, redisEndpoint!);
        using var offlineApp = new CacheApi(db.ConnectionString, "127.0.0.1:1");
        using var writer = writerApp.CreateClient();
        using var reader = readerApp.CreateClient();
        using var offline = offlineApp.CreateClient();
        using var reviewer = writerApp.CreateClient();
        using var anonymous = readerApp.CreateClient();
        await SignInAsync(writer, "operator", writerApp.Password, ct);
        await SignInAsync(reviewer, "reviewer", writerApp.Password, ct);
        await SignInAsync(reader, "auditor", readerApp.Password, ct);
        await SignInAsync(offline, "auditor", offlineApp.Password, ct);

        const string collection = "/api/v1/proposals";
        const string drafts = collection + "?status=Draft&page=1&size=1";
        const string secondDraftPage = collection + "?status=Draft&page=2&size=1";
        const string approved = collection + "?status=Approved&page=1&size=1";
        Assert.Equal(0, (await GetJsonAsync(reader, drafts, ct)).GetProperty("total").GetInt32());
        var createKey = Guid.NewGuid();
        var first = await CreateAsync(writer, createKey, "CAND1", ct);
        var path = $"{collection}/{first}";
        Assert.Equal("Draft", await StateAsync(writer, path, ct));
        Assert.Equal(1, (await GetJsonAsync(writer, drafts, ct)).GetProperty("total").GetInt32());
        events.Clear();
        Assert.Equal("Draft", await StateAsync(reader, path, ct));
        Assert.Equal(1, (await GetJsonAsync(reader, drafts, ct)).GetProperty("total").GetInt32());
        Assert.Contains(("detail", "hit"), events);
        Assert.Contains(("list", "hit"), events);
        using var unauthenticated = await anonymous.GetAsync(path, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);

        var warm = await RevisionAsync(source, ct);
        var idKey = $"cotaflow:proposals:v1:{warm.Namespace:N}:{warm.Revision}:detail:{first:N}";
        var ttl = await redis.GetDatabase().KeyTimeToLiveAsync(idKey);
        Assert.True(ttl > TimeSpan.Zero && ttl <= TimeSpan.FromSeconds(60));
        await redis.GetDatabase().StringSetAsync(idKey, "invalid-json", TimeSpan.FromSeconds(60));
        Assert.Equal("Draft", await StateAsync(reader, path, ct));
        Assert.Contains(("detail", "invalid"), events);
        Assert.Equal(first, await CreateAsync(writer, createKey, "CAND1", ct));
        Assert.Equal(warm, await RevisionAsync(source, ct));
        await using (var sql = await source.OpenConnectionAsync(ct))
        {
            await using var transaction = await sql.BeginTransactionAsync(ct);
            await using var update = new NpgsqlCommand("UPDATE cotaflow.proposals SET updated_at = updated_at", sql, transaction);
            await update.ExecuteNonQueryAsync(ct);
            await transaction.RollbackAsync(ct);
        }
        Assert.Equal(warm, await RevisionAsync(source, ct));

        var second = await CreateAsync(writer, Guid.NewGuid(), "CAND2", ct);
        Assert.Equal(2, (await GetJsonAsync(reader, drafts, ct)).GetProperty("total").GetInt32());
        var secondPage = await GetJsonAsync(reader, secondDraftPage, ct);
        Assert.Equal(first, secondPage.GetProperty("items")[0].GetProperty("id").GetGuid());
        Assert.Equal(0, (await GetJsonAsync(reader, approved, ct)).GetProperty("total").GetInt32());
        Assert.Equal("Draft", await StateAsync(reader, path, ct));

        // Keep Redis keys in memory but delay commands long enough to exercise the API's timeout path.
        await redis.GetDatabase().ExecuteAsync("CLIENT", "PAUSE", "2500", "ALL");
        events.Clear();
        Assert.Equal("Draft", await StateAsync(reader, path, ct));
        Assert.Contains(("detail", "unavailable"), events);
        await TransitionAsync(writer, path + "/submit", null, ct);
        await TransitionAsync(reviewer, path + "/approve", null, ct);
        Assert.Equal("Approved", await StateAsync(offline, path, ct));
        await Task.Delay(TimeSpan.FromSeconds(3), ct);
        Assert.True(await redis.GetDatabase().KeyExistsAsync(idKey));
        Assert.Equal("Approved", await StateAsync(reader, path, ct));
        Assert.Equal(1, (await GetJsonAsync(reader, approved, ct)).GetProperty("total").GetInt32());
        Assert.Empty((await GetJsonAsync(reader, secondDraftPage, ct)).GetProperty("items").EnumerateArray());

        var secondPath = $"{collection}/{second}";
        Assert.Equal("Draft", await StateAsync(reader, secondPath, ct));
        await TransitionAsync(writer, secondPath + "/submit", null, ct);
        Assert.Equal("Submitted", await StateAsync(reader, secondPath, ct));
        await TransitionAsync(reviewer, secondPath + "/reject", JsonContent.Create(new { reason = "Pendência fictícia" }), ct);
        Assert.Equal("Rejected", await StateAsync(reader, secondPath, ct));
        Assert.Equal(3, (await GetJsonAsync(reader, secondPath + "/audit", ct)).GetArrayLength());
    }

    private static async Task<(Guid Namespace, long Revision)> RevisionAsync(NpgsqlDataSource source, CancellationToken ct)
    {
        await using var query = source.CreateCommand("SELECT namespace_id, revision FROM cotaflow.proposal_cache_revision WHERE singleton");
        await using var reader = await query.ExecuteReaderAsync(ct);
        Assert.True(await reader.ReadAsync(ct));
        return (reader.GetGuid(0), reader.GetInt64(1));
    }

    private static async Task SignInAsync(HttpClient client, string username, string password, CancellationToken ct)
    {
        using var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { username, password }, ct);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.GetProperty("accessToken").GetString());
    }

    private static async Task<Guid> CreateAsync(HttpClient client, Guid key, string applicant, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/proposals")
        { Content = JsonContent.Create(new { groupCode = "G1", applicantCode = applicant }) };
        request.Headers.Add("Idempotency-Key", key.ToString());
        using var response = await client.SendAsync(request, ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetGuid();
    }

    private static async Task TransitionAsync(HttpClient client, string path, HttpContent? content, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var response = await client.SendAsync(request, ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<JsonElement> GetJsonAsync(HttpClient client, string path, CancellationToken ct) =>
        await client.GetFromJsonAsync<JsonElement>(path, ct);

    private static async Task<string?> StateAsync(HttpClient client, string path, CancellationToken ct) =>
        (await GetJsonAsync(client, path, ct)).GetProperty("status").GetString();

    private sealed class CacheApi(string connectionString, string redisEndpoint) : WebApplicationFactory<Program>
    {
        public string Password { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Storage:Provider", "postgres");
            builder.UseSetting("ConnectionStrings:CotaFlow", connectionString);
            builder.UseSetting("ProposalCache:Enabled", "true");
            builder.UseSetting("ConnectionStrings:ProposalRedis", redisEndpoint);
            builder.UseSetting("Outbox:Enabled", "false");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IGroupCatalog>();
                services.AddSingleton<IGroupCatalog, OpenCatalog>();
                services.PostConfigure<AuthSettings>(auth =>
                {
                    auth.SigningKeyBase64 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
                    var hasher = AuthSettings.CreatePasswordHasher();
                    auth.OperatorPasswordHash = hasher.HashPassword("operator", Password);
                    auth.ReviewerPasswordHash = hasher.HashPassword("reviewer", Password);
                    auth.AuditorPasswordHash = hasher.HashPassword("auditor", Password);
                });
            });
        }
    }

    private sealed class OpenCatalog : IGroupCatalog
    {
        public Task<GroupCatalogEntry?> FindAsync(string code, CancellationToken ct) =>
            Task.FromResult<GroupCatalogEntry?>(new(code, true));
    }
}
