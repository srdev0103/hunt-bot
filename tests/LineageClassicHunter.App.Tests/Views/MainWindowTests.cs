using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.App.Settings;
using LineageClassicHunter.App.Tests.Fakes;
using LineageClassicHunter.App.Tests.Settings;
using LineageClassicHunter.App.Theming;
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
            var processes = new FakeProcessMonitor();
            var hunting = new FakeHuntingEngine();
            using var selection = new ProcessSelectionViewModel(processes, new FakeWindowCandidates(), hunting, new ImmediateUiDispatcher());
            using var vm = new DashboardViewModel(
                new FakeApplicationManager(),
                feed,
                processes,
                new FakeWindowTracker(),
                new FakeMemoryInspector(),
                new FakeGameStateProvider(),
                new FakeMonsterDetector(),
                new FakeMonsterTracker(),
                new FakeDecisionAdvisor(),
                hunting,
                new FakeSessionController(),
                new FakeAutomationEngine(),
                new FakeThemeService(),
                new FakeSettingsDialog(),
                new ImmediateUiDispatcher(),
                new FrozenTimeProvider(),
                Options.Create(new ApplicationSettings { Title = "Smoke Test" }),
                selection,
                new FakeDiagnosticsDialog(),
                new FakeStatisticsMonitor(), new FakeCalibrationDialog());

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

    [Fact]
    public void StatusDots_TakeTheirColourFromTheActivePalette()
    {
        RunOnStaThread(() =>
        {
            var manager = new FakeApplicationManager();
            manager.Transition(ApplicationState.Running);
            using var vm = new DashboardViewModel(
                manager, new FakeActivityFeed(10), new FakeProcessMonitor(), new FakeWindowTracker(), new FakeMemoryInspector(),
                new FakeGameStateProvider(), new FakeMonsterDetector(), new FakeMonsterTracker(), new FakeDecisionAdvisor(),
                new FakeHuntingEngine(), new FakeSessionController(), new FakeAutomationEngine(), new FakeThemeService(),
                new FakeSettingsDialog(), new ImmediateUiDispatcher(), new FrozenTimeProvider(),
                Options.Create(new ApplicationSettings { Title = "Palette" }),
                new ProcessSelectionViewModel(new FakeProcessMonitor(), new FakeWindowCandidates(), new FakeHuntingEngine(), new ImmediateUiDispatcher()),
                new FakeDiagnosticsDialog(), new FakeStatisticsMonitor(), new FakeCalibrationDialog());

            var window = new MainWindow(vm);
            var palette = new ResourceDictionary { Source = WpfThemeService.PaletteUri(dark: true) };
            window.Resources.MergedDictionaries.Add(palette);
            window.ShowActivated = false;
            try
            {
                window.Show();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

                var dots = FindAll<Ellipse>(window).ToList();
                var good = Assert.Single(dots, d => Equals(d.Tag, StatusTone.Good)); // Application: Running.
                Assert.Equal(((SolidColorBrush)palette["StatusGoodBrush"]).Color, ((SolidColorBrush)good.Fill).Color);
                Assert.All(dots.Where(d => Equals(d.Tag, StatusTone.Inactive)),
                    d => Assert.Equal(((SolidColorBrush)palette["StatusInactiveBrush"]).Color, ((SolidColorBrush)d.Fill).Color));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void GameInstanceSelector_IsShownWithTheCandidates_OnlyWhenSeveralGamesRun()
    {
        RunOnStaThread(() =>
        {
            var processes = new FakeProcessMonitor();
            var hunting = new FakeHuntingEngine();
            using var selection = new ProcessSelectionViewModel(processes, new FakeWindowCandidates(), hunting, new ImmediateUiDispatcher());
            using var vm = new DashboardViewModel(
                new FakeApplicationManager(), new FakeActivityFeed(10), processes, new FakeWindowTracker(), new FakeMemoryInspector(),
                new FakeGameStateProvider(), new FakeMonsterDetector(), new FakeMonsterTracker(), new FakeDecisionAdvisor(),
                hunting, new FakeSessionController(), new FakeAutomationEngine(), new FakeThemeService(),
                new FakeSettingsDialog(), new ImmediateUiDispatcher(), new FrozenTimeProvider(),
                Options.Create(new ApplicationSettings { Title = "Selector" }), selection, new FakeDiagnosticsDialog(), new FakeStatisticsMonitor(), new FakeCalibrationDialog());

            var window = new MainWindow(vm) { ShowActivated = false };
            try
            {
                window.Show();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                var combo = Assert.Single(FindAll<System.Windows.Controls.ComboBox>(window),
                    c => System.Windows.Automation.AutomationProperties.GetName(c) == "Game instance");
                Assert.False(combo.IsVisible); // One game or none: no selector.

                GameProcessInfo Instance(int pid) => new(pid, "lineage", 1, null, null, ProcessBitness.Bit64, false, null);
                processes.Publish(new GameProcessSnapshot(GameProcessStatus.SelectionRequired, null, [Instance(1), Instance(2)], "Choose."));
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

                Assert.True(combo.IsVisible);
                Assert.Equal(2, combo.Items.Count);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void DiagnosticsWindow_LoadsXaml_AndShowsModuleHealthAndPerformance()
    {
        RunOnStaThread(() =>
        {
            var runtime = new FakeRuntimeStatus();
            var performance = new FakePerformanceMonitor();
            runtime.Publish(new Abstractions.Monitoring.RuntimeStatus(DateTimeOffset.UnixEpoch, ApplicationState.Running,
            [
                new Abstractions.Monitoring.ModuleHealth("Game process", Abstractions.Monitoring.HealthLevel.Good, "Running", DateTimeOffset.UnixEpoch),
                new Abstractions.Monitoring.ModuleHealth("Automation", Abstractions.Monitoring.HealthLevel.Warning, "WaitingForWindow", DateTimeOffset.UnixEpoch),
            ]));
            performance.Publish(new Abstractions.Monitoring.PerformanceSnapshot(DateTimeOffset.UnixEpoch, null,
                [new("Game State", "Runs", 5, "count")], []));
            var viewModel = new DiagnosticsViewModel(runtime, performance, new FakeErrorLog(), new FakeStatisticsMonitor(),
                new FakeDiagnostics(), new FakeReportExport(), new ImmediateUiDispatcher(), new FrozenTimeProvider());

            var window = new DiagnosticsWindow(viewModel) { ShowActivated = false };
            try
            {
                window.Show();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

                var dots = FindAll<Ellipse>(window).Select(d => d.Tag).ToList();
                Assert.Contains(StatusTone.Good, dots.Cast<object>());
                Assert.Contains(StatusTone.Warning, dots.Cast<object>());
                var grid = Assert.Single(FindAll<System.Windows.Controls.DataGrid>(window));
                Assert.Single(grid.Items.Cast<object>());
            }
            finally
            {
                window.Close();
            }

            Assert.False(runtime.HasSubscribers); // Closing the window disposes its view model.
        });
    }

    [Fact]
    public void CalibrationWindow_LoadsXaml_AndShowsACapturedFrame()
    {
        using var folder = new SettingsTestFolder();
        RunOnStaThread(() =>
        {
            var frame = new Abstractions.Detection.CapturedFrame(64, 48, new byte[64 * 48 * 3]);
            var calibration = new FakeScreenCalibration { Next = new Abstractions.Detection.CalibrationCapture(frame, null) };
            var vm = new CalibrationViewModel(calibration, new UserSettingsService(folder.Files), _ => Task.CompletedTask);
            var window = new CalibrationWindow(vm) { ShowActivated = false };
            try
            {
                window.Show();
                vm.CaptureCommand.ExecuteAsync().GetAwaiter().GetResult();
                vm.Selection = new Abstractions.Geometry.ScreenRectangle(4, 4, 20, 10);
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

                var image = Assert.Single(FindAll<System.Windows.Controls.Image>(window));
                var source = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(image.Source);
                Assert.Equal((64, 48), (source.PixelWidth, source.PixelHeight));
                var box = Assert.IsType<System.Windows.Shapes.Rectangle>(window.FindName("SelectionBox"));
                Assert.Equal((Visibility.Visible, 20.0, 10.0), (box.Visibility, box.Width, box.Height));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void SettingsWindow_LoadsXaml_AndClosesAfterSaving()
    {
        using var folder = new SettingsTestFolder();
        RunOnStaThread(() =>
        {
            var vm = new SettingsViewModel(new UserSettingsService(folder.Files), new FakeWindowCandidates(), new FakeThemeService());
            var window = new SettingsWindow(vm);
            var closed = false;
            window.Closed += (_, _) => closed = true;
            window.ShowActivated = false;
            window.Show();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

            Assert.Same(vm, window.DataContext);
            Assert.Equal("Settings", window.Title);

            vm.AttackRange = "2";
            Assert.True(vm.Save());
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

            Assert.True(closed);
        });
    }

    private static IEnumerable<T> FindAll<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                yield return match;
            }

            foreach (var descendant in FindAll<T>(child))
            {
                yield return descendant;
            }
        }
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
