using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Core.Application;
using LineageClassicHunter.Core.Configuration;
using LineageClassicHunter.Core.DependencyInjection;
using LineageClassicHunter.Core.Tests.Fakes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Core.Tests.DependencyInjection;

public sealed class CoreServiceCollectionExtensionsTests
{
    private static IConfiguration Configuration(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)))
            .Build();

    private static ServiceProvider Build(IServiceCollection services) =>
        services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

    [Fact]
    public void AddCoreApplication_RegistersApplicationManagerAsSingleton()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddCoreApplication(Configuration());
        using var provider = Build(services);

        var manager = provider.GetRequiredService<IApplicationManager>();

        Assert.IsType<ApplicationManager>(manager);
        Assert.Same(manager, provider.GetRequiredService<IApplicationManager>());
        Assert.Same(manager, provider.GetRequiredService<ApplicationManager>());
    }

    [Fact]
    public void AddCoreApplication_BindsApplicationSettings()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddCoreApplication(Configuration(("Application:Title", "Custom"), ("Application:ShutdownTimeoutSeconds", "30")));
        using var provider = Build(services);

        var settings = provider.GetRequiredService<IOptions<ApplicationSettings>>().Value;

        Assert.Equal("Custom", settings.Title);
        Assert.Equal(TimeSpan.FromSeconds(30), settings.ShutdownTimeout);
    }

    [Fact]
    public void AddCoreApplication_InvalidSettings_ThrowOnResolve()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddCoreApplication(Configuration(("Application:ShutdownTimeoutSeconds", "0")));
        using var provider = Build(services);

        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<ApplicationSettings>>().Value);
    }

    [Fact]
    public void AddApplicationModule_ExposesSameInstanceToApplicationManager()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton(new List<string>());
        services.AddSingleton(sp => new FakeModule("Fake", 1, sp.GetRequiredService<List<string>>()));
        services.AddApplicationModule<FakeModule>();
        services.AddCoreApplication(Configuration());
        using var provider = Build(services);

        var module = provider.GetRequiredService<FakeModule>();
        var manager = provider.GetRequiredService<ApplicationManager>();

        Assert.Same(module, Assert.Single(provider.GetServices<IApplicationModule>()));
        Assert.Same(module, Assert.Single(manager.Modules));
    }
}
