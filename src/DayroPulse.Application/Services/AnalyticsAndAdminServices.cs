using System.Text;
using System.Text.Json;
using DayroPulse.Application.Data;
using DayroPulse.Application.Security;
using DayroPulse.Core.Entities;
using DayroPulse.Core.Enums;
using DayroPulse.Core.Interfaces;
using DayroPulse.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace DayroPulse.Application.Services;

public sealed class AnalyticsService(
    IDayroPulseDbContext db,
    ITaskService taskService) : IAnalyticsService
{
    public async Task<AnalyticsOverviewDto> GetOverviewAsync(GroupActorContext actor, CancellationToken ct = default)
    {
        var tasks = await taskService.GetTasksAsync(actor, new TaskQueryFilter(), ct);
        var total = tasks.Count;
        var completed = tasks.Count(t => t.Status == WorkTaskStatus.Done);
        var inProgress = tasks.Count(t => t.Status is WorkTaskStatus.InProgress or WorkTaskStatus.InReview);
        var overdueList = tasks.Where(t => t.IsOverdue).OrderBy(t => t.DueDateUtc).ToList();
        var unassigned = tasks.Count(t => t.Assignees.Count == 0 && t.Status != WorkTaskStatus.Done);
        var completionRate = total == 0 ? 0.0 : Math.Round((completed / (double)total) * 100.0, 1);

        var aiCount = await db.ActivityLogs.CountAsync(a => a.TaskGroupId == actor.TaskGroupId && a.IsAiAssisted, ct);
        var memoryCount = await db.GroupAiMemories.CountAsync(m => m.TaskGroupId == actor.TaskGroupId, ct);

        var trackPerf = tasks
            .GroupBy(t => new { t.TrackName, t.TrackColorHex })
            .Select(g =>
            {
                var cTotal = g.Count();
                var cDone = g.Count(x => x.Status == WorkTaskStatus.Done);
                var cOverdue = g.Count(x => x.IsOverdue);
                return new TrackPerformanceDto(g.Key.TrackName, g.Key.TrackColorHex, cTotal, cDone, cOverdue,
                    cTotal == 0 ? 0 : Math.Round((cDone / (double)cTotal) * 100.0, 1));
            })
            .OrderByDescending(x => x.TotalTasks)
            .ToList();

        var byStatus = Enum.GetValues<WorkTaskStatus>()
            .Select(s => new StatusCountDto(s, tasks.Count(t => t.Status == s)))
            .ToList();

        return new AnalyticsOverviewDto(
            total, completed, inProgress, overdueList.Count, unassigned, completionRate,
            aiCount, memoryCount, trackPerf, byStatus, overdueList);
    }

    public async Task<IReadOnlyList<ActivityLog>> GetRecentActivityAsync(GroupActorContext actor, int take = 30, CancellationToken ct = default) =>
        await db.ActivityLogs.AsNoTracking()
            .Where(a => a.TaskGroupId == actor.TaskGroupId)
            .OrderByDescending(a => a.TimestampUtc)
            .Take(Math.Clamp(take, 1, 150))
            .ToListAsync(ct);

    public async Task<string> ExportTasksCsvAsync(GroupActorContext actor, TaskQueryFilter? filter = null, CancellationToken ct = default)
    {
        var tasks = await taskService.GetTasksAsync(actor, filter, ct);
        var sb = new StringBuilder();
        sb.AppendLine("Id,Title,Track,Cycle,Status,Priority,EffortPoints,DueDateUtc,Assignees,IsPrivate,LastUpdatedByAi,CreatedAtUtc");

        foreach (var t in tasks)
        {
            var assignees = string.Join("; ", t.Assignees.Select(a => $"@{a.Username} ({a.AllocatedEffortPoints}pts)"));
            sb.AppendLine(string.Join(",",
                CsvEscape(t.Id.ToString()),
                CsvEscape(t.Title),
                CsvEscape(t.TrackName),
                CsvEscape(t.CycleName ?? ""),
                CsvEscape(t.Status.ToString()),
                CsvEscape(t.Priority.ToString()),
                t.EffortPoints.ToString(),
                CsvEscape(t.DueDateUtc?.ToString("O") ?? ""),
                CsvEscape(assignees),
                t.IsPrivate ? "true" : "false",
                t.LastUpdatedByAi ? "true" : "false",
                CsvEscape(t.CreatedAtUtc.ToString("O"))));
        }
        return sb.ToString();
    }

    private static string CsvEscape(string v) =>
        (v.Contains(',') || v.Contains('"') || v.Contains('\n') || v.Contains('\r'))
            ? $"\"{v.Replace("\"", "\"\"")}\"" : v;
}

