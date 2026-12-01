using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using LineageClassicHunter.Abstractions.Application;

namespace LineageClassicHunter.App.Converters;

/// <summary>Maps <see cref="ApplicationState"/> to a status-indicator colour.</summary>
[ValueConversion(typeof(ApplicationState), typeof(Brush))]
public sealed class ApplicationStateToBrushConverter : IValueConverter
{
    private static readonly Brush Running = Freeze(new SolidColorBrush(Color.FromRgb(0x2E, 0x9E, 0x5B)));
    private static readonly Brush Transitioning = Freeze(new SolidColorBrush(Color.FromRgb(0xE0, 0xA1, 0x1B)));
    private static readonly Brush Faulted = Freeze(new SolidColorBrush(Color.FromRgb(0xD1, 0x3B, 0x3B)));
    private static readonly Brush Inactive = Freeze(new SolidColorBrush(Color.FromRgb(0x8A, 0x8A, 0x8A)));

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        ApplicationState.Running => Running,
        ApplicationState.Starting or ApplicationState.Stopping => Transitioning,
        ApplicationState.Faulted => Faulted,
        _ => Inactive,
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    private static Brush Freeze(Brush brush)
    {
        brush.Freeze();
        return brush;
    }
}
