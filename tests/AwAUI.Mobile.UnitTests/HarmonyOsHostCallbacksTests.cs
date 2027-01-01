using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using AwAUI.HarmonyOS;
using AwAUI.HarmonyOS.Interop;
using AwAUI.Platform;

namespace AwAUI.Mobile.UnitTests;

/// <summary>
/// HostShell / 项目模板宿主的 C ABI 契约：C# <see cref="OhosHostCallbacks"/> 与 C++ 结构体逐字段一致、C++ 引用的导出函数都存在、
/// 模板 App/ 与 HostShell 逐字节相同、d.ts 与 NAPI 导出一致；<see cref="OhosHostCallbacksBridge"/> 经真实函数指针路由宿主服务。
/// </summary>
[Collection(nameof(OhosAppBuilderCollection))]
public unsafe class HarmonyOsHostCallbacksTests
{
    static string Root => FindRepoRoot();
    static string HostShell => Path.Combine(Root, "src", "Mobile", "AwAUI.HarmonyOS", "HostShell");
    static string TemplateMain => Path.Combine(Root, "templates", "awaui-harmony-app", "App", "entry", "src", "main");

    // HostShell 文件 → 模板 App/entry/src/main 下的对应位置
    public static TheoryData<string, string> SharedHostFiles => new()
    {
        { "cpp/awaui_ohos_napi.cpp", "cpp/awaui_ohos_napi.cpp" },
        { "cpp/CMakeLists.txt", "cpp/CMakeLists.txt" },
        { "cpp/types/libawaui_ohos/index.d.ts", "cpp/types/libawaui_ohos/index.d.ts" },
        { "ets/EntryAbility.ets", "ets/entryability/EntryAbility.ets" },
        { "ets/Index.ets", "ets/pages/Index.ets" },
    };

    [Theory]
    [MemberData(nameof(SharedHostFiles))]
    public void Template_host_is_the_HostShell_code(string hostShellRelative, string templateRelative)
    {
        string source = Path.Combine(HostShell, hostShellRelative);
        string copy = Path.Combine(TemplateMain, templateRelative);
        Assert.True(File.Exists(copy), "模板缺少 " + copy);
        Assert.True(File.ReadAllBytes(source).AsSpan().SequenceEqual(File.ReadAllBytes(copy)),
            $"模板宿主与 HostShell 不一致：修改 HostShell 后执行 cp {source} {copy}");
    }

    [Fact]
    public void Csharp_callbacks_struct_matches_the_cpp_struct_field_by_field()
    {
        var cppFields = ParseCppCallbacks(File.ReadAllText(Path.Combine(HostShell, "cpp", "awaui_ohos_napi.cpp")).ReplaceLineEndings("\n"));
        var csFields = typeof(OhosHostCallbacks)
            .GetFields(BindingFlags.Public | BindingFlags.Instance)
            .OrderBy(f => Marshal.OffsetOf<OhosHostCallbacks>(f.Name).ToInt64())
            .ToArray();

        Assert.Equal(cppFields.Select(f => f.Name), csFields.Select(f => f.Name));
        Assert.Equal(IntPtr.Size * cppFields.Count, Marshal.SizeOf<OhosHostCallbacks>());
        for (int i = 0; i < csFields.Length; i++)
        {
            Type fn = csFields[i].FieldType;
            Assert.True(fn.IsFunctionPointer, csFields[i].Name);
            Assert.True(fn.IsUnmanagedFunctionPointer, csFields[i].Name);
            Assert.Equal(MapCppType(cppFields[i].Return), fn.GetFunctionPointerReturnType());
            Assert.Equal(cppFields[i].Parameters.Select(MapCppType), fn.GetFunctionPointerParameterTypes());
        }
        // 追加顺序：通知在托盘之后，消息框在通知之后
        Assert.Equal("DismissMessageBox", csFields[^1].Name);
    }

    [Fact]
    public void Native_view_slot_layout_matches_the_cpp_layout()
    {
        Assert.Equal(88, Marshal.SizeOf<OhosNativeViewSlotLayoutNative>());
        Assert.Equal(68, Marshal.OffsetOf<OhosNativeViewSlotLayoutNative>(nameof(OhosNativeViewSlotLayoutNative.ZOrder)).ToInt32());
        Assert.Equal(72, Marshal.OffsetOf<OhosNativeViewSlotLayoutNative>(nameof(OhosNativeViewSlotLayoutNative.IsVisible)).ToInt32());
        Assert.Equal(80, Marshal.OffsetOf<OhosNativeViewSlotLayoutNative>(nameof(OhosNativeViewSlotLayoutNative.RenderScale)).ToInt32());
    }

