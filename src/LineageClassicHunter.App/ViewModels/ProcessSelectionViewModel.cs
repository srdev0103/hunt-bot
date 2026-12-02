using System.Collections.ObjectModel;
using System.Globalization;
using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Abstractions.WindowsIntegration;
using LineageClassicHunter.App.Threading;

namespace LineageClassicHunter.App.ViewModels;

/// <summary>One running game instance offered by the dashboard's game-instance selector.</summary>
/// <param name="Process">The candidate as reported by <see cref="IProcessMonitor"/>.</param>
/// <param name="WindowTitle">Title of the instance's main window (helps tell characters apart), if it has one.</param>
public sealed record ProcessCandidateItem(GameProcessInfo Process, string? WindowTitle)
{
    public int ProcessId => Process.ProcessId;

    /// <summary>e.g. <c>lineage · PID 4242 · started 14:02:11 · "Lineage Classic - Knight"</c>.</summary>
    public string DisplayText
    {
        get
        {
            var parts = new List<string> { Process.ProcessName, string.Create(CultureInfo.InvariantCulture, $"PID {Process.ProcessId}") };
            if (Process.StartTime is { } started)
            {
                parts.Add("started " + started.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture));
            }

            if (!string.IsNullOrWhiteSpace(WindowTitle))
            {
                parts.Add($"\"{WindowTitle}\"");
            }

            if (Process.IsInformationRestricted)
            {
                parts.Add("(restricted)");
            }

            return string.Join(" · ", parts);
        }
    }
}

/// <summary>
/// Runtime selection of the game instance when several matching game processes are running (spec 6.3 "Window Selection").
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Visible when more than one candidate exists or a selection is required.</item>
/// <item>Select calls <see cref="IProcessMonitor.SelectProcess"/>; Clear calls <see cref="IProcessMonitor.ClearSelection"/>.
/// Both are disabled while a hunt is active or paused, so the game is never switched under a running hunt.</item>
/// <item>Window titles come from <see cref="IWindowCandidateProvider"/> (matched by process ID) and are re-read when the
/// candidates change or on Refresh.</item>
/// <item>Window choice within the selected process stays automatic (the tracker picks the largest valid window).</item>
/// </list>
/// </remarks>
public sealed class ProcessSelectionViewModel : ObservableObject, IDisposable
{
    public const string SelectionRequiredHint = "Several game instances are running. Choose the one to hunt in.";
    public const string LockedWhileHuntingHint = "The game instance cannot be changed while a hunt is running or paused.";

    private readonly IProcessMonitor _processMonitor;
    private readonly IWindowCandidateProvider _windows;
    private readonly IHuntingEngine _hunting;
    private readonly IUiDispatcher _dispatcher;
    private GameProcessSnapshot _snapshot;
    private HuntingState _huntingState;
    private long _huntingSequence;
    private ProcessCandidateItem? _selectedCandidate;
    private string? _message;
    private bool _disposed;

    public ProcessSelectionViewModel(IProcessMonitor processMonitor, IWindowCandidateProvider windows, IHuntingEngine hunting, IUiDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(processMonitor);
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentNullException.ThrowIfNull(hunting);
        ArgumentNullException.ThrowIfNull(dispatcher);

        _processMonitor = processMonitor;
        _windows = windows;
        _hunting = hunting;
        _dispatcher = dispatcher;
        _snapshot = processMonitor.Current;
        _huntingState = hunting.Current.State;
        _huntingSequence = hunting.Current.Sequence;

        SelectCommand = new RelayCommand(Select, () => CanChange && _selectedCandidate is not null && _selectedCandidate.ProcessId != _snapshot.Process?.ProcessId);
        ClearCommand = new RelayCommand(Clear, () => CanChange && _snapshot.Status == GameProcessStatus.Running && _snapshot.Candidates.Count > 1);
        RefreshCommand = new RelayCommand(() => Rebuild(force: true));

        // Subscribe, then re-read, so a change between the first read and the subscription is not lost.
        _processMonitor.Changed += OnProcessChanged;
        _hunting.Changed += OnHuntingChanged;
        _snapshot = processMonitor.Current;
        _huntingState = hunting.Current.State;
        _huntingSequence = hunting.Current.Sequence;
        Rebuild(force: true);
    }

    /// <summary>Running game instances, oldest first.</summary>
    public ObservableCollection<ProcessCandidateItem> Candidates { get; } = [];

