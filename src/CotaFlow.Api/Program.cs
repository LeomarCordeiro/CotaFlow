using System.IdentityModel.Tokens.Jwt;
using System.Threading.RateLimiting;
using Amazon.SimpleNotificationService;
using Amazon.S3;
using Amazon.SQS;
using CotaFlow.Api;
using CotaFlow.Application;
using CotaFlow.Domain;
using CotaFlow.Infrastructure;
using CotaFlow.Observability;
using CotaFlow.Observability.Hosting;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);
var provider = (builder.Configuration["Storage:Provider"] ?? "memory").Trim().ToLowerInvariant();
var production = ProductionSecurity.Read(builder.Configuration, provider);
if (production is not null)
{
    if (builder.Environment.IsDevelopment())
        throw new InvalidOperationException("O perfil de produção não pode executar no ambiente Development.");
    builder.WebHost.ConfigureKestrel(options =>
        options.Limits.MaxRequestBodySize = ProposalAttachmentService.MaxBytes);
    if (production.BrowserOrigins.Length > 0)
    {
        builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy
            .WithOrigins(production.BrowserOrigins)
            .WithMethods("GET", "POST")
            .WithHeaders("Authorization", "Content-Type", "Idempotency-Key")
            .WithExposedHeaders("X-Trace-Id", "Idempotency-Replayed")));
    }
}

builder.AddCotaFlowObservability("cotaflow-api", includePostgres: true);
builder.Services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
{
    context.ProblemDetails.Extensions["traceId"] = TraceContext.Get(context.HttpContext);
});
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
var bearer = builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme);
if (production is not null)
    bearer.Configure(production.ConfigureBearer);
