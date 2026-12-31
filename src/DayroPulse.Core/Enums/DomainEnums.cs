namespace DayroPulse.Core.Enums;

/// <summary>
/// Per-group authorization role inside a Dayro Pulse Task Group.
/// Only <see cref="Owner"/> and <see cref="Admin"/> accounts may create or assign tasks.
/// </summary>
public enum GroupRole
{
    Member = 0,
    Admin = 1,
    Owner = 2
}

/// <summary>
/// Member availability state within a specific Task Group.
/// Paused members remain in history but are excluded from AI assignment recommendations.
/// </summary>
public enum MemberStatus
{
    Active = 0,
    Paused = 1
}

/// <summary>
/// Workflow status for a task on Kanban and List views.
/// </summary>
public enum WorkTaskStatus
{
    Backlog = 0,
    Todo = 1,
    InProgress = 2,
    InReview = 3,
    Done = 4
}

/// <summary>
/// Priority classification for a task.
/// </summary>
public enum TaskPriority
{
    Low = 0,
    Medium = 1,
    High = 2,
    Urgent = 3
}

/// <summary>
/// Category for entries stored in a Task Group's Shared AI Memory Bank.
/// </summary>
public enum MemoryCategory
{
    Fact = 0,
    Rule = 1,
    Goal = 2,
    Preference = 3,
    MemberSkill = 4
}

/// <summary>
/// Category of in-app notification delivered to a group member.
/// </summary>
public enum NotificationType
{
    System = 0,
    TaskAssigned = 1,
    TaskUpdated = 2,
    TaskCommented = 3,
    DueSoon = 4,
    Overdue = 5,
    MemberJoined = 6
}

/// <summary>
/// Mutating actions the Dayro Pulse AI Copilot may propose for explicit human approval.
/// </summary>
public enum AgentActionType
{
    CreateTask = 0,
    UpdateTask = 1,
    AssignTask = 2,
    AddComment = 3,
    SaveGroupMemory = 4
}

/// <summary>
/// Lifecycle status of an AI-proposed mutating action.
/// </summary>
public enum AgentProposalStatus
{
    Pending = 0,
    Approved = 1,
    Rejected = 2,
    Executed = 3,
    Failed = 4
}
