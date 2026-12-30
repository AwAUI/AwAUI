using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Win32;

namespace AwAUI.Platform.UnitTests;

/// <summary>
/// Win32 系统通知回归测试（#319）：
/// 未打包应用 AUMID / DisplayName / CustomActivator CLSID 规则、WinRT 参数化 IID 与 vtable 槽位、
/// 手写 COM（IClassFactory / INotificationActivationCallback / TypedEventHandler）协议与 Toast 事件去重状态机。
/// </summary>
public unsafe class Win32NotificationTests
{
    static readonly Guid WinRtPinterfaceNamespace = new("11f47ad5-7b73-42c0-abae-878b1e16adee");

    static Guid ComputeWinRtPinterfaceIid(string signature)
    {
        byte[] ns = WinRtPinterfaceNamespace.ToByteArray(bigEndian: true);
        byte[] sig = Encoding.UTF8.GetBytes(signature);
        byte[] data = new byte[ns.Length + sig.Length];
        Buffer.BlockCopy(ns, 0, data, 0, ns.Length);
        Buffer.BlockCopy(sig, 0, data, ns.Length, sig.Length);
        byte[] hash = SHA1.HashData(data);
        byte[] guid = new byte[16];
        Buffer.BlockCopy(hash, 0, guid, 0, 16);
        guid[6] = (byte)((guid[6] & 0x0F) | 0x50);
        guid[8] = (byte)((guid[8] & 0x3F) | 0x80);
        return new Guid(guid, bigEndian: true);
    }

    // ------------------------------------------------------------ WinRT IIDs & vtable slots (#319-2, #319-3)

    [Fact]
    public void Toast_event_handler_iids_match_winrt_parameterized_signatures()
    {
        Assert.Equal(ComputeWinRtPinterfaceIid(Win32NotificationLogic.ToastActivatedHandlerSignature), Win32NotificationLogic.IID_ToastActivatedHandler);
        Assert.Equal(ComputeWinRtPinterfaceIid(Win32NotificationLogic.ToastDismissedHandlerSignature), Win32NotificationLogic.IID_ToastDismissedHandler);
        Assert.Equal(ComputeWinRtPinterfaceIid(Win32NotificationLogic.ToastFailedHandlerSignature), Win32NotificationLogic.IID_ToastFailedHandler);
    }

    [Fact]
    public void Toast_history_and_notification_vtable_slots_match_windows_ui_winmd()
    {
        // #319 问题 3：IToastNotificationHistory::Remove(tag, group, applicationId) 在槽位 8，不是槽位 10（槽位 10 是 Remove(tag)）
        Assert.Equal(8, Win32NotificationLogic.SlotHistoryRemoveGroupedTagWithId);
        Assert.Equal(9, Win32NotificationLogic.SlotHistoryRemoveGroupedTag);
        Assert.Equal(11, Win32NotificationLogic.SlotHistoryClear);
        Assert.Equal(12, Win32NotificationLogic.SlotHistoryClearWithId);

        // IToastNotificationManagerStatics
        Assert.Equal(6, Win32NotificationLogic.SlotCreateToastNotifier);
        Assert.Equal(7, Win32NotificationLogic.SlotCreateToastNotifierWithId);

        // IToastNotification 事件槽位
        Assert.Equal(9, Win32NotificationLogic.SlotToastAddDismissed);
        Assert.Equal(10, Win32NotificationLogic.SlotToastRemoveDismissed);
        Assert.Equal(11, Win32NotificationLogic.SlotToastAddActivated);
        Assert.Equal(12, Win32NotificationLogic.SlotToastRemoveActivated);
        Assert.Equal(13, Win32NotificationLogic.SlotToastAddFailed);
        Assert.Equal(14, Win32NotificationLogic.SlotToastRemoveFailed);
    }

    // ------------------------------------------------------------ AUMID / DisplayName / CLSID (#319-1)

