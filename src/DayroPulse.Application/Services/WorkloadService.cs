using DayroPulse.Application.Data;
using DayroPulse.Core.Enums;
using DayroPulse.Core.Interfaces;
using DayroPulse.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace DayroPulse.Application.Services;

/// <summary>
/// Computes group-scoped member workload, overallocation/paused warnings, and workload-aware assignee recommendations.
/// </summary>
public sealed class WorkloadService(IDayroPulseDbContext db) : IWorkloadService
{
    public async Task<IReadOnlyList<MemberWorkloadDto>> GetGroupWorkloadAsync(GroupActorContext actor, CancellationToken ct = default)
    {
        var memberships = await db.GroupMemberships
            .AsNoTracking()
            .Include(m => m.User)
            .Where(m => m.TaskGroupId == actor.TaskGroupId)
            .OrderByDescending(m => m.Role)
            .ThenBy(m => m.User!.DisplayName)
            .ToListAsync(ct);

        var openAssignments = await db.TaskAssignments
            .AsNoTracking()
            .Include(a => a.TaskItem)
            .Where(a => a.TaskItem != null && a.TaskItem.TaskGroupId == actor.TaskGroupId && a.TaskItem.Status != WorkTaskStatus.Done)
            .ToListAsync(ct);

        var now = DateTime.UtcNow;

        return memberships
            .Where(m => m.User is not null)
            .Select(m =>
            {
                var mine = openAssignments.Where(a => a.UserId == m.UserId).ToList();
                var activePoints = mine.Sum(a => a.AllocatedEffortPoints);
                var overdue = mine.Count(a => a.TaskItem!.DueDateUtc.HasValue && a.TaskItem.DueDateUtc.Value < now);
                var capacity = Math.Max(1, m.WeeklyCapacityPoints);
                var pct = Math.Round((activePoints / (double)capacity) * 100.0, 1);

                var band = m.Status == MemberStatus.Paused
                    ? "Paused"
                    : pct switch
                    {
                        > 100 => "Overallocated",
                        >= 80 => "Near Limit",
                        >= 40 => "Optimal",
                        _ => "Available"
                    };

                return new MemberWorkloadDto(
                    m.UserId,
                    m.User!.Username,
                    m.User.DisplayName,
                    m.Role,
                    m.Status,
                    capacity,
                    activePoints,
                    mine.Count,
                    overdue,
                    pct,
                    band);
            })
            .ToList();
    }

    public async Task<IReadOnlyList<AssigneeRecommendationDto>> RecommendAssigneesAsync(
        GroupActorContext actor,
        int effortPoints,
        int topN = 3,
        CancellationToken ct = default)
    {
        var workload = await GetGroupWorkloadAsync(actor, ct);

        return workload
            .Where(w => w.Status == MemberStatus.Active)
            .Select(w =>
            {
                var projected = Math.Round(((w.ActiveEffortPoints + effortPoints) / (double)w.WeeklyCapacityPoints) * 100.0, 1);
                return new AssigneeRecommendationDto(
                    w.UserId,
                    w.Username,
                    w.DisplayName,
                    w.ActiveEffortPoints,
                    w.WeeklyCapacityPoints,
                    projected,
                    $"{w.ActiveEffortPoints}/{w.WeeklyCapacityPoints} pts ({projected}% projected)");
            })
            .OrderBy(r => r.ProjectedUtilizationPercent > 100)
            .ThenBy(r => r.ProjectedUtilizationPercent)
            .Take(Math.Max(1, topN))
            .ToList();
    }

    public async Task<IReadOnlyList<OverallocationWarningDto>> EvaluateAssignmentWarningsAsync(
        GroupActorContext actor,
        IReadOnlyList<Guid> assigneeIds,
        int effortPoints,
        Guid? excludeTaskId = null,
        CancellationToken ct = default)
    {
        if (assigneeIds.Count == 0) return [];

        var distinctIds = assigneeIds.Distinct().ToList();
        var splitPoints = TaskService.CalculateSplitEffort(effortPoints, distinctIds.Count);

        var memberships = await db.GroupMemberships
            .AsNoTracking()
            .Include(m => m.User)
            .Where(m => m.TaskGroupId == actor.TaskGroupId && distinctIds.Contains(m.UserId))
            .ToListAsync(ct);

        var openAssignments = await db.TaskAssignments
            .AsNoTracking()
            .Include(a => a.TaskItem)
            .Where(a => a.TaskItem != null &&
                        a.TaskItem.TaskGroupId == actor.TaskGroupId &&
                        a.TaskItem.Status != WorkTaskStatus.Done &&
                        distinctIds.Contains(a.UserId) &&
                        (!excludeTaskId.HasValue || a.TaskItemId != excludeTaskId.Value))
            .ToListAsync(ct);

        var warnings = new List<OverallocationWarningDto>();
        foreach (var m in memberships.Where(x => x.User is not null))
        {
            var current = openAssignments.Where(a => a.UserId == m.UserId).Sum(a => a.AllocatedEffortPoints);
            var projected = current + splitPoints;

            if (m.Status == MemberStatus.Paused)
            {
                warnings.Add(new OverallocationWarningDto(
                    m.UserId, m.User!.Username, m.User.DisplayName, m.Status, projected, m.WeeklyCapacityPoints,
                    $"@{m.User.Username} is currently PAUSED in this group."));
            }
            else if (projected > m.WeeklyCapacityPoints)
            {
                warnings.Add(new OverallocationWarningDto(
                    m.UserId, m.User!.Username, m.User.DisplayName, m.Status, projected, m.WeeklyCapacityPoints,
                    $"@{m.User.Username} will be overallocated ({projected}/{m.WeeklyCapacityPoints} pts)."));
            }
        }
        return warnings;
    }
}
