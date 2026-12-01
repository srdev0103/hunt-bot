using System.IO;
using System.Windows;
using LineageClassicHunter.App.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Win32;

namespace LineageClassicHunter.App.Theming;

/// <summary>Applies and remembers the dashboard's colour theme.</summary>
public interface IThemeService
{
    /// <summary>The chosen theme (may be <see cref="AppTheme.System"/>).</summary>
    AppTheme Theme { get; }

    /// <summary>Whether the dark palette is in effect (resolves <see cref="AppTheme.System"/>).</summary>
    bool IsDark { get; }

    /// <summary>Raised on the UI thread after the theme or its effective palette changes.</summary>
    event EventHandler? Changed;

    /// <summary>Applies <paramref name="theme"/> immediately and saves it as the user's preference.</summary>
    void SetTheme(AppTheme theme);
}

/// <summary>
/// <see cref="IThemeService"/> for WPF. Standard controls are styled by WPF's built-in Fluent theme
/// (<see cref="Application.ThemeMode"/>, which also themes the title bar); the dashboard's own colours (status
/// indicators, secondary text, log levels) come from <c>Themes/Light.xaml</c> or <c>Themes/Dark.xaml</c>.
/// </summary>
/// <remarks>
/// <see cref="Application.ThemeMode"/> is marked experimental (WPF0001) in .NET 10. It is used deliberately, and the
/// diagnostic is suppressed only here: if the API changes, this class is the only place to update.
/// </remarks>
public sealed partial class WpfThemeService : IThemeService, IDisposable
{
    public const string ThemeSettingKey = UiSettings.SectionName + ":" + nameof(UiSettings.Theme);
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private readonly ISettingsService _settings;
    private readonly ILogger<WpfThemeService> _logger;
    private readonly Func<bool> _systemUsesDarkTheme;
    private ResourceDictionary? _palette;
    private bool _disposed;

    public WpfThemeService(IOptions<UiSettings> options, ISettingsService settings, ILogger<WpfThemeService> logger)
        : this(options, settings, logger, SystemUsesDarkTheme)
    {
    }

    internal WpfThemeService(IOptions<UiSettings> options, ISettingsService settings, ILogger<WpfThemeService> logger, Func<bool> systemUsesDarkTheme)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(systemUsesDarkTheme);

        _settings = settings;
        _logger = logger;
        _systemUsesDarkTheme = systemUsesDarkTheme;
        Theme = options.Value.Theme;
        IsDark = Resolve(Theme);
        ApplyToApplication();
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    public AppTheme Theme { get; private set; }

    public bool IsDark { get; private set; }

    public event EventHandler? Changed;

    public void SetTheme(AppTheme theme)
    {
        if (!Enum.IsDefined(theme))
        {
            throw new ArgumentOutOfRangeException(nameof(theme), theme, "Unknown theme.");
        }

        Apply(theme);
        try
        {
            _settings.SetValue(ThemeSettingKey, theme.ToString());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // The theme still applies for this session.
            LogSaveFailed(ex);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
    }

    /// <summary>Reads Windows' "default app mode"; light when the value is missing.</summary>
    internal static bool SystemUsesDarkTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return key?.GetValue("AppsUseLightTheme") is int useLight && useLight == 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void Apply(AppTheme theme)
    {
        Theme = theme;
        IsDark = Resolve(theme);
        ApplyToApplication();
        LogThemeApplied(theme.ToString(), IsDark ? "dark" : "light");
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private bool Resolve(AppTheme theme) => theme switch
    {
        AppTheme.Dark => true,
        AppTheme.Light => false,
        _ => _systemUsesDarkTheme(),
    };

    private void ApplyToApplication()
    {
        // No WPF application (unit tests): only the state above changes.
        if (System.Windows.Application.Current is not { } application)
        {
            return;
        }

#pragma warning disable WPF0001 // Fluent ThemeMode is experimental in .NET 10; see the class remarks.
        application.ThemeMode = Theme switch
        {
            AppTheme.Light => ThemeMode.Light,
            AppTheme.Dark => ThemeMode.Dark,
            _ => ThemeMode.System,
        };
#pragma warning restore WPF0001

        var dictionaries = application.Resources.MergedDictionaries;
        if (_palette is not null)
        {
            dictionaries.Remove(_palette);
        }

        _palette = new ResourceDictionary { Source = PaletteUri(IsDark) };
        dictionaries.Add(_palette);
    }

    internal static Uri PaletteUri(bool dark) =>
        new($"pack://application:,,,/LineageClassicHunter;component/Themes/{(dark ? "Dark" : "Light")}.xaml", UriKind.Absolute);

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General || Theme != AppTheme.System || _disposed)
        {
            return;
        }

        // Raised on a system-events thread; the palette must change on the UI thread.
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (Theme == AppTheme.System && Resolve(AppTheme.System) != IsDark)
            {
                Apply(AppTheme.System);
            }
        });
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Theme {Theme} applied ({Palette} palette)")]
    private partial void LogThemeApplied(string theme, string palette);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The theme preference could not be saved")]
    private partial void LogSaveFailed(Exception exception);
}
