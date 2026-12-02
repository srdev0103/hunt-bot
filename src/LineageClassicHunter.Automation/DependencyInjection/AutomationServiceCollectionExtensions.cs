using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.Abstractions.Automation;
using LineageClassicHunter.Abstractions.Geometry;
using LineageClassicHunter.Automation.Configuration;
using LineageClassicHunter.Automation.Input;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Automation.DependencyInjection;

/// <summary>DI registration for Module 9 (Automation Engine).</summary>
public static class AutomationServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IInputController"/>, <see cref="IAutomationEngine"/>, <see cref="IHuntingSessionController"/> and
    /// the lifecycle module. Requires <c>IHuntingEngine</c>, <c>IWindowTracker</c>, <c>IGameStateProvider</c> and
    /// <c>IMonsterTracker</c> registrations.
    /// </summary>
    public static IServiceCollection AddAutomation(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<AutomationSettings>().Bind(configuration.GetSection(AutomationSettings.SectionName));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<AutomationSettings>, AutomationSettingsValidator>());

        // Shared with Detection; whichever module registers first binds and validates it.
        if (!services.Any(d => d.ServiceType == typeof(IValidateOptions<ScreenProjection>)))
        {
            services.AddOptions<ScreenProjection>().Bind(configuration.GetSection(ScreenProjection.SectionName));
            services.AddSingleton<IValidateOptions<ScreenProjection>, ScreenProjectionOptionsValidator>();
        }

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IInputSender, Win32InputSender>();
        services.TryAddSingleton<IInputController>(sp => new Win32InputController(sp.GetRequiredService<IInputSender>(), sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<AutomationEngine>();
        services.TryAddSingleton<IAutomationEngine>(sp => sp.GetRequiredService<AutomationEngine>());
        services.TryAddSingleton<IHuntingSessionController, HuntingSessionController>();

        services.TryAddSingleton<AutomationModule>();
        services.AddSingleton<IApplicationModule>(sp => sp.GetRequiredService<AutomationModule>());
        services.AddSingleton<IPerformanceSource>(sp => sp.GetRequiredService<AutomationModule>());
        return services;
    }
}
