using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using LineageClassicHunter.Abstractions.Application;
using LineageClassicHunter.App.Composition;
using LineageClassicHunter.App.Settings;
using LineageClassicHunter.App.Theming;
using LineageClassicHunter.App.Views;
using LineageClassicHunter.Core.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LineageClassicHunter.App;

/// <summary>
/// WPF entry point. Composes services, shows the dashboard, starts the
/// <see cref="IApplicationManager"/> and performs a graceful asynchronous shutdown.
/// </summary>
public partial class App : System.Windows.Application
{
    private ServiceProvider? _services;
    private IApplicationManager? _applicationManager;
    private ILogger<App>? _logger;
    private TimeSpan _shutdownTimeout = TimeSpan.FromSeconds(10);
    private bool _shutdownStarted;
    private bool _shutdownCompleted;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        RegisterGlobalExceptionHandlers();

        try
        {
            // appsettings.json plus the user's overrides saved by the Settings panel.
            var settingsFiles = SettingsFileLocations.ForApplication();
            var configuration = CompositionRoot.BuildConfiguration(settingsFiles);
            _services = CompositionRoot.BuildServiceProvider(
                CompositionRoot.ConfigureServices(new ServiceCollection(), configuration, settingsFiles: settingsFiles));
            _logger = _services.GetRequiredService<ILogger<App>>();

            // Apply the theme before the first window is created.
            _ = _services.GetRequiredService<IThemeService>();
            _applicationManager = _services.GetRequiredService<IApplicationManager>();
            _shutdownTimeout = _services.GetRequiredService<IOptions<ApplicationSettings>>().Value.ShutdownTimeout;
        }
        catch (Exception ex)
        {
            // Logging may not exist yet, so report directly to the user and the debugger.
            Trace.TraceError("Startup composition failed: {0}", ex);
            ShowError("The application could not start because its configuration or services are invalid.", ex);
            _services?.Dispose();
            Shutdown(1);
            return;
        }

        Log.ApplicationLaunching(_logger, Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "unknown", Environment.Is64BitProcess ? "x64" : "x86");

        var window = _services.GetRequiredService<MainWindow>();
        window.Closing += OnMainWindowClosing;
        MainWindow = window;
        window.Show();

        try
        {
            await _applicationManager.StartAsync();
        }
        catch (Exception ex)
        {
            // State is now Faulted and visible on the dashboard; the user can close the window normally.
            Log.ApplicationStartFailed(_logger, ex);
            ShowError("The application failed to start. See the activity log for details.", ex);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Fallback for exits that bypass the main window's Closing event (e.g. Windows session end).
        if (!_shutdownCompleted)
        {
            ShutdownServicesSynchronously();
        }

        base.OnExit(e);
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        if (_logger is not null)
        {
            Log.SessionEnding(_logger, e.ReasonSessionEnding.ToString());
        }

        ShutdownServicesSynchronously();
        base.OnSessionEnding(e);
    }

    private async void OnMainWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_shutdownCompleted)
        {
            return;
        }

        // Keep the window open until asynchronous shutdown finishes, then close for real.
        e.Cancel = true;
        if (_shutdownStarted)
        {
            return;
        }

        _shutdownStarted = true;
        await ShutdownServicesAsync();
        Shutdown(0);
    }

    private async Task ShutdownServicesAsync()
    {
        try
        {
            if (_applicationManager is not null)
            {
                using var timeout = new CancellationTokenSource(_shutdownTimeout);
                await _applicationManager.StopAsync(timeout.Token);
            }
        }
        catch (OperationCanceledException)
        {
            if (_logger is not null)
            {
                Log.ShutdownTimedOut(_logger, _shutdownTimeout.TotalSeconds);
            }
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                Log.ShutdownFailed(_logger, ex);
            }
        }
        finally
        {
            await DisposeServicesAsync();
        }
    }

    private void ShutdownServicesSynchronously()
    {
        if (_shutdownCompleted)
        {
            return;
        }

        try
        {
            // Run on the thread pool so module continuations never need the (blocked) UI thread.
            Task.Run(ShutdownServicesAsync).Wait(_shutdownTimeout + TimeSpan.FromSeconds(2));
        }
        catch (AggregateException ex)
        {
            Trace.TraceError("Synchronous shutdown failed: {0}", ex);
        }
    }

    private async Task DisposeServicesAsync()
    {
        if (_shutdownCompleted)
        {
            return;
        }

        _shutdownCompleted = true;
        if (_logger is not null)
        {
            Log.ApplicationExiting(_logger);
        }

        if (_services is not null)
        {
            // Disposes singletons, including the Serilog provider, which flushes log files.
            await _services.DisposeAsync();
        }
    }

    private void RegisterGlobalExceptionHandlers()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogOrTrace(e.Exception, "Unhandled UI exception");
        ShowError("An unexpected error occurred. The application will continue running.", e.Exception);
        e.Handled = true;
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        var exception = e.ExceptionObject as Exception ?? new InvalidOperationException(e.ExceptionObject?.ToString());
        LogOrTrace(exception, "Unhandled exception; process terminating: " + e.IsTerminating);
        if (e.IsTerminating)
        {
            _services?.Dispose(); // Best effort to flush logs.
        }
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        LogOrTrace(e.Exception, "Unobserved task exception");
        e.SetObserved();
    }

    private void LogOrTrace(Exception exception, string context)
    {
        if (_logger is not null && !_shutdownCompleted)
        {
            Log.UnhandledException(_logger, exception, context);
        }
        else
        {
            Trace.TraceError("{0}: {1}", context, exception);
        }
    }

    private static void ShowError(string message, Exception exception) =>
        MessageBox.Show(
            $"{message}{Environment.NewLine}{Environment.NewLine}{exception.GetType().Name}: {exception.Message}",
            "Lineage Classic Hunter",
            MessageBoxButton.OK,
            MessageBoxImage.Error);

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "Lineage Classic Hunter {Version} launching ({Architecture} process)")]
        public static partial void ApplicationLaunching(ILogger logger, string version, string architecture);

        [LoggerMessage(Level = LogLevel.Error, Message = "Application failed to start")]
        public static partial void ApplicationStartFailed(ILogger logger, Exception exception);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Graceful shutdown exceeded {TimeoutSeconds}s and was abandoned")]
        public static partial void ShutdownTimedOut(ILogger logger, double timeoutSeconds);

        [LoggerMessage(Level = LogLevel.Error, Message = "Error during application shutdown")]
        public static partial void ShutdownFailed(ILogger logger, Exception exception);

        [LoggerMessage(Level = LogLevel.Information, Message = "Windows session ending ({Reason})")]
        public static partial void SessionEnding(ILogger logger, string reason);

        [LoggerMessage(Level = LogLevel.Information, Message = "Application exiting")]
        public static partial void ApplicationExiting(ILogger logger);

        [LoggerMessage(Level = LogLevel.Critical, Message = "{Context}")]
        public static partial void UnhandledException(ILogger logger, Exception exception, string context);
    }
}
