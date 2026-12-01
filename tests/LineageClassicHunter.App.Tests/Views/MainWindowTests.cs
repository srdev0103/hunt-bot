using System.Runtime.ExceptionServices;
using System.Windows.Threading;
using LineageClassicHunter.App.Tests.Fakes;
using LineageClassicHunter.App.ViewModels;
using LineageClassicHunter.App.Views;
using LineageClassicHunter.Core.Configuration;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.App.Tests.Views;

public sealed class MainWindowTests
{
    /// <summary>
    /// Smoke test: the dashboard XAML loads (resources, converters, bindings parse) and binds to the view model.
    /// WPF objects require an STA thread, so the test runs on a dedicated one.
    /// </summary>
    [Fact]
    public void MainWindow_LoadsXaml_AndBindsToViewModel()
    {
        RunOnStaThread(() =>
        {
            var feed = new FakeActivityFeed(10);
            feed.Seed("seeded entry");
            using var vm = new DashboardViewModel(
                new FakeApplicationManager(),
                feed,
                new FakeProcessMonitor(),
                new FakeWindowTracker(),
                new FakeMemoryInspector(),
                new FakeGameStateProvider(),
                new FakeMonsterDetector(),
                new FakeMonsterTracker(),
                new FakeDecisionAdvisor(),
                new FakeHuntingEngine(),
                new FakeSessionController(),
                new FakeAutomationEngine(),
                new ImmediateUiDispatcher(),
                new FrozenTimeProvider(),
                Options.Create(new ApplicationSettings { Title = "Smoke Test" }));

            var window = new MainWindow(vm);
            try
            {
                // Bindings activate asynchronously at DataBind priority; drain the queue past it.
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

                Assert.Same(vm, window.DataContext);
                Assert.Equal("Smoke Test", window.Title);
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static void RunOnStaThread(Action action)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }
}
