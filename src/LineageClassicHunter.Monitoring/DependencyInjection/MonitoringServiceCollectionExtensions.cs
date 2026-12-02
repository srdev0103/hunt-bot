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
    /// Registers <see cref="IActivityLogger"/>, <see cref="IHuntingStatisticsMonitor"/>, <see cref="IRuntimeStatusMonitor"/>,
    /// <see cref="IPerformanceMonitor"/>, <see cref="IDiagnosticsProvider"/>, the activity observer and the lifecycle module.
    /// Requires the other modules' contracts (the performance monitor collects every registered <c>IPerformanceSource</c>),
    /// <c>IConfiguration</c>, <see cref="IErrorLog"/> (registered with the logging pipeline) and logging.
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

        // Lazy: the application manager depends on every module (Module 10 included), so it must not be a constructor dependency.
        services.TryAddSingleton(sp => new Lazy<IApplicationManager>(sp.GetRequiredService<IApplicationManager>));
        services.TryAddSingleton<RuntimeStatusMonitor>();
        services.TryAddSingleton<IRuntimeStatusMonitor>(sp => sp.GetRequiredService<RuntimeStatusMonitor>());
        services.TryAddSingleton<IProcessResourceProbe, ProcessResourceProbe>();
        services.TryAddSingleton<PerformanceMonitor>();
        services.TryAddSingleton<IPerformanceMonitor>(sp => sp.GetRequiredService<PerformanceMonitor>());
        services.TryAddSingleton<IDiagnosticsProvider, DiagnosticsProvider>();

        services.TryAddSingleton<MonitoringModule>();
        services.AddSingleton<IApplicationModule>(sp => sp.GetRequiredService<MonitoringModule>());
        return services;
    }
}
