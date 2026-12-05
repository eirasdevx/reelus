using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using ReelUs.Api.Persistence.Entities;
using ReelUs.Contracts;

namespace ReelUs.Api.Persistence;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<AppUser, IdentityRole<Guid>, Guid>(options), IDataProtectionKeyContext
{
    public DbSet<UserProfile> Profiles => Set<UserProfile>();
    public DbSet<SharedAlbum> Albums => Set<SharedAlbum>();
    public DbSet<AlbumMember> AlbumMembers => Set<AlbumMember>();
    public DbSet<AlbumInvitation> Invitations => Set<AlbumInvitation>();
    public DbSet<SharedPhoto> Photos => Set<SharedPhoto>();
    public DbSet<RefreshSession> RefreshSessions => Set<RefreshSession>();
    public DbSet<SecurityAuditEvent> AuditEvents => Set<SecurityAuditEvent>();
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<AppUser>(e =>
        {
            e.HasOne(u => u.Profile).WithOne(p => p.User).HasForeignKey<UserProfile>(p => p.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<UserProfile>(e =>
        {
            e.ToTable("UserProfiles");
            e.HasKey(p => p.UserId);
            e.Property(p => p.DisplayName).HasMaxLength(ContractLimits.DisplayNameMaxLength).IsRequired();
        });

        builder.Entity<SharedAlbum>(e =>
        {
            e.ToTable("SharedAlbums");
            e.HasKey(a => a.Id);
            e.Property(a => a.Id).ValueGeneratedNever();
            e.Property(a => a.Name).HasMaxLength(ContractLimits.AlbumNameMaxLength).IsRequired();
            e.HasOne(a => a.Owner).WithMany().HasForeignKey(a => a.OwnerId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(a => a.OwnerId);
        });

        builder.Entity<AlbumMember>(e =>
        {
            e.ToTable("AlbumMembers");
            e.HasKey(m => new { m.AlbumId, m.UserId });
            e.Property(m => m.Role).HasConversion<int>();
            e.HasOne(m => m.Album).WithMany(a => a.Members).HasForeignKey(m => m.AlbumId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(m => m.User).WithMany().HasForeignKey(m => m.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(m => m.UserId);
        });

        builder.Entity<AlbumInvitation>(e =>
        {
            e.ToTable("AlbumInvitations");
            e.HasKey(i => i.Id);
            e.Property(i => i.Id).ValueGeneratedNever();
            e.Property(i => i.TokenHash).HasMaxLength(64).IsFixedLength().IsRequired();
            e.HasIndex(i => i.TokenHash).IsUnique();
            e.HasIndex(i => new { i.AlbumId, i.ExpiresUtc });
            e.HasOne(i => i.Album).WithMany(a => a.Invitations).HasForeignKey(i => i.AlbumId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(i => i.CreatedBy).WithMany().HasForeignKey(i => i.CreatedByUserId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<SharedPhoto>(e =>
        {
            e.ToTable("SharedPhotos");
            e.HasKey(p => p.Id);
            e.Property(p => p.Id).ValueGeneratedNever();
            e.Property(p => p.Status).HasConversion<int>();
            e.Property(p => p.QuarantineKey).HasMaxLength(200);
            e.Property(p => p.ContentKey).HasMaxLength(200);
            e.Property(p => p.ThumbnailKey).HasMaxLength(200);
            e.Property(p => p.RejectionReason).HasMaxLength(64);
            e.HasIndex(p => new { p.AlbumId, p.UploaderId, p.ClientUploadId }).IsUnique();
            e.HasIndex(p => new { p.AlbumId, p.Status, p.CreatedUtc });
            e.HasIndex(p => new { p.UploaderId, p.Status });
            e.HasOne(p => p.Album).WithMany(a => a.Photos).HasForeignKey(p => p.AlbumId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(p => p.Uploader).WithMany().HasForeignKey(p => p.UploaderId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<RefreshSession>(e =>
        {
            e.ToTable("RefreshSessions");
            e.HasKey(s => s.Id);
            e.Property(s => s.Id).ValueGeneratedNever();
            e.Property(s => s.TokenHash).HasMaxLength(64).IsFixedLength().IsRequired();
            e.Property(s => s.RevocationReason).HasMaxLength(64);
            e.HasIndex(s => s.TokenHash).IsUnique();
            e.HasIndex(s => s.FamilyId);
            e.HasIndex(s => s.UserId);
            e.HasOne(s => s.User).WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<SecurityAuditEvent>(e =>
        {
            e.ToTable("SecurityAuditEvents");
            e.HasKey(a => a.Id);
            e.Property(a => a.EventType).HasMaxLength(64).IsRequired();
            e.Property(a => a.Detail).HasMaxLength(256);
            e.HasIndex(a => a.OccurredUtc);
            e.HasIndex(a => new { a.UserId, a.OccurredUtc });
        });
    }
}

/// <summary>Design-time factory for `dotnet ef`. Uses a placeholder connection string; never connects.</summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=design-time-only;Database=reelus")
            .Options;
        return new AppDbContext(options);
    }
}
