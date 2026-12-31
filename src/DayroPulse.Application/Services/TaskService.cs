using System.Text;
using DayroPulse.Application.Data;
using DayroPulse.Core.Entities;
using DayroPulse.Core.Enums;
using DayroPulse.Core.Interfaces;
using DayroPulse.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace DayroPulse.Application.Services;

/// <summary>
/// Strictly group-scoped task management service shared by both the Blazor UI and AI Copilot tools.
/// Enforces:
/// - Strict multi-tenant isolation on <see cref="GroupActorContext.TaskGroupId"/>
/// - Owner &amp; Admin only task creation/assignment (<see cref="GroupActorContext.CanAssignTasks"/>)
/// - Multi-member assignment with automatic effort splitting &amp; WhatsApp formatting helpers.
/// </summary>
public sealed class TaskService(
    IDayroPulseDbContext db,
    INotificationService notificationService) : ITaskService
{
    public async Task<IReadOnlyList<TaskDetailDto>> GetTasksAsync(
        GroupActorContext actor,
        TaskQueryFilter? filter = null,
        CancellationToken ct = default)
    {
        filter ??= new TaskQueryFilter();

        var tasks = await ListTaskQuery()
            .AsNoTracking()
            .Where(t => t.TaskGroupId == actor.TaskGroupId)
            .ToListAsync(ct);

        var visible = tasks.Where(t => CanViewTask(actor, t));

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var term = filter.Search.Trim().ToLowerInvariant();
            visible = visible.Where(t =>
                t.Title.ToLowerInvariant().Contains(term) ||
                t.Description.ToLowerInvariant().Contains(term) ||
                t.Assignments.Any(a => a.User is not null &&
                    (a.User.Username.ToLowerInvariant().Contains(term) ||
                     a.User.DisplayName.ToLowerInvariant().Contains(term))));
        }

        if (filter.TrackId.HasValue) visible = visible.Where(t => t.TrackId == filter.TrackId.Value);
        if (filter.CycleId.HasValue) visible = visible.Where(t => t.CycleId == filter.CycleId.Value);
        if (filter.AssigneeId.HasValue) visible = visible.Where(t => t.Assignments.Any(a => a.UserId == filter.AssigneeId.Value));
        if (filter.Status.HasValue) visible = visible.Where(t => t.Status == filter.Status.Value);
        if (filter.Priority.HasValue) visible = visible.Where(t => t.Priority == filter.Priority.Value);
        if (filter.OnlyOverdue)
        {
            var now = DateTime.UtcNow;
            visible = visible.Where(t => t.Status != WorkTaskStatus.Done && t.DueDateUtc.HasValue && t.DueDateUtc.Value < now);
        }

        visible = filter.SortBy.ToLowerInvariant() switch
        {
            "priority" => visible.OrderByDescending(t => t.Priority).ThenBy(t => t.DueDateUtc ?? DateTime.MaxValue),
            "updated" => visible.OrderByDescending(t => t.UpdatedAtUtc),
            "effort" => visible.OrderByDescending(t => t.EffortPoints),
            _ => visible.OrderBy(t => t.DueDateUtc ?? DateTime.MaxValue).ThenByDescending(t => t.Priority)
        };

        var memberships = await db.GroupMemberships
            .AsNoTracking()
            .Where(m => m.TaskGroupId == actor.TaskGroupId)
            .ToDictionaryAsync(m => m.UserId, m => m.Status, ct);

        return visible.Select(t => MapTask(t, memberships)).ToList();
    }

    public async Task<ServiceResult<TaskDetailDto>> GetTaskByIdAsync(GroupActorContext actor, Guid taskId, CancellationToken ct = default)
    {
        var task = await DetailTaskQuery()
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == taskId && t.TaskGroupId == actor.TaskGroupId, ct);

        if (task is null) return ServiceResult<TaskDetailDto>.NotFound("Task not found in this group.");
        if (!CanViewTask(actor, task)) return ServiceResult<TaskDetailDto>.Forbidden("You do not have access to this private task.");

        var memberships = await db.GroupMemberships
            .AsNoTracking()
            .Where(m => m.TaskGroupId == actor.TaskGroupId)
            .ToDictionaryAsync(m => m.UserId, m => m.Status, ct);

        return ServiceResult<TaskDetailDto>.Ok(MapTask(task, memberships));
    }

    public async Task<ServiceResult<TaskDetailDto>> CreateTaskAsync(
        GroupActorContext actor,
        CreateTaskRequest request,
        CancellationToken ct = default)
    {
        if (!actor.CanAssignTasks)
            return ServiceResult<TaskDetailDto>.Forbidden("Only Group Owners and Admins can create and assign tasks.");

        if (string.IsNullOrWhiteSpace(request.Title))
            return ServiceResult<TaskDetailDto>.Fail("Task title is required.");

        if (request.EffortPoints is < 1 or > 20)
            return ServiceResult<TaskDetailDto>.Fail("Effort points must be between 1 and 20.");

        // Validate assignees actually belong to THIS Task Group
        var groupMemberIds = await db.GroupMemberships
            .Where(m => m.TaskGroupId == actor.TaskGroupId)
            .Select(m => m.UserId)
            .ToHashSetAsync(ct);

        var distinctAssigneeIds = request.AssigneeIds.Distinct().Where(groupMemberIds.Contains).ToList();
        var assignees = distinctAssigneeIds.Count > 0
            ? await db.Users.Where(u => distinctAssigneeIds.Contains(u.Id)).ToListAsync(ct)
            : [];

        var task = new TaskItem
        {
            TaskGroupId = actor.TaskGroupId,
            Title = request.Title.Trim(),
            Description = request.Description.Trim(),
            Status = WorkTaskStatus.Todo,
            Priority = request.Priority,
            EffortPoints = request.EffortPoints,
            DueDateUtc = EnsureUtc(request.DueDateUtc),
            TrackId = request.TrackId,
            CycleId = request.CycleId,
            IsPrivate = request.IsPrivate,
            CreatedByUserId = actor.UserId,
            LastUpdatedByAi = actor.IsAiAssisted
        };

        var splitPoints = CalculateSplitEffort(task.EffortPoints, assignees.Count);
        foreach (var u in assignees)
        {
            task.Assignments.Add(new TaskAssignment
            {
                UserId = u.Id,
                AssignedByUserId = actor.UserId,
                AllocatedEffortPoints = splitPoints
            });
        }

        db.Tasks.Add(task);
        db.ActivityLogs.Add(new ActivityLog
        {
            TaskGroupId = actor.TaskGroupId,
            EntityType = "TaskItem",
            EntityId = task.Id,
            Action = "Created",
            Summary = $"@{actor.Username} created '{task.Title}'" +
                      (assignees.Count > 0 ? $" → {string.Join(", ", assignees.Select(u => "@" + u.Username))}" : " (unassigned)."),
            ActorUserId = actor.UserId,
            ActorDisplayName = actor.Username,
            IsAiAssisted = actor.IsAiAssisted
        });

        await db.SaveChangesAsync(ct);

        foreach (var u in assignees)
        {
            await notificationService.NotifyAsync(
                u.Id,
                actor.TaskGroupId,
                NotificationType.TaskAssigned,
                $"[{actor.TaskGroupName}] Assigned: {task.Title}",
                $"@{actor.Username} assigned you to '{task.Title}' ({task.Priority} priority, {splitPoints} pts).",
                $"/tasks/{task.Id}",
                ct);
        }

        if (!task.IsPrivate)
        {
            await notificationService.NotifyGroupWebhooksAsync(
                actor.TaskGroupId,
                $"New Task in {actor.TaskGroupName}: {task.Title}",
                $"Priority: **{task.Priority}** | Effort: **{task.EffortPoints} pts** | Assignees: {(assignees.Count > 0 ? string.Join(", ", assignees.Select(u => "@" + u.Username)) : "Unassigned")}",
                ct: ct);
        }

        return (await GetTaskByIdAsync(actor, task.Id, ct));
    }

    public async Task<ServiceResult<TaskDetailDto>> UpdateStatusAsync(
        GroupActorContext actor,
        Guid taskId,
        WorkTaskStatus newStatus,
        CancellationToken ct = default)
    {
        var task = await DetailTaskQuery()
            .FirstOrDefaultAsync(t => t.Id == taskId && t.TaskGroupId == actor.TaskGroupId, ct);

        if (task is null) return ServiceResult<TaskDetailDto>.NotFound("Task not found.");
        if (!CanViewTask(actor, task)) return ServiceResult<TaskDetailDto>.Forbidden("You do not have access to this task.");

        var isAssigned = task.Assignments.Any(a => a.UserId == actor.UserId);
        if (!actor.IsAdminOrOwner && !isAssigned)
            return ServiceResult<TaskDetailDto>.Forbidden("Only Group Owners/Admins or assigned members can change status.");

        var prev = task.Status;
        task.Status = newStatus;
        task.UpdatedAtUtc = DateTime.UtcNow;
        task.LastUpdatedByAi = actor.IsAiAssisted;
        task.CompletedAtUtc = newStatus == WorkTaskStatus.Done ? DateTime.UtcNow : null;

        db.ActivityLogs.Add(new ActivityLog
        {
            TaskGroupId = actor.TaskGroupId,
            EntityType = "TaskItem",
            EntityId = task.Id,
            Action = "StatusChanged",
            Summary = $"@{actor.Username} moved '{task.Title}' from {prev} to {newStatus}.",
            ActorUserId = actor.UserId,
            ActorDisplayName = actor.Username,
            IsAiAssisted = actor.IsAiAssisted
        });

        await db.SaveChangesAsync(ct);

        if (newStatus == WorkTaskStatus.Done && !task.IsPrivate)
        {
            await notificationService.NotifyGroupWebhooksAsync(
                actor.TaskGroupId,
                $"Completed: {task.Title}",
                $"Marked **Done** by @{actor.Username}.",
                colorDecimal: 0x10B981,
                ct);
        }

        return await GetTaskByIdAsync(actor, task.Id, ct);
    }

    public async Task<ServiceResult<TaskDetailDto>> AssignMembersAsync(
        GroupActorContext actor,
        Guid taskId,
        IReadOnlyList<Guid> assigneeIds,
        CancellationToken ct = default)
    {
        if (!actor.CanAssignTasks)
            return ServiceResult<TaskDetailDto>.Forbidden("Only Group Owners and Admins can assign or reassign tasks.");

        var task = await DetailTaskQuery()
            .FirstOrDefaultAsync(t => t.Id == taskId && t.TaskGroupId == actor.TaskGroupId, ct);

        if (task is null) return ServiceResult<TaskDetailDto>.NotFound("Task not found.");

        var groupMemberIds = await db.GroupMemberships
            .Where(m => m.TaskGroupId == actor.TaskGroupId)
            .Select(m => m.UserId)
            .ToHashSetAsync(ct);

        var desiredIds = assigneeIds.Distinct().Where(groupMemberIds.Contains).ToList();
        var validUsers = desiredIds.Count > 0
            ? await db.Users.Where(u => desiredIds.Contains(u.Id)).ToListAsync(ct)
            : [];

        var existingIds = task.Assignments.Select(a => a.UserId).ToHashSet();
        var addedUsers = validUsers.Where(u => !existingIds.Contains(u.Id)).ToList();

        foreach (var existing in task.Assignments.ToList())
            db.TaskAssignments.Remove(existing);

        var splitPoints = CalculateSplitEffort(task.EffortPoints, validUsers.Count);
        foreach (var u in validUsers)
        {
            task.Assignments.Add(new TaskAssignment
            {
                TaskItemId = task.Id,
                UserId = u.Id,
                AssignedByUserId = actor.UserId,
                AllocatedEffortPoints = splitPoints
            });
        }

        task.UpdatedAtUtc = DateTime.UtcNow;
        task.LastUpdatedByAi = actor.IsAiAssisted;

        db.ActivityLogs.Add(new ActivityLog
        {
            TaskGroupId = actor.TaskGroupId,
            EntityType = "TaskItem",
            EntityId = task.Id,
            Action = "Assigned",
            Summary = $"@{actor.Username} assigned '{task.Title}' to {(validUsers.Count > 0 ? string.Join(", ", validUsers.Select(u => "@" + u.Username)) : "Unassigned")}.",
            ActorUserId = actor.UserId,
            ActorDisplayName = actor.Username,
            IsAiAssisted = actor.IsAiAssisted
        });

        await db.SaveChangesAsync(ct);

        foreach (var added in addedUsers)
        {
            await notificationService.NotifyAsync(
                added.Id,
                actor.TaskGroupId,
                NotificationType.TaskAssigned,
                $"[{actor.TaskGroupName}] Assigned: {task.Title}",
                $"@{actor.Username} assigned you to '{task.Title}' ({splitPoints} pts).",
                $"/tasks/{task.Id}",
                ct);
        }

        return await GetTaskByIdAsync(actor, task.Id, ct);
    }

    public async Task<ServiceResult<TaskCommentDto>> AddCommentAsync(
        GroupActorContext actor,
        Guid taskId,
        string body,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(body))
            return ServiceResult<TaskCommentDto>.Fail("Comment cannot be empty.");

        var task = await DetailTaskQuery()
            .FirstOrDefaultAsync(t => t.Id == taskId && t.TaskGroupId == actor.TaskGroupId, ct);

        if (task is null) return ServiceResult<TaskCommentDto>.NotFound("Task not found.");
        if (!CanViewTask(actor, task)) return ServiceResult<TaskCommentDto>.Forbidden("You do not have access to this task.");

        var comment = new TaskComment
        {
            TaskItemId = task.Id,
            AuthorUserId = actor.UserId,
            Body = body.Trim(),
            IsAiAssisted = actor.IsAiAssisted
        };

        db.TaskComments.Add(comment);
        db.ActivityLogs.Add(new ActivityLog
        {
            TaskGroupId = actor.TaskGroupId,
            EntityType = "TaskComment",
            EntityId = task.Id,
            Action = "Commented",
            Summary = $"@{actor.Username} commented on '{task.Title}'.",
            ActorUserId = actor.UserId,
            ActorDisplayName = actor.Username,
            IsAiAssisted = actor.IsAiAssisted
        });

        await db.SaveChangesAsync(ct);

        foreach (var assignee in task.Assignments.Where(a => a.UserId != actor.UserId))
        {
            await notificationService.NotifyAsync(
                assignee.UserId,
                actor.TaskGroupId,
                NotificationType.TaskCommented,
                $"New Comment on {task.Title}",
                $"@{actor.Username}: {comment.Body}",
                $"/tasks/{task.Id}",
                ct);
        }

        return ServiceResult<TaskCommentDto>.Ok(new TaskCommentDto(
            comment.Id, actor.UserId, actor.Username, actor.DisplayName, comment.Body, comment.IsAiAssisted, comment.CreatedAtUtc));
    }

    public async Task<ServiceResult> DeleteTaskAsync(GroupActorContext actor, Guid taskId, CancellationToken ct = default)
    {
        if (!actor.IsAdminOrOwner)
            return ServiceResult.Forbidden("Only Group Owners and Admins can delete tasks.");

        var task = await db.Tasks.FirstOrDefaultAsync(t => t.Id == taskId && t.TaskGroupId == actor.TaskGroupId, ct);
        if (task is null) return ServiceResult.NotFound("Task not found.");

        db.Tasks.Remove(task);
        await db.SaveChangesAsync(ct);
        return ServiceResult.Ok();
    }

    public string FormatTaskForWhatsApp(TaskDetailDto task, string groupName, string appBaseUrl)
    {
        var assignees = task.Assignees.Count > 0
            ? string.Join(", ", task.Assignees.Select(a => $"@{a.Username}"))
            : "Unassigned";
        var due = task.DueDateUtc.HasValue ? task.DueDateUtc.Value.ToString("ddd, dd MMM yyyy") : "No deadline";

        var sb = new StringBuilder();
        sb.AppendLine($"*DAYRO PULSE · {groupName.ToUpperInvariant()}*");
        sb.AppendLine($"*{task.Title}*");
        sb.AppendLine($"• Track: {task.TrackName}");
        sb.AppendLine($"• Status: {task.Status} | Priority: *{task.Priority}*");
        sb.AppendLine($"• Assigned: {assignees} ({task.EffortPoints} pts)");
        sb.AppendLine($"• Due: {due}");
        if (!string.IsNullOrWhiteSpace(task.Description))
            sb.AppendLine($"• Notes: {task.Description}");
        sb.Append($"• Link: {appBaseUrl.TrimEnd('/')}/tasks/{task.Id}");
        return sb.ToString();
    }

    public string FormatWeeklyDigestForWhatsApp(IReadOnlyList<TaskDetailDto> tasks, string groupName)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"*DAYRO PULSE · {groupName.ToUpperInvariant()} DIGEST*");
        sb.AppendLine($"_Generated {DateTime.UtcNow:dd MMM yyyy}_");
        sb.AppendLine();
        foreach (var t in tasks.Take(15))
        {
            var assignees = t.Assignees.Count > 0 ? string.Join("/", t.Assignees.Select(a => "@" + a.Username)) : "Unassigned";
            var due = t.DueDateUtc.HasValue ? t.DueDateUtc.Value.ToString("dd MMM") : "TBD";
            sb.AppendLine($"• *{t.Title}* — {assignees} | {t.Status} | Due {due}{(t.IsOverdue ? " [OVERDUE]" : "")}");
        }
        return sb.ToString().TrimEnd();
    }

    internal static int CalculateSplitEffort(int totalEffortPoints, int assigneeCount) =>
        assigneeCount <= 1 ? Math.Max(1, totalEffortPoints) : Math.Max(1, (int)Math.Ceiling(totalEffortPoints / (double)assigneeCount));

    internal static DateTime? EnsureUtc(DateTime? dt)
    {
        if (!dt.HasValue) return null;
        return dt.Value.Kind switch
        {
            DateTimeKind.Utc => dt.Value,
            DateTimeKind.Local => dt.Value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(dt.Value, DateTimeKind.Utc)
        };
    }

    private static bool CanViewTask(GroupActorContext actor, TaskItem task) =>
        !task.IsPrivate || actor.IsAdminOrOwner || task.CreatedByUserId == actor.UserId || task.Assignments.Any(a => a.UserId == actor.UserId);

    private IQueryable<TaskItem> ListTaskQuery() => db.Tasks
        .Include(t => t.Track)
        .Include(t => t.Cycle)
        .Include(t => t.CreatedBy)
        .Include(t => t.Assignments).ThenInclude(a => a.User);

    private IQueryable<TaskItem> DetailTaskQuery() => ListTaskQuery()
        .Include(t => t.Comments).ThenInclude(c => c.Author);

    private static TaskDetailDto MapTask(TaskItem t, Dictionary<Guid, MemberStatus> memberStatuses) => new(
        t.Id,
        t.TaskGroupId,
        t.Title,
        t.Description,
        t.Status,
        t.Priority,
        t.EffortPoints,
        t.DueDateUtc,
        t.TrackId,
        t.Track?.Name ?? "General",
        t.Track?.ColorHex ?? "#14B8A6",
        t.CycleId,
        t.Cycle?.Name,
        t.IsPrivate,
        t.CreatedByUserId,
        t.CreatedBy?.Username ?? "system",
        t.LastUpdatedByAi,
        t.CreatedAtUtc,
        t.UpdatedAtUtc,
        t.CompletedAtUtc,
        t.Assignments
            .Where(a => a.User is not null)
            .Select(a => new TaskAssigneeDto(
                a.UserId,
                a.User!.Username,
                a.User.DisplayName,
                memberStatuses.GetValueOrDefault(a.UserId, MemberStatus.Active),
                a.AllocatedEffortPoints))
            .ToList(),
        t.Comments
            .OrderBy(c => c.CreatedAtUtc)
            .Select(c => new TaskCommentDto(
                c.Id, c.AuthorUserId, c.Author?.Username ?? "member", c.Author?.DisplayName ?? "Member",
                c.Body, c.IsAiAssisted, c.CreatedAtUtc))
            .ToList());
}
