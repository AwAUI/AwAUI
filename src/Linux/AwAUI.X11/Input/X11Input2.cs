using System;

namespace AwAUI.X11;

// XInput2 的纯逻辑：valuator 位掩码、压力归一化与平滑滚动增量换算。编译进 AwAUI.Platform.UnitTests。

internal static class X11Input2Logic
{
    internal static bool HasTouchpadProperty(ReadOnlySpan<ulong> properties, ulong tapping, ulong synaptics) =>
        (tapping != 0 && properties.Contains(tapping)) || (synaptics != 0 && properties.Contains(synaptics));

    // XI2.h event type numbers and wildcard IDs (duplicated from Interop/Xi.cs so this file stays compilable into the unit tests)
    const int XI_AllMasterDevices = 1;
    const int XI_ButtonPress = 4, XI_ButtonRelease = 5, XI_Motion = 6, XI_TouchBegin = 18, XI_TouchUpdate = 19, XI_TouchEnd = 20;

    /// <summary>XI2.h <c>XIMaskLen(event)</c>: bytes needed for a mask that contains <paramref name="lastEvent"/>.</summary>
    public static int MaskLength(int lastEvent) => (lastEvent >> 3) + 1;

    /// <summary>XI2.h <c>XISetMask(mask, event)</c>.</summary>
    public static void SetMask(System.Span<byte> mask, int evtype) => mask[evtype >> 3] |= (byte)(1 << (evtype & 7));

    /// <summary>
    /// Fills the per-window pointer selection (ButtonPress / ButtonRelease / Motion, plus TouchBegin/Update/End when
    /// <paramref name="includeTouch"/>; XI 2.2 requires the three touch types to be selected together) and returns the
    /// mask length to put in <c>XIEventMask.mask_len</c>. <paramref name="mask"/> is cleared first.
    /// </summary>
    public static int BuildPointerEventMask(System.Span<byte> mask, bool includeTouch)
    {
        int length = MaskLength(includeTouch ? XI_TouchEnd : XI_Motion);
        if (mask.Length < length) throw new System.ArgumentException("Mask buffer is too small.", nameof(mask));
        mask.Clear();
        SetMask(mask, XI_ButtonPress);
        SetMask(mask, XI_ButtonRelease);
        SetMask(mask, XI_Motion);
        if (includeTouch)
        {
            SetMask(mask, XI_TouchBegin);
            SetMask(mask, XI_TouchUpdate);
            SetMask(mask, XI_TouchEnd);
        }
        return length;
    }

    /// <summary>
    /// Fills the active drag grab mask (<c>XI_ButtonRelease | XI_Motion</c>) for <c>XIGrabDevice</c> and returns
    /// <c>XIEventMask.mask_len</c>. <paramref name="mask"/> is cleared first.
    /// </summary>
    public static int BuildDragGrabEventMask(System.Span<byte> mask)
    {
        int length = MaskLength(XI_Motion);
        if (mask.Length < length) throw new System.ArgumentException("Mask buffer is too small.", nameof(mask));
        mask.Clear();
        SetMask(mask, XI_ButtonRelease);
        SetMask(mask, XI_Motion);
        return length;
    }

    /// <summary>
    /// Returns true when <paramref name="deviceId"/> is a concrete XI2 device ID (not <c>XIAllDevices</c> = 0
    /// or <c>XIAllMasterDevices</c> = 1, which <c>XIGrabDevice</c> rejects with <c>BadDevice</c>).
    /// </summary>
    public static bool IsSpecificDeviceId(int deviceId) => deviceId > XI_AllMasterDevices;

    /// <summary>
    /// Picks the master pointer device ID to grab for an XI2 drag: prefers the device that initiated the press/motion,
    /// then the window's ClientPointer, then the first enabled master pointer from <c>XIQueryDevice</c>. Returns 0 if none is valid.
    /// </summary>
    public static int ResolvePointerGrabDeviceId(int initiatingDeviceId, int clientPointerDeviceId, int defaultMasterPointerDeviceId)
    {
        if (IsSpecificDeviceId(initiatingDeviceId)) return initiatingDeviceId;
        if (IsSpecificDeviceId(clientPointerDeviceId)) return clientPointerDeviceId;
        if (IsSpecificDeviceId(defaultMasterPointerDeviceId)) return defaultMasterPointerDeviceId;
        return 0;
    }

