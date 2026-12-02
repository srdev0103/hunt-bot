using System.IO;
using LineageClassicHunter.Abstractions.Detection;
using LineageClassicHunter.Abstractions.Geometry;
using LineageClassicHunter.App.Settings;
using LineageClassicHunter.App.Tests.Fakes;
using LineageClassicHunter.App.ViewModels;

namespace LineageClassicHunter.App.Tests.Settings;

/// <summary>The screen calibration window's logic: capture, selection, templates and bars written to the user settings.</summary>
public sealed class CalibrationTests : IDisposable
{
    private static readonly CapturedFrame Frame = new(400, 300, new byte[400 * 300 * 3]);

    private readonly SettingsTestFolder _folder = new();
    private readonly FakeScreenCalibration _calibration = new() { Next = new CalibrationCapture(Frame, null) };

    public void Dispose() => _folder.Dispose();

    private CalibrationViewModel Create() =>
        new(_calibration, new UserSettingsService(_folder.Files), _ => Task.CompletedTask, new FrozenTimeProvider());

    private async Task<CalibrationViewModel> Captured()
    {
        var vm = Create();
        await vm.CaptureCommand.ExecuteAsync();
        Assert.Same(Frame, vm.Frame);
        return vm;
    }

    [Fact]
    public async Task Capture_ShowsTheFrame_OrExplainsWhyNot()
    {
        _calibration.Next = CalibrationCapture.Failed("The game window is minimized.");
        var vm = Create();

        await vm.CaptureCommand.ExecuteAsync();
        Assert.Null(vm.Frame);
        Assert.Contains("minimized", vm.Errors, StringComparison.Ordinal);

        _calibration.Next = new CalibrationCapture(Frame, null);
        await vm.CaptureCommand.ExecuteAsync();
        Assert.Same(Frame, vm.Frame);
        Assert.Null(vm.Errors);
        Assert.StartsWith("Captured 400×300", vm.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Capture_CountsDown_BeforeCapturing()
    {
        var waits = new List<TimeSpan>();
        var vm = new CalibrationViewModel(_calibration, new UserSettingsService(_folder.Files), d =>
        {
            waits.Add(d);
            return Task.CompletedTask;
        });

        await vm.CaptureCommand.ExecuteAsync();

        Assert.Equal(CalibrationViewModel.DefaultCaptureDelaySeconds, waits.Count);
        Assert.Equal(1, _calibration.Captures);
    }

    [Fact]
    public async Task Selection_IsNormalisedAndClippedToTheFrame_AndEnablesTheActions()
    {
        var vm = await Captured();
        Assert.False(vm.UseAsHpBarCommand.CanExecute(null));

        vm.Selection = new ScreenRectangle(390, 290, -40, -30); // Dragged up-left.
        Assert.Equal(new ScreenRectangle(350, 260, 40, 30), vm.Selection);

        vm.Selection = new ScreenRectangle(380, 280, 50, 50); // Past the edge.
        Assert.Equal(new ScreenRectangle(380, 280, 20, 20), vm.Selection);
        Assert.True(vm.UseAsHpBarCommand.CanExecute(null));
        Assert.False(vm.SaveTemplateCommand.CanExecute(null)); // No name yet.

        vm.TemplateName = "Orc";
        Assert.True(vm.SaveTemplateCommand.CanExecute(null));

        vm.Selection = new ScreenRectangle(10, 10, 1, 1); // A click, not a drag.
        Assert.Null(vm.Selection);
    }

    [Fact]
    public async Task SaveTemplate_WritesTheImage_AndAddsItToTheUserSettings_KeepingEarlierOnes()
    {
        var vm = await Captured();
        var saved = 0;
        vm.Saved += (_, _) => saved++;

        vm.Selection = new ScreenRectangle(100, 50, 32, 48);
        vm.TemplateName = "Orc Warrior";
        vm.SaveTemplateCommand.Execute(null);
        vm.Selection = new ScreenRectangle(200, 50, 30, 40);
        vm.TemplateName = "Wolf";
        vm.SaveTemplateCommand.Execute(null);

        Assert.Null(vm.Errors);
        Assert.Equal(2, saved);
        Assert.True(vm.HasSaved);
        var (region, path) = _calibration.SavedRegions[0];
        Assert.Equal(new ScreenRectangle(100, 50, 32, 48), region);
        Assert.Equal(vm.TemplateFolder, Path.GetDirectoryName(path));
        Assert.StartsWith("Orc_Warrior-", Path.GetFileName(path), StringComparison.Ordinal);

        var values = _folder.UserValues();
        Assert.Equal("Orc Warrior", values["Detection:Templates:0:Label"]);
        Assert.Equal(path, values["Detection:Templates:0:Path"]);
        Assert.Equal("Wolf", values["Detection:Templates:1:Label"]);
        Assert.Contains("Restart the application", vm.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UseAsHpBar_SavesTheRegionAndColour_AndASecondTimeReplacesIt_NotAddsIt()
    {
        var vm = await Captured();
        vm.Selection = new ScreenRectangle(20, 280, 150, 12);
        vm.UseAsHpBarCommand.Execute(null);
        vm.UseAsMpBarCommand.Execute(null);

        _calibration.Colour = new BarColourRange(0, 8, 150, 255, 140, 255, 0.9);
        vm.Selection = new ScreenRectangle(22, 281, 148, 10);
        vm.UseAsHpBarCommand.Execute(null);

        Assert.Null(vm.Errors);
        var values = _folder.UserValues();
        Assert.Equal("Player.Hp", values["ScreenAnalysis:Bars:0:Field"]);
        Assert.Equal("22", values["ScreenAnalysis:Bars:0:Region:X"]);
        Assert.Equal("148", values["ScreenAnalysis:Bars:0:Region:Width"]);
        Assert.Equal(("0", "8", "150", "140"), (values["ScreenAnalysis:Bars:0:HueMin"], values["ScreenAnalysis:Bars:0:HueMax"], values["ScreenAnalysis:Bars:0:SaturationMin"], values["ScreenAnalysis:Bars:0:ValueMin"]));
        Assert.Equal("Player.Mp", values["ScreenAnalysis:Bars:1:Field"]);
        Assert.False(values.ContainsKey("ScreenAnalysis:Bars:2:Field"));
        Assert.Contains("HP bar saved", vm.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AWrappedHueRange_IsDescribedAsSuch()
    {
        var vm = await Captured();
        vm.Selection = new ScreenRectangle(20, 280, 150, 12);

        vm.UseAsHpBarCommand.Execute(null);

        Assert.Contains("hue 170–179 and 0–10", vm.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASelectionWithoutColour_IsNotSavedAsABar()
    {
        _calibration.Colour = null;
        var vm = await Captured();
        vm.Selection = new ScreenRectangle(20, 280, 150, 12);

        vm.UseAsHpBarCommand.Execute(null);

        Assert.Contains("too few coloured pixels", vm.Errors, StringComparison.Ordinal);
        Assert.False(vm.HasSaved);
        Assert.False(File.Exists(_folder.UserFile));
    }

    [Fact]
    public void Writer_RejectsWhatTheApplicationsValidatorsReject_AndSavesNothing()
    {
        var writer = new CalibrationSettingsWriter(new UserSettingsService(_folder.Files));

        var errors = writer.AddTemplate("Orc", "orc.png", threshold: 1.5);

        Assert.NotEmpty(errors);
        Assert.False(File.Exists(_folder.UserFile));
    }
}
