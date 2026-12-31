using DayroPulse.Core.Enums;

namespace DayroPulse.Core.Models;

// --- Account & Group Onboarding ---

public sealed record SignUpRequest(
    string DisplayName,
    string Username,
    string Email,
    string Password,
    string? JoinCode = null,
    string? CreateGroupName = null,
    string? CreateGroupDescription = null,
    string? VerifiedGeneratedJoinCode = null);

public sealed record CreateGroupRequest(string Name, string Description, string AccentColor = "#14B8A6");

public sealed record UserGroupSummaryDto(
    Guid GroupId,
    string Name,
    string Description,
    string AccentColor,
    string JoinCode,
    bool IsJoinCodeLocked,
    GroupRole Role,
    int MemberCount,
    int OpenTaskCount,
    bool IsCreator);

public sealed record GroupQuotaStatusDto(
    int CreatedCount,
    int MaxCreated,
    int JoinedCount,
    int MaxJoined)
{
    public bool CanCreateMore => CreatedCount < MaxCreated && JoinedCount < MaxJoined;
    public bool CanJoinMore => JoinedCount < MaxJoined;
}

public sealed record GroupMemberDto(
    Guid UserId,
    string Username,
    string DisplayName,
    string Email,
    GroupRole Role,
    MemberStatus Status,
    string JobTitle,
    int WeeklyCapacityPoints,
    DateTime JoinedAtUtc);

public sealed record TrackDto(Guid Id, string Name, string ColorHex, int OpenTaskCount);
public sealed record CycleDto(Guid Id, string Name, DateOnly StartDate, DateOnly EndDate, bool IsActive, int TaskCount);

// --- Tasks & Comments ---

public sealed record TaskAssigneeDto(Guid UserId, string Username, string DisplayName, MemberStatus Status, int AllocatedEffortPoints);
public sealed record TaskCommentDto(Guid Id, Guid AuthorUserId, string AuthorUsername, string AuthorDisplayName, string Body, bool IsAiAssisted, DateTime CreatedAtUtc);

public sealed record TaskDetailDto(
    Guid Id,
    Guid TaskGroupId,
    string Title,
    string Description,
    WorkTaskStatus Status,
    TaskPriority Priority,
    int EffortPoints,
    DateTime? DueDateUtc,
    Guid? TrackId,
    string TrackName,
    string TrackColorHex,
    Guid? CycleId,
    string? CycleName,
    bool IsPrivate,
    Guid CreatedByUserId,
    string CreatedByName,
    bool LastUpdatedByAi,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    DateTime? CompletedAtUtc,
    IReadOnlyList<TaskAssigneeDto> Assignees,
    IReadOnlyList<TaskCommentDto> Comments)
{
    public bool IsOverdue => Status != WorkTaskStatus.Done && DueDateUtc.HasValue && DueDateUtc.Value < DateTime.UtcNow;
}

public sealed record CreateTaskRequest(
    string Title,
    string Description,
    TaskPriority Priority,
    int EffortPoints,
    DateTime? DueDateUtc,
    Guid? TrackId,
    Guid? CycleId,
    bool IsPrivate,
    IReadOnlyList<Guid> AssigneeIds);

public sealed record TaskQueryFilter(
    string? Search = null,
    Guid? TrackId = null,
    Guid? CycleId = null,
    Guid? AssigneeId = null,
    WorkTaskStatus? Status = null,
    TaskPriority? Priority = null,
    bool OnlyOverdue = false,
    string SortBy = "dueDate");

// --- Workload ---

public sealed record MemberWorkloadDto(
    Guid UserId,
    string Username,
    string DisplayName,
    GroupRole Role,
    MemberStatus Status,
    int WeeklyCapacityPoints,
    int ActiveEffortPoints,
    int ActiveTaskCount,
    int OverdueTaskCount,
    double UtilizationPercent,
    string UtilizationBand);

public sealed record AssigneeRecommendationDto(
    Guid UserId,
    string Username,
    string DisplayName,
    int CurrentEffortPoints,
    int WeeklyCapacityPoints,
    double ProjectedUtilizationPercent,
    string Reason);

public sealed record OverallocationWarningDto(
    Guid UserId,
    string Username,
    string DisplayName,
    MemberStatus Status,
    int ProjectedPoints,
    int WeeklyCapacityPoints,
    string Message);

// --- Analytics ---

public sealed record AnalyticsOverviewDto(
    int TotalTasks,
    int CompletedTasks,
    int InProgressTasks,
    int OverdueTasks,
    int UnassignedTasks,
    double CompletionRatePercent,
    int AiAssistedActionsCount,
    int SharedMemoryCount,
    IReadOnlyList<TrackPerformanceDto> TrackPerformance,
    IReadOnlyList<StatusCountDto> TasksByStatus,
    IReadOnlyList<TaskDetailDto> OverdueTaskList);

public sealed record TrackPerformanceDto(string TrackName, string ColorHex, int TotalTasks, int CompletedTasks, int OverdueTasks, double CompletionRatePercent);
public sealed record StatusCountDto(WorkTaskStatus Status, int Count);

// --- AI Copilot & Shared Group Memory ---

public sealed record GroupAiMemoryDto(
    Guid Id,
    MemoryCategory Category,
    string Content,
    bool IsPinned,
    Guid CreatedByUserId,
    string CreatedByName,
    DateTime CreatedAtUtc);

public sealed record TaskAutoFillDraftDto(
    string Title,
    string Description,
    TaskPriority Priority,
    int EffortPoints,
    DateTime? DueDateUtc,
    Guid? SuggestedTrackId,
    IReadOnlyList<Guid> SuggestedAssigneeIds,
    string Reasoning);

public sealed record AiChatTurnDto(
    string Role,
    string Content,
    DateTime TimestampUtc,
    IReadOnlyList<AgentProposalDto>? Proposals = null);

public sealed record AgentProposalDto(
    Guid Id,
    AgentActionType ActionType,
    string Title,
    string Summary,
    string PayloadJson,
    AgentProposalStatus Status,
    string? ExecutionResultMessage,
    DateTime CreatedAtUtc);

public sealed record CreatedPatDto(Guid Id, string Name, string TokenPrefix, string PlaintextToken, string Scopes, DateTime? ExpiresAtUtc);
public sealed record PatSummaryDto(Guid Id, string Name, string TokenPrefix, string Scopes, DateTime CreatedAtUtc, DateTime? ExpiresAtUtc, DateTime? LastUsedAtUtc, bool IsRevoked);
