using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CotaFlow.Api;
using CotaFlow.Application;
using CotaFlow.Infrastructure;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace CotaFlow.Api.Tests;

public sealed class ProductionSecurityTests
{
    private const string Host = "api.cotaflow.example";
    private const string Issuer = "https://identity.cotaflow.example";
    private const string Audience = "cotaflow-api";
    private const string Scope = "proposals";

    [Theory]
    [InlineData("environment", "Development")]
    [InlineData("Security:Profile", "production-typo")]
    [InlineData("Storage:Provider", "memory")]
    [InlineData("ConnectionStrings:CotaFlow", "Host=localhost;SSL Mode=Require")]
    [InlineData("ConnectionStrings:CotaFlow", "SSL Mode=VerifyFull")]
    [InlineData("ConnectionStrings:CotaFlow", "Host=localhost;SSL Mode=VerifyFull;Include Error Detail=true")]
    [InlineData("Security:PublicHost", "*")]
    [InlineData("Security:TrustedProxy", "0.0.0.0")]
    [InlineData("ASPNETCORE_FORWARDEDHEADERS_ENABLED", "true")]
    [InlineData("Security:Oidc:Authority", "http://identity.cotaflow.example")]
    [InlineData("Security:Cors:AllowedOrigins:0", "http://app.cotaflow.example")]
    [InlineData("Security:Cors:AllowedOrigins:0", "https://app.cotaflow.example/")]
    [InlineData("Catalog:BaseUrl", "http://127.0.0.1:5081/")]
    [InlineData("ConnectionStrings:ProposalRedis", "localhost,ssl=false")]
    [InlineData("OTEL_EXPORTER_OTLP_ENDPOINT", "http://127.0.0.1:4317")]
    public void Unsafe_configuration_prevents_startup(string key, string value)
    {
        using var factory = new ProductionFactory(key, value);
        Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
    }

