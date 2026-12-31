namespace DayroPulse.Core.Configuration;

/// <summary>
/// Configurable workspace quotas protecting database resources on the free tier.
/// Structured cleanly so future subscription tiers can override limits per account without rewriting services.
/// </summary>
public class WorkspaceLimitsOptions
{
    public const string SectionName = "WorkspaceLimits";

    /// <summary>Maximum number of Task Groups a single user may create.</summary>
    public int MaxGroupsCreatedPerUser { get; set; } = 1;

    /// <summary>Maximum total number of Task Groups a single user may belong to (including created groups).</summary>
    public int MaxGroupsJoinedPerUser { get; set; } = 2;

    /// <summary>Maximum members allowed inside a single Task Group.</summary>
    public int MaxMembersPerGroup { get; set; } = 25;

    /// <summary>Maximum shared AI memory items retained per Task Group.</summary>
    public int MaxAiMemoryItemsPerGroup { get; set; } = 60;
}

public class FeatureFlagsOptions
{
    public const string SectionName = "FeatureFlags";

    public bool AiAssistantEnabled { get; set; } = true;
    public bool DiscordWebhooksEnabled { get; set; } = true;
    public bool ExternalAgentApiEnabled { get; set; } = false;
    public bool ReminderBackgroundWorkerEnabled { get; set; } = true;
}

public class AiOptions
{
    public const string SectionName = "AI";

    public string Provider { get; set; } = "Gemini";
    public string Model { get; set; } = "gemini-2.5-flash";
    public string? GeminiApiKey { get; set; }
    public string GeminiEndpoint { get; set; } = "https://generativelanguage.googleapis.com/v1beta";
}
