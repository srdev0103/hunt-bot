using LineageClassicHunter.Abstractions.Monitoring;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;

namespace LineageClassicHunter.Infrastructure.Logging;

/// <summary>DI registration for application logging.</summary>
public static class LoggingServiceCollectionExtensions
{
    /// <summary>
    /// Configures Serilog as the only <see cref="ILoggerProvider"/> and registers the
    /// in-memory <see cref="IActivityFeed"/> and the <see cref="IErrorLog"/>. The Serilog logger is disposed (and flushed)
    /// when the service provider is disposed.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">Configuration containing the <see cref="LoggingSettings.SectionName"/> section.</param>
    /// <param name="logDirectoryOverride">Optional directory that overrides the configured one (used by tests).</param>
    public static IServiceCollection AddApplicationLogging(
        this IServiceCollection services,
        IConfiguration configuration,
        string? logDirectoryOverride = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var settings = LoggingSettings.Load(configuration);
        var logDirectory = logDirectoryOverride ?? settings.ResolveLogDirectory();
        var activitySink = new InMemoryActivitySink(settings.ActivityFeedCapacity);
        var errorSink = new ErrorCollectingSink(settings.ErrorLogCapacity);
        var serilogLogger = SerilogLoggerFactory.Create(settings, logDirectory, activitySink, errorSink);

        services.AddSingleton(settings);
        services.AddSingleton(activitySink);
        services.AddSingleton<IActivityFeed>(activitySink);
        services.AddSingleton(errorSink);
        services.AddSingleton<IErrorLog>(errorSink); // Module 10 Error Logger: every warning and error, from any module.
        services.AddLogging(builder =>
        {
            builder.ClearProviders();
            builder.SetMinimumLevel(LogLevel.Trace); // Filtering is done by Serilog.
            // Factory registration (not an instance) so the container disposes the provider, which flushes Serilog.
            builder.AddSerilog(serilogLogger, dispose: true);
        });

        return services;
    }
}
