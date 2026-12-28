using AwAUI.MacOS;
using AwAUI.Platform;
using AwAUI.Win32;

namespace AwAUI.Platform.UnitTests;

/// <summary>原生消息框的纯逻辑：Win32 MessageBoxW 标志 / 返回值、macOS NSAlert 按钮布局。</summary>
public class NativeDialogLogicTests
{
    [Fact]
    public void Win32_flags_combine_buttons_icon_default_and_modality()
    {
        var confirm = new MessageBoxOptions { Buttons = MessageBoxButtons.OkCancel, Kind = MessageBoxKind.Warning, IsDestructive = true };
        Assert.Equal(0x1u | 0x30u | 0x100u | 0x10000u, Win32DialogFlags.Compute(confirm, hasOwner: true));
        // 没有 owner：任务模态
        Assert.Equal(0x0u | 0x40u | 0x2000u | 0x10000u, Win32DialogFlags.Compute(new MessageBoxOptions(), hasOwner: false));
        Assert.Equal(0x3u | 0x10u | 0x10000u,
            Win32DialogFlags.Compute(new MessageBoxOptions { Buttons = MessageBoxButtons.YesNoCancel, Kind = MessageBoxKind.Error }, hasOwner: true));
    }

    [Theory]
    [InlineData(1, MessageBoxButtons.OkCancel, MessageBoxResult.Ok)]
    [InlineData(2, MessageBoxButtons.OkCancel, MessageBoxResult.Cancel)]
    [InlineData(2, MessageBoxButtons.Ok, MessageBoxResult.None)]
    [InlineData(6, MessageBoxButtons.YesNo, MessageBoxResult.Yes)]
    [InlineData(7, MessageBoxButtons.YesNo, MessageBoxResult.No)]
    [InlineData(0, MessageBoxButtons.Ok, MessageBoxResult.None)]
    public void Win32_results_map_to_message_box_results(int native, MessageBoxButtons buttons, MessageBoxResult expected) =>
        Assert.Equal(expected, Win32DialogFlags.MapResult(native, buttons));

    [Fact]
    public void Mac_alert_puts_confirm_first_and_uses_custom_labels()
    {
        var (labels, results, cancel) = MacDialogLayout.Buttons(new MessageBoxOptions
        {
            Buttons = MessageBoxButtons.OkCancel, ConfirmText = "Delete", CancelText = "Keep",
        });
        Assert.Equal(new[] { "Delete", "Keep" }, labels);
        Assert.Equal(new[] { MessageBoxResult.Ok, MessageBoxResult.Cancel }, results);
        Assert.Equal(1, cancel);

        var (yncLabels, yncResults, yncCancel) = MacDialogLayout.Buttons(new MessageBoxOptions { Buttons = MessageBoxButtons.YesNoCancel });
        Assert.Equal(new[] { "Yes", "No", "Cancel" }, yncLabels);
        Assert.Equal(MessageBoxResult.Cancel, yncResults[yncCancel]);

        var (okLabels, _, okCancel) = MacDialogLayout.Buttons(new MessageBoxOptions());
        Assert.Equal(new[] { "OK" }, okLabels);
        Assert.Equal(-1, okCancel);
    }

    /// <summary>模拟 AppKit 字符串表：表名 → 键 → 译文；英文 Localizable 表没有条目（与系统一致，键即英文）。</summary>
    static Func<string, string, string?> AppKitTables(Dictionary<string, Dictionary<string, string>> tables) =>
        (table, key) => tables.TryGetValue(table, out var t) && t.TryGetValue(key, out var v) ? v : null;

    [Fact]
    public void Mac_default_labels_come_from_appkit_tables()
    {
        var zh = AppKitTables(new()
        {
            ["Common"] = new() { ["OK"] = "好", ["Cancel"] = "取消" },
            ["Localizable"] = new() { ["OK"] = "好", ["Cancel"] = "取消", ["Yes"] = "是", ["No"] = "否" },
        });
        Assert.Equal(("好", "取消", "是", "否"), MacDialogLayout.DefaultLabels(zh, "zh_CN"));

        // 译文恰好等于键（德语 OK）也算找到
        var de = AppKitTables(new()
        {
            ["Common"] = new() { ["OK"] = "OK", ["Cancel"] = "Abbrechen" },
            ["Localizable"] = new() { ["Yes"] = "Ja", ["No"] = "Nein" },
        });
        Assert.Equal(("OK", "Abbrechen", "Ja", "Nein"), MacDialogLayout.DefaultLabels(de, "de"));
    }

