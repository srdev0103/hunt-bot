using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.Monitoring.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Monitoring.DependencyInjection;

/// <summary>DI registration for Module 10 (Logging &amp; Monitoring).</summary>
public static class MonitoringServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IActivityLogger"/>, <see cref="IHuntingStatisticsMonitor"/>, the activity observer and the
    /// lifecycle module. Requires <c>IHuntingEngine</c>, <c>IAutomationEngine</c>, <c>IGameStateProvider</c> and logging
    /// registrations. (The Error Logger, <see cref="IErrorLog"/>, is registered with the logging pipeline.)
    /// </summary>
    public static IServiceCollection AddMonitoring(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<MonitoringSettings>().Bind(configuration.GetSection(MonitoringSettings.SectionName));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<MonitoringSettings>, MonitoringSettingsValidator>());
        services.TryAddSingleton(TimeProvider.System);

        services.TryAddSingleton<ActivityLogger>();
        services.TryAddSingleton<IActivityLogger>(sp => sp.GetRequiredService<ActivityLogger>());
        services.TryAddSingleton<HuntingActivityObserver>();
        services.TryAddSingleton<HuntingStatisticsMonitor>();
        services.TryAddSingleton<IHuntingStatisticsMonitor>(sp => sp.GetRequiredService<HuntingStatisticsMonitor>());

        services.TryAddSingleton<MonitoringModule>();
        services.AddSingleton<IApplicationModule>(sp => sp.GetRequiredService<MonitoringModule>());
        return services;
    }
}
