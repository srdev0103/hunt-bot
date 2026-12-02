using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.Abstractions.Tracking;
using LineageClassicHunter.Tracking.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Tracking.DependencyInjection;

/// <summary>DI registration for Module 6 (Monster Tracking Engine).</summary>
public static class TrackingServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IMonsterTracker"/> and its lifecycle module. Requires <c>IGameStateProvider</c> and
    /// <c>IMonsterDetector</c> registrations.
    /// </summary>
    public static IServiceCollection AddMonsterTracking(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<TrackingSettings>().Bind(configuration.GetSection(TrackingSettings.SectionName));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<TrackingSettings>, TrackingSettingsValidator>());
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<MonsterTracker>();
        services.TryAddSingleton<IMonsterTracker>(sp => sp.GetRequiredService<MonsterTracker>());

        services.TryAddSingleton<TrackingModule>();
        services.AddSingleton<IApplicationModule>(sp => sp.GetRequiredService<TrackingModule>());
        services.AddSingleton<IPerformanceSource>(sp => sp.GetRequiredService<TrackingModule>());
        return services;
    }
}
