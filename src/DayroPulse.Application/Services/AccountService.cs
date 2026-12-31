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
/// Handles self-service account registration (with optional automatic Join Code group entry),
/// Username/Email + Password sign-in, password updates, theme preference persistence, and active group switching.
/// </summary>
public sealed class AccountService(
    IDayroPulseDbContext db,
    IOptions<WorkspaceLimitsOptions> limits) : IAccountService
{
    private static readonly HashSet<string> AllowedThemes = ["obsidian", "daylight", "teal"];

    public async Task<ServiceResult<(UserAccount User, Guid? JoinedGroupId)>> SignUpAsync(
        SignUpRequest request,
        CancellationToken ct = default)
    {
        var displayName = request.DisplayName.Trim();
        var username = request.Username.Trim().TrimStart('@').ToLowerInvariant();
        var email = request.Email.Trim().ToLowerInvariant();

        if (string.IsNullOrWhiteSpace(displayName) || displayName.Length < 2)
            return ServiceResult<(UserAccount, Guid?)>.Fail("Display name must be at least 2 characters.");

        if (string.IsNullOrWhiteSpace(username) || username.Length < 2 || username.Any(c => !char.IsLetterOrDigit(c) && c != '_' && c != '-'))
            return ServiceResult<(UserAccount, Guid?)>.Fail("Username must be at least 2 characters (letters, numbers, _ or -).");

        if (string.IsNullOrWhiteSpace(email) || !email.Contains('@'))
            return ServiceResult<(UserAccount, Guid?)>.Fail("Please enter a valid email address.");

        if (string.IsNullOrWhiteSpace(request.Password) || request.Password.Length < 6)
            return ServiceResult<(UserAccount, Guid?)>.Fail("Password must be at least 6 characters.");

        if (await db.Users.AnyAsync(u => u.Username.ToLower() == username, ct))
            return ServiceResult<(UserAccount, Guid?)>.Fail($"Username '@{username}' is already taken.");

        if (await db.Users.AnyAsync(u => u.Email.ToLower() == email, ct))
            return ServiceResult<(UserAccount, Guid?)>.Fail("An account with this email already exists.");

        var normalizedJoinCode = TokenCrypto.NormalizeJoinCode(request.JoinCode);
        var createGroupName = request.CreateGroupName?.Trim() ?? string.Empty;
        var createGroupDesc = request.CreateGroupDescription?.Trim() ?? string.Empty;

        if (!string.IsNullOrWhiteSpace(createGroupName) && !string.IsNullOrWhiteSpace(normalizedJoinCode))
            return ServiceResult<(UserAccount, Guid?)>.Fail("Choose either joining an existing group or creating a new group during sign-up.");

        if (!string.IsNullOrWhiteSpace(createGroupName) && createGroupName.Length < 2)
            return ServiceResult<(UserAccount, Guid?)>.Fail("Group name must be at least 2 characters.");

        // Validate optional Join Code BEFORE creating the account so sign-up fails atomically on bad codes
        TaskGroup? targetGroup = null;
        if (!string.IsNullOrWhiteSpace(normalizedJoinCode))
        {
            targetGroup = await db.TaskGroups
                .Include(g => g.Memberships)
                .FirstOrDefaultAsync(g => g.JoinCode.ToUpper() == normalizedJoinCode, ct);

            if (targetGroup is null)
                return ServiceResult<(UserAccount, Guid?)>.Fail($"Group code '{normalizedJoinCode}' was not found. Double-check the code or leave it blank to create your own group.");

            if (targetGroup.IsJoinCodeLocked)
                return ServiceResult<(UserAccount, Guid?)>.Fail("This group's join code is currently locked by its Owner.");

            if (targetGroup.Memberships.Count >= limits.Value.MaxMembersPerGroup)
                return ServiceResult<(UserAccount, Guid?)>.Fail($"This group has reached the current limit of {limits.Value.MaxMembersPerGroup} members.");
        }

        // If creating a group right on sign-up, always use a server-randomized code (never user-typed).
        string? newGroupJoinCode = null;
        if (!string.IsNullOrWhiteSpace(createGroupName))
        {
            if (TokenCrypto.IsValidGeneratedJoinCode(request.VerifiedGeneratedJoinCode))
            {
                var candidate = request.VerifiedGeneratedJoinCode!.Trim().ToUpperInvariant();
                if (!await db.TaskGroups.AnyAsync(g => g.JoinCode == candidate, ct))
                    newGroupJoinCode = candidate;
            }

            newGroupJoinCode ??= await GenerateUniqueJoinCodeAsync(ct);
        }

        var user = new UserAccount
        {
            DisplayName = displayName,
            Username = username,
            Email = email,
            PasswordHash = TokenCrypto.HashPassword(request.Password),
            PreferredTheme = "obsidian",
            ActiveGroupId = targetGroup?.Id,
            LastLoginAtUtc = DateTime.UtcNow
        };

        db.Users.Add(user);

        Guid? initialGroupId = targetGroup?.Id;

        if (targetGroup is not null)
        {
            db.GroupMemberships.Add(new GroupMembership
            {
                TaskGroupId = targetGroup.Id,
                UserId = user.Id,
                Role = GroupRole.Member,
                Status = MemberStatus.Active,
                JobTitle = "Member",
                WeeklyCapacityPoints = 20
            });

            db.ActivityLogs.Add(new ActivityLog
            {
                TaskGroupId = targetGroup.Id,
                EntityType = "Member",
                EntityId = user.Id,
                Action = "Joined",
                Summary = $"{user.DisplayName} (@{user.Username}) joined '{targetGroup.Name}' via group code.",
                ActorUserId = user.Id,
                ActorDisplayName = user.Username
            });
        }
        else if (!string.IsNullOrWhiteSpace(createGroupName) && !string.IsNullOrWhiteSpace(newGroupJoinCode))
        {
            var newGroup = new TaskGroup
            {
                Name = createGroupName,
                Description = createGroupDesc,
                AccentColor = "#14B8A6",
                JoinCode = newGroupJoinCode,
                CreatedByUserId = user.Id
            };

            db.TaskGroups.Add(newGroup);
            db.GroupMemberships.Add(new GroupMembership
            {
                TaskGroupId = newGroup.Id,
                UserId = user.Id,
                Role = GroupRole.Owner,
                Status = MemberStatus.Active,
                JobTitle = "Group Owner",
                WeeklyCapacityPoints = 20
            });

            db.GroupTracks.Add(new GroupTrack
            {
                TaskGroupId = newGroup.Id,
                Name = "General",
                ColorHex = newGroup.AccentColor
            });

            user.ActiveGroupId = newGroup.Id;
            initialGroupId = newGroup.Id;

            db.ActivityLogs.Add(new ActivityLog
            {
                TaskGroupId = newGroup.Id,
                EntityType = "TaskGroup",
                EntityId = newGroup.Id,
                Action = "Created",
                Summary = $"{user.DisplayName} (@{user.Username}) created Task Group '{newGroup.Name}' during sign-up.",
                ActorUserId = user.Id,
                ActorDisplayName = user.Username
            });
        }

        await db.SaveChangesAsync(ct);
        return ServiceResult<(UserAccount, Guid?)>.Ok((user, initialGroupId));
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

    public async Task<ServiceResult<UserAccount>> AuthenticateAsync(
        string usernameOrEmail,
        string password,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(usernameOrEmail) || string.IsNullOrWhiteSpace(password))
            return ServiceResult<UserAccount>.Fail("Enter your username/email and password.");

        var id = usernameOrEmail.Trim().TrimStart('@').ToLowerInvariant();
        var user = await db.Users.FirstOrDefaultAsync(
            u => u.Username.ToLower() == id || u.Email.ToLower() == id,
            ct);

        if (user is null || !TokenCrypto.VerifyPassword(password, user.PasswordHash))
            return ServiceResult<UserAccount>.Fail("Invalid username/email or password.");

        user.LastLoginAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return ServiceResult<UserAccount>.Ok(user);
    }

    public async Task<ServiceResult> ChangePasswordAsync(Guid userId, string currentPassword, string newPassword, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < 6)
            return ServiceResult.Fail("New password must be at least 6 characters.");

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null) return ServiceResult.NotFound("Account not found.");

        if (!TokenCrypto.VerifyPassword(currentPassword, user.PasswordHash))
            return ServiceResult.Fail("Current password is incorrect.");

        user.PasswordHash = TokenCrypto.HashPassword(newPassword);
        await db.SaveChangesAsync(ct);
        return ServiceResult.Ok();
    }

    public async Task<ServiceResult> UpdatePreferredThemeAsync(Guid userId, string theme, CancellationToken ct = default)
    {
        var normalized = theme.Trim().ToLowerInvariant();
        if (!AllowedThemes.Contains(normalized))
            return ServiceResult.Fail("Invalid theme selection.");

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null) return ServiceResult.NotFound("Account not found.");

        user.PreferredTheme = normalized;
        await db.SaveChangesAsync(ct);
        return ServiceResult.Ok();
    }

    public async Task<ServiceResult> SetActiveGroupAsync(Guid userId, Guid groupId, CancellationToken ct = default)
    {
        var isMember = await db.GroupMemberships.AnyAsync(m => m.UserId == userId && m.TaskGroupId == groupId, ct);
        if (!isMember) return ServiceResult.Forbidden("You are not a member of that Task Group.");

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null) return ServiceResult.NotFound("Account not found.");

        user.ActiveGroupId = groupId;
        await db.SaveChangesAsync(ct);
        return ServiceResult.Ok();
    }

    public async Task<AccountContext?> BuildAccountContextAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId, ct);

        if (user is null) return null;

        var groups = await db.GroupMemberships
            .AsNoTracking()
            .Where(m => m.UserId == userId && m.TaskGroup != null)
            .OrderBy(m => m.JoinedAtUtc)
            .Select(m => new UserGroupSummaryDto(
                m.TaskGroup!.Id,
                m.TaskGroup.Name,
                m.TaskGroup.Description,
                m.TaskGroup.AccentColor,
                m.TaskGroup.JoinCode,
                m.TaskGroup.IsJoinCodeLocked,
                m.Role,
                m.TaskGroup.Memberships.Count,
                m.TaskGroup.Tasks.Count(t => t.Status != WorkTaskStatus.Done),
                m.TaskGroup.CreatedByUserId == userId))
            .ToListAsync(ct);

        var activeGroupId = user.ActiveGroupId.HasValue && groups.Any(g => g.GroupId == user.ActiveGroupId.Value)
            ? user.ActiveGroupId
            : groups.FirstOrDefault()?.GroupId;

        return new AccountContext(
            user.Id,
            user.Username,
            user.Email,
            user.DisplayName,
            AllowedThemes.Contains(user.PreferredTheme) ? user.PreferredTheme : "obsidian",
            activeGroupId,
            groups);
    }

    public async Task<GroupActorContext?> BuildGroupActorAsync(Guid userId, Guid? explicitGroupId = null, CancellationToken ct = default)
    {
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null) return null;

        var targetGroupId = explicitGroupId ?? user.ActiveGroupId;

        GroupMembership? membership = null;
        if (targetGroupId.HasValue)
        {
            membership = await db.GroupMemberships
                .AsNoTracking()
                .Include(m => m.TaskGroup)
                .FirstOrDefaultAsync(m => m.UserId == userId && m.TaskGroupId == targetGroupId.Value, ct);
        }

        membership ??= await db.GroupMemberships
            .AsNoTracking()
            .Include(m => m.TaskGroup)
            .Where(m => m.UserId == userId)
            .OrderBy(m => m.JoinedAtUtc)
            .FirstOrDefaultAsync(ct);

        if (membership?.TaskGroup is null) return null;

        return new GroupActorContext(
            user.Id,
            user.Username,
            user.DisplayName,
            membership.TaskGroupId,
            membership.TaskGroup.Name,
            membership.Role,
            membership.Status);
    }
}
