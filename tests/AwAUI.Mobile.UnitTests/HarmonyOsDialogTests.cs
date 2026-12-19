using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using AwAUI.HarmonyOS;
using AwAUI.HarmonyOS.Interop;
using AwAUI.Platform;

namespace AwAUI.Mobile.UnitTests;

/// <summary>鸿蒙原生消息框：经模拟宿主桥验证请求 JSON、按钮顺序、结果 / 关闭映射、取消与 HostShell 契约。</summary>
public class HarmonyOsDialogTests
{
    sealed class DialogMockHostBridge : OhosHostBridge
    {
        public bool Supported { get; set; } = true;
        public bool ShowResult { get; set; } = true;
        public List<OhosMessageBoxRequest> Shown { get; } = new();
        public List<int> Dismissed { get; } = new();

        public override bool SupportsMessageBox => Supported;

        public override bool ShowMessageBox(OhosMessageBoxRequest request)
        {
            Shown.Add(request);
            return ShowResult;
        }

        public override void DismissMessageBox(int requestId) => Dismissed.Add(requestId);
    }

    [Fact]
    public async Task Default_bridge_reports_dialogs_unsupported()
    {
        using var platform = new OhosPlatform(new DefaultOhosHostBridge(), 1080, 2340, 3.0);
        Assert.Same(platform.DialogService, platform.GetService<DialogService>());
        Assert.False(platform.DialogService.IsSupported);
        Assert.Equal(MessageBoxResult.Unsupported, await platform.DialogService.ShowMessageAsync("x"));
    }

    [Fact]
    public async Task Destructive_confirm_is_last_with_warning_and_cancel_is_primary()
    {
        var bridge = new DialogMockHostBridge();
        using var platform = new OhosPlatform(bridge, 1080, 2340, 3.0);
        var service = platform.DialogService;
        Assert.True(service.IsSupported);

        var task = service.ConfirmAsync("删除 \"a.txt\"？", "此操作不可撤销\n第二行", confirm: "删除", destructive: true);
        var request = Assert.Single(bridge.Shown);
        Assert.Equal(2, request.Buttons.Count);
        Assert.Equal(("", MessageBoxResult.Cancel, false, true),
            (request.Buttons[0].Text, request.Buttons[0].Role, request.Buttons[0].IsDestructive, request.Buttons[0].IsPrimary));
        Assert.Equal(("删除", MessageBoxResult.Ok, true, false),
            (request.Buttons[1].Text, request.Buttons[1].Role, request.Buttons[1].IsDestructive, request.Buttons[1].IsPrimary));

        using (var json = JsonDocument.Parse(request.ToJson()))
        {
            var root = json.RootElement;
            Assert.Equal(request.RequestId, root.GetProperty("requestId").GetInt32());
            Assert.Equal("删除 \"a.txt\"？", root.GetProperty("title").GetString());
            Assert.Equal("此操作不可撤销\n第二行", root.GetProperty("message").GetString());
            Assert.Equal((int)MessageBoxKind.Warning, root.GetProperty("kind").GetInt32());
            var buttons = root.GetProperty("buttons");
            Assert.Equal("cancel", buttons[0].GetProperty("role").GetString());
            Assert.Equal("", buttons[0].GetProperty("text").GetString());
            Assert.True(buttons[0].GetProperty("primary").GetBoolean());
            Assert.Equal("ok", buttons[1].GetProperty("role").GetString());
            Assert.True(buttons[1].GetProperty("destructive").GetBoolean());
        }

        Assert.True(service.HandleResult(request.RequestId, 1));
        Assert.True(await task);
        Assert.False(service.HandleResult(request.RequestId, 0)); // 已结束的请求不再接受结果
    }

    [Theory]
    [InlineData(MessageBoxButtons.YesNoCancel, 0, MessageBoxResult.Cancel)]
    [InlineData(MessageBoxButtons.YesNoCancel, 1, MessageBoxResult.No)]
    [InlineData(MessageBoxButtons.YesNoCancel, 2, MessageBoxResult.Yes)]
    [InlineData(MessageBoxButtons.YesNo, OhosDialogService.DismissedIndex, MessageBoxResult.Cancel)]
    [InlineData(MessageBoxButtons.Ok, OhosDialogService.DismissedIndex, MessageBoxResult.None)]
    [InlineData(MessageBoxButtons.Ok, 7, MessageBoxResult.None)]
    public async Task Button_index_and_dismiss_map_through_the_layout(MessageBoxButtons buttons, int index, MessageBoxResult expected)
    {
        var bridge = new DialogMockHostBridge();
        using var platform = new OhosPlatform(bridge, 1080, 2340, 3.0);
        var task = platform.DialogService.ShowAsync(new MessageBoxOptions { Title = "t", Buttons = buttons });
        var request = Assert.Single(bridge.Shown);
        Assert.Equal(request.Buttons.Count - 1, IndexOfPrimary(request)); // 非破坏性：确认按钮（最右）为默认按钮
        Assert.True(platform.DialogService.HandleResult(request.RequestId, index));
        Assert.Equal(expected, await task);
    }

