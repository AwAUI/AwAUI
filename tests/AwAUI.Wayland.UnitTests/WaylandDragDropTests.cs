using System.Text;
using AwAUI.Platform;

namespace AwAUI.Wayland.UnitTests;

public unsafe class WaylandDragDropTests
{
    [Fact]
    public void DataDevice_protocol_descriptors_include_v3_dnd_methods_and_events()
    {
        Assert.Equal(5, WlProtocols.WlDataOffer->method_count);
        Assert.Equal("finish", WaylandNative.PtrToStringUtf8(WlProtocols.WlDataOffer->methods[3].name));
        Assert.Equal("set_actions", WaylandNative.PtrToStringUtf8(WlProtocols.WlDataOffer->methods[4].name));
        Assert.Equal("uu", WaylandNative.PtrToStringUtf8(WlProtocols.WlDataOffer->methods[4].signature));
        Assert.Equal(3, WlProtocols.WlDataOffer->event_count);

        Assert.Equal(3, WlProtocols.WlDataSource->method_count);
        Assert.Equal("set_actions", WaylandNative.PtrToStringUtf8(WlProtocols.WlDataSource->methods[2].name));
        Assert.Equal(6, WlProtocols.WlDataSource->event_count);
        Assert.Equal("dnd_drop_performed", WaylandNative.PtrToStringUtf8(WlProtocols.WlDataSource->events[3].name));
        Assert.Equal("dnd_finished", WaylandNative.PtrToStringUtf8(WlProtocols.WlDataSource->events[4].name));
        Assert.Equal("action", WaylandNative.PtrToStringUtf8(WlProtocols.WlDataSource->events[5].name));

        Assert.Equal(3, WlProtocols.WlDataDevice->method_count);
        Assert.Equal("start_drag", WaylandNative.PtrToStringUtf8(WlProtocols.WlDataDevice->methods[0].name));
        Assert.Equal(6, WlProtocols.WlDataDevice->event_count);
    }

    [Fact]
    public void SurfaceFixedToLogicalPoint_decodes_24_8_coordinates()
    {
        var pt = WaylandDragDropLogic.SurfaceFixedToLogicalPoint(
            WaylandNative.DoubleToWlFixed(128.5),
            WaylandNative.DoubleToWlFixed(64.25));

        Assert.Equal(128.5f, pt.X, precision: 3);
        Assert.Equal(64.25f, pt.Y, precision: 3);
    }

    [Fact]
    public void Action_bitmask_conversions_cover_v3_and_v1_fallback()
    {
        // v1/v2 fallback when source_actions event was never sent
        Assert.Equal(DragDropEffects.Copy | DragDropEffects.Move,
            WaylandDragDropLogic.SourceActionsToAllowedEffects(0, hasSourceActions: false));

        // v3 explicit source_actions
        Assert.Equal(DragDropEffects.None,
            WaylandDragDropLogic.SourceActionsToAllowedEffects(0, hasSourceActions: true));
        Assert.Equal(DragDropEffects.Copy,
            WaylandDragDropLogic.SourceActionsToAllowedEffects(WaylandNative.WL_DATA_DEVICE_MANAGER_DND_ACTION_COPY, true));
        Assert.Equal(DragDropEffects.Move,
            WaylandDragDropLogic.SourceActionsToAllowedEffects(WaylandNative.WL_DATA_DEVICE_MANAGER_DND_ACTION_MOVE, true));
        Assert.Equal(DragDropEffects.Copy | DragDropEffects.Move,
            WaylandDragDropLogic.SourceActionsToAllowedEffects(WaylandNative.WL_DATA_DEVICE_MANAGER_DND_ACTION_ASK, true));

        Assert.Equal(
            WaylandNative.WL_DATA_DEVICE_MANAGER_DND_ACTION_COPY | WaylandNative.WL_DATA_DEVICE_MANAGER_DND_ACTION_MOVE,
            WaylandDragDropLogic.EffectsToDndActions(DragDropEffects.Copy | DragDropEffects.Move));
        Assert.Equal(WaylandNative.WL_DATA_DEVICE_MANAGER_DND_ACTION_COPY,
            WaylandDragDropLogic.EffectsToDndActions(DragDropEffects.Link));
        Assert.Equal(WaylandNative.WL_DATA_DEVICE_MANAGER_DND_ACTION_MOVE,
            WaylandDragDropLogic.PreferredDndAction(DragDropEffects.Move));
        Assert.Equal(DragDropEffects.Move,
            WaylandDragDropLogic.DndActionToEffect(WaylandNative.WL_DATA_DEVICE_MANAGER_DND_ACTION_MOVE));
        Assert.Equal(DragDropEffects.Copy,
            WaylandDragDropLogic.DndActionToEffect(WaylandNative.WL_DATA_DEVICE_MANAGER_DND_ACTION_COPY));
    }

