using DayroPulse.Application.Data;
using DayroPulse.Application.Security;
using DayroPulse.Core.Configuration;
using DayroPulse.Core.Entities;
using DayroPulse.Core.Enums;
using DayroPulse.Core.Interfaces;
using DayroPulse.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DayroPulse.Application.Services;

/// <summary>
/// Manages Task Group creation (max 1 per user), joining by unique code (max 2 groups per user),
/// Join Code rotation/locking, per-group Owner/Admin/Member roles, tracks, and cycles.
/// </summary>
public sealed class GroupService(
    IDayroPulseDbContext db,
    INotificationService notificationService,
    IOptions<WorkspaceLimitsOptions> limits) : IGroupService
{
    public Task<string> GenerateAvailableJoinCodeAsync(CancellationToken ct = default) =>
        GenerateUniqueJoinCodeAsync(ct);

    public async Task<GroupQuotaStatusDto> GetQuotaStatusAsync(Guid userId, CancellationToken ct = default)
    {
        var createdCount = await db.TaskGroups.CountAsync(g => g.CreatedByUserId == userId, ct);
        var joinedCount = await db.GroupMemberships.CountAsync(m => m.UserId == userId, ct);
        return new GroupQuotaStatusDto(
            createdCount,
            limits.Value.MaxGroupsCreatedPerUser,
            joinedCount,
            limits.Value.MaxGroupsJoinedPerUser);
    }

    public async Task<ServiceResult<UserGroupSummaryDto>> CreateGroupAsync(
        Guid userId,
        CreateGroupRequest request,
        CancellationToken ct = default)
    {
        var name = request.Name.Trim();
        if (string.IsNullOrWhiteSpace(name) || name.Length < 2)
            return ServiceResult<UserGroupSummaryDto>.Fail("Group name must be at least 2 characters.");

        var quota = await GetQuotaStatusAsync(userId, ct);
        if (quota.CreatedCount >= quota.MaxCreated)
            return ServiceResult<UserGroupSummaryDto>.Fail(
                $"You can create up to {quota.MaxCreated} Task Group on your current plan.");

        if (quota.JoinedCount >= quota.MaxJoined)
            return ServiceResult<UserGroupSummaryDto>.Fail(
                $"You are already in {quota.JoinedCount}/{quota.MaxJoined} Task Groups. Leave a group before creating a new one.");

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null) return ServiceResult<UserGroupSummaryDto>.NotFound("Account not found.");

        var joinCode = await GenerateUniqueJoinCodeAsync(ct);
        var group = new TaskGroup
        {
            Name = name,
            Description = request.Description.Trim(),
            AccentColor = string.IsNullOrWhiteSpace(request.AccentColor) ? "#14B8A6" : request.AccentColor.Trim(),
            JoinCode = joinCode,
            CreatedByUserId = userId
        };

        db.TaskGroups.Add(group);
        db.GroupMemberships.Add(new GroupMembership
        {
            TaskGroupId = group.Id,
            UserId = userId,
            Role = GroupRole.Owner,
            Status = MemberStatus.Active,
            JobTitle = "Group Owner",
            WeeklyCapacityPoints = 20
        });

        // Seed a clean default "General" track so creating tasks is effortless immediately
        db.GroupTracks.Add(new GroupTrack
        {
            TaskGroupId = group.Id,
            Name = "General",
            ColorHex = group.AccentColor
        });

        user.ActiveGroupId = group.Id;

        db.ActivityLogs.Add(new ActivityLog
        {
            TaskGroupId = group.Id,
            EntityType = "TaskGroup",
            EntityId = group.Id,
            Action = "Created",
            Summary = $"{user.DisplayName} (@{user.Username}) created Task Group '{group.Name}'.",
            ActorUserId = userId,
            ActorDisplayName = user.Username
        });

        await db.SaveChangesAsync(ct);

        return ServiceResult<UserGroupSummaryDto>.Ok(new UserGroupSummaryDto(
            group.Id, group.Name, group.Description, group.AccentColor, group.JoinCode,
            group.IsJoinCodeLocked, GroupRole.Owner, 1, 0, true));
    }

    public async Task<ServiceResult<UserGroupSummaryDto>> JoinGroupByCodeAsync(
        Guid userId,
        string joinCode,
        CancellationToken ct = default)
    {
        var code = TokenCrypto.NormalizeJoinCode(joinCode);
        if (string.IsNullOrWhiteSpace(code))
            return ServiceResult<UserGroupSummaryDto>.Fail("Enter a valid Group Join Code.");

        var group = await db.TaskGroups
            .Include(g => g.Memberships)
            .Include(g => g.Tasks)
            .FirstOrDefaultAsync(g => g.JoinCode.ToUpper() == code, ct);

        if (group is null)
            return ServiceResult<UserGroupSummaryDto>.NotFound($"No Task Group matched code '{code}'.");

        if (group.Memberships.Any(m => m.UserId == userId))
            return ServiceResult<UserGroupSummaryDto>.Fail($"You are already a member of '{group.Name}'.");

        if (group.IsJoinCodeLocked)
            return ServiceResult<UserGroupSummaryDto>.Fail("This group's Join Code is currently locked by its Owner.");

        var quota = await GetQuotaStatusAsync(userId, ct);
        if (!quota.CanJoinMore)
            return ServiceResult<UserGroupSummaryDto>.Fail(
                $"You can belong to a maximum of {quota.MaxJoined} Task Groups right now.");

        if (group.Memberships.Count >= limits.Value.MaxMembersPerGroup)
            return ServiceResult<UserGroupSummaryDto>.Fail(
                $"'{group.Name}' has reached its maximum of {limits.Value.MaxMembersPerGroup} members.");

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null) return ServiceResult<UserGroupSummaryDto>.NotFound("Account not found.");

        db.GroupMemberships.Add(new GroupMembership
        {
            TaskGroupId = group.Id,
            UserId = userId,
            Role = GroupRole.Member,
            Status = MemberStatus.Active,
            JobTitle = "Member",
            WeeklyCapacityPoints = 20
        });

        user.ActiveGroupId = group.Id;

        db.ActivityLogs.Add(new ActivityLog
        {
            TaskGroupId = group.Id,
            EntityType = "Member",
            EntityId = userId,
            Action = "Joined",
            Summary = $"{user.DisplayName} (@{user.Username}) joined '{group.Name}' using the group code.",
            ActorUserId = userId,
            ActorDisplayName = user.Username
        });

        await db.SaveChangesAsync(ct);

        // Notify group owner & admins
        foreach (var admin in group.Memberships.Where(m => m.Role is GroupRole.Owner or GroupRole.Admin))
        {
            await notificationService.NotifyAsync(
                admin.UserId,
                group.Id,
                NotificationType.MemberJoined,
                $"New Member Joined {group.Name}",
                $"{user.DisplayName} (@{user.Username}) joined via your group code.",
                "/team",
                ct);
        }

        return ServiceResult<UserGroupSummaryDto>.Ok(new UserGroupSummaryDto(
            group.Id, group.Name, group.Description, group.AccentColor, group.JoinCode,
            group.IsJoinCodeLocked, GroupRole.Member, group.Memberships.Count + 1,
            group.Tasks.Count(t => t.Status != WorkTaskStatus.Done), false));
    }

    public async Task<ServiceResult> LeaveGroupAsync(Guid userId, Guid groupId, CancellationToken ct = default)
    {
        var membership = await db.GroupMemberships
            .Include(m => m.TaskGroup)
            .FirstOrDefaultAsync(m => m.UserId == userId && m.TaskGroupId == groupId, ct);

        if (membership is null) return ServiceResult.NotFound("Membership not found.");

        if (membership.Role == GroupRole.Owner)
            return ServiceResult.Fail("Group Owners cannot leave their own group without transferring ownership first.");

        db.GroupMemberships.Remove(membership);

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is not null && user.ActiveGroupId == groupId)
        {
            user.ActiveGroupId = await db.GroupMemberships
                .Where(m => m.UserId == userId && m.TaskGroupId != groupId)
                .Select(m => (Guid?)m.TaskGroupId)
                .FirstOrDefaultAsync(ct);
        }

        await db.SaveChangesAsync(ct);
        return ServiceResult.Ok();
    }

    public async Task<ServiceResult<string>> RegenerateJoinCodeAsync(GroupActorContext actor, CancellationToken ct = default)
    {
        if (!actor.IsAdminOrOwner)
            return ServiceResult<string>.Forbidden("Only Group Owners or Admins can regenerate the Join Code.");

        var group = await db.TaskGroups.FirstOrDefaultAsync(g => g.Id == actor.TaskGroupId, ct);
        if (group is null) return ServiceResult<string>.NotFound("Group not found.");

        group.JoinCode = await GenerateUniqueJoinCodeAsync(ct);
        db.ActivityLogs.Add(new ActivityLog
        {
            TaskGroupId = actor.TaskGroupId,
            EntityType = "TaskGroup",
            EntityId = group.Id,
            Action = "JoinCodeRotated",
            Summary = $"@{actor.Username} regenerated the group join code.",
            ActorUserId = actor.UserId,
            ActorDisplayName = actor.Username
        });

        await db.SaveChangesAsync(ct);
        return ServiceResult<string>.Ok(group.JoinCode);
    }

    public async Task<ServiceResult<bool>> ToggleJoinCodeLockAsync(GroupActorContext actor, CancellationToken ct = default)
    {
        if (!actor.IsAdminOrOwner)
            return ServiceResult<bool>.Forbidden("Only Group Owners or Admins can lock or unlock the Join Code.");

        var group = await db.TaskGroups.FirstOrDefaultAsync(g => g.Id == actor.TaskGroupId, ct);
        if (group is null) return ServiceResult<bool>.NotFound("Group not found.");

        group.IsJoinCodeLocked = !group.IsJoinCodeLocked;
        await db.SaveChangesAsync(ct);
        return ServiceResult<bool>.Ok(group.IsJoinCodeLocked);
    }

    public async Task<IReadOnlyList<GroupMemberDto>> GetMembersAsync(GroupActorContext actor, CancellationToken ct = default)
    {
        var list = await db.GroupMemberships
            .AsNoTracking()
            .Include(m => m.User)
            .Where(m => m.TaskGroupId == actor.TaskGroupId)
            .OrderByDescending(m => m.Role)
            .ThenBy(m => m.User!.DisplayName)
            .ToListAsync(ct);

        return list
            .Where(m => m.User is not null)
            .Select(m => new GroupMemberDto(
                m.UserId,
                m.User!.Username,
                m.User.DisplayName,
                m.User.Email,
                m.Role,
                m.Status,
                m.JobTitle,
                m.WeeklyCapacityPoints,
                m.JoinedAtUtc))
            .ToList();
    }

    public async Task<ServiceResult> UpdateMemberRoleAsync(
        GroupActorContext actor,
        Guid targetUserId,
        GroupRole newRole,
        CancellationToken ct = default)
    {
        if (!actor.IsOwner)
            return ServiceResult.Forbidden("Only the Group Owner can promote or demote Admins.");

        if (newRole == GroupRole.Owner)
            return ServiceResult.Fail("Promote members to Admin; Owner stays unique per group.");

        var membership = await db.GroupMemberships
            .Include(m => m.User)
            .FirstOrDefaultAsync(m => m.TaskGroupId == actor.TaskGroupId && m.UserId == targetUserId, ct);

        if (membership is null) return ServiceResult.NotFound("Member not found in this group.");
        if (membership.Role == GroupRole.Owner) return ServiceResult.Fail("Cannot change the Owner's role.");

        membership.Role = newRole;
        db.ActivityLogs.Add(new ActivityLog
        {
            TaskGroupId = actor.TaskGroupId,
            EntityType = "Member",
            EntityId = targetUserId,
            Action = "RoleUpdated",
            Summary = $"@{actor.Username} changed @{membership.User?.Username}'s role to {newRole}.",
            ActorUserId = actor.UserId,
            ActorDisplayName = actor.Username
        });

        await db.SaveChangesAsync(ct);
        return ServiceResult.Ok();
    }

    public async Task<ServiceResult> UpdateMemberStatusAndCapacityAsync(
        GroupActorContext actor,
        Guid targetUserId,
        MemberStatus status,
        int weeklyCapacityPoints,
        string jobTitle,
        CancellationToken ct = default)
    {
        if (!actor.IsAdminOrOwner && actor.UserId != targetUserId)
            return ServiceResult.Forbidden("Only Group Admins/Owners or the member themselves can update capacity.");

        var membership = await db.GroupMemberships
            .FirstOrDefaultAsync(m => m.TaskGroupId == actor.TaskGroupId && m.UserId == targetUserId, ct);

        if (membership is null) return ServiceResult.NotFound("Member not found in this group.");

        membership.Status = status;
        membership.WeeklyCapacityPoints = Math.Clamp(weeklyCapacityPoints, 1, 100);
        if (!string.IsNullOrWhiteSpace(jobTitle)) membership.JobTitle = jobTitle.Trim();

        await db.SaveChangesAsync(ct);
        return ServiceResult.Ok();
    }

    public async Task<ServiceResult> RemoveMemberAsync(GroupActorContext actor, Guid targetUserId, CancellationToken ct = default)
    {
        if (!actor.IsOwner)
            return ServiceResult.Forbidden("Only the Group Owner can remove members.");

        var membership = await db.GroupMemberships
            .FirstOrDefaultAsync(m => m.TaskGroupId == actor.TaskGroupId && m.UserId == targetUserId, ct);

        if (membership is null) return ServiceResult.NotFound("Member not found.");
        if (membership.Role == GroupRole.Owner) return ServiceResult.Fail("Cannot remove the Group Owner.");

        db.GroupMemberships.Remove(membership);
        await db.SaveChangesAsync(ct);
        return ServiceResult.Ok();
    }

    public async Task<IReadOnlyList<TrackDto>> GetTracksAsync(GroupActorContext actor, CancellationToken ct = default)
    {
        var tracks = await db.GroupTracks
            .AsNoTracking()
            .Where(t => t.TaskGroupId == actor.TaskGroupId)
            .OrderBy(t => t.Name)
            .ToListAsync(ct);

        var openCounts = await db.Tasks
            .AsNoTracking()
            .Where(t => t.TaskGroupId == actor.TaskGroupId && t.Status != WorkTaskStatus.Done && t.TrackId != null)
            .GroupBy(t => t.TrackId!.Value)
            .Select(g => new { TrackId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.TrackId, x => x.Count, ct);

        return tracks.Select(t => new TrackDto(t.Id, t.Name, t.ColorHex, openCounts.GetValueOrDefault(t.Id, 0))).ToList();
    }

    public async Task<ServiceResult<TrackDto>> CreateTrackAsync(GroupActorContext actor, string name, string colorHex, CancellationToken ct = default)
    {
        if (!actor.IsAdminOrOwner)
            return ServiceResult<TrackDto>.Forbidden("Only Group Owners or Admins can create tracks.");

        var trimmed = name.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            return ServiceResult<TrackDto>.Fail("Track name is required.");

        if (await db.GroupTracks.AnyAsync(t => t.TaskGroupId == actor.TaskGroupId && t.Name.ToLower() == trimmed.ToLower(), ct))
            return ServiceResult<TrackDto>.Fail("A track with that name already exists in this group.");

        var track = new GroupTrack
        {
            TaskGroupId = actor.TaskGroupId,
            Name = trimmed,
            ColorHex = string.IsNullOrWhiteSpace(colorHex) ? "#14B8A6" : colorHex.Trim()
        };
        db.GroupTracks.Add(track);
        await db.SaveChangesAsync(ct);
        return ServiceResult<TrackDto>.Ok(new TrackDto(track.Id, track.Name, track.ColorHex, 0));
    }

    public async Task<IReadOnlyList<CycleDto>> GetCyclesAsync(GroupActorContext actor, CancellationToken ct = default)
    {
        var cycles = await db.GroupCycles
            .AsNoTracking()
            .Where(c => c.TaskGroupId == actor.TaskGroupId)
            .OrderByDescending(c => c.StartDate)
            .ToListAsync(ct);

        var counts = await db.Tasks
            .AsNoTracking()
            .Where(t => t.TaskGroupId == actor.TaskGroupId && t.CycleId != null)
            .GroupBy(t => t.CycleId!.Value)
            .Select(g => new { CycleId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.CycleId, x => x.Count, ct);

        return cycles.Select(c => new CycleDto(c.Id, c.Name, c.StartDate, c.EndDate, c.IsActive, counts.GetValueOrDefault(c.Id, 0))).ToList();
    }

    public async Task<ServiceResult<CycleDto>> CreateCycleAsync(
        GroupActorContext actor,
        string name,
        DateOnly startDate,
        DateOnly endDate,
        CancellationToken ct = default)
    {
        if (!actor.IsAdminOrOwner)
            return ServiceResult<CycleDto>.Forbidden("Only Group Owners or Admins can create cycles.");

        if (string.IsNullOrWhiteSpace(name))
            return ServiceResult<CycleDto>.Fail("Cycle name is required.");

        if (endDate < startDate)
            return ServiceResult<CycleDto>.Fail("End date must be on or after start date.");

        var cycle = new GroupCycle
        {
            TaskGroupId = actor.TaskGroupId,
            Name = name.Trim(),
            StartDate = startDate,
            EndDate = endDate,
            IsActive = true
        };
        db.GroupCycles.Add(cycle);
        await db.SaveChangesAsync(ct);
        return ServiceResult<CycleDto>.Ok(new CycleDto(cycle.Id, cycle.Name, cycle.StartDate, cycle.EndDate, cycle.IsActive, 0));
    }

    private async Task<string> GenerateUniqueJoinCodeAsync(CancellationToken ct)
    {
        for (var i = 0; i < 10; i++)
        {
            var code = TokenCrypto.GenerateGroupJoinCode();
            if (!await db.TaskGroups.AnyAsync(g => g.JoinCode == code, ct))
                return code;
        }
        return $"DP-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
    }
}