    [Fact]
    public async Task Host_refusing_to_show_yields_unsupported()
    {
        var bridge = new DialogMockHostBridge { ShowResult = false };
        using var platform = new OhosPlatform(bridge, 1080, 2340, 3.0);
        Assert.Equal(MessageBoxResult.Unsupported, await platform.DialogService.ShowMessageAsync("x"));
        Assert.False(platform.DialogService.HandleResult(bridge.Shown[0].RequestId, 0));
    }

    [Fact]
    public async Task Cancellation_ends_the_wait_asks_the_host_to_dismiss_and_drops_late_results()
    {
        var bridge = new DialogMockHostBridge();
        using var platform = new OhosPlatform(bridge, 1080, 2340, 3.0);
        using var cts = new CancellationTokenSource();
        var task = platform.DialogService.ShowAsync(new MessageBoxOptions { Title = "t", Buttons = MessageBoxButtons.OkCancel }, cts.Token);
        int requestId = Assert.Single(bridge.Shown).RequestId;

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        platform.DrainDispatcher();
        Assert.Equal(new[] { requestId }, bridge.Dismissed);
        Assert.False(platform.DialogService.HandleResult(requestId, 1));
    }

    [Fact]
    public async Task Disposing_the_platform_completes_pending_dialogs_as_dismissed()
    {
        var bridge = new DialogMockHostBridge();
        var platform = new OhosPlatform(bridge, 1080, 2340, 3.0);
        var task = platform.DialogService.ShowAsync(new MessageBoxOptions { Title = "t", Buttons = MessageBoxButtons.OkCancel });
        platform.Dispose();
        Assert.Equal(MessageBoxResult.Cancel, await task);
    }

    // HostShell 与 awaui-harmony-app 模板的 App/（同一份代码）都必须实现消息框契约
    [Theory]
    [InlineData("src/Mobile/AwAUI.HarmonyOS/HostShell/cpp/awaui_ohos_napi.cpp", "src/Mobile/AwAUI.HarmonyOS/HostShell/ets/EntryAbility.ets")]
    [InlineData("templates/awaui-harmony-app/App/entry/src/main/cpp/awaui_ohos_napi.cpp", "templates/awaui-harmony-app/App/entry/src/main/ets/entryability/EntryAbility.ets")]
    public void Host_napi_and_arkts_implement_the_message_box_contract(string cppPath, string etsPath)
    {
        var export = typeof(OhosDialogExports).GetMethod(nameof(OhosDialogExports.MessageBoxClosed))!;
        string entryPoint = export.GetCustomAttribute<UnmanagedCallersOnlyAttribute>()!.EntryPoint!;
        Assert.Equal("awaui_ohos_message_box_result", entryPoint);

        string root = FindRepoRoot();
        string cpp = File.ReadAllText(Path.Combine(root, cppPath)).ReplaceLineEndings("\n");
        Assert.Contains($"uint8_t {entryPoint}(int32_t requestId, int32_t buttonIndex);", cpp);
        Assert.Contains("uint8_t (*ShowMessageBox)(const char* jsonUtf8, int32_t jsonLen);", cpp);
        Assert.Contains("void (*DismissMessageBox)(int32_t requestId);", cpp);
        // 追加字段必须位于结构体末尾，既有字段偏移不变
        int structEnd = cpp.IndexOf("};", cpp.IndexOf("struct OhosHostCallbacks {", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.True(cpp.IndexOf("void (*DismissMessageBox)", StringComparison.Ordinal) < structEnd);
        Assert.True(cpp.IndexOf("void (*CancelAllNotifications)();", StringComparison.Ordinal) < cpp.IndexOf("uint8_t (*ShowMessageBox)", StringComparison.Ordinal));
        Assert.Contains("\"showMessageBox\"", cpp);
        Assert.Contains("\"dismissMessageBox\"", cpp);
        Assert.Contains("{ \"onMessageBoxResult\", nullptr, OnMessageBoxResult,", cpp);

        string ets = File.ReadAllText(Path.Combine(root, etsPath)).ReplaceLineEndings("\n");
        Assert.Contains("showMessageBox: (json: string): boolean =>", ets);
        Assert.Contains("dismissMessageBox: (_requestId: number) =>", ets);
        Assert.Contains("awaui.onMessageBoxResult(requestId, response.index)", ets);
        Assert.Contains($"const MESSAGE_BOX_DISMISSED = {OhosDialogService.DismissedIndex};", ets);
    }

    static int IndexOfPrimary(OhosMessageBoxRequest request)
    {
        for (int i = 0; i < request.Buttons.Count; i++)
            if (request.Buttons[i].IsPrimary) return i;
        return -1;
    }

    static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "AwAUI.slnx")))
                return dir.FullName;
        }
        throw new DirectoryNotFoundException("Repository root (AwAUI.slnx) not found above " + AppContext.BaseDirectory);
    }
}