    public ProcessCandidateItem? SelectedCandidate
    {
        get => _selectedCandidate;
        set
        {
            if (SetProperty(ref _selectedCandidate, value))
            {
                SelectCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>True when the selector should be shown.</summary>
    public bool IsVisible => _snapshot.Candidates.Count > 1 || _snapshot.Status == GameProcessStatus.SelectionRequired;

    /// <summary>Guidance for the user; <c>null</c> when there is nothing to say.</summary>
    public string? Hint => !IsVisible ? null
        : IsHuntInProgress ? LockedWhileHuntingHint
        : _snapshot.Status == GameProcessStatus.SelectionRequired ? SelectionRequiredHint
        : null;

    /// <summary>Result of the last Select/Clear.</summary>
    public string? Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    public RelayCommand SelectCommand { get; }

    public RelayCommand ClearCommand { get; }

    public RelayCommand RefreshCommand { get; }

    private bool IsHuntInProgress => _huntingState is HuntingState.Searching or HuntingState.Targeting or HuntingState.Attacking
        or HuntingState.Recovery or HuntingState.Paused;

    private bool CanChange => !IsHuntInProgress;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _processMonitor.Changed -= OnProcessChanged;
        _hunting.Changed -= OnHuntingChanged;
    }

    private void Select()
    {
        if (_selectedCandidate is not { } candidate || !CanChange)
        {
            return;
        }

        Message = _processMonitor.SelectProcess(candidate.ProcessId)
            ? string.Create(CultureInfo.InvariantCulture, $"Selected {candidate.Process.ProcessName} (PID {candidate.ProcessId}).")
            : string.Create(CultureInfo.InvariantCulture, $"PID {candidate.ProcessId} is no longer running; choose another instance.");
        ApplySnapshot(_processMonitor.Current);
    }

    private void Clear()
    {
        if (!CanChange)
        {
            return;
        }

        _processMonitor.ClearSelection();
        Message = "Selection cleared.";
        ApplySnapshot(_processMonitor.Current);
    }

    private void OnProcessChanged(object? sender, GameProcessChangedEventArgs e) =>
        _dispatcher.Post(() => ApplySnapshot(e.Current));

    private void OnHuntingChanged(object? sender, HuntingChangedEventArgs e) =>
        _dispatcher.Post(() =>
        {
            // Events can arrive out of order (published after the engine's lock): ignore one older than the last seen.
            if (e.Current.Sequence <= _huntingSequence)
            {
                return;
            }

            _huntingSequence = e.Current.Sequence;
            if (_huntingState == e.Current.State)
            {
                return;
            }

            _huntingState = e.Current.State;
            OnPropertyChanged(nameof(Hint));
            SelectCommand.RaiseCanExecuteChanged();
            ClearCommand.RaiseCanExecuteChanged();
        });

    private void ApplySnapshot(GameProcessSnapshot snapshot)
    {
        if (_disposed)
        {
            return;
        }

        _snapshot = snapshot;
        Rebuild(force: false);
    }

    /// <summary>Rebuilds the list when the candidate set changed (or when forced), keeping the user's choice where possible.</summary>
    private void Rebuild(bool force)
    {
        var candidates = _snapshot.Candidates;
        var unchanged = Candidates.Select(c => c.Process).SequenceEqual(candidates);
        if (force || !unchanged)
        {
            var titles = ReadWindowTitles();
            var keep = _selectedCandidate?.ProcessId;
            Candidates.Clear();
            foreach (var process in candidates)
            {
                Candidates.Add(new ProcessCandidateItem(process, titles.GetValueOrDefault(process.ProcessId)));
            }

            var preferred = keep ?? _snapshot.Process?.ProcessId;
            _selectedCandidate = Candidates.FirstOrDefault(c => c.ProcessId == preferred)
                ?? Candidates.FirstOrDefault(c => c.ProcessId == _snapshot.Process?.ProcessId)
                ?? Candidates.FirstOrDefault();
            OnPropertyChanged(nameof(SelectedCandidate));
        }

        OnPropertyChanged(nameof(IsVisible));
        OnPropertyChanged(nameof(Hint));
        SelectCommand.RaiseCanExecuteChanged();
        ClearCommand.RaiseCanExecuteChanged();
    }

    private Dictionary<int, string> ReadWindowTitles()
    {
        if (_snapshot.Candidates.Count == 0)
        {
            return [];
        }

        try
        {
            return _windows.GetCandidates()
                .Where(w => !string.IsNullOrWhiteSpace(w.Title))
                .GroupBy(w => w.ProcessId)
                .ToDictionary(g => g.Key, g => g.First().Title);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return []; // Titles are a convenience; the selector still works without them.
        }
    }
}