else
{
    builder.Services.AddOptions<AuthSettings>().BindConfiguration("Auth")
        .Validate(s => s.IsValid(), "Configure a chave JWT base64 (>=32 bytes) e três hashes Identity V3 distintos.")
        .ValidateOnStart();
    builder.Services.AddSingleton<ICredentialVerifier, LabCredentialVerifier>();
    builder.Services.AddSingleton<IAccessTokenIssuer, JwtAccessTokenIssuer>();
    builder.Services.AddScoped<ILoginUseCase, LoginService>();
    bearer.Configure<IOptions<AuthSettings>>((options, configured) =>
    {
        var auth = configured.Value;
        options.MapInboundClaims = false;
        options.IncludeErrorDetails = false;
        options.SaveToken = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true, ValidIssuer = auth.Issuer,
            ValidateAudience = true, ValidAudience = auth.Audience,
            IgnoreTrailingSlashWhenValidatingAudience = false,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(auth.SigningKey()),
            RequireSignedTokens = true, ValidateLifetime = true, RequireExpirationTime = true,
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ClockSkew = TimeSpan.FromSeconds(15),
            NameClaimType = JwtRegisteredClaimNames.Sub, RoleClaimType = "role"
        };
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = context =>
            {
                // Validate subject, role and their relationship for the fixed lab identities.
                var sub = context.Principal?.FindFirst(JwtRegisteredClaimNames.Sub)?.Value;
                var roles = context.Principal?.FindAll("role").ToArray() ?? [];
                var valid = roles.Length == 1 &&
                    ((sub == "operator" && roles[0].Value == "Operator") ||
                     (sub == "reviewer" && roles[0].Value == "Reviewer") ||
                     (sub == "auditor" && roles[0].Value == "Auditor"));
                if (!valid) context.Fail("Identidade inválida.");
                return Task.CompletedTask;
            }
        };
    });
}
builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
    options.AddPolicy("ReadProposals", p => p.RequireAuthenticatedUser().RequireRole("Operator", "Reviewer", "Auditor"));
    options.AddPolicy("Operate", p => p.RequireAuthenticatedUser().RequireRole("Operator"));
    options.AddPolicy("Review", p => p.RequireAuthenticatedUser().RequireRole("Reviewer"));
    options.AddPolicy("Audit", p => p.RequireAuthenticatedUser().RequireRole("Auditor"));
    options.AddPolicy("ReadAttachmentContent", p => p.RequireAuthenticatedUser().RequireRole("Operator", "Reviewer"));
});
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("login", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 6, Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0, AutoReplenishment = true
        }));
});
var attachmentsEnabled = builder.Configuration.GetValue<bool>("Attachments:Enabled");
if (attachmentsEnabled)
{
    var s3 = builder.Configuration.GetSection("Attachments:S3").Get<S3AttachmentSettings>() ?? new();
    if (provider != "postgres" || !s3.IsValid())
        throw new InvalidOperationException("Anexos exigem PostgreSQL e configuração S3 válida.");
    if (production is not null && !string.IsNullOrEmpty(s3.ServiceUrl))
        throw new InvalidOperationException("O perfil de produção exige o endpoint padrão do S3.");
    builder.Services.AddSingleton(s3);
    builder.Services.AddSingleton<IAmazonS3>(_ => s3.CreateClient());
    builder.Services.AddSingleton<IAttachmentObjectStore, S3AttachmentObjectStore>();
    builder.Services.AddSingleton<IProposalAttachmentRepository, PostgresProposalAttachments>();
    builder.Services.AddScoped<ProposalAttachmentService>();
}
var healthChecks = builder.Services.AddHealthChecks();
switch (provider)
{
    case "memory":
        builder.Services.AddSingleton<InMemoryProposalRepository>();
        builder.Services.AddSingleton<IProposalRepository>(sp => new ObservedProposalRepository(
            sp.GetRequiredService<InMemoryProposalRepository>(), "memory",
            sp.GetRequiredService<ILogger<ObservedProposalRepository>>()));
        break;
    case "postgres":
        var connectionString = builder.Configuration.GetConnectionString("CotaFlow");
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("Configure ConnectionStrings__CotaFlow para o modo postgres.");
        builder.Services.AddSingleton<NpgsqlDataSource>(_ =>
        {
            // Npgsql metrics can use the datasource name as a dimension. Never use the connection string.
            return new NpgsqlDataSourceBuilder(connectionString) { Name = "cotaflow-postgres" }.Build();
        });
        builder.Services.AddSingleton<PostgresProposalRepository>();
        if (string.Equals(builder.Configuration["Telemetry:Exporter"]?.Trim(), "otlp", StringComparison.OrdinalIgnoreCase))
            builder.Services.AddHostedService<OutboxBacklogSampler>();
        builder.Services.AddSingleton<IProposalRepository>(sp => new ObservedProposalRepository(
            sp.GetRequiredService<PostgresProposalRepository>(), "postgres",
            sp.GetRequiredService<ILogger<ObservedProposalRepository>>()));
        if (builder.Configuration.GetValue<bool>("ProposalCache:Enabled"))
        {
            var cache = builder.Configuration.GetSection("ProposalCache").Get<ProposalCacheSettings>() ?? new();
            var connection = builder.Configuration.GetConnectionString("ProposalRedis");
            if (cache.TtlSeconds is < 1 or > 600 || string.IsNullOrWhiteSpace(connection))
                throw new InvalidOperationException("Configure Redis e um TTL de cache entre 1 e 600 segundos.");
            var options = ConfigurationOptions.Parse(connection);
            if (production is not null && !options.Ssl)
                throw new InvalidOperationException("O perfil de produção exige TLS no Redis.");
            options.AbortOnConnectFail = false;
            options.ConnectTimeout = 750;
            options.ConnectRetry = 0;
            options.AsyncTimeout = 500;
            options.BacklogPolicy = BacklogPolicy.FailFast;
            builder.Services.AddSingleton(cache);
            builder.Services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(options));
            builder.Services.AddSingleton<IProposalQueries, RedisProposalQueries>();
        }
        if (builder.Configuration.GetValue("Outbox:Enabled", true))
        {
            builder.Services.AddOptions<OutboxSettings>().BindConfiguration("Outbox")
                .Validate(s => s.IsValid(), "Configuração inválida do worker da outbox.").ValidateOnStart();
            builder.Services.AddSingleton<PostgresProposalEventDelivery>();
            builder.Services.AddSingleton<IProposalEventPublisher>(sp => sp.GetRequiredService<PostgresProposalEventDelivery>());
            var transport = builder.Configuration["Outbox:Transport"] ?? "postgres";
            switch (transport.Trim().ToLowerInvariant())
            {
                case "postgres":
                    builder.Services.AddSingleton<IProposalEventConsumer>(sp => sp.GetRequiredService<PostgresProposalEventDelivery>());
                    break;
                case "sns-sqs":
                    var messaging = builder.Configuration.GetSection("Outbox:Aws").Get<AwsProposalMessagingSettings>() ?? new();
                    if (!messaging.IsValid())
                        throw new InvalidOperationException("Configure região, tópico, fila e DLQ do transporte SNS/SQS.");
                    if (production is not null && !string.IsNullOrEmpty(messaging.ServiceUrl))
                        throw new InvalidOperationException("O perfil de produção exige os endpoints padrão de SNS e SQS.");
                    builder.Services.AddSingleton(messaging);
                    builder.Services.AddSingleton<IAmazonSimpleNotificationService>(_ => messaging.CreateSns());
                    builder.Services.AddSingleton<IAmazonSQS>(_ => messaging.CreateSqs());
                    builder.Services.AddSingleton<PostgresProposalEventInbox>();
                    builder.Services.AddSingleton<IProposalEventTransport, SnsProposalEventPublisher>();
                    builder.Services.AddSingleton<IProposalEventConsumer, SqsProposalEventConsumer>();
                    break;
                default:
                    throw new InvalidOperationException("Outbox:Transport deve ser postgres ou sns-sqs.");
            }
            builder.Services.AddHostedService<OutboxWorker>();
        }
        healthChecks.AddCheck<PostgresReadinessCheck>("postgres", tags: ["ready"]);
        break;
    default:
        throw new InvalidOperationException("Storage:Provider deve ser memory ou postgres.");
}
// This URL is trusted deployment configuration, never supplied by an API caller.
var catalogUrl = builder.Configuration["Catalog:BaseUrl"] ?? "http://127.0.0.1:5081/";
if (production is not null && !ProductionSecurity.IsHttpsEndpoint(catalogUrl))
    throw new InvalidOperationException("O perfil de produção exige HTTPS para o catálogo.");