    [Fact]
    public void Aumid_resolution_prefers_override_then_packaged_then_process_then_desktop_app_id()
    {
        Assert.Equal(("custom.id", false), Win32NotificationLogic.ResolveAumid("custom.id", "Pkg!App", "Proc.Id", "com.desktop.app", "Fallback"));
        Assert.Equal(("Pkg!App", true), Win32NotificationLogic.ResolveAumid(null, "Pkg!App", "Proc.Id", "com.desktop.app", "Fallback"));
        Assert.Equal(("Proc.Id", false), Win32NotificationLogic.ResolveAumid(null, null, "Proc.Id", "com.desktop.app", "Fallback"));
        Assert.Equal(("com.desktop.app", false), Win32NotificationLogic.ResolveAumid(null, null, null, "com.desktop.app", "Fallback"));
        Assert.Equal(("Fallback", false), Win32NotificationLogic.ResolveAumid(null, null, null, null, "Fallback"));
        Assert.Equal((Win32NotificationLogic.DefaultAumid, false), Win32NotificationLogic.ResolveAumid(null, null, null, null, "   "));
    }

    [Theory]
    [InlineData("com.example.myapp", "com.example.myapp")]
    [InlineData("  MyApp  ", "MyApp")]
    [InlineData(@"Acme\My App/v1", "Acme.My.App.v1")]
    [InlineData("   ", "AwAUI.App")]
    [InlineData("///\\\\\\", "AwAUI.App")]
    public void Sanitize_aumid_strips_invalid_registry_characters_and_preserves_valid_ids(string input, string expected)
    {
        Assert.Equal(expected, Win32NotificationLogic.SanitizeAumid(input));
    }

    [Fact]
    public void Sanitize_aumid_truncates_to_128_characters()
    {
        string longId = new string('a', 200);
        string sanitized = Win32NotificationLogic.SanitizeAumid(longId);
        Assert.Equal(Win32NotificationLogic.MaxAumidChars, sanitized.Length);
    }

    [Fact]
    public void Aumid_registry_subkey_uses_hkcu_app_user_model_id_path()
    {
        Assert.Equal(@"Software\Classes\AppUserModelId\com.example.demo", Win32NotificationLogic.AumidRegistrySubKey("com.example.demo"));
    }

    [Fact]
    public void Display_name_resolution_distinguishes_explicit_configuration_from_fallback()
    {
        Assert.Equal(("Override Name", true), Win32NotificationLogic.ResolveDisplayName(" Override Name ", "Desktop Name", "AsmName", "com.app"));
        Assert.Equal(("Desktop Name", true), Win32NotificationLogic.ResolveDisplayName(null, " Desktop Name ", "AsmName", "com.app"));
        Assert.Equal(("AsmName", false), Win32NotificationLogic.ResolveDisplayName(null, null, " AsmName ", "com.app"));
        Assert.Equal(("com.app", false), Win32NotificationLogic.ResolveDisplayName(null, null, null, "com.app"));
    }

    [Fact]
    public void Activator_clsid_is_deterministic_case_insensitive_and_unique_per_aumid()
    {
        Guid a1 = Win32NotificationLogic.ComputeActivatorClsid("com.example.Alpha");
        Guid a2 = Win32NotificationLogic.ComputeActivatorClsid("COM.EXAMPLE.ALPHA");
        Guid b = Win32NotificationLogic.ComputeActivatorClsid("com.example.Beta");

        Assert.Equal(a1, a2);
        Assert.NotEqual(Guid.Empty, a1);
        Assert.NotEqual(a1, b);

        // RFC 4122 UUID v5 版本位与变体位校验
        byte[] bytes = a1.ToByteArray(bigEndian: true);
        Assert.Equal(0x50, bytes[6] & 0xF0);
        Assert.Equal(0x80, bytes[8] & 0xC0);

        string formatted = Win32NotificationLogic.FormatClsid(a1);
        Assert.StartsWith("{", formatted);
        Assert.EndsWith("}", formatted);
        Assert.Equal(formatted.ToUpperInvariant(), formatted);
    }

    // ------------------------------------------------------------ Toast XML / args / dismissal mapping

