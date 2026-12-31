using System.Net.Http.Json;
using DayroPulse.Application.Data;
using DayroPulse.Core.Configuration;
using DayroPulse.Core.Interfaces;
using DayroPulse.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace DayroPulse.Infrastructure;

public sealed class DiscordWebhookSender(
    IHttpClientFactory httpClientFactory,
    IOptions<FeatureFlagsOptions> flags,
    ILogger<DiscordWebhookSender> logger) : IDiscordWebhookSender
{
    public async Task<bool> SendEmbedAsync(string webhookUrl, string title, string description, int colorDecimal = 0x14B8A6, CancellationToken ct = default)
    {
        if (!flags.Value.DiscordWebhooksEnabled || string.IsNullOrWhiteSpace(webhookUrl)) return false;
        try
        {
            var client = httpClientFactory.CreateClient("DiscordWebhook");
            using var res = await client.PostAsJsonAsync(webhookUrl, new
            {
                username = "Dayro Pulse",
                embeds = new[] { new { title, description, color = colorDecimal, timestamp = DateTime.UtcNow.ToString("O") } }
            }, ct);
            return res.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Discord webhook dispatch failed.");
            return false;
        }
    }
}

public sealed class ReminderBackgroundService(
    IServiceScopeFactory scopeFactory,
    IOptions<FeatureFlagsOptions> flags,
    ILogger<ReminderBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!flags.Value.ReminderBackgroundWorkerEnabled) return;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var svc = scope.ServiceProvider.GetRequiredService<INotificationService>();
                await svc.ProcessDueRemindersAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "Reminder worker error."); }

            await timer.WaitForNextTickAsync(stoppingToken);
        }
    }
}

public static class InfrastructureServiceRegistration
{
    public static IServiceCollection AddDayroPulseInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var dbProvider = configuration["Database:Provider"] ?? "Sqlite";
        var rawConn = configuration.GetConnectionString("DefaultConnection") ?? "Data Source=dayro-pulse.db";

        services.AddDbContext<DayroPulseDbContext>(options =>
        {
            if (dbProvider.Equals("PostgreSQL", StringComparison.OrdinalIgnoreCase))
                options.UseNpgsql(NormalizePostgresConnectionString(rawConn), o => o.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery));
            else
                options.UseSqlite(rawConn, o => o.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery));
        });

        services.AddScoped<IDayroPulseDbContext>(sp => sp.GetRequiredService<DayroPulseDbContext>());
        services.AddHttpClient("DiscordWebhook", c => c.Timeout = TimeSpan.FromSeconds(10));
        services.AddScoped<IDiscordWebhookSender, DiscordWebhookSender>();
        services.AddHostedService<ReminderBackgroundService>();
        return services;
    }

    public static string NormalizePostgresConnectionString(string input)
    {
        if (!input.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) &&
            !input.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
            return input;

        var uri = new Uri(input);
        var userInfo = uri.UserInfo.Split(':', 2);
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.Port > 0 ? uri.Port : 5432,
            Database = uri.AbsolutePath.TrimStart('/'),
            Username = Uri.UnescapeDataString(userInfo[0]),
            Password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : string.Empty,
            SslMode = SslMode.Require
        };
        return builder.ConnectionString;
    }
}
