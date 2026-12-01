using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.MemoryInspection.Configuration;
using LineageClassicHunter.MemoryInspection.DependencyInjection;
using LineageClassicHunter.MemoryInspection.Tests.Fakes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.MemoryInspection.Tests;

public sealed class MemoryInspectionSettingsValidatorTests
{
    private readonly MemoryInspectionSettingsValidator _validator = new();

    private static MemoryInspectionSettings With(params MemoryFieldDefinition[] fields) => new() { Fields = [.. fields] };

    [Fact]
    public void Defaults_AreValid()
    {
        Assert.True(_validator.Validate(null, new MemoryInspectionSettings()).Succeeded);
    }

    [Fact]
    public void ValidField_Passes()
    {
        var result = _validator.Validate(null, With(new MemoryFieldDefinition { Name = "Hp", Path = "Game.exe+10,4", Type = MemoryValueType.Int32, Min = 0, Max = 1000 }));

        Assert.True(result.Succeeded);
    }

    [Theory]
    [InlineData("", "Game.exe+10", MemoryValueType.Int32, 0, "Name")]
    [InlineData("Hp", "Game.exe+", MemoryValueType.Int32, 0, "Path")]
    [InlineData("Name", "Game.exe+10", MemoryValueType.Utf8String, 0, "Length")]
    [InlineData("Raw", "Game.exe+10", MemoryValueType.Bytes, 5000, "Length")]
    public void InvalidField_Fails(string name, string path, MemoryValueType type, int length, string expectedText)
    {
        var result = _validator.Validate(null, With(new MemoryFieldDefinition { Name = name, Path = path, Type = type, Length = length }));

        Assert.True(result.Failed);
        Assert.Contains(expectedText, result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void DuplicateNames_MinAboveMax_AndRangeOnStrings_Fail()
    {
        var result = _validator.Validate(null, With(
            new MemoryFieldDefinition { Name = "Hp", Path = "A+1", Min = 10, Max = 1 },
            new MemoryFieldDefinition { Name = "hp", Path = "A+2" },
            new MemoryFieldDefinition { Name = "Name", Path = "A+3", Type = MemoryValueType.Utf8String, Length = 8, Max = 3 }));

        Assert.Contains("duplicated", result.FailureMessage, StringComparison.Ordinal);
        Assert.Contains("Min must not exceed Max", result.FailureMessage, StringComparison.Ordinal);
        Assert.Contains("numeric types", result.FailureMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(20_000)]
    public void PollingIntervalOutOfRange_Fails(int milliseconds)
    {
        Assert.True(_validator.Validate(null, new MemoryInspectionSettings { PollingIntervalMilliseconds = milliseconds }).Failed);
    }
}

public sealed class MemoryInspectionRegistrationTests
{
    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)))
            .Build();

    [Fact]
    public void AddProcessMemoryAccess_WorksStandalone()
    {
        using var provider = new ServiceCollection().AddProcessMemoryAccess().BuildServiceProvider(validateScopes: true);

        Assert.IsType<WindowsProcessMemoryProvider>(provider.GetRequiredService<IProcessMemoryProvider>());
        Assert.NotNull(provider.GetRequiredService<IMemoryScanner>());
    }

    [Fact]
    public void AddMemoryInspection_RegistersInspectorAndModule_AndBindsFields()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<IProcessMonitor>(new FakeProcessMonitor());
        services.AddMemoryInspection(Config(
            ("MemoryInspection:Fields:0:Name", "Hp"),
            ("MemoryInspection:Fields:0:Path", "Game.exe+10,4"),
            ("MemoryInspection:Fields:0:Type", "Int32")));
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        Assert.IsType<MemoryInspector>(provider.GetRequiredService<IMemoryInspector>());
        Assert.Equal(["Hp"], provider.GetRequiredService<IMemoryDataReader>().FieldNames);
        var module = Assert.Single(provider.GetServices<IApplicationModule>());
        Assert.Equal("Memory Inspection", module.Name);
        Assert.Equal(300, module.Order);
    }

    [Fact]
    public void AddMemoryInspection_InvalidPath_FailsOnResolve()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<IProcessMonitor>(new FakeProcessMonitor());
        services.AddMemoryInspection(Config(("MemoryInspection:Fields:0:Name", "Hp"), ("MemoryInspection:Fields:0:Path", "not a path")));
        using var provider = services.BuildServiceProvider();

        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<MemoryInspectionSettings>>().Value);
    }
}

public sealed class MemoryInspectionModuleTests
{
    [Fact]
    public async Task Module_PollsWhileRunning_AndStopsOnShutdown()
    {
        var monitor = new FakeProcessMonitor();
        monitor.SetRunning(100);
        var memoryProvider = new FakeProcessMemoryProvider();
        var settings = Options.Create(new MemoryInspectionSettings { PollingIntervalMilliseconds = 50 });
        using var inspector = new MemoryInspector(monitor, memoryProvider, new Reading.MemoryDataReader(settings), settings, TimeProvider.System, NullLogger<MemoryInspector>.Instance);
        var refreshes = 0;
        inspector.Changed += (_, _) => Interlocked.Increment(ref refreshes);
        await using var module = new MemoryInspectionModule(inspector, settings, TimeProvider.System, NullLogger<MemoryInspectionModule>.Instance);

        await module.InitializeAsync(TestContext.Current.CancellationToken);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (inspector.Current.Status != MemoryInspectionStatus.Attached)
        {
            Assert.True(DateTime.UtcNow < deadline, "Inspector did not attach in time.");
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        await module.ShutdownAsync(TestContext.Current.CancellationToken);
        Assert.False(module.IsMonitoring);
        Assert.True(Volatile.Read(ref refreshes) >= 1);
    }

    [Fact]
    public async Task Module_SynchronousDispose_StopsPolling()
    {
        var monitor = new FakeProcessMonitor();
        var settings = Options.Create(new MemoryInspectionSettings { PollingIntervalMilliseconds = 50 });
        using var inspector = new MemoryInspector(monitor, new FakeProcessMemoryProvider(), new Reading.MemoryDataReader(settings), settings, TimeProvider.System, NullLogger<MemoryInspector>.Instance);
        var module = new MemoryInspectionModule(inspector, settings, TimeProvider.System, NullLogger<MemoryInspectionModule>.Instance);

        await module.InitializeAsync(TestContext.Current.CancellationToken);
        module.Dispose();
        module.Dispose();

        Assert.False(module.IsMonitoring);
    }
}
