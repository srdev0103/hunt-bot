namespace LineageClassicHunter.App.Settings;

/// <summary>Opens the Settings panel. Lets the dashboard view model open it without knowing about windows.</summary>
public interface ISettingsDialog
{
    /// <summary>Shows the panel modally; <c>true</c> when the user saved.</summary>
    bool ShowDialog();
}
