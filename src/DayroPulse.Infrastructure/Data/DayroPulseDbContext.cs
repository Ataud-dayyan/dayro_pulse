using DayroPulse.Application.Data;
using DayroPulse.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace DayroPulse.Infrastructure.Data;

/// <summary>
/// EF Core 10 DbContext for Dayro Pulse (SQLite locally, Neon PostgreSQL in production).
/// </summary>
public class DayroPulseDbContext(DbContextOptions<DayroPulseDbContext> options)
    : DbContext(options), IDayroPulseDbContext
{
    public DbSet<UserAccount> Users => Set<UserAccount>();
    public DbSet<TaskGroup> TaskGroups => Set<TaskGroup>();
    public DbSet<GroupMembership> GroupMemberships => Set<GroupMembership>();
    public DbSet<GroupTrack> GroupTracks => Set<GroupTrack>();
    public DbSet<GroupCycle> GroupCycles => Set<GroupCycle>();
    public DbSet<TaskItem> Tasks => Set<TaskItem>();
    public DbSet<TaskAssignment> TaskAssignments => Set<TaskAssignment>();
    public DbSet<TaskComment> TaskComments => Set<TaskComment>();
    public DbSet<GroupAiMemoryItem> GroupAiMemories => Set<GroupAiMemoryItem>();
    public DbSet<PersonalAiMessage> PersonalAiMessages => Set<PersonalAiMessage>();
    public DbSet<AgentActionProposal> AgentActionProposals => Set<AgentActionProposal>();
    public DbSet<ActivityLog> ActivityLogs => Set<ActivityLog>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<GroupWebhook> GroupWebhooks => Set<GroupWebhook>();
    public DbSet<PersonalAccessToken> PersonalAccessTokens => Set<PersonalAccessToken>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<UserAccount>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Username).IsUnique();
            e.HasIndex(x => x.Email).IsUnique();
            e.Property(x => x.Username).HasMaxLength(64).IsRequired();
            e.Property(x => x.Email).HasMaxLength(256).IsRequired();
            e.Property(x => x.DisplayName).HasMaxLength(160).IsRequired();
            e.Property(x => x.PreferredTheme).HasMaxLength(32);
        });

        modelBuilder.Entity<TaskGroup>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.JoinCode).IsUnique();
            e.HasIndex(x => x.CreatedByUserId);
            e.Property(x => x.Name).HasMaxLength(120).IsRequired();
            e.Property(x => x.JoinCode).HasMaxLength(24).IsRequired();
            e.Property(x => x.AccentColor).HasMaxLength(16);
        });

        modelBuilder.Entity<GroupMembership>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.TaskGroupId, x.UserId }).IsUnique();
            e.HasOne(x => x.TaskGroup).WithMany(g => g.Memberships).HasForeignKey(x => x.TaskGroupId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.User).WithMany(u => u.Memberships).HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<GroupTrack>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.TaskGroupId, x.Name }).IsUnique();
            e.HasOne(x => x.TaskGroup).WithMany(g => g.Tracks).HasForeignKey(x => x.TaskGroupId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<GroupCycle>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasOne(x => x.TaskGroup).WithMany(g => g.Cycles).HasForeignKey(x => x.TaskGroupId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TaskItem>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.TaskGroupId, x.Status });
            e.HasIndex(x => x.DueDateUtc);
            e.Property(x => x.Title).HasMaxLength(240).IsRequired();
            e.HasOne(x => x.TaskGroup).WithMany(g => g.Tasks).HasForeignKey(x => x.TaskGroupId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Track).WithMany().HasForeignKey(x => x.TrackId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Cycle).WithMany().HasForeignKey(x => x.CycleId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.CreatedBy).WithMany().HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TaskAssignment>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.TaskItemId, x.UserId }).IsUnique();
            e.HasOne(x => x.TaskItem).WithMany(t => t.Assignments).HasForeignKey(x => x.TaskItemId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TaskComment>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Body).HasMaxLength(4000).IsRequired();
            e.HasOne(x => x.TaskItem).WithMany(t => t.Comments).HasForeignKey(x => x.TaskItemId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Author).WithMany().HasForeignKey(x => x.AuthorUserId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<GroupAiMemoryItem>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.TaskGroupId, x.IsPinned, x.CreatedAtUtc });
            e.Property(x => x.Content).HasMaxLength(600).IsRequired();
            e.HasOne(x => x.TaskGroup).WithMany(g => g.AiMemories).HasForeignKey(x => x.TaskGroupId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PersonalAiMessage>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.TaskGroupId, x.UserId, x.CreatedAtUtc });
        });

        modelBuilder.Entity<AgentActionProposal>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.TaskGroupId, x.RequestedByUserId, x.Status });
        });

        modelBuilder.Entity<ActivityLog>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.TaskGroupId, x.TimestampUtc });
        });

        modelBuilder.Entity<Notification>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.UserId, x.IsRead });
        });

        modelBuilder.Entity<GroupWebhook>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasOne(x => x.TaskGroup).WithMany(g => g.Webhooks).HasForeignKey(x => x.TaskGroupId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PersonalAccessToken>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasOne(x => x.User).WithMany(u => u.PersonalAccessTokens).HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
