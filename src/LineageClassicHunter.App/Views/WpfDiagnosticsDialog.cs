using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.App.Diagnostics;
using LineageClassicHunter.App.Threading;
using LineageClassicHunter.App.ViewModels;

namespace LineageClassicHunter.App.Views;

/// <summary>
/// Default <see cref="IDiagnosticsDialog"/>: one modeless <see cref="DiagnosticsWindow"/> owned by the main window, so the
/// dashboard stays usable while it is open; opening it again brings the existing window to the front.
/// </summary>
public sealed class WpfDiagnosticsDialog(
    IRuntimeStatusMonitor runtime,
    IPerformanceMonitor performance,
    IErrorLog errors,
    IHuntingStatisticsMonitor statistics,
    IDiagnosticsProvider diagnostics,
    IReportExport export,
    IUiDispatcher dispatcher,
    TimeProvider timeProvider) : IDiagnosticsDialog
{
    private DiagnosticsWindow? _window;

    public void Show()
    {
        if (_window is { IsLoaded: true })
        {
            _window.Activate();
            return;
        }

        var viewModel = new DiagnosticsViewModel(runtime, performance, errors, statistics, diagnostics, export, dispatcher, timeProvider);
        _window = new DiagnosticsWindow(viewModel);
        _window.Closed += (_, _) => _window = null;
        if (System.Windows.Application.Current?.MainWindow is { IsVisible: true } owner)
        {
            _window.Owner = owner;
        }

        _window.Show();
    }
}
