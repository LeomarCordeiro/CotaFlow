using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CotaFlow.Application;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace CotaFlow.Api;

internal sealed record ProductionSecurity(string Host, string Authority, string Audience, string Scope, IPAddress? Proxy,
    string[] BrowserOrigins, X509Certificate2? OidcRoot)
{
    public static ProductionSecurity? Read(IConfiguration configuration, string storageProvider)
    {
        var profile = configuration["Security:Profile"] ?? "laboratory";
        if (profile == "laboratory") return null;
        if (profile != "production")
            throw new InvalidOperationException("Security:Profile deve ser laboratory ou production.");
        if (storageProvider != "postgres")
            throw new InvalidOperationException("O perfil de produção exige PostgreSQL.");
        var connection = configuration.GetConnectionString("CotaFlow");
        try
        {
            if (string.IsNullOrWhiteSpace(connection) ||
                new NpgsqlConnectionStringBuilder(connection) is not
                    { Host.Length: > 0, SslMode: SslMode.VerifyFull, IncludeErrorDetail: false, LogParameters: false })
                throw new ArgumentException();
        }
        catch (ArgumentException)
        {
            throw new InvalidOperationException("Produção exige PostgreSQL com SSL Mode=VerifyFull e diagnósticos sensíveis desativados.");
        }

        var host = configuration["Security:PublicHost"];
        if (Uri.CheckHostName(host) != UriHostNameType.Dns)
            throw new InvalidOperationException("Configure Security:PublicHost com um nome DNS, sem porta.");
        var authority = configuration["Security:Oidc:Authority"];
        var audience = configuration["Security:Oidc:Audience"];
        var scope = configuration["Security:Oidc:Scope"];
        if (!IsHttpsEndpoint(authority) || string.IsNullOrWhiteSpace(audience) ||
            string.IsNullOrWhiteSpace(scope) || scope.Any(char.IsWhiteSpace))
            throw new InvalidOperationException("Configure autoridade HTTPS, audiência e escopo OIDC em Security:Oidc.");

        IPAddress? proxy = null;
        var proxyAddress = configuration["Security:TrustedProxy"];
        // The hosting startup shortcut installs its own forwarding middleware without an explicit trust boundary.
        if (configuration.GetValue<bool>("FORWARDEDHEADERS_ENABLED") ||
            configuration.GetValue<bool>("ASPNETCORE_FORWARDEDHEADERS_ENABLED"))
            throw new InvalidOperationException("Desative o encaminhamento automático e configure Security:TrustedProxy.");
        if (!string.IsNullOrEmpty(proxyAddress) &&
            (!IPAddress.TryParse(proxyAddress, out proxy) || IPAddress.Any.Equals(proxy) || IPAddress.IPv6Any.Equals(proxy)))
            throw new InvalidOperationException("Security:TrustedProxy deve ser um endereço IP individual.");

        var exporter = configuration["Telemetry:Exporter"]?.Trim();
        if (string.Equals(exporter, "otlp", StringComparison.OrdinalIgnoreCase) &&
            (!IsHttpsEndpoint(configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]) ||
             new[] { "TRACES", "METRICS" }.Any(signal =>
                 configuration[$"OTEL_EXPORTER_OTLP_{signal}_ENDPOINT"] is { } endpoint && !IsHttpsEndpoint(endpoint))))
            throw new InvalidOperationException("O exportador OTLP de produção exige endpoints HTTPS.");

        var browserOrigins = configuration.GetSection("Security:Cors:AllowedOrigins").Get<string[]>() ?? [];
        if (browserOrigins.Any(origin => !IsHttpsEndpoint(origin) ||
            new Uri(origin).GetLeftPart(UriPartial.Authority) != origin))
            throw new InvalidOperationException("Security:Cors:AllowedOrigins aceita origens HTTPS exatas, sem barra final.");

        var rootPath = configuration["Security:Oidc:RootCertificatePath"];
        var oidcRoot = string.IsNullOrWhiteSpace(rootPath) ? null : X509CertificateLoader.LoadCertificateFromFile(rootPath);
        return new(host!, authority!, audience, scope, proxy, browserOrigins, oidcRoot);
    }

    public static bool IsHttpsEndpoint(string? endpoint) =>
        Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        !string.IsNullOrEmpty(uri.Host) && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0;

    public void ConfigureBearer(JwtBearerOptions options)
    {
        options.Authority = Authority;
        options.RequireHttpsMetadata = true;
        options.MapInboundClaims = false;
        options.IncludeErrorDetails = false;
        options.SaveToken = false;
        if (OidcRoot is not null)
        {
            var chainPolicy = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust };
            chainPolicy.CustomTrustStore.Add(OidcRoot);
            options.BackchannelHttpHandler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                SslOptions = { CertificateChainPolicy = chainPolicy }
            };
        }
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true, ValidateAudience = true, ValidAudience = Audience,
            IgnoreTrailingSlashWhenValidatingAudience = false,
            ValidateIssuerSigningKey = true, RequireSignedTokens = true,
            ValidateLifetime = true, RequireExpirationTime = true,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            ClockSkew = TimeSpan.FromSeconds(15),
            NameClaimType = JwtRegisteredClaimNames.Sub, RoleClaimType = "role"
        };
        options.Events = new JwtBearerEvents { OnTokenValidated = ValidateIdentity };
    }

    private Task ValidateIdentity(TokenValidatedContext context)
    {
        var identity = (ClaimsIdentity)context.Principal!.Identity!;
        var subjects = identity.FindAll(JwtRegisteredClaimNames.Sub).ToArray();
        var roles = identity.FindAll("role").ToArray();
        if (subjects.Length != 1 || string.IsNullOrWhiteSpace(subjects[0].Value) || subjects[0].Value.Length > 255 ||
            roles.Length != 1 || roles[0].Value is not (nameof(ActorRole.Operator) or nameof(ActorRole.Reviewer) or nameof(ActorRole.Auditor)) ||
            !identity.FindAll("scope").SelectMany(claim => claim.Value.Split(' ')).Contains(Scope, StringComparer.Ordinal))
        {
            context.Fail("Identidade inválida.");
            return Task.CompletedTask;
        }

        // Keep the application/audit subject within its existing 64-character contract.
        var issuerSubject = Encoding.UTF8.GetBytes(context.SecurityToken.Issuer + "\n" + subjects[0].Value);
        identity.RemoveClaim(subjects[0]);
        identity.AddClaim(new Claim(JwtRegisteredClaimNames.Sub, Convert.ToHexStringLower(SHA256.HashData(issuerSubject))));
        return Task.CompletedTask;
    }

    public void UseTrustedProxy(WebApplication app)
    {
        if (Proxy is null) return;
        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            ForwardLimit = 1,
            RequireHeaderSymmetry = true
        };
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Add(Proxy);
        app.UseForwardedHeaders(options);
    }
}