    /// <summary>Touch contacts use the framework's primary-button convention, matching Android/iOS.</summary>
    public static (AwAUI.Platform.PointerButtons Changed, AwAUI.Platform.PointerButtons Buttons) TouchButtons(AwAUI.Platform.RawPointerEventType type) => type switch
    {
        AwAUI.Platform.RawPointerEventType.Down => (AwAUI.Platform.PointerButtons.Left, AwAUI.Platform.PointerButtons.Left),
        AwAUI.Platform.RawPointerEventType.Move => (AwAUI.Platform.PointerButtons.None, AwAUI.Platform.PointerButtons.Left),
        AwAUI.Platform.RawPointerEventType.Up => (AwAUI.Platform.PointerButtons.Left, AwAUI.Platform.PointerButtons.None),
        _ => (AwAUI.Platform.PointerButtons.None, AwAUI.Platform.PointerButtons.None),
    };

    /// <summary>XIValuatorState 的掩码按 8 个 valuator 一字节存放，位号即 valuator number。</summary>
    public static unsafe bool ValuatorIsSet(byte* mask, int maskLen, int number)
    {
        if (mask == null || number < 0) return false;
        int byteIndex = number >> 3;
        return byteIndex < maskLen && (mask[byteIndex] & (1 << (number & 7))) != 0;
    }


    /// <summary>Returns the index in the dense values array for a valuator, or -1 when its bit is not set.</summary>
    public static unsafe int ValuatorValueIndex(byte* mask, int maskLen, int number)
    {
        if (!ValuatorIsSet(mask, maskLen, number)) return -1;
        int index = 0;
        for (int i = 0; i < number; i++)
            if ((mask[i >> 3] & (1 << (i & 7))) != 0) index++;
        return index;
    }


    /// <summary>把设备压力 valuator 的原始值归一化到 [0,1]；非法范围与未按压时为 0。</summary>
    public static float NormalizePressure(double value, double min, double max, bool pressed)
    {
        if (!pressed || !(max > min) || double.IsNaN(value) || double.IsInfinity(value)) return 0f;
        double normalized = (value - min) / (max - min);
        if (normalized < 0) return 0f;
        if (normalized > 1) return 1f;
        return (float)normalized;
    }

    /// <summary>
    /// XIScrollClassInfo increment 是一个滚动单位的 valuator 变化量（可正可负，负值表示反向滚动），valuator 值是累计位置。
    /// 返回 AwAUI 像素增量：正值与核心按钮 4/6 相同（向上/向左）。第一次只看到绝对位置时返回 0 并把该位置作为基准。
    /// </summary>
    public static float ScrollDelta(double previousValue, double value, double increment, int linesPerNotch, bool horizontal)
    {
        if (!(increment != 0) || double.IsNaN(increment) || double.IsInfinity(increment) || double.IsNaN(value) || double.IsInfinity(value)) return 0f;
        double change = previousValue - value;
        // Drivers wrap or reset the absolute scroll position around the 32-bit range. Compare the raw change:
        // after division by a large scroll increment a wrap can otherwise look like a merely huge scroll.
        if (Math.Abs(change) > int.MaxValue / 4.0) return 0f;
        double units = change / increment;
        if (double.IsNaN(units) || double.IsInfinity(units)) return 0f;
        float pixels = AwAUI.Platform.WheelDeltas.NotchesToPixels((float)units, linesPerNotch);
        // Vertical negative valuator motion is up (button 4); horizontal positive motion is right (button 7),
        // so the same sign formula already matches AwAUI's positive-up/positive-left convention on both axes.
        _ = horizontal;
        return pixels;
    }
}

/// <summary>一个 XIScrollClassInfo valuator 的运行时增量状态。</summary>
internal struct X11ScrollValuatorState
{
    public double LastValue;
    public bool HasLastValue;

    public float Update(double value, double increment, int linesPerNotch, bool horizontal)
    {
        if (!HasLastValue)
        {
            LastValue = value;
            HasLastValue = true;
            return 0f;
        }
        float delta = X11Input2Logic.ScrollDelta(LastValue, value, increment, linesPerNotch, horizontal);
        LastValue = value;
        return delta;
    }

    public void Reset() => HasLastValue = false;
}
