using DayroPulse.Application.Data;
using DayroPulse.Core.Entities;
using DayroPulse.Core.Enums;
using DayroPulse.Core.Interfaces;
using DayroPulse.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace DayroPulse.Application.Services;

public sealed class NotificationService(
    IDayroPulseDbContext db,
    IDiscordWebhookSender discordSender,
    IRealtimeNotificationPublisher realtimePublisher) : INotificationService
{
    public async Task NotifyAsync(
        Guid userId,
        Guid? groupId,
        NotificationType type,
        string title,
        string message,
        string? actionUrl = null,
        CancellationToken ct = default)
    {
        var notification = new Notification
        {
            UserId = userId,
            TaskGroupId = groupId,
            Type = type,
            Title = title,
            Message = message,
            ActionUrl = actionUrl
        };

        db.Notifications.Add(notification);
        await db.SaveChangesAsync(ct);
        await realtimePublisher.PublishToUserAsync(userId, notification, ct);
    }

    public async Task NotifyGroupWebhooksAsync(
        Guid groupId,
        string title,
        string description,
        int colorDecimal = 0x14B8A6,
        CancellationToken ct = default)
    {
        var webhooks = await db.GroupWebhooks
            .AsNoTracking()
            .Where(w => w.TaskGroupId == groupId && w.IsEnabled)
            .ToListAsync(ct);

        foreach (var wh in webhooks)
            await discordSender.SendEmbedAsync(wh.WebhookUrl, title, description, colorDecimal, ct);
    }

    public async Task<IReadOnlyList<Notification>> GetUserNotificationsAsync(Guid userId, int take = 30, CancellationToken ct = default) =>
        await db.Notifications.AsNoTracking()
            .Where(n => n.UserId == userId)
            .OrderByDescending(n => n.CreatedAtUtc)
            .Take(Math.Clamp(take, 1, 100))
            .ToListAsync(ct);

    public Task<int> GetUnreadCountAsync(Guid userId, CancellationToken ct = default) =>
        db.Notifications.CountAsync(n => n.UserId == userId && !n.IsRead, ct);

    public async Task MarkAsReadAsync(Guid userId, Guid notificationId, CancellationToken ct = default)
    {
        var item = await db.Notifications.FirstOrDefaultAsync(n => n.Id == notificationId && n.UserId == userId, ct);
        if (item is not null && !item.IsRead)
        {
            item.IsRead = true;
            await db.SaveChangesAsync(ct);
        }
    }

    public async Task MarkAllAsReadAsync(Guid userId, CancellationToken ct = default)
    {
        var unread = await db.Notifications.Where(n => n.UserId == userId && !n.IsRead).ToListAsync(ct);
        foreach (var n in unread) n.IsRead = true;
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<GroupWebhook>> GetWebhooksAsync(GroupActorContext actor, CancellationToken ct = default)
    {
        if (!actor.IsAdminOrOwner) return [];
        return await db.GroupWebhooks.AsNoTracking()
            .Where(w => w.TaskGroupId == actor.TaskGroupId)
            .OrderBy(w => w.Name)
            .ToListAsync(ct);
    }

    public async Task<ServiceResult<GroupWebhook>> AddWebhookAsync(GroupActorContext actor, string name, string webhookUrl, CancellationToken ct = default)
    {
        if (!actor.IsAdminOrOwner)
            return ServiceResult<GroupWebhook>.Forbidden("Only Group Owners and Admins can manage Discord webhooks.");

        if (string.IsNullOrWhiteSpace(name) || !Uri.TryCreate(webhookUrl.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return ServiceResult<GroupWebhook>.Fail("Provide a valid label and HTTPS Discord webhook URL.");

        var wh = new GroupWebhook
        {
            TaskGroupId = actor.TaskGroupId,
            Name = name.Trim(),
            WebhookUrl = webhookUrl.Trim(),
            IsEnabled = true
        };
        db.GroupWebhooks.Add(wh);
        await db.SaveChangesAsync(ct);
        return ServiceResult<GroupWebhook>.Ok(wh);
    }

    public async Task<ServiceResult> DeleteWebhookAsync(GroupActorContext actor, Guid webhookId, CancellationToken ct = default)
    {
        if (!actor.IsAdminOrOwner) return ServiceResult.Forbidden("Only Group Owners and Admins can delete webhooks.");
        var wh = await db.GroupWebhooks.FirstOrDefaultAsync(w => w.Id == webhookId && w.TaskGroupId == actor.TaskGroupId, ct);
        if (wh is null) return ServiceResult.NotFound("Webhook not found.");
        db.GroupWebhooks.Remove(wh);
        await db.SaveChangesAsync(ct);
        return ServiceResult.Ok();
    }

    public async Task<int> ProcessDueRemindersAsync(CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var dueSoonCutoff = now.AddHours(24);
        var sent = 0;

        var openTasks = await db.Tasks
            .Include(t => t.Assignments)
            .Where(t => t.Status != WorkTaskStatus.Done && t.DueDateUtc != null)
            .ToListAsync(ct);

        foreach (var task in openTasks)
        {
            if (task.DueDateUtc!.Value < now)
            {
                if (!task.LastOverdueReminderUtc.HasValue || task.LastOverdueReminderUtc.Value < now.AddHours(-24))
                {
                    foreach (var a in task.Assignments)
                    {
                        await NotifyAsync(a.UserId, task.TaskGroupId, NotificationType.Overdue,
                            $"Overdue: {task.Title}", $"Due {task.DueDateUtc.Value:dd MMM yyyy} UTC.", $"/tasks/{task.Id}", ct);
                        sent++;
                    }
                    task.LastOverdueReminderUtc = now;
                }
            }
            else if (task.DueDateUtc.Value <= dueSoonCutoff && !task.LastDueSoonReminderUtc.HasValue)
            {
                foreach (var a in task.Assignments)
                {
                    await NotifyAsync(a.UserId, task.TaskGroupId, NotificationType.DueSoon,
                        $"Due Soon: {task.Title}", $"Due {task.DueDateUtc.Value:dd MMM yyyy HH:mm} UTC.", $"/tasks/{task.Id}", ct);
                    sent++;
                }
                task.LastDueSoonReminderUtc = now;
            }
        }

        if (sent > 0) await db.SaveChangesAsync(ct);
        return sent;
    }
}