var allowComposeCatalog = builder.Configuration.GetValue<bool>("Catalog:AllowComposeHttp")
    && string.Equals(catalogUrl, "http://catalog:8080/", StringComparison.Ordinal);
if (!Uri.TryCreate(catalogUrl, UriKind.Absolute, out var catalogUri) ||
    (catalogUri.Scheme != "https" && !(catalogUri.Scheme == "http" && catalogUri.IsLoopback) && !allowComposeCatalog) ||
    !string.IsNullOrEmpty(catalogUri.UserInfo) || !string.IsNullOrEmpty(catalogUri.Query) ||
    !string.IsNullOrEmpty(catalogUri.Fragment) || !catalogUri.AbsolutePath.EndsWith('/'))
    throw new InvalidOperationException("Configure Catalog__BaseUrl como HTTPS, HTTP loopback ou o endereço interno do Compose habilitado.");
builder.Services.AddSingleton(CatalogPolicy.Default);
builder.Services.AddHttpClient<HttpGroupCatalog>(client =>
{
    client.BaseAddress = catalogUri;
    client.Timeout = Timeout.InfiniteTimeSpan; // adapter owns per-attempt and total budgets
    client.MaxResponseContentBufferSize = 32 * 1024;
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddScoped<IGroupCatalog>(sp => new ObservedGroupCatalog(
    sp.GetRequiredService<HttpGroupCatalog>(), sp.GetRequiredService<ILogger<ObservedGroupCatalog>>()));
builder.Services.AddScoped<IProposalUseCases, ProposalService>();

var app = builder.Build();
production?.UseTrustedProxy(app);
app.UseRouting();
app.UseMiddleware<RequestTelemetryMiddleware>();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.Use(async (context, next) =>
{
    var request = context.Request;
    var secureHost = production is not null &&
        string.Equals(request.Host.Host, production.Host, StringComparison.OrdinalIgnoreCase);
    context.Response.OnStarting(() =>
    {
        var headers = context.Response.Headers;
        headers.CacheControl = "no-store";
        headers["X-Content-Type-Options"] = "nosniff";
        headers["X-Frame-Options"] = "DENY";
        headers["Referrer-Policy"] = "no-referrer";
        if (secureHost && request.IsHttps)
            headers.StrictTransportSecurity = "max-age=31536000";
        return Task.CompletedTask;
    });
    if (production is not null && (!secureHost || !request.IsHttps))
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }
    if (context.GetEndpoint()?.Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize is long maxSize)
    {
        if (request.ContentLength > maxSize)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = maxSize;
    }
    await next(context);
});
if (production?.BrowserOrigins.Length > 0)
    app.UseCors();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health", () => production is null
    ? Results.Ok(new { status = "ok", version = AppTelemetry.Version, storage = provider })
    : Results.Ok(new { status = "ok" })).AllowAnonymous();
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = registration => registration.Tags.Contains("ready")
}).AllowAnonymous();

