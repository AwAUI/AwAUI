using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.MacOS;
using AwAUI.Platform;

namespace AwAUI.Platform.UnitTests;

/// <summary>
/// macOS 通知权限异步回调块生命周期与等待队列的跨平台回归测试（#337）。
/// </summary>
public unsafe class MacNotificationPermissionLifetimeTests
{
    static readonly SemaphoreSlim s_callbackTestGate = new(1, 1);
    static MacNotificationPermissionQueue? s_activeSettingsQueue;
    static MacNotificationPermissionQueue? s_activeRequestQueue;

    [Fact]
    public void Global_block_and_descriptor_match_objc_block_abi_layout()
    {
        Assert.Equal(1 << 28, MacNotificationGlobalBlock.BlockIsGlobal);
        Assert.Equal(UIntPtr.Size * 2, sizeof(MacNotificationBlockDescriptor));
        Assert.Equal(IntPtr.Size * 3 + 8, sizeof(MacNotificationGlobalBlock));

        Assert.Equal(IntPtr.Zero, Marshal.OffsetOf<MacNotificationBlockDescriptor>(nameof(MacNotificationBlockDescriptor.Reserved)));
        Assert.Equal((IntPtr)UIntPtr.Size, Marshal.OffsetOf<MacNotificationBlockDescriptor>(nameof(MacNotificationBlockDescriptor.Size)));

        Assert.Equal(IntPtr.Zero, Marshal.OffsetOf<MacNotificationGlobalBlock>(nameof(MacNotificationGlobalBlock.Isa)));
        Assert.Equal((IntPtr)IntPtr.Size, Marshal.OffsetOf<MacNotificationGlobalBlock>(nameof(MacNotificationGlobalBlock.Flags)));
        Assert.Equal((IntPtr)(IntPtr.Size + 4), Marshal.OffsetOf<MacNotificationGlobalBlock>(nameof(MacNotificationGlobalBlock.Reserved)));
        Assert.Equal((IntPtr)(IntPtr.Size + 8), Marshal.OffsetOf<MacNotificationGlobalBlock>(nameof(MacNotificationGlobalBlock.Invoke)));
        Assert.Equal((IntPtr)(IntPtr.Size * 2 + 8), Marshal.OffsetOf<MacNotificationGlobalBlock>(nameof(MacNotificationGlobalBlock.Descriptor)));
    }

    [Theory]
    [InlineData(0, 1, 1, false)]
    [InlineData(1, 0, 1, false)]
    [InlineData(1, 1, 0, false)]
    [InlineData(0, 0, 0, false)]
    [InlineData(1, 1, 1, true)]
    public void TryCreate_requires_global_isa_and_both_invoke_pointers(
        int globalIsa, int settingsInvoke, int requestInvoke, bool expected)
    {
        using var blocks = MacNotificationPermissionBlocks.TryCreate(
            (IntPtr)globalIsa, (IntPtr)settingsInvoke, (IntPtr)requestInvoke);
        Assert.Equal(expected, blocks is { IsValid: true });
    }

    [Fact]
    public void Global_blocks_stay_valid_in_persistent_unmanaged_memory_after_stack_unwind_and_gc()
    {
        var globalIsa = (IntPtr)0x1010;
        var settingsInvoke = (IntPtr)0x2020;
        var requestInvoke = (IntPtr)0x3030;

        using var blocks = CreateBlocksInSeparateFrame(globalIsa, settingsInvoke, requestInvoke,
            out IntPtr settingsPtr, out IntPtr requestPtr, out IntPtr descriptorPtr);

        Assert.NotNull(blocks);
        Assert.True(blocks!.IsValid);
        Assert.NotEqual(IntPtr.Zero, settingsPtr);
        Assert.NotEqual(IntPtr.Zero, requestPtr);
        Assert.NotEqual(IntPtr.Zero, descriptorPtr);
        Assert.NotEqual(settingsPtr, requestPtr);

        // 覆盖栈帧并触发 GC，验证非托管全局块内容不受栈回收或托管堆移动影响
        ClobberStackFrame();
        GC.Collect();
        GC.WaitForPendingFinalizers();

        var settingsBlock = *(MacNotificationGlobalBlock*)settingsPtr;
        Assert.Equal(globalIsa, settingsBlock.Isa);
        Assert.Equal(MacNotificationGlobalBlock.BlockIsGlobal, settingsBlock.Flags);
        Assert.Equal(0, settingsBlock.Reserved);
        Assert.Equal(settingsInvoke, settingsBlock.Invoke);
        Assert.Equal(descriptorPtr, settingsBlock.Descriptor);

        var requestBlock = *(MacNotificationGlobalBlock*)requestPtr;
        Assert.Equal(globalIsa, requestBlock.Isa);
        Assert.Equal(MacNotificationGlobalBlock.BlockIsGlobal, requestBlock.Flags);
        Assert.Equal(0, requestBlock.Reserved);
        Assert.Equal(requestInvoke, requestBlock.Invoke);
        Assert.Equal(descriptorPtr, requestBlock.Descriptor);

        var descriptor = *(MacNotificationBlockDescriptor*)descriptorPtr;
        Assert.Equal(UIntPtr.Zero, descriptor.Reserved);
        Assert.Equal((UIntPtr)sizeof(MacNotificationGlobalBlock), descriptor.Size);

        // Dispose 幂等且清空句柄
        blocks.Dispose();
        Assert.False(blocks.IsValid);
        Assert.Equal(IntPtr.Zero, blocks.SettingsBlock);
        Assert.Equal(IntPtr.Zero, blocks.RequestBlock);
        Assert.Equal(IntPtr.Zero, blocks.Descriptor);
        blocks.Dispose();
    }

