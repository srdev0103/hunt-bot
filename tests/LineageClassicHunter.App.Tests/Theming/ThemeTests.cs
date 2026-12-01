using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Media;
using LineageClassicHunter.App.Settings;
using LineageClassicHunter.App.Tests.Fakes;
using LineageClassicHunter.App.Theming;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.App.Tests.Theming;

public sealed class ThemeTests
{
    private readonly FakeSettingsService _settings = new();

    private WpfThemeService Create(AppTheme initial, bool systemDark = false) =>
        new(Options.Create(new UiSettings { Theme = initial }), _settings, NullLogger<WpfThemeService>.Instance, () => systemDark);

    [Theory]
    [InlineData(AppTheme.Light, false, false)]
    [InlineData(AppTheme.Dark, false, true)]
    [InlineData(AppTheme.System, false, false)]
    [InlineData(AppTheme.System, true, true)]
    public void InitialTheme_ResolvesTheEffectivePalette(AppTheme theme, bool systemDark, bool expectedDark)
    {
        using var service = Create(theme, systemDark);

        Assert.Equal(theme, service.Theme);
        Assert.Equal(expectedDark, service.IsDark);
        Assert.Empty(_settings.Values); // Applying the saved theme at startup does not write it back.
    }

    [Fact]
    public void SetTheme_AppliesAtOnce_RaisesChanged_AndRemembersTheChoice()
    {
        using var service = Create(AppTheme.Light);
        var changes = 0;
        service.Changed += (_, _) => changes++;

        service.SetTheme(AppTheme.Dark);

        Assert.True(service.IsDark);
        Assert.Equal(1, changes);
        Assert.Equal("Dark", _settings.Values[WpfThemeService.ThemeSettingKey]);
    }

    [Fact]
    public void SetTheme_WhenSavingFails_StillAppliesTheTheme()
    {
        using var service = Create(AppTheme.Light);
        _settings.ThrowOnSet = new IOException("disk full");

        service.SetTheme(AppTheme.Dark);

        Assert.True(service.IsDark);
    }

    [Fact]
    public void SetTheme_RejectsUnknownValues()
    {
        using var service = Create(AppTheme.Light);

        Assert.Throws<ArgumentOutOfRangeException>(() => service.SetTheme((AppTheme)42));
    }

    [Fact]
    public void SystemThemeDetection_DoesNotThrow()
    {
        _ = WpfThemeService.SystemUsesDarkTheme(); // Reads HKCU; either answer is fine.
    }

    [Fact]
    public void LightAndDarkPalettes_DefineTheSameBrushes()
    {
        RunOnStaThread(() =>
        {
            var light = new ResourceDictionary { Source = WpfThemeService.PaletteUri(dark: false) };
            var dark = new ResourceDictionary { Source = WpfThemeService.PaletteUri(dark: true) };

            var lightKeys = light.Keys.Cast<string>().Order(StringComparer.Ordinal).ToList();
            var darkKeys = dark.Keys.Cast<string>().Order(StringComparer.Ordinal).ToList();

            Assert.Equal(lightKeys, darkKeys);
            Assert.Contains("StatusGoodBrush", lightKeys);
            Assert.All(lightKeys, key => Assert.IsType<SolidColorBrush>(light[key]));
            Assert.All(lightKeys, key => Assert.IsType<SolidColorBrush>(dark[key]));
            Assert.NotEqual(((SolidColorBrush)light["TextSecondaryBrush"]).Color, ((SolidColorBrush)dark["TextSecondaryBrush"]).Color);
        });
    }

    [Fact]
    public void SharedStyles_UseOnlyBrushesThePalettesDefine()
    {
        var styles = File.ReadAllText(FindSourceFile("Themes", "Styles.xaml"));
        var light = File.ReadAllText(FindSourceFile("Themes", "Light.xaml"));

        var used = System.Text.RegularExpressions.Regex.Matches(styles, @"DynamicResource (\w+)").Select(m => m.Groups[1].Value).Distinct();

        Assert.All(used, key => Assert.Contains($"x:Key=\"{key}\"", light, StringComparison.Ordinal));
    }

    internal static void RunOnStaThread(Action action)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    /// <summary>Finds a source file from this test file's compile-time location (builds may output elsewhere).</summary>
    private static string FindSourceFile(string folder, string file, [System.Runtime.CompilerServices.CallerFilePath] string testFile = "")
    {
        string[] relative = [folder, file];
        for (var directory = new DirectoryInfo(Path.GetDirectoryName(testFile)!); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine([directory.FullName, "src", "LineageClassicHunter.App", .. relative]);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException("Source file not found: " + string.Join('/', relative));
    }
}
