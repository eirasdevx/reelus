using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ReelUs.Api.Features.Albums;
using ReelUs.Api.Infrastructure;
using ReelUs.Api.Middleware;
using ReelUs.Api.Persistence;
using ReelUs.Api.Persistence.Entities;
using ReelUs.Api.Security;
using ReelUs.Contracts;
using ReelUs.Core.Validation;

namespace ReelUs.Api.Features.Invitations;

/// <summary>
/// Invitation tokens: 256-bit CSPRNG, stored only as SHA-256, expiring, revocable, single-use,
/// consumed atomically, bound to one album, and independent from the album id.
/// </summary>
public static class InvitationEndpoints
{
    private const string GenericInvalid = "La invitación no es válida o ha caducado.";

    public static RouteGroupBuilder MapInvitationEndpoints(this RouteGroupBuilder api)
    {
        var albums = api.MapGroup("/albums/{albumId:guid}/invitations").WithTags("Invitations");
        albums.MapPost("/", CreateAsync)
            .AddEndpointFilter<ValidationFilter<CreateInvitationRequest>>()
            .RequireRateLimiting(RateLimitPolicies.InvitationCreate)
            .Produces<InvitationCreatedResponse>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status403Forbidden);
        albums.MapGet("/", ListAsync).Produces<List<InvitationResponse>>();
        albums.MapDelete("/{invitationId:guid}", RevokeAsync).Produces(StatusCodes.Status204NoContent);

