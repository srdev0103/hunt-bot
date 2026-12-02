using System.Reflection;
using LineageClassicHunter.Abstractions.Application;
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
/// Guards the layering rules documented in docs/architecture.md:
/// Abstractions ← Core / Infrastructure / modules ← App (composition root).
/// </summary>
public sealed class DependencyRuleTests
{
    private const string SolutionPrefix = "LineageClassicHunter";

    private static readonly string[] WpfAssemblies = ["PresentationFramework", "PresentationCore", "WindowsBase", "System.Xaml"];

    private static readonly Assembly Abstractions = typeof(IApplicationManager).Assembly;
    private static readonly Assembly Core = typeof(ApplicationManager).Assembly;
    private static readonly Assembly Logging = typeof(InMemoryActivitySink).Assembly;
    private static readonly Assembly WindowsIntegration = typeof(WindowsIntegrationServiceCollectionExtensions).Assembly;
    private static readonly Assembly MemoryInspection = typeof(MemoryInspectionServiceCollectionExtensions).Assembly;
    private static readonly Assembly GameStateProvider = typeof(GameStateServiceCollectionExtensions).Assembly;
    private static readonly Assembly Detection = typeof(DetectionServiceCollectionExtensions).Assembly;
    private static readonly Assembly Tracking = typeof(TrackingServiceCollectionExtensions).Assembly;
    private static readonly Assembly Decision = typeof(DecisionServiceCollectionExtensions).Assembly;
    private static readonly Assembly Hosting = typeof(LineageClassicHunter.Infrastructure.Hosting.PollingWorker).Assembly;
    private static readonly Assembly Hunting = typeof(HuntingServiceCollectionExtensions).Assembly;
    private static readonly Assembly Automation = typeof(LineageClassicHunter.Automation.DependencyInjection.AutomationServiceCollectionExtensions).Assembly;
    private static readonly Assembly Monitoring = typeof(LineageClassicHunter.Monitoring.DependencyInjection.MonitoringServiceCollectionExtensions).Assembly;
    private static readonly Assembly App = typeof(global::LineageClassicHunter.App.App).Assembly;

    /// <summary>All non-UI solution assemblies.</summary>
    private static readonly Assembly[] Libraries = [Abstractions, Core, Logging, Hosting, WindowsIntegration, MemoryInspection, GameStateProvider, Detection, Tracking, Decision, Hunting, Automation, Monitoring];

    /// <summary>Functional module assemblies: each may depend on Abstractions (and Hosting) only.</summary>
    private static readonly Assembly[] Modules = [WindowsIntegration, MemoryInspection, GameStateProvider, Detection, Tracking, Decision, Hunting, Automation, Monitoring];

    [Fact]
    public void OnlyTheDetectionModuleReferencesOpenCv()
    {
        foreach (var assembly in Libraries.Append(App).Where(a => a != Detection))
        {
            Assert.DoesNotContain(ReferencedNames(assembly), n => n.StartsWith("OpenCvSharp", StringComparison.Ordinal));
        }
    }

    private static IEnumerable<string> ReferencedNames(Assembly assembly) =>
        assembly.GetReferencedAssemblies().Select(a => a.Name!);

    private static IEnumerable<string> SolutionReferences(Assembly assembly) =>
        ReferencedNames(assembly).Where(n => n.StartsWith(SolutionPrefix, StringComparison.Ordinal));

    [Fact]
    public void Abstractions_ReferencesOnlyTheBaseClassLibrary()
    {
        var nonFramework = ReferencedNames(Abstractions)
            .Where(n => !n.StartsWith("System", StringComparison.Ordinal) && n is not "netstandard" and not "mscorlib");

        Assert.Empty(nonFramework);
    }

    [Fact]
    public void Core_ReferencesOnlyAbstractions()
    {
        Assert.Equal([Abstractions.GetName().Name!], SolutionReferences(Core));
    }

    [Fact]
    public void LoggingInfrastructure_ReferencesOnlyAbstractions()
    {
        Assert.Equal([Abstractions.GetName().Name!], SolutionReferences(Logging));
    }

    [Fact]
    public void Modules_ReferenceOnlyAbstractionsAndHosting_NeverEachOther()
    {
        string[] allowed = [Abstractions.GetName().Name!, Hosting.GetName().Name!];

        foreach (var module in Modules)
        {
            var references = SolutionReferences(module).ToArray();
            Assert.Contains(Abstractions.GetName().Name!, references);
            Assert.All(references, r => Assert.Contains(r, allowed));
        }
    }

    [Fact]
    public void Hosting_ReferencesNoSolutionAssembly()
    {
        Assert.Empty(SolutionReferences(Hosting));
    }

    [Fact]
    public void OnlyTheAppReferencesWpf()
    {
        foreach (var assembly in Libraries)
        {
            Assert.Empty(ReferencedNames(assembly).Intersect(WpfAssemblies));
        }
    }

    [Fact]
    public void NoSolutionAssemblyReferencesTheApp()
    {
        var appName = App.GetName().Name!;

        foreach (var assembly in Libraries)
        {
            Assert.DoesNotContain(appName, ReferencedNames(assembly));
        }
    }

    [Fact]
    public void ModuleImplementationTypes_AreNotPublic()
    {
        // Modules expose interfaces (in Abstractions) and DI/configuration entry points only.
        var publicTypes = Modules.SelectMany(m => m.GetExportedTypes())
            .Where(t => t.Namespace is not null
                && !t.Namespace.EndsWith(".DependencyInjection", StringComparison.Ordinal)
                && !t.Namespace.EndsWith(".Configuration", StringComparison.Ordinal))
            .Select(t => t.FullName);

        Assert.Empty(publicTypes);
    }
}
