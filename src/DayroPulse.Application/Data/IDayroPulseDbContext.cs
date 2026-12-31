using DayroPulse.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace DayroPulse.Application.Data;

/// <summary>
/// Persistence boundary for Dayro Pulse Application services.
/// </summary>
public interface IDayroPulseDbContext
{
    DbSet<UserAccount> Users { get; }
    DbSet<TaskGroup> TaskGroups { get; }
    DbSet<GroupMembership> GroupMemberships { get; }
    DbSet<GroupTrack> GroupTracks { get; }
    DbSet<GroupCycle> GroupCycles { get; }
    DbSet<TaskItem> Tasks { get; }
    DbSet<TaskAssignment> TaskAssignments { get; }
    DbSet<TaskComment> TaskComments { get; }
    DbSet<GroupAiMemoryItem> GroupAiMemories { get; }
    DbSet<PersonalAiMessage> PersonalAiMessages { get; }
    DbSet<AgentActionProposal> AgentActionProposals { get; }
    DbSet<ActivityLog> ActivityLogs { get; }
    DbSet<Notification> Notifications { get; }
    DbSet<GroupWebhook> GroupWebhooks { get; }
    DbSet<PersonalAccessToken> PersonalAccessTokens { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
