using LineageClassicHunter.Abstractions.Hunting;
using LineageClassicHunter.Abstractions.Monitoring;
using LineageClassicHunter.Monitoring.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Monitoring;

/// <summary>
/// Default <see cref="IHuntingStatisticsMonitor"/>.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>The counts (confirmed/probable kills, lost, acquired) and the active time are the Hunting Engine's own
/// (<see cref="HuntingStatistics"/>): nothing is counted twice or differently.</item>
/// <item>Derived here: paused time, abandoned targets, time to kill (from engaging a target to its kill record), healing
/// and rest presses, automatic recoveries (from activity records) and errors per cause (from the engine's transitions).</item>
/// <item>A session starts with Idle/Stopped → Searching and ends with → Stopped; ended sessions go to <see cref="History"/>.</item>
/// </list>
/// </remarks>
internal sealed partial class HuntingStatisticsMonitor : IHuntingStatisticsMonitor, IDisposable
{
    private readonly IHuntingEngine _hunting;
    private readonly IActivityLogger _activity;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<HuntingStatisticsMonitor> _logger;
    private readonly int _historyCapacity;
    private readonly Lock _sync = new();
    private readonly List<HuntingStatisticsReport> _history = [];
    private Session? _session;
    private bool _started;

    public HuntingStatisticsMonitor(
        IHuntingEngine hunting,
        IActivityLogger activity,
        IOptions<MonitoringSettings> settings,
        TimeProvider timeProvider,
        ILogger<HuntingStatisticsMonitor> logger)
    {
        ArgumentNullException.ThrowIfNull(hunting);
        ArgumentNullException.ThrowIfNull(activity);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _hunting = hunting;
        _activity = activity;
        _timeProvider = timeProvider;
        _logger = logger;
        _historyCapacity = settings.Value.SessionHistoryCapacity;
    }

    public event EventHandler? Changed;

    public HuntingStatisticsReport Current
    {
        get
        {
            var snapshot = _hunting.Current;
            lock (_sync)
            {
                return _session is null ? HuntingStatisticsReport.Empty : _session.Report(snapshot.Statistics, _timeProvider.GetUtcNow());
            }
        }
    }

    public IReadOnlyList<HuntingStatisticsReport> History
    {
        get
        {
            lock (_sync)
            {
                return [.. _history];
            }
        }
    }

    public void Start()
    {
        lock (_sync)
        {
            if (_started)
            {
                return;
            }

            _started = true;
            _hunting.Changed += OnHuntingChanged;
            _activity.Recorded += OnActivityRecorded;
        }
    }

    public void Stop()
    {
        lock (_sync)
        {
            if (!_started)
            {
                return;
            }

            _started = false;
            _hunting.Changed -= OnHuntingChanged;
            _activity.Recorded -= OnActivityRecorded;
        }
    }

    public void Dispose() => Stop();