    [Fact]
    public void ChoosePreferredMime_obeys_priority_and_custom_fallback()
    {
        Assert.Equal("text/uri-list",
            WaylandDragDropLogic.ChoosePreferredMime(new[] { "text/plain", "text/html", "text/uri-list" }));
        Assert.Equal("text/html",
            WaylandDragDropLogic.ChoosePreferredMime(new[] { "text/plain;charset=utf-8", "text/html" }));
        Assert.Equal("text/plain;charset=utf-8",
            WaylandDragDropLogic.ChoosePreferredMime(new[] { "text/plain", "text/plain;charset=utf-8" }));
        Assert.Equal("application/x-awaui-card",
            WaylandDragDropLogic.ChoosePreferredMime(new[] { "application/x-awaui-card" }));
        Assert.Null(WaylandDragDropLogic.ChoosePreferredMime(Array.Empty<string>()));
    }

    [Fact]
    public void ParseUriList_separates_files_and_uris_and_blocks_unsafe_entries()
    {
        string raw = string.Join("\r\n", new[]
        {
            "# comment line",
            "",
            "file:///tmp/hello%20world.txt",
            "file://localhost/tmp/hello%20world.txt", // duplicate
            "file:///tmp/../etc/passwd",             // parent traversal rejected
            "file://remote-host/share/doc.pdf",      // remote file -> URI
            "https://example.com/page",
            "javascript:alert(1)",                   // unsafe scheme rejected
        });

        var parsed = WaylandDragDropLogic.ParseUriList(raw);
        Assert.Single(parsed.Files);
        Assert.Equal("/tmp/hello world.txt", parsed.Files[0]);
        Assert.Equal(2, parsed.Uris.Count);
        Assert.Contains(parsed.Uris, u => u.AbsoluteUri == "file://remote-host/share/doc.pdf");
        Assert.Contains(parsed.Uris, u => u.AbsoluteUri == "https://example.com/page");
    }

