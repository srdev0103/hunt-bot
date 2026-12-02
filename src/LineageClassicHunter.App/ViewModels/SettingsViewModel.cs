using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.App.Settings;
using LineageClassicHunter.App.Theming;
using Microsoft.Extensions.Configuration;

namespace LineageClassicHunter.App.ViewModels;

/// <summary>
/// The Settings panel: the commonly tuned settings, the game window picker and the theme.
/// Values are edited as text and validated by the application's own validators on Save.
/// </summary>
/// <remarks>
/// Saved settings apply at the next start (modules read their settings once); the theme applies at once.
/// Structured settings (memory fields and collections, detection templates) stay in <c>appsettings.json</c>.
/// </remarks>
public sealed class SettingsViewModel : ObservableObject
{
    public const string RestartNotice = "Saved. Restart the application to apply the changes (the theme is applied now).";

    // Scalar settings (flat configuration keys).
    internal const string ThemeKey = WpfThemeService.ThemeSettingKey;
    internal const string WindowTitleKey = "WindowsIntegration:WindowTitleContains";
    internal const string WindowClassKey = "WindowsIntegration:WindowClassName";
    internal const string DataSourceKey = "GameState:DataSource";
    internal const string MemoryEnabledKey = "MemoryInspection:Enabled";
    internal const string DetectionEnabledKey = "Detection:Enabled";
    internal const string PlayerRelativeKey = "GameState:PlayerRelativeWhenPositionUnknown";
    internal const string AttackRangeKey = "Decision:AttackRange";
    internal const string MaxTargetDistanceKey = "Decision:MaxTargetDistance";
    internal const string LeashDistanceKey = "Decision:LeashDistance";
    internal const string UnknownHpAttackTimeoutKey = "Decision:UnknownHpAttackTimeoutSeconds";
    internal const string HealHpRatioKey = "Decision:HealHpRatio";
    internal const string RestHpRatioKey = "Decision:RestHpRatio";
    internal const string RestMpRatioKey = "Decision:RestMpRatio";
    internal const string AutomationEnabledKey = "Automation:Enabled";
    internal const string HealKeyKey = "Automation:Keys:Heal";
    internal const string RestKeyKey = "Automation:Keys:Rest";
    internal const string AttackRepeatKey = "Automation:AttackRepeatMilliseconds";
    internal const string MoveRepeatKey = "Automation:MoveRepeatMilliseconds";
    internal const string ProjectionModeKey = "ScreenProjection:Mode";
    internal const string TileWidthKey = "ScreenProjection:TileWidth";
    internal const string TileHeightKey = "ScreenProjection:TileHeight";
    internal const string PlayerScreenXKey = "ScreenProjection:PlayerScreenX";
    internal const string PlayerScreenYKey = "ScreenProjection:PlayerScreenY";

    // Collections.
    internal const string GameProcessNamesKey = "WindowsIntegration:GameProcessNames";
    internal const string AllowedTargetsKey = "Decision:AllowedTargets";
    internal const string IgnoredTargetsKey = "Decision:IgnoredTargets";
    internal const string TargetPrioritiesKey = "Decision:TargetPriorities";

    private static readonly string[] TextKeys =
    [
        WindowTitleKey, WindowClassKey, DataSourceKey, AttackRangeKey, MaxTargetDistanceKey, LeashDistanceKey,
        UnknownHpAttackTimeoutKey, HealHpRatioKey, RestHpRatioKey, RestMpRatioKey, HealKeyKey, RestKeyKey, AttackRepeatKey, MoveRepeatKey,
        ProjectionModeKey, TileWidthKey, TileHeightKey, PlayerScreenXKey, PlayerScreenYKey,
    ];

    private static readonly string[] FlagKeys = [MemoryEnabledKey, DetectionEnabledKey, AutomationEnabledKey, PlayerRelativeKey];

    private static readonly char[] ListSeparators = [',', ';', '\r', '\n'];

