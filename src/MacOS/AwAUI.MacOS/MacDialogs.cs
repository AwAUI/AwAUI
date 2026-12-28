using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Platform;
using static AwAUI.MacOS.Interop.ObjC;

namespace AwAUI.MacOS;

/// <summary>
/// <c>NSAlert</c> 消息框。有 owner（或当前 key 窗口）时作为 sheet 显示（<c>beginSheetModalForWindow:completionHandler:</c>），
/// 不阻塞消息循环；没有任何窗口时退回 <c>runModal</c>。取消令牌触发时以取消结果结束 sheet。
/// </summary>
internal sealed unsafe class MacDialogService : DialogService
{
    [StructLayout(LayoutKind.Sequential)]
    struct BlockDescriptor
    {
        public UIntPtr Reserved;
        public UIntPtr Size;
    }

    sealed class AlertRequest(TaskCompletionSource<MessageBoxResult> completion, IntPtr alert,
        MessageBoxResult[] buttons, MessageBoxResult dismissed, IntPtr sheetWindow)
    {
        public TaskCompletionSource<MessageBoxResult> Completion { get; } = completion;
        public IntPtr Alert { get; } = alert;
        public IntPtr SheetWindow { get; } = sheetWindow;
        public MacDialogSheetLifetime Lifetime { get; } = new(alert, sheetWindow, buttons, dismissed);
    }

    static readonly object s_gate = new();
    static IntPtr s_globalBlockIsa;
    static IntPtr s_descriptor;
    static IntPtr s_dispatchMainQueue;
    static IntPtr s_dispatchAsyncF;
    static bool s_initialized;

    readonly MacPlatform _platform;

    public MacDialogService(MacPlatform platform) => _platform = platform;

    public override Task<MessageBoxResult> ShowAsync(MessageBoxOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        var tcs = new TaskCompletionSource<MessageBoxResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Show()
        {
            try { Begin(options, tcs, cancellationToken); }
            catch (Exception e) when (e is not OutOfMemoryException) { tcs.TrySetException(e); }
        }
        if (_platform.Dispatcher.CheckAccess()) Show();
        else _platform.Dispatcher.Post(Show);
        return tcs.Task;
    }

    void Begin(MessageBoxOptions options, TaskCompletionSource<MessageBoxResult> tcs, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            tcs.TrySetCanceled(cancellationToken);
            return;
        }

