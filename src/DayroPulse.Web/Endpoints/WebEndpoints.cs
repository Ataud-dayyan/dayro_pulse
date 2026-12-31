using System.Security.Claims;
using System.Text;
using DayroPulse.Core.Configuration;
using DayroPulse.Core.Entities;
using DayroPulse.Core.Interfaces;
using DayroPulse.Core.Models;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.Options;

namespace DayroPulse.Web.Endpoints;

/// <summary>
/// Maps HTTP authentication endpoints (Sign Up with optional Join Code, Sign In, Sign Out),
/// CSV / Owner JSON backup exports, and feature-flagged external AI agent endpoints.
/// </summary>
public static class WebEndpoints
{
    public static void MapDayroPulseEndpoints(this WebApplication app)
    {
        app.MapPost("/auth/signup", async (HttpContext http, IAccountService accountService) =>
        {
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            var req = new SignUpRequest(
                form["displayName"].ToString(),
                form["username"].ToString(),
                form["email"].ToString(),
                form["password"].ToString(),
                form["joinCode"].ToString());

            var res = await accountService.SignUpAsync(req, http.RequestAborted);
            if (!res.IsSuccess)
            {
                var codeQ = string.IsNullOrWhiteSpace(req.JoinCode) ? "" : $"&code={Uri.EscapeDataString(req.JoinCode.Trim())}";
                return Results.Redirect($"/signup?error={Uri.EscapeDataString(res.ErrorMessage ?? "Sign up failed")}{codeQ}");
            }

            await SignInCookieAsync(http, res.Data.User);
            return Results.Redirect(res.Data.JoinedGroupId.HasValue ? "/" : "/groups");
        }).DisableAntiforgery();

        app.MapPost("/auth/login", async (HttpContext http, IAccountService accountService) =>
        {
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            var res = await accountService.AuthenticateAsync(
                form["identifier"].ToString(),
                form["password"].ToString(),
                http.RequestAborted);

            if (!res.IsSuccess || res.Data is null)
                return Results.Redirect($"/login?error={Uri.EscapeDataString(res.ErrorMessage ?? "Invalid credentials")}");

            await SignInCookieAsync(http, res.Data);
            var account = await accountService.BuildAccountContextAsync(res.Data.Id, http.RequestAborted);
            return Results.Redirect(account?.ActiveGroupId is not null ? "/" : "/groups");
        }).DisableAntiforgery();

        app.MapGet("/auth/logout", async (HttpContext http) =>
        {
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.Redirect("/login");
        });

        app.MapGet("/api/export/tasks.csv", async (HttpContext http, IAccountService accountService, IAnalyticsService analytics) =>
        {
            var actor = await ResolveActorAsync(http, accountService);
            if (actor is null) return Results.Unauthorized();
            var csv = await analytics.ExportTasksCsvAsync(actor, null, http.RequestAborted);
            return Results.File(Encoding.UTF8.GetBytes(csv), "text/csv", $"dayro-pulse-{actor.TaskGroupName.ToLowerInvariant().Replace(' ', '-')}-{DateTime.UtcNow:yyyyMMdd}.csv");
        }).RequireAuthorization();

        app.MapGet("/api/group/export-backup.json", async (HttpContext http, IAccountService accountService, IDataMigrationService migration) =>
        {
            var actor = await ResolveActorAsync(http, accountService);
            if (actor is null) return Results.Unauthorized();
            var res = await migration.ExportGroupBackupJsonAsync(actor, http.RequestAborted);
            if (res.IsForbidden) return Results.Forbid();
            if (!res.IsSuccess || res.Data is null) return Results.BadRequest(res.ErrorMessage);
            return Results.File(Encoding.UTF8.GetBytes(res.Data), "application/json", $"dayro-pulse-backup-{DateTime.UtcNow:yyyyMMdd-HHmm}.json");
        }).RequireAuthorization();

        // External Agent REST / MCP-Ready API (PAT authenticated, strictly group-scoped)
        var agent = app.MapGroup("/api/agent");

        agent.MapGet("/tasks", async (HttpContext http, IOptions<FeatureFlagsOptions> flags, IPersonalAccessTokenService pat, ITaskService tasks) =>
        {
            var (actor, err) = await AuthAgentAsync(http, flags.Value, pat, "tasks:read");
            if (err is not null) return err;
            return Results.Ok(await tasks.GetTasksAsync(actor!, null, http.RequestAborted));
        });

        agent.MapGet("/workload", async (HttpContext http, IOptions<FeatureFlagsOptions> flags, IPersonalAccessTokenService pat, IWorkloadService wl) =>
        {
            var (actor, err) = await AuthAgentAsync(http, flags.Value, pat, "workload:read");
            if (err is not null) return err;
            return Results.Ok(await wl.GetGroupWorkloadAsync(actor!, http.RequestAborted));
        });

        agent.MapGet("/memory", async (HttpContext http, IOptions<FeatureFlagsOptions> flags, IPersonalAccessTokenService pat, IGroupMemoryService mem) =>
        {
            var (actor, err) = await AuthAgentAsync(http, flags.Value, pat, "memory:read");
            if (err is not null) return err;
            return Results.Ok(await mem.GetMemoriesAsync(actor!, http.RequestAborted));
        });
    }

    private static async Task<GroupActorContext?> ResolveActorAsync(HttpContext http, IAccountService accountService)
    {
        var id = http.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return Guid.TryParse(id, out var userId) ? await accountService.BuildGroupActorAsync(userId, null, http.RequestAborted) : null;
    }

    private static async Task SignInCookieAsync(HttpContext http, UserAccount user)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.DisplayName),
            new(ClaimTypes.Email, user.Email),
            new("username", user.Username)
        };
        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        await http.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(identity),
            new AuthenticationProperties { IsPersistent = true, ExpiresUtc = DateTimeOffset.UtcNow.AddDays(14) });
    }

    private static async Task<(GroupActorContext? Actor, IResult? Err)> AuthAgentAsync(
        HttpContext http, FeatureFlagsOptions flags, IPersonalAccessTokenService pat, string scope)
    {
        if (!flags.ExternalAgentApiEnabled) return (null, Results.StatusCode(StatusCodes.Status503ServiceUnavailable));
        var header = http.Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return (null, Results.Unauthorized());
        var (actor, scopes) = await pat.AuthenticateTokenAsync(header["Bearer ".Length..].Trim(), http.RequestAborted);
        if (actor is null) return (null, Results.Unauthorized());
        return scopes.Contains(scope) ? (actor, null) : (null, Results.Forbid());
    }
}