    [Fact]
    public void Every_cpp_import_is_exported_by_AwAUI_HarmonyOS()
    {
        string cpp = File.ReadAllText(Path.Combine(HostShell, "cpp", "awaui_ohos_napi.cpp")).ReplaceLineEndings("\n");
        int start = cpp.IndexOf("extern \"C\" {", StringComparison.Ordinal);
        int end = cpp.IndexOf("\n}\n\nnamespace {", start, StringComparison.Ordinal);
        var imports = Regex.Matches(cpp[start..end], @"\b(awaui_ohos_\w+)\s*\(").Select(m => m.Groups[1].Value).ToHashSet();

        var exports = typeof(OhosPlatform).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
            .Select(m => m.GetCustomAttribute<UnmanagedCallersOnlyAttribute>()?.EntryPoint)
            .Where(e => e is not null)
            .ToHashSet();

        Assert.Contains("awaui_ohos_clipboard_text_result", imports);
        // awaui_ohos_app_init 由应用自己导出（模板的 Native/AppEntry.cs）
        Assert.DoesNotContain(imports, name => name != "awaui_ohos_app_init" && !exports.Contains(name));

        string appEntry = File.ReadAllText(Path.Combine(Root, "templates", "awaui-harmony-app", "Native", "AppEntry.cs")).ReplaceLineEndings("\n");
        Assert.Contains("EntryPoint = \"awaui_ohos_app_init\"", appEntry);
        Assert.Contains("OhosHostCallbacks* callbacks) =>", appEntry);
        Assert.Contains("int32_t awaui_ohos_app_init(int32_t width, int32_t height, double density, OhosHostCallbacks* callbacks);", cpp);
    }

    [Fact]
    public void Dts_declares_every_napi_export_and_handler()
    {
        string cpp = File.ReadAllText(Path.Combine(HostShell, "cpp", "awaui_ohos_napi.cpp")).ReplaceLineEndings("\n");
        string dts = File.ReadAllText(Path.Combine(HostShell, "cpp", "types", "libawaui_ohos", "index.d.ts")).ReplaceLineEndings("\n");
        string ets = File.ReadAllText(Path.Combine(HostShell, "ets", "EntryAbility.ets")).ReplaceLineEndings("\n");

        var napi = Regex.Matches(cpp, @"\{ ""(\w+)"", nullptr, \w+, nullptr").Select(m => m.Groups[1].Value).ToHashSet();
        var declared = Regex.Matches(dts, @"^export const (\w+):", RegexOptions.Multiline).Select(m => m.Groups[1].Value).ToHashSet();
        Assert.Contains("onClipboardText", napi);
        Assert.Equal(napi.OrderBy(n => n), declared.OrderBy(n => n));

        // HostHandlers 接口的键 = EntryAbility.ets registerHostHandlers 对象字面量的键（允许可选属性如 share?:）
        string handlersInterface = Between(dts, "export interface HostHandlers {", "\n}");
        var interfaceKeys = Regex.Matches(handlersInterface, @"^  (\w+)\??:", RegexOptions.Multiline).Select(m => m.Groups[1].Value).ToHashSet();
        string registration = Between(ets, "awaui.registerHostHandlers({", "\n    });");
        var etsKeys = Regex.Matches(registration, @"^      (\w+): \(", RegexOptions.Multiline).Select(m => m.Groups[1].Value).ToHashSet();
        Assert.Equal(interfaceKeys.OrderBy(n => n), etsKeys.OrderBy(n => n));
        Assert.Contains("awaui.onClipboardText(", ets);

        // share 依赖 HMS @hms.collaboration.systemShare：在 d.ts 声明为可选，且 NAPI 按是否注册 share 决定 g_callbacks.Share
        Assert.Contains("  share?: (title: string, text: string, uri: string, filePath: string) => void;", handlersInterface);
        Assert.Contains("g_callbacks.Share = HasJsHandler(env, args[0], \"share\") ? HostShare : nullptr;", cpp);

        // #322：焦点变化桥接（XComponent.onFocus / onBlur -> notifyFocusChanged）与 NDK IME 断连恢复（IME_ERR_DETACHED）
        string indexEts = File.ReadAllText(Path.Combine(HostShell, "ets", "Index.ets")).ReplaceLineEndings("\n");
        Assert.Contains("notifyFocusChanged", napi);
        Assert.Contains("awaui.notifyFocusChanged(true);", indexEts);
        Assert.Contains("awaui.notifyFocusChanged(false);", indexEts);
        Assert.Contains("IME_ERR_DETACHED", cpp);
        Assert.Contains("DiscardDetachedNativeIme();", cpp);
    }

