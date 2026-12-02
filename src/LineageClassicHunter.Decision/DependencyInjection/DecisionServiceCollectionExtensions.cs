using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.Abstractions.Decision;
using LineageClassicHunter.Decision.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Decision.DependencyInjection;

/// <summary>DI registration for Module 7 (Decision Engine).</summary>
public static class DecisionServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="ITargetSelector"/>, <see cref="IDecisionEngine"/>, the advisory <see cref="IDecisionAdvisor"/>
    /// and its lifecycle module. The advisor requires <c>IGameStateProvider</c> and <c>IMonsterTracker</c> registrations.
    /// </summary>
    public static IServiceCollection AddDecisionEngine(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<DecisionSettings>().Bind(configuration.GetSection(DecisionSettings.SectionName));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<DecisionSettings>, DecisionSettingsValidator>());
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ITargetSelector, TargetSelector>();
        services.TryAddSingleton<IDecisionEngine, DecisionEngine>();
        services.TryAddSingleton<DecisionAdvisor>();
        services.TryAddSingleton<IDecisionAdvisor>(sp => sp.GetRequiredService<DecisionAdvisor>());

        services.TryAddSingleton<DecisionModule>();
        services.AddSingleton<IApplicationModule>(sp => sp.GetRequiredService<DecisionModule>());
        services.AddSingleton<IPerformanceSource>(sp => sp.GetRequiredService<DecisionModule>());
        return services;
    }
}
