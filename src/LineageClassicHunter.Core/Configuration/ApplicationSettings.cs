namespace LineageClassicHunter.Core.Configuration;

/// <summary>
/// Strongly typed application settings bound from the <c>Application</c> configuration section.
/// </summary>
public sealed class ApplicationSettings
{
    public const string SectionName = "Application";

    public const int MinShutdownTimeoutSeconds = 1;

    public const int MaxShutdownTimeoutSeconds = 120;

    /// <summary>Window and application title.</summary>
    public string Title { get; set; } = "Lineage Classic Hunter";

    /// <summary>Upper bound for graceful shutdown before remaining work is abandoned.</summary>
    public int ShutdownTimeoutSeconds { get; set; } = 10;

    public TimeSpan ShutdownTimeout => TimeSpan.FromSeconds(ShutdownTimeoutSeconds);
}