    [Fact]
    public void Encode_and_decode_payload_round_trips_text_html_uris_and_custom()
    {
        var data = new DataTransfer
        {
            Text = "Hello Wayland",
            Html = "<b>Hello</b>",
            Uris = new[] { new Uri("https://example.org/item") },
            Files = new StorageFile[] { new WaylandStorageFile("/tmp/sample.txt") },
        };
        data.Custom["application/x-test"] = new byte[] { 1, 2, 3, 4 };

        var offered = WaylandDragDropLogic.GetOfferedMimes(data);
        Assert.Contains("text/uri-list", offered);
        Assert.Contains("text/html", offered);
        Assert.Contains("text/plain;charset=utf-8", offered);
        Assert.Contains("application/x-test", offered);

        byte[]? textBytes = WaylandDragDropLogic.EncodePayloadForMime(data, "text/plain;charset=utf-8");
        Assert.NotNull(textBytes);
        var decodedText = WaylandDragDropLogic.DecodePayloadForMime("text/plain;charset=utf-8", textBytes);
        Assert.Equal("Hello Wayland", decodedText?.Text);

        byte[]? htmlBytes = WaylandDragDropLogic.EncodePayloadForMime(data, "text/html");
        var decodedHtml = WaylandDragDropLogic.DecodePayloadForMime("text/html", htmlBytes);
        Assert.Equal("<b>Hello</b>", decodedHtml?.Html);

        byte[]? uriBytes = WaylandDragDropLogic.EncodePayloadForMime(data, "text/uri-list");
        var decodedUris = WaylandDragDropLogic.DecodePayloadForMime("text/uri-list", uriBytes);
        Assert.NotNull(decodedUris);
        Assert.Single(decodedUris!.Files);
        Assert.Equal("/tmp/sample.txt", decodedUris.Files[0].Path);
        Assert.Single(decodedUris.Uris);
        Assert.Equal("https://example.org/item", decodedUris.Uris[0].AbsoluteUri);

        byte[]? customBytes = WaylandDragDropLogic.EncodePayloadForMime(data, "application/x-test");
        var decodedCustom = WaylandDragDropLogic.DecodePayloadForMime("application/x-test", customBytes);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, decodedCustom!.Custom["application/x-test"]);
    }

    [Fact]
    public void DragTargetState_drives_enter_motion_drop_and_leave_semantics()
    {
        var events = new RecordingDragTarget
        {
            EnterEffect = DragDropEffects.Copy | DragDropEffects.Move, // will be clamped to allowed (Copy)
            OverEffect = DragDropEffects.Copy,
            DropEffect = DragDropEffects.Copy,
        };

        var offer = new WaylandDragOfferMetadata();
        offer.AddMime("text/plain;charset=utf-8");
        offer.SetSourceActions(WaylandNative.WL_DATA_DEVICE_MANAGER_DND_ACTION_COPY);

        var target = new WaylandDragTargetState();
        var enterDecision = target.HandleEnter(42, events, offer, new Point(10, 20), KeyModifiers.Shift);

        Assert.True(enterDecision.Accepted);
        Assert.Equal("text/plain;charset=utf-8", enterDecision.AcceptMime);
        Assert.Equal(DragDropEffects.Copy, enterDecision.ChosenEffect);
        Assert.Equal(WaylandNative.WL_DATA_DEVICE_MANAGER_DND_ACTION_COPY, enterDecision.PreferredAction);
        Assert.Equal(1, events.EnterCount);
        Assert.Equal(new Point(10, 20), events.LastPosition);

        var motionDecision = target.HandleMotion(events, new Point(30, 40), KeyModifiers.Control);
        Assert.True(motionDecision.Accepted);
        Assert.Equal(1, events.OverCount);
        Assert.Equal(new Point(30, 40), events.LastPosition);

        var (canDrop, localData, receiveMime) = target.BeginDrop();
        Assert.True(canDrop);
        Assert.Null(localData);
        Assert.Equal("text/plain;charset=utf-8", receiveMime);

        var payload = new DataTransfer { Text = "Dropped!" };
        var (effect, shouldFinish) = target.CompleteDrop(events, payload);
        Assert.Equal(DragDropEffects.Copy, effect);
        Assert.True(shouldFinish);
        Assert.Equal(1, events.DropCount);
        Assert.Equal("Dropped!", events.DroppedText);
        Assert.Equal(0, events.LeaveCount);
        Assert.False(target.IsActive);
    }

    [Fact]
    public void DragTargetState_delivers_local_data_and_notifies_leave_on_cancel()
    {
        var events = new RecordingDragTarget
        {
            EnterEffect = DragDropEffects.Move,
            DropEffect = DragDropEffects.Move,
        };
        var local = new DataTransfer { Text = "In-App Drag" };
        var offer = new WaylandDragOfferMetadata();
        offer.AddMime("text/plain;charset=utf-8");
        offer.SetSourceActions(WaylandNative.WL_DATA_DEVICE_MANAGER_DND_ACTION_MOVE);

        var target = new WaylandDragTargetState();
        target.HandleEnter(7, events, offer, new Point(5, 5), KeyModifiers.None, localData: local);
        var (canDrop, localPayload, receiveMime) = target.BeginDrop();
        Assert.True(canDrop);
        Assert.Same(local, localPayload);
        Assert.Null(receiveMime);

        // Simulate leave instead of drop -> must dispatch OnDragLeave
        target.HandleLeave(events);
        Assert.Equal(1, events.LeaveCount);
        Assert.False(target.IsActive);
    }

    [Fact]
    public async Task DragSourceState_handles_send_action_finish_and_cancel()
    {
        var source = new WaylandDragSourceState();
        var data = new DataTransfer { Text = "Source Payload" };

        var (task, mimes, actions, started) = source.TryStart(data, DragDropEffects.Copy | DragDropEffects.Move);
        Assert.True(started);
        Assert.Contains("text/plain;charset=utf-8", mimes);
        Assert.Equal(WaylandNative.WL_DATA_DEVICE_MANAGER_DND_ACTION_COPY | WaylandNative.WL_DATA_DEVICE_MANAGER_DND_ACTION_MOVE, actions);

        // Concurrent drag is rejected while active
        var (secondTask, _, _, secondStarted) = source.TryStart(data, DragDropEffects.Copy);
        Assert.False(secondStarted);
        Assert.Equal(DragDropEffects.None, await secondTask);

        source.OnTarget("text/plain;charset=utf-8");
        source.OnAction(WaylandNative.WL_DATA_DEVICE_MANAGER_DND_ACTION_MOVE);
        byte[]? sent = source.OnSend("text/plain;charset=utf-8");
        Assert.Equal("Source Payload", Encoding.UTF8.GetString(sent!));

        source.OnDropPerformed();
        var finishedEffect = source.OnFinished();
        Assert.Equal(DragDropEffects.Move, finishedEffect);
        Assert.Equal(DragDropEffects.Move, await task);
        Assert.False(source.IsActive);

        // Cancelled drag completes with None
        var (cancelTask, _, _, cancelStarted) = source.TryStart(data, DragDropEffects.Copy);
        Assert.True(cancelStarted);
        source.OnCancelled();
        Assert.Equal(DragDropEffects.None, await cancelTask);
    }

    sealed class RecordingDragTarget : IWindowDragDropEvents
    {
        public DragDropEffects EnterEffect { get; set; } = DragDropEffects.Copy;
        public DragDropEffects OverEffect { get; set; } = DragDropEffects.Copy;
        public DragDropEffects DropEffect { get; set; } = DragDropEffects.Copy;
        public int EnterCount { get; private set; }
        public int OverCount { get; private set; }
        public int LeaveCount { get; private set; }
        public int DropCount { get; private set; }
        public Point LastPosition { get; private set; }
        public string? DroppedText { get; private set; }

        public DragDropEffects OnDragEnter(RawDragEvent e)
        {
            EnterCount++;
            LastPosition = e.Position;
            return EnterEffect;
        }

        public DragDropEffects OnDragOver(RawDragEvent e)
        {
            OverCount++;
            LastPosition = e.Position;
            return OverEffect;
        }

        public void OnDragLeave() => LeaveCount++;

        public DragDropEffects OnDrop(RawDragEvent e)
        {
            DropCount++;
            LastPosition = e.Position;
            DroppedText = e.Data.Text;
            return DropEffect;
        }
    }
}
