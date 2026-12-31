using DayroPulse.Application.Services;
using DayroPulse.Core.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace DayroPulse.Application;

public static class ApplicationServiceRegistration
{
    public static IServiceCollection AddDayroPulseApplication(this IServiceCollection services)
    {
        services.AddScoped<IAccountService, AccountService>();
        services.AddScoped<IGroupService, GroupService>();
        services.AddScoped<IGroupMemoryService, GroupMemoryService>();
        services.AddScoped<ITaskService, TaskService>();
        services.AddScoped<IWorkloadService, WorkloadService>();
        services.AddScoped<INotificationService, NotificationService>();
        services.AddScoped<IAnalyticsService, AnalyticsService>();
        services.AddScoped<IPersonalAccessTokenService, PersonalAccessTokenService>();
        services.AddScoped<IDataMigrationService, DataMigrationService>();
        return services;
    }
}
