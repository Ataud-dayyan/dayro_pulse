using DayroPulse.Core.Enums;

namespace DayroPulse.Core.Entities;

/// <summary>
/// Global user account in Dayro Pulse. A user can create up to 1 Task Group
/// and belong to up to 2 Task Groups (configurable via WorkspaceLimitsOptions for future plan tiers).
/// </summary>
public class UserAccount
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Username { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>PBKDF2-HMAC-SHA256 salted password hash.</summary>
    public string PasswordHash { get; set; } = string.Empty;

    /// <summary>Persisted UI theme preference: "obsidian", "daylight", or "teal".</summary>
    public string PreferredTheme { get; set; } = "obsidian";

    /// <summary>Last active Task Group selected by the user.</summary>
    public Guid? ActiveGroupId { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastLoginAtUtc { get; set; }

    public List<GroupMembership> Memberships { get; set; } = [];
    public List<PersonalAccessToken> PersonalAccessTokens { get; set; } = [];
}

/// <summary>
/// An isolated collaborative Task Group created by a user and shared via a unique Join Code or link.
/// Every task, workload calculation, activity log, and Shared AI Memory entry belongs strictly to one Task Group.
/// </summary>
public class TaskGroup
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string AccentColor { get; set; } = "#14B8A6";

    /// <summary>Unique shareable join code (e.g., DP-7K4M).</summary>
    public string JoinCode { get; set; } = string.Empty;

    /// <summary>When true, new sign-ups or join requests using this JoinCode are rejected.</summary>
    public bool IsJoinCodeLocked { get; set; }

    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public List<GroupMembership> Memberships { get; set; } = [];
    public List<GroupTrack> Tracks { get; set; } = [];
    public List<GroupCycle> Cycles { get; set; } = [];
    public List<TaskItem> Tasks { get; set; } = [];
    public List<GroupAiMemoryItem> AiMemories { get; set; } = [];
    public List<GroupWebhook> Webhooks { get; set; } = [];
}

/// <summary>
/// Connects a <see cref="UserAccount"/> to a <see cref="TaskGroup"/> with a per-group role and capacity.
/// </summary>
public class GroupMembership
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TaskGroupId { get; set; }
    public TaskGroup? TaskGroup { get; set; }

    public Guid UserId { get; set; }
    public UserAccount? User { get; set; }

    public GroupRole Role { get; set; } = GroupRole.Member;
    public MemberStatus Status { get; set; } = MemberStatus.Active;
    public string JobTitle { get; set; } = "Member";
    public int WeeklyCapacityPoints { get; set; } = 20;
    public DateTime JoinedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Sub-team, department, or workstream track inside a Task Group (e.g., General, Engineering, Design).
/// </summary>
public class GroupTrack
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TaskGroupId { get; set; }
    public TaskGroup? TaskGroup { get; set; }
    public string Name { get; set; } = string.Empty;
    public string ColorHex { get; set; } = "#14B8A6";
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Optional sprint, milestone, or cycle inside a Task Group.
/// </summary>
public class GroupCycle
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TaskGroupId { get; set; }
    public TaskGroup? TaskGroup { get; set; }
    public string Name { get; set; } = string.Empty;
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>
/// Task allocated inside a specific <see cref="TaskGroup"/>. Supports single or multiple assignees.
/// </summary>
public class TaskItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TaskGroupId { get; set; }
    public TaskGroup? TaskGroup { get; set; }

    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public WorkTaskStatus Status { get; set; } = WorkTaskStatus.Todo;
    public TaskPriority Priority { get; set; } = TaskPriority.Medium;
    public int EffortPoints { get; set; } = 3;
    public DateTime? DueDateUtc { get; set; }

    public Guid? TrackId { get; set; }
    public GroupTrack? Track { get; set; }

    public Guid? CycleId { get; set; }
    public GroupCycle? Cycle { get; set; }

    /// <summary>When true, visible only to Group Owners/Admins and assigned members.</summary>
    public bool IsPrivate { get; set; }

    public Guid CreatedByUserId { get; set; }
    public UserAccount? CreatedBy { get; set; }

    public bool LastUpdatedByAi { get; set; }
    public DateTime? LastDueSoonReminderUtc { get; set; }
    public DateTime? LastOverdueReminderUtc { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedAtUtc { get; set; }

    public List<TaskAssignment> Assignments { get; set; } = [];
    public List<TaskComment> Comments { get; set; } = [];
}

public class TaskAssignment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TaskItemId { get; set; }
    public TaskItem? TaskItem { get; set; }
    public Guid UserId { get; set; }
    public UserAccount? User { get; set; }
    public Guid AssignedByUserId { get; set; }
    public int AllocatedEffortPoints { get; set; }
    public DateTime AssignedAtUtc { get; set; } = DateTime.UtcNow;
}

public class TaskComment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TaskItemId { get; set; }
    public TaskItem? TaskItem { get; set; }
    public Guid AuthorUserId { get; set; }
    public UserAccount? Author { get; set; }
    public string Body { get; set; } = string.Empty;
    public bool IsAiAssisted { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Shared Group AI Memory entry isolated strictly to one Task Group.
/// Automatically injected into every group member's personal AI Copilot conversation.
/// </summary>
public class GroupAiMemoryItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TaskGroupId { get; set; }
    public TaskGroup? TaskGroup { get; set; }

    public MemoryCategory Category { get; set; } = MemoryCategory.Fact;
    public string Content { get; set; } = string.Empty;
    public bool IsPinned { get; set; }

    public Guid CreatedByUserId { get; set; }
    public string CreatedByName { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Personal AI Copilot chat message persisted per (TaskGroupId, UserId).
/// Keeps each user's chat thread private while drawing from the group's shared AI memory bank.
/// </summary>
public class PersonalAiMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TaskGroupId { get; set; }
    public Guid UserId { get; set; }
    public string Role { get; set; } = "user"; // "user" | "assistant"
    public string Content { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class AgentActionProposal
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TaskGroupId { get; set; }
    public Guid RequestedByUserId { get; set; }
    public AgentActionType ActionType { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string PayloadJson { get; set; } = "{}";
    public AgentProposalStatus Status { get; set; } = AgentProposalStatus.Pending;
    public string? ExecutionResultMessage { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? ResolvedAtUtc { get; set; }
}

public class ActivityLog
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TaskGroupId { get; set; }
    public string EntityType { get; set; } = string.Empty;
    public Guid EntityId { get; set; }
    public string Action { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public Guid ActorUserId { get; set; }
    public string ActorDisplayName { get; set; } = string.Empty;
    public bool IsAiAssisted { get; set; }
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
}

public class Notification
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public Guid? TaskGroupId { get; set; }
    public NotificationType Type { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string? ActionUrl { get; set; }
    public bool IsRead { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class GroupWebhook
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TaskGroupId { get; set; }
    public TaskGroup? TaskGroup { get; set; }
    public string Name { get; set; } = string.Empty;
    public string WebhookUrl { get; set; } = string.Empty;
    public bool IsEnabled { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class PersonalAccessToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public UserAccount? User { get; set; }
    public Guid TaskGroupId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string TokenPrefix { get; set; } = string.Empty;
    public string TokenHash { get; set; } = string.Empty;
    public string Scopes { get; set; } = "tasks:read,workload:read,memory:read";
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? ExpiresAtUtc { get; set; }
    public DateTime? LastUsedAtUtc { get; set; }
    public bool IsRevoked { get; set; }
}