    [Fact]
    public void Mac_default_labels_fall_back_to_shared_yes_no_table_without_mixing_languages()
    {
        // 将来系统去掉了 Yes（或只剩 No）：是 / 否整对改用共享内置表
        var partial = AppKitTables(new()
        {
            ["Common"] = new() { ["OK"] = "OK", ["Cancel"] = "キャンセル" },
            ["Localizable"] = new() { ["No"] = "いいえ" },
        });
        Assert.Equal(("OK", "キャンセル", "はい", "いいえ"), MacDialogLayout.DefaultLabels(partial, "ja"));

        // 只有 Localizable 表：好 / 取消从它取
        var localizableOnly = AppKitTables(new() { ["Localizable"] = new() { ["OK"] = "확인", ["Cancel"] = "취소" } });
        Assert.Equal(("확인", "취소", "예", "아니요"), MacDialogLayout.DefaultLabels(localizableOnly, "ko"));

        // 英文 / 拿不到 AppKit 包
        var none = AppKitTables(new());
        Assert.Equal(("OK", "Cancel", "Yes", "No"), MacDialogLayout.DefaultLabels(none, "en"));
        Assert.Equal(("OK", "Cancel", "Yes", "No"), MacDialogLayout.DefaultLabels(none, null));
        Assert.Equal(("OK", "Cancel", "是", "否"), MacDialogLayout.DefaultLabels(none, "zh-Hans"));
    }

    [Fact]
    public void Mac_yes_no_cancel_uses_localized_defaults()
    {
        var (ok, cancel, yes, no) = MacDialogLayout.DefaultLabels(AppKitTables(new()
        {
            ["Common"] = new() { ["OK"] = "好", ["Cancel"] = "取消" },
        }), "zh-Hans");
        var (labels, results, cancelIndex) = MacDialogLayout.Buttons(
            new MessageBoxOptions { Buttons = MessageBoxButtons.YesNoCancel }, ok, cancel, yes, no);
        Assert.Equal(new[] { "是", "否", "取消" }, labels);
        Assert.Equal(MessageBoxResult.Cancel, results[cancelIndex]);

        // 自定义文字仍然优先
        var (custom, _, _) = MacDialogLayout.Buttons(
            new MessageBoxOptions { Buttons = MessageBoxButtons.OkCancel, ConfirmText = "删除" }, ok, cancel, yes, no);
        Assert.Equal(new[] { "删除", "取消" }, custom);
    }

    [Theory]
    [InlineData("zh-Hans-CN", "是", "否")]
    [InlineData("zh_TW", "是", "否")]
    [InlineData("ja", "はい", "いいえ")]
    [InlineData("RU", "Да", "Нет")]
    [InlineData("pt-BR", "Sim", "Não")]
    [InlineData("en_GB", "Yes", "No")]
    [InlineData("sw", "Yes", "No")]
    [InlineData(null, "Yes", "No")]
    public void Shared_yes_no_table_keys_on_the_primary_language(string? language, string yes, string no) =>
        Assert.Equal((yes, no), MessageBoxButtonLabels.YesNo(language));

    [Fact]
    public void Mac_sheet_block_claims_context_once_and_keeps_deferred_cleanup_separate()
    {
        var context = (IntPtr)0x1234;
        var alert = (IntPtr)0x5678;
        var window = (IntPtr)0x9abc;
        var block = new MacDialogSheetBlock { Context = context };

        Assert.True(block.TryClaimContext(out var claimed));
        Assert.Equal(context, claimed);
        Assert.Equal(IntPtr.Zero, block.Context);

        block.ArmDeferredCleanup(alert, window);
        Assert.Equal(IntPtr.Zero, block.Context);
        Assert.Equal(alert, block.DeferredAlert);
        Assert.Equal(window, block.DeferredWindow);

        Assert.False(block.TryClaimContext(out var duplicate));
        Assert.Equal(IntPtr.Zero, duplicate);
        Assert.Equal(IntPtr.Zero, block.Context);
        Assert.Equal(alert, block.DeferredAlert);
        Assert.Equal(window, block.DeferredWindow);

        Assert.Equal(alert, block.TakeDeferredAlert());
        Assert.Equal(IntPtr.Zero, block.DeferredAlert);
        Assert.Equal(IntPtr.Zero, block.TakeDeferredAlert());

        Assert.Equal(window, block.TakeDeferredWindow());
        Assert.Equal(IntPtr.Zero, block.DeferredWindow);
        Assert.Equal(IntPtr.Zero, block.TakeDeferredWindow());
    }

