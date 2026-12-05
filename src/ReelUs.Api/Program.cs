using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using ReelUs.Api.Features.Albums;
using ReelUs.Api.Features.Authentication;
using ReelUs.Api.Features.Invitations;
using ReelUs.Api.Features.Photos;
using ReelUs.Api.Features.Users;
using ReelUs.Api.Infrastructure;
using ReelUs.Api.Infrastructure.Email;
using ReelUs.Api.Infrastructure.Imaging;
using ReelUs.Api.Infrastructure.Malware;
using ReelUs.Api.Infrastructure.Storage;
using ReelUs.Api.Middleware;
using ReelUs.Api.Persistence;
using ReelUs.Api.Persistence.Entities;
using ReelUs.Api.Security;

// NOTE: configuration is never read eagerly before Build(). Everything resolves lazily through
// IOptions/IConfiguration so the FINAL configuration (env vars, secret stores, test hosts) applies.

var builder = WebApplication.CreateBuilder(args);

// ---- Kestrel: no Server header, small default body limit, header timeouts ----
builder.WebHost.ConfigureKestrel(k =>
{
    k.AddServerHeader = false;
    k.Limits.MaxRequestBodySize = 1024 * 1024; // 1 MiB; the upload endpoint raises its own limit
    k.Limits.MaxRequestHeadersTotalSize = 32 * 1024;
    k.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(15);
    k.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(60);
});

var services = builder.Services;

// ---- Options ----
services.AddOptions<JwtOptions>().BindConfiguration(JwtOptions.Section);
services.AddOptions<StorageOptions>().BindConfiguration(StorageOptions.Section);
services.AddOptions<MalwareScanningOptions>().BindConfiguration(MalwareScanningOptions.Section);
services.AddOptions<ImageProcessingOptions>().BindConfiguration(ImageProcessingOptions.Section);
services.AddOptions<QuotaOptions>().BindConfiguration(QuotaOptions.Section);
services.AddOptions<EmailOptions>().BindConfiguration(EmailOptions.Section);
services.AddOptions<MaintenanceOptions>().BindConfiguration(MaintenanceOptions.Section);
services.AddOptions<ReverseProxyOptions>().BindConfiguration(ReverseProxyOptions.Section);
services.AddSingleton(TimeProvider.System);

// ---- Persistence (PostgreSQL; parameterised queries via EF Core only) ----
services.AddDbContext<AppDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<IConfiguration>().GetConnectionString("Default")));

// ---- Identity (hashing, lockout, email confirmation, reset tokens) ----
services
    .AddIdentityCore<AppUser>(o =>
    {
        o.User.RequireUniqueEmail = true;
        o.SignIn.RequireConfirmedEmail = true;
        o.Password.RequiredLength = 10;
        o.Password.RequireDigit = false;
        o.Password.RequireLowercase = false;
        o.Password.RequireUppercase = false;
        o.Password.RequireNonAlphanumeric = false;
        o.Password.RequiredUniqueChars = 4;
        o.Lockout.AllowedForNewUsers = true;
        o.Lockout.MaxFailedAccessAttempts = 5;
        o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15); // temporary: others cannot lock you out forever
    })
    .AddSignInManager()
    .AddEntityFrameworkStores<AppDbContext>()
    .AddDefaultTokenProviders();
services.Configure<DataProtectionTokenProviderOptions>(o => o.TokenLifespan = TimeSpan.FromHours(2));
services.AddDataProtection().SetApplicationName("ReelUs").PersistKeysToDbContext<AppDbContext>();

// ---- Authentication: JWT bearer with strict validation + server-side session check ----
services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<IOptions<JwtOptions>, IHostEnvironment>((o, jwtOptions, env) =>
    {
        var jwt = jwtOptions.Value;
        o.MapInboundClaims = false;
        o.RequireHttpsMetadata = !StartupSafety.IsDevelopmentLike(env);
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwt.Issuer,
            ValidateAudience = true,
            ValidAudience = jwt.Audience,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            RequireSignedTokens = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = TokenService.CreateSigningKey(jwt),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ClockSkew = TimeSpan.FromSeconds(30),
            NameClaimType = ReelUsClaims.Subject,
        };
        o.Events = new JwtBearerEvents
        {
            // A valid signature is not enough: the session must still be active (logout/revocation).
            OnTokenValidated = async ctx =>
            {
                var principal = ctx.Principal!;
                if (!Guid.TryParse(principal.FindFirst(ReelUsClaims.Subject)?.Value, out var userId) || principal.GetSessionId() is not { } sid)
                {
                    ctx.Fail("Invalid token claims.");
                    return;
                }

                var tokens = ctx.HttpContext.RequestServices.GetRequiredService<TokenService>();
                if (!await tokens.IsSessionActiveAsync(userId, sid, ctx.HttpContext.RequestAborted))
                {
                    ctx.Fail("Session is no longer active.");
                }
            },
        };
    });

// ---- Authorization: everything requires an authenticated user unless explicitly anonymous ----
services.AddAuthorizationBuilder()
    .SetDefaultPolicy(new AuthorizationPolicyBuilder(JwtBearerDefaults.AuthenticationScheme).RequireAuthenticatedUser().Build())
    .SetFallbackPolicy(new AuthorizationPolicyBuilder(JwtBearerDefaults.AuthenticationScheme).RequireAuthenticatedUser().Build());
services.AddSingleton<IAuthorizationHandler, AlbumAuthorizationHandler>();