    [Fact]
    public async Task Tls_host_security_headers_and_login_are_enforced()
    {
        using var factory = new ProductionFactory();
        using var client = factory.CreateClient(new() { BaseAddress = new Uri($"https://{Host}") });
        using var plainRequest = new HttpRequestMessage(HttpMethod.Get, $"http://{Host}/health");
        plainRequest.Headers.Add("X-Forwarded-Proto", "https");
        using var plaintext = await client.SendAsync(plainRequest);
        Assert.Equal(HttpStatusCode.BadRequest, plaintext.StatusCode);
        Assert.False(plaintext.Headers.Contains("Strict-Transport-Security"));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("https://invalid.example/health")).StatusCode);

        using var healthy = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, healthy.StatusCode);
        Assert.Equal("{\"status\":\"ok\"}", await healthy.Content.ReadAsStringAsync());
        Assert.Equal("max-age=31536000", Assert.Single(healthy.Headers.GetValues("Strict-Transport-Security")));
        Assert.Equal("nosniff", Assert.Single(healthy.Headers.GetValues("X-Content-Type-Options")));
        Assert.True(healthy.Headers.CacheControl?.NoStore);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/api/v1/auth/login", null)).StatusCode);
    }

    [Theory]
    [InlineData("192.0.2.4", 200)]
    [InlineData("192.0.2.5", 400)]
    [InlineData("127.0.0.1", 400)]
    public async Task Only_the_configured_proxy_can_forward_https(string peerIp, int expectedStatus)
    {
        using var factory = new ProductionFactory("Security:TrustedProxy", "192.0.2.4");
        var response = await factory.Server.SendAsync(context =>
        {
            context.Connection.RemoteIpAddress = IPAddress.Parse(peerIp);
            context.Request.Scheme = "http";
            context.Request.Host = new(Host);
            context.Request.Path = "/health";
            context.Request.Headers["X-Forwarded-For"] = "198.51.100.17";
            context.Request.Headers["X-Forwarded-Proto"] = "https";
        });
        Assert.Equal(expectedStatus, response.Response.StatusCode);
    }

    [Theory]
    [InlineData("https://app.cotaflow.example", true)]
    [InlineData("https://app.cotaflow.example.other", false)]
    [InlineData("http://app.cotaflow.example", false)]
    public async Task Cors_allows_only_configured_https_origins(string origin, bool allowed)
    {
        using var factory = new ProductionFactory("Security:Cors:AllowedOrigins:0", "https://app.cotaflow.example");
        using var client = factory.CreateClient(new() { BaseAddress = new Uri($"https://{Host}") });
        using var request = new HttpRequestMessage(HttpMethod.Options, "/api/v1/proposals");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "GET");
        request.Headers.Add("Access-Control-Request-Headers", "authorization");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(allowed, response.Headers.TryGetValues("Access-Control-Allow-Origin", out var values));
        if (allowed) Assert.Equal(origin, Assert.Single(values!));
        Assert.False(response.Headers.Contains("Access-Control-Allow-Credentials"));
    }

    [Fact]
    public async Task Oidc_discovery_signature_scope_and_roles_are_checked()
    {
        using var factory = new ProductionFactory();
        using var client = factory.CreateClient(new() { BaseAddress = new Uri($"https://{Host}") });
        Assert.Equal(HttpStatusCode.Unauthorized, await ReadProposals(client, null));
        using var unknownKey = RSA.Create(2048);
        var invalid = new[]
        {
            factory.Token(issuer: "https://other.example"),
            factory.Token(audience: Audience + "/"),
            factory.Token(scope: "proposals.other"),
            factory.Token(role: "Administrator"),
            factory.Token(subject: new string('s', 256)),
            factory.Token(secondRole: "Operator"),
            factory.Token(expires: DateTime.UtcNow.AddMinutes(-1)),
            factory.Token(signingKey: unknownKey)
        };
        foreach (var token in invalid)
            Assert.Equal(HttpStatusCode.Unauthorized, await ReadProposals(client, token));

        Assert.Equal(HttpStatusCode.OK, await ReadProposals(client, factory.Token(scope: "openid proposals")));
        using var denied = await client.PostAsync($"/api/v1/proposals/{Guid.NewGuid():D}/approve", null);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.True(denied.Headers.CacheControl?.NoStore);
        Assert.Equal(HttpStatusCode.OK, await ReadProposals(client, factory.Token(role: "Reviewer")));
    }

    [Fact]
    public async Task Oidc_subject_stays_stable_in_the_proposal_audit()
    {
        using var factory = new ProductionFactory();
        using var client = factory.CreateClient(new() { BaseAddress = new Uri($"https://{Host}") });
        client.DefaultRequestHeaders.Authorization = new("Bearer", factory.Token(role: "Operator"));
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        using var created = await client.PostAsJsonAsync("/api/v1/proposals",
            new { groupCode = "G-TEST", applicantCode = "CAND-TEST" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var proposal = await created.Content.ReadFromJsonAsync<JsonElement>();
        var route = $"/api/v1/proposals/{proposal.GetProperty("id").GetGuid():D}";

        client.DefaultRequestHeaders.Remove("Idempotency-Key");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        using var submitted = await client.PostAsync(route + "/submit", null);
        Assert.Equal(HttpStatusCode.OK, submitted.StatusCode);

        client.DefaultRequestHeaders.Authorization = new("Bearer", factory.Token(subject: "auditor-32"));
        var audit = await client.GetFromJsonAsync<JsonElement[]>(route + "/audit");
        Assert.NotNull(audit);
        Assert.Equal(new[] { "Created", "Submitted" }, audit.Select(entry => entry.GetProperty("action").GetString()));
        var subject = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Issuer + "\nperson-152")));
        Assert.All(audit, entry =>
        {
            Assert.Equal(subject, entry.GetProperty("actorSubject").GetString());
            Assert.Equal("Operator", entry.GetProperty("actorRole").GetString());
        });
    }

    private static async Task<HttpStatusCode> ReadProposals(HttpClient client, string? token)
    {
        client.DefaultRequestHeaders.Authorization = token is null ? null : new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.GetAsync("/api/v1/proposals?page=1&size=10");
        return response.StatusCode;
    }

    private sealed class ProductionFactory(string? overrideKey = null, string? overrideValue = null)
        : WebApplicationFactory<Program>
    {
        private readonly RSA _key = RSA.Create(2048);

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(overrideKey == "environment" ? overrideValue! : "Production")
                .UseSetting("Security:Profile", "production")
                .UseSetting("Security:PublicHost", Host)
                .UseSetting("Security:Oidc:Authority", Issuer)
                .UseSetting("Security:Oidc:Audience", Audience)
                .UseSetting("Security:Oidc:Scope", Scope)
                .UseSetting("Storage:Provider", "postgres")
                .UseSetting("ConnectionStrings:CotaFlow", "Host=localhost;Database=cotaflow_test;SSL Mode=VerifyFull")
                .UseSetting("Catalog:BaseUrl", "https://catalog.cotaflow.example/")
                .UseSetting("Outbox:Enabled", "false");
            if (overrideKey == "ConnectionStrings:ProposalRedis") builder.UseSetting("ProposalCache:Enabled", "true");
            if (overrideKey == "OTEL_EXPORTER_OTLP_ENDPOINT") builder.UseSetting("Telemetry:Exporter", "otlp");
            if (overrideKey is not (null or "environment")) builder.UseSetting(overrideKey, overrideValue);
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IProposalRepository>();
                services.AddSingleton<IProposalRepository, InMemoryProposalRepository>();
                services.RemoveAll<IGroupCatalog>();
                services.AddSingleton<IGroupCatalog, TestCatalog>();
                services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme,
                    options => options.BackchannelHttpHandler = new DiscoveryHandler(_key.ExportParameters(false)));
            });
        }

        public string Token(string issuer = Issuer, string audience = Audience, string scope = Scope,
            string role = "Auditor", string subject = "person-152", string? secondRole = null,
            DateTime? expires = null, RSA? signingKey = null)
        {
            List<Claim> claims = [new("sub", subject), new("role", role), new("scope", scope)];
            if (secondRole is not null) claims.Add(new("role", secondRole));
            var key = new RsaSecurityKey(signingKey ?? _key) { KeyId = "integration-key" };
            var now = DateTime.UtcNow;
            return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(issuer, audience, claims,
                now.AddMinutes(-2), expires ?? now.AddMinutes(5), new SigningCredentials(key, SecurityAlgorithms.RsaSha256)));
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) _key.Dispose();
        }
    }

    private sealed class TestCatalog : IGroupCatalog
    {
        public Task<GroupCatalogEntry?> FindAsync(string code, CancellationToken ct) =>
            Task.FromResult<GroupCatalogEntry?>(new GroupCatalogEntry(code, true));
    }

    private sealed class DiscoveryHandler(RSAParameters key) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = request.RequestUri?.AbsoluteUri switch
            {
                Issuer + "/.well-known/openid-configuration" => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new { issuer = Issuer, jwks_uri = Issuer + "/keys" })
                },
                Issuer + "/keys" => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new { keys = new[] { new
                    {
                        kty = "RSA", use = "sig", kid = "integration-key", alg = "RS256",
                        n = Base64UrlEncoder.Encode(key.Modulus), e = Base64UrlEncoder.Encode(key.Exponent)
                    } } })
                },
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
            return Task.FromResult(response);
        }
    }
}