    [Theory]
    [InlineData(0, 0, 0, false)]
    [InlineData(0, 1, 1, false)]
    [InlineData(1, 0, 1, false)]
    [InlineData(1, 1, 0, false)]
    [InlineData(1, 1, 1, true)]
    public void Mac_deferred_sheet_blocks_require_all_gcd_symbols(int globalBlock, int mainQueue, int dispatchAsync, bool expected) =>
        Assert.Equal(expected, MacDialogSheetLifetime.CanUseDeferredSheetBlocks(
            (IntPtr)globalBlock, (IntPtr)mainQueue, (IntPtr)dispatchAsync));

    [Fact]
    public void Mac_sheet_completion_defers_alert_window_and_block_cleanup_until_the_scheduled_turn()
    {
        var alert = (IntPtr)0x100;
        var sheetWindow = (IntPtr)0x200;
        var block = (IntPtr)0x300;
        var lifetime = new MacDialogSheetLifetime(alert, sheetWindow,
            new[] { MessageBoxResult.Ok, MessageBoxResult.Cancel }, MessageBoxResult.Cancel);
        var events = new List<string>();
        IntPtr scheduledAlert = IntPtr.Zero;
        IntPtr scheduledWindow = IntPtr.Zero;
        IntPtr scheduledBlock = IntPtr.Zero;
        void RunDeferredCleanup()
        {
            events.Add("releaseAlert:" + scheduledAlert);
            events.Add("releaseWindow:" + scheduledWindow);
            events.Add("free:" + scheduledBlock);
        }

        bool completed = lifetime.Complete(MacDialogSheetLifetime.FirstButtonResponse, block,
            result => events.Add("result:" + result),
            (a, w, b) =>
            {
                scheduledAlert = a;
                scheduledWindow = w;
                scheduledBlock = b;
                events.Add("schedule");
            });

        Assert.True(completed);
        Assert.Equal(alert, scheduledAlert);
        Assert.Equal(sheetWindow, scheduledWindow);
        Assert.Equal(block, scheduledBlock);
        Assert.Equal(new[] { "result:Ok", "schedule" }, events);
        RunDeferredCleanup();
        Assert.Equal(new[] { "result:Ok", "schedule", "releaseAlert:" + alert, "releaseWindow:" + sheetWindow, "free:" + block }, events);
    }

    [Fact]
    public void Mac_sheet_completion_disposes_cancellation_and_blocks_late_abort_from_touching_the_alert()
    {
        var lifetime = new MacDialogSheetLifetime((IntPtr)0x100, (IntPtr)0x200,
            new[] { MessageBoxResult.Ok, MessageBoxResult.Cancel }, MessageBoxResult.Cancel);
        using var cts = new CancellationTokenSource();
        int tokenCallbacks = 0;
        int endSheetCalls = 0;
        int alertTouches = 0;
        MessageBoxResult? completedResult = null;
        lifetime.SetCancellation(cts.Token.Register(() => tokenCallbacks++));

        bool completed = lifetime.Complete(MacDialogSheetLifetime.AbortResponse, (IntPtr)0x300,
            result => completedResult = result, (_, _, _) => { });

        Assert.True(completed);
        Assert.Equal(MessageBoxResult.Cancel, completedResult);
        cts.Cancel();
        Assert.Equal(0, tokenCallbacks);
        if (lifetime.TryBeginAbort())
        {
            alertTouches++;
            endSheetCalls++;
        }
        Assert.Equal(0, alertTouches);
        Assert.Equal(0, endSheetCalls);
    }

    [Fact]
    public void Mac_sheet_abort_is_allowed_while_completion_is_pending()
    {
        var lifetime = new MacDialogSheetLifetime((IntPtr)0x100, (IntPtr)0x200,
            new[] { MessageBoxResult.Ok, MessageBoxResult.Cancel }, MessageBoxResult.Cancel);
        Assert.True(lifetime.TryBeginAbort());
    }

