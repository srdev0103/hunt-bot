using System.Windows.Threading;

namespace LineageClassicHunter.App.Threading;

/// <summary><see cref="IUiDispatcher"/> backed by the WPF application dispatcher.</summary>
public sealed class WpfUiDispatcher : IUiDispatcher
{
    private readonly Dispatcher _dispatcher;

    public WpfUiDispatcher()
    {
        _dispatcher = System.Windows.Application.Current?.Dispatcher
            ?? throw new InvalidOperationException("WpfUiDispatcher requires a running WPF Application.");
    }

    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        if (_dispatcher.CheckAccess())
        {
            action();
        }
        else if (!_dispatcher.HasShutdownStarted)
        {
            _dispatcher.BeginInvoke(action);
        }
    }
}
