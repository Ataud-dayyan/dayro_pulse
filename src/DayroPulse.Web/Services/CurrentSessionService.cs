using System.Security.Claims;
using DayroPulse.Core.Interfaces;
using DayroPulse.Core.Models;
using Microsoft.AspNetCore.Components.Authorization;

namespace DayroPulse.Web.Services;

/// <summary>
/// Per-circuit session state holding the authenticated account, active Task Group,
/// and live UI theme change notifications.
/// </summary>
public sealed class CurrentSessionService(
    AuthenticationStateProvider authStateProvider,
    IAccountService accountService)
{
    private AccountContext? _cachedAccount;
    private GroupActorContext? _cachedActor;
    private DateTime _cachedAtUtc;
    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(45);

    public event Action<string>? OnThemeChanged;
    public event Action? OnSessionChanged;

    public async Task<AccountContext?> GetAccountAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        if (!forceRefresh && _cachedAccount is not null && DateTime.UtcNow - _cachedAtUtc < Ttl)
            return _cachedAccount;

        var userId = await GetUserIdAsync();
        if (!userId.HasValue) { _cachedAccount = null; _cachedActor = null; return null; }

        _cachedAccount = await accountService.BuildAccountContextAsync(userId.Value, ct);
        _cachedActor = _cachedAccount?.ActiveGroupId is not null
            ? await accountService.BuildGroupActorAsync(userId.Value, _cachedAccount.ActiveGroupId, ct)
            : null;
        _cachedAtUtc = DateTime.UtcNow;
        return _cachedAccount;
    }

    public async Task<GroupActorContext?> GetActiveGroupActorAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        if (!forceRefresh && _cachedActor is not null && DateTime.UtcNow - _cachedAtUtc < Ttl)
            return _cachedActor;

        await GetAccountAsync(forceRefresh: true, ct);
        return _cachedActor;
    }

    public async Task<bool> SwitchGroupAsync(Guid groupId, CancellationToken ct = default)
    {
        var userId = await GetUserIdAsync();
        if (!userId.HasValue) return false;
        var res = await accountService.SetActiveGroupAsync(userId.Value, groupId, ct);
        if (!res.IsSuccess) return false;
        Invalidate();
        await GetAccountAsync(forceRefresh: true, ct);
        OnSessionChanged?.Invoke();
        return true;
    }

    public async Task<bool> SetThemeAsync(string theme, CancellationToken ct = default)
    {
        var userId = await GetUserIdAsync();
        if (userId.HasValue)
        {
            var res = await accountService.UpdatePreferredThemeAsync(userId.Value, theme, ct);
            if (!res.IsSuccess) return false;
            Invalidate();
        }
        OnThemeChanged?.Invoke(theme);
        return true;
    }

    public void NotifyGroupUpdated()
    {
        Invalidate();
        OnSessionChanged?.Invoke();
    }

    public void Invalidate()
    {
        _cachedAccount = null;
        _cachedActor = null;
    }

    private async Task<Guid?> GetUserIdAsync()
    {
        var state = await authStateProvider.GetAuthenticationStateAsync();
        if (state.User.Identity?.IsAuthenticated != true) return null;
        var id = state.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return Guid.TryParse(id, out var g) ? g : null;
    }
}