    [Fact]
    public void Showcase_sample_keeps_its_own_consistent_callbacks_struct()
    {
        // HarmonyShowcase 用自己的入口 awaui_ohos_showcase_init 与自己的结构体，与 HostShell 无关；两边仍须逐字段一致
        string sample = Path.Combine(Root, "samples", "HarmonyShowcase");
        var cpp = ParseCppCallbacks(File.ReadAllText(Path.Combine(sample, "App", "entry", "src", "main", "cpp", "awaui_ohos_napi.cpp")).ReplaceLineEndings("\n"));
        string cs = File.ReadAllText(Path.Combine(sample, "Native", "HarmonyShowcaseEntry.cs")).ReplaceLineEndings("\n");
        string csStruct = Between(cs, "public unsafe struct OhosHostCallbacks", "\n}");
        var csFields = Regex.Matches(csStruct, @"public delegate\* unmanaged\[Cdecl\]<([^>]*)> (\w+);")
            .Select(m => (Name: m.Groups[2].Value, Arity: m.Groups[1].Value.Split(',').Length - 1))
            .ToArray();

        Assert.Equal(cpp.Select(f => f.Name), csFields.Select(f => f.Name));
        Assert.Equal(cpp.Select(f => f.Parameters.Count), csFields.Select(f => f.Arity));
    }

    // ---------- OhosHostCallbacksBridge ----------

    static readonly List<string> s_calls = new();
    static int s_wakeups;
    static byte s_showResult = 1;
    static bool s_answerClipboard = true;
    static string? s_clipboard;

    // 宿主回调在「主线程」上直接调用（宿主桥在其他线程时经调度器投递）
    [Fact]
    public async Task Builder_with_host_callbacks_enables_dialogs_clipboard_and_share()
    {
        ResetRecorder();
        try
        {
            var platform = InitBuilderWithRecordingHost();
            var bridge = Assert.IsType<OhosHostCallbacksBridge>(platform.HostBridge);

            // 消息框
            Assert.True(platform.DialogService.IsSupported);
            var confirm = platform.DialogService.ConfirmAsync("删除？", confirm: "删除", destructive: true);
            string json = Assert.Single(s_calls, c => c.StartsWith("dialog:", StringComparison.Ordinal))[7..];
            Assert.Contains("\"title\":\"删除？\"", json);
            int requestId = int.Parse(Regex.Match(json, "\"requestId\":(\\d+)").Groups[1].Value);
            Assert.Equal(1, ReportMessageBoxResult(requestId, 1));
            Assert.True(await confirm);
            // ConfirmAsync 的续延可能在别的线程恢复；宿主在主线程排空调度器，这里同样把当前线程设为主线程
            platform.DrainDispatcher();

            // 剪贴板：写入经 SetClipboardText，读取经 RequestClipboardText → awaui_ohos_clipboard_text_result
            Assert.True(await platform.Clipboard!.SetTextAsync("你好 AwAUI"));
            Assert.Equal("你好 AwAUI", s_clipboard);
            Assert.Equal("你好 AwAUI", await platform.Clipboard.GetTextAsync());
            s_clipboard = null;
            Assert.Null(await platform.Clipboard.GetTextAsync());
            Assert.Equal(2, s_calls.Count(c => c == "clipboard-read"));

            // 分享与链接
            var share = platform.GetService<IShareService>()!;
            Assert.True(share.IsSupported);
            Assert.True(await share.ShareAsync(new ShareRequest { Title = "标题", Text = "正文", Uri = new Uri("https://example.com/") }));
            Assert.Contains("share:标题|正文|https://example.com/|", s_calls);
            Assert.True(await platform.Launcher!.LaunchUriAsync(new Uri("https://example.com/a")));
            Assert.Contains("launch:https://example.com/a", s_calls);

            // 投递到调度器会经 Wakeup 唤醒主线程
            platform.Dispatcher.Post(() => { });
            Assert.True(s_wakeups > 0);
            Assert.False(OhosHostCallbacksBridge.CompletePendingClipboardRead("没有挂起的读取"));
        }
        finally
        {
            OhosAppBuilder.Shutdown();
        }
    }

