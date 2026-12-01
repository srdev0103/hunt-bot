namespace LineageClassicHunter.App.Settings;

/// <summary>Colour theme of the dashboard.</summary>
public enum AppTheme
{
    /// <summary>Follow the Windows "app mode" setting (Settings → Personalization → Colors).</summary>
    System = 0,

    Light,

    Dark,
}

/// <summary>Dashboard preferences bound from the <c>Ui</c> configuration section.</summary>
public sealed class UiSettings
{
    public const string SectionName = "Ui";

    public AppTheme Theme { get; set; } = AppTheme.System;
}
