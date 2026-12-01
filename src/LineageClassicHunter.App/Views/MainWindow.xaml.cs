using System.Windows;
using LineageClassicHunter.App.ViewModels;

namespace LineageClassicHunter.App.Views;

/// <summary>Main dashboard window. Contains no business logic; all state comes from <see cref="DashboardViewModel"/>.</summary>
public partial class MainWindow : Window
{
    public MainWindow(DashboardViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        InitializeComponent();
        DataContext = viewModel;
    }
}
