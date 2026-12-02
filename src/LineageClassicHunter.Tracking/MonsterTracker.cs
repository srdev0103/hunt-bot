using LineageClassicHunter.Abstractions.Detection;
using LineageClassicHunter.Abstractions.GameState;
using LineageClassicHunter.Abstractions.Tracking;
using LineageClassicHunter.Infrastructure.Hosting;
using LineageClassicHunter.Tracking.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.Tracking;

/// <summary>
/// Default <see cref="IMonsterTracker"/>.
/// </summary>
/// <remarks>
/// <para><b>Game-state monsters</b> (memory) carry stable IDs: each ID maps to exactly one track. The game state is
/// authoritative, so a monster that disappears from it is removed immediately.</para>
/// <para><b>Visual detections</b> carry no identity: each new detection frame is associated with tracks greedily by
/// world distance (closest pairs first, within <see cref="TrackingSettings.GateDistance"/>; ties broken by track ID and
/// detection order, so the result is deterministic). A detection that matches a game-state track only confirms it;
/// one that matches a visual-only track moves it; unmatched detections start new visual-only tracks, which are
/// dropped after <see cref="TrackingSettings.MaxMissedFrames"/> unconfirmed frames.</para>
/// </remarks>
internal sealed partial class MonsterTracker : IMonsterTracker, IDisposable
{
    private readonly IGameStateProvider _gameState;
    private readonly IMonsterDetector _detector;
    private readonly TrackingSettings _settings;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<MonsterTracker> _logger;
    private readonly Lock _sync = new();
    private readonly SortedDictionary<long, Track> _tracks = new();
    private TrackingSnapshot _current = TrackingSnapshot.Initial;
    private long _nextTrackId = 1;
    private long _lastStateSequence = -1;
    private long _lastFrameNumber = -1;
    private readonly OperationRecorder _updates;
    private bool _subscribed;

    public MonsterTracker(
        IGameStateProvider gameState,
        IMonsterDetector detector,
        IOptions<TrackingSettings> settings,
        TimeProvider timeProvider,
        ILogger<MonsterTracker> logger)
    {
        ArgumentNullException.ThrowIfNull(gameState);
        ArgumentNullException.ThrowIfNull(detector);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _gameState = gameState;
        _detector = detector;
        _settings = settings.Value;
        _timeProvider = timeProvider;
        _logger = logger;
        _updates = new OperationRecorder(timeProvider);
    }

    /// <summary>Update timings (Module 10 performance monitoring).</summary>
    internal OperationMetrics UpdateMetrics => _updates.Snapshot();

    public TrackingSnapshot Current
    {
        get
        {
            lock (_sync)
            {
                return _current;
            }
        }
    }

    public event EventHandler<TrackingChangedEventArgs>? Changed;

    /// <summary>Starts updating automatically whenever the game state or detections change.</summary>
    public void Start()
    {
        lock (_sync)
        {
            if (_subscribed)
            {
                return;
            }

            _gameState.Changed += OnInputChanged;
            _detector.Changed += OnInputChanged;
            _subscribed = true;
        }

        Update();
    }

    public void Stop()
    {
        lock (_sync)
        {
            if (!_subscribed)
            {
                return;
            }

            _gameState.Changed -= OnInputChanged;
            _detector.Changed -= OnInputChanged;
            _subscribed = false;
        }
    }

    public void Dispose() => Stop();

    public TrackingSnapshot Update()
    {
        var started = _updates.Start();
        try
        {
            return UpdateCore();
        }
        finally
        {
            _updates.Record(started);
        }
    }

    private TrackingSnapshot UpdateCore()
    {
        TrackingSnapshot previous;
        TrackingSnapshot next;
        lock (_sync)
        {
            previous = _current;
            var now = _timeProvider.GetUtcNow();
            IncorporateGameState(_gameState.Current, now);
            IncorporateDetections(_detector.Current, now);
            AgeVisualTracks(now);

            var monsters = _tracks.Values.Select(t => t.ToModel()).ToArray();
            if (monsters.SequenceEqual(previous.Monsters))
            {
                return previous;
            }

            next = new TrackingSnapshot(previous.Sequence + 1, now, monsters);
            _current = next;
        }

        Publish(previous, next);
        return next;
    }

