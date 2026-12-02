using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.Hunting.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Hunting.DependencyInjection;

/// <summary>DI registration for Module 8 (Hunting Engine).</summary>
public static class HuntingServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IHuntingEngine"/> and its lifecycle module. Requires <c>IGameStateProvider</c>,
    /// <c>IMonsterTracker</c> and <c>IDecisionEngine</c> registrations.
    /// </summary>
    public static IServiceCollection AddHuntingEngine(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<HuntingSettings>().Bind(configuration.GetSection(HuntingSettings.SectionName));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<HuntingSettings>, HuntingSettingsValidator>());
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<HuntingEngine>();
        services.TryAddSingleton<IHuntingEngine>(sp => sp.GetRequiredService<HuntingEngine>());

        services.TryAddSingleton<HuntingModule>();
        services.AddSingleton<IApplicationModule>(sp => sp.GetRequiredService<HuntingModule>());
        services.AddSingleton<IPerformanceSource>(sp => sp.GetRequiredService<HuntingModule>());
        return services;
    }
}
