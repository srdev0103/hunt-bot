using LineageClassicHunter.Abstractions.Detection;
using LineageClassicHunter.App.Settings;
using LineageClassicHunter.App.ViewModels;

namespace LineageClassicHunter.App.Views;

/// <summary>Default <see cref="ICalibrationDialog"/>: one modeless <see cref="CalibrationWindow"/> owned by the main window.</summary>
public sealed class WpfCalibrationDialog(IScreenCalibration calibration, ISettingsService settings) : ICalibrationDialog
{
    private CalibrationWindow? _window;

    public void Show(Action onSaved)
    {
        ArgumentNullException.ThrowIfNull(onSaved);
        if (_window is { IsLoaded: true })
        {
            _window.Activate();
            return;
        }

        var viewModel = new CalibrationViewModel(calibration, settings);
        viewModel.Saved += (_, _) => onSaved();
        _window = new CalibrationWindow(viewModel);
        _window.Closed += (_, _) => _window = null;
        if (System.Windows.Application.Current?.MainWindow is { IsVisible: true } owner)
        {
            _window.Owner = owner;
        }

        _window.Show();
    }
}
