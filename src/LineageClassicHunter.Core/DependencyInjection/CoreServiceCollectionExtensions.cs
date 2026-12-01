using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Core.Application;
using LineageClassicHunter.Core.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Core.DependencyInjection;

/// <summary>DI registration for Module 1 (Core Application) and the module registration convention.</summary>
public static class CoreServiceCollectionExtensions
{
    /// <summary>
    /// Registers the application manager and validated <see cref="ApplicationSettings"/>.
    /// </summary>
    public static IServiceCollection AddCoreApplication(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.Configure<ApplicationSettings>(configuration.GetSection(ApplicationSettings.SectionName));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<ApplicationSettings>, ApplicationSettingsValidator>());

        services.TryAddSingleton<ApplicationManager>();
        services.TryAddSingleton<IApplicationManager>(sp => sp.GetRequiredService<ApplicationManager>());

        return services;
    }

    /// <summary>
    /// Registers a module as a singleton and exposes it to the <see cref="IApplicationManager"/>
    /// as an <see cref="IApplicationModule"/> (same instance).
    /// </summary>
    public static IServiceCollection AddApplicationModule<TModule>(this IServiceCollection services)
        where TModule : class, IApplicationModule
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<TModule>();
        services.AddSingleton<IApplicationModule>(sp => sp.GetRequiredService<TModule>());
        return services;
    }
}
