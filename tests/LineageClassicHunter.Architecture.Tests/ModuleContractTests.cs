using System.Reflection;
using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Core.Application;
using LineageClassicHunter.Decision.DependencyInjection;
using LineageClassicHunter.Detection.DependencyInjection;
using LineageClassicHunter.GameStateProvider.DependencyInjection;
using LineageClassicHunter.Hunting.DependencyInjection;
using LineageClassicHunter.Tracking.DependencyInjection;
using LineageClassicHunter.Infrastructure.Logging;
using LineageClassicHunter.MemoryInspection.DependencyInjection;
using LineageClassicHunter.WindowsIntegration.DependencyInjection;

namespace LineageClassicHunter.Architecture.Tests;

/// <summary>
/// Verifies that the module interfaces required by the master specification (section 5.2)
/// are established in Abstractions, and that Phase 1 does not implement future-phase modules.
/// </summary>
public sealed class ModuleContractTests
{
    private static readonly Assembly Abstractions = typeof(IApplicationManager).Assembly;

    /// <summary>Interface name → owning module namespace.</summary>
    public static TheoryData<string, string> SpecifiedInterfaces => new()
    {
        { "IProcessMonitor", "WindowsIntegration" },
        { "IWindowTracker", "WindowsIntegration" },
        { "IMemoryInspector", "MemoryInspection" },
        { "IGameStateProvider", "GameState" },
        { "IMonsterDetector", "Detection" },
        { "IMonsterTracker", "Tracking" },
        { "ITargetSelector", "Decision" },
        { "IHuntingEngine", "Hunting" },
        { "IInputController", "Automation" },
        { "IActivityLogger", "Monitoring" },
    };

    [Theory]
    [MemberData(nameof(SpecifiedInterfaces))]
    public void SpecifiedInterface_IsPublicInterfaceInItsModuleNamespace(string interfaceName, string moduleNamespace)
    {
        var type = Abstractions.GetType($"LineageClassicHunter.Abstractions.{moduleNamespace}.{interfaceName}");

        Assert.NotNull(type);
        Assert.True(type.IsInterface && type.IsPublic, $"{interfaceName} must be a public interface.");
    }

    [Fact]
    public void HuntingState_ContainsExactlyTheSpecifiedStates()
    {
        string[] expected = ["Idle", "Searching", "Targeting", "Attacking", "Recovery", "Paused", "Stopped", "Error"];

        Assert.Equal(expected, Enum.GetNames<HuntingState>());
    }

    /// <summary>Interfaces whose phase has been approved and implemented.</summary>
    private static readonly HashSet<string> ImplementedInterfaces =
    [
        "IProcessMonitor", // Phase 2
        "IWindowTracker",  // Phase 2
        "IMemoryInspector", // Phase 3
        "IGameStateProvider", // Phase 4
        "IMonsterDetector", // Phase 5
        "IMonsterTracker", // Phase 5
        "ITargetSelector", // Phase 6
        "IHuntingEngine", // Phase 7
        "IInputController", // Phase 8
        "IActivityLogger", // Correction C5 (Module 10)
    ];

    /// <summary>
    /// Phase guard: no concrete implementation of a future-phase module interface may exist yet.
    /// Each phase adds its interface(s) to <see cref="ImplementedInterfaces"/> when it is approved and implemented.
    /// </summary>
    [Fact]
    public void NoFuturePhaseModuleInterfaceIsImplemented()
    {
        var futureInterfaces = SpecifiedInterfaces
            .Where(row => !ImplementedInterfaces.Contains(row.Data.Item1))
            .Select(row => Abstractions.GetType($"LineageClassicHunter.Abstractions.{row.Data.Item2}.{row.Data.Item1}")!)
            .ToArray();

        var implementations = new[]
            {
                typeof(ApplicationManager).Assembly,
                typeof(InMemoryActivitySink).Assembly,
                typeof(WindowsIntegrationServiceCollectionExtensions).Assembly,
                typeof(MemoryInspectionServiceCollectionExtensions).Assembly,
                typeof(GameStateServiceCollectionExtensions).Assembly,
                typeof(DetectionServiceCollectionExtensions).Assembly,
                typeof(TrackingServiceCollectionExtensions).Assembly,
                typeof(DecisionServiceCollectionExtensions).Assembly,
                typeof(HuntingServiceCollectionExtensions).Assembly,
                typeof(LineageClassicHunter.Automation.DependencyInjection.AutomationServiceCollectionExtensions).Assembly,
                typeof(LineageClassicHunter.Monitoring.DependencyInjection.MonitoringServiceCollectionExtensions).Assembly,
                typeof(global::LineageClassicHunter.App.App).Assembly,
            }
            .SelectMany(a => a.GetTypes())
            .Where(t => t is { IsClass: true, IsAbstract: false })
            .Where(t => futureInterfaces.Any(i => i.IsAssignableFrom(t)))
            .Select(t => t.FullName)
            .ToArray();

        Assert.Empty(implementations);
    }
}
