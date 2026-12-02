using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LineageClassicHunter.Abstractions.Geometry;
using LineageClassicHunter.App.ViewModels;

namespace LineageClassicHunter.App.Views;

/// <summary>
/// Shows the captured game window at 1:1 scale (one image pixel per device-independent unit, so mouse positions are
/// client-area pixels) and lets the user drag a selection rectangle.
/// </summary>
public partial class CalibrationWindow : Window
{
    private readonly CalibrationViewModel _viewModel;
    private Point? _dragStart;

    public CalibrationWindow(CalibrationViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        viewModel.PropertyChanged += OnViewModelChanged;
        Closed += (_, _) => viewModel.PropertyChanged -= OnViewModelChanged;
    }

    internal CalibrationViewModel ViewModel => _viewModel;

    /// <summary>Hides this window while counting down and capturing, so it does not cover the game.</summary>
    private async void OnCaptureClick(object sender, RoutedEventArgs e)
    {
        Hide();
        try
        {
            await _viewModel.CaptureCommand.ExecuteAsync().ConfigureAwait(true);
        }
        finally
        {
            Show();
            Activate();
        }
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CalibrationViewModel.Frame))
        {
            Capture.Source = _viewModel.Frame is { } frame
                ? BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgr24, null, frame.Bgr, frame.Width * 3)
                : null;
        }
        else if (e.PropertyName == nameof(CalibrationViewModel.Selection))
        {
            ShowSelection(_viewModel.Selection);
        }
    }

    private void OnSurfaceMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel.Frame is null)
        {
            return;
        }

        _dragStart = e.GetPosition(Capture);
        Surface.CaptureMouse();
        UpdateSelection(e.GetPosition(Capture));
    }

    private void OnSurfaceMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not null)
        {
            UpdateSelection(e.GetPosition(Capture));
        }
    }

    private void OnSurfaceMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragStart is null)
        {
            return;
        }

        UpdateSelection(e.GetPosition(Capture));
        _dragStart = null;
        Surface.ReleaseMouseCapture();
    }

    private void UpdateSelection(Point current)
    {
        if (_dragStart is not { } start)
        {
            return;
        }

        var x = (int)Math.Floor(Math.Min(start.X, current.X));
        var y = (int)Math.Floor(Math.Min(start.Y, current.Y));
        var right = (int)Math.Ceiling(Math.Max(start.X, current.X));
        var bottom = (int)Math.Ceiling(Math.Max(start.Y, current.Y));
        _viewModel.Selection = new ScreenRectangle(x, y, right - x, bottom - y); // Clipped to the frame by the view model.
    }

    private void ShowSelection(ScreenRectangle? selection)
    {
        if (selection is not { } r)
        {
            SelectionBox.Visibility = Visibility.Collapsed;
            return;
        }

        Canvas.SetLeft(SelectionBox, r.X);
        Canvas.SetTop(SelectionBox, r.Y);
        SelectionBox.Width = r.Width;
        SelectionBox.Height = r.Height;
        SelectionBox.Visibility = Visibility.Visible;
    }
}
