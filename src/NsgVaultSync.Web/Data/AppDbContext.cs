using Microsoft.EntityFrameworkCore;

namespace NsgVaultSync.Web.Data;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<UserSession> Sessions => Set<UserSession>();
    public DbSet<SyncSettings> Settings => Set<SyncSettings>();
    public DbSet<SyncRun> Runs => Set<SyncRun>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<User>(e =>
        {
            e.HasIndex(u => u.UserName).IsUnique();
            e.HasIndex(u => u.ExternalSubject);
        });

        modelBuilder.Entity<UserSession>(e =>
        {
            e.HasIndex(s => s.IdentitySessionId);
            e.HasOne(s => s.User).WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SyncSettings>(e => e.Property(s => s.Id).ValueGeneratedNever());

        modelBuilder.Entity<SyncRun>(e => e.HasIndex(r => r.StartedUtc));
    }
}
