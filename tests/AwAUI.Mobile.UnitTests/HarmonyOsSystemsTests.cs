using System.Text;
using AwAUI.HarmonyOS;
using AwAUI.HarmonyOS.Interop;
using AwAUI.Platform;

namespace AwAUI.Mobile.UnitTests;

public class HarmonyOsSystemsTests
{
    sealed class DragMockHostBridge : OhosHostBridge
    {
        public bool AllowStartDrag { get; set; } = true;
        public List<OhosDragStartRequest> StartedDrags { get; } = new();

        public override bool StartDragDrop(OhosDragStartRequest request)
        {
            StartedDrags.Add(request);
            return AllowStartDrag;
        }
    }

    sealed class RecordingDragWindowEvents : IWindowEvents, IWindowDragDropEvents
    {
        public List<RawDragEvent> Enters { get; } = new();
        public List<RawDragEvent> Overs { get; } = new();
        public List<RawDragEvent> Drops { get; } = new();
        public int LeaveCount { get; private set; }
        public DragDropEffects NextEnterEffect { get; set; } = DragDropEffects.Copy;
        public DragDropEffects NextOverEffect { get; set; } = DragDropEffects.Copy;
        public DragDropEffects NextDropEffect { get; set; } = DragDropEffects.Copy;

        public void OnFrame(TimeSpan timestamp) { }
        public void OnResized(Size clientSize, double scale) { }
        public void OnPointer(in RawPointerEvent e) { }
        public void OnKey(in RawKeyEvent e) { }
        public void OnTextInput(string text) { }
        public void OnFocusChanged(bool focused) { }
        public bool OnCloseRequested() => true;
        public void OnClosed() { }

        public DragDropEffects OnDragEnter(RawDragEvent e)
        {
            Enters.Add(e);
            return NextEnterEffect;
        }

        public DragDropEffects OnDragOver(RawDragEvent e)
        {
            Overs.Add(e);
            return NextOverEffect;
        }

        public void OnDragLeave() => LeaveCount++;

        public DragDropEffects OnDrop(RawDragEvent e)
        {
            Drops.Add(e);
            return NextDropEffect;
        }
    }

    sealed class NonDragWindowEvents : IWindowEvents
    {
        public void OnFrame(TimeSpan timestamp) { }
        public void OnResized(Size clientSize, double scale) { }
        public void OnPointer(in RawPointerEvent e) { }
        public void OnKey(in RawKeyEvent e) { }
        public void OnTextInput(string text) { }
        public void OnFocusChanged(bool focused) { }
        public bool OnCloseRequested() => true;
        public void OnClosed() { }
    }

    [Fact]
    public void Window_exposes_OhosDragSource_via_property_and_GetFeature()
    {
        using var platform = new OhosPlatform(new DragMockHostBridge());
        var window = (OhosWindow)platform.CreateWindow(new WindowOptions());

        Assert.Same(window.OhosDragSource, window.DragSource);
        Assert.Same(window.OhosDragSource, window.GetFeature<DragSource>());
    }

