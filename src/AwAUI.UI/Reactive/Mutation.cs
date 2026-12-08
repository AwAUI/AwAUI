using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Threading;

namespace AwAUI.UI;

/// <summary>变更操作（<see cref="Mutation{TInput, TResult, TContext}"/>）的生命周期状态。</summary>
public enum MutationStatus : byte
{
    Idle = 0,
    Pending = 1,
    Success = 2,
    Error = 3,
}

/// <summary>变更操作的不可变响应式快照。</summary>
public readonly struct MutationSnapshot<TResult> : IEquatable<MutationSnapshot<TResult>>
{
    public MutationSnapshot(
        MutationStatus status,
        TResult? data = default,
        bool hasData = false,
        Exception? error = null)
    {
        Status = status;
        Data = data;
        HasData = hasData || status == MutationStatus.Success;
        Error = error;
    }

    public MutationStatus Status { get; }
    public TResult? Data { get; }
    public bool HasData { get; }
    public Exception? Error { get; }

    public bool IsIdle => Status == MutationStatus.Idle;
    public bool IsPending => Status == MutationStatus.Pending;
    public bool IsSuccess => Status == MutationStatus.Success;
    public bool IsError => Status == MutationStatus.Error;

    public bool Equals(MutationSnapshot<TResult> other) =>
        Status == other.Status
        && HasData == other.HasData
        && EqualityComparer<TResult?>.Default.Equals(Data, other.Data)
        && ReferenceEquals(Error, other.Error);

    public override bool Equals(object? obj) => obj is MutationSnapshot<TResult> o && Equals(o);
    public override int GetHashCode() => HashCode.Combine((int)Status, HasData, Data, Error);
    public static bool operator ==(MutationSnapshot<TResult> left, MutationSnapshot<TResult> right) => left.Equals(right);
    public static bool operator !=(MutationSnapshot<TResult> left, MutationSnapshot<TResult> right) => !left.Equals(right);
}

/// <summary>
/// 变更与乐观更新配置项。
/// <para>
/// 乐观更新标准执行顺序：先取消 <see cref="CancelQueryKeys"/> 中的在途查询（防止后台重取覆盖乐观值）→
/// 执行 <see cref="OnMutate"/>（保存快照并经 <see cref="QueryClient.SetQueryData{T}(QueryKey, T)"/> 写入乐观值）→
/// 执行变更函数 → 成功调 <see cref="OnSuccess"/> / 失败调 <see cref="OnError"/>（用快照回滚）→
/// 最终调 <see cref="OnSettled"/> 并按 <see cref="InvalidateQueryKeys"/> 使相关查询失效重取。
/// </para>
/// </summary>
public sealed class MutationOptions<TInput, TResult, TContext>
{
    /// <summary>关联的 <see cref="QueryClient"/>（用于自动执行 <see cref="CancelQueryKeys"/> 与 <see cref="InvalidateQueryKeys"/>）。</summary>
    public QueryClient? QueryClient { get; init; }

    /// <summary>
    /// 在 <see cref="OnMutate"/> 执行前自动取消这些键（前缀匹配）上的在途查询，防止旧的后台重取结果覆盖乐观写入。
    /// </summary>
    public IReadOnlyList<QueryKey>? CancelQueryKeys { get; init; }

    /// <summary>变更落定（无论成功或失败）后自动使这些键（前缀匹配）失效并触发活跃观察者后台重取。</summary>
    public IReadOnlyList<QueryKey>? InvalidateQueryKeys { get; init; }

    /// <summary>变更请求发起前回调：通常在此拍摄缓存快照并写入乐观数据，返回快照作为上下文供失败回滚使用。</summary>
    public Func<TInput, CancellationToken, Task<TContext>>? OnMutate { get; init; }

    /// <summary>变更成功回调。</summary>
    public Func<TResult, TInput, TContext, Task>? OnSuccess { get; init; }

    /// <summary>变更失败回调（典型用法：根据 <c>context</c> 快照回滚乐观更新）。</summary>
    public Func<Exception, TInput, TContext, Task>? OnError { get; init; }

    /// <summary>变更落定回调（成功与失败均会调用）。</summary>
    public Func<TResult?, Exception?, TInput, TContext, Task>? OnSettled { get; init; }
}

/// <summary>
/// 封装写操作与乐观更新生命周期的响应式变更原语。
/// </summary>
public class Mutation<TInput, TResult, TContext> : IDisposable
{
    readonly Func<TInput, CancellationToken, Task<TResult>> _mutationFn;
    readonly MutationOptions<TInput, TResult, TContext>? _options;
    readonly IDispatcher? _dispatcher;
    readonly State<MutationSnapshot<TResult>> _state;
    readonly object _gate = new();
    CancellationTokenSource? _cts;
    int _generation;
    bool _disposed;

    public Mutation(
        Func<TInput, CancellationToken, Task<TResult>> mutationFn,
        MutationOptions<TInput, TResult, TContext>? options = null,
        IDispatcher? dispatcher = null)
    {
        _mutationFn = mutationFn ?? throw new ArgumentNullException(nameof(mutationFn));
        _options = options;
        _dispatcher = dispatcher ?? (options?.QueryClient is { } qc
            ? qc.Dispatcher
            : Reactive.CurrentThreadDispatcher ?? Reactive.DefaultDispatcher);
        _state = new State<MutationSnapshot<TResult>>(
            new MutationSnapshot<TResult>(MutationStatus.Idle),
            _dispatcher,
            pinDispatcher: true);
    }

