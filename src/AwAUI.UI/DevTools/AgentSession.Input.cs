using System;
using AwAUI.AgentDebug;
using AwAUI.Platform;

namespace AwAUI.UI;

internal sealed partial class AgentSession
{
    readonly bool _allowInput;
    long _requestedInputFrame = -1;
    long _inputRequestedAt;

    // macOS may suspend display ticks while another window covers the app. Only
    // advance a stalled input action, never an ordinary status or verify request.
    void AdvanceStalledInput()
    {
        if (_requestedInputFrame < 0) return;
        if (_host.LastFrame.Frame != _requestedInputFrame)
        {
            _requestedInputFrame = -1;
            return;
        }
        if (Environment.TickCount64 - _inputRequestedAt < 80) return;
        _requestedInputFrame = -1;
        _host.RunFrame();
    }

    // Executed on the window dispatcher, after resolving exactly one target in this tree.
    AgentReply ApplyInput(AgentRequest request, long id, AgentReply reply)
    {
        static AgentReply Failure(string reason) => new() { ErrorCode = "action_failed", Error = reason };
        if (_tree.GetBoxModel(id) is not { } box || box.Width <= 0 || box.Height <= 0)
            return Failure("Target has no visible box.");
        var a = box.Border.P1;
        var b = box.Border.P3;
        var center = new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2);
        var input = _host.Root.Input;
        var hit = input.HitTester?.HitTest(center);
        var ancestor = hit;
        while (ancestor != null && ancestor.UniqueId != id) ancestor = ancestor.Parent;
        if (hit == null || ancestor == null) return Failure("The target center is covered or outside the viewport.");
        void Pointer(RawPointerEventType type, PointerButtons changed = PointerButtons.None,
            PointerButtons buttons = PointerButtons.None, int wheel = 0)
        {
            var raw = new RawPointerEvent(type, PointerType.Mouse, 1, center, changed, buttons,
                KeyModifiers.None, TimeSpan.FromMilliseconds(Environment.TickCount64), 0.5f, 0, wheel);
            // center 是内容坐标（盒模型），绕过窗口坐标换算直接派发
            _host.OnContentPointer(raw);
        }
        switch (request.Command)
        {
            case "hover": Pointer(RawPointerEventType.Move); break;
            case "click":
                Pointer(RawPointerEventType.Down, PointerButtons.Left, PointerButtons.Left);
                Pointer(RawPointerEventType.Up, PointerButtons.Left);
                break;
            case "scroll" when request.DeltaY is >= -4000 and <= 4000 and not 0:
                Pointer(RawPointerEventType.Wheel, wheel: request.DeltaY);
                break;
            case "type" when request.Text is { Length: > 0 and <= 512 } text:
                if (_host.Root.FocusManager.FocusedElement != ancestor || ancestor.IsDisabled || ancestor is not InputElement { ReadOnly: false }) return Failure("Click the editable target to focus it before typing.");
                input.DispatchTextInput(text);
                break;
            default: return Failure("Unsupported action or invalid value.");
        }
        _requestedInputFrame = reply.HostFrame;
        _inputRequestedAt = Environment.TickCount64;
        _host.RequestFrame();
        reply.ActionApplied = true;
        return reply;
    }
}
