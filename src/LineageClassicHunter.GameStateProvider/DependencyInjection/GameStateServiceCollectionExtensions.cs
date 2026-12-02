using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.GameStateProvider.Configuration;
using LineageClassicHunter.GameStateProvider.Providers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.GameStateProvider.DependencyInjection;

/// <summary>DI registration for Module 4 (Game State Provider).</summary>
public static class GameStateServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IGameStateProvider"/>, its lifecycle module and the data providers for the configured
    /// <see cref="GameStateSettings.DataSource"/>:
    /// <list type="bullet">
    /// <item><b>Live</b>: process-based and memory-based providers. Requires <c>IProcessMonitor</c>, <c>IWindowTracker</c>
    /// and <c>IMemoryInspector</c> registrations.</item>
    /// <item><b>Simulation</b>: the deterministic mock provider only.</item>
    /// </list>
    /// The screen-analysis provider is added by the Detection module (<c>AddDetection</c>) as an <see cref="IGameStateDataProvider"/>.
    /// </summary>
    public static IServiceCollection AddGameState(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var section = configuration.GetSection(GameStateSettings.SectionName);
        services.AddOptions<GameStateSettings>().Bind(section);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<GameStateSettings>, GameStateSettingsValidator>());
        services.TryAddSingleton(TimeProvider.System);

        // The provider set is a composition decision, so it is read at registration time.
        var dataSource = section.Get<GameStateSettings>()?.DataSource ?? GameStateDataSource.Live;
        if (dataSource == GameStateDataSource.Simulation)
        {
            services.TryAddSingleton<SimulatedGameDataProvider>();
            services.AddSingleton<IGameStateDataProvider>(sp => sp.GetRequiredService<SimulatedGameDataProvider>());
        }
        else
        {
            services.TryAddSingleton<ProcessDataProvider>();
            services.TryAddSingleton<IProcessDataProvider>(sp => sp.GetRequiredService<ProcessDataProvider>());
            services.AddSingleton<IGameStateDataProvider>(sp => sp.GetRequiredService<ProcessDataProvider>());

            services.TryAddSingleton<MemoryDataProvider>();
            services.TryAddSingleton<IMemoryDataProvider>(sp => sp.GetRequiredService<MemoryDataProvider>());
            services.AddSingleton<IGameStateDataProvider>(sp => sp.GetRequiredService<MemoryDataProvider>());
        }

        services.TryAddSingleton<GameStateManager>();
        services.TryAddSingleton<IGameStateProvider>(sp => sp.GetRequiredService<GameStateManager>());

        services.TryAddSingleton<GameStateModule>();
        services.AddSingleton<IApplicationModule>(sp => sp.GetRequiredService<GameStateModule>());
        services.AddSingleton<IPerformanceSource>(sp => sp.GetRequiredService<GameStateModule>());

        return services;
    }
}