if (production is null)
{
    app.MapPost("/api/v1/auth/login", (LoginRequest request, ILoginUseCase login, HttpContext context) =>
    {
        context.Response.Headers.Pragma = "no-cache";
        var result = login.Login(request.Username, request.Password);
        return result is null
            ? Results.Problem(statusCode: 401, title: "Credenciais inválidas.")
            : Results.Ok(new { accessToken = result.Token, tokenType = "Bearer", expiresIn = result.ExpiresIn });
    }).AllowAnonymous().RequireRateLimiting("login").WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(16 * 1024));
}
else
{
    app.MapPost("/api/v1/auth/login", () => Results.NotFound()).AllowAnonymous();
}

var proposals = app.MapGroup("/api/v1/proposals");
if (attachmentsEnabled)
    proposals.MapProposalAttachments();

proposals.MapPost("/", async (CreateProposalRequest request, IProposalUseCases service, HttpContext context, CancellationToken ct) =>
{
    var result = await service.CreateAsync(AuthenticatedActor.From(context.User), IdempotencyHttp.ReadKey(context), request.GroupCode, request.ApplicantCode, ct);
    return IdempotencyHttp.Respond(context, result, "create", created: true);
}).RequireAuthorization("Operate");

proposals.MapGet("/{id:guid}", async (Guid id, IProposalUseCases service, HttpContext context, CancellationToken ct) =>
    Results.Ok(ProposalResponse.From(await service.GetAsync(AuthenticatedActor.From(context.User), id, ct))))
    .RequireAuthorization("ReadProposals");

proposals.MapGet("/", async (string? status, int? page, int? size,
    IProposalUseCases service, HttpContext context, CancellationToken ct) =>
{
    ProposalStatus? filter = null;
    if (!string.IsNullOrWhiteSpace(status))
    {
        var name = Enum.GetNames<ProposalStatus>().FirstOrDefault(
            n => string.Equals(n, status, StringComparison.OrdinalIgnoreCase));
        if (name is null)
            throw new ApplicationValidationException("status inválido. Use Draft, Submitted, Approved ou Rejected.");
        filter = Enum.Parse<ProposalStatus>(name);
    }
    var result = await service.ListAsync(AuthenticatedActor.From(context.User), filter, page ?? 1, size ?? 20, ct);
    return Results.Ok(new { items = result.Items.Select(ProposalResponse.From), result.Page, result.Size, result.Total });
}).RequireAuthorization("ReadProposals");

proposals.MapPost("/{id:guid}/submit", async (Guid id, IProposalUseCases service, HttpContext context, CancellationToken ct) =>
    IdempotencyHttp.Respond(context, await service.SubmitAsync(AuthenticatedActor.From(context.User), IdempotencyHttp.ReadKey(context), id, ct), "submit"))
    .RequireAuthorization("Operate");

proposals.MapPost("/{id:guid}/approve", async (Guid id, IProposalUseCases service, HttpContext context, CancellationToken ct) =>
    IdempotencyHttp.Respond(context, await service.ApproveAsync(AuthenticatedActor.From(context.User), IdempotencyHttp.ReadKey(context), id, ct), "approve"))
    .RequireAuthorization("Review");

proposals.MapPost("/{id:guid}/reject", async (Guid id, RejectProposalRequest request, IProposalUseCases service,
    HttpContext context, CancellationToken ct) =>
    IdempotencyHttp.Respond(context, await service.RejectAsync(AuthenticatedActor.From(context.User), IdempotencyHttp.ReadKey(context), id, request.Reason, ct), "reject"))
    .RequireAuthorization("Review");

proposals.MapGet("/{id:guid}/audit", async (Guid id, IProposalUseCases service, HttpContext context, CancellationToken ct) =>
{
    var history = await service.GetAuditAsync(AuthenticatedActor.From(context.User), id, ct);
    return Results.Ok(history.Select(x => new
    {
        x.Id, x.ProposalId, x.ActorSubject, actorRole = x.ActorRole.ToString(),
        action = x.Action.ToString(), fromStatus = x.FromStatus?.ToString(),
        toStatus = x.ToStatus.ToString(), x.ProposalVersion, x.OccurredAt
    }));
}).RequireAuthorization("Audit");

app.Run();
public partial class Program { }
