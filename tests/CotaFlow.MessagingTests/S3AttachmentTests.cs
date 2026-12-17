using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Amazon.S3.Model;
using CotaFlow.Api;
using CotaFlow.Application;
using CotaFlow.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace CotaFlow.MessagingTests;

public sealed class S3AttachmentTests
{
    private static readonly byte[] Pdf = "%PDF-1.4\nSynthetic attachment fixture\n%%EOF\n"u8.ToArray();

    [Fact]
    public async Task Upload_is_private_recoverable_and_audited_with_role_checks()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(80));
        var ct = timeout.Token;
        var local = Environment.GetEnvironmentVariable("COTAFLOW_LOCALSTACK_URL");
        Assert.True(local is not null &&
            AwsProposalMessagingSettings.TryLocalEndpoint(local, out var endpoint) && endpoint.IsLoopback);
        var db = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("COTAFLOW_TEST_DATABASE_URL"));
        Assert.Equal("127.0.0.1", db.Host);
        Assert.Equal("cotaflow_test_messaging", db.Database);
        await using var source = NpgsqlDataSource.Create(db.ConnectionString);
        var proposal = await SeedProposalAsync(source, ct);
        var other = await SeedProposalAsync(source, ct);
        var settings = new S3AttachmentSettings { Bucket = $"cotaflow-attachments-{Guid.NewGuid():N}", ServiceUrl = local };
        using var s3 = settings.CreateClient();
        await s3.PutBucketAsync(new PutBucketRequest { BucketName = settings.Bucket }, ct);

        using var root = new WebApplicationFactory<Program>();
        var passwords = new[] { "operator", "reviewer", "auditor" }
            .ToDictionary(role => role, _ => Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)));
        using var api = root.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Storage:Provider", "postgres");
            builder.UseSetting("ConnectionStrings:CotaFlow", db.ConnectionString);
            builder.UseSetting("Outbox:Enabled", "false");
            builder.UseSetting("Attachments:Enabled", "true");
            builder.UseSetting("Attachments:S3:Bucket", settings.Bucket);
            builder.UseSetting("Attachments:S3:ServiceUrl", settings.ServiceUrl);
            builder.ConfigureServices(services => services.PostConfigure<AuthSettings>(auth =>
            {
                auth.SigningKeyBase64 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
                var hasher = AuthSettings.CreatePasswordHasher();
                auth.OperatorPasswordHash = hasher.HashPassword("operator", passwords["operator"]);
                auth.ReviewerPasswordHash = hasher.HashPassword("reviewer", passwords["reviewer"]);
                auth.AuditorPasswordHash = hasher.HashPassword("auditor", passwords["auditor"]);
            }));
        });
        using var anonymous = api.CreateClient();
        using var operatorClient = api.CreateClient();
        using var reviewer = api.CreateClient();
        using var auditor = api.CreateClient();
        await LoginAsync(operatorClient, "operator", passwords["operator"], ct);
        await LoginAsync(reviewer, "reviewer", passwords["reviewer"], ct);
        await LoginAsync(auditor, "auditor", passwords["auditor"], ct);
        var path = $"/api/v1/proposals/{proposal}/attachments";
        var key = Guid.NewGuid();
        using var unauthenticated = await UploadAsync(anonymous, path, key, Pdf, ct);
        using var forbiddenUpload = await UploadAsync(reviewer, path, key, Pdf, ct);
        using var forbiddenAuditor = await UploadAsync(auditor, path, key, Pdf, ct);
        using var invalid = await UploadAsync(operatorClient, path, key, "invalid"u8.ToArray(), ct);
        using var oversized = await UploadAsync(operatorClient, path, key, new byte[ProposalAttachmentService.MaxBytes + 1], ct);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenUpload.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenAuditor.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, oversized.StatusCode);

        await ExecuteAsync(source, """
            ALTER TABLE cotaflow.proposal_attachment_audit ADD CONSTRAINT reject_lab_upload
                CHECK (action <> 'Uploaded') NOT VALID
            """, ct);
        try
        {
            using var interrupted = await UploadAsync(operatorClient, path, key, Pdf, ct);
            Assert.Equal(HttpStatusCode.InternalServerError, interrupted.StatusCode);
            Assert.Empty((await auditor.GetFromJsonAsync<AttachmentMetadata[]>(path, ct))!);
            Assert.Empty((await auditor.GetFromJsonAsync<AttachmentAudit[]>(path + "/audit", ct))!);
            Assert.Single((await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = settings.Bucket }, ct)).S3Objects);
        }
        finally
        {
            await ExecuteAsync(source, "ALTER TABLE cotaflow.proposal_attachment_audit DROP CONSTRAINT reject_lab_upload", ct);
        }

        var uploads = await Task.WhenAll(UploadAsync(operatorClient, path, key, Pdf, ct),
            UploadAsync(operatorClient, path, key, Pdf, ct));
        using var first = uploads[0];
        using var second = uploads[1];
        Assert.All(uploads, upload => Assert.Equal(HttpStatusCode.Created, upload.StatusCode));
        Assert.Single(uploads, upload => upload.Headers.Contains("Idempotency-Replayed"));
        var attachment = Assert.IsType<AttachmentMetadata>(await first.Content.ReadFromJsonAsync<AttachmentMetadata>(ct));
        Assert.Equal(attachment, await second.Content.ReadFromJsonAsync<AttachmentMetadata>(ct));
        Assert.Equal(attachment, Assert.Single((await auditor.GetFromJsonAsync<AttachmentMetadata[]>(path, ct))!));
        Assert.Single((await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = settings.Bucket }, ct)).S3Objects);
        using var conflict = await UploadAsync(operatorClient, path, key, "%PDF-other"u8.ToArray(), ct);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);

        var contentPath = $"{path}/{attachment.Id}/content";
        using var anonymousDownload = await anonymous.GetAsync(contentPath, ct);
        using var forbiddenDownload = await auditor.GetAsync(contentPath, ct);
        using var wrongProposal = await reviewer.GetAsync($"/api/v1/proposals/{other}/attachments/{attachment.Id}/content", ct);
        using var forbiddenAudit = await reviewer.GetAsync(path + "/audit", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousDownload.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenDownload.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, wrongProposal.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenAudit.StatusCode);
        using var download = await reviewer.GetAsync(contentPath, ct);
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal(Pdf, await download.Content.ReadAsByteArrayAsync(ct));
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition?.DispositionType);
        Assert.True(download.Headers.CacheControl?.NoStore);
        var objectKey = $"proposals/{proposal:N}/{attachment.Id:N}.pdf";
        var acl = await s3.GetObjectAclAsync(new GetObjectAclRequest { BucketName = settings.Bucket, Key = objectKey }, ct);
        Assert.NotEmpty(acl.Grants);
        Assert.DoesNotContain(acl.Grants, grant => !string.IsNullOrEmpty(grant.Grantee.URI));
        using var corrupt = new MemoryStream(new byte[Pdf.Length]);
        await s3.PutObjectAsync(new PutObjectRequest
        { BucketName = settings.Bucket, Key = objectKey, InputStream = corrupt }, ct);
        using var integrityFailure = await reviewer.GetAsync(contentPath, ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, integrityFailure.StatusCode);
        var audit = (await auditor.GetFromJsonAsync<AttachmentAudit[]>(path + "/audit", ct))!;
        Assert.Collection(audit,
            e => Assert.Equal(("Uploaded", "operator", "Operator"), (e.Action, e.ActorSubject, e.ActorRole)),
            e => Assert.Equal(("Downloaded", "reviewer", "Reviewer"), (e.Action, e.ActorSubject, e.ActorRole)));
    }

    private static async Task<Guid> SeedProposalAsync(NpgsqlDataSource source, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        await using var command = source.CreateCommand("""
            INSERT INTO cotaflow.proposals (id, group_code, applicant_code, status, created_at, updated_at, version)
            VALUES (@id, 'GRP-LAB', 'CAND-ATTACHMENT', 'Draft', now(), now(), 1)
            """);
        command.Parameters.AddWithValue("id", id);
        await command.ExecuteNonQueryAsync(ct);
        return id;
    }

    private static async Task ExecuteAsync(NpgsqlDataSource source, string sql, CancellationToken ct)
    {
        await using var command = source.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task LoginAsync(HttpClient client, string username, string password, CancellationToken ct)
    {
        using var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { username, password }, ct);
        response.EnsureSuccessStatusCode();
        var token = await response.Content.ReadFromJsonAsync<LoginToken>(ct);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token!.AccessToken);
    }

    private static async Task<HttpResponseMessage> UploadAsync(HttpClient client, string path, Guid key,
        byte[] bytes, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path + "?fileName=relatorio.pdf");
        request.Headers.Add("Idempotency-Key", key.ToString());
        request.Content = new ByteArrayContent(bytes);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        return await client.SendAsync(request, ct);
    }

    private sealed record LoginToken(string AccessToken);
}
