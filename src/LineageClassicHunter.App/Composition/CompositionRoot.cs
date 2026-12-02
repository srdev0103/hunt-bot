using System.IO;
using LineageClassicHunter.Abstractions.Geometry;
using LineageClassicHunter.App.Diagnostics;
using LineageClassicHunter.App.Settings;
using LineageClassicHunter.App.Theming;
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
using LineageClassicHunter.Monitoring.Configuration;
using LineageClassicHunter.Monitoring.DependencyInjection;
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
/// Each module provides one <c>Add&lt;Module&gt;</c> registration; they are called here in integration order (spec 13.3).
/// </remarks>
public static class CompositionRoot
{
    public const string SettingsFileName = "appsettings.json";

    /// <summary>Every validated settings type, resolved eagerly at startup and when the Settings panel saves.</summary>
    private static readonly Func<IServiceProvider, object>[] SettingsResolvers =
    [
        sp => sp.GetRequiredService<IOptions<ApplicationSettings>>().Value,
        sp => sp.GetRequiredService<IOptions<WindowsIntegrationSettings>>().Value,
        sp => sp.GetRequiredService<IOptions<MemoryInspectionSettings>>().Value,
        sp => sp.GetRequiredService<IOptions<GameStateSettings>>().Value,
        sp => sp.GetRequiredService<IOptions<DetectionSettings>>().Value,
        sp => sp.GetRequiredService<IOptions<ScreenAnalysisSettings>>().Value,
        sp => sp.GetRequiredService<IOptions<TrackingSettings>>().Value,
        sp => sp.GetRequiredService<IOptions<DecisionSettings>>().Value,
        sp => sp.GetRequiredService<IOptions<HuntingSettings>>().Value,
        sp => sp.GetRequiredService<IOptions<AutomationSettings>>().Value,
        sp => sp.GetRequiredService<IOptions<ScreenProjection>>().Value,
        sp => sp.GetRequiredService<IOptions<MonitoringSettings>>().Value,
        sp => sp.GetRequiredService<IOptions<UiSettings>>().Value,
    ];

    /// <summary>Loads configuration from <see cref="SettingsFileName"/> in <paramref name="basePath"/>.</summary>
    public static IConfiguration BuildConfiguration(string basePath) =>
        new ConfigurationBuilder()
            .SetBasePath(basePath)
            .AddJsonFile(SettingsFileName, optional: false, reloadOnChange: false)
            .Build();

    /// <summary>Loads the shipped defaults, then the user's overrides (saved by the Settings panel) on top.</summary>
    public static IConfiguration BuildConfiguration(SettingsFileLocations files)
    {
        ArgumentNullException.ThrowIfNull(files);

        return new ConfigurationBuilder()
            .AddJsonFile(Path.GetFullPath(files.DefaultsPath), optional: false, reloadOnChange: false)
            .AddJsonFile(Path.GetFullPath(files.UserSettingsPath), optional: true, reloadOnChange: false)
            .Build();
    }

    /// <summary>Registers every application service.</summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">Effective configuration.</param>
    /// <param name="logDirectoryOverride">Optional log directory (tests).</param>
    /// <param name="settingsFiles">Settings file locations for the Settings panel; defaults to <see cref="SettingsFileLocations.ForApplication"/>.</param>
    public static IServiceCollection ConfigureServices(
        IServiceCollection services,
        IConfiguration configuration,
        string? logDirectoryOverride = null,
        SettingsFileLocations? settingsFiles = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddSingleton(configuration);

        // Infrastructure
        services.AddApplicationLogging(configuration, logDirectoryOverride);

        AddModules(services, configuration);

        // 11. UI
        services.AddSingleton(settingsFiles ?? SettingsFileLocations.ForApplication());
        services.AddSingleton<ISettingsService, UserSettingsService>();
        services.AddSingleton<IThemeService, WpfThemeService>();
        services.AddSingleton<ISettingsDialog, WpfSettingsDialog>();
        services.AddSingleton<IReportExport, WpfReportExport>();
        services.AddSingleton<IDiagnosticsDialog, WpfDiagnosticsDialog>();
        services.AddSingleton<ICalibrationDialog, WpfCalibrationDialog>();
        services.AddSingleton<IUiDispatcher, WpfUiDispatcher>();
        services.AddSingleton<ProcessSelectionViewModel>();
        services.AddSingleton<DashboardViewModel>();
        services.AddTransient<MainWindow>();

        return services;
    }

    /// <summary>
    /// Validates settings the way startup does, without creating any module: returns every error found
    /// (empty when valid). Used by the Settings panel before it saves.
    /// </summary>
    public static IReadOnlyList<string> ValidateSettings(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var errors = new List<string>();
        try
        {
            LoggingSettings.Load(configuration);
        }
        catch (InvalidOperationException ex)
        {
            errors.Add(ex.Message);
        }

        // Logging is registered without providers: only option objects are resolved here.
        var services = new ServiceCollection().AddLogging();
        try
        {
            AddModules(services, configuration);
        }
        catch (InvalidOperationException ex)
        {
            // A module that reads a setting while registering (e.g. GameState:DataSource) could not bind it.
            errors.Add(ex.Message);
            return errors;
        }

        using var provider = services.BuildServiceProvider();
        foreach (var resolve in SettingsResolvers)
        {
            try
            {
                _ = resolve(provider);
            }
            catch (OptionsValidationException ex)
            {
                errors.AddRange(ex.Failures);
            }
            catch (InvalidOperationException ex)
            {
                // Binding failures, e.g. text where a number is expected.
                errors.Add(ex.Message);
            }
        }

        return errors;
    }

    /// <summary>Modules 1–10 in the specification's integration order, plus the dashboard's own settings.</summary>
    private static void AddModules(IServiceCollection services, IConfiguration configuration)
    {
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

        // 10. Logging & Monitoring: activity logger, hunting statistics (the Serilog pipeline and the Error Logger are
        // registered with the logging infrastructure, AddApplicationLogging).
        services.AddMonitoring(configuration);

        // 11. UI Dashboard preferences
        services.AddOptions<UiSettings>().Bind(configuration.GetSection(UiSettings.SectionName));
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
            foreach (var resolve in SettingsResolvers)
            {
                _ = resolve(provider);
            }

            return provider;
        }
        catch
        {
            provider.Dispose();
            throw;
        }
    }
}
