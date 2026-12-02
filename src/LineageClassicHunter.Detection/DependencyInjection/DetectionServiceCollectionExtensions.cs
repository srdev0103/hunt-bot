using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Detection;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Geometry;
using LineageClassicHunter.Detection.Calibration;
using LineageClassicHunter.Detection.Capture;
using LineageClassicHunter.Detection.Configuration;
using LineageClassicHunter.Detection.ScreenAnalysis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Detection.DependencyInjection;

/// <summary>DI registration for Module 5 (Detection Engine).</summary>
public static class DetectionServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IMonsterDetector"/> and its polling module, and the screen analysis
    /// (<see cref="IScreenAnalysisDataProvider"/>, also an <see cref="IGameStateDataProvider"/>) with its module. Requires <c>IWindowTracker</c> and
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
        services.TryAddSingleton<IScreenCalibration, ScreenCalibration>(); // Calibration window (templates, bar colours).

        services.TryAddSingleton<DetectionModule>();
        services.AddSingleton<IApplicationModule>(sp => sp.GetRequiredService<DetectionModule>());
        services.AddSingleton<IPerformanceSource>(sp => sp.GetRequiredService<DetectionModule>());

        // Screen analysis: supplementary game-state data (HP/MP bars, death indicator) for the Game State Provider.
        services.AddOptions<ScreenAnalysisSettings>().Bind(configuration.GetSection(ScreenAnalysisSettings.SectionName));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<ScreenAnalysisSettings>, ScreenAnalysisSettingsValidator>());
        services.TryAddSingleton<ScreenAnalysisDataProvider>();
        services.TryAddSingleton<IScreenAnalysisDataProvider>(sp => sp.GetRequiredService<ScreenAnalysisDataProvider>());
        services.AddSingleton<IGameStateDataProvider>(sp => sp.GetRequiredService<ScreenAnalysisDataProvider>());
        services.TryAddSingleton<ScreenAnalysisModule>();
        services.AddSingleton<IApplicationModule>(sp => sp.GetRequiredService<ScreenAnalysisModule>());
        services.AddSingleton<IPerformanceSource>(sp => sp.GetRequiredService<ScreenAnalysisModule>());
        return services;
    }
}
