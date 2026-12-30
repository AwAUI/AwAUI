using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using AwAUI.Platform;

namespace AwAUI.MacOS;

/// <summary>
/// Objective-C <c>Block_descriptor_1</c> 的精确内存布局（64 位下为 16 字节）。
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct MacNotificationBlockDescriptor
{
    public UIntPtr Reserved;
    public UIntPtr Size;
}

/// <summary>
/// 无捕获变量的 Objective-C 全局块（<c>_NSConcreteGlobalBlock</c> / <c>BLOCK_IS_GLOBAL</c>）精确内存布局。
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct MacNotificationGlobalBlock
{
    public const int BlockIsGlobal = 1 << 28;

    public IntPtr Isa;
    public int Flags;
    public int Reserved;
    public IntPtr Invoke;
    public IntPtr Descriptor;
}

/// <summary>
/// 常驻非托管内存的 macOS 通知权限异步回调全局块（<c>GetPermissionAsync</c> / <c>RequestPermissionAsync</c>）。
/// <para>
/// <c>UNUserNotificationCenter</c> 的权限查询与授权回调在后台 XPC 队列
/// （<c>com.apple.usernotifications.UNUserNotificationServiceConnection</c>）上异步执行。
/// libclosure 对 <c>BLOCK_IS_GLOBAL</c> 的 <c>_Block_copy</c> / <c>objc_retain</c> / <c>objc_release</c>
/// 均为 no-op，不会将块拷贝到堆上；因此块本身必须驻留在跨方法返回持续有效的永久非托管存储中，
/// 既不能使用栈上局部变量，也不能在后台回调返回前与其他线程竞态释放。
/// </para>
/// </summary>
internal sealed unsafe class MacNotificationPermissionBlocks : IDisposable
{
    public IntPtr Descriptor { get; private set; }
    public IntPtr SettingsBlock { get; private set; }
    public IntPtr RequestBlock { get; private set; }
    public bool IsValid => Descriptor != IntPtr.Zero && SettingsBlock != IntPtr.Zero && RequestBlock != IntPtr.Zero;

    MacNotificationPermissionBlocks(IntPtr descriptor, IntPtr settingsBlock, IntPtr requestBlock)
    {
        Descriptor = descriptor;
        SettingsBlock = settingsBlock;
        RequestBlock = requestBlock;
    }

    public static MacNotificationPermissionBlocks? TryCreate(
        IntPtr globalBlockIsa, IntPtr settingsInvoke, IntPtr requestInvoke)
    {
        if (globalBlockIsa == IntPtr.Zero || settingsInvoke == IntPtr.Zero || requestInvoke == IntPtr.Zero)
            return null;

        MacNotificationBlockDescriptor* descriptor = null;
        MacNotificationGlobalBlock* settingsBlock = null;
        MacNotificationGlobalBlock* requestBlock = null;
        try
        {
            descriptor = (MacNotificationBlockDescriptor*)NativeMemory.Alloc((nuint)sizeof(MacNotificationBlockDescriptor));
            *descriptor = new MacNotificationBlockDescriptor
            {
                Reserved = UIntPtr.Zero,
                Size = (UIntPtr)sizeof(MacNotificationGlobalBlock),
            };

            settingsBlock = (MacNotificationGlobalBlock*)NativeMemory.Alloc((nuint)sizeof(MacNotificationGlobalBlock));
            *settingsBlock = new MacNotificationGlobalBlock
            {
                Isa = globalBlockIsa,
                Flags = MacNotificationGlobalBlock.BlockIsGlobal,
                Reserved = 0,
                Invoke = settingsInvoke,
                Descriptor = (IntPtr)descriptor,
            };

            requestBlock = (MacNotificationGlobalBlock*)NativeMemory.Alloc((nuint)sizeof(MacNotificationGlobalBlock));
            *requestBlock = new MacNotificationGlobalBlock
            {
                Isa = globalBlockIsa,
                Flags = MacNotificationGlobalBlock.BlockIsGlobal,
                Reserved = 0,
                Invoke = requestInvoke,
                Descriptor = (IntPtr)descriptor,
            };

            return new MacNotificationPermissionBlocks((IntPtr)descriptor, (IntPtr)settingsBlock, (IntPtr)requestBlock);
        }
        catch
        {
            if (requestBlock != null) NativeMemory.Free(requestBlock);
            if (settingsBlock != null) NativeMemory.Free(settingsBlock);
            if (descriptor != null) NativeMemory.Free(descriptor);
            throw;
        }
    }

    /// <summary>仅供单元测试回收临时构造的块；生产静态实例随进程常驻，永不释放。</summary>
    public void Dispose()
    {
        if (RequestBlock != IntPtr.Zero)
        {
            NativeMemory.Free((void*)RequestBlock);
            RequestBlock = IntPtr.Zero;
        }
        if (SettingsBlock != IntPtr.Zero)
        {
            NativeMemory.Free((void*)SettingsBlock);
            SettingsBlock = IntPtr.Zero;
        }
        if (Descriptor != IntPtr.Zero)
        {
            NativeMemory.Free((void*)Descriptor);
            Descriptor = IntPtr.Zero;
        }
    }
}

/// <summary>
/// macOS 通知权限异步查询/请求的 FIFO 等待队列（纯逻辑，可在非 macOS 上单测）。
/// 支持顺序与并发调用、原生侧同步重入回调以及派发失败时的安全回滚，且永不向原生回调抛出异常。
/// </summary>
internal sealed class MacNotificationPermissionQueue
{
    readonly object _gate = new();
    readonly LinkedList<TaskCompletionSource<NotificationPermission>> _pending = new();

    public int PendingCount
    {
        get
        {
            lock (_gate) return _pending.Count;
        }
    }

    public Task<NotificationPermission> Start<TState>(IntPtr blockPtr, TState state, Action<TState, IntPtr> dispatchNative)
    {
        ArgumentNullException.ThrowIfNull(dispatchNative);
        if (blockPtr == IntPtr.Zero)
            return Task.FromResult(NotificationPermission.Unsupported);

        var tcs = new TaskCompletionSource<NotificationPermission>(TaskCreationOptions.RunContinuationsAsynchronously);
        LinkedListNode<TaskCompletionSource<NotificationPermission>> node;
        lock (_gate)
            node = _pending.AddLast(tcs);

        try
        {
            dispatchNative(state, blockPtr);
        }
        catch
        {
            bool removed;
            lock (_gate)
            {
                removed = node.List == _pending;
                if (removed) _pending.Remove(node);
            }
            if (removed) tcs.TrySetResult(NotificationPermission.Unsupported);
        }
        return tcs.Task;
    }

    public bool TryCompleteNext(NotificationPermission permission)
    {
        TaskCompletionSource<NotificationPermission>? tcs;
        lock (_gate)
        {
            if (_pending.First is null) return false;
            tcs = _pending.First.Value;
            _pending.RemoveFirst();
        }
        tcs.TrySetResult(permission);
        return true;
    }

    public bool TryCompleteNext<TState>(TState state, Func<TState, NotificationPermission> resolvePermission)
    {
        ArgumentNullException.ThrowIfNull(resolvePermission);
        TaskCompletionSource<NotificationPermission>? tcs;
        lock (_gate)
        {
            if (_pending.First is null) return false;
            tcs = _pending.First.Value;
            _pending.RemoveFirst();
        }

        NotificationPermission permission;
        try
        {
            permission = resolvePermission(state);
        }
        catch
        {
            permission = NotificationPermission.Unsupported;
        }
        tcs.TrySetResult(permission);
        return true;
    }
}
