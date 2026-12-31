using DayroPulse.Application.Data;
using DayroPulse.Core.Configuration;
using DayroPulse.Core.Entities;
using DayroPulse.Core.Enums;
using DayroPulse.Core.Interfaces;
using DayroPulse.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DayroPulse.Application.Services;

/// <summary>
/// Manages a Task Group's Shared AI Memory Bank.
/// Every member in the group benefits from these shared memories inside their personal AI Copilot chat,
/// while data remains strictly isolated to <see cref="GroupActorContext.TaskGroupId"/>.
/// </summary>
public sealed class GroupMemoryService(
    IDayroPulseDbContext db,
    IOptions<WorkspaceLimitsOptions> limits) : IGroupMemoryService
{
    public async Task<IReadOnlyList<GroupAiMemoryDto>> GetMemoriesAsync(GroupActorContext actor, CancellationToken ct = default)
    {
        return await db.GroupAiMemories
            .AsNoTracking()
            .Where(m => m.TaskGroupId == actor.TaskGroupId)
            .OrderByDescending(m => m.IsPinned)
            .ThenByDescending(m => m.CreatedAtUtc)
            .Select(m => new GroupAiMemoryDto(
                m.Id, m.Category, m.Content, m.IsPinned, m.CreatedByUserId, m.CreatedByName, m.CreatedAtUtc))
            .ToListAsync(ct);
    }

    public async Task<ServiceResult<GroupAiMemoryDto>> AddMemoryAsync(
        GroupActorContext actor,
        MemoryCategory category,
        string content,
        bool isPinned = false,
        CancellationToken ct = default)
    {
        var trimmed = content.Trim();
        if (string.IsNullOrWhiteSpace(trimmed) || trimmed.Length < 3)
            return ServiceResult<GroupAiMemoryDto>.Fail("Memory content must be at least 3 characters.");

        if (trimmed.Length > 600)
            trimmed = trimmed[..600];

        var currentCount = await db.GroupAiMemories.CountAsync(m => m.TaskGroupId == actor.TaskGroupId, ct);
        if (currentCount >= limits.Value.MaxAiMemoryItemsPerGroup)
            return ServiceResult<GroupAiMemoryDto>.Fail(
                $"This group reached the limit of {limits.Value.MaxAiMemoryItemsPerGroup} shared AI memories. Remove an older memory first.");

        var item = new GroupAiMemoryItem
        {
            TaskGroupId = actor.TaskGroupId,
            Category = category,
            Content = trimmed,
            IsPinned = isPinned && actor.IsAdminOrOwner,
            CreatedByUserId = actor.UserId,
            CreatedByName = $"@{actor.Username}"
        };

        db.GroupAiMemories.Add(item);
        db.ActivityLogs.Add(new ActivityLog
        {
            TaskGroupId = actor.TaskGroupId,
            EntityType = "GroupAiMemory",
            EntityId = item.Id,
            Action = "MemorySaved",
            Summary = $"@{actor.Username} saved a shared AI memory ({category}).",
            ActorUserId = actor.UserId,
            ActorDisplayName = actor.Username,
            IsAiAssisted = actor.IsAiAssisted
        });

        await db.SaveChangesAsync(ct);

        return ServiceResult<GroupAiMemoryDto>.Ok(new GroupAiMemoryDto(
            item.Id, item.Category, item.Content, item.IsPinned, item.CreatedByUserId, item.CreatedByName, item.CreatedAtUtc));
    }

    public async Task<ServiceResult> TogglePinAsync(GroupActorContext actor, Guid memoryId, CancellationToken ct = default)
    {
        if (!actor.IsAdminOrOwner)
            return ServiceResult.Forbidden("Only Group Owners or Admins can pin shared memories.");

        var item = await db.GroupAiMemories
            .FirstOrDefaultAsync(m => m.Id == memoryId && m.TaskGroupId == actor.TaskGroupId, ct);
        if (item is null) return ServiceResult.NotFound("Memory not found.");

        item.IsPinned = !item.IsPinned;
        await db.SaveChangesAsync(ct);
        return ServiceResult.Ok();
    }

    public async Task<ServiceResult> DeleteMemoryAsync(GroupActorContext actor, Guid memoryId, CancellationToken ct = default)
    {
        var item = await db.GroupAiMemories
            .FirstOrDefaultAsync(m => m.Id == memoryId && m.TaskGroupId == actor.TaskGroupId, ct);
        if (item is null) return ServiceResult.NotFound("Memory not found.");

        if (!actor.IsAdminOrOwner && item.CreatedByUserId != actor.UserId)
            return ServiceResult.Forbidden("You can only delete your own memories unless you are a Group Owner or Admin.");

        db.GroupAiMemories.Remove(item);
        await db.SaveChangesAsync(ct);
        return ServiceResult.Ok();
    }
}
