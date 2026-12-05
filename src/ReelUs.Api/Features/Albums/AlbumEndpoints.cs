using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ReelUs.Api.Features.Users;
using ReelUs.Api.Infrastructure;
using ReelUs.Api.Infrastructure.Storage;
using ReelUs.Api.Middleware;
using ReelUs.Api.Persistence;
using ReelUs.Api.Persistence.Entities;
using ReelUs.Api.Security;
using ReelUs.Contracts;
using ReelUs.Core.Validation;

namespace ReelUs.Api.Features.Albums;

public static class AlbumEndpoints
{
    public static RouteGroupBuilder MapAlbumEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/albums").WithTags("Albums");

        g.MapGet("/", ListAsync).Produces<List<AlbumResponse>>();
        g.MapPost("/", CreateAsync).AddEndpointFilter<ValidationFilter<CreateAlbumRequest>>()
            .Produces<AlbumResponse>(StatusCodes.Status201Created).ProducesValidationProblem().ProducesProblem(StatusCodes.Status409Conflict);
        g.MapGet("/{albumId:guid}", GetAsync).Produces<AlbumResponse>().ProducesProblem(StatusCodes.Status404NotFound);
        g.MapPatch("/{albumId:guid}", UpdateAsync).AddEndpointFilter<ValidationFilter<UpdateAlbumRequest>>()
            .Produces<AlbumResponse>().ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);
        g.MapDelete("/{albumId:guid}", DeleteAsync)
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);

        g.MapGet("/{albumId:guid}/members", ListMembersAsync).Produces<List<MemberResponse>>();
        g.MapDelete("/{albumId:guid}/members/{memberId:guid}", RemoveMemberAsync)
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);
        g.MapPost("/{albumId:guid}/leave", LeaveAsync)
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status409Conflict);

        return g;
    }

    internal static IResult ToProblem(AccessResult result) => result switch
    {
        AccessResult.Forbidden => Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Forbidden", detail: "No tienes permiso para realizar esta acción."),
        _ => Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Not found", detail: "No encontrado."),
    };

    internal static IQueryable<AlbumResponse> Project(IQueryable<AlbumMember> memberships) =>
        memberships.Select(m => new AlbumResponse(
            m.Album!.Id,
            m.Album.Name,
            m.Role,
            m.Album.Owner!.Profile!.DisplayName,
            m.Album.Members.Count,
            m.Album.Photos.Count(p => p.Status == PhotoStatus.Published),
            m.Album.CreatedUtc,
            m.Album.UpdatedUtc));

    private static async Task<IResult> ListAsync(ClaimsPrincipal principal, AppDbContext db, CancellationToken ct)
    {
        Guid me = principal.GetUserId();
        var albums = await Project(db.AlbumMembers.AsNoTracking().Where(m => m.UserId == me)).ToListAsync(ct);
        return Results.Ok(albums.OrderByDescending(a => a.UpdatedUtc).ToList());
    }

    private static async Task<IResult> CreateAsync(
        CreateAlbumRequest request, ClaimsPrincipal principal, AppDbContext db, TimeProvider clock,
        IOptions<QuotaOptions> quotas, AuditLogger audit, CancellationToken ct)
    {
        string? name = TextRules.NormalizeName(request.Name, ContractLimits.AlbumNameMaxLength);
        if (name is null)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Nombre no válido."] });
        }

        Guid me = principal.GetUserId();
        if (await db.Albums.CountAsync(a => a.OwnerId == me, ct) >= quotas.Value.MaxOwnedAlbumsPerUser)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Quota exceeded", detail: "Has alcanzado el máximo de álbumes.");
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var album = new SharedAlbum { Id = Guid.NewGuid(), Name = name, OwnerId = me, CreatedUtc = now, UpdatedUtc = now };
        album.Members.Add(new AlbumMember { AlbumId = album.Id, UserId = me, Role = AlbumRole.Owner, JoinedUtc = now });
        db.Albums.Add(album);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(AuditEvents.AlbumCreated, me, album.Id, null, ct);

        var response = await Project(db.AlbumMembers.AsNoTracking().Where(m => m.AlbumId == album.Id && m.UserId == me)).FirstAsync(ct);
        return Results.Created($"/api/v1/albums/{album.Id:D}", response);
    }

    private static async Task<IResult> GetAsync(Guid albumId, ClaimsPrincipal principal, AppDbContext db, AlbumAccessService access, CancellationToken ct)
    {
        var (result, _) = await access.AuthorizeAsync(principal, albumId, AlbumOperations.Read, ct);
        if (result != AccessResult.Allowed) return ToProblem(result);

        Guid me = principal.GetUserId();
        var album = await Project(db.AlbumMembers.AsNoTracking().Where(m => m.AlbumId == albumId && m.UserId == me)).FirstAsync(ct);
        return Results.Ok(album);
    }

    private static async Task<IResult> UpdateAsync(
        Guid albumId, UpdateAlbumRequest request, ClaimsPrincipal principal, AppDbContext db,
        AlbumAccessService access, TimeProvider clock, CancellationToken ct)
    {
        var (result, _) = await access.AuthorizeAsync(principal, albumId, AlbumOperations.Manage, ct);
        if (result != AccessResult.Allowed) return ToProblem(result);

        string? name = TextRules.NormalizeName(request.Name, ContractLimits.AlbumNameMaxLength);
        if (name is null)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Nombre no válido."] });
        }

        // Only Name is mutable. OwnerId and memberships are never touched by this endpoint.
        await db.Albums.Where(a => a.Id == albumId)
            .ExecuteUpdateAsync(u => u.SetProperty(a => a.Name, name).SetProperty(a => a.UpdatedUtc, clock.GetUtcNow().UtcDateTime), ct);

        Guid me = principal.GetUserId();
        return Results.Ok(await Project(db.AlbumMembers.AsNoTracking().Where(m => m.AlbumId == albumId && m.UserId == me)).FirstAsync(ct));
    }

    private static async Task<IResult> DeleteAsync(
        Guid albumId, ClaimsPrincipal principal, AppDbContext db, AlbumAccessService access,
        IObjectStorage storage, AuditLogger audit, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        var (result, _) = await access.AuthorizeAsync(principal, albumId, AlbumOperations.Manage, ct);
        if (result != AccessResult.Allowed) return ToProblem(result);

        var objects = await db.Photos.AsNoTracking().Where(p => p.AlbumId == albumId)
            .Select(p => new { p.QuarantineKey, p.ContentKey, p.ThumbnailKey }).ToListAsync(ct);

        await db.Albums.Where(a => a.Id == albumId).ExecuteDeleteAsync(ct); // cascades members/invitations/photos

        var logger = loggerFactory.CreateLogger("ReelUs.Albums");
        foreach (var o in objects)
        {
            await UserEndpoints.DeleteQuietlyAsync(storage, StorageArea.Quarantine, o.QuarantineKey, logger);
            await UserEndpoints.DeleteQuietlyAsync(storage, StorageArea.Published, o.ContentKey, logger);
            await UserEndpoints.DeleteQuietlyAsync(storage, StorageArea.Published, o.ThumbnailKey, logger);
        }

        await audit.WriteAsync(AuditEvents.AlbumDeleted, principal.GetUserId(), albumId, null, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> ListMembersAsync(Guid albumId, ClaimsPrincipal principal, AppDbContext db, AlbumAccessService access, CancellationToken ct)
    {
        var (result, _) = await access.AuthorizeAsync(principal, albumId, AlbumOperations.Read, ct);
        if (result != AccessResult.Allowed) return ToProblem(result);

        Guid me = principal.GetUserId();
        // Only display names are exposed — never other members' emails.
        var members = await db.AlbumMembers.AsNoTracking()
            .Where(m => m.AlbumId == albumId)
            .OrderBy(m => m.Role).ThenBy(m => m.JoinedUtc)
            .Select(m => new MemberResponse(m.UserId, m.User!.Profile!.DisplayName, m.Role, m.JoinedUtc, m.UserId == me))
            .ToListAsync(ct);
        return Results.Ok(members);
    }

    private static async Task<IResult> RemoveMemberAsync(
        Guid albumId, Guid memberId, ClaimsPrincipal principal, AppDbContext db, AlbumAccessService access,
        AuditLogger audit, TimeProvider clock, CancellationToken ct)
    {
        var (result, album) = await access.AuthorizeAsync(principal, albumId, AlbumOperations.Manage, ct);
        if (result != AccessResult.Allowed) return ToProblem(result);

        if (memberId == album!.OwnerId)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Conflict", detail: "El propietario no puede ser expulsado.");
        }

        int removed = await db.AlbumMembers.Where(m => m.AlbumId == albumId && m.UserId == memberId && m.Role != AlbumRole.Owner).ExecuteDeleteAsync(ct);
        if (removed == 0)
        {
            return ToProblem(AccessResult.NotFound);
        }

        await db.Albums.Where(a => a.Id == albumId).ExecuteUpdateAsync(u => u.SetProperty(a => a.UpdatedUtc, clock.GetUtcNow().UtcDateTime), ct);
        await audit.WriteAsync(AuditEvents.MemberRemoved, principal.GetUserId(), albumId, $"member:{memberId:D}", ct);
        return Results.NoContent();
    }

    private static async Task<IResult> LeaveAsync(Guid albumId, ClaimsPrincipal principal, AppDbContext db, AlbumAccessService access, AuditLogger audit, CancellationToken ct)
    {
        var (result, album) = await access.AuthorizeAsync(principal, albumId, AlbumOperations.Read, ct);
        if (result != AccessResult.Allowed) return ToProblem(result);

        if (album!.CallerRole == AlbumRole.Owner)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Conflict",
                detail: "El propietario no puede abandonar el álbum. Elimínalo si ya no lo necesitas.");
        }

        Guid me = principal.GetUserId();
        await db.AlbumMembers.Where(m => m.AlbumId == albumId && m.UserId == me && m.Role == AlbumRole.Member).ExecuteDeleteAsync(ct);
        await audit.WriteAsync(AuditEvents.MemberLeft, me, albumId, null, ct);
        return Results.NoContent();
    }
}
