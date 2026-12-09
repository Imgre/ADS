using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Web.Security;

public sealed class AuthDbContext(DbContextOptions<AuthDbContext> options)
    : IdentityDbContext<IdentityUser, IdentityRole, string>(options)
{
    public DbSet<SecurityAuditEvent> SecurityAuditEvents => Set<SecurityAuditEvent>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<SecurityAuditEvent>(entity =>
        {
            entity.ToTable("SecurityAuditEvents");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.OccurredAtUtc).HasColumnType("TEXT").IsRequired();
            entity.Property(item => item.ActorUserId).HasMaxLength(64);
            entity.Property(item => item.ActorUsername).HasMaxLength(64).IsRequired();
            entity.Property(item => item.EventType).HasMaxLength(64).IsRequired();
            entity.Property(item => item.TargetUserId).HasMaxLength(64);
            entity.Property(item => item.TargetUsername).HasMaxLength(64);
            entity.Property(item => item.Details).HasMaxLength(500);
            entity.Property(item => item.RemoteAddress).HasMaxLength(64);
            entity.Property(item => item.UserAgent).HasMaxLength(256);
            entity.HasIndex(item => item.OccurredAtUtc);
            entity.HasIndex(item => item.EventType);
            entity.HasIndex(item => item.ActorUsername);
        });
    }
}
