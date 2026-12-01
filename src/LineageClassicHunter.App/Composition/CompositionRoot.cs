using LineageClassicHunter.Abstractions.Geometry;
using LineageClassicHunter.App.Threading;
using LineageClassicHunter.Automation.Configuration;
using LineageClassicHunter.Automation.DependencyInjection;
using LineageClassicHunter.App.ViewModels;
using LineageClassicHunter.App.Views;
using LineageClassicHunter.Core.Configuration;
using LineageClassicHunter.Core.DependencyInjection;
using LineageClassicHunter.Decision.Configuration;
using LineageClassicHunter.Decision.DependencyInjection;
using LineageClassicHunter.Detection.Configuration;
using LineageClassicHunter.Detection.DependencyInjection;
using LineageClassicHunter.GameStateProvider.Configuration;
using LineageClassicHunter.GameStateProvider.DependencyInjection;
using LineageClassicHunter.Hunting.Configuration;
using LineageClassicHunter.Hunting.DependencyInjection;
using LineageClassicHunter.Infrastructure.Logging;
using LineageClassicHunter.MemoryInspection.Configuration;
using LineageClassicHunter.MemoryInspection.DependencyInjection;
using LineageClassicHunter.Tracking.Configuration;
using LineageClassicHunter.Tracking.DependencyInjection;
using LineageClassicHunter.WindowsIntegration.Configuration;
using LineageClassicHunter.WindowsIntegration.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.App.Composition;

/// <summary>
/// The single place where concrete implementations are wired to their interfaces.
/// </summary>
/// <remarks>
/// Module registration order follows the master specification's integration order.
/// Later phases add one module registration at a time (e.g. <c>services.AddWindowsIntegration()</c> in Phase 2).
/// </remarks>
public static class CompositionRoot
{
    public const string SettingsFileName = "appsettings.json";

    /// <summary>Loads configuration from <see cref="SettingsFileName"/> in <paramref name="basePath"/>.</summary>
    public static IConfiguration BuildConfiguration(string basePath) =>
        new ConfigurationBuilder()
            .SetBasePath(basePath)
            .AddJsonFile(SettingsFileName, optional: false, reloadOnChange: false)
            .Build();

    /// <summary>Registers every application service.</summary>
    public static IServiceCollection ConfigureServices(
        IServiceCollection services,
        IConfiguration configuration,
        string? logDirectoryOverride = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddSingleton(configuration);

        // Infrastructure
        services.AddApplicationLogging(configuration, logDirectoryOverride);

        // 1. Core Application
        services.AddCoreApplication(configuration);

        // 2. Windows Integration (Phase 2)
        services.AddWindowsIntegration(configuration);

        // 3. Memory Inspection (Phase 3)
        services.AddMemoryInspection(configuration);

        // 4. Game State Provider (Phase 4)
        services.AddGameState(configuration);

        // 5–6. Detection Engine and Monster Tracking (Phase 5)
        services.AddDetection(configuration);
        services.AddMonsterTracking(configuration);

        // 7. Decision Engine (Phase 6)
        services.AddDecisionEngine(configuration);

        // 8. Hunting Engine (Phase 7)
        services.AddHuntingEngine(configuration);

        // 9. Automation Engine (Phase 8)
        services.AddAutomation(configuration);

        // 10. Logging & Monitoring: foundation registered above (AddApplicationLogging).

        // 11. UI
        services.AddSingleton<IUiDispatcher, WpfUiDispatcher>();
        services.AddSingleton<DashboardViewModel>();
        services.AddTransient<MainWindow>();

        return services;
    }

    /// <summary>
    /// Builds a validated service provider and eagerly validates settings so that
    /// configuration errors surface at startup rather than on first use.
    /// </summary>
    public static ServiceProvider BuildServiceProvider(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true,
        });

        try
        {
            _ = provider.GetRequiredService<IOptions<ApplicationSettings>>().Value;
            _ = provider.GetRequiredService<IOptions<WindowsIntegrationSettings>>().Value;
            _ = provider.GetRequiredService<IOptions<MemoryInspectionSettings>>().Value;
            _ = provider.GetRequiredService<IOptions<GameStateSettings>>().Value;
            _ = provider.GetRequiredService<IOptions<DetectionSettings>>().Value;
            _ = provider.GetRequiredService<IOptions<TrackingSettings>>().Value;
            _ = provider.GetRequiredService<IOptions<DecisionSettings>>().Value;
            _ = provider.GetRequiredService<IOptions<HuntingSettings>>().Value;
            _ = provider.GetRequiredService<IOptions<AutomationSettings>>().Value;
            _ = provider.GetRequiredService<IOptions<ScreenProjection>>().Value;
            return provider;
        }
        catch
        {
            provider.Dispose();
            throw;
        }
    }
}