    [Fact]
    public async Task Sequential_async_permission_queries_invoke_persistent_blocks_after_stack_return()
    {
        // 模拟 #337 复现路径：连续 30 次异步查询 + 授权请求，在原调用栈退出并覆写后于后台队列调用块函数指针
        await s_callbackTestGate.WaitAsync();
        try
        {
            var settingsQueue = new MacNotificationPermissionQueue();
            var requestQueue = new MacNotificationPermissionQueue();
            s_activeSettingsQueue = settingsQueue;
            s_activeRequestQueue = requestQueue;

            using var blocks = CreateTestCallbackBlocks();
            Assert.NotNull(blocks);

            try
            {
                await RunSequentialQueriesAndRequestsAsync(blocks!, settingsQueue, requestQueue);
            }
            finally
            {
                s_activeSettingsQueue = null;
                s_activeRequestQueue = null;
            }
        }
        finally
        {
            s_callbackTestGate.Release();
        }
    }

    static MacNotificationPermissionBlocks? CreateTestCallbackBlocks() =>
        MacNotificationPermissionBlocks.TryCreate(
            (IntPtr)0x7777,
            (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)&TestSettingsCallback,
            (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, byte, IntPtr, void>)&TestRequestCallback);

    static async Task RunSequentialQueriesAndRequestsAsync(
        MacNotificationPermissionBlocks blocks,
        MacNotificationPermissionQueue settingsQueue,
        MacNotificationPermissionQueue requestQueue)
    {
        for (int i = 0; i < 30; i++)
        {
            long expectedStatus = i % 3; // 0=NotDetermined, 1=Denied, 2=Granted
            var settingsTask = StartAsyncSettingsQueryInSeparateFrame(blocks, settingsQueue, expectedStatus);
            ClobberStackFrame();
            var status = await settingsTask.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(expectedStatus switch
            {
                0 => NotificationPermission.NotDetermined,
                1 => NotificationPermission.Denied,
                _ => NotificationPermission.Granted,
            }, status);
        }

        for (int i = 0; i < 10; i++)
        {
            byte granted = (byte)(i % 2);
            var requestTask = StartAsyncRequestInSeparateFrame(blocks, requestQueue, granted);
            ClobberStackFrame();
            var result = await requestTask.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(granted != 0 ? NotificationPermission.Granted : NotificationPermission.Denied, result);
        }

        Assert.Equal(0, settingsQueue.PendingCount);
        Assert.Equal(0, requestQueue.PendingCount);
    }

    [Fact]
    public async Task Permission_queue_supports_concurrent_requests_in_fifo_order()
    {
        var queue = new MacNotificationPermissionQueue();
        var observedBlocks = new List<IntPtr>();
        var blockPtr = (IntPtr)0x5000;

        var t1 = queue.Start(blockPtr, observedBlocks, static (list, ptr) => list.Add(ptr));
        var t2 = queue.Start(blockPtr, observedBlocks, static (list, ptr) => list.Add(ptr));
        var t3 = queue.Start(blockPtr, observedBlocks, static (list, ptr) => list.Add(ptr));

        Assert.Equal(3, queue.PendingCount);
        Assert.Equal(new[] { blockPtr, blockPtr, blockPtr }, observedBlocks);

        Assert.True(queue.TryCompleteNext(NotificationPermission.NotDetermined));
        Assert.True(queue.TryCompleteNext(NotificationPermission.Denied));
        Assert.True(queue.TryCompleteNext(NotificationPermission.Granted));
        Assert.False(queue.TryCompleteNext(NotificationPermission.Granted));
        Assert.Equal(0, queue.PendingCount);

        Assert.Equal(NotificationPermission.NotDetermined, await t1);
        Assert.Equal(NotificationPermission.Denied, await t2);
        Assert.Equal(NotificationPermission.Granted, await t3);
    }

    [Fact]
    public async Task Permission_queue_handles_synchronous_reentrant_completion()
    {
        var queue = new MacNotificationPermissionQueue();

        var task = queue.Start((IntPtr)0x6000, queue, static (q, _) =>
            Assert.True(q.TryCompleteNext(NotificationPermission.Granted)));

        Assert.True(task.IsCompletedSuccessfully);
        Assert.Equal(NotificationPermission.Granted, await task);
        Assert.Equal(0, queue.PendingCount);
    }