    [Fact]
    public async Task StartDragAsync_validates_payload_and_resolves_primary_effect_on_completion()
    {
        var bridge = new DragMockHostBridge();
        using var platform = new OhosPlatform(bridge);
        var window = (OhosWindow)platform.CreateWindow(new WindowOptions());
        var drag = window.OhosDragSource;

        await Assert.ThrowsAsync<ArgumentNullException>(() => drag.StartDragAsync(null!, DragDropEffects.Copy));

        // Empty payload or None allowed effects short-circuit without calling host bridge
        Assert.Equal(DragDropEffects.None, await drag.StartDragAsync(new DataTransfer(), DragDropEffects.Copy));
        Assert.Equal(DragDropEffects.None, await drag.StartDragAsync(new DataTransfer { Text = "hi" }, DragDropEffects.None));
        Assert.Empty(bridge.StartedDrags);

        // Host rejects drag start
        bridge.AllowStartDrag = false;
        Assert.Equal(DragDropEffects.None, await drag.StartDragAsync(new DataTransfer { Text = "rejected" }, DragDropEffects.Copy));
        Assert.Single(bridge.StartedDrags);

        // Accepted drag with Copy | Move resolves Copy
        bridge.AllowStartDrag = true;
        var payload = new DataTransfer
        {
            Text = "你好鸿蒙",
            Html = "<b>你好鸿蒙</b>",
            Files = new StorageFile[] { new OhosStorageFile("/data/storage/el2/base/files/doc.pdf") },
        };
        var task1 = drag.StartDragAsync(payload, DragDropEffects.Copy | DragDropEffects.Move);
        Assert.False(task1.IsCompleted);
        Assert.Equal(2, bridge.StartedDrags.Count);
        var req = bridge.StartedDrags[1];
        Assert.Equal("你好鸿蒙", req.Text);
        Assert.Equal("<b>你好鸿蒙</b>", req.Html);
        Assert.Equal(new[] { "/data/storage/el2/base/files/doc.pdf" }, req.FilePaths);
        Assert.Equal(DragDropEffects.Copy | DragDropEffects.Move, req.AllowedEffects);

        drag.NotifyDragEnded(accepted: true);
        Assert.Equal(DragDropEffects.Copy, await task1);

        // Accepted drag with Move | Link resolves Move
        var task2 = drag.StartDragAsync(new DataTransfer { Text = "move-me" }, DragDropEffects.Move | DragDropEffects.Link);
        drag.NotifyDragEnded(accepted: true);
        Assert.Equal(DragDropEffects.Move, await task2);

        // Accepted drag with Link only resolves Link
        var task3 = drag.StartDragAsync(new DataTransfer { Text = "link-me" }, DragDropEffects.Link);
        drag.NotifyDragEnded(accepted: true);
        Assert.Equal(DragDropEffects.Link, await task3);

        // Cancelled drag resolves None
        var task4 = drag.StartDragAsync(new DataTransfer { Text = "cancel-me" }, DragDropEffects.Copy);
        drag.NotifyDragEnded(accepted: false);
        Assert.Equal(DragDropEffects.None, await task4);
    }

    [Fact]
    public void Inbound_drag_drop_converts_physical_px_to_dips_and_delivers_payload()
    {
        using var platform = new OhosPlatform(new DragMockHostBridge(), initialPixelWidth: 1200, initialPixelHeight: 2400, initialDensity: 2.5);
        var window = (OhosWindow)platform.CreateWindow(new WindowOptions());
        var events = new RecordingDragWindowEvents
        {
            NextEnterEffect = DragDropEffects.Copy,
            NextOverEffect = DragDropEffects.Move,
            NextDropEffect = DragDropEffects.Copy,
        };
        window.Events = events;

        var drag = window.OhosDragSource;
        var enterEffect = drag.NotifyDragEnter(
            physicalX: 250f,
            physicalY: 500f,
            text: "Hello Drag",
            html: "<p>Hello</p>",
            filePaths: new[] { "/data/a.txt", "/data/b.png" },
            allowedEffects: DragDropEffects.Copy | DragDropEffects.Move,
            modifiers: OhosKeyModifierFlags.Ctrl | OhosKeyModifierFlags.Shift);

        Assert.Equal(DragDropEffects.Copy, enterEffect);
        Assert.Single(events.Enters);
        Assert.Equal(new Point(100f, 200f), events.Enters[0].Position);
        Assert.Equal(KeyModifiers.Control | KeyModifiers.Shift, events.Enters[0].Modifiers);
        Assert.Equal("Hello Drag", events.Enters[0].Data.Text);
        Assert.Equal("<p>Hello</p>", events.Enters[0].Data.Html);
        Assert.Equal(2, events.Enters[0].Data.Files.Count);
        Assert.Equal("a.txt", events.Enters[0].Data.Files[0].Name);

        // DragOver preserves active transfer and clamps returned effect to AllowedEffects
        var overEffect = drag.NotifyDragOver(
            physicalX: 500f,
            physicalY: 750f,
            allowedEffects: DragDropEffects.Copy, // NextOverEffect is Move -> clamped to None
            modifiers: OhosKeyModifierFlags.Alt);
        Assert.Equal(DragDropEffects.None, overEffect);
        Assert.Single(events.Overs);
        Assert.Equal(new Point(200f, 300f), events.Overs[0].Position);
        Assert.Equal("Hello Drag", events.Overs[0].Data.Text);

        var dropEffect = drag.NotifyDrop(
            physicalX: 375f,
            physicalY: 625f,
            text: "Dropped 文本",
            html: null,
            filePaths: new[] { "/data/final.md" },
            allowedEffects: DragDropEffects.Copy,
            modifiers: OhosKeyModifierFlags.None);
        Assert.Equal(DragDropEffects.Copy, dropEffect);
        Assert.Single(events.Drops);
        Assert.Equal(new Point(150f, 250f), events.Drops[0].Position);
        Assert.Equal("Dropped 文本", events.Drops[0].Data.Text);
        Assert.Single(events.Drops[0].Data.Files);
        Assert.Equal("/data/final.md", events.Drops[0].Data.Files[0].Path);

        drag.NotifyDragLeave();
        Assert.Equal(1, events.LeaveCount);

        // Window without IWindowDragDropEvents returns None safely
        window.Events = new NonDragWindowEvents();
        Assert.Equal(DragDropEffects.None, drag.NotifyDragEnter(10, 10, "x", null, null, DragDropEffects.Copy, OhosKeyModifierFlags.None));
        Assert.Equal(DragDropEffects.None, drag.NotifyDragOver(10, 10, DragDropEffects.Copy, OhosKeyModifierFlags.None));
        Assert.Equal(DragDropEffects.None, drag.NotifyDrop(10, 10, "x", null, null, DragDropEffects.Copy, OhosKeyModifierFlags.None));
        drag.NotifyDragLeave();
    }

