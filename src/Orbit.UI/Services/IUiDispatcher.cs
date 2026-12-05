using Avalonia.Threading;

namespace Orbit.UI.Services;

public interface IUiDispatcher
{
    void Post(Action action);
    Task InvokeAsync(Action action);
}

public sealed class AvaloniaUiDispatcher : IUiDispatcher
{
    public static AvaloniaUiDispatcher Instance { get; } = new();
    public void Post(Action action) => Dispatcher.UIThread.Post(action);
    public async Task InvokeAsync(Action action) => await Dispatcher.UIThread.InvokeAsync(action);
}

internal sealed class DispatcherProgress<T>(IUiDispatcher dispatcher, Action<T> callback) : IProgress<T>
{
    public void Report(T value) => dispatcher.Post(() => callback(value));
}