    [Fact]
    public async Task Clipboard_read_ends_with_null_when_the_host_never_answers()
    {
        ResetRecorder();
        s_answerClipboard = false;
        using var platform = new OhosPlatform(NewBridge(RecordingCallbacks(), TimeSpan.FromMilliseconds(50)));

        var first = platform.Clipboard!.GetTextAsync();
        var second = platform.Clipboard.GetTextAsync();
        Assert.Null(await first);
        Assert.Null(await second);
        Assert.Single(s_calls, "clipboard-read"); // 并发读取合并为一次请求
        Assert.False(OhosHostCallbacksBridge.CompletePendingClipboardRead("超时的无编号回调"));
    }

    [Fact]
    public async Task Missing_callbacks_report_services_as_unsupported()
    {
        using var platform = new OhosPlatform(NewBridge(default));
        Assert.False(platform.DialogService.IsSupported);
        Assert.Equal(MessageBoxResult.Unsupported, await platform.DialogService.ShowMessageAsync("x"));
        Assert.False(await platform.Clipboard!.SetTextAsync("x"));
        Assert.Null(await platform.Clipboard.GetTextAsync());
        Assert.False(platform.GetService<IShareService>()!.IsSupported);
        Assert.False(await platform.GetService<IShareService>()!.ShareAsync(new ShareRequest { Text = "x" }));
        Assert.Equal(NotificationPermission.Unsupported, await platform.HostBridge.GetNotificationPermissionAsync());
    }

    [Fact]
    public async Task Omitting_only_share_callback_disables_share_while_keeping_other_host_services()
    {
        ResetRecorder();
        OhosHostCallbacks callbacks = RecordingCallbacks();
        callbacks.Share = null;
        using var platform = new OhosPlatform(NewBridge(callbacks));

        var share = platform.GetService<IShareService>()!;
        Assert.False(share.IsSupported);
        Assert.False(await share.ShareAsync(new ShareRequest { Title = "标题", Text = "正文" }));

        // 其他宿主服务不受影响（例如剪贴板、链接拉起、消息框）
        Assert.True(platform.DialogService.IsSupported);
        Assert.True(await platform.Clipboard!.SetTextAsync("仅关闭分享"));
        Assert.Equal("仅关闭分享", await platform.Clipboard.GetTextAsync());
        Assert.True(await platform.Launcher!.LaunchUriAsync(new Uri("https://example.com/")));
        Assert.Contains("launch:https://example.com/", s_calls);
    }

    [Fact]
    public async Task Host_refusing_the_message_box_yields_unsupported()
    {
        ResetRecorder();
        s_showResult = 0;
        using var platform = new OhosPlatform(NewBridge(RecordingCallbacks()));
        Assert.True(platform.DialogService.IsSupported);
        Assert.Equal(MessageBoxResult.Unsupported, await platform.DialogService.ShowMessageAsync("x"));
    }

    static OhosPlatform InitBuilderWithRecordingHost()
    {
        OhosHostCallbacks callbacks = RecordingCallbacks();
        OhosPlatform? platform = null;
        int result = OhosAppBuilder.Create().UseSoftwareRenderer().Init(800, 600, 2.0, &callbacks, context =>
        {
            platform = (OhosPlatform)context.Platform;
            return new Probe();
        });
        Assert.True(result == 0, OhosAppBuilder.LastInitError?.ToString());
        return platform!;
    }

    static OhosHostCallbacksBridge NewBridge(OhosHostCallbacks callbacks, TimeSpan? clipboardTimeout = null) =>
        clipboardTimeout is { } timeout
            ? new OhosHostCallbacksBridge(&callbacks) { ClipboardReadTimeout = timeout }
            : new OhosHostCallbacksBridge(&callbacks);