    [Fact]
    public async Task Drag_c_abi_exports_round_trip_inbound_and_outbound_drag_events()
    {
        var bridge = new DragMockHostBridge { AllowStartDrag = true };
        using var platform = new OhosPlatform(bridge, initialPixelWidth: 1000, initialPixelHeight: 2000, initialDensity: 2.0);
        var window = (OhosWindow)platform.CreateWindow(new WindowOptions());
        var events = new RecordingDragWindowEvents
        {
            NextEnterEffect = DragDropEffects.Copy,
            NextOverEffect = DragDropEffects.Move,
            NextDropEffect = DragDropEffects.Copy,
        };
        window.Events = events;

        OhosNativeHost.Attach(platform);
        try
        {
            unsafe
            {
                delegate* unmanaged[Cdecl]<float, float, IntPtr, int, IntPtr, int, IntPtr, int, int, int, int> fnEnter = &OhosAccessibilityAndDragExports.DragEnter;
                delegate* unmanaged[Cdecl]<float, float, int, int, int> fnOver = &OhosAccessibilityAndDragExports.DragOver;
                delegate* unmanaged[Cdecl]<void> fnLeave = &OhosAccessibilityAndDragExports.DragLeave;
                delegate* unmanaged[Cdecl]<float, float, IntPtr, int, IntPtr, int, IntPtr, int, int, int, int> fnDrop = &OhosAccessibilityAndDragExports.DragDrop;
                delegate* unmanaged[Cdecl]<byte, void> fnEnded = &OhosAccessibilityAndDragExports.DragEnded;

                byte[] textUtf8 = Encoding.UTF8.GetBytes("跨应用文本");
                byte[] htmlUtf8 = Encoding.UTF8.GetBytes("<i>跨应用</i>");
                byte[] filesUtf8 = Encoding.UTF8.GetBytes("/data/1.txt\n/data/2.txt");

                fixed (byte* pText = textUtf8)
                fixed (byte* pHtml = htmlUtf8)
                fixed (byte* pFiles = filesUtf8)
                {
                    int enterEffect = fnEnter(
                        200f, 300f,
                        (IntPtr)pText, textUtf8.Length,
                        (IntPtr)pHtml, htmlUtf8.Length,
                        (IntPtr)pFiles, filesUtf8.Length,
                        (int)(DragDropEffects.Copy | DragDropEffects.Move),
                        (int)OhosKeyModifierFlags.Ctrl);
                    Assert.Equal((int)DragDropEffects.Copy, enterEffect);

                    int overEffect = fnOver(240f, 360f, (int)(DragDropEffects.Copy | DragDropEffects.Move), 0);
                    Assert.Equal((int)DragDropEffects.Move, overEffect);

                    int dropEffect = fnDrop(
                        260f, 400f,
                        (IntPtr)pText, textUtf8.Length,
                        (IntPtr)pHtml, htmlUtf8.Length,
                        (IntPtr)pFiles, filesUtf8.Length,
                        (int)DragDropEffects.Copy,
                        0);
                    Assert.Equal((int)DragDropEffects.Copy, dropEffect);
                }

                fnLeave();

                Assert.Single(events.Enters);
                Assert.Equal(new Point(100f, 150f), events.Enters[0].Position);
                Assert.Equal("跨应用文本", events.Enters[0].Data.Text);
                Assert.Equal("<i>跨应用</i>", events.Enters[0].Data.Html);
                Assert.Equal(2, events.Enters[0].Data.Files.Count);
                Assert.Equal(new Point(120f, 180f), events.Overs[0].Position);
                Assert.Equal(new Point(130f, 200f), events.Drops[0].Position);
                Assert.Equal(1, events.LeaveCount);

                // Outbound drag completed via awaui_ohos_drag_ended
                var dragTask = window.OhosDragSource.StartDragAsync(new DataTransfer { Text = "outbound" }, DragDropEffects.Move);
                fnEnded(1);
                Assert.Equal(DragDropEffects.Move, await dragTask);
            }
        }
        finally
        {
            OhosNativeHost.Detach(platform);
        }
    }

