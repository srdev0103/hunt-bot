using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.MemoryInspection.Configuration;
using LineageClassicHunter.MemoryInspection.Reading;
using LineageClassicHunter.MemoryInspection.Scanning;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.MemoryInspection.DependencyInjection;

/// <summary>DI registration for Module 3 (Memory Inspection).</summary>
public static class MemoryInspectionServiceCollectionExtensions
{
    /// <summary>
    /// Registers the low-level, standalone services: <see cref="IProcessMemoryProvider"/> and <see cref="IMemoryScanner"/>.
    /// Has no other dependencies, so analysis tools can use it on its own.
    /// </summary>
    public static IServiceCollection AddProcessMemoryAccess(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<IProcessMemoryProvider, WindowsProcessMemoryProvider>();
        services.TryAddSingleton<IMemoryScanner, MemoryScanner>();
        return services;
    }

    /// <summary>
    /// Registers live memory inspection of the game process: settings, <see cref="IMemoryDataReader"/>,
    /// <see cref="IMemoryInspector"/> and its polling lifecycle module.
    /// Requires an <c>IProcessMonitor</c> registration (Windows Integration).
    /// </summary>
    public static IServiceCollection AddMemoryInspection(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddProcessMemoryAccess();
        services.AddOptions<MemoryInspectionSettings>().Bind(configuration.GetSection(MemoryInspectionSettings.SectionName));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<MemoryInspectionSettings>, MemoryInspectionSettingsValidator>());

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IMemoryDataReader, MemoryDataReader>();
        services.TryAddSingleton<IMemoryInspector, MemoryInspector>();

        services.TryAddSingleton<MemoryInspectionModule>();
        services.AddSingleton<IApplicationModule>(sp => sp.GetRequiredService<MemoryInspectionModule>());
        services.AddSingleton<IPerformanceSource>(sp => sp.GetRequiredService<MemoryInspectionModule>());

        return services;
    }
}
