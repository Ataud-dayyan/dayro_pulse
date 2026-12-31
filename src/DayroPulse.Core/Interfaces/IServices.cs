using DayroPulse.Core.Entities;
using DayroPulse.Core.Enums;
using DayroPulse.Core.Models;

namespace DayroPulse.Core.Interfaces;

public interface IDiscordWebhookSender
{
    Task<bool> SendEmbedAsync(string webhookUrl, string title, string description, int colorDecimal = 0x14B8A6, CancellationToken ct = default);
}

public interface IRealtimeNotificationPublisher
{
    Task PublishToUserAsync(Guid userId, Notification notification, CancellationToken ct = default);
}

public interface IAccountService
{
    Task<ServiceResult<(UserAccount User, Guid? JoinedGroupId)>> SignUpAsync(SignUpRequest request, CancellationToken ct = default);
    Task<ServiceResult<UserAccount>> AuthenticateAsync(string usernameOrEmail, string password, CancellationToken ct = default);
    Task<ServiceResult> ChangePasswordAsync(Guid userId, string currentPassword, string newPassword, CancellationToken ct = default);
    Task<ServiceResult> UpdatePreferredThemeAsync(Guid userId, string theme, CancellationToken ct = default);
    Task<ServiceResult> SetActiveGroupAsync(Guid userId, Guid groupId, CancellationToken ct = default);
    Task<AccountContext?> BuildAccountContextAsync(Guid userId, CancellationToken ct = default);
    Task<GroupActorContext?> BuildGroupActorAsync(Guid userId, Guid? explicitGroupId = null, CancellationToken ct = default);
}

public interface IGroupService
{
    Task<string> GenerateAvailableJoinCodeAsync(CancellationToken ct = default);
    Task<GroupQuotaStatusDto> GetQuotaStatusAsync(Guid userId, CancellationToken ct = default);
    Task<ServiceResult<UserGroupSummaryDto>> CreateGroupAsync(Guid userId, CreateGroupRequest request, CancellationToken ct = default);
    Task<ServiceResult<UserGroupSummaryDto>> JoinGroupByCodeAsync(Guid userId, string joinCode, CancellationToken ct = default);
    Task<ServiceResult> LeaveGroupAsync(Guid userId, Guid groupId, CancellationToken ct = default);
    Task<ServiceResult<string>> RegenerateJoinCodeAsync(GroupActorContext actor, CancellationToken ct = default);
    Task<ServiceResult<bool>> ToggleJoinCodeLockAsync(GroupActorContext actor, CancellationToken ct = default);
    Task<IReadOnlyList<GroupMemberDto>> GetMembersAsync(GroupActorContext actor, CancellationToken ct = default);
    Task<ServiceResult> UpdateMemberRoleAsync(GroupActorContext actor, Guid targetUserId, GroupRole newRole, CancellationToken ct = default);
    Task<ServiceResult> UpdateMemberStatusAndCapacityAsync(GroupActorContext actor, Guid targetUserId, MemberStatus status, int weeklyCapacityPoints, string jobTitle, CancellationToken ct = default);
    Task<ServiceResult> RemoveMemberAsync(GroupActorContext actor, Guid targetUserId, CancellationToken ct = default);
    Task<IReadOnlyList<TrackDto>> GetTracksAsync(GroupActorContext actor, CancellationToken ct = default);
    Task<ServiceResult<TrackDto>> CreateTrackAsync(GroupActorContext actor, string name, string colorHex, CancellationToken ct = default);
    Task<IReadOnlyList<CycleDto>> GetCyclesAsync(GroupActorContext actor, CancellationToken ct = default);
    Task<ServiceResult<CycleDto>> CreateCycleAsync(GroupActorContext actor, string name, DateOnly startDate, DateOnly endDate, CancellationToken ct = default);
}

public interface ITaskService
{
    Task<IReadOnlyList<TaskDetailDto>> GetTasksAsync(GroupActorContext actor, TaskQueryFilter? filter = null, CancellationToken ct = default);
    Task<ServiceResult<TaskDetailDto>> GetTaskByIdAsync(GroupActorContext actor, Guid taskId, CancellationToken ct = default);
    Task<ServiceResult<TaskDetailDto>> CreateTaskAsync(GroupActorContext actor, CreateTaskRequest request, CancellationToken ct = default);
    Task<ServiceResult<TaskDetailDto>> UpdateStatusAsync(GroupActorContext actor, Guid taskId, WorkTaskStatus newStatus, CancellationToken ct = default);
    Task<ServiceResult<TaskDetailDto>> AssignMembersAsync(GroupActorContext actor, Guid taskId, IReadOnlyList<Guid> assigneeIds, CancellationToken ct = default);
    Task<ServiceResult<TaskCommentDto>> AddCommentAsync(GroupActorContext actor, Guid taskId, string body, CancellationToken ct = default);
    Task<ServiceResult> DeleteTaskAsync(GroupActorContext actor, Guid taskId, CancellationToken ct = default);
    string FormatTaskForWhatsApp(TaskDetailDto task, string groupName, string appBaseUrl);
    string FormatWeeklyDigestForWhatsApp(IReadOnlyList<TaskDetailDto> tasks, string groupName);
}

