using LineageClassicHunter.Abstractions.Application;
using Microsoft.Extensions.Logging;

namespace LineageClassicHunter.Core.Application;

/// <summary>
/// Default <see cref="IApplicationManager"/>. Serializes lifecycle operations, validates
/// every state transition, initializes modules in order and shuts them down in reverse.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Concurrent Start/Stop calls are serialized; a duplicate start is rejected.</item>
/// <item>If a module fails during startup, already-initialized modules are rolled back and the state becomes <see cref="ApplicationState.Faulted"/>.</item>
/// <item>If startup is cancelled, already-initialized modules are rolled back and the state becomes <see cref="ApplicationState.Stopped"/>.</item>
/// <item>A module failing during shutdown is logged and does not prevent other modules from shutting down.</item>
/// <item>An exception thrown by a <see cref="StateChanged"/> subscriber is logged and does not affect the lifecycle.</item>
/// </list>
/// </remarks>
public sealed partial class ApplicationManager : IApplicationManager, IDisposable
{
    private readonly IReadOnlyList<IApplicationModule> _modules;
    private readonly ILogger<ApplicationManager> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Stack<IApplicationModule> _initializedModules = new();
    private volatile ApplicationState _state = ApplicationState.Created;
    private volatile Exception? _lastError;

    public ApplicationManager(IEnumerable<IApplicationModule> modules, ILogger<ApplicationManager> logger)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(logger);

        _modules = [.. modules.OrderBy(m => m.Order).ThenBy(m => m.Name, StringComparer.Ordinal)];
        _logger = logger;

        var duplicate = _modules.GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
        {
            throw new ArgumentException($"Duplicate application module name '{duplicate.Key}'.", nameof(modules));
        }
    }

    public ApplicationState State => _state;

    public Exception? LastError => _lastError;

    /// <summary>Modules in the order they are initialized.</summary>
    public IReadOnlyList<IApplicationModule> Modules => _modules;

    public event EventHandler<ApplicationStateChangedEventArgs>? StateChanged;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!ApplicationStateTransitions.IsValid(_state, ApplicationState.Starting))
            {
                throw new InvalidOperationException($"The application cannot be started while it is {_state}.");
            }

            LogStarting(_modules.Count);
            SetState(ApplicationState.Starting);

            try
            {
                await InitializeModulesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                LogStartupCancelled();
                SetState(ApplicationState.Stopping);
                await ShutdownInitializedModulesAsync(CancellationToken.None).ConfigureAwait(false);
                SetState(ApplicationState.Stopped);
                throw;
            }
            catch (Exception ex)
            {
                LogStartupFailed(ex);
                _lastError = ex;
                await ShutdownInitializedModulesAsync(CancellationToken.None).ConfigureAwait(false);
                SetState(ApplicationState.Faulted, ex);
                throw;
            }

            SetState(ApplicationState.Running);
            LogStarted();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_state == ApplicationState.Stopped)
            {
                return;
            }

            LogStopping();
            SetState(ApplicationState.Stopping);
            await ShutdownInitializedModulesAsync(cancellationToken).ConfigureAwait(false);
            SetState(ApplicationState.Stopped);
            LogStopped();
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    private async Task InitializeModulesAsync(CancellationToken cancellationToken)
    {
        foreach (var module in _modules)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LogModuleInitializing(module.Name, module.Order);
            await module.InitializeAsync(cancellationToken).ConfigureAwait(false);
            _initializedModules.Push(module);
            LogModuleInitialized(module.Name);
        }
    }

    private async Task ShutdownInitializedModulesAsync(CancellationToken cancellationToken)
    {
        while (_initializedModules.TryPop(out var module))
        {
            try
            {
                LogModuleShuttingDown(module.Name);
                await module.ShutdownAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Isolate failures: one module failing to shut down must not keep others alive.
                LogModuleShutdownFailed(ex, module.Name);
            }
        }
    }

    private void SetState(ApplicationState next, Exception? error = null)
    {
        var previous = _state;
        if (!ApplicationStateTransitions.IsValid(previous, next))
        {
            throw new InvalidOperationException($"Invalid application state transition {previous} -> {next}.");
        }

        _state = next;
        // Passed as strings: enum arguments are rendered quoted by Serilog.Extensions.Logging.
        LogStateChanged(previous.ToString(), next.ToString());
        RaiseStateChanged(new ApplicationStateChangedEventArgs(previous, next, error));
    }

    private void RaiseStateChanged(ApplicationStateChangedEventArgs args)
    {
        var handlers = StateChanged;
        if (handlers is null)
        {
            return;
        }

        foreach (var handler in handlers.GetInvocationList().Cast<EventHandler<ApplicationStateChangedEventArgs>>())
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Application starting with {ModuleCount} registered module(s)")]
    private partial void LogStarting(int moduleCount);

    [LoggerMessage(Level = LogLevel.Information, Message = "Application started")]
    private partial void LogStarted();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Application startup was cancelled; rolling back initialized modules")]
    private partial void LogStartupCancelled();

    [LoggerMessage(Level = LogLevel.Error, Message = "Application startup failed; rolling back initialized modules")]
    private partial void LogStartupFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Application stopping")]
    private partial void LogStopping();

    [LoggerMessage(Level = LogLevel.Information, Message = "Application stopped")]
    private partial void LogStopped();

    [LoggerMessage(Level = LogLevel.Information, Message = "Application state changed {Previous} -> {Current}")]
    private partial void LogStateChanged(string previous, string current);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Initializing module {ModuleName} (order {Order})")]
    private partial void LogModuleInitializing(string moduleName, int order);

    [LoggerMessage(Level = LogLevel.Information, Message = "Module {ModuleName} initialized")]
    private partial void LogModuleInitialized(string moduleName);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Shutting down module {ModuleName}")]
    private partial void LogModuleShuttingDown(string moduleName);

    [LoggerMessage(Level = LogLevel.Error, Message = "Module {ModuleName} failed to shut down cleanly")]
    private partial void LogModuleShutdownFailed(Exception exception, string moduleName);

    [LoggerMessage(Level = LogLevel.Error, Message = "An application state change subscriber threw an exception")]
    private partial void LogSubscriberFailed(Exception exception);
}
