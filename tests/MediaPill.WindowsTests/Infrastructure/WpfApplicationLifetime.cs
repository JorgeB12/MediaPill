using System.Windows;
using System.Windows.Threading;

namespace MediaPill.WindowsTests.Infrastructure;

/// <summary>Single STA dispatcher shared by all WPF integration tests in this assembly.</summary>
public sealed class WpfApplicationLifetime : IDisposable
{
    private readonly Thread _staThread;
    private readonly ManualResetEventSlim _ready = new(false);

    public WpfApplicationLifetime()
    {
        _staThread = new Thread(() =>
        {
            _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            Dispatcher = Dispatcher.CurrentDispatcher;
            _ready.Set();
            Dispatcher.Run();
        })
        {
            IsBackground = true,
            Name = "MediaPill.WindowsTests.STA"
        };
        _staThread.SetApartmentState(ApartmentState.STA);
        _staThread.Start();
        _ready.Wait();
    }

    public Dispatcher Dispatcher { get; private set; } = null!;

    public void Run(Action action)
    {
        if (Dispatcher.CheckAccess())
        {
            action();
            return;
        }

        Dispatcher.Invoke(action);
    }

    public T Run<T>(Func<T> func) =>
        Dispatcher.CheckAccess() ? func() : Dispatcher.Invoke(func);

    public void Dispose()
    {
        if (!Dispatcher.HasShutdownStarted)
        {
            Dispatcher.InvokeShutdown();
        }

        _staThread.Join(TimeSpan.FromSeconds(10));
        _ready.Dispose();
    }
}