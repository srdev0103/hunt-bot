using System.Globalization;
using System.IO;
using System.Text;
using LineageClassicHunter.Abstractions.Detection;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Geometry;
using LineageClassicHunter.App.Settings;

namespace LineageClassicHunter.App.ViewModels;

/// <summary>
/// Screen calibration: capture the game window, select a rectangle, and save it as a monster template or as the HP/MP
/// bar (region and colour range). Results go to the user's settings and apply after a restart.
/// </summary>
public sealed class CalibrationViewModel : ObservableObject
{
    /// <summary>Default countdown before capturing, so the game window can be brought to the front.</summary>
    public const int DefaultCaptureDelaySeconds = 3;

    private readonly IScreenCalibration _calibration;
    private readonly CalibrationSettingsWriter _writer;
    private readonly Func<TimeSpan, Task> _delay;
    private readonly TimeProvider _time;
    private CapturedFrame? _frame;
    private ScreenRectangle? _selection;
    private string _templateName = string.Empty;
    private string? _statusMessage;
    private string? _errors;
    private int _captureDelaySeconds = DefaultCaptureDelaySeconds;

    public CalibrationViewModel(IScreenCalibration calibration, ISettingsService settings, Func<TimeSpan, Task>? delay = null, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        ArgumentNullException.ThrowIfNull(settings);
        _calibration = calibration;
        _writer = new CalibrationSettingsWriter(settings);
        _delay = delay ?? (d => Task.Delay(d));
        _time = time ?? TimeProvider.System;
        TemplateFolder = Path.Combine(Path.GetDirectoryName(settings.UserSettingsPath) ?? string.Empty, "templates");

        CaptureCommand = new AsyncRelayCommand(CaptureAsync, static () => true, ex => Errors = $"Capture failed: {ex.Message}");
        SaveTemplateCommand = new RelayCommand(SaveTemplate, () => HasSelection && !string.IsNullOrWhiteSpace(TemplateName));
        UseAsHpBarCommand = new RelayCommand(() => SetBar(GameStateFieldNames.PlayerHp, "HP"), () => HasSelection);
        UseAsMpBarCommand = new RelayCommand(() => SetBar(GameStateFieldNames.PlayerMp, "MP"), () => HasSelection);
    }

    /// <summary>Raised after something was saved to the user's settings.</summary>
    public event EventHandler? Saved;

    /// <summary>Where template images are written (next to the user's settings file).</summary>
    public string TemplateFolder { get; }

    /// <summary>Whether anything was saved in this session (a restart is needed).</summary>
    public bool HasSaved { get; private set; }

    public AsyncRelayCommand CaptureCommand { get; }

    public RelayCommand SaveTemplateCommand { get; }

    public RelayCommand UseAsHpBarCommand { get; }

    public RelayCommand UseAsMpBarCommand { get; }

    /// <summary>The last capture; null before the first one.</summary>
    public CapturedFrame? Frame
    {
        get => _frame;
        private set
        {
            if (SetProperty(ref _frame, value))
            {
                Selection = null;
            }
        }
    }

    /// <summary>The selected rectangle in client-area pixels (set by the view); null when nothing is selected.</summary>
    public ScreenRectangle? Selection
    {
        get => _selection;
        set
        {
            var clipped = value is { } r && Frame is { } f ? Clip(r, f) : null;
            if (SetProperty(ref _selection, clipped))
            {
                OnPropertyChanged(nameof(SelectionText));
                RaiseCanExecuteChanged();
            }
        }
    }

    public string SelectionText => Selection is { } r
        ? string.Create(CultureInfo.InvariantCulture, $"Selected {r.Width}×{r.Height} at ({r.X}, {r.Y})")
        : Frame is null ? "Capture the game window first." : "Drag a rectangle over a monster or a bar.";

    public string TemplateName
    {
        get => _templateName;
        set
        {
            if (SetProperty(ref _templateName, value))
            {
                RaiseCanExecuteChanged();
            }
        }
    }