    static AccessibilitySnapshot BuildSampleAccessibilityTree() => new()
    {
        Version = 1,
        RootId = "root",
        Nodes = new[]
        {
            new AccessibilityNodeSnapshot
            {
                Id = "root",
                Role = "region",
                Name = "主界面",
                Bounds = new Rect(0, 0, 400, 800),
                ChildIds = new[] { "header", "panelA", "panelB" },
            },
            new AccessibilityNodeSnapshot
            {
                Id = "header",
                ParentId = "root",
                Role = "heading",
                HeadingLevel = 1,
                Name = "设置中心",
                Description = "HarmonyOS 系统设置",
                Bounds = new Rect(0, 0, 400, 48),
            },
            new AccessibilityNodeSnapshot
            {
                Id = "panelA",
                ParentId = "root",
                Role = "scrollview",
                Name = "表单区域",
                Bounds = new Rect(0, 60, 400, 300),
                ChildIds = new[] { "inputName", "btnSave", "btnDisabled" },
            },
            new AccessibilityNodeSnapshot
            {
                Id = "inputName",
                ParentId = "panelA",
                Role = "textbox",
                Name = "用户名",
                Value = "HarmonyUser",
                Description = "请输入账号",
                Bounds = new Rect(20, 80, 160, 40),
                States = new[] { "focusable", "focused", "password" },
                Text = new AccessibilityTextSnapshot { Value = "HarmonyUser" },
            },
            new AccessibilityNodeSnapshot
            {
                Id = "btnSave",
                ParentId = "panelA",
                Role = "button",
                Name = "保存设置",
                Description = "Save changes",
                Bounds = new Rect(200, 80, 160, 40),
                States = new[] { "focusable" },
                Actions = new[] { AccessibilityActionKind.Invoke },
            },
            new AccessibilityNodeSnapshot
            {
                Id = "btnDisabled",
                ParentId = "panelA",
                Role = "button",
                Name = "禁用按钮",
                Bounds = new Rect(20, 140, 160, 40),
                States = new[] { "focusable", "disabled" },
                Actions = new[] { AccessibilityActionKind.Invoke },
            },
            new AccessibilityNodeSnapshot
            {
                Id = "panelB",
                ParentId = "root",
                Role = "region",
                Name = "底部操作",
                Bounds = new Rect(0, 400, 400, 200),
                ChildIds = new[] { "chkRemember", "btnCancel" },
            },
            new AccessibilityNodeSnapshot
            {
                Id = "chkRemember",
                ParentId = "panelB",
                Role = "checkbox",
                Name = "记住登录",
                Bounds = new Rect(20, 420, 160, 40),
                States = new[] { "focusable", "checked", "selected" },
                Actions = new[] { AccessibilityActionKind.Toggle },
            },
            new AccessibilityNodeSnapshot
            {
                Id = "btnCancel",
                ParentId = "panelB",
                Role = "button",
                Name = "取消",
                Description = "Save nothing",
                Bounds = new Rect(200, 420, 160, 40),
                States = new[] { "focusable" },
                Actions = new[] { AccessibilityActionKind.Invoke },
            },
        },
    };