    [Fact]
    public void Mac_sheet_completion_is_idempotent_for_duplicate_and_reentrant_callbacks()
    {
        var alert = (IntPtr)0x100;
        var block = (IntPtr)0x300;
        var lifetime = new MacDialogSheetLifetime(alert, (IntPtr)0x200,
            new[] { MessageBoxResult.Ok, MessageBoxResult.Cancel }, MessageBoxResult.Cancel);
        int resultCount = 0;
        int releaseCount = 0;
        int freeCount = 0;
        var deferredCleanups = new List<Action>();

        bool CompleteAgain() => lifetime.Complete(MacDialogSheetLifetime.FirstButtonResponse, block,
            _ =>
            {
                resultCount++;
                if (resultCount == 1) Assert.False(CompleteAgain());
            },
            (_, _, _) => deferredCleanups.Add(() =>
            {
                releaseCount++;
                freeCount++;
            }));

        Assert.True(CompleteAgain());
        Assert.False(lifetime.Complete(MacDialogSheetLifetime.FirstButtonResponse, block, _ => { },
            (_, _, _) => deferredCleanups.Add(() =>
            {
                releaseCount++;
                freeCount++;
            })));
        Assert.Equal(0, releaseCount);
        Assert.Equal(0, freeCount);
        foreach (var cleanup in deferredCleanups) cleanup();
        Assert.Equal(1, resultCount);
        Assert.Single(deferredCleanups);
        Assert.Equal(1, releaseCount);
        Assert.Equal(1, freeCount);
    }

    [Fact]
    public void Mac_modal_completion_disposes_cancellation_and_cleans_up_after_run_modal_returned()
    {
        var lifetime = new MacDialogSheetLifetime((IntPtr)0x100, IntPtr.Zero,
            new[] { MessageBoxResult.Ok }, MessageBoxResult.None);
        using var cts = new CancellationTokenSource();
        int tokenCallbacks = 0;
        int releaseCount = 0;
        lifetime.SetCancellation(cts.Token.Register(() => tokenCallbacks++));

        Assert.False(lifetime.TryBeginAbort());
        Assert.True(lifetime.Complete(MacDialogSheetLifetime.FirstButtonResponse, IntPtr.Zero,
            _ => { }, (_, _, _) => releaseCount++));
        cts.Cancel();

        Assert.Equal(0, tokenCallbacks);
        Assert.Equal(1, releaseCount);
        Assert.False(lifetime.TryBeginAbort());
    }

    [Fact]
    public void Mac_sheet_abandon_unregisters_cancellation_and_blocks_abort()
    {
        var lifetime = new MacDialogSheetLifetime((IntPtr)0x100, (IntPtr)0x200,
            new[] { MessageBoxResult.Ok, MessageBoxResult.Cancel }, MessageBoxResult.Cancel);
        using var cts = new CancellationTokenSource();
        int tokenCallbacks = 0;
        lifetime.SetCancellation(cts.Token.Register(() => tokenCallbacks++));

        lifetime.Abandon();
        Assert.False(lifetime.TryBeginAbort());
        Assert.False(lifetime.Complete(MacDialogSheetLifetime.FirstButtonResponse, (IntPtr)0x300,
            _ => throw new InvalidOperationException("Should not complete after abandon"),
            (_, _, _) => throw new InvalidOperationException("Should not schedule cleanup after abandon")));

        cts.Cancel();
        Assert.Equal(0, tokenCallbacks);
    }

    [Fact]
    public void Mac_sheet_set_cancellation_after_complete_or_abandon_unregisters_immediately()
    {
        using var cts1 = new CancellationTokenSource();
        var completedLifetime = new MacDialogSheetLifetime((IntPtr)0x100, (IntPtr)0x200,
            new[] { MessageBoxResult.Ok }, MessageBoxResult.None);
        completedLifetime.Complete(MacDialogSheetLifetime.FirstButtonResponse, (IntPtr)0x300, _ => { }, (_, _, _) => { });
        int callbacks1 = 0;
        completedLifetime.SetCancellation(cts1.Token.Register(() => callbacks1++));
        cts1.Cancel();
        Assert.Equal(0, callbacks1);

        using var cts2 = new CancellationTokenSource();
        var abandonedLifetime = new MacDialogSheetLifetime((IntPtr)0x100, (IntPtr)0x200,
            new[] { MessageBoxResult.Ok }, MessageBoxResult.None);
        abandonedLifetime.Abandon();
        int callbacks2 = 0;
        abandonedLifetime.SetCancellation(cts2.Token.Register(() => callbacks2++));
        cts2.Cancel();
        Assert.Equal(0, callbacks2);
    }

