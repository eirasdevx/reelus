using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using ReelUs.Api.Infrastructure;

namespace ReelUs.Api.Security;

public static class RateLimitPolicies
{
    public const string Register = "register";
    public const string Login = "login";
    public const string PasswordRecovery = "password-recovery";
    public const string EmailVerification = "email-verification";
    public const string Refresh = "refresh";
    public const string InvitationCreate = "invitation-create";
    public const string InvitationAccept = "invitation-accept";
    public const string PhotoUpload = "photo-upload";
    public const string PhotoDownload = "photo-download";

    /// <summary>
    /// Partition key: the authenticated user when available, otherwise the client IP.
    /// RemoteIpAddress only reflects X-Forwarded-For when the proxy is explicitly trusted.
    /// </summary>
    internal static string PartitionKey(HttpContext context, bool preferUser)
    {
        if (preferUser && context.User.Identity?.IsAuthenticated == true && context.User.FindFirst(ReelUsClaims.Subject)?.Value is { } sub)
        {
            return "u:" + sub;
        }

        return "ip:" + (context.Connection.RemoteIpAddress?.ToString() ?? "unknown");
    }

    public static IServiceCollection AddReelUsRateLimiting(this IServiceCollection services)
    {
        services.AddRateLimiter(_ => { });

        // Resolved lazily from the final configuration (env vars, secrets, test hosts).
        services.AddOptions<RateLimiterOptions>().Configure<IConfiguration>((options, configuration) =>
        {
            var o = configuration.GetSection(RateLimitingOptions.Section).Get<RateLimitingOptions>() ?? new RateLimitingOptions();
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (ctx, cancellationToken) =>
            {
                if (ctx.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    ctx.HttpContext.Response.Headers.RetryAfter = ((int)retryAfter.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                var logger = ctx.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("ReelUs.RateLimiting");
                logger.LogWarning("Rate limit exceeded on {Path}", ctx.HttpContext.Request.Path.Value);
                await Results.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: "Too many requests", detail: "Demasiadas solicitudes. Inténtalo más tarde.")
                    .ExecuteAsync(ctx.HttpContext);
            };

            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
                Fixed(PartitionKey(ctx, preferUser: true), o.Global));

            // Anonymous auth endpoints: per IP (users are unknown or must not be lockable by others).
            AddPolicy(options, Register, o.Register, preferUser: false);
            AddPolicy(options, Login, o.Login, preferUser: false);
            AddPolicy(options, PasswordRecovery, o.PasswordRecovery, preferUser: false);
            AddPolicy(options, EmailVerification, o.EmailVerification, preferUser: false);
            AddPolicy(options, Refresh, o.Refresh, preferUser: false);

            // Authenticated endpoints: per user.
            AddPolicy(options, InvitationCreate, o.InvitationCreate, preferUser: true);
            AddPolicy(options, InvitationAccept, o.InvitationAccept, preferUser: true);
            AddPolicy(options, PhotoUpload, o.PhotoUpload, preferUser: true);
            AddPolicy(options, PhotoDownload, o.PhotoDownload, preferUser: true);
        });

        return services;
    }

    private static void AddPolicy(RateLimiterOptions options, string name, RateLimitPolicyOptions policy, bool preferUser) =>
        options.AddPolicy(name, ctx => Fixed(name + "|" + PartitionKey(ctx, preferUser), policy));

    private static RateLimitPartition<string> Fixed(string key, RateLimitPolicyOptions policy) =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = Math.Max(1, policy.PermitLimit),
            Window = TimeSpan.FromSeconds(Math.Max(1, policy.WindowSeconds)),
            QueueLimit = 0,
            AutoReplenishment = true,
        });
}
