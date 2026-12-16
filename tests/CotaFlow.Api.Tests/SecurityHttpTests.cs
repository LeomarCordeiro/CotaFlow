using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using CotaFlow.Api;
using CotaFlow.Application;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace CotaFlow.Api.Tests;

public sealed class SecurityHttpTests
{
    private sealed class OpenCatalog : IGroupCatalog
    {
        public Task<GroupCatalogEntry?> FindAsync(string code, CancellationToken ct) =>
            Task.FromResult<GroupCatalogEntry?>(new GroupCatalogEntry(code, true));
    }

    private static void SetKey(HttpClient client, Guid key)
    {
        client.DefaultRequestHeaders.Remove("Idempotency-Key");
        client.DefaultRequestHeaders.Add("Idempotency-Key", key.ToString("D"));
    }
    private sealed class LabFactory : WebApplicationFactory<Program>
    {
        public string Password { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
        public byte[] SigningKey { get; } = RandomNumberGenerator.GetBytes(32);
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Storage:Provider", "memory");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IGroupCatalog>();
                services.AddSingleton<IGroupCatalog>(new OpenCatalog());
                // PostConfigure runs after configuration binding, before validation on start.
                services.PostConfigure<AuthSettings>(settings =>
                {
                    settings.SigningKeyBase64 = Convert.ToBase64String(SigningKey);
                    var hasher = AuthSettings.CreatePasswordHasher();
                    settings.OperatorPasswordHash = hasher.HashPassword("operator", Password);
                    settings.ReviewerPasswordHash = hasher.HashPassword("reviewer", Password);
                    settings.AuditorPasswordHash = hasher.HashPassword("auditor", Password);
                    settings.Issuer = "CotaFlow.Lab";
                    settings.Audience = "CotaFlow.Api";
                    settings.TokenMinutes = 15;
                });
            });
        }
    }

    [Fact]
    public async Task Jwt_roles_and_audit_are_enforced_over_http()
    {
        using var factory = new LabFactory();
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/proposals")).StatusCode);
        var bad = await client.PostAsJsonAsync("/api/v1/auth/login", new { username = "operator", password = "wrong" });
        Assert.Equal(HttpStatusCode.Unauthorized, bad.StatusCode);

        var op = await Login(client, "operator", factory.Password);
        var reviewer = await Login(client, "reviewer", factory.Password);
        var auditor = await Login(client, "auditor", factory.Password);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", op);
        var payload = new { groupCode = "G-TEST", applicantCode = "CAND-TEST" };
        var missingKey = await client.PostAsJsonAsync("/api/v1/proposals", payload);
        Assert.Equal(HttpStatusCode.BadRequest, missingKey.StatusCode);
        var traceId = Assert.Single(missingKey.Headers.GetValues("X-Trace-Id"));
        var problem = await missingKey.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(traceId, problem.GetProperty("traceId").GetString());
        var createKey = Guid.NewGuid();
        SetKey(client, createKey);
        var create = await client.PostAsJsonAsync("/api/v1/proposals",
            new { groupCode = "G-TEST", applicantCode = "CAND-TEST" });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var proposal = await create.Content.ReadFromJsonAsync<JsonElement>();
        var id = proposal.GetProperty("id").GetGuid();
        var route = $"/api/v1/proposals/{id}";
        var replay = await client.PostAsJsonAsync("/api/v1/proposals", payload);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues("Idempotency-Replayed")));
        Assert.Equal(id, (await replay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/api/v1/proposals",
            new { groupCode = "G-TEST", applicantCode = "OTHER" })).StatusCode);
        SetKey(client, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync(route + "/approve", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync(route + "/submit", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(route + "/audit")).StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", reviewer);
        SetKey(client, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync(route + "/approve", null)).StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auditor);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync(route + "/approve", null)).StatusCode);
        var audit = await client.GetFromJsonAsync<JsonElement[]>(route + "/audit");
        Assert.NotNull(audit);
        Assert.Collection(audit,
            x => Assert.Equal("operator", x.GetProperty("actorSubject").GetString()),
            x => Assert.Equal("Submitted", x.GetProperty("action").GetString()),
            x => Assert.Equal("reviewer", x.GetProperty("actorSubject").GetString()));
    }

    [Fact]
    public async Task Expired_wrong_signature_wrong_audience_and_invalid_actor_tokens_are_rejected()
    {
        using var factory = new LabFactory();
        using var client = factory.CreateClient();
        var now = DateTime.UtcNow;
        string Token(byte[] key, string audience, string subject, string role, DateTime nbf, DateTime exp, string issuer = "CotaFlow.Lab")
        {
            return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
                issuer, audience,
                [new Claim(JwtRegisteredClaimNames.Sub, subject), new Claim("role", role)],
                nbf, exp, new SigningCredentials(new SymmetricSecurityKey(key), SecurityAlgorithms.HmacSha256)));
        }
        var invalid = new[]
        {
            Token(factory.SigningKey, "CotaFlow.Api", "operator", "Operator", now.AddHours(-1), now.AddMinutes(-5)),
            Token(RandomNumberGenerator.GetBytes(32), "CotaFlow.Api", "operator", "Operator", now, now.AddMinutes(5)),
            Token(factory.SigningKey, "wrong-audience", "operator", "Operator", now, now.AddMinutes(5)),
            Token(factory.SigningKey, "CotaFlow.Api", "operator", "Reviewer", now, now.AddMinutes(5)),
            Token(factory.SigningKey, "CotaFlow.Api", "operator", "Operator", now, now.AddMinutes(5), "wrong-issuer")
        };
        foreach (var token in invalid)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/proposals")).StatusCode);
        }
    }

    [Fact]
    public async Task Login_rate_limit_rejects_excess_attempts()
    {
        using var factory = new LabFactory();
        using var client = factory.CreateClient();
        for (var i = 0; i < 6; i++)
        {
            var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { username = "unknown", password = "wrong" });
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
        var blocked = await client.PostAsJsonAsync("/api/v1/auth/login", new { username = "operator", password = factory.Password });
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
    }

    private static async Task<string> Login(HttpClient client, string username, string password)
    {
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { username, password });
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("accessToken").GetString()!;
    }
}
