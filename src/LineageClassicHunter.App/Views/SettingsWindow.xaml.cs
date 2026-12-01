using System.Windows;
using LineageClassicHunter.App.ViewModels;

namespace LineageClassicHunter.App.Views;

/// <summary>The Settings panel. All behaviour is in <see cref="SettingsViewModel"/>.</summary>
public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _viewModel;

    public SettingsWindow(SettingsViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        viewModel.Saved += OnSaved;
        Closed += (_, _) => viewModel.Saved -= OnSaved;
    }

    private void OnSaved(object? sender, EventArgs e)
    {
        try
        {
            DialogResult = true; // Closes a window shown with ShowDialog.
        }
        catch (InvalidOperationException)
        {
            Close(); // Shown modelessly (e.g. in tests).
        }
    }

    internal SettingsViewModel ViewModel => _viewModel;
}
