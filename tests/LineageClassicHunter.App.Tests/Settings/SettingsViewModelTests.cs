using System.IO;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.App.Settings;
using LineageClassicHunter.App.Tests.Fakes;
using LineageClassicHunter.App.ViewModels;

namespace LineageClassicHunter.App.Tests.Settings;

public sealed class SettingsViewModelTests : IDisposable
{
    private readonly SettingsTestFolder _folder = new();
    private readonly FakeWindowCandidates _windows = new();
    private readonly FakeThemeService _theme = new();

    public void Dispose() => _folder.Dispose();

    private SettingsViewModel Create() => new(new UserSettingsService(_folder.Files), _windows, _theme);

    [Fact]
    public void Opens_WithTheShippedDefaults()
    {
        var vm = Create();

        Assert.Equal(AppTheme.System, vm.SelectedTheme);
        Assert.Equal(string.Empty, vm.GameProcessNames);
        Assert.Equal("Live", vm.DataSource);
        Assert.Equal("1", vm.AttackRange);
        Assert.Equal("0.5", vm.HealHpRatio);
        Assert.Equal("Isometric", vm.ProjectionMode);
        Assert.Equal(string.Empty, vm.PlayerScreenX);
        Assert.True(vm.AutomationEnabled && vm.MemoryInspectionEnabled && vm.DetectionEnabled);
        Assert.False(vm.PlayerRelativeEnabled); // Screen-only position is opt-in.
        Assert.True(vm.SaveCommand.CanExecute(null));
        Assert.Null(vm.Errors);
        Assert.Equal(_folder.UserFile, vm.UserSettingsPath);
    }

    [Fact]
    public void ScreenOnlyPosition_IsSavedWhenTurnedOn_AndNotStoredWhenLeftAtTheDefault()
    {
        var vm = Create();
        Assert.True(vm.Save());
        Assert.False(_folder.UserValues().ContainsKey(SettingsViewModel.PlayerRelativeKey));

        vm.PlayerRelativeEnabled = true;
        vm.MemoryInspectionEnabled = false;
        Assert.True(vm.Save());

        var values = _folder.UserValues();
        Assert.Equal("true", values[SettingsViewModel.PlayerRelativeKey], ignoreCase: true);
        Assert.Equal("false", values[SettingsViewModel.MemoryEnabledKey], ignoreCase: true);
        Assert.True(Create().PlayerRelativeEnabled); // Reopened: read back from the user file.
    }

    [Fact]
    public void Save_WritesOnlyTheChanges_AppliesTheTheme_AndRaisesSaved()
    {
        var vm = Create();
        var saved = 0;
        vm.Saved += (_, _) => saved++;

        vm.SelectedTheme = AppTheme.Dark;
        vm.GameProcessNames = "lineage, lin2.exe ,lineage";
        vm.AttackRange = " 2 ";
        vm.HealKey = "F5";
        vm.AutomationEnabled = false;
        vm.TargetPriorities = "Orc=2, Skeleton = 1";
        vm.IgnoredTargets = "Guard";
        vm.DataSource = "Simulation";

        Assert.True(vm.Save());

        Assert.Equal(1, saved);
        Assert.Null(vm.Errors);
        Assert.Equal(SettingsViewModel.RestartNotice, vm.StatusMessage);
        Assert.Equal([AppTheme.Dark], _theme.Applied);
        var values = _folder.UserValues();
        Assert.Equal("Dark", values["Ui:Theme"]);
        Assert.Equal("lineage", values["WindowsIntegration:GameProcessNames:0"]);
        Assert.Equal("lin2.exe", values["WindowsIntegration:GameProcessNames:1"]);
        Assert.False(values.ContainsKey("WindowsIntegration:GameProcessNames:2")); // Duplicate removed.
        Assert.Equal("2", values["Decision:AttackRange"]);
        Assert.Equal("F5", values["Automation:Keys:Heal"]);
        Assert.Equal("false", values["Automation:Enabled"], ignoreCase: true);
        Assert.Equal("2", values["Decision:TargetPriorities:Orc"]);
        Assert.Equal("1", values["Decision:TargetPriorities:Skeleton"]);
        Assert.Equal("Guard", values["Decision:IgnoredTargets:0"]);
        Assert.Equal("Simulation", values["GameState:DataSource"]);
        Assert.False(values.ContainsKey("Decision:HealHpRatio")); // Unchanged values are not stored.
    }

    [Fact]
    public void Reopening_ShowsWhatWasSaved()
    {
        var first = Create();
        first.GameProcessNames = "lineage";
        first.TargetPriorities = "Orc=2";
        first.TileWidth = "48";
        Assert.True(first.Save());

        var second = Create();

        Assert.Equal("lineage", second.GameProcessNames);
        Assert.Equal("Orc=2", second.TargetPriorities);
        Assert.Equal("48", second.TileWidth);
    }

