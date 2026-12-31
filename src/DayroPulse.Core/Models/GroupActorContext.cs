using DayroPulse.Core.Enums;

namespace DayroPulse.Core.Models;

/// <summary>
/// Represents the authenticated Dayro Pulse account before or across Task Groups.
/// </summary>
public sealed record AccountContext(
    Guid UserId,
    string Username,
    string Email,
    string DisplayName,
    string PreferredTheme,
    Guid? ActiveGroupId,
    IReadOnlyList<UserGroupSummaryDto> Groups);

/// <summary>
/// Represents an authenticated member operating strictly within a verified <see cref="TaskGroupId"/>.
/// Passed to every group-scoped service and AI tool so tenant isolation and RBAC are never bypassed.
/// </summary>
public sealed record GroupActorContext(
    Guid UserId,
    string Username,
    string DisplayName,
    Guid TaskGroupId,
    string TaskGroupName,
    GroupRole Role,
    MemberStatus Status,
    bool IsAiAssisted = false)
{
    public bool IsOwner => Role == GroupRole.Owner;
    public bool IsAdminOrOwner => Role is GroupRole.Owner or GroupRole.Admin;
    public bool IsActive => Status == MemberStatus.Active;

    /// <summary>Dayro Pulse policy: only Group Owners and Admins can create or assign tasks.</summary>
    public bool CanAssignTasks => IsAdminOrOwner && IsActive;
}

public class ServiceResult
{
    public bool IsSuccess { get; protected init; }
    public string? ErrorMessage { get; protected init; }
    public bool IsForbidden { get; protected init; }
    public bool IsNotFound { get; protected init; }

    public static ServiceResult Ok() => new() { IsSuccess = true };
    public static ServiceResult Fail(string error) => new() { IsSuccess = false, ErrorMessage = error };
    public static ServiceResult Forbidden(string error = "You do not have permission to perform this action.") =>
        new() { IsSuccess = false, IsForbidden = true, ErrorMessage = error };
    public static ServiceResult NotFound(string error = "The requested resource was not found.") =>
        new() { IsSuccess = false, IsNotFound = true, ErrorMessage = error };
}

public sealed class ServiceResult<T> : ServiceResult
{
    public T? Data { get; private init; }

    public static ServiceResult<T> Ok(T data) => new() { IsSuccess = true, Data = data };
    public new static ServiceResult<T> Fail(string error) => new() { IsSuccess = false, ErrorMessage = error };
    public new static ServiceResult<T> Forbidden(string error = "You do not have permission to perform this action.") =>
        new() { IsSuccess = false, IsForbidden = true, ErrorMessage = error };
    public new static ServiceResult<T> NotFound(string error = "The requested resource was not found.") =>
        new() { IsSuccess = false, IsNotFound = true, ErrorMessage = error };
}