    private void OnInputChanged(object? sender, EventArgs e)
    {
        try
        {
            Update();
        }
        catch (Exception ex)
        {
            LogUpdateFailed(ex);
        }
    }

    private void IncorporateGameState(GameState state, DateTimeOffset now)
    {
        if (state.Sequence == _lastStateSequence)
        {
            return;
        }

        _lastStateSequence = state.Sequence;
        var present = new HashSet<long>();

        if (state.Status != GameStateStatus.Unavailable)
        {
            foreach (var monster in state.Monsters)
            {
                present.Add(monster.Id);
                var track = _tracks.Values.FirstOrDefault(t => t.SourceId == monster.Id) ?? Create(now, monster.Id);
                track.Move(monster.Position, state.Timestamp, _settings.VelocitySmoothing);
                track.Name = monster.Name ?? track.Name;
                track.HpRatio = monster.HpRatio;
                track.IsAlive = monster.IsAlive;
                track.Sources = (track.Sources & TrackSources.Visual) | TrackSources.GameState;
                track.Confidence = 1.0;
                track.LastSeen = now;
                track.MissedUpdates = 0;
            }
        }

        // The game state is authoritative: monsters it no longer lists are gone (killed, despawned, out of range).
        foreach (var gone in _tracks.Values.Where(t => t.SourceId is { } id && !present.Contains(id)).ToArray())
        {
            _tracks.Remove(gone.TrackId);
        }
    }

