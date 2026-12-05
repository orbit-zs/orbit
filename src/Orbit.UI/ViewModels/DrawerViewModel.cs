using Orbit.UI.Services;

namespace Orbit.UI.ViewModels;

public abstract class DrawerViewModel : ObservableObject, IDisposable
{
    private readonly CancellationTokenSource _lifetime;
    protected IDrawerHost Host { get; }
    protected IUiDispatcher Ui { get; }
    protected CancellationToken LifetimeToken { get; }
    protected bool IsDisposed { get; private set; }

    protected DrawerViewModel(IDrawerHost host, IUiDispatcher dispatcher, CancellationToken lifetime)
    {
        Host = host;
        Ui = dispatcher;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        LifetimeToken = _lifetime.Token;
    }

    protected AsyncRelayCommand CreateAsyncCommand(Func<Task> execute, Func<bool>? canExecute = null) =>
        new(async () =>
        {
            if (IsDisposed) { return; }
            await execute();
        }, () => !IsDisposed && (canExecute?.Invoke() ?? true), ex =>
        {
            if (!IsDisposed) { Host.ReportCommandError(ex); }
        });

    protected RelayCommand CreateCommand(Action execute, Func<bool>? canExecute = null) =>
        new(() =>
        {
            if (!IsDisposed && (canExecute?.Invoke() ?? true)) { execute(); }
        }, () => !IsDisposed && (canExecute?.Invoke() ?? true));

    public virtual void RefreshCommandStates() { }

    public virtual void Dispose()
    {
        if (IsDisposed) { return; }
        IsDisposed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
        GC.SuppressFinalize(this);
    }
}