    static byte ReportMessageBoxResult(int requestId, int buttonIndex)
    {
        delegate* unmanaged[Cdecl]<int, int, byte> export = &OhosDialogExports.MessageBoxClosed;
        return export(requestId, buttonIndex);
    }

    static void ResetRecorder()
    {
        s_calls.Clear();
        s_wakeups = 0;
        s_showResult = 1;
        s_answerClipboard = true;
        s_clipboard = null;
    }

    static OhosHostCallbacks RecordingCallbacks() => new()
    {
        Wakeup = &Wakeup,
        ShowMessageBox = &ShowMessageBox,
        SetClipboardText = &SetClipboardText,
        RequestClipboardText = &RequestClipboardText,
        Share = &Share,
        LaunchUri = &LaunchUri,
    };

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void Wakeup() => Interlocked.Increment(ref s_wakeups);

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static byte ShowMessageBox(byte* json, int length)
    {
        s_calls.Add("dialog:" + Encoding.UTF8.GetString(json, length));
        return s_showResult;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void SetClipboardText(byte* utf8, int length) => s_clipboard = Encoding.UTF8.GetString(utf8, length);

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void RequestClipboardText()
    {
        s_calls.Add("clipboard-read");
        if (!s_answerClipboard) return;
        // 与 ArkTS getClipboard → onClipboardText 相同：经导出函数回传
        delegate* unmanaged[Cdecl]<byte*, int, byte, byte> result = &OhosClipboardExports.ClipboardTextResult;
        byte[] text = s_clipboard is null ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(s_clipboard);
        fixed (byte* p = text) result(p, text.Length, s_clipboard is null ? (byte)0 : (byte)1);
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void Share(byte* title, int titleLen, byte* text, int textLen, byte* uri, int uriLen, byte* file, int fileLen) =>
        s_calls.Add("share:" + Utf8(title, titleLen) + "|" + Utf8(text, textLen) + "|" + Utf8(uri, uriLen) + "|" + Utf8(file, fileLen));

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void LaunchUri(byte* utf8, int length) => s_calls.Add("launch:" + Utf8(utf8, length));

    static string Utf8(byte* p, int length) => p == null || length <= 0 ? "" : Encoding.UTF8.GetString(p, length);

    sealed class Probe : AwAUI.UI.Component
    {
        protected override AwAUI.UI.Node Build() => new AwAUI.UI.Div();
    }

    // ---------- C++ 结构体解析 ----------

    sealed record CppField(string Name, string Return, IReadOnlyList<string> Parameters);

    static List<CppField> ParseCppCallbacks(string cpp)
    {
        string body = Between(cpp, "struct OhosHostCallbacks {", "\n};");
        body = Regex.Replace(body, @"//[^\n]*", "");
        var fields = new List<CppField>();
        foreach (Match m in Regex.Matches(body, @"(?<ret>[\w\s\*]+?)\s*\(\s*\*\s*(?<name>\w+)\s*\)\s*\((?<params>[^)]*)\)\s*;"))
        {
            var parameters = m.Groups["params"].Value
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(p => p != "void")
                .Select(p => Regex.Replace(p, @"\s*\b\w+$", "")) // 去掉形参名
                .ToList();
            fields.Add(new CppField(m.Groups["name"].Value, m.Groups["ret"].Value.Trim(), parameters));
        }
        return fields;
    }

    static Type MapCppType(string cppType)
    {
        string t = Regex.Replace(cppType.Replace("const ", "", StringComparison.Ordinal), @"\s+", "");
        return t switch
        {
            "void" => typeof(void),
            "int32_t" => typeof(int),
            "uint8_t" => typeof(byte),
            "int64_t" => typeof(long),
            "float" => typeof(float),
            "double" => typeof(double),
            "char*" or "uint8_t*" => typeof(byte*),
            "OhosNativeViewSlotLayoutNative*" => typeof(OhosNativeViewSlotLayoutNative*),
            _ => throw new InvalidOperationException("未映射的 C++ 类型: " + cppType),
        };
    }

    static string Between(string text, string start, string end)
    {
        int s = text.IndexOf(start, StringComparison.Ordinal);
        Assert.True(s >= 0, "找不到 " + start);
        s += start.Length;
        int e = text.IndexOf(end, s, StringComparison.Ordinal);
        Assert.True(e >= 0, "找不到 " + end);
        return text[s..e];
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
