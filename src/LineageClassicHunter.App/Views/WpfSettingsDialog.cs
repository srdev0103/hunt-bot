using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.App.Settings;
using LineageClassicHunter.App.Theming;
using LineageClassicHunter.App.ViewModels;

namespace LineageClassicHunter.App.Views;

/// <summary>Default <see cref="ISettingsDialog"/>: a modal <see cref="SettingsWindow"/> owned by the main window.</summary>
public sealed class WpfSettingsDialog(ISettingsService settings, IWindowCandidateProvider windows, IThemeService theme) : ISettingsDialog
{
    public bool ShowDialog()
    {
        var viewModel = new SettingsViewModel(settings, windows, theme);
        var window = new SettingsWindow(viewModel);
        if (System.Windows.Application.Current?.MainWindow is { IsVisible: true } owner)
        {
            window.Owner = owner;
        }

        return window.ShowDialog() == true;
    }
}