    private readonly ISettingsService _settings;
    private readonly IWindowCandidateProvider _windows;
    private readonly IThemeService _theme;
    private readonly Dictionary<string, string> _text = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _flags = new(StringComparer.OrdinalIgnoreCase);
    private AppTheme _selectedTheme;
    private string _gameProcessNames = string.Empty;
    private string _allowedTargets = string.Empty;
    private string _ignoredTargets = string.Empty;
    private string _targetPriorities = string.Empty;
    private WindowCandidate? _selectedWindow;
    private string? _errors;
    private string? _statusMessage;
    private bool _canSave;

    public SettingsViewModel(ISettingsService settings, IWindowCandidateProvider windows, IThemeService theme)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentNullException.ThrowIfNull(theme);

        _settings = settings;
        _windows = windows;
        _theme = theme;

        SaveCommand = new RelayCommand(() => Save(), () => _canSave);
        ResetToDefaultsCommand = new RelayCommand(ResetToDefaults);
        RefreshWindowsCommand = new RelayCommand(RefreshWindows);

        LoadFrom(settings.LoadEffective, "The saved settings could not be read");
        RefreshWindows();
    }

    /// <summary>Raised after a successful save (the window closes).</summary>
    public event EventHandler? Saved;

    public string UserSettingsPath => _settings.UserSettingsPath;

    public RelayCommand SaveCommand { get; }

    public RelayCommand ResetToDefaultsCommand { get; }

    public RelayCommand RefreshWindowsCommand { get; }

    public IReadOnlyList<AppTheme> Themes { get; } = Enum.GetValues<AppTheme>();

    public IReadOnlyList<string> DataSources { get; } = ["Live", "Simulation"];

    public IReadOnlyList<string> ProjectionModes { get; } = ["Isometric", "Linear"];

    /// <summary>Visible windows of running applications, for picking the game.</summary>
    public ObservableCollection<WindowCandidate> Windows { get; } = [];

    /// <summary>Validation or load errors, one per line; <c>null</c> when there are none.</summary>
    public string? Errors
    {
        get => _errors;
        private set => SetProperty(ref _errors, value);
    }

    public string? StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    // ---- General ----
    public AppTheme SelectedTheme
    {
        get => _selectedTheme;
        set => SetProperty(ref _selectedTheme, value);
    }

    // ---- Game ----
    /// <summary>Process names, comma-separated (<c>WindowsIntegration:GameProcessNames</c>).</summary>
    public string GameProcessNames
    {
        get => _gameProcessNames;
        set => SetProperty(ref _gameProcessNames, value ?? string.Empty);
    }

    /// <summary>Picking a window sets <see cref="GameProcessNames"/> to its process.</summary>
    public WindowCandidate? SelectedWindow
    {
        get => _selectedWindow;
        set
        {
            if (SetProperty(ref _selectedWindow, value) && value is not null)
            {
                GameProcessNames = value.ProcessName;
            }
        }
    }

    public string WindowTitleContains { get => Text(WindowTitleKey); set => SetText(WindowTitleKey, value); }

    public string WindowClassName { get => Text(WindowClassKey); set => SetText(WindowClassKey, value); }

    public string DataSource { get => Text(DataSourceKey); set => SetText(DataSourceKey, value); }

    public bool MemoryInspectionEnabled { get => _flags[MemoryEnabledKey]; set => SetFlag(MemoryEnabledKey, value); }

    public bool DetectionEnabled { get => _flags[DetectionEnabledKey]; set => SetFlag(DetectionEnabledKey, value); }

    /// <summary>Screen-only play: assume the player at the screen anchor when no position is known (e.g. memory denied).</summary>
    public bool PlayerRelativeEnabled { get => _flags[PlayerRelativeKey]; set => SetFlag(PlayerRelativeKey, value); }

    /// <summary>Modules default to enabled; the screen-only position defaults to off.</summary>
    private static bool FlagDefault(string key) => !string.Equals(key, PlayerRelativeKey, StringComparison.OrdinalIgnoreCase);

    // ---- Targeting and survival ----
    public string AttackRange { get => Text(AttackRangeKey); set => SetText(AttackRangeKey, value); }

    public string MaxTargetDistance { get => Text(MaxTargetDistanceKey); set => SetText(MaxTargetDistanceKey, value); }

    public string LeashDistance { get => Text(LeashDistanceKey); set => SetText(LeashDistanceKey, value); }

    /// <summary>Seconds a target in attack range with unknown HP may be attacked without evidence of damage (0 = no limit).</summary>
    public string UnknownHpAttackTimeout { get => Text(UnknownHpAttackTimeoutKey); set => SetText(UnknownHpAttackTimeoutKey, value); }

    /// <summary>Priorities as <c>Name=number</c> pairs, comma-separated.</summary>
    public string TargetPriorities
    {
        get => _targetPriorities;
        set => SetProperty(ref _targetPriorities, value ?? string.Empty);
    }

    public string AllowedTargets
    {
        get => _allowedTargets;
        set => SetProperty(ref _allowedTargets, value ?? string.Empty);
    }

    public string IgnoredTargets
    {
        get => _ignoredTargets;
        set => SetProperty(ref _ignoredTargets, value ?? string.Empty);
    }

    public string HealHpRatio { get => Text(HealHpRatioKey); set => SetText(HealHpRatioKey, value); }

    public string RestHpRatio { get => Text(RestHpRatioKey); set => SetText(RestHpRatioKey, value); }

    public string RestMpRatio { get => Text(RestMpRatioKey); set => SetText(RestMpRatioKey, value); }

    // ---- Automation ----
    public bool AutomationEnabled { get => _flags[AutomationEnabledKey]; set => SetFlag(AutomationEnabledKey, value); }

    public string HealKey { get => Text(HealKeyKey); set => SetText(HealKeyKey, value); }

    public string RestKey { get => Text(RestKeyKey); set => SetText(RestKeyKey, value); }

    public string AttackRepeatMilliseconds { get => Text(AttackRepeatKey); set => SetText(AttackRepeatKey, value); }

    public string MoveRepeatMilliseconds { get => Text(MoveRepeatKey); set => SetText(MoveRepeatKey, value); }

    // ---- Screen projection ----
    public string ProjectionMode { get => Text(ProjectionModeKey); set => SetText(ProjectionModeKey, value); }

    public string TileWidth { get => Text(TileWidthKey); set => SetText(TileWidthKey, value); }

    public string TileHeight { get => Text(TileHeightKey); set => SetText(TileHeightKey, value); }

    public string PlayerScreenX { get => Text(PlayerScreenXKey); set => SetText(PlayerScreenXKey, value); }

    public string PlayerScreenY { get => Text(PlayerScreenYKey); set => SetText(PlayerScreenYKey, value); }

    /// <summary>Validates and saves; on success applies the theme and raises <see cref="Saved"/>.</summary>
    public bool Save()
    {
        if (!_canSave)
        {
            return false;
        }

        var parseErrors = new List<string>();
        var scalars = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            [ThemeKey] = SelectedTheme.ToString(),
        };
        foreach (var key in TextKeys)
        {
            scalars[key] = Text(key).Trim();
        }

        foreach (var key in FlagKeys)
        {
            scalars[key] = _flags[key] ? "true" : "false";
        }

        var collections = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
        {
            [GameProcessNamesKey] = ToList(GameProcessNames),
            [AllowedTargetsKey] = ToList(AllowedTargets),
            [IgnoredTargetsKey] = ToList(IgnoredTargets),
            [TargetPrioritiesKey] = ParsePriorities(TargetPriorities, parseErrors),
        };

        if (parseErrors.Count > 0)
        {
            ShowErrors(parseErrors);
            return false;
        }

        var errors = _settings.Save(scalars, collections);
        if (errors.Count > 0)
        {
            ShowErrors(errors);
            return false;
        }

        Errors = null;
        StatusMessage = RestartNotice;
        if (_theme.Theme != SelectedTheme)
        {
            _theme.SetTheme(SelectedTheme);
        }

        Saved?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Formats a <c>Name=priority</c> map as the panel shows it.</summary>
    internal static string FormatPriorities(IEnumerable<KeyValuePair<string, string?>> priorities) =>
        string.Join(", ", priorities.Select(p => $"{p.Key}={p.Value}"));

    /// <summary>Parses <c>Orc=2, Skeleton=1</c>.</summary>
    internal static Dictionary<string, string> ParsePriorities(string text, List<string> errors)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Split(text))
        {
            var separator = entry.IndexOf('=', StringComparison.Ordinal);
            var name = separator > 0 ? entry[..separator].Trim() : string.Empty;
            var value = separator > 0 ? entry[(separator + 1)..].Trim() : string.Empty;
            if (name.Length == 0 || !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            {
                errors.Add($"Target priorities: '{entry}' must look like Name=number, for example Orc=2.");
            }
            else if (!result.TryAdd(name, value))
            {
                errors.Add($"Target priorities: '{name}' is listed twice.");
            }
        }

        return result;
    }

    /// <summary>Comma-, semicolon- or line-separated names, trimmed, without blanks or duplicates.</summary>
    internal static Dictionary<string, string> ToList(string text) =>
        Split(text)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select((name, index) => (Index: index.ToString(CultureInfo.InvariantCulture), Name: name))
            .ToDictionary(p => p.Index, p => p.Name);

    private static IEnumerable<string> Split(string text) =>
        text.Split(ListSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string JoinList(IConfiguration configuration, string key) =>
        string.Join(", ", configuration.GetSection(key).GetChildren().Select(c => c.Value).Where(v => !string.IsNullOrWhiteSpace(v)));

    private void ResetToDefaults()
    {
        if (LoadFrom(_settings.LoadDefaults, "The defaults could not be read"))
        {
            StatusMessage = "Defaults loaded. Save to keep them.";
        }
    }

    private void RefreshWindows()
    {
        var selectedProcess = _selectedWindow?.ProcessName;
        Windows.Clear();
        foreach (var candidate in _windows.GetCandidates())
        {
            Windows.Add(candidate);
        }

        _selectedWindow = Windows.FirstOrDefault(w => string.Equals(w.ProcessName, selectedProcess, StringComparison.OrdinalIgnoreCase));
        OnPropertyChanged(nameof(SelectedWindow));
    }

    private bool LoadFrom(Func<IConfiguration> load, string failureText)
    {
        IConfiguration configuration;
        try
        {
            configuration = load();
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            foreach (var key in FlagKeys)
            {
                _flags.TryAdd(key, FlagDefault(key));
            }

            _canSave = false;
            Errors = $"{failureText}: {ex.Message}";
            SaveCommand.RaiseCanExecuteChanged();
            return false;
        }

        SelectedTheme = Enum.TryParse<AppTheme>(configuration[ThemeKey], ignoreCase: true, out var theme) && Enum.IsDefined(theme)
            ? theme
            : AppTheme.System;
        foreach (var key in TextKeys)
        {
            _text[key] = configuration[key] ?? string.Empty;
        }

        foreach (var key in FlagKeys)
        {
            _flags[key] = bool.TryParse(configuration[key], out var flag) ? flag : FlagDefault(key);
        }

        GameProcessNames = JoinList(configuration, GameProcessNamesKey);
        AllowedTargets = JoinList(configuration, AllowedTargetsKey);
        IgnoredTargets = JoinList(configuration, IgnoredTargetsKey);
        TargetPriorities = FormatPriorities(configuration.GetSection(TargetPrioritiesKey).GetChildren().Select(c => KeyValuePair.Create(c.Key, c.Value)));

        _canSave = true;
        Errors = null;
        SaveCommand.RaiseCanExecuteChanged();
        OnPropertyChanged(string.Empty); // Every text and flag property changed.
        return true;
    }

    private void ShowErrors(IEnumerable<string> errors)
    {
        StatusMessage = null;
        Errors = string.Join(Environment.NewLine, errors);
    }

    private string Text(string key) => _text.GetValueOrDefault(key) ?? string.Empty;

    private void SetText(string key, string? value, [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
    {
        value ??= string.Empty;
        if (_text.TryGetValue(key, out var current) && current == value)
        {
            return;
        }

        _text[key] = value;
        OnPropertyChanged(propertyName);
    }

    private void SetFlag(string key, bool value, [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
    {
        if (_flags.TryGetValue(key, out var current) && current == value)
        {
            return;
        }

        _flags[key] = value;
        OnPropertyChanged(propertyName);
    }
}
