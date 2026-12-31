using DayroPulse.Core.Configuration;
using DayroPulse.Core.Interfaces;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DayroPulse.AI;

public static class AiServiceRegistration
{
    public static IServiceCollection AddDayroPulseAi(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpClient("GeminiApi", c => c.Timeout = TimeSpan.FromSeconds(45));

        var aiOptions = configuration.GetSection(AiOptions.SectionName).Get<AiOptions>() ?? new AiOptions();
        var flags = configuration.GetSection(FeatureFlagsOptions.SectionName).Get<FeatureFlagsOptions>() ?? new FeatureFlagsOptions();

        if (flags.AiAssistantEnabled &&
            aiOptions.Provider.Equals("Gemini", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(aiOptions.GeminiApiKey))
        {
            services.AddSingleton<IChatClient, GeminiChatClient>();
        }

        services.AddScoped<IAiAssistantService, DayroPulseAiAssistantService>();
        return services;
    }
}
