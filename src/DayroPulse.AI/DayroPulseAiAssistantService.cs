using System.ComponentModel;
using System.Text.Json;
using DayroPulse.Application.Data;
using DayroPulse.Core.Configuration;
using DayroPulse.Core.Entities;
using DayroPulse.Core.Enums;
using DayroPulse.Core.Interfaces;
using DayroPulse.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DayroPulse.AI;

/// <summary>
/// Dayro Pulse AI Copilot:
/// - Maintains a private personal chat thread per (TaskGroup, User).
/// - Automatically injects the Task Group's Shared AI Memory Bank into every turn so every member
///   shares the same group context (deadlines, conventions, skills, goals) with strict tenant isolation.
/// - Enforces human-in-the-loop approval cards for all mutations (tasks, status, comments, shared memories).
/// </summary>
public sealed class DayroPulseAiAssistantService(
    IDayroPulseDbContext db,
    ITaskService taskService,
    IWorkloadService workloadService,
    IGroupService groupService,
    IGroupMemoryService memoryService,
    IOptions<FeatureFlagsOptions> featureFlags,
    IOptions<AiOptions> aiOptions,
    ILogger<DayroPulseAiAssistantService> logger,
    IChatClient? chatClient = null) : IAiAssistantService
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };

    public bool IsAvailable =>
        featureFlags.Value.AiAssistantEnabled &&
        chatClient is not null &&
        !aiOptions.Value.Provider.Equals("Disabled", StringComparison.OrdinalIgnoreCase);

    public string ProviderStatusMessage => !featureFlags.Value.AiAssistantEnabled
        ? "AI Copilot is disabled via FeatureFlags."
        : chatClient is null
            ? "AI Copilot needs AI:GeminiApiKey configured."
            : $"Connected ({aiOptions.Value.Provider} · {aiOptions.Value.Model})";

    public async Task<IReadOnlyList<AiChatTurnDto>> GetPersonalHistoryAsync(GroupActorContext actor, CancellationToken ct = default)
    {
        var messages = await db.PersonalAiMessages
            .AsNoTracking()
            .Where(m => m.TaskGroupId == actor.TaskGroupId && m.UserId == actor.UserId)
            .OrderBy(m => m.CreatedAtUtc)
            .Take(40)
            .ToListAsync(ct);

        return messages.Select(m => new AiChatTurnDto(m.Role, m.Content, m.CreatedAtUtc)).ToList();
    }

    public async Task ClearPersonalHistoryAsync(GroupActorContext actor, CancellationToken ct = default)
    {
        var mine = await db.PersonalAiMessages
            .Where(m => m.TaskGroupId == actor.TaskGroupId && m.UserId == actor.UserId)
            .ToListAsync(ct);
        db.PersonalAiMessages.RemoveRange(mine);
        await db.SaveChangesAsync(ct);
    }

    public async Task<ServiceResult<TaskAutoFillDraftDto>> AutoFillTaskFromTextAsync(
        GroupActorContext actor,
        string rawInput,
        CancellationToken ct = default)
    {
        if (!IsAvailable || chatClient is null)
            return ServiceResult<TaskAutoFillDraftDto>.Fail(ProviderStatusMessage);

        if (string.IsNullOrWhiteSpace(rawInput))
            return ServiceResult<TaskAutoFillDraftDto>.Fail("Paste a note or WhatsApp message first.");

        try
        {
            var tracks = await groupService.GetTracksAsync(actor, ct);
            var memories = await memoryService.GetMemoriesAsync(actor, ct);
            var trackNames = string.Join(", ", tracks.Select(t => t.Name));
            var memoryBlock = memories.Count > 0
                ? string.Join("\n", memories.Take(20).Select(m => $"- [{m.Category}] {m.Content}"))
                : "(No shared group memories yet)";

            var prompt = $$"""
                Extract a structured task draft for Dayro Pulse group '{{actor.TaskGroupName}}'.
                Today's UTC date is {{DateTime.UtcNow:yyyy-MM-dd}}.
                Available tracks: {{trackNames}}.
                Shared Group Memory:
                {{memoryBlock}}

                Return ONLY valid JSON (no markdown fences):
                {
                  "title": "concise title (max 120 chars)",
                  "description": "clear notes / deliverables",
                  "priority": "Low|Medium|High|Urgent",
                  "effortPoints": 3,
                  "dueDateIso": "yyyy-MM-dd or null",
                  "trackName": "best matching track name",
                  "reasoning": "one sentence explaining choices"
                }

                Input:
                {{rawInput.Trim()}}
                """;

            var response = await chatClient.GetResponseAsync(
                [
                    new ChatMessage(ChatRole.System, "You extract structured task drafts for Dayro Pulse. Output strict JSON only."),
                    new ChatMessage(ChatRole.User, prompt)
                ],
                cancellationToken: ct);

            var parsed = JsonSerializer.Deserialize<AutoFillRawPayload>(StripCodeFences(response.Text ?? "{}"), JsonOpts);
            if (parsed is null || string.IsNullOrWhiteSpace(parsed.Title))
                return ServiceResult<TaskAutoFillDraftDto>.Fail("AI returned an incomplete draft.");

            var priority = Enum.TryParse<TaskPriority>(parsed.Priority, true, out var p) ? p : TaskPriority.Medium;
            var effort = Math.Clamp(parsed.EffortPoints is > 0 ? parsed.EffortPoints.Value : 3, 1, 20);
            DateTime? dueDate = DateTime.TryParse(parsed.DueDateIso, out var dt) ? DateTime.SpecifyKind(dt, DateTimeKind.Utc) : null;

            var matchedTrack = tracks.FirstOrDefault(t => t.Name.Equals(parsed.TrackName?.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? tracks.FirstOrDefault();

            var recs = await workloadService.RecommendAssigneesAsync(actor, effort, topN: 1, ct);

            return ServiceResult<TaskAutoFillDraftDto>.Ok(new TaskAutoFillDraftDto(
                parsed.Title.Trim()[..Math.Min(parsed.Title.Trim().Length, 200)],
                parsed.Description?.Trim() ?? string.Empty,
                priority,
                effort,
                dueDate,
                matchedTrack?.Id,
                recs.Select(r => r.UserId).ToList(),
                parsed.Reasoning?.Trim() ?? "Extracted using shared group context and current workload."));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Dayro Pulse AI Auto-Fill error.");
            return ServiceResult<TaskAutoFillDraftDto>.Fail($"AI Auto-Fill error: {ex.Message}");
        }
    }

    public async Task<ServiceResult<AiChatTurnDto>> ChatAsync(
        GroupActorContext actor,
        string userMessage,
        CancellationToken ct = default)
    {
        if (!IsAvailable || chatClient is null)
            return ServiceResult<AiChatTurnDto>.Fail(ProviderStatusMessage);

        if (string.IsNullOrWhiteSpace(userMessage))
            return ServiceResult<AiChatTurnDto>.Fail("Enter a message for Dayro Pulse AI.");

        var trimmedInput = userMessage.Trim();
        var createdProposals = new List<AgentProposalDto>();

        try
        {
            var memories = await memoryService.GetMemoriesAsync(actor, ct);
            var history = await GetPersonalHistoryAsync(actor, ct);

            var memoryContext = memories.Count > 0
                ? string.Join("\n", memories.Take(30).Select(m => $"- [{m.Category}{(m.IsPinned ? " ★" : "")}] {m.Content} (saved by {m.CreatedByName})"))
                : "(No shared memories saved yet — if the user tells you something the whole group should remember, call propose_save_memory.)";

            var tools = BuildTools(actor, createdProposals, ct);
            var invokingClient = new ChatClientBuilder(chatClient).UseFunctionInvocation().Build();

            var messages = new List<ChatMessage>
            {
                new(ChatRole.System, $"""
                    You are Dayro Pulse AI, the collaborative assistant for Task Group '{actor.TaskGroupName}'.
                    Active member: {actor.DisplayName} (@{actor.Username}, Role: {actor.Role}, CanAssignTasks: {actor.CanAssignTasks}).
                    Today's UTC date: {DateTime.UtcNow:yyyy-MM-dd}.

                    SHARED GROUP MEMORY BANK (shared across all members of '{actor.TaskGroupName}'):
                    {memoryContext}

                    STRICT RULES:
                    1. Always use tools to look up real tasks and workload in '{actor.TaskGroupName}'. Never invent tasks or usernames.
                    2. Whenever a user asks you to remember a group rule, deadline, convention, or member specialty for everyone in the group, call `propose_save_memory` so they can approve adding it to the Shared Group Memory Bank.
                    3. Never claim a task was created, updated, or assigned directly — always use `propose_*` tools so an Approval Card appears.
                    4. Only Group Owners and Admins can create or assign tasks. If a regular Member asks to create/assign a task, politely explain the group's Owner/Admin assignment rule.
                    5. Keep responses concise, helpful, and structured.
                    """)
            };

            foreach (var turn in history.TakeLast(10))
                messages.Add(new ChatMessage(turn.Role == "user" ? ChatRole.User : ChatRole.Assistant, turn.Content));

            messages.Add(new ChatMessage(ChatRole.User, trimmedInput));

            var response = await invokingClient.GetResponseAsync(messages, new ChatOptions { Tools = tools }, ct);

            var replyText = string.IsNullOrWhiteSpace(response.Text)
                ? (createdProposals.Count > 0 ? "I prepared the proposal card(s) in your Approval Queue for review." : "Done.")
                : response.Text.Trim();

            // Persist personal chat turns privately per (TaskGroupId, UserId)
            db.PersonalAiMessages.Add(new PersonalAiMessage
            {
                TaskGroupId = actor.TaskGroupId,
                UserId = actor.UserId,
                Role = "user",
                Content = trimmedInput,
                CreatedAtUtc = DateTime.UtcNow
            });
            db.PersonalAiMessages.Add(new PersonalAiMessage
            {
                TaskGroupId = actor.TaskGroupId,
                UserId = actor.UserId,
                Role = "assistant",
                Content = replyText,
                CreatedAtUtc = DateTime.UtcNow.AddMilliseconds(5)
            });
            await db.SaveChangesAsync(ct);

            return ServiceResult<AiChatTurnDto>.Ok(new AiChatTurnDto("assistant", replyText, DateTime.UtcNow, createdProposals));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Dayro Pulse AI Copilot error.");
            return ServiceResult<AiChatTurnDto>.Fail($"Dayro Pulse AI error: {ex.Message}");
        }
    }

    public async Task<IReadOnlyList<AgentProposalDto>> GetPendingProposalsAsync(GroupActorContext actor, CancellationToken ct = default) =>
        await db.AgentActionProposals.AsNoTracking()
            .Where(p => p.TaskGroupId == actor.TaskGroupId && p.RequestedByUserId == actor.UserId && p.Status == AgentProposalStatus.Pending)
            .OrderByDescending(p => p.CreatedAtUtc)
            .Select(p => MapProposal(p))
            .ToListAsync(ct);

    public async Task<ServiceResult<AgentProposalDto>> ApproveProposalAsync(GroupActorContext actor, Guid proposalId, CancellationToken ct = default)
    {
        var proposal = await db.AgentActionProposals
            .FirstOrDefaultAsync(p => p.Id == proposalId && p.TaskGroupId == actor.TaskGroupId, ct);

        if (proposal is null) return ServiceResult<AgentProposalDto>.NotFound("Proposal not found.");
        if (proposal.RequestedByUserId != actor.UserId) return ServiceResult<AgentProposalDto>.Forbidden("Only the requester can approve this proposal.");
        if (proposal.Status != AgentProposalStatus.Pending) return ServiceResult<AgentProposalDto>.Fail($"Proposal is already {proposal.Status}.");

        var aiActor = actor with { IsAiAssisted = true };

        try
        {
            ServiceResult execResult = proposal.ActionType switch
            {
                AgentActionType.CreateTask => await ExecuteCreateTaskAsync(aiActor, proposal.PayloadJson, ct),
                AgentActionType.UpdateTask => await ExecuteUpdateStatusAsync(aiActor, proposal.PayloadJson, ct),
                AgentActionType.AddComment => await ExecuteAddCommentAsync(aiActor, proposal.PayloadJson, ct),
                AgentActionType.SaveGroupMemory => await ExecuteSaveMemoryAsync(aiActor, proposal.PayloadJson, ct),
                _ => ServiceResult.Fail("Unsupported action type.")
            };

            proposal.ResolvedAtUtc = DateTime.UtcNow;
            proposal.Status = execResult.IsSuccess ? AgentProposalStatus.Executed : AgentProposalStatus.Failed;
            proposal.ExecutionResultMessage = execResult.IsSuccess ? "Approved and executed." : (execResult.ErrorMessage ?? "Blocked.");
            await db.SaveChangesAsync(ct);

            return execResult.IsSuccess
                ? ServiceResult<AgentProposalDto>.Ok(MapProposal(proposal))
                : ServiceResult<AgentProposalDto>.Fail(proposal.ExecutionResultMessage);
        }
        catch (Exception ex)
        {
            proposal.Status = AgentProposalStatus.Failed;
            proposal.ResolvedAtUtc = DateTime.UtcNow;
            proposal.ExecutionResultMessage = ex.Message;
            await db.SaveChangesAsync(ct);
            return ServiceResult<AgentProposalDto>.Fail(ex.Message);
        }
    }

    public async Task<ServiceResult<AgentProposalDto>> RejectProposalAsync(GroupActorContext actor, Guid proposalId, CancellationToken ct = default)
    {
        var proposal = await db.AgentActionProposals
            .FirstOrDefaultAsync(p => p.Id == proposalId && p.TaskGroupId == actor.TaskGroupId, ct);
        if (proposal is null) return ServiceResult<AgentProposalDto>.NotFound("Proposal not found.");
        if (proposal.RequestedByUserId != actor.UserId) return ServiceResult<AgentProposalDto>.Forbidden("Only the requester can reject this proposal.");

        proposal.Status = AgentProposalStatus.Rejected;
        proposal.ResolvedAtUtc = DateTime.UtcNow;
        proposal.ExecutionResultMessage = "Rejected by user.";
        await db.SaveChangesAsync(ct);
        return ServiceResult<AgentProposalDto>.Ok(MapProposal(proposal));
    }

    private IList<AITool> BuildTools(GroupActorContext actor, List<AgentProposalDto> createdProposals, CancellationToken ct) =>
    [
        AIFunctionFactory.Create(
            async ([Description("Optional search keyword")] string? search, [Description("True to return only overdue tasks")] bool onlyOverdue) =>
            {
                var tasks = await taskService.GetTasksAsync(actor, new TaskQueryFilter(Search: search, OnlyOverdue: onlyOverdue), ct);
                return JsonSerializer.Serialize(tasks.Take(20).Select(t => new
                {
                    t.Id, t.Title, t.TrackName, Status = t.Status.ToString(), Priority = t.Priority.ToString(),
                    t.EffortPoints, DueDate = t.DueDateUtc?.ToString("yyyy-MM-dd"), t.IsOverdue,
                    Assignees = t.Assignees.Select(a => "@" + a.Username).ToList()
                }), JsonOpts);
            },
            "search_tasks",
            "Search and inspect tasks inside the active Task Group."),

        AIFunctionFactory.Create(
            async () =>
            {
                var workload = await workloadService.GetGroupWorkloadAsync(actor, ct);
                return JsonSerializer.Serialize(workload, JsonOpts);
            },
            "get_group_workload",
            "Get weekly workload and capacity utilization for all members of the active Task Group."),

        AIFunctionFactory.Create(
            async ([Description("Estimated effort points 1-20")] int effortPoints) =>
            {
                var recs = await workloadService.RecommendAssigneesAsync(actor, Math.Clamp(effortPoints, 1, 20), 3, ct);
                return JsonSerializer.Serialize(recs, JsonOpts);
            },
            "recommend_assignees",
            "Recommend the best active, non-overallocated group members for a new task."),

        AIFunctionFactory.Create(
            async ([Description("Category: Fact, Rule, Goal, Preference, or MemberSkill")] string category,
                   [Description("Concise shared memory fact the whole group should know")] string content) =>
            {
                var cat = Enum.TryParse<MemoryCategory>(category, true, out var c) ? c : MemoryCategory.Fact;
                var payload = new SaveMemoryPayload(cat, content.Trim());
                var dto = await SaveProposalAsync(actor, AgentActionType.SaveGroupMemory,
                    $"Save Shared Group Memory ({cat})", content.Trim(), JsonSerializer.Serialize(payload, JsonOpts), ct);
                createdProposals.Add(dto);
                return $"Created shared memory proposal {dto.Id}. Awaiting user approval.";
            },
            "propose_save_memory",
            "Propose saving a new fact, deadline, rule, or member skill into the Task Group's Shared AI Memory Bank."),

        AIFunctionFactory.Create(
            async ([Description("Task title")] string title,
                   [Description("Task description")] string description,
                   [Description("Low, Medium, High, or Urgent")] string priority,
                   [Description("Effort points 1-20")] int effortPoints,
                   [Description("Optional due date yyyy-MM-dd")] string? dueDateIso,
                   [Description("Optional comma-separated usernames without @")] string? assigneeUsernames) =>
            {
                if (!actor.CanAssignTasks)
                    return "Blocked: Only Group Owners and Admins can create and assign tasks.";

                var members = await groupService.GetMembersAsync(actor, ct);
                var tracks = await groupService.GetTracksAsync(actor, ct);
                var handles = (assigneeUsernames ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var assigneeIds = members
                    .Where(m => handles.Any(h => h.TrimStart('@').Equals(m.Username, StringComparison.OrdinalIgnoreCase)))
                    .Select(m => m.UserId)
                    .ToList();

                var payload = new CreateTaskPayload(
                    title.Trim(), description.Trim(),
                    Enum.TryParse<TaskPriority>(priority, true, out var pr) ? pr : TaskPriority.Medium,
                    Math.Clamp(effortPoints, 1, 20),
                    DateTime.TryParse(dueDateIso, out var d) ? DateTime.SpecifyKind(d, DateTimeKind.Utc) : null,
                    tracks.FirstOrDefault()?.Id, false, assigneeIds);

                var dto = await SaveProposalAsync(actor, AgentActionType.CreateTask,
                    $"Create Task: {payload.Title}",
                    $"Priority: {payload.Priority} | Effort: {payload.EffortPoints} pts | Assignees: {(handles.Length > 0 ? string.Join(", ", handles) : "Unassigned")}",
                    JsonSerializer.Serialize(payload, JsonOpts), ct);
                createdProposals.Add(dto);
                return $"Created task proposal {dto.Id}. Awaiting user approval.";
            },
            "propose_create_task",
            "Create an approval proposal to add and assign a new task (Owner/Admin only)."),

        AIFunctionFactory.Create(
            async ([Description("Task GUID")] string taskId, [Description("Backlog, Todo, InProgress, InReview, or Done")] string newStatus) =>
            {
                if (!Guid.TryParse(taskId, out var id)) return "Invalid task ID.";
                if (!Enum.TryParse<WorkTaskStatus>(newStatus, true, out var st)) return "Invalid status.";
                var taskRes = await taskService.GetTaskByIdAsync(actor, id, ct);
                if (!taskRes.IsSuccess || taskRes.Data is null) return taskRes.ErrorMessage ?? "Task not found.";

                var dto = await SaveProposalAsync(actor, AgentActionType.UpdateTask,
                    $"Move '{taskRes.Data.Title}' to {st}", $"Status: {taskRes.Data.Status} → {st}",
                    JsonSerializer.Serialize(new UpdateStatusPayload(id, st), JsonOpts), ct);
                createdProposals.Add(dto);
                return $"Created status proposal {dto.Id}. Awaiting user approval.";
            },
            "propose_update_task_status",
            "Create an approval proposal to update a task's status.")
    ];

    private async Task<AgentProposalDto> SaveProposalAsync(
        GroupActorContext actor, AgentActionType type, string title, string summary, string payloadJson, CancellationToken ct)
    {
        var entity = new AgentActionProposal
        {
            TaskGroupId = actor.TaskGroupId,
            RequestedByUserId = actor.UserId,
            ActionType = type,
            Title = title,
            Summary = summary,
            PayloadJson = payloadJson
        };
        db.AgentActionProposals.Add(entity);
        await db.SaveChangesAsync(ct);
        return MapProposal(entity);
    }

    private async Task<ServiceResult> ExecuteCreateTaskAsync(GroupActorContext aiActor, string json, CancellationToken ct)
    {
        var p = JsonSerializer.Deserialize<CreateTaskPayload>(json, JsonOpts);
        return p is null ? ServiceResult.Fail("Invalid payload.") : await taskService.CreateTaskAsync(
            aiActor, new CreateTaskRequest(p.Title, p.Description, p.Priority, p.EffortPoints, p.DueDateUtc, p.TrackId, null, p.IsPrivate, p.AssigneeIds), ct);
    }

    private async Task<ServiceResult> ExecuteUpdateStatusAsync(GroupActorContext aiActor, string json, CancellationToken ct)
    {
        var p = JsonSerializer.Deserialize<UpdateStatusPayload>(json, JsonOpts);
        return p is null ? ServiceResult.Fail("Invalid payload.") : await taskService.UpdateStatusAsync(aiActor, p.TaskId, p.NewStatus, ct);
    }

    private async Task<ServiceResult> ExecuteAddCommentAsync(GroupActorContext aiActor, string json, CancellationToken ct)
    {
        var p = JsonSerializer.Deserialize<AddCommentPayload>(json, JsonOpts);
        return p is null ? ServiceResult.Fail("Invalid payload.") : await taskService.AddCommentAsync(aiActor, p.TaskId, p.Body, ct);
    }

    private async Task<ServiceResult> ExecuteSaveMemoryAsync(GroupActorContext aiActor, string json, CancellationToken ct)
    {
        var p = JsonSerializer.Deserialize<SaveMemoryPayload>(json, JsonOpts);
        return p is null ? ServiceResult.Fail("Invalid payload.") : await memoryService.AddMemoryAsync(aiActor, p.Category, p.Content, false, ct);
    }

    private static string StripCodeFences(string raw)
    {
        var t = raw.Trim();
        if (t.StartsWith("```"))
        {
            var idx = t.IndexOf('\n');
            if (idx > 0) t = t[(idx + 1)..];
            if (t.EndsWith("```")) t = t[..^3];
        }
        return t.Trim();
    }

    private static AgentProposalDto MapProposal(AgentActionProposal p) =>
        new(p.Id, p.ActionType, p.Title, p.Summary, p.PayloadJson, p.Status, p.ExecutionResultMessage, p.CreatedAtUtc);

    private sealed record AutoFillRawPayload(string? Title, string? Description, string? Priority, int? EffortPoints, string? DueDateIso, string? TrackName, string? Reasoning);
    private sealed record CreateTaskPayload(string Title, string Description, TaskPriority Priority, int EffortPoints, DateTime? DueDateUtc, Guid? TrackId, bool IsPrivate, IReadOnlyList<Guid> AssigneeIds);
    private sealed record UpdateStatusPayload(Guid TaskId, WorkTaskStatus NewStatus);
    private sealed record AddCommentPayload(Guid TaskId, string Body);
    private sealed record SaveMemoryPayload(MemoryCategory Category, string Content);
}
