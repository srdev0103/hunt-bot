using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Detection;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.Abstractions.Geometry;
using LineageClassicHunter.Detection.Capture;
using LineageClassicHunter.Detection.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Detection.DependencyInjection;

/// <summary>DI registration for Module 5 (Detection Engine).</summary>
public static class DetectionServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IMonsterDetector"/> and its polling module. Requires <c>IWindowTracker</c> and
    /// <c>IGameStateProvider</c> registrations.
    /// </summary>
    public static IServiceCollection AddDetection(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<DetectionSettings>().Bind(configuration.GetSection(DetectionSettings.SectionName));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<DetectionSettings>, DetectionSettingsValidator>());

        // Shared with the Automation Engine; whichever module registers first binds and validates it.
        if (!services.Any(d => d.ServiceType == typeof(IValidateOptions<ScreenProjection>)))
        {
            services.AddOptions<ScreenProjection>().Bind(configuration.GetSection(ScreenProjection.SectionName));
            services.AddSingleton<IValidateOptions<ScreenProjection>, ScreenProjectionValidator>();
        }
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IScreenCapture, GdiScreenCapture>();
        services.TryAddSingleton<IMonsterDetector, MonsterDetector>();

        services.TryAddSingleton<DetectionModule>();
        services.AddSingleton<IApplicationModule>(sp => sp.GetRequiredService<DetectionModule>());
        services.AddSingleton<IPerformanceSource>(sp => sp.GetRequiredService<DetectionModule>());
        return services;
    }
}