    private void OnHuntingChanged(object? sender, HuntingChangedEventArgs e)
    {
        try
        {
            lock (_sync)
            {
                foreach (var transition in e.Transitions)
                {
                    switch (transition)
                    {
                        case { From: HuntingState.Idle or HuntingState.Stopped, To: HuntingState.Searching }:
                            _session = new Session(e.Current.Statistics.StartedAt ?? transition.At);
                            break;
                        case { To: HuntingState.Paused } when _session is not null:
                            _session.PausedSince = transition.At;
                            break;
                        case { From: HuntingState.Paused } when _session is not null:
                            _session.EndPause(transition.At);
                            break;
                        case { To: HuntingState.Error } when _session is not null:
                            _session.ErrorsByKind[e.Current.ErrorKind] = _session.ErrorsByKind.GetValueOrDefault(e.Current.ErrorKind) + 1;
                            break;
                    }

                    if (transition.To == HuntingState.Stopped && _session is not null)
                    {
                        _session.EndedAt = transition.At;
                        _history.Add(_session.Report(e.Current.Statistics, transition.At));
                        if (_history.Count > _historyCapacity)
                        {
                            _history.RemoveAt(0);
                        }
                    }
                }

                _session?.Track(e.Current.Statistics);
            }
        }
        catch (Exception ex)
        {
            LogUpdateFailed(ex);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnActivityRecorded(object? sender, ActivityRecord record)
    {
        lock (_sync)
        {
            // A record can arrive just after the session it belongs to was stopped (events run on other threads):
            // one timestamped before the end still counts, and the session's history entry is refreshed.
            if (_session is null || record.Timestamp < _session.StartedAt || (_session.EndedAt is { } ended && record.Timestamp > ended))
            {
                return;
            }

            switch (record.Kind)
            {
                case ActivityKind.TargetAcquired or ActivityKind.TargetSwitched when record.TargetTrackId is { } id:
                    _session.EngagedAt[id] = record.Timestamp;
                    break;
                case ActivityKind.ConfirmedKill or ActivityKind.ProbableKill when record.TargetTrackId is { } id:
                    if (_session.EngagedAt.Remove(id, out var engagedAt))
                    {
                        _session.TimesToKill.Add(record.Timestamp - engagedAt);
                    }

                    break;
                case ActivityKind.TargetLost or ActivityKind.TargetAbandoned:
                    if (record.Kind == ActivityKind.TargetAbandoned)
                    {
                        _session.Abandoned++;
                    }

                    if (record.TargetTrackId is { } gone)
                    {
                        _session.EngagedAt.Remove(gone);
                    }

                    break;
                case ActivityKind.HealingUsed:
                    _session.Healing++;
                    break;
                case ActivityKind.RestStarted:
                    _session.Rests++;
                    break;
                case ActivityKind.ErrorRecovered:
                    _session.Recoveries++;
                    break;
            }

            if (_session.EndedAt is { } end && _history.Count > 0 && _history[^1].StartedAt == _session.StartedAt)
            {
                _history[^1] = _session.Report(_hunting.Current.Statistics, end);
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Updating hunting statistics failed")]
    private partial void LogUpdateFailed(Exception exception);

    /// <summary>Mutable statistics of one session, owned by the monitor under its lock.</summary>
    private sealed class Session(DateTimeOffset startedAt)
    {
        private HuntingStatistics? _last;

        public DateTimeOffset StartedAt { get; } = startedAt;

        public DateTimeOffset? EndedAt { get; set; }

        public DateTimeOffset? PausedSince { get; set; }

        public TimeSpan Paused { get; private set; }

        public Dictionary<long, DateTimeOffset> EngagedAt { get; } = [];

        public List<TimeSpan> TimesToKill { get; } = [];

        public Dictionary<HuntingErrorKind, int> ErrorsByKind { get; } = [];

        public int Abandoned { get; set; }

        public int Healing { get; set; }

        public int Rests { get; set; }

        public int Recoveries { get; set; }

        public void EndPause(DateTimeOffset at)
        {
            if (PausedSince is { } since && at > since)
            {
                Paused += at - since;
            }

            PausedSince = null;
        }

        /// <summary>Remembers the engine's statistics for this session (used once the engine has moved on to a new one).</summary>
        public void Track(HuntingStatistics statistics)
        {
            if (statistics.StartedAt == StartedAt)
            {
                _last = statistics;
            }
        }

        public HuntingStatisticsReport Report(HuntingStatistics engine, DateTimeOffset now)
        {
            var statistics = engine.StartedAt == StartedAt ? engine : _last ?? HuntingStatistics.Empty;
            var end = EndedAt ?? now;
            var paused = Paused + (PausedSince is { } since && end > since ? end - since : TimeSpan.Zero);
            return new HuntingStatisticsReport(
                StartedAt,
                EndedAt,
                statistics.ActiveTimeAt(end),
                paused,
                statistics.ConfirmedKills,
                statistics.ProbableKills,
                statistics.TargetsLost,
                statistics.TargetsAcquired,
                Abandoned,
                TimesToKill.Count == 0 ? null : TimeSpan.FromTicks((long)TimesToKill.Average(t => t.Ticks)),
                Healing,
                Rests,
                new Dictionary<HuntingErrorKind, int>(ErrorsByKind),
                Recoveries);
        }
    }
}