    [Fact]
    public void Launch_and_action_arguments_round_trip_including_special_characters()
    {
        string bodyArgs = Win32NotificationLogic.BuildLaunchArguments("notif/1&2=3");
        Assert.Equal(("notif/1&2=3", (string?)null), Win32NotificationLogic.ParseActivationArguments(bodyArgs));

        string actionArgs = Win32NotificationLogic.BuildLaunchArguments("test-1", "save&close=1");
        Assert.Equal(("test-1", "save&close=1"), Win32NotificationLogic.ParseActivationArguments(actionArgs));

        Assert.Equal((string.Empty, (string?)null), Win32NotificationLogic.ParseActivationArguments(null));
        Assert.Equal((string.Empty, (string?)null), Win32NotificationLogic.ParseActivationArguments("other:id=1"));
    }

    [Fact]
    public void Toast_xml_escapes_content_and_limits_actions_to_five()
    {
        var req = new NotificationRequest
        {
            Title = "A & B <C>",
            Subtitle = "Sub \"1\"",
            Body = "Line '2'",
            Urgency = NotificationUrgency.Critical,
            Silent = true,
        };
        for (int i = 0; i < 7; i++)
            req.Actions.Add(new NotificationAction($"act-{i}", $"Button {i}"));

        string xml = Win32NotificationLogic.BuildToastXml("id-1", req, "file:///C:/icon.bmp");
        Assert.Contains("launch=\"awaui:id=id-1\"", xml);
        Assert.Contains("scenario=\"reminder\"", xml);
        Assert.Contains("<text>A &amp; B &lt;C&gt;</text>", xml);
        Assert.Contains("<text>Sub &quot;1&quot;</text>", xml);
        Assert.Contains("<text>Line &apos;2&apos;</text>", xml);
        Assert.Contains("placement=\"appLogoOverride\" src=\"file:///C:/icon.bmp\"", xml);
        Assert.Contains("<audio silent=\"true\"/>", xml);
        Assert.Contains("arguments=\"awaui:id=id-1&amp;action=act-4\"", xml);
        Assert.DoesNotContain("act-5", xml);
    }

    [Theory]
    [InlineData(0, NotificationDismissReason.User)]
    [InlineData(1, NotificationDismissReason.Programmatic)]
    [InlineData(2, NotificationDismissReason.Expired)]
    [InlineData(99, NotificationDismissReason.Unknown)]
    public void Maps_winrt_toast_dismissal_reason(int raw, NotificationDismissReason expected)
    {
        Assert.Equal(expected, Win32NotificationLogic.MapToastDismissalReason(raw));
    }

    [Fact]
    public void Encode_bmp32_produces_valid_top_down_bgra_bitmap()
    {
        using var bmp = new Bitmap(new PixelSize(2, 1), PixelFormat.Rgba8888);
        var row = bmp.GetRow(0);
        // 像素 0：不透明 RGBA(10, 20, 30, 255)
        row[0] = 10; row[1] = 20; row[2] = 30; row[3] = 255;
        // 像素 1：半透明预乘 RGBA(20, 30, 40, 128)
        row[4] = 20; row[5] = 30; row[6] = 40; row[7] = 128;

        byte[] data = Win32NotificationLogic.EncodeBmp32(bmp);
        Assert.Equal(54 + 8, data.Length);
        Assert.Equal((byte)'B', data[0]);
        Assert.Equal((byte)'M', data[1]);
        // 第 0 个像素（BGRA）
        Assert.Equal(30, data[54]);
        Assert.Equal(20, data[55]);
        Assert.Equal(10, data[56]);
        Assert.Equal(255, data[57]);
    }

    // ------------------------------------------------------------ 手写 COM vtable 协议验证 (#319-2)

    [Fact]
    public void Activator_class_factory_implements_iclassfactory_and_dispatches_activate()
    {
        string? receivedAumid = null;
        string? receivedArgs = null;
        IntPtr factory = Win32NotificationComObjects.CreateActivatorClassFactory((aumid, args) =>
        {
            receivedAumid = aumid;
            receivedArgs = args;
        });

        try
        {
            var qi = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(IntPtr**)factory)[0];
            var addRef = (delegate* unmanaged[Stdcall]<IntPtr, uint>)(*(IntPtr**)factory)[1];
            var release = (delegate* unmanaged[Stdcall]<IntPtr, uint>)(*(IntPtr**)factory)[2];
            var createInstance = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)(*(IntPtr**)factory)[3];
            var lockServer = (delegate* unmanaged[Stdcall]<IntPtr, int, int>)(*(IntPtr**)factory)[4];