        var pool = objc_autoreleasePoolPush();
        try
        {
            var alert = Send(Send(Class("NSAlert"), Sel("alloc")), Sel("init"));
            if (alert == IntPtr.Zero)
            {
                tcs.TrySetResult(MessageBoxResult.Unsupported);
                return;
            }
            bool alertOwned = true;
            try
            {
                SendVoidLong(alert, Sel("setAlertStyle:"), options.Kind switch
                {
                    MessageBoxKind.Error => 2, // NSAlertStyleCritical
                    MessageBoxKind.Info => 1,  // NSAlertStyleInformational
                    _ => 0,                    // NSAlertStyleWarning
                });
                SendVoid(alert, Sel("setMessageText:"), NewAutoreleasedString(options.Title ?? ""));
                if (!string.IsNullOrEmpty(options.Message))
                    SendVoid(alert, Sel("setInformativeText:"), NewAutoreleasedString(options.Message!));

                var (ok, cancel, yes, no) = DefaultLabels();
                var (labels, results, cancelIndex) = MacDialogLayout.Buttons(options, ok, cancel, yes, no);
                var buttons = new IntPtr[labels.Length];
                for (int i = 0; i < labels.Length; i++)
                    buttons[i] = Send(alert, Sel("addButtonWithTitle:"), NewAutoreleasedString(labels[i]));
                if (cancelIndex >= 0 && buttons[cancelIndex] != IntPtr.Zero)
                    SendVoid(buttons[cancelIndex], Sel("setKeyEquivalent:"), NewAutoreleasedString("\u001b"));
                if (options.IsDestructive && buttons[0] != IntPtr.Zero)
                {
                    // 破坏性操作：确认按钮标红，回车落在取消按钮上
                    if (SendByte(buttons[0], Sel("respondsToSelector:"), Sel("setHasDestructiveAction:")) != 0)
                        SendBool(buttons[0], Sel("setHasDestructiveAction:"), 1);
                    if (cancelIndex > 0 && buttons[cancelIndex] != IntPtr.Zero)
                    {
                        SendVoid(buttons[0], Sel("setKeyEquivalent:"), NewAutoreleasedString(""));
                        SendVoid(buttons[cancelIndex], Sel("setKeyEquivalent:"), NewAutoreleasedString("\r"));
                    }
                }

                IntPtr window = (options.Owner as MacWindow)?.WindowHandle ?? IntPtr.Zero;
                if (window == IntPtr.Zero)
                {
                    var app = Send(Class("NSApplication"), Sel("sharedApplication"));
                    window = Send(app, Sel("keyWindow"));
                    if (window == IntPtr.Zero) window = Send(app, Sel("mainWindow"));
                }

                bool useSheet = window != IntPtr.Zero && EnsureBlocks();
                // sheet 期间显式 retain owner window，防止宿主窗口提前关闭导致迟到的 AbortSheet UAF
                IntPtr sheetWindow = useSheet ? Retain(window) : IntPtr.Zero;
                var request = new AlertRequest(tcs, alert, results,
                    cancelIndex >= 0 ? results[cancelIndex] : MessageBoxResult.None, sheetWindow);
                if (useSheet)
                {
                    MacDialogSheetBlock* block = null;
                    GCHandle contextHandle = default;
                    bool contextAllocated = false;
                    try
                    {
                        block = (MacDialogSheetBlock*)NativeMemory.Alloc((nuint)sizeof(MacDialogSheetBlock));
                        contextHandle = GCHandle.Alloc(request);
                        contextAllocated = true;
                        *block = new MacDialogSheetBlock
                        {
                            Isa = s_globalBlockIsa,
                            Flags = 1 << 28, // BLOCK_IS_GLOBAL：系统复制时返回同一指针，完成后的下一个主队列轮次释放
                            Invoke = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, long, void>)&OnSheetEnd,
                            Descriptor = s_descriptor,
                            Context = GCHandle.ToIntPtr(contextHandle),
                        };
                        if (cancellationToken.CanBeCanceled)
                        {
                            var registration = cancellationToken.Register(() => _platform.Dispatcher.Post(() => AbortSheet(request)));
                            request.Lifetime.SetCancellation(registration);
                        }
                        SendVoid(alert, Sel("beginSheetModalForWindow:completionHandler:"), sheetWindow, (IntPtr)block);
                        alertOwned = false;
                        return;
                    }
                    catch
                    {
                        // 这里的异常只能发生在进入 AppKit 之前（Objective-C 异常不会经 objc_msgSend 封送）：
                        // sheet 尚未开始，托管侧仍拥有 block、sheetWindow 与 alert 的 +1 引用，必须同步回收并使已排队的取消失效。
                        request.Lifetime.Abandon();
                        if (contextAllocated) contextHandle.Free();
                        if (block != null) NativeMemory.Free(block);
                        Release(sheetWindow);
                        throw;
                    }
                }

                long response = (long)Send(alert, Sel("runModal"));
                alertOwned = false;
                Complete(request, response, IntPtr.Zero, static (a, _, _) => Release(a));
            }
            finally
            {
                if (alertOwned) Release(alert);
            }
        }
        finally { objc_autoreleasePoolPop(pool); }
    }

    /// <summary>
    /// 默认按钮文字取自 AppKit 包的字符串表（与系统面板同一种语言，例如应用声明了中文本地化或 <c>-AppleLanguages (zh-Hans)</c> 时为「好 / 取消」），
    /// 语言取 AppKit 实际选中的本地化（<c>preferredLocalizations</c> 第一项）。
    /// </summary>
    static (string Ok, string Cancel, string Yes, string No) DefaultLabels()
    {
        var appKit = Send(Class("NSBundle"), Sel("bundleForClass:"), Class("NSAlert"));
        if (appKit == IntPtr.Zero) return MacDialogLayout.DefaultLabels(static (_, _) => null, null);
        string? language = null;
        var localizations = Send(appKit, Sel("preferredLocalizations"));
        if (localizations != IntPtr.Zero && (long)Send(localizations, Sel("count")) > 0)
            language = GetString(Send(localizations, Sel("objectAtIndex:"), 0L));

        // 表里没有的键会原样返回 value，用不可能出现的哨兵值区分「缺失」与「译文恰好等于键」（如德语的 OK）
        const string Missing = "\u0001";
        var missing = NewAutoreleasedString(Missing);
        return MacDialogLayout.DefaultLabels((table, key) =>
        {
            string? value = GetString(Send(appKit, Sel("localizedStringForKey:value:table:"),
                NewAutoreleasedString(key), missing, NewAutoreleasedString(table)));
            return value == Missing ? null : value;
        }, language);
    }

    static void AbortSheet(AlertRequest request)
    {
        if (!request.Lifetime.TryBeginAbort()) return;
        var pool = objc_autoreleasePoolPush();
        try
        {
            var sheet = Send(request.Alert, Sel("window"));
            if (sheet != IntPtr.Zero)
                SendVoid(request.SheetWindow, Sel("endSheet:returnCode:"), sheet, (IntPtr)MacDialogSheetLifetime.AbortResponse);
        }
        finally { objc_autoreleasePoolPop(pool); }
    }

    static void Complete(AlertRequest request, long response, IntPtr blockPtr, Action<IntPtr, IntPtr, IntPtr> scheduleRelease) =>
        request.Lifetime.Complete(response, blockPtr,
            result =>
            {
                request.Completion.TrySetResult(result);
            }, scheduleRelease);

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void OnSheetEnd(IntPtr blockPtr, long response)
    {
        try
        {
            var block = (MacDialogSheetBlock*)blockPtr;
            if (block == null || !block->TryClaimContext(out var handlePtr)) return;
            var handle = GCHandle.FromIntPtr(handlePtr);
            var request = handle.Target as AlertRequest;
            handle.Free();
            if (request is null)
            {
                ScheduleDeferredSheetCleanup(IntPtr.Zero, IntPtr.Zero, blockPtr);
                return;
            }
            Complete(request, response, blockPtr, ScheduleDeferredSheetCleanup);
        }
        catch
        {
            // 禁止托管异常跨过 [UnmanagedCallersOnly] 原生边界导致进程直接 fail-fast
        }
    }

    /// <summary>
    /// 把 NSAlert、sheetWindow 与 completion block 的释放推迟到 GCD 主队列的下一轮。AppKit 在 block->Invoke 返回后还会
    /// 读取 block flags 执行 Block_release，同步 free 是 use-after-free；MacDispatcher 的 Drain 会执行本回合新投递的操作，
    /// 因此这里必须直接使用 <c>dispatch_async_f</c>。若系统符号不可用，宁可保留这块内存也不能冒险同步释放。
    /// </summary>
    static void ScheduleDeferredSheetCleanup(IntPtr alert, IntPtr sheetWindow, IntPtr blockPtr)
    {
        if (blockPtr == IntPtr.Zero)
        {
            Release(alert);
            Release(sheetWindow);
            return;
        }
        var block = (MacDialogSheetBlock*)blockPtr;
        block->ArmDeferredCleanup(alert, sheetWindow);
        if (s_dispatchMainQueue == IntPtr.Zero || s_dispatchAsyncF == IntPtr.Zero) return;
        var dispatchAsync = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void>)s_dispatchAsyncF;
        dispatchAsync(s_dispatchMainQueue, blockPtr,
            (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, void>)&OnDeferredSheetCleanup);
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void OnDeferredSheetCleanup(IntPtr context)
    {
        var pool = objc_autoreleasePoolPush();
        try
        {
            var block = (MacDialogSheetBlock*)context;
            if (block == null) return;
            var alert = block->TakeDeferredAlert();
            var sheetWindow = block->TakeDeferredWindow();
            try
            {
                Release(alert);
                Release(sheetWindow);
            }
            finally
            {
                NativeMemory.Free(block);
            }
        }
        catch
        {
            // 禁止托管异常跨过 [UnmanagedCallersOnly] 原生边界导致进程直接 fail-fast
        }
        finally { objc_autoreleasePoolPop(pool); }
    }

    static bool EnsureBlocks()
    {
        lock (s_gate)
        {
            if (s_initialized)
                return MacDialogSheetLifetime.CanUseDeferredSheetBlocks(s_globalBlockIsa, s_dispatchMainQueue, s_dispatchAsyncF);
            s_initialized = true;
            if (NativeLibrary.TryLoad("/usr/lib/libSystem.B.dylib", out var lib))
            {
                NativeLibrary.TryGetExport(lib, "_NSConcreteGlobalBlock", out var isa);
                NativeLibrary.TryGetExport(lib, "_dispatch_main_q", out var mainQueue);
                NativeLibrary.TryGetExport(lib, "dispatch_async_f", out var dispatchAsync);
                if (MacDialogSheetLifetime.CanUseDeferredSheetBlocks(isa, mainQueue, dispatchAsync))
                {
                    var descriptor = (IntPtr)NativeMemory.Alloc((nuint)sizeof(BlockDescriptor));
                    *(BlockDescriptor*)descriptor = new BlockDescriptor { Size = (UIntPtr)sizeof(MacDialogSheetBlock) };
                    s_globalBlockIsa = isa;
                    s_dispatchMainQueue = mainQueue;
                    s_dispatchAsyncF = dispatchAsync;
                    s_descriptor = descriptor;
                }
            }
            return MacDialogSheetLifetime.CanUseDeferredSheetBlocks(s_globalBlockIsa, s_dispatchMainQueue, s_dispatchAsyncF);
        }
    }
}
