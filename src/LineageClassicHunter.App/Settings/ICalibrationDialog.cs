namespace LineageClassicHunter.App.Settings;

/// <summary>Opens the screen calibration window. Lets the dashboard view model open it without knowing about windows.</summary>
public interface ICalibrationDialog
{
    /// <summary>
    /// Shows the (modeless) window, or brings it to the front; <paramref name="onSaved"/> runs each time it saves anything
    /// to the user's settings.
    /// </summary>
    void Show(Action onSaved);
}