    [Fact]
    public void Accessibility_bridge_queries_text_focus_and_directional_navigation()
    {
        using var platform = new OhosPlatform(new DragMockHostBridge());
        var window = (OhosWindow)platform.CreateWindow(new WindowOptions());
        var a11y = window.OhosAccessibility;
        Assert.False(a11y.NeedsUpdates);
        a11y.Update(BuildSampleAccessibilityTree());

        // Case-insensitive substring search across Name, Value, Description
        var saveMatches = a11y.FindNodesByText(OhosAccessibilityBridge.RootElementId, "save");
        Assert.True(a11y.NeedsUpdates);
        Assert.Equal(2, saveMatches.Count);
        Assert.Equal("btnSave", saveMatches[0].NodeId);
        Assert.Equal("btnCancel", saveMatches[1].NodeId);

        // Subtree scoping: panelA only finds btnSave, not btnCancel
        long panelAId = a11y.GetOrCreateElementId("panelA");
        var scopedMatches = a11y.FindNodesByText(panelAId, "SAVE");
        Assert.Single(scopedMatches);
        Assert.Equal("btnSave", scopedMatches[0].NodeId);

        // Value match (case-insensitive)
        var valueMatches = a11y.FindNodesByText(OhosAccessibilityBridge.RootElementId, "harmonyuser");
        Assert.Single(valueMatches);
        Assert.Equal("inputName", valueMatches[0].NodeId);

        // CJK Name match
        var cjkMatches = a11y.FindNodesByText(OhosAccessibilityBridge.RootElementId, "设置");
        Assert.Equal(2, cjkMatches.Count);
        Assert.Equal("header", cjkMatches[0].NodeId);
        Assert.Equal("btnSave", cjkMatches[1].NodeId);

        // Input focus vs Accessibility focus
        var inputFocused = a11y.FindFocusedNode(accessibilityFocus: false);
        Assert.NotNull(inputFocused);
        Assert.Equal("inputName", inputFocused!.NodeId);
        Assert.Null(a11y.FindFocusedNode(accessibilityFocus: true));

        long btnSaveId = a11y.GetOrCreateElementId("btnSave");
        a11y.SetAccessibilityFocus(btnSaveId);
        var a11yFocused = a11y.FindFocusedNode(accessibilityFocus: true);
        Assert.NotNull(a11yFocused);
        Assert.Equal("btnSave", a11yFocused!.NodeId);
        // Input focus remains inputName
        Assert.Equal("inputName", a11y.FindFocusedNode(accessibilityFocus: false)?.NodeId);

        a11y.ClearAccessibilityFocus();
        Assert.Null(a11y.FindFocusedNode(accessibilityFocus: true));

        // Focusable & enabled DFS order: inputName -> btnSave -> chkRemember -> btnCancel (skips header & btnDisabled)
        long inputId = a11y.GetOrCreateElementId("inputName");
        long chkId = a11y.GetOrCreateElementId("chkRemember");
        long cancelId = a11y.GetOrCreateElementId("btnCancel");

        Assert.Equal(inputId, a11y.FindNextFocusNode(OhosAccessibilityBridge.RootElementId, 1)?.ElementId);
        Assert.Equal(btnSaveId, a11y.FindNextFocusNode(inputId, 1)?.ElementId);
        Assert.Equal(chkId, a11y.FindNextFocusNode(btnSaveId, 1)?.ElementId);
        Assert.Equal(cancelId, a11y.FindNextFocusNode(chkId, 1)?.ElementId);
        Assert.Equal(inputId, a11y.FindNextFocusNode(cancelId, 1)?.ElementId); // forward wrap

        // Backward wrap
        Assert.Equal(cancelId, a11y.FindNextFocusNode(inputId, 2)?.ElementId);
        Assert.Equal(chkId, a11y.FindNextFocusNode(cancelId, 2)?.ElementId);
        Assert.Equal(btnSaveId, a11y.FindNextFocusNode(chkId, 2)?.ElementId);

        // Spatial 2x2 grid navigation (inputName top-left, btnSave top-right, chkRemember bottom-left, btnCancel bottom-right)
        Assert.Equal(btnSaveId, a11y.FindNextFocusNode(inputId, 6)?.ElementId); // Right
        Assert.Equal(inputId, a11y.FindNextFocusNode(btnSaveId, 5)?.ElementId); // Left
        Assert.Equal(chkId, a11y.FindNextFocusNode(inputId, 4)?.ElementId); // Down
        Assert.Equal(inputId, a11y.FindNextFocusNode(chkId, 3)?.ElementId); // Up
        Assert.Equal(cancelId, a11y.FindNextFocusNode(btnSaveId, 4)?.ElementId); // Down
        Assert.Equal(btnSaveId, a11y.FindNextFocusNode(cancelId, 3)?.ElementId); // Up

        // Invalid direction
        Assert.Null(a11y.FindNextFocusNode(inputId, 0));
        Assert.Null(a11y.FindNextFocusNode(inputId, 99));
    }

