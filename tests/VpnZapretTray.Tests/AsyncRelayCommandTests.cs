using VpnZapretTray.UI.ViewModels;
using Xunit;

namespace VpnZapretTray.Tests;

public sealed class AsyncRelayCommandTests
{
    [Fact]
    public async Task ReportsAsyncFailureAndAllowsNextExecution()
    {
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<Exception> reported = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        AsyncRelayCommand command = new(async () =>
        {
            calls++;
            await release.Task;
            throw new IOException("Lost service connection");
        }, onError: ex => reported.TrySetResult(ex));
        command.CanExecuteChanged += (_, _) =>
        {
            if (command.CanExecute(null))
            {
                finished.TrySetResult();
            }
        };

        command.Execute(null);
        Assert.False(command.CanExecute(null));
        command.Execute(null);
        Assert.Equal(1, calls);
        release.TrySetResult();
        Exception error = await reported.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.IsType<IOException>(error);
        Assert.Same(error, command.LastException);
        Assert.True(command.CanExecute(null));
    }

    [Fact]
    public void CancellationDoesNotEscapeAsyncVoidCommand()
    {
        AsyncRelayCommand command = new(() => Task.FromCanceled(new CancellationToken(canceled: true)));
        command.Execute(null);
        Assert.Null(command.LastException);
        Assert.True(command.CanExecute(null));
    }
}