            // QueryInterface 支持 IUnknown 和 IClassFactory，拒绝未知 IID 与空指针
            Guid iidFactory = Win32NotificationLogic.IID_IClassFactory;
            Guid iidUnknown = Win32NotificationLogic.IID_IUnknown;
            Guid iidOther = Guid.NewGuid();
            IntPtr queried = IntPtr.Zero;

            Assert.Equal(Win32NotificationComObjects.E_POINTER, qi(factory, &iidFactory, null));
            Assert.Equal(Win32NotificationComObjects.S_OK, qi(factory, &iidFactory, &queried));
            Assert.Equal(factory, queried);
            Assert.Equal(1u, release(queried));

            Assert.Equal(Win32NotificationComObjects.S_OK, qi(factory, &iidUnknown, &queried));
            Assert.Equal(factory, queried);
            Assert.Equal(1u, release(queried));

            Assert.Equal(Win32NotificationComObjects.E_NOINTERFACE, qi(factory, &iidOther, &queried));
            Assert.Equal(IntPtr.Zero, queried);

            // LockServer 返回 S_OK
            Assert.Equal(Win32NotificationComObjects.S_OK, lockServer(factory, 1));
            Assert.Equal(Win32NotificationComObjects.S_OK, lockServer(factory, 0));

            // CreateInstance 拒绝聚合与未知 IID
            Guid iidCallback = Win32NotificationLogic.IID_INotificationActivationCallback;
            IntPtr callback = IntPtr.Zero;
            Assert.Equal(Win32NotificationComObjects.CLASS_E_NOAGGREGATION, createInstance(factory, new IntPtr(1), &iidCallback, &callback));
            Assert.Equal(IntPtr.Zero, callback);
            Assert.Equal(Win32NotificationComObjects.E_NOINTERFACE, createInstance(factory, IntPtr.Zero, &iidOther, &callback));
            Assert.Equal(IntPtr.Zero, callback);

            // CreateInstance 创建 INotificationActivationCallback 并经 Activate 回调 UTF-16 参数
            Assert.Equal(Win32NotificationComObjects.S_OK, createInstance(factory, IntPtr.Zero, &iidCallback, &callback));
            Assert.NotEqual(IntPtr.Zero, callback);

            try
            {
                var cbQi = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(IntPtr**)callback)[0];
                var cbAddRef = (delegate* unmanaged[Stdcall]<IntPtr, uint>)(*(IntPtr**)callback)[1];
                var cbRelease = (delegate* unmanaged[Stdcall]<IntPtr, uint>)(*(IntPtr**)callback)[2];
                var activate = (delegate* unmanaged[Stdcall]<IntPtr, char*, char*, IntPtr, uint, int>)(*(IntPtr**)callback)[3];

                Assert.Equal(2u, cbAddRef(callback));
                Assert.Equal(1u, cbRelease(callback));

                IntPtr cbAgain = IntPtr.Zero;
                Assert.Equal(Win32NotificationComObjects.S_OK, cbQi(callback, &iidCallback, &cbAgain));
                Assert.Equal(callback, cbAgain);
                Assert.Equal(1u, cbRelease(cbAgain));

                fixed (char* pAumid = "com.example.demo")
                fixed (char* pArgs = "awaui:id=test-1&action=save")
                {
                    Assert.Equal(Win32NotificationComObjects.S_OK, activate(callback, pAumid, pArgs, IntPtr.Zero, 0));
                }

