using System.Windows;
using LineageClassicHunter.App.ViewModels;

namespace LineageClassicHunter.App.Views;

/// <summary>The Diagnostics window. All behaviour is in <see cref="DiagnosticsViewModel"/>, which is disposed on close.</summary>
public partial class DiagnosticsWindow : Window
{
    public DiagnosticsWindow(DiagnosticsViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        InitializeComponent();
        DataContext = viewModel;
        ViewModel = viewModel;
        Closed += (_, _) => viewModel.Dispose();
    }

    internal DiagnosticsViewModel ViewModel { get; }
}
