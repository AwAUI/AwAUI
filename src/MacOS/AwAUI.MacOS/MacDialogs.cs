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
    const long FirstButton = 1000; // NSAlertFirstButtonReturn
    const long AbortResponse = -1001; // NSModalResponseAbort

    [StructLayout(LayoutKind.Sequential)]
    struct BlockDescriptor
    {
        public UIntPtr Reserved;
        public UIntPtr Size;
    }

    // 块字面量 + 尾随的上下文句柄（全局块不会被复制，invoke 通过块指针读到它）
    [StructLayout(LayoutKind.Sequential)]
    struct ContextBlock
    {
        public IntPtr Isa;
        public int Flags;
        public int Reserved;
        public IntPtr Invoke;
        public IntPtr Descriptor;
        public IntPtr Context;
    }

    sealed class AlertRequest(TaskCompletionSource<MessageBoxResult> completion, IntPtr alert, MessageBoxResult[] buttons, MessageBoxResult dismissed)
    {
        public TaskCompletionSource<MessageBoxResult> Completion { get; } = completion;
        public IntPtr Alert { get; } = alert;
        public MessageBoxResult[] Buttons { get; } = buttons;
        public MessageBoxResult Dismissed { get; } = dismissed;
        public IntPtr SheetWindow;
    }

    static readonly object s_gate = new();
    static IntPtr s_globalBlockIsa;
    static IntPtr s_descriptor;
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
        var pool = objc_autoreleasePoolPush();
        try
        {
            var alert = Send(Send(Class("NSAlert"), Sel("alloc")), Sel("init"));
            if (alert == IntPtr.Zero)
            {
                tcs.TrySetResult(MessageBoxResult.Unsupported);
                return;
            }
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

            var request = new AlertRequest(tcs, alert, results, cancelIndex >= 0 ? results[cancelIndex] : MessageBoxResult.None);
            IntPtr window = (options.Owner as MacWindow)?.WindowHandle ?? IntPtr.Zero;
            if (window == IntPtr.Zero)
            {
                var app = Send(Class("NSApplication"), Sel("sharedApplication"));
                window = Send(app, Sel("keyWindow"));
                if (window == IntPtr.Zero) window = Send(app, Sel("mainWindow"));
            }

            if (window != IntPtr.Zero && EnsureBlocks())
            {
                var block = (ContextBlock*)NativeMemory.Alloc((nuint)sizeof(ContextBlock));
                *block = new ContextBlock
                {
                    Isa = s_globalBlockIsa,
                    Flags = 1 << 28, // BLOCK_IS_GLOBAL：系统复制时返回同一指针，由回调负责释放
                    Invoke = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, long, void>)&OnSheetEnd,
                    Descriptor = s_descriptor,
                    Context = GCHandle.ToIntPtr(GCHandle.Alloc(request)),
                };
                request.SheetWindow = window;
                SendVoid(alert, Sel("beginSheetModalForWindow:completionHandler:"), window, (IntPtr)block);
                if (cancellationToken.CanBeCanceled)
                {
                    cancellationToken.Register(() => _platform.Dispatcher.Post(() =>
                    {
                        if (tcs.Task.IsCompleted) return;
                        var sheet = Send(alert, Sel("window"));
                        if (sheet != IntPtr.Zero) SendVoid(window, Sel("endSheet:returnCode:"), sheet, (IntPtr)AbortResponse);
                    }));
                }
                return;
            }

            long response = (long)Send(alert, Sel("runModal"));
            Complete(request, response);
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

    static void Complete(AlertRequest request, long response)
    {
        long index = response - FirstButton;
        var result = index >= 0 && index < request.Buttons.Length ? request.Buttons[index] : request.Dismissed;
        request.Completion.TrySetResult(result);
        Release(request.Alert);
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void OnSheetEnd(IntPtr blockPtr, long response)
    {
        var block = (ContextBlock*)blockPtr;
        if (block == null || block->Context == IntPtr.Zero) return;
        var handle = GCHandle.FromIntPtr(block->Context);
        block->Context = IntPtr.Zero;
        var request = handle.Target as AlertRequest;
        handle.Free();
        NativeMemory.Free(block);
        if (request is not null) Complete(request, response);
    }

    static bool EnsureBlocks()
    {
        lock (s_gate)
        {
            if (s_initialized) return s_globalBlockIsa != IntPtr.Zero;
            s_initialized = true;
            if (NativeLibrary.TryLoad("/usr/lib/libSystem.B.dylib", out var lib)
                && NativeLibrary.TryGetExport(lib, "_NSConcreteGlobalBlock", out var isa))
            {
                s_globalBlockIsa = isa;
                s_descriptor = (IntPtr)NativeMemory.Alloc((nuint)sizeof(BlockDescriptor));
                *(BlockDescriptor*)s_descriptor = new BlockDescriptor { Size = (UIntPtr)sizeof(ContextBlock) };
            }
            return s_globalBlockIsa != IntPtr.Zero;
        }
    }
}