    [Fact]
    public void InvalidValues_ShowErrors_AndKeepThePanelOpen()
    {
        var vm = Create();
        var saved = 0;
        vm.Saved += (_, _) => saved++;
        vm.AttackRange = "far";
        vm.RestKey = "NoSuchKey";

        Assert.False(vm.Save());

        Assert.Equal(0, saved);
        Assert.Contains("AttackRange", vm.Errors, StringComparison.Ordinal);
        Assert.Null(vm.StatusMessage);
        Assert.False(File.Exists(_folder.UserFile));
        Assert.Empty(_theme.Applied);
    }

    [Fact]
    public void UnknownHpAttackTimeout_IsEditable_SavedAndReopened()
    {
        var first = Create();
        Assert.Equal("60", first.UnknownHpAttackTimeout); // Shipped default.

        first.UnknownHpAttackTimeout = "0"; // 0 = no limit.
        Assert.True(first.Save());

        Assert.Equal("0", _folder.UserValues()["Decision:UnknownHpAttackTimeoutSeconds"]);
        Assert.Equal("0", Create().UnknownHpAttackTimeout);
    }

    [Fact]
    public void NegativeUnknownHpAttackTimeout_IsRejected()
    {
        var vm = Create();
        vm.UnknownHpAttackTimeout = "-5";

        Assert.False(vm.Save());

        Assert.Contains("UnknownHpAttackTimeoutSeconds", vm.Errors, StringComparison.Ordinal);
        Assert.False(File.Exists(_folder.UserFile));
    }

    [Theory]
    [InlineData("Orc")]
    [InlineData("Orc=high")]
    [InlineData("=2")]
    [InlineData("Orc=1, orc=2")]
    public void MalformedPriorities_AreExplained(string text)
    {
        var vm = Create();
        vm.TargetPriorities = text;

        Assert.False(vm.Save());

        Assert.Contains("Target priorities", vm.Errors, StringComparison.Ordinal);
    }

    [Fact]
    public void PickingAWindow_FillsInItsProcessName()
    {
        _windows.Candidates.Add(new WindowCandidate(10, "lineage", "Lineage Classic", "LineageWnd"));
        _windows.Candidates.Add(new WindowCandidate(20, "notepad", "notes.txt - Notepad", "Notepad"));
        var vm = Create();

        Assert.Equal(2, vm.Windows.Count);
        vm.SelectedWindow = vm.Windows[0];

        Assert.Equal("lineage", vm.GameProcessNames);
    }

    [Fact]
    public void RefreshingWindows_KeepsTheSelectedProcessWhenStillRunning()
    {
        _windows.Candidates.Add(new WindowCandidate(10, "lineage", "Lineage Classic", "LineageWnd"));
        var vm = Create();
        vm.SelectedWindow = vm.Windows[0];

        _windows.Candidates.Add(new WindowCandidate(30, "calc", "Calculator", "Calc"));
        vm.RefreshWindowsCommand.Execute(null);

        Assert.Equal(2, vm.Windows.Count);
        Assert.Equal("lineage", vm.SelectedWindow?.ProcessName);

        _windows.Candidates.Clear();
        vm.RefreshWindowsCommand.Execute(null);
        Assert.Null(vm.SelectedWindow);
        Assert.Equal("lineage", vm.GameProcessNames); // The text field is not cleared.
    }

    [Fact]
    public void ResetToDefaults_LoadsTheDefaults_AndSavingRemovesTheOverrides()
    {
        var vm = Create();
        vm.AttackRange = "4";
        vm.SelectedTheme = AppTheme.Dark;
        Assert.True(vm.Save());

        var reopened = Create();
        Assert.Equal("4", reopened.AttackRange);
        reopened.ResetToDefaultsCommand.Execute(null);

        Assert.Equal("1", reopened.AttackRange);
        Assert.Equal(AppTheme.System, reopened.SelectedTheme);
        Assert.Contains("Defaults loaded", reopened.StatusMessage, StringComparison.Ordinal);
        Assert.True(reopened.Save());
        Assert.Empty(_folder.UserValues()); // Everything is back to the defaults: nothing is stored.
    }

    [Fact]
    public void UnreadableSettingsFile_DisablesSave_AndExplainsWhy()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_folder.UserFile)!);
        File.WriteAllText(_folder.UserFile, "{ broken");

        var vm = Create();

        Assert.False(vm.SaveCommand.CanExecute(null));
        Assert.False(vm.Save());
        Assert.Contains("could not be read", vm.Errors, StringComparison.Ordinal);
    }

    [Fact]
    public void ListParsing_AcceptsCommasSemicolonsAndLines()
    {
        var list = SettingsViewModel.ToList("a, b;c\r\nd,, ,A");

        Assert.Equal(["a", "b", "c", "d"], list.OrderBy(p => p.Key).Select(p => p.Value));
    }
}
