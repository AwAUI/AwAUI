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

    // Executed on the window dispatcher, after optionally resolving a target in this tree.
    AgentReply ApplyInput(AgentRequest request, long? targetId, AgentReply reply)
    {
        static AgentReply Failure(string reason) => new() { ErrorCode = "action_failed", Error = reason };
        var input = _host.Root.Input;

        if (request.Command == "key")
        {
            if (string.IsNullOrWhiteSpace(request.Key) || !TryParseKeySpec(request.Key!, out var key, out var modifiers, out var logicalKey))
                return new() { ErrorCode = "invalid_arguments", Error = $"Unsupported key '{request.Key}'. Use e.g. Enter, Escape, Tab, ArrowDown, Ctrl+A." };
            if (targetId is { } keyTarget)
            {
                if (!TryResolveTargetPoint(keyTarget, out var point, out _))
                    return Failure("Target has no visible box or is covered.");
                DispatchPointer(point, RawPointerEventType.Down, PointerButtons.Left, PointerButtons.Left);
                DispatchPointer(point, RawPointerEventType.Up, PointerButtons.Left);
            }
            var now = TimeSpan.FromMilliseconds(Environment.TickCount64);
            input.DispatchKey(new RawKeyEvent(RawKeyEventType.Down, key, modifiers, false, 0, now, logicalKey));
            input.DispatchKey(new RawKeyEvent(RawKeyEventType.Up, key, modifiers, false, 0, now, logicalKey));
            return FinishInput(reply);
        }

        if (request.Command == "type")
        {
            if (request.Text is not { Length: > 0 and <= 512 } text)
                return Failure("Unsupported action or invalid value.");
            if (targetId is { } typeTarget)
            {
                if (!TryResolveTargetPoint(typeTarget, out _, out var ancestor))
                    return Failure("The target center is covered or outside the viewport.");
                if (_host.Root.FocusManager.FocusedElement != ancestor || ancestor.IsDisabled || ancestor is not InputElement { ReadOnly: false })
                    return Failure("Click the editable target to focus it before typing.");
            }
            else if (_host.Root.FocusManager.FocusedElement is not InputElement { ReadOnly: false } focused || focused.IsDisabled)
            {
                return Failure("No focused editable target. Click an input first or specify a target.");
            }
            input.DispatchTextInput(text);
            return FinishInput(reply);
        }

        Point center;
        if (targetId is { } id)
        {
            if (!TryResolveTargetPoint(id, out center, out _))
                return Failure("Target has no visible box or is covered/outside the viewport.");
        }
        else if (request.X is { } x && request.Y is { } y)
        {
            var viewport = _host.Pipeline.Viewport;
            if (!float.IsFinite(x) || !float.IsFinite(y) || x < 0 || y < 0 || x > viewport.Width || y > viewport.Height)
                return Failure($"Coordinates ({x}, {y}) are outside viewport {viewport.Width:0.#}x{viewport.Height:0.#}.");
            center = new Point(x, y);
        }
        else
        {
            return Failure("Specify a target selector/eN or --x and --y coordinates.");
        }

        switch (request.Command)
        {
            case "hover":
                DispatchPointer(center, RawPointerEventType.Move);
                break;
            case "click":
                DispatchPointer(center, RawPointerEventType.Down, PointerButtons.Left, PointerButtons.Left);
                DispatchPointer(center, RawPointerEventType.Up, PointerButtons.Left);
                break;
            case "scroll" when request.DeltaY is >= -4000 and <= 4000 and not 0:
                DispatchPointer(center, RawPointerEventType.Wheel, wheel: request.DeltaY);
                break;
            default:
                return Failure("Unsupported action or invalid value.");
        }
        return FinishInput(reply);
    }

    bool TryResolveTargetPoint(long id, out Point center, out Element ancestor)
    {
        center = default;
        ancestor = null!;
        if (_tree.GetBoxModel(id) is not { } box || box.Width <= 0 || box.Height <= 0)
            return false;
        var a = box.Border.P1;
        var b = box.Border.P3;
        center = new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2);
        var hit = _host.Root.Input.HitTester?.HitTest(center);
        var cur = hit;
        while (cur != null && cur.UniqueId != id) cur = cur.Parent;
        if (hit == null || cur == null) return false;
        ancestor = cur;
        return true;
    }

    void DispatchPointer(Point point, RawPointerEventType type, PointerButtons changed = PointerButtons.None,
        PointerButtons buttons = PointerButtons.None, int wheel = 0)
    {
        var raw = new RawPointerEvent(type, PointerType.Mouse, 1, point, changed, buttons,
            KeyModifiers.None, TimeSpan.FromMilliseconds(Environment.TickCount64), 0.5f, 0, wheel);
        // point 是内容坐标（盒模型），绕过窗口坐标换算直接派发
        _host.OnContentPointer(raw);
    }

    AgentReply FinishInput(AgentReply reply)
    {
        _requestedInputFrame = reply.HostFrame;
        _inputRequestedAt = Environment.TickCount64;
        _host.RequestFrame();
        reply.ActionApplied = true;
        return reply;
    }

    internal static bool TryParseKeySpec(string spec, out PhysicalKey key, out KeyModifiers modifiers, out string? logicalKey)
    {
        key = PhysicalKey.Unknown;
        modifiers = KeyModifiers.None;
        logicalKey = null;
        if (string.IsNullOrWhiteSpace(spec) || spec.Length > 64) return false;

        string[] parts = spec.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;

        for (int i = 0; i < parts.Length - 1; i++)
        {
            switch (parts[i].ToLowerInvariant())
            {
                case "ctrl":
                case "control":
                    modifiers |= KeyModifiers.Control;
                    break;
                case "shift":
                    modifiers |= KeyModifiers.Shift;
                    break;
                case "alt":
                case "option":
                    modifiers |= KeyModifiers.Alt;
                    break;
                case "meta":
                case "cmd":
                case "command":
                case "super":
                case "win":
                    modifiers |= KeyModifiers.Meta;
                    break;
                default:
                    return false;
            }
        }

        string token = parts[^1];
        bool shift = (modifiers & KeyModifiers.Shift) != 0;
        if (token.Length == 1)
        {
            char c = token[0];
            if (c is >= 'a' and <= 'z' or >= 'A' and <= 'Z')
            {
                char upper = char.ToUpperInvariant(c);
                key = (PhysicalKey)((ushort)PhysicalKey.KeyA + (upper - 'A'));
                logicalKey = (shift || char.IsUpper(c)) ? upper.ToString() : char.ToLowerInvariant(c).ToString();
                return true;
            }
            if (c is >= '0' and <= '9')
            {
                key = (PhysicalKey)((ushort)PhysicalKey.Digit0 + (c - '0'));
                logicalKey = token;
                return true;
            }
            switch (c)
            {
                case ' ': key = PhysicalKey.Space; logicalKey = " "; return true;
                case '-': key = PhysicalKey.Minus; logicalKey = "-"; return true;
                case '=': key = PhysicalKey.Equal; logicalKey = "="; return true;
                case '[': key = PhysicalKey.BracketLeft; logicalKey = "["; return true;
                case ']': key = PhysicalKey.BracketRight; logicalKey = "]"; return true;
                case '\\': key = PhysicalKey.Backslash; logicalKey = "\\"; return true;
                case ';': key = PhysicalKey.Semicolon; logicalKey = ";"; return true;
                case '\'': key = PhysicalKey.Quote; logicalKey = "'"; return true;
                case '`': key = PhysicalKey.Backquote; logicalKey = "`"; return true;
                case ',': key = PhysicalKey.Comma; logicalKey = ","; return true;
                case '.': key = PhysicalKey.Period; logicalKey = "."; return true;
                case '/': key = PhysicalKey.Slash; logicalKey = "/"; return true;
            }
        }

        string lower = token.ToLowerInvariant();
        (key, logicalKey) = lower switch
        {
            "enter" or "return" => (PhysicalKey.Enter, "Enter"),
            "esc" or "escape" => (PhysicalKey.Escape, "Escape"),
            "tab" => (PhysicalKey.Tab, "Tab"),
            "space" or "spacebar" => (PhysicalKey.Space, " "),
            "backspace" => (PhysicalKey.Backspace, "Backspace"),
            "del" or "delete" => (PhysicalKey.Delete, "Delete"),
            "ins" or "insert" => (PhysicalKey.Insert, "Insert"),
            "home" => (PhysicalKey.Home, "Home"),
            "end" => (PhysicalKey.End, "End"),
            "pageup" or "pgup" => (PhysicalKey.PageUp, "PageUp"),
            "pagedown" or "pgdn" => (PhysicalKey.PageDown, "PageDown"),
            "up" or "arrowup" => (PhysicalKey.ArrowUp, "ArrowUp"),
            "down" or "arrowdown" => (PhysicalKey.ArrowDown, "ArrowDown"),
            "left" or "arrowleft" => (PhysicalKey.ArrowLeft, "ArrowLeft"),
            "right" or "arrowright" => (PhysicalKey.ArrowRight, "ArrowRight"),
            _ => (PhysicalKey.Unknown, (string?)null),
        };
        if (key != PhysicalKey.Unknown) return true;

        if (Enum.TryParse<PhysicalKey>(token, ignoreCase: true, out var parsed) && parsed != PhysicalKey.Unknown)
        {
            key = parsed;
            logicalKey = parsed.ToString();
            return true;
        }
        return false;
    }
}