        api.MapPost("/invitations/accept", AcceptAsync)
            .WithTags("Invitations")
            .AddEndpointFilter<ValidationFilter<AcceptInvitationRequest>>()
            .RequireRateLimiting(RateLimitPolicies.InvitationAccept)
            .Produces<AcceptInvitationResponse>().ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);

        return api;
    }

    private static async Task<IResult> CreateAsync(
        Guid albumId, [FromBody] CreateInvitationRequest request, ClaimsPrincipal principal, AppDbContext db,
        AlbumAccessService access, IOptions<QuotaOptions> quotas, TimeProvider clock, AuditLogger audit, CancellationToken ct)
    {
        var (result, _) = await access.AuthorizeAsync(principal, albumId, AlbumOperations.Manage, ct);
        if (result != AccessResult.Allowed) return AlbumEndpoints.ToProblem(result);

        var q = quotas.Value;
        var now = clock.GetUtcNow().UtcDateTime;
        int active = await db.Invitations.CountAsync(i => i.AlbumId == albumId && i.ConsumedUtc == null && i.RevokedUtc == null && i.ExpiresUtc > now, ct);
        if (active >= q.MaxActiveInvitationsPerAlbum)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Quota exceeded", detail: "Demasiadas invitaciones activas. Revoca alguna antes de crear otra.");
        }

        int hours = Math.Clamp(request.ExpiresInHours ?? q.DefaultInvitationHours, 1, q.MaxInvitationHours);
        string token = SecureTokens.Create();
        var invitation = new AlbumInvitation
        {
            Id = Guid.NewGuid(),
            AlbumId = albumId,
            CreatedByUserId = principal.GetUserId(),
            TokenHash = SecureTokens.Hash(token),
            CreatedUtc = now,
            ExpiresUtc = now.AddHours(hours),
        };
        db.Invitations.Add(invitation);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(AuditEvents.InvitationCreated, invitation.CreatedByUserId, albumId, $"invitation:{invitation.Id:D}", ct);

        // The raw token is returned exactly once and never stored or logged.
        return Results.Created($"/api/v1/albums/{albumId:D}/invitations/{invitation.Id:D}",
            new InvitationCreatedResponse(invitation.Id, token, invitation.ExpiresUtc));
    }

    private static async Task<IResult> ListAsync(Guid albumId, ClaimsPrincipal principal, AppDbContext db, AlbumAccessService access, TimeProvider clock, CancellationToken ct)
    {
        var (result, _) = await access.AuthorizeAsync(principal, albumId, AlbumOperations.Manage, ct);
        if (result != AccessResult.Allowed) return AlbumEndpoints.ToProblem(result);

        var now = clock.GetUtcNow().UtcDateTime;
        var list = await db.Invitations.AsNoTracking()
            .Where(i => i.AlbumId == albumId)
            .OrderByDescending(i => i.CreatedUtc)
            .Take(100)
            .Select(i => new { i.Id, i.CreatedUtc, i.ExpiresUtc, i.ConsumedUtc, i.RevokedUtc })
            .ToListAsync(ct);

        return Results.Ok(list.Select(i => new InvitationResponse(
            i.Id, i.CreatedUtc, i.ExpiresUtc,
            i.ConsumedUtc is not null ? InvitationStatus.Consumed
            : i.RevokedUtc is not null ? InvitationStatus.Revoked
            : i.ExpiresUtc <= now ? InvitationStatus.Expired
            : InvitationStatus.Active)).ToList());
    }

    private static async Task<IResult> RevokeAsync(
        Guid albumId, Guid invitationId, ClaimsPrincipal principal, AppDbContext db, AlbumAccessService access,
        TimeProvider clock, AuditLogger audit, CancellationToken ct)
    {
        var (result, _) = await access.AuthorizeAsync(principal, albumId, AlbumOperations.Manage, ct);
        if (result != AccessResult.Allowed) return AlbumEndpoints.ToProblem(result);

        // The invitation must belong to THIS album (no cross-album revocation).
        bool exists = await db.Invitations.AnyAsync(i => i.Id == invitationId && i.AlbumId == albumId, ct);
        if (!exists) return AlbumEndpoints.ToProblem(AccessResult.NotFound);

        await db.Invitations
            .Where(i => i.Id == invitationId && i.AlbumId == albumId && i.RevokedUtc == null && i.ConsumedUtc == null)
            .ExecuteUpdateAsync(u => u.SetProperty(i => i.RevokedUtc, clock.GetUtcNow().UtcDateTime), ct);
        await audit.WriteAsync(AuditEvents.InvitationRevoked, principal.GetUserId(), albumId, $"invitation:{invitationId:D}", ct);
        return Results.NoContent();
    }

    private static async Task<IResult> AcceptAsync(
        AcceptInvitationRequest request, ClaimsPrincipal principal, AppDbContext db, IOptions<QuotaOptions> quotas,
        TimeProvider clock, AuditLogger audit, CancellationToken ct)
    {
        Guid me = principal.GetUserId();
        if (!InvitationTokenFormat.IsWellFormed(request.Token))
        {
            await audit.WriteAsync(AuditEvents.InvitationRejected, me, null, "malformed", ct);
            return Invalid();
        }

        string hash = SecureTokens.Hash(request.Token);
        var now = clock.GetUtcNow().UtcDateTime;

        var candidate = await db.Invitations.AsNoTracking()
            .Where(i => i.TokenHash == hash)
            .Select(i => new { i.Id, i.AlbumId, i.CreatedByUserId, AlbumName = i.Album!.Name })
            .FirstOrDefaultAsync(ct);
        if (candidate is null)
        {
            await audit.WriteAsync(AuditEvents.InvitationRejected, me, null, "unknown", ct);
            return Invalid();
        }

        if (await db.AlbumMembers.AnyAsync(m => m.AlbumId == candidate.AlbumId && m.UserId == me, ct))
        {
            // Already a member: do not burn the invitation.
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Conflict", detail: "Ya eres miembro de este álbum.");
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        // Atomic, single-use consumption: concurrent requests cannot both succeed.
        int consumed = await db.Invitations
            .Where(i => i.Id == candidate.Id && i.ConsumedUtc == null && i.RevokedUtc == null && i.ExpiresUtc > now)
            .ExecuteUpdateAsync(u => u.SetProperty(i => i.ConsumedUtc, now).SetProperty(i => i.ConsumedByUserId, me), ct);
        if (consumed == 0)
        {
            await tx.RollbackAsync(ct);
            await audit.WriteAsync(AuditEvents.InvitationRejected, me, candidate.AlbumId, "expired_revoked_or_used", ct);
            return Invalid();
        }

        // The creator must still be the album owner at acceptance time.
        bool creatorStillOwner = await db.AlbumMembers.AnyAsync(
            m => m.AlbumId == candidate.AlbumId && m.UserId == candidate.CreatedByUserId && m.Role == AlbumRole.Owner, ct);
        int members = await db.AlbumMembers.CountAsync(m => m.AlbumId == candidate.AlbumId, ct);
        if (!creatorStillOwner || members >= quotas.Value.MaxMembersPerAlbum)
        {
            await tx.RollbackAsync(ct);
            await audit.WriteAsync(AuditEvents.InvitationRejected, me, candidate.AlbumId, creatorStillOwner ? "album_full" : "creator_not_owner", ct);
            return creatorStillOwner
                ? Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Album full", detail: "El álbum ha alcanzado el máximo de miembros.")
                : Invalid();
        }

        db.AlbumMembers.Add(new AlbumMember { AlbumId = candidate.AlbumId, UserId = me, Role = AlbumRole.Member, JoinedUtc = now });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        await audit.WriteAsync(AuditEvents.MemberJoined, me, candidate.AlbumId, $"invitation:{candidate.Id:D}", ct);
        return Results.Ok(new AcceptInvitationResponse(candidate.AlbumId, candidate.AlbumName));
    }

    private static IResult Invalid() =>
        Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Invalid invitation", detail: GenericInvalid);
}
