using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.WindowsIntegration.Configuration;
using LineageClassicHunter.WindowsIntegration.Native;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.WindowsIntegration.DependencyInjection;

/// <summary>DI registration for Module 2 (Windows Integration).</summary>
public static class WindowsIntegrationServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IProcessMonitor"/>, <see cref="IWindowTracker"/>, validated settings and the
    /// lifecycle module that polls them while the application runs.
    /// </summary>
    public static IServiceCollection AddWindowsIntegration(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<WindowsIntegrationSettings>().Bind(configuration.GetSection(WindowsIntegrationSettings.SectionName));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<WindowsIntegrationSettings>, WindowsIntegrationSettingsValidator>());

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<INativeProcessApi, NativeProcessApi>();
        services.TryAddSingleton<INativeWindowApi, NativeWindowApi>();
        services.TryAddSingleton<IProcessMonitor, ProcessMonitor>();
        services.TryAddSingleton<IWindowTracker, WindowTracker>();
        services.TryAddSingleton<IWindowCandidateProvider, WindowCandidateProvider>();

        // Lifecycle participation (same instance resolved as the module and as IApplicationModule).
        services.TryAddSingleton<WindowsIntegrationModule>();
        services.AddSingleton<IApplicationModule>(sp => sp.GetRequiredService<WindowsIntegrationModule>());
        services.AddSingleton<IPerformanceSource>(sp => sp.GetRequiredService<WindowsIntegrationModule>());

        return services;
    }
}
