using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using ReelUs.Api.Infrastructure.Email;
using ReelUs.Api.Middleware;
using ReelUs.Api.Persistence;
using ReelUs.Api.Persistence.Entities;
using ReelUs.Api.Security;
using ReelUs.Contracts;
using ReelUs.Core.Validation;

namespace ReelUs.Api.Features.Authentication;

/// <summary>
/// Anonymous authentication endpoints. Anti-enumeration rules:
/// register/forgot-password always answer 202; login answers one generic 401 for unknown user,
/// wrong password, locked-out or unverified accounts; token errors are generic 400s.
/// </summary>
public static class AuthEndpoints
{
    private const string GenericLoginError = "Email o contraseña incorrectos, o cuenta sin verificar.";
    private const string GenericTokenError = "El código no es válido o ha caducado.";

    // Hash of a random password, used to equalise timing when the user does not exist.
    private static readonly Lazy<string> DummyHash = new(() =>
        new PasswordHasher<AppUser>().HashPassword(new AppUser(), Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24))));

    public static RouteGroupBuilder MapAuthEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/auth").AllowAnonymous().WithTags("Authentication");

        g.MapPost("/register", RegisterAsync)
            .AddEndpointFilter<ValidationFilter<RegisterRequest>>()
            .RequireRateLimiting(RateLimitPolicies.Register)
            .Produces(StatusCodes.Status202Accepted).ProducesValidationProblem();

        g.MapPost("/verify-email", VerifyEmailAsync)
            .AddEndpointFilter<ValidationFilter<VerifyEmailRequest>>()
            .RequireRateLimiting(RateLimitPolicies.EmailVerification)
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status400BadRequest);

        g.MapPost("/login", LoginAsync)
            .AddEndpointFilter<ValidationFilter<LoginRequest>>()
            .RequireRateLimiting(RateLimitPolicies.Login)
            .Produces<TokenResponse>().ProducesProblem(StatusCodes.Status401Unauthorized);

        g.MapPost("/refresh", RefreshAsync)
            .AddEndpointFilter<ValidationFilter<RefreshRequest>>()
            .RequireRateLimiting(RateLimitPolicies.Refresh)
            .Produces<TokenResponse>().ProducesProblem(StatusCodes.Status401Unauthorized);

        g.MapPost("/logout", LogoutAsync)
            .AddEndpointFilter<ValidationFilter<LogoutRequest>>()
            .RequireRateLimiting(RateLimitPolicies.Refresh)
            .Produces(StatusCodes.Status204NoContent);

        g.MapPost("/forgot-password", ForgotPasswordAsync)
            .AddEndpointFilter<ValidationFilter<ForgotPasswordRequest>>()
            .RequireRateLimiting(RateLimitPolicies.PasswordRecovery)
            .Produces(StatusCodes.Status202Accepted);

        g.MapPost("/reset-password", ResetPasswordAsync)
            .AddEndpointFilter<ValidationFilter<ResetPasswordRequest>>()
            .RequireRateLimiting(RateLimitPolicies.PasswordRecovery)
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status400BadRequest);

        return g;
    }

    private static async Task<IResult> RegisterAsync(
        RegisterRequest request,
        UserManager<AppUser> users,
        AppDbContext db,
        IAppEmailSender email,
        TimeProvider clock,
        ILoggerFactory loggerFactory,
        CancellationToken ct)
    {
        string? displayName = TextRules.NormalizeName(request.DisplayName, ContractLimits.DisplayNameMaxLength);
        if (displayName is null)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["displayName"] = ["Nombre no válido."] });
        }

        // Password policy is evaluated BEFORE looking up the email so the response never
        // depends on whether the account exists.
        var policyErrors = await ValidatePasswordAsync(users, request.Password);
        if (policyErrors is not null)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["password"] = policyErrors });
        }

        string normalizedEmail = request.Email.Trim();
        var existing = await users.FindByEmailAsync(normalizedEmail);
        var logger = loggerFactory.CreateLogger("ReelUs.Auth");
        try
        {
            if (existing is not null)
            {
                if (!existing.EmailConfirmed)
                {
                    await SendVerificationAsync(users, email, existing, ct);
                }
                else
                {
                    await email.SendAsync(new EmailMessage(existing.Email!, "ReelUs: intento de registro",
                        "Alguien ha intentado crear una cuenta de ReelUs con tu email. Si fuiste tú, ya tienes cuenta: usa «He olvidado mi contraseña» si lo necesitas. Si no, ignora este mensaje."), ct);
                }

                return Results.Accepted();
            }

            var now = clock.GetUtcNow().UtcDateTime;
            var user = new AppUser
            {
                Id = Guid.NewGuid(),
                UserName = normalizedEmail,
                Email = normalizedEmail,
                CreatedUtc = now,
                Profile = new UserProfile { DisplayName = displayName, UpdatedUtc = now },
            };

            var created = await users.CreateAsync(user, request.Password);
            if (!created.Succeeded)
            {
                // Duplicate-email races fall here too; answer like the "exists" branch.
                logger.LogInformation("Registration not completed: {Codes}", string.Join(",", created.Errors.Select(e => e.Code)));
                return Results.Accepted();
            }

            await SendVerificationAsync(users, email, user, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Registration email could not be sent");
        }

        return Results.Accepted();
    }

    private static async Task<IResult> VerifyEmailAsync(VerifyEmailRequest request, UserManager<AppUser> users)
    {
        var user = await users.FindByEmailAsync(request.Email.Trim());
        string? token = DecodeToken(request.Token);
        if (user is null || token is null)
        {
            return TokenProblem();
        }

        var result = await users.ConfirmEmailAsync(user, token);
        return result.Succeeded ? Results.NoContent() : TokenProblem();
    }

    private static async Task<IResult> LoginAsync(
        LoginRequest request,
        UserManager<AppUser> users,
        SignInManager<AppUser> signIn,
        IPasswordHasher<AppUser> hasher,
        TokenService tokens,
        AuditLogger audit,
        CancellationToken ct)
    {
        var user = await users.FindByEmailAsync(request.Email.Trim());
        if (user is null)
        {
            _ = hasher.VerifyHashedPassword(new AppUser(), DummyHash.Value, request.Password); // timing equalisation
            await audit.WriteAsync(AuditEvents.LoginFailed, null, null, "unknown_account", ct);
            return LoginProblem();
        }

        // Handles confirmed-email requirement and temporary lockout (5 attempts / 15 min).
        var result = await signIn.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: true);
        if (!result.Succeeded)
        {
            string reason = result.IsLockedOut ? "locked_out" : result.IsNotAllowed ? "not_allowed" : "bad_password";
            await audit.WriteAsync(AuditEvents.LoginFailed, user.Id, null, reason, ct);
            return LoginProblem();
        }

        var response = await tokens.IssueNewSessionAsync(user.Id, ct);
        await audit.WriteAsync(AuditEvents.LoginSucceeded, user.Id, null, null, ct);
        return Results.Ok(response);
    }

    private static async Task<IResult> RefreshAsync(RefreshRequest request, TokenService tokens, CancellationToken ct)
    {
        var (outcome, response) = await tokens.RefreshAsync(request.RefreshToken, ct);
        return outcome == RefreshOutcome.Success
            ? Results.Ok(response)
            : Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Unauthorized", detail: "La sesión no es válida. Inicia sesión de nuevo.");
    }

    private static async Task<IResult> LogoutAsync(LogoutRequest request, TokenService tokens, CancellationToken ct)
    {
        await tokens.RevokeByRefreshTokenAsync(request.RefreshToken, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> ForgotPasswordAsync(
        ForgotPasswordRequest request,
        UserManager<AppUser> users,
        IAppEmailSender email,
        ILoggerFactory loggerFactory,
        CancellationToken ct)
    {
        try
        {
            var user = await users.FindByEmailAsync(request.Email.Trim());
            if (user is not null && user.EmailConfirmed)
            {
                string token = EncodeToken(await users.GeneratePasswordResetTokenAsync(user));
                await email.SendAsync(new EmailMessage(user.Email!, "ReelUs: restablecer contraseña",
                    $"Usa este código en la app ReelUs para restablecer tu contraseña. Caduca en 2 horas.\n\n{token}\n\nSi no lo has solicitado, ignora este mensaje."), ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            loggerFactory.CreateLogger("ReelUs.Auth").LogError(ex, "Password reset email could not be sent");
        }

        return Results.Accepted();
    }

    private static async Task<IResult> ResetPasswordAsync(
        ResetPasswordRequest request,
        UserManager<AppUser> users,
        TokenService tokens,
        AuditLogger audit,
        CancellationToken ct)
    {
        var policyErrors = await ValidatePasswordAsync(users, request.NewPassword);
        if (policyErrors is not null)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["newPassword"] = policyErrors });
        }

        var user = await users.FindByEmailAsync(request.Email.Trim());
        string? token = DecodeToken(request.Token);
        if (user is null || token is null)
        {
            return TokenProblem();
        }

        var result = await users.ResetPasswordAsync(user, token, request.NewPassword);
        if (!result.Succeeded)
        {
            return TokenProblem();
        }

        // Password changed: every existing session is revoked.
        await users.ResetAccessFailedCountAsync(user);
        await tokens.RevokeAllForUserAsync(user.Id, "password_reset", ct);
        await audit.WriteAsync(AuditEvents.PasswordReset, user.Id, null, null, ct);
        return Results.NoContent();
    }

    private static async Task SendVerificationAsync(UserManager<AppUser> users, IAppEmailSender email, AppUser user, CancellationToken ct)
    {
        string token = EncodeToken(await users.GenerateEmailConfirmationTokenAsync(user));
        await email.SendAsync(new EmailMessage(user.Email!, "ReelUs: verifica tu email",
            $"Bienvenido/a a ReelUs. Copia este código en la app para verificar tu email. Caduca en 2 horas.\n\n{token}\n\nSi no has creado una cuenta, ignora este mensaje."), ct);
    }

    private static async Task<string[]?> ValidatePasswordAsync(UserManager<AppUser> users, string password)
    {
        var errors = new List<string>();
        foreach (var validator in users.PasswordValidators)
        {
            var r = await validator.ValidateAsync(users, new AppUser(), password);
            errors.AddRange(r.Errors.Select(e => e.Description));
        }

        return errors.Count == 0 ? null : [.. errors];
    }

    internal static string EncodeToken(string token) => WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));

    internal static string? DecodeToken(string encoded)
    {
        try
        {
            return Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(encoded.Trim()));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static IResult LoginProblem() =>
        Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Unauthorized", detail: GenericLoginError);

    private static IResult TokenProblem() =>
        Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid token", detail: GenericTokenError);
}