public sealed class PersonalAccessTokenService(
    IDayroPulseDbContext db,
    IAccountService accountService) : IPersonalAccessTokenService
{
    public async Task<ServiceResult<CreatedPatDto>> CreateTokenAsync(
        GroupActorContext actor,
        string name,
        string scopes,
        int? expiresInDays,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name)) return ServiceResult<CreatedPatDto>.Fail("Token name is required.");

        var raw = TokenCrypto.GenerateSecureToken("dp_pat_");
        var prefix = raw[..Math.Min(15, raw.Length)];
        var entity = new PersonalAccessToken
        {
            UserId = actor.UserId,
            TaskGroupId = actor.TaskGroupId,
            Name = name.Trim(),
            TokenPrefix = prefix,
            TokenHash = TokenCrypto.HashToken(raw),
            Scopes = string.IsNullOrWhiteSpace(scopes) ? "tasks:read,workload:read,memory:read" : scopes.Trim(),
            ExpiresAtUtc = expiresInDays is > 0 ? DateTime.UtcNow.AddDays(expiresInDays.Value) : null
        };
        db.PersonalAccessTokens.Add(entity);
        await db.SaveChangesAsync(ct);

        return ServiceResult<CreatedPatDto>.Ok(new CreatedPatDto(entity.Id, entity.Name, entity.TokenPrefix, raw, entity.Scopes, entity.ExpiresAtUtc));
    }

    public async Task<IReadOnlyList<PatSummaryDto>> GetOwnTokensAsync(GroupActorContext actor, CancellationToken ct = default) =>
        await db.PersonalAccessTokens.AsNoTracking()
            .Where(t => t.UserId == actor.UserId && t.TaskGroupId == actor.TaskGroupId)
            .OrderByDescending(t => t.CreatedAtUtc)
            .Select(t => new PatSummaryDto(t.Id, t.Name, t.TokenPrefix, t.Scopes, t.CreatedAtUtc, t.ExpiresAtUtc, t.LastUsedAtUtc, t.IsRevoked))
            .ToListAsync(ct);

    public async Task<ServiceResult> RevokeTokenAsync(GroupActorContext actor, Guid tokenId, CancellationToken ct = default)
    {
        var token = await db.PersonalAccessTokens.FirstOrDefaultAsync(t => t.Id == tokenId && t.UserId == actor.UserId, ct);
        if (token is null) return ServiceResult.NotFound("Token not found.");
        token.IsRevoked = true;
        await db.SaveChangesAsync(ct);
        return ServiceResult.Ok();
    }

    public async Task<(GroupActorContext? Actor, IReadOnlySet<string> Scopes)> AuthenticateTokenAsync(string rawToken, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rawToken)) return (null, new HashSet<string>());
        var hash = TokenCrypto.HashToken(rawToken.Trim());
        var pat = await db.PersonalAccessTokens.FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (pat is null || pat.IsRevoked || (pat.ExpiresAtUtc.HasValue && pat.ExpiresAtUtc.Value < DateTime.UtcNow))
            return (null, new HashSet<string>());

        var actor = await accountService.BuildGroupActorAsync(pat.UserId, pat.TaskGroupId, ct);
        if (actor is null) return (null, new HashSet<string>());

        pat.LastUsedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        var scopes = pat.Scopes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return (actor with { IsAiAssisted = true }, scopes);
    }
}

public sealed class DataMigrationService(IDayroPulseDbContext db) : IDataMigrationService
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public async Task<ServiceResult<string>> ExportGroupBackupJsonAsync(GroupActorContext actor, CancellationToken ct = default)
    {
        if (!actor.IsOwner)
            return ServiceResult<string>.Forbidden("Only the Group Owner can export a full group backup.");

        var group = await db.TaskGroups.AsNoTracking().FirstOrDefaultAsync(g => g.Id == actor.TaskGroupId, ct);
        if (group is null) return ServiceResult<string>.NotFound("Group not found.");

        var snapshot = new
        {
            version = "dayro-pulse-1.0",
            exportedAtUtc = DateTime.UtcNow,
            group = new { group.Id, group.Name, group.Description, group.AccentColor, group.JoinCode },
            tracks = await db.GroupTracks.AsNoTracking().Where(t => t.TaskGroupId == actor.TaskGroupId).ToListAsync(ct),
            cycles = await db.GroupCycles.AsNoTracking().Where(c => c.TaskGroupId == actor.TaskGroupId).ToListAsync(ct),
            memories = await db.GroupAiMemories.AsNoTracking().Where(m => m.TaskGroupId == actor.TaskGroupId).ToListAsync(ct),
            tasks = await db.Tasks.AsNoTracking().Where(t => t.TaskGroupId == actor.TaskGroupId).ToListAsync(ct)
        };

        return ServiceResult<string>.Ok(JsonSerializer.Serialize(snapshot, JsonOpts));
    }
}
