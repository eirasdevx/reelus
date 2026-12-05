using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ReelUs.Api.Infrastructure.Storage;
using ReelUs.Api.Middleware;
using ReelUs.Api.Persistence;
using ReelUs.Api.Persistence.Entities;
using ReelUs.Api.Security;
using ReelUs.Contracts;
using ReelUs.Core.Validation;

namespace ReelUs.Api.Features.Users;

/// <summary>Only the caller's own profile is reachable. There is no user listing or lookup endpoint.</summary>
public static class UserEndpoints
{
    public static RouteGroupBuilder MapUserEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/users").WithTags("Users");

        g.MapGet("/me", GetMeAsync).Produces<UserProfileResponse>();
        g.MapPatch("/me", UpdateMeAsync)
            .AddEndpointFilter<ValidationFilter<UpdateProfileRequest>>()
            .Produces<UserProfileResponse>().ProducesValidationProblem();
        g.MapDelete("/me", DeleteMeAsync)
            .AddEndpointFilter<ValidationFilter<DeleteAccountRequest>>()
            .RequireRateLimiting(RateLimitPolicies.Login)
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status400BadRequest);

        return g;
    }

    private static async Task<IResult> GetMeAsync(ClaimsPrincipal principal, AppDbContext db, CancellationToken ct)
    {
        Guid me = principal.GetUserId();
        var profile = await db.Users.AsNoTracking()
            .Where(u => u.Id == me)
            .Select(u => new UserProfileResponse(u.Id, u.Email!, u.Profile!.DisplayName, u.EmailConfirmed, u.CreatedUtc))
            .FirstOrDefaultAsync(ct);
        return profile is null ? Results.NotFound() : Results.Ok(profile);
    }

    private static async Task<IResult> UpdateMeAsync(UpdateProfileRequest request, ClaimsPrincipal principal, AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        string? name = TextRules.NormalizeName(request.DisplayName, ContractLimits.DisplayNameMaxLength);
        if (name is null)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["displayName"] = ["Nombre no válido."] });
        }

        Guid me = principal.GetUserId();
        var profile = await db.Profiles.FirstOrDefaultAsync(p => p.UserId == me, ct);
        if (profile is null)
        {
            return Results.NotFound();
        }

        profile.DisplayName = name;
        profile.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        return await GetMeAsync(principal, db, ct);
    }

    /// <summary>Re-authenticates with the password, then erases the account and its remote data.</summary>
    private static async Task<IResult> DeleteMeAsync(
        [FromBody] DeleteAccountRequest request,
        ClaimsPrincipal principal,
        UserManager<AppUser> users,
        AppDbContext db,
        IObjectStorage storage,
        AuditLogger audit,
        ILoggerFactory loggerFactory,
        CancellationToken ct)
    {
        Guid me = principal.GetUserId();
        var user = await users.FindByIdAsync(me.ToString());
        if (user is null)
        {
            return Results.NotFound();
        }

        if (!await users.CheckPasswordAsync(user, request.Password))
        {
            await users.AccessFailedAsync(user);
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid password", detail: "Contraseña incorrecta.");
        }

        // Collect every storage object that will become unreachable.
        var objects = await db.Photos.AsNoTracking()
            .Where(p => p.UploaderId == me || p.Album!.OwnerId == me)
            .Select(p => new { p.QuarantineKey, p.ContentKey, p.ThumbnailKey })
            .ToListAsync(ct);

        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await db.Albums.Where(a => a.OwnerId == me).ExecuteDeleteAsync(ct);
            await db.Photos.Where(p => p.UploaderId == me).ExecuteDeleteAsync(ct);
            await db.Invitations.Where(i => i.CreatedByUserId == me).ExecuteDeleteAsync(ct);
            await db.AlbumMembers.Where(m => m.UserId == me).ExecuteDeleteAsync(ct);
            await db.RefreshSessions.Where(s => s.UserId == me).ExecuteDeleteAsync(ct);
            await db.Profiles.Where(p => p.UserId == me).ExecuteDeleteAsync(ct);
            var deleted = await users.DeleteAsync(user);
            if (!deleted.Succeeded)
            {
                return Results.Problem(statusCode: StatusCodes.Status500InternalServerError, title: "Account deletion failed");
            }

            await tx.CommitAsync(ct);
        }

        var logger = loggerFactory.CreateLogger("ReelUs.Users");
        foreach (var o in objects)
        {
            await DeleteQuietlyAsync(storage, StorageArea.Quarantine, o.QuarantineKey, logger);
            await DeleteQuietlyAsync(storage, StorageArea.Published, o.ContentKey, logger);
            await DeleteQuietlyAsync(storage, StorageArea.Published, o.ThumbnailKey, logger);
        }

        await audit.WriteAsync(AuditEvents.AccountDeleted, me, null, null, ct);
        return Results.NoContent();
    }

    internal static async Task DeleteQuietlyAsync(IObjectStorage storage, StorageArea area, string? key, ILogger logger)
    {
        if (key is null) return;
        try
        {
            await storage.DeleteAsync(area, key, CancellationToken.None);
        }
        catch (Exception ex)
        {
            // Orphans are removed later by the reconciliation job.
            logger.LogWarning(ex, "Storage object deletion deferred to reconciliation");
        }
    }
}