                Assert.Equal("com.example.demo", receivedAumid);
                Assert.Equal("awaui:id=test-1&action=save", receivedArgs);
            }
            finally
            {
                var cbRelease = (delegate* unmanaged[Stdcall]<IntPtr, uint>)(*(IntPtr**)callback)[2];
                Assert.Equal(0u, cbRelease(callback));
            }

            Assert.Equal(2u, addRef(factory));
            Assert.Equal(1u, release(factory));
        }
        finally
        {
            var release = (delegate* unmanaged[Stdcall]<IntPtr, uint>)(*(IntPtr**)factory)[2];
            Assert.Equal(0u, release(factory));
        }
    }

    [Fact]
    public void Typed_event_handler_implements_expected_iids_and_invokes_callback()
    {
        IntPtr gotSender = IntPtr.Zero;
        IntPtr gotArgs = IntPtr.Zero;
        Guid targetIid = Win32NotificationLogic.IID_ToastDismissedHandler;
        IntPtr handler = Win32NotificationComObjects.CreateTypedEventHandler(targetIid, (s, a) =>
        {
            gotSender = s;
            gotArgs = a;
        });

        try
        {
            var qi = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(IntPtr**)handler)[0];
            var release = (delegate* unmanaged[Stdcall]<IntPtr, uint>)(*(IntPtr**)handler)[2];
            var invoke = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, int>)(*(IntPtr**)handler)[3];

            Guid iidAgile = Win32NotificationLogic.IID_IAgileObject;
            Guid iidWrong = Win32NotificationLogic.IID_ToastActivatedHandler;
            IntPtr p = IntPtr.Zero;

            Assert.Equal(Win32NotificationComObjects.S_OK, qi(handler, &targetIid, &p));
            Assert.Equal(handler, p);
            Assert.Equal(1u, release(p));

            Assert.Equal(Win32NotificationComObjects.S_OK, qi(handler, &iidAgile, &p));
            Assert.Equal(handler, p);
            Assert.Equal(1u, release(p));

            Assert.Equal(Win32NotificationComObjects.E_NOINTERFACE, qi(handler, &iidWrong, &p));
            Assert.Equal(IntPtr.Zero, p);

            Assert.Equal(Win32NotificationComObjects.S_OK, invoke(handler, new IntPtr(0x1111), new IntPtr(0x2222)));
            Assert.Equal(new IntPtr(0x1111), gotSender);
            Assert.Equal(new IntPtr(0x2222), gotArgs);
        }
        finally
        {
            var release = (delegate* unmanaged[Stdcall]<IntPtr, uint>)(*(IntPtr**)handler)[2];
            Assert.Equal(0u, release(handler));
        }
    }

    // ------------------------------------------------------------ Toast 生命周期与事件去重状态机 (#319-2, #319-3)

    [Fact]
    public void Tracker_deduplicates_com_and_winrt_activations_in_either_order()
    {
        var tracker = new Win32ToastTracker();

        // 顺序 1：COM CustomActivator 先到，WinRT Activated 后到
        long gen1 = tracker.Register("t1", "payload-1");
        var first = tracker.TryActivateFromCom("awaui:id=t1&action=save");
        Assert.NotNull(first);
        Assert.Equal("t1", first!.NotificationId);
        Assert.Equal("save", first.ActionId);
        Assert.Equal("payload-1", first.Payload);
        Assert.Null(tracker.TryActivateFromWinRt("t1", gen1, "awaui:id=t1&action=save"));
        // 激活后不应再触发 Dismissed
        Assert.Null(tracker.TryDismissFromWinRt("t1", gen1, NotificationDismissReason.User));

        // 顺序 2：WinRT Activated 先到，COM CustomActivator 后到
        long gen2 = tracker.Register("t2", "payload-2");
        var second = tracker.TryActivateFromWinRt("t2", gen2, "awaui:id=t2");
        Assert.NotNull(second);
        Assert.Equal("t2", second!.NotificationId);
        Assert.Null(second.ActionId);
        Assert.Equal("payload-2", second.Payload);
        Assert.Null(tracker.TryActivateFromCom("awaui:id=t2"));
    }

    [Fact]
    public void Tracker_preserves_payload_when_banner_times_out_and_is_clicked_in_action_center()
    {
        var tracker = new Win32ToastTracker();
        long gen = tracker.Register("mail-7", "inbox/7");

        // 横幅超时滑入操作中心
        var expired = tracker.TryDismissFromWinRt("mail-7", gen, NotificationDismissReason.Expired);
        Assert.NotNull(expired);
        Assert.Equal(NotificationDismissReason.Expired, expired!.Reason);

        // 用户随后在操作中心点击该通知按钮：通过 COM CustomActivator 唤醒，仍应找回 Payload
        var activated = tracker.TryActivateFromCom("awaui:id=mail-7&action=reply");
        Assert.NotNull(activated);
        Assert.Equal("mail-7", activated!.NotificationId);
        Assert.Equal("reply", activated.ActionId);
        Assert.Equal("inbox/7", activated.Payload);
    }

    [Fact]
    public void Tracker_allows_com_activation_for_previous_session_toast_and_ignores_foreign_args()
    {
        var tracker = new Win32ToastTracker();

        var fromPreviousRun = tracker.TryActivateFromCom("awaui:id=old-toast&action=open");
        Assert.NotNull(fromPreviousRun);
        Assert.Equal("old-toast", fromPreviousRun!.NotificationId);
        Assert.Equal("open", fromPreviousRun.ActionId);
        Assert.Null(fromPreviousRun.Payload);

        Assert.Null(tracker.TryActivateFromCom("not-awaui"));
        Assert.Null(tracker.TryActivateFromCom(null));
    }

    [Fact]
    public void Tracker_isolates_generations_on_update_by_id_and_handles_close_and_clear_all()
    {
        var tracker = new Win32ToastTracker();
        long gen1 = tracker.Register("dl", "v1");
        long gen2 = tracker.Register("dl", "v2");

        // 旧代际延迟回调被忽略
        Assert.Null(tracker.TryDismissFromWinRt("dl", gen1, NotificationDismissReason.Programmatic));
        Assert.Null(tracker.TryActivateFromWinRt("dl", gen1, "awaui:id=dl"));

        // CloseAsync 主动关闭发一次 Programmatic，重复关闭与迟到的 WinRT ApplicationHidden 均不再重复
        var closed = tracker.TryDismissProgrammatic("dl");
        Assert.NotNull(closed);
        Assert.Equal(("dl", NotificationDismissReason.Programmatic), (closed!.NotificationId, closed.Reason));
        Assert.Null(tracker.TryDismissProgrammatic("dl"));
        Assert.Null(tracker.TryDismissFromWinRt("dl", gen2, NotificationDismissReason.Programmatic));

        // ClearAll 只为尚未激活/关闭的通知发 Programmatic
        long gA = tracker.Register("a", null);
        long gB = tracker.Register("b", null);
        long gC = tracker.Register("c", null);
        _ = tracker.TryActivateFromWinRt("b", gB, "awaui:id=b");
        _ = tracker.TryDismissFromWinRt("c", gC, NotificationDismissReason.Expired);

        var cleared = tracker.ClearAll();
        var onlyA = Assert.Single(cleared);
        Assert.Equal("a", onlyA.NotificationId);
        Assert.Equal(NotificationDismissReason.Programmatic, onlyA.Reason);
        Assert.Equal(0, tracker.TrackedCount);
        Assert.Null(tracker.TryDismissFromWinRt("a", gA, NotificationDismissReason.User));
    }

    // ------------------------------------------------------------ DesktopServices 公开配置

    [Fact]
    public void Desktop_services_stores_and_resets_display_name_and_icon_uri()
    {
        DesktopServices.ResetForTesting();
        try
        {
            Assert.Null(DesktopServices.AppDisplayName);
            Assert.Null(DesktopServices.AppIconUri);

            DesktopServices.AppId = "com.example.notifs";
            DesktopServices.AppDisplayName = "  Example App  ";
            DesktopServices.AppIconUri = @"  C:\App\icon.png  ";

            Assert.Equal("com.example.notifs", DesktopServices.AppId);
            Assert.Equal("Example App", DesktopServices.AppDisplayName);
            Assert.Equal(@"C:\App\icon.png", DesktopServices.AppIconUri);

            DesktopServices.AppDisplayName = "   ";
            DesktopServices.AppIconUri = "";
            Assert.Null(DesktopServices.AppDisplayName);
            Assert.Null(DesktopServices.AppIconUri);
        }
        finally
        {
            DesktopServices.ResetForTesting();
        }
    }
}