public interface IWorkloadService
{
    Task<IReadOnlyList<MemberWorkloadDto>> GetGroupWorkloadAsync(GroupActorContext actor, CancellationToken ct = default);
    Task<IReadOnlyList<AssigneeRecommendationDto>> RecommendAssigneesAsync(GroupActorContext actor, int effortPoints, int topN = 3, CancellationToken ct = default);
    Task<IReadOnlyList<OverallocationWarningDto>> EvaluateAssignmentWarningsAsync(GroupActorContext actor, IReadOnlyList<Guid> assigneeIds, int effortPoints, Guid? excludeTaskId = null, CancellationToken ct = default);
}

public interface IGroupMemoryService
{
    Task<IReadOnlyList<GroupAiMemoryDto>> GetMemoriesAsync(GroupActorContext actor, CancellationToken ct = default);
    Task<ServiceResult<GroupAiMemoryDto>> AddMemoryAsync(GroupActorContext actor, MemoryCategory category, string content, bool isPinned = false, CancellationToken ct = default);
    Task<ServiceResult> TogglePinAsync(GroupActorContext actor, Guid memoryId, CancellationToken ct = default);
    Task<ServiceResult> DeleteMemoryAsync(GroupActorContext actor, Guid memoryId, CancellationToken ct = default);
}

public interface INotificationService
{
    Task NotifyAsync(Guid userId, Guid? groupId, NotificationType type, string title, string message, string? actionUrl = null, CancellationToken ct = default);
    Task NotifyGroupWebhooksAsync(Guid groupId, string title, string description, int colorDecimal = 0x14B8A6, CancellationToken ct = default);
    Task<IReadOnlyList<Notification>> GetUserNotificationsAsync(Guid userId, int take = 30, CancellationToken ct = default);
    Task<int> GetUnreadCountAsync(Guid userId, CancellationToken ct = default);
    Task MarkAsReadAsync(Guid userId, Guid notificationId, CancellationToken ct = default);
    Task MarkAllAsReadAsync(Guid userId, CancellationToken ct = default);
    Task<IReadOnlyList<GroupWebhook>> GetWebhooksAsync(GroupActorContext actor, CancellationToken ct = default);
    Task<ServiceResult<GroupWebhook>> AddWebhookAsync(GroupActorContext actor, string name, string webhookUrl, CancellationToken ct = default);
    Task<ServiceResult> DeleteWebhookAsync(GroupActorContext actor, Guid webhookId, CancellationToken ct = default);
    Task<int> ProcessDueRemindersAsync(CancellationToken ct = default);
}

public interface IAnalyticsService
{
    Task<AnalyticsOverviewDto> GetOverviewAsync(GroupActorContext actor, CancellationToken ct = default);
    Task<IReadOnlyList<ActivityLog>> GetRecentActivityAsync(GroupActorContext actor, int take = 30, CancellationToken ct = default);
    Task<string> ExportTasksCsvAsync(GroupActorContext actor, TaskQueryFilter? filter = null, CancellationToken ct = default);
}

public interface IPersonalAccessTokenService
{
    Task<ServiceResult<CreatedPatDto>> CreateTokenAsync(GroupActorContext actor, string name, string scopes, int? expiresInDays, CancellationToken ct = default);
    Task<IReadOnlyList<PatSummaryDto>> GetOwnTokensAsync(GroupActorContext actor, CancellationToken ct = default);
    Task<ServiceResult> RevokeTokenAsync(GroupActorContext actor, Guid tokenId, CancellationToken ct = default);
    Task<(GroupActorContext? Actor, IReadOnlySet<string> Scopes)> AuthenticateTokenAsync(string rawToken, CancellationToken ct = default);
}

public interface IDataMigrationService
{
    Task<ServiceResult<string>> ExportGroupBackupJsonAsync(GroupActorContext actor, CancellationToken ct = default);
}

public interface IAiAssistantService
{
    bool IsAvailable { get; }
    string ProviderStatusMessage { get; }
    Task<IReadOnlyList<AiChatTurnDto>> GetPersonalHistoryAsync(GroupActorContext actor, CancellationToken ct = default);
    Task ClearPersonalHistoryAsync(GroupActorContext actor, CancellationToken ct = default);
    Task<ServiceResult<TaskAutoFillDraftDto>> AutoFillTaskFromTextAsync(GroupActorContext actor, string rawInput, CancellationToken ct = default);
    Task<ServiceResult<AiChatTurnDto>> ChatAsync(GroupActorContext actor, string userMessage, CancellationToken ct = default);
    Task<IReadOnlyList<AgentProposalDto>> GetPendingProposalsAsync(GroupActorContext actor, CancellationToken ct = default);
    Task<ServiceResult<AgentProposalDto>> ApproveProposalAsync(GroupActorContext actor, Guid proposalId, CancellationToken ct = default);
    Task<ServiceResult<AgentProposalDto>> RejectProposalAsync(GroupActorContext actor, Guid proposalId, CancellationToken ct = default);
}
