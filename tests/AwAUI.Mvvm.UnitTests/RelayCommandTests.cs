using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace AwAUI.Mvvm.UnitTests;

public sealed class RelayCommandTests
{
    [Fact]
    public void RelayCommand_ExecutesAndRespectsCanExecute()
    {
        bool canRun = false;
        int executed = 0;
        var cmd = new RelayCommand(() => executed++, () => canRun);

        Assert.False(cmd.CanExecute(null));

        int changedCount = 0;
        cmd.CanExecuteChanged += (_, _) => changedCount++;

        canRun = true;
        cmd.NotifyCanExecuteChanged();

        Assert.Equal(1, changedCount);
        Assert.True(cmd.CanExecute(null));

        cmd.Execute(null);
        Assert.Equal(1, executed);
    }

    [Fact]
    public void RelayCommandGeneric_ValidatesAndPassesTypedParameter()
    {
        string? received = null;
        var cmd = new RelayCommand<string>(s => received = s, s => !string.IsNullOrEmpty(s));

        Assert.False(cmd.CanExecute(null));
        Assert.False(cmd.CanExecute(123));
        Assert.True(cmd.CanExecute("save"));

        cmd.Execute("save");
        Assert.Equal("save", received);

        Assert.Throws<ArgumentException>(() => cmd.Execute(42));
    }

    [Fact]
    public async Task AsyncRelayCommand_TracksIsRunningAndPreventsConcurrentExecution()
    {
        var tcs = new TaskCompletionSource<bool>();
        var cmd = new AsyncRelayCommand(() => tcs.Task);
        var changedProps = new List<string?>();
        cmd.PropertyChanged += (_, e) => changedProps.Add(e.PropertyName);

        int canExecuteChanged = 0;
        cmd.CanExecuteChanged += (_, _) => canExecuteChanged++;

        Assert.True(cmd.CanExecute(null));
        Assert.False(cmd.IsRunning);

        var runTask = cmd.ExecuteAsync(null);

        Assert.True(cmd.IsRunning);
        Assert.False(cmd.CanExecute(null));
        Assert.Equal(1, canExecuteChanged);
        Assert.Contains(nameof(AsyncRelayCommand.IsRunning), changedProps);

        tcs.SetResult(true);
        await runTask;

        Assert.False(cmd.IsRunning);
        Assert.True(cmd.CanExecute(null));
        Assert.Equal(2, canExecuteChanged);
    }

    [Fact]
    public async Task AsyncRelayCommand_CancelableSupportsCancel()
    {
        var started = new TaskCompletionSource<bool>();
        var cmd = new AsyncRelayCommand(async ct =>
        {
            started.TrySetResult(true);
            await Task.Delay(5000, ct);
        });

        var execTask = cmd.ExecuteAsync(null);
        await started.Task;

        Assert.True(cmd.CanBeCanceled);
        cmd.Cancel();
        Assert.True(cmd.IsCancellationRequested);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execTask);
        Assert.False(cmd.IsRunning);
        Assert.False(cmd.CanBeCanceled);
    }

    [Fact]
    public async Task AsyncRelayCommandGeneric_PassesParameterAndNotifies()
    {
        int sum = 0;
        var cmd = new AsyncRelayCommand<int>(async value =>
        {
            await Task.Yield();
            sum += value;
        }, value => value > 0);

        Assert.False(cmd.CanExecute(0));
        Assert.False(cmd.CanExecute("bad"));
        Assert.True(cmd.CanExecute(5));

        await cmd.ExecuteAsync(5);
        Assert.Equal(5, sum);
    }
}