    [Fact]
    public async Task Permission_queue_rolls_back_failed_dispatch_without_affecting_subsequent_calls()
    {
        var queue = new MacNotificationPermissionQueue();

        var failed = queue.Start((IntPtr)0x6100, 0, static (_, _) => throw new InvalidOperationException("dispatch failed"));
        Assert.Equal(NotificationPermission.Unsupported, await failed);
        Assert.Equal(0, queue.PendingCount);

        // 若回调已同步完成，随后派发抛出异常不得覆盖真实结果
        var completedBeforeThrow = queue.Start((IntPtr)0x6100, queue, static (q, _) =>
        {
            q.TryCompleteNext(NotificationPermission.Granted);
            throw new InvalidOperationException("late throw");
        });
        Assert.Equal(NotificationPermission.Granted, await completedBeforeThrow);
        Assert.Equal(0, queue.PendingCount);

        // 后续请求仍可正常配对完成
        var next = queue.Start((IntPtr)0x6100, 0, static (_, _) => { });
        Assert.Equal(1, queue.PendingCount);
        Assert.True(queue.TryCompleteNext(NotificationPermission.Denied));
        Assert.Equal(NotificationPermission.Denied, await next);
    }

    [Fact]
    public async Task Permission_queue_guards_against_zero_block_empty_queue_and_resolver_exceptions()
    {
        var queue = new MacNotificationPermissionQueue();
        bool dispatched = false;

        var zeroResult = queue.Start(IntPtr.Zero, 0, (_, _) => dispatched = true);
        Assert.False(dispatched);
        Assert.Equal(NotificationPermission.Unsupported, await zeroResult);
        Assert.Equal(0, queue.PendingCount);
        Assert.False(queue.TryCompleteNext(NotificationPermission.Granted));
        Assert.False(queue.TryCompleteNext(0, static _ => NotificationPermission.Granted));

        var task = queue.Start((IntPtr)0x6200, 0, static (_, _) => { });
        Assert.True(queue.TryCompleteNext(0, static _ => throw new InvalidOperationException("native read failed")));
        Assert.Equal(NotificationPermission.Unsupported, await task);
        Assert.Equal(0, queue.PendingCount);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static MacNotificationPermissionBlocks? CreateBlocksInSeparateFrame(
        IntPtr globalIsa, IntPtr settingsInvoke, IntPtr requestInvoke,
        out IntPtr settingsPtr, out IntPtr requestPtr, out IntPtr descriptorPtr)
    {
        var blocks = MacNotificationPermissionBlocks.TryCreate(globalIsa, settingsInvoke, requestInvoke);
        settingsPtr = blocks?.SettingsBlock ?? IntPtr.Zero;
        requestPtr = blocks?.RequestBlock ?? IntPtr.Zero;
        descriptorPtr = blocks?.Descriptor ?? IntPtr.Zero;
        return blocks;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Task<NotificationPermission> StartAsyncSettingsQueryInSeparateFrame(
        MacNotificationPermissionBlocks blocks, MacNotificationPermissionQueue queue, long statusCode) =>
        queue.Start(blocks.SettingsBlock, statusCode, static (code, blockPtr) =>
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var block = *(MacNotificationGlobalBlock*)blockPtr;
                Assert.Equal(MacNotificationGlobalBlock.BlockIsGlobal, block.Flags);
                var invoke = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)block.Invoke;
                invoke(blockPtr, (IntPtr)code);
            });
        });

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Task<NotificationPermission> StartAsyncRequestInSeparateFrame(
        MacNotificationPermissionBlocks blocks, MacNotificationPermissionQueue queue, byte granted) =>
        queue.Start(blocks.RequestBlock, granted, static (g, blockPtr) =>
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var block = *(MacNotificationGlobalBlock*)blockPtr;
                Assert.Equal(MacNotificationGlobalBlock.BlockIsGlobal, block.Flags);
                var invoke = (delegate* unmanaged[Cdecl]<IntPtr, byte, IntPtr, void>)block.Invoke;
                invoke(blockPtr, g, IntPtr.Zero);
            });
        });

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void ClobberStackFrame()
    {
        Span<byte> scratch = stackalloc byte[4096];
        scratch.Fill(0xCC);
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void TestSettingsCallback(IntPtr block, IntPtr rawStatus)
    {
        try
        {
            s_activeSettingsQueue?.TryCompleteNext((long)rawStatus, static status => status switch
            {
                0 => NotificationPermission.NotDetermined,
                1 => NotificationPermission.Denied,
                2 or 3 or 4 => NotificationPermission.Granted,
                _ => NotificationPermission.Unsupported,
            });
        }
        catch { }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void TestRequestCallback(IntPtr block, byte granted, IntPtr error)
    {
        try
        {
            s_activeRequestQueue?.TryCompleteNext(granted != 0 ? NotificationPermission.Granted : NotificationPermission.Denied);
        }
        catch { }
    }
}