    [Fact]
    public void Mac_sheet_complete_still_schedules_deferred_release_when_set_result_throws()
    {
        var alert = (IntPtr)0x100;
        var window = (IntPtr)0x200;
        var block = (IntPtr)0x300;
        var lifetime = new MacDialogSheetLifetime(alert, window,
            new[] { MessageBoxResult.Ok }, MessageBoxResult.None);
        IntPtr releasedAlert = IntPtr.Zero;
        IntPtr releasedWindow = IntPtr.Zero;
        IntPtr releasedBlock = IntPtr.Zero;

        Assert.Throws<InvalidOperationException>(() =>
            lifetime.Complete(MacDialogSheetLifetime.FirstButtonResponse, block,
                _ => throw new InvalidOperationException("boom"),
                (a, w, b) =>
                {
                    releasedAlert = a;
                    releasedWindow = w;
                    releasedBlock = b;
                }));

        Assert.Equal(alert, releasedAlert);
        Assert.Equal(window, releasedWindow);
        Assert.Equal(block, releasedBlock);
        Assert.False(lifetime.TryBeginAbort());
    }

    // ------------------------------------------------------------ Windows 分享（WinRT DataTransferManager）

    /// <summary>WinRT 参数化接口 IID：UUID v5，命名空间 11f47ad5-7b73-42c0-abae-878b1e16adee，SHA-1 覆盖 UTF-8 签名。</summary>
    static Guid PinterfaceIid(string signature)
    {
        byte[] ns = { 0x11, 0xf4, 0x7a, 0xd5, 0x7b, 0x73, 0x42, 0xc0, 0xab, 0xae, 0x87, 0x8b, 0x1e, 0x16, 0xad, 0xee };
        byte[] data = ns.Concat(System.Text.Encoding.UTF8.GetBytes(signature)).ToArray();
        byte[] h = System.Security.Cryptography.SHA1.HashData(data)[..16];
        h[6] = (byte)((h[6] & 0x0f) | 0x50);
        h[8] = (byte)((h[8] & 0x3f) | 0x80);
        return new Guid(h, bigEndian: true);
    }

    [Fact]
    public void Share_handler_iid_matches_the_winrt_signature()
    {
        // 先用 SDK 里公开的已知 IID 校验算法本身
        Assert.Equal(new Guid("e2fcc7c1-3bfc-5a0b-b2b0-72e769d1cb7e"), PinterfaceIid("pinterface({faa585ea-6214-4217-afda-7f46de5869b3};string)")); // IIterable<String>
        Assert.Equal(new Guid("cdb5efb3-5788-509d-9be1-71ccb8a3362a"), PinterfaceIid("pinterface({9fc2b0bb-e446-44e2-aa61-9cab8f636af2};b1)")); // IAsyncOperation<Boolean>
        Assert.Equal(PinterfaceIid(Win32ShareLogic.DataRequestedHandlerSignature), Win32ShareLogic.DataRequestedHandlerIid);
    }

    [Fact]
    public void Share_accepts_text_or_links_but_not_files_alone()
    {
        Assert.False(Win32ShareLogic.CanShare(null));
        Assert.False(Win32ShareLogic.CanShare(new ShareRequest()));
        Assert.True(Win32ShareLogic.CanShare(new ShareRequest { Text = "hi" }));
        Assert.True(Win32ShareLogic.CanShare(new ShareRequest { Uri = new Uri("https://example.com") }));
    }

    [Theory]
    [InlineData(" Report ", null, null, "Report")]
    [InlineData(null, "https://docs.example.com/a", "body", "docs.example.com")]
    [InlineData(null, null, "first line\nsecond", "first line")]
    [InlineData("", null, null, "Share")]
    public void Share_title_falls_back_to_host_then_first_line(string? title, string? uri, string? text, string expected)
    {
        var request = new ShareRequest { Title = title, Text = text, Uri = uri is null ? null : new Uri(uri) };
        Assert.Equal(expected, Win32ShareLogic.Title(request));
    }

    [Fact]
    public void Share_title_truncates_long_text()
    {
        string title = Win32ShareLogic.Title(new ShareRequest { Text = new string('a', 200) });
        Assert.Equal(60, title.Length);
        Assert.EndsWith("…", title);
    }
}