    private void IncorporateDetections(DetectionSnapshot detection, DateTimeOffset now)
    {
        if (detection.Status != DetectionStatus.Ok || detection.FrameNumber == _lastFrameNumber)
        {
            return;
        }

        _lastFrameNumber = detection.FrameNumber;
        var detections = detection.Detections.Where(d => d.EstimatedPosition is not null).ToArray();

        foreach (var track in _tracks.Values)
        {
            track.Sources &= ~TrackSources.Visual; // Visual confirmation is per frame.
        }

        // Candidate pairs within the gate, closest first.
        var pairs = new List<(double Distance, Track Track, int Index)>();
        foreach (var track in _tracks.Values)
        {
            for (var i = 0; i < detections.Length; i++)
            {
                if (_settings.RequireLabelMatch && track.Name is not null
                    && !string.Equals(track.Name, detections[i].Label, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (track.Position.DistanceTo(detections[i].EstimatedPosition!.Value) is { } distance && distance <= _settings.GateDistance)
                {
                    pairs.Add((distance, track, i));
                }
            }
        }

        var matchedTracks = new HashSet<long>();
        var matchedDetections = new HashSet<int>();
        foreach (var (_, track, index) in pairs.OrderBy(p => p.Distance).ThenBy(p => p.Track.TrackId).ThenBy(p => p.Index))
        {
            if (matchedTracks.Contains(track.TrackId) || matchedDetections.Contains(index))
            {
                continue;
            }

            matchedTracks.Add(track.TrackId);
            matchedDetections.Add(index);
            Confirm(track, detections[index], detection.Timestamp, now);
        }

        if (_settings.IncludeVisualOnlyTracks)
        {
            for (var i = 0; i < detections.Length; i++)
            {
                if (!matchedDetections.Contains(i))
                {
                    var track = Create(now, sourceId: null);
                    track.Name = detections[i].Label;
                    Confirm(track, detections[i], detection.Timestamp, now);
                }
            }
        }

        // Age visual-only tracks that this frame did not confirm.
        foreach (var track in _tracks.Values.Where(t => t.SourceId is null && (t.Sources & TrackSources.Visual) == 0).ToArray())
        {
            track.MissedUpdates++;
            if (track.MissedUpdates > _settings.MaxMissedFrames)
            {
                _tracks.Remove(track.TrackId);
            }
        }
    }

    /// <summary>Drops visual-only tracks not confirmed for <see cref="TrackingSettings.MaxVisualTrackAgeSeconds"/>, frames or not.</summary>
    private void AgeVisualTracks(DateTimeOffset now)
    {
        foreach (var stale in _tracks.Values.Where(t => t.SourceId is null && (now - t.LastSeen).TotalSeconds > _settings.MaxVisualTrackAgeSeconds).ToArray())
        {
            _tracks.Remove(stale.TrackId);
        }
    }

    private void Confirm(Track track, MonsterDetection detection, DateTimeOffset frameTime, DateTimeOffset now)
    {
        track.Sources |= TrackSources.Visual;
        if (track.SourceId is null)
        {
            // Visual-only: the detection is the only position source.
            track.Move(detection.EstimatedPosition!.Value, frameTime, _settings.VelocitySmoothing);
            track.Confidence = detection.Confidence;
            track.LastSeen = now;
            track.MissedUpdates = 0;
        }
    }

    private Track Create(DateTimeOffset now, long? sourceId)
    {
        var track = new Track(_nextTrackId++, sourceId, now);
        _tracks.Add(track.TrackId, track);
        return track;
    }

    private void Publish(TrackingSnapshot previous, TrackingSnapshot next)
    {
        if (previous.Monsters.Count != next.Monsters.Count)
        {
            LogTrackCountChanged(next.Monsters.Count);
        }

        var handlers = Changed;
        if (handlers is null)
        {
            return;
        }

        var args = new TrackingChangedEventArgs(previous, next);
        foreach (var handler in handlers.GetInvocationList().Cast<EventHandler<TrackingChangedEventArgs>>())
        {
            try
            {
                handler(this, args);
            }
            catch (Exception ex)
            {
                LogSubscriberFailed(ex);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Tracking {Count} monster(s)")]
    private partial void LogTrackCountChanged(int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Monster tracking update failed")]
    private partial void LogUpdateFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "A tracking subscriber threw an exception")]
    private partial void LogSubscriberFailed(Exception exception);

    /// <summary>Mutable per-track state, owned by the tracker under its lock.</summary>
    private sealed class Track(long trackId, long? sourceId, DateTimeOffset firstSeen)
    {
        private DateTimeOffset? _positionTime;

        public long TrackId { get; } = trackId;

        public long? SourceId { get; } = sourceId;

        public DateTimeOffset FirstSeen { get; } = firstSeen;

        public string? Name { get; set; }

        public WorldPosition Position { get; private set; }

        public WorldVelocity Velocity { get; private set; } = WorldVelocity.Zero;

        public double? HpRatio { get; set; }

        public bool IsAlive { get; set; } = true;

        public TrackSources Sources { get; set; }

        public DateTimeOffset LastSeen { get; set; } = firstSeen;

        public int MissedUpdates { get; set; }

        public double Confidence { get; set; }

        public void Move(WorldPosition position, DateTimeOffset at, double smoothing)
        {
            if (_positionTime is { } previousTime && at > previousTime && Position.DistanceTo(position) is not null)
            {
                var seconds = (at - previousTime).TotalSeconds;
                var raw = new WorldVelocity((position.X - Position.X) / seconds, (position.Y - Position.Y) / seconds);
                Velocity = new WorldVelocity(
                    Math.Round((smoothing * raw.X) + ((1 - smoothing) * Velocity.X), 6),
                    Math.Round((smoothing * raw.Y) + ((1 - smoothing) * Velocity.Y), 6));
            }

            if (_positionTime is null || at >= _positionTime)
            {
                Position = position;
                _positionTime = at;
            }
        }

        public TrackedMonster ToModel() =>
            new(TrackId, SourceId, Name, Position, Velocity, HpRatio, IsAlive, Sources, FirstSeen, LastSeen, MissedUpdates, Confidence);
    }
}