    [Fact]
    public unsafe void Accessibility_c_abi_exports_return_native_info_cjk_utf8_and_focus_queries()
    {
        using var platform = new OhosPlatform(new DragMockHostBridge(), initialPixelWidth: 1200, initialPixelHeight: 2400, initialDensity: 3.0);
        var window = (OhosWindow)platform.CreateWindow(new WindowOptions());
        var a11y = window.OhosAccessibility;
        a11y.Update(BuildSampleAccessibilityTree());

        long inputId = a11y.GetOrCreateElementId("inputName");
        long chkId = a11y.GetOrCreateElementId("chkRemember");
        long headerId = a11y.GetOrCreateElementId("header");
        long panelAId = a11y.GetOrCreateElementId("panelA");

        OhosNativeHost.Attach(platform);
        try
        {
            delegate* unmanaged[Cdecl]<long, OhosAccessibilityNativeNodeInfo*, byte> fnGetNodeInfo = &OhosAccessibilityAndDragExports.GetNodeInfo;
            delegate* unmanaged[Cdecl]<long, long*, int, int> fnGetChildren = &OhosAccessibilityAndDragExports.GetChildren;
            delegate* unmanaged[Cdecl]<long, int, byte*, int, int> fnGetText = &OhosAccessibilityAndDragExports.GetText;
            delegate* unmanaged[Cdecl]<long, IntPtr, int, long*, int, int> fnFindByText = &OhosAccessibilityAndDragExports.FindByText;
            delegate* unmanaged[Cdecl]<byte, long> fnFindFocused = &OhosAccessibilityAndDragExports.FindFocused;
            delegate* unmanaged[Cdecl]<long, int, long> fnFindNextFocus = &OhosAccessibilityAndDragExports.FindNextFocus;
            delegate* unmanaged[Cdecl]<void> fnClearFocus = &OhosAccessibilityAndDragExports.ClearFocus;
            delegate* unmanaged[Cdecl]<long, void> fnSetFocus = &OhosAccessibilityAndDragExports.SetFocus;

            // 1. Node info & physical pixel screenRect (scale = 3.0)
            OhosAccessibilityNativeNodeInfo inputInfo = default;
            Assert.Equal((byte)1, fnGetNodeInfo(inputId, &inputInfo));
            Assert.Equal(inputId, inputInfo.ElementId);
            Assert.Equal(panelAId, inputInfo.ParentElementId);
            // BoundsDip = (20, 80, 160, 40) -> Right=180, Bottom=120; * 3.0 -> (60, 240, 540, 360)
            Assert.Equal(60, inputInfo.LeftPx);
            Assert.Equal(240, inputInfo.TopPx);
            Assert.Equal(540, inputInfo.RightPx);
            Assert.Equal(360, inputInfo.BottomPx);
            Assert.Equal(0, inputInfo.ChildCount);
            Assert.NotEqual(0u, inputInfo.Flags & OhosAccessibilityNativeNodeInfo.FlagEnabled);
            Assert.NotEqual(0u, inputInfo.Flags & OhosAccessibilityNativeNodeInfo.FlagFocusable);
            Assert.NotEqual(0u, inputInfo.Flags & OhosAccessibilityNativeNodeInfo.FlagFocused);
            Assert.NotEqual(0u, inputInfo.Flags & OhosAccessibilityNativeNodeInfo.FlagPassword);
            Assert.NotEqual(0u, inputInfo.Flags & OhosAccessibilityNativeNodeInfo.FlagEditable);
            Assert.Equal(0u, inputInfo.Flags & OhosAccessibilityNativeNodeInfo.FlagAccessibilityFocused);

            // Checkable + Checked + Selected + Clickable flags on checkbox; Heading flag on header; Scrollable on panelA
            OhosAccessibilityNativeNodeInfo chkInfo = default;
            Assert.Equal((byte)1, fnGetNodeInfo(chkId, &chkInfo));
            Assert.NotEqual(0u, chkInfo.Flags & OhosAccessibilityNativeNodeInfo.FlagCheckable);
            Assert.NotEqual(0u, chkInfo.Flags & OhosAccessibilityNativeNodeInfo.FlagChecked);
            Assert.NotEqual(0u, chkInfo.Flags & OhosAccessibilityNativeNodeInfo.FlagSelected);
            Assert.NotEqual(0u, chkInfo.Flags & OhosAccessibilityNativeNodeInfo.FlagClickable);

            OhosAccessibilityNativeNodeInfo headerInfo = default;
            Assert.Equal((byte)1, fnGetNodeInfo(headerId, &headerInfo));
            Assert.NotEqual(0u, headerInfo.Flags & OhosAccessibilityNativeNodeInfo.FlagHeading);

            OhosAccessibilityNativeNodeInfo panelAInfo = default;
            Assert.Equal((byte)1, fnGetNodeInfo(panelAId, &panelAInfo));
            Assert.NotEqual(0u, panelAInfo.Flags & OhosAccessibilityNativeNodeInfo.FlagScrollable);
            Assert.Equal(3, panelAInfo.ChildCount);

            // Unknown element returns 0
            Assert.Equal((byte)0, fnGetNodeInfo(99999, &panelAInfo));

            // 2. GetChildren (full and clamped capacity)
            long* childBuf = stackalloc long[4];
            int count = fnGetChildren(panelAId, childBuf, 4);
            Assert.Equal(3, count);
            Assert.Equal(inputId, childBuf[0]);

            int clamped = fnGetChildren(panelAId, childBuf, 2);
            Assert.Equal(2, clamped);

            // 3. GetText (ComponentType=0, Name=1, Value=2, Description=3) with UTF-8 CJK
            byte* textBuf = stackalloc byte[256];
            int typeLen = fnGetText(inputId, 0, textBuf, 256);
            Assert.Equal("TextInput", Encoding.UTF8.GetString(textBuf, typeLen));

            int nameLen = fnGetText(inputId, 1, textBuf, 256);
            Assert.Equal("用户名", Encoding.UTF8.GetString(textBuf, nameLen));
            Assert.Equal(9, nameLen); // 3 CJK chars * 3 UTF-8 bytes

            int valLen = fnGetText(inputId, 2, textBuf, 256);
            Assert.Equal("HarmonyUser", Encoding.UTF8.GetString(textBuf, valLen));

            int descLen = fnGetText(inputId, 3, textBuf, 256);
            Assert.Equal("请输入账号", Encoding.UTF8.GetString(textBuf, descLen));

            // Truncating mid-CJK character (5 bytes -> backs off to 3 bytes = "用")
            int truncLen = fnGetText(inputId, 1, textBuf, 5);
            Assert.Equal(3, truncLen);
            Assert.Equal("用", Encoding.UTF8.GetString(textBuf, truncLen));

            // Missing node / bad fieldKind -> -1
            Assert.Equal(-1, fnGetText(99999, 1, textBuf, 256));
            Assert.Equal(-1, fnGetText(inputId, 99, textBuf, 256));

            // 4. FindByText with UTF-8 CJK
            byte[] queryUtf8 = Encoding.UTF8.GetBytes("记住");
            long* matchBuf = stackalloc long[8];
            fixed (byte* pQuery = queryUtf8)
            {
                int found = fnFindByText(OhosAccessibilityBridge.RootElementId, (IntPtr)pQuery, queryUtf8.Length, matchBuf, 8);
                Assert.Equal(1, found);
                Assert.Equal(chkId, matchBuf[0]);
            }

            // 5. FindFocused, SetFocus, ClearFocus, and AccessibilityFocused flag bit
            Assert.Equal(inputId, fnFindFocused(0));
            Assert.Equal(-1L, fnFindFocused(1));

            fnSetFocus(chkId);
            Assert.Equal(chkId, fnFindFocused(1));
            Assert.Equal((byte)1, fnGetNodeInfo(chkId, &chkInfo));
            Assert.NotEqual(0u, chkInfo.Flags & OhosAccessibilityNativeNodeInfo.FlagAccessibilityFocused);

            fnClearFocus();
            Assert.Equal(-1L, fnFindFocused(1));

            // 6. FindNextFocus via C ABI
            long btnSaveId = a11y.GetOrCreateElementId("btnSave");
            Assert.Equal(btnSaveId, fnFindNextFocus(inputId, 1));
            Assert.Equal(chkId, fnFindNextFocus(btnSaveId, 1));
        }
        finally
        {
            OhosNativeHost.Detach(platform);
        }
    }
}