    public State<MutationSnapshot<TResult>> State => _state;
    public MutationSnapshot<TResult> Snapshot => _state.Value;
    public MutationStatus Status => _state.Value.Status;
    public TResult? Data => _state.Value.Data;
    public bool HasData => _state.Value.HasData;
    public Exception? Error => _state.Value.Error;
    public bool IsIdle => _state.Value.IsIdle;
    public bool IsPending => _state.Value.IsPending;
    public bool IsSuccess => _state.Value.IsSuccess;
    public bool IsError => _state.Value.IsError;

    /// <summary>触发变更（即发即忘，异常自动写入响应式错误状态而不产生未观察任务异常）。</summary>
    public void Mutate(TInput input)
    {
        _ = MutateSafeAsync(input);
    }

    async Task MutateSafeAsync(TInput input)
    {
        try
        {
            await MutateAsync(input, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 已写入 Error 状态并通知 OnError / OnSettled
        }
    }

    /// <summary>异步执行变更，返回结果或在失败时抛出异常（同时更新响应式生命周期状态与乐观回滚回调）。</summary>
    public async Task<TResult> MutateAsync(TInput input, CancellationToken cancellationToken = default)
    {
        int generation;
        CancellationTokenSource cts;
        lock (_gate)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(Mutation<TInput, TResult, TContext>));
            generation = ++_generation;
            cts = cancellationToken.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
                : new CancellationTokenSource();
            _cts = cts;
        }

        ApplySnapshot(generation, new MutationSnapshot<TResult>(MutationStatus.Pending));

        var client = _options?.QueryClient;
        if (client is not null && _options?.CancelQueryKeys is { Count: > 0 } cancelKeys)
        {
            for (int i = 0; i < cancelKeys.Count; i++)
                client.CancelQueries(cancelKeys[i]);
        }

        TContext context = default!;
        bool hasContext = false;
        try
        {
            if (_options?.OnMutate is { } onMutate)
            {
                context = await onMutate(input, cts.Token).ConfigureAwait(false);
                hasContext = true;
            }

            var task = _mutationFn(input, cts.Token)
                ?? throw new InvalidOperationException("Mutation 函数返回了 null。");
            var result = await task.ConfigureAwait(false);

            ApplySnapshot(generation, new MutationSnapshot<TResult>(MutationStatus.Success, result, hasData: true));

            if (_options?.OnSuccess is { } onSuccess)
                await onSuccess(result, input, context).ConfigureAwait(false);

            if (_options?.OnSettled is { } onSettled)
                await onSettled(result, null, input, context).ConfigureAwait(false);

            await InvalidateAfterSettleAsync(client).ConfigureAwait(false);
            return result;
        }
        catch (Exception ex)
        {
            ApplySnapshot(generation, new MutationSnapshot<TResult>(MutationStatus.Error, error: ex));

            if (hasContext || _options?.OnMutate is null)
            {
                if (_options?.OnError is { } onError)
                    await onError(ex, input, context).ConfigureAwait(false);

                if (_options?.OnSettled is { } onSettled)
                    await onSettled(default, ex, input, context).ConfigureAwait(false);
            }

            await InvalidateAfterSettleAsync(client).ConfigureAwait(false);
            throw;
        }
        finally
        {
            lock (_gate)
            {
                if (generation == _generation && ReferenceEquals(_cts, cts))
                    _cts = null;
            }
            cts.Dispose();
        }
    }

    /// <summary>重置为 <see cref="MutationStatus.Idle"/> 状态。</summary>
    public void Reset()
    {
        int generation;
        lock (_gate)
        {
            if (_disposed) return;
            generation = ++_generation;
        }
        ApplySnapshot(generation, new MutationSnapshot<TResult>(MutationStatus.Idle));
    }

    public void Dispose()
    {
        CancellationTokenSource? cts;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _generation++;
            cts = _cts;
            _cts = null;
        }
        if (cts is not null)
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
        }
    }

    async Task InvalidateAfterSettleAsync(QueryClient? client)
    {
        if (client is null || _options?.InvalidateQueryKeys is not { Count: > 0 } keys) return;
        for (int i = 0; i < keys.Count; i++)
            await client.InvalidateQueries(keys[i]).ConfigureAwait(false);
    }

    void ApplySnapshot(int generation, MutationSnapshot<TResult> snapshot)
    {
        void Write()
        {
            lock (_gate)
            {
                if (_disposed || generation != _generation) return;
            }
            Reactive.Untrack(() =>
            {
                _state.Value = snapshot;
                return 0;
            });
        }

        if (_dispatcher is { } d && !d.CheckAccess()) d.Post(Write);
        else Write();
    }
}

/// <summary>无需回滚上下文时的简化变更原语。</summary>
public sealed class Mutation<TInput, TResult> : Mutation<TInput, TResult, object?>
{
    public Mutation(
        Func<TInput, CancellationToken, Task<TResult>> mutationFn,
        MutationOptions<TInput, TResult, object?>? options = null,
        IDispatcher? dispatcher = null)
        : base(mutationFn, options, dispatcher)
    {
    }
}
