using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.EntityFrameworkCore;
using ReelUs.Api.Persistence;
using ReelUs.Contracts;

namespace ReelUs.Api.Security;

/// <summary>Resource for resource-based authorization: the album and the caller's membership (from the DB).</summary>
public sealed record AlbumAccess(Guid AlbumId, Guid OwnerId, string Name, AlbumRole? CallerRole);

public static class AlbumOperations
{
    /// <summary>View album, members and photos.</summary>
    public static readonly OperationAuthorizationRequirement Read = new() { Name = nameof(Read) };

    /// <summary>Upload photos.</summary>
    public static readonly OperationAuthorizationRequirement Contribute = new() { Name = nameof(Contribute) };

    /// <summary>Rename, delete, invite, revoke invitations, remove members, delete any photo.</summary>
    public static readonly OperationAuthorizationRequirement Manage = new() { Name = nameof(Manage) };
}

/// <summary>
/// The role always comes from the database membership row — never from the client or the token.
/// </summary>
public sealed class AlbumAuthorizationHandler : AuthorizationHandler<OperationAuthorizationRequirement, AlbumAccess>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, OperationAuthorizationRequirement requirement, AlbumAccess resource)
    {
        if (resource.CallerRole is null)
        {
            return Task.CompletedTask; // not a member: never succeeds
        }

        bool allowed = requirement.Name switch
        {
            nameof(AlbumOperations.Read) => true,
            nameof(AlbumOperations.Contribute) => true,
            nameof(AlbumOperations.Manage) => resource.CallerRole == AlbumRole.Owner,
            _ => false,
        };

        if (allowed)
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}

public enum AccessResult
{
    Allowed,

    /// <summary>Album does not exist OR caller is not a member: indistinguishable → 404.</summary>
    NotFound,

    /// <summary>Caller is a member but lacks the role → 403.</summary>
    Forbidden,
}

public sealed class AlbumAccessService(AppDbContext db, IAuthorizationService authorization, AuditLogger audit)
{
    public async Task<(AccessResult Result, AlbumAccess? Access)> AuthorizeAsync(
        System.Security.Claims.ClaimsPrincipal user,
        Guid albumId,
        OperationAuthorizationRequirement operation,
        CancellationToken cancellationToken)
    {
        Guid userId = user.GetUserId();
        var access = await db.Albums.AsNoTracking()
            .Where(a => a.Id == albumId)
            .Select(a => new AlbumAccess(
                a.Id,
                a.OwnerId,
                a.Name,
                a.Members.Where(m => m.UserId == userId).Select(m => (AlbumRole?)m.Role).FirstOrDefault()))
            .FirstOrDefaultAsync(cancellationToken);

        if (access?.CallerRole is null)
        {
            if (access is not null)
            {
                await audit.WriteAsync(AuditEvents.AccessDenied, userId, albumId, $"non-member:{operation.Name}", cancellationToken);
            }

            return (AccessResult.NotFound, null);
        }

        var result = await authorization.AuthorizeAsync(user, access, operation);
        if (!result.Succeeded)
        {
            await audit.WriteAsync(AuditEvents.AccessDenied, userId, albumId, $"role:{operation.Name}", cancellationToken);
            return (AccessResult.Forbidden, access);
        }

        return (AccessResult.Allowed, access);
    }
}
