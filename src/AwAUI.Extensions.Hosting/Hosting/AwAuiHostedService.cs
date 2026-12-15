using System;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.Extensions.Hosting;

/// <summary>
/// 托管服务扩展点（design/59 §3，D99；按 D23 使用抽象类）：随 <see cref="AwAuiHost"/> 启动与停止的后台组件
/// （同步、遥测、本地服务器、文件监视等）。桌面应用中在 UI 运行之前按注册顺序启动，应用退出后按逆序停止。
/// </summary>
public abstract class AwAuiHostedService
{
    /// <summary>初始化托管服务。</summary>
    protected AwAuiHostedService()
    {
    }

    /// <summary>宿主启动时调用。长时间运行的工作请放到后台任务里（或派生 <see cref="AwAuiBackgroundService"/>），不要阻塞启动。</summary>
    /// <param name="cancellationToken">启动被放弃时取消。</param>
    public virtual Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>宿主停止时调用（逆序）。</summary>
    /// <param name="cancellationToken">超过 <see cref="AwAuiHost.ShutdownTimeout"/> 时取消，表示应立即放弃优雅停止。</param>
    public virtual Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>
/// 长时间运行的后台托管服务：<see cref="StartAsync"/> 启动 <see cref="ExecuteAsync"/> 后立即返回，
/// <see cref="StopAsync"/> 取消停止令牌并等待它结束（或停止超时）。
/// </summary>
public abstract class AwAuiBackgroundService : AwAuiHostedService, IDisposable
{
    Task? _executeTask;
    CancellationTokenSource? _stoppingCts;

    /// <summary>初始化后台服务。</summary>
    protected AwAuiBackgroundService()
    {
    }

    /// <summary>正在运行的后台任务；启动之前为 null。</summary>
    public Task? ExecuteTask => _executeTask;

    /// <summary>后台工作主体。<paramref name="stoppingToken"/> 在宿主停止时取消。</summary>
    protected abstract Task ExecuteAsync(CancellationToken stoppingToken);

    /// <inheritdoc />
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _stoppingCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _executeTask = ExecuteAsync(_stoppingCts.Token);
        // 同步完成（包括同步失败）时把结果交给宿主，异步运行时立即返回以免阻塞启动。
        return _executeTask.IsCompleted ? _executeTask : Task.CompletedTask;
    }

    /// <inheritdoc />
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_executeTask is null) return;
        try
        {
            _stoppingCts!.Cancel();
        }
        finally
        {
            await _executeTask.WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>取消并释放停止令牌源。</summary>
    public virtual void Dispose()
    {
        _stoppingCts?.Cancel();
        _stoppingCts?.Dispose();
        GC.SuppressFinalize(this);
    }
}