    public int CaptureDelaySeconds
    {
        get => _captureDelaySeconds;
        set => SetProperty(ref _captureDelaySeconds, Math.Clamp(value, 0, 10));
    }

    public string? StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public string? Errors
    {
        get => _errors;
        private set => SetProperty(ref _errors, value);
    }

    private bool HasSelection => Frame is not null && Selection is { IsEmpty: false };

    private async Task CaptureAsync()
    {
        Errors = null;
        for (var remaining = CaptureDelaySeconds; remaining > 0; remaining--)
        {
            StatusMessage = $"Capturing in {remaining} s: bring the game window to the front…";
            await _delay(TimeSpan.FromSeconds(1)).ConfigureAwait(true);
        }

        var result = _calibration.CaptureGameWindow();
        if (result.Frame is null)
        {
            StatusMessage = null;
            Errors = $"Could not capture the game window: {result.Error}";
            return;
        }

        Frame = result.Frame;
        StatusMessage = string.Create(CultureInfo.InvariantCulture, $"Captured {Frame.Width}×{Frame.Height}. {SelectionText}");
    }

    private void SaveTemplate()
    {
        if (Frame is not { } frame || Selection is not { } region)
        {
            return;
        }

        var label = TemplateName.Trim();
        var path = Path.Combine(TemplateFolder, $"{FileSafe(label)}-{_time.GetLocalNow():yyyyMMdd-HHmmss}.png");
        try
        {
            _calibration.SaveRegion(frame, region, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Errors = $"Could not save the template image: {ex.Message}";
            return;
        }

        Report(_writer.AddTemplate(label, path), $"Template '{label}' saved ({region.Width}×{region.Height}): {path}");
    }

    private void SetBar(string field, string name)
    {
        if (Frame is not { } frame || Selection is not { } region)
        {
            return;
        }

        var colour = _calibration.EstimateBarColour(frame, region);
        if (colour is null)
        {
            Errors = $"The selection has too few coloured pixels for a bar. Select only the {name} bar, while it is full.";
            return;
        }

        var hue = colour.HueMin <= colour.HueMax ? $"{colour.HueMin}–{colour.HueMax}" : $"{colour.HueMin}–179 and 0–{colour.HueMax}";
        Report(
            _writer.SetBar(field, region, colour),
            string.Create(CultureInfo.InvariantCulture, $"{name} bar saved: {region.Width}×{region.Height} at ({region.X}, {region.Y}), hue {hue}, {colour.Coverage:P0} of the selection matches."));
    }

    private void Report(IReadOnlyList<string> errors, string success)
    {
        if (errors.Count > 0)
        {
            Errors = string.Join(Environment.NewLine, errors);
            return;
        }

        Errors = null;
        StatusMessage = success + " Restart the application to apply.";
        HasSaved = true;
        Saved?.Invoke(this, EventArgs.Empty);
    }

    private void RaiseCanExecuteChanged()
    {
        SaveTemplateCommand.RaiseCanExecuteChanged();
        UseAsHpBarCommand.RaiseCanExecuteChanged();
        UseAsMpBarCommand.RaiseCanExecuteChanged();
    }

    private static ScreenRectangle? Clip(ScreenRectangle r, CapturedFrame frame)
    {
        var left = Math.Clamp(Math.Min(r.X, r.X + r.Width), 0, frame.Width);
        var top = Math.Clamp(Math.Min(r.Y, r.Y + r.Height), 0, frame.Height);
        var right = Math.Clamp(Math.Max(r.X, r.X + r.Width), 0, frame.Width);
        var bottom = Math.Clamp(Math.Max(r.Y, r.Y + r.Height), 0, frame.Height);
        return right - left >= 2 && bottom - top >= 2 ? new ScreenRectangle(left, top, right - left, bottom - top) : null;
    }

    private static string FileSafe(string label)
    {
        var builder = new StringBuilder(label.Length);
        foreach (var c in label)
        {
            builder.Append(char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_');
        }

        return builder.Length == 0 ? "template" : builder.ToString();
    }
}