// ---- Application services ----
services.AddScoped<TokenService>();
services.AddScoped<AuditLogger>();
services.AddScoped<AlbumAccessService>();
services.AddScoped<PhotoUploadService>();
services.AddSingleton<IImageSanitizer, ProcessImageSanitizer>();

// Adapters are chosen from the final configuration. Unsafe choices are refused by StartupSafety.
services.AddSingleton<IObjectStorage>(sp =>
    sp.GetRequiredService<IOptions<StorageOptions>>().Value.Provider == StorageProvider.FileSystem
        ? ActivatorUtilities.CreateInstance<FileSystemObjectStorage>(sp)
        : ActivatorUtilities.CreateInstance<S3ObjectStorage>(sp));
services.AddSingleton<IMalwareScanner>(sp =>
    sp.GetRequiredService<IOptions<MalwareScanningOptions>>().Value.Provider == MalwareScannerProvider.DevelopmentOnlyFake
        ? new DevelopmentOnlyFakeMalwareScanner()
        : ActivatorUtilities.CreateInstance<ClamAvScanner>(sp));
services.AddSingleton<IAppEmailSender>(sp =>
    sp.GetRequiredService<IOptions<EmailOptions>>().Value.Provider == EmailProvider.DevelopmentPickup
        && StartupSafety.IsDevelopmentLike(sp.GetRequiredService<IHostEnvironment>())
        ? ActivatorUtilities.CreateInstance<DevelopmentPickupEmailSender>(sp)
        : ActivatorUtilities.CreateInstance<SmtpEmailSender>(sp));

services.AddHostedService<MaintenanceService>();

// ---- HTTP pipeline services ----
services.AddProblemDetails(o => o.CustomizeProblemDetails = ctx =>
{
    // Never leak exception details, even in Development.
    ctx.ProblemDetails.Extensions.Remove("exception");
    ctx.ProblemDetails.Extensions["traceId"] = ctx.HttpContext.TraceIdentifier;
});
services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow; // mass-assignment guard
    o.SerializerOptions.MaxDepth = 16;
    o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
});
services.AddReelUsRateLimiting();
services.AddRequestTimeouts(o =>
{
    o.DefaultPolicy = new Microsoft.AspNetCore.Http.Timeouts.RequestTimeoutPolicy { Timeout = TimeSpan.FromSeconds(30) };
    o.AddPolicy("upload", TimeSpan.FromSeconds(120));
});
services.AddHealthChecks().AddDbContextCheck<AppDbContext>("database");

services.AddOptions<ForwardedHeadersOptions>().Configure<IOptions<ReverseProxyOptions>>((o, proxy) =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownProxies.Clear();
    o.KnownIPNetworks.Clear();
    foreach (var ip in proxy.Value.ParseProxies()) o.KnownProxies.Add(ip);
    foreach (var net in proxy.Value.ParseNetworks()) o.KnownIPNetworks.Add(net);
    o.ForwardLimit = 1;
});

services.AddOpenApi();
services.AddHsts(o =>
{
    o.MaxAge = TimeSpan.FromDays(365);
    o.IncludeSubDomains = true;
});

var app = builder.Build();

// ---- Fail fast on unsafe configuration (example keys, fake scanner in Production, ...) ----
// Runs on the final configuration, before the server accepts any request.
StartupSafety.Validate(app.Configuration, app.Environment);

var scannerProvider = app.Services.GetRequiredService<IOptions<MalwareScanningOptions>>().Value.Provider;
if (scannerProvider == MalwareScannerProvider.DevelopmentOnlyFake)
{
    app.Logger.LogWarning("DEVELOPMENT-ONLY fake malware scanner is active. Uploads are NOT scanned for malware.");
}

if (app.Configuration.GetValue("Database:ApplyMigrationsOnStartup", false) && app.Environment.IsDevelopment())
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
}

// ---- Middleware order matters ----
var proxyOptions = app.Services.GetRequiredService<IOptions<ReverseProxyOptions>>().Value;
if (proxyOptions.KnownProxies.Count > 0 || proxyOptions.KnownNetworks.Count > 0)
{
    app.UseForwardedHeaders(); // only trusts the explicitly configured proxies
}

app.UseExceptionHandler();
app.UseStatusCodePages();
if (!StartupSafety.IsDevelopmentLike(app.Environment))
{
    app.UseHsts();
    app.UseHttpsRedirection();
}

app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
app.UseRequestTimeouts();

// ---- Endpoints ----
var api = app.MapGroup("/api/v1").RequireAuthorization();
api.MapAuthEndpoints();
api.MapUserEndpoints();
api.MapAlbumEndpoints();
api.MapInvitationEndpoints();
api.MapPhotoEndpoints();

app.MapHealthChecks("/health/live", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions { Predicate = _ => false })
    .AllowAnonymous().DisableRateLimiting();

// Readiness exposes no details and only answers internal callers (orchestrator / private network).
app.MapGet("/health/ready", async (Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckService health, CancellationToken ct) =>
    {
        var report = await health.CheckHealthAsync(ct);
        return report.Status == Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Healthy
            ? Results.Text("Healthy")
            : Results.Text("Unhealthy", statusCode: StatusCodes.Status503ServiceUnavailable);
    })
    .AllowAnonymous()
    .DisableRateLimiting()
    .ExcludeFromDescription()
    .AddEndpointFilter<InternalNetworkOnlyFilter>();

if (app.Configuration.GetValue("OpenApi:Enabled", app.Environment.IsDevelopment()))
{
    // Documentation only in authorised environments; hiding it is NOT a security control.
    app.MapOpenApi("/openapi/{documentName}.json").RequireAuthorization();
}

await app.RunAsync();

public partial class Program;
