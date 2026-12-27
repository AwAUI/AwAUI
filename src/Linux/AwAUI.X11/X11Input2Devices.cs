using System;
using System.Collections.Generic;
using AwAUI.X11.Interop;
using static AwAUI.X11.Interop.Xlib;

namespace AwAUI.X11;

/// <summary>Runtime device-class information collected with XIQueryDevice. Layout offsets are LP64 XI2 structs.</summary>
internal sealed unsafe class X11Input2Devices
{
    public struct DeviceInfo
    {
        public bool IsTouchpad;
        public bool HasPressure;
        public int PressureNumber;
        public double PressureMin;
        public double PressureMax;
        public int VerticalScrollNumber;
        public double VerticalScrollIncrement;
        public int HorizontalScrollNumber;
        public double HorizontalScrollIncrement;
    }

    readonly Dictionary<int, DeviceInfo> _devices = new();
    readonly HashSet<int> _knownDevices = new();
    readonly HashSet<int> _enabledMasterPointers = new();

    public int Count => _devices.Count;

    public bool HasKnownDevices => _knownDevices.Count > 0;

    public bool HasMasterPointers => _enabledMasterPointers.Count > 0;

    /// <summary>First enabled master pointer device ID discovered by <c>XIQueryDevice</c> (fallback when no press was recorded yet).</summary>
    public int DefaultMasterPointerId { get; private set; }

    public bool HasDevice(int deviceId) => _knownDevices.Contains(deviceId);

    public bool HasMasterPointer(int deviceId) => _enabledMasterPointers.Contains(deviceId);

    public bool TryGet(int deviceId, int sourceId, out DeviceInfo info)
    {
        if (sourceId != 0 && _devices.TryGetValue(sourceId, out info)) return true;
        return _devices.TryGetValue(deviceId, out info);
    }

    public static X11Input2Devices Query(IntPtr display)
    {
        var result = new X11Input2Devices();
        int count = 0;
        IntPtr devices;
        try { devices = Xi.XIQueryDevice(display, Xi.XIAllDevices, &count); }
        catch (DllNotFoundException) { return result; }
        catch (EntryPointNotFoundException) { return result; }
        if (devices == IntPtr.Zero) return result;

        ulong absPressure = InternAtom(display, "Abs Pressure");
        ulong absMtPressure = InternAtom(display, "Abs MT Pressure");
        ulong tapping = InternExistingAtom(display, "libinput Tapping Enabled");
        ulong synaptics = InternExistingAtom(display, "Synaptics Capabilities");
        try
        {
            byte* basePtr = (byte*)devices;
            for (int i = 0; i < count; i++)
            {
                byte* d = basePtr + i * 40; // XIDeviceInfo, LP64
                int deviceId = *(int*)d;
                int use = *(int*)(d + 16);
                int enabled = *(int*)(d + 24);
                int numClasses = *(int*)(d + 28);
                IntPtr* classes = *(IntPtr**)(d + 32);
                if (X11Input2Logic.IsSpecificDeviceId(deviceId))
                {
                    result._knownDevices.Add(deviceId);
                    if (use == Xi.XIMasterPointer && enabled != 0)
                    {
                        result._enabledMasterPointers.Add(deviceId);
                        if (result.DefaultMasterPointerId == 0)
                            result.DefaultMasterPointerId = deviceId;
                    }
                }
                if (classes == null || numClasses <= 0 || numClasses > 256) continue;

                var info = new DeviceInfo { PressureNumber = -1, VerticalScrollNumber = -1, HorizontalScrollNumber = -1 };
                for (int c = 0; c < numClasses; c++)
                {
                    byte* cls = (byte*)classes[c];
                    if (cls == null) continue;
                    int type = *(int*)cls;
                    int number = *(int*)(cls + 8);
                    if (type == Xi.XIValuatorClass)
                    {
                        ulong label = *(ulong*)(cls + 16);
                        if (label == absPressure || label == absMtPressure)
                        {
                            info.HasPressure = true;
                            info.PressureNumber = number;
                            info.PressureMin = *(double*)(cls + 24);
                            info.PressureMax = *(double*)(cls + 32);
                        }
                    }
                    else if (type == Xi.XITouchClass)
                    {
                        // XITouchClassInfo.mode 与 XIValuatorClassInfo.number 均位于偏移 8。
                        if (number == Xi.XIDependentTouch) info.IsTouchpad = true;
                    }
                    else if (type == Xi.XIScrollClass)
                    {
                        int scrollType = *(int*)(cls + 12);
                        double increment = *(double*)(cls + 16);
                        if (scrollType == Xi.XIScrollTypeVertical)
                        {
                            info.VerticalScrollNumber = number;
                            info.VerticalScrollIncrement = increment;
                        }
                        else if (scrollType == Xi.XIScrollTypeHorizontal)
                        {
                            info.HorizontalScrollNumber = number;
                            info.HorizontalScrollIncrement = increment;
                        }
                    }
                }
                // Master devices merge classes of their slaves and can be useful fallback, but floating/slave
                // pointers carry the authoritative valuator classes. Keep all devices; lookup prefers sourceid.
                // libinput 没有暴露触点时用触控板专有属性识别。仅在枚举设备时查询，绝不在 Motion 上往返 X Server。
                if (use is not (Xi.XISlavePointer or Xi.XIFloatingSlave)) info.IsTouchpad = false;
                else if (!info.IsTouchpad && (tapping | synaptics) != 0 && (info.VerticalScrollNumber >= 0 || info.HorizontalScrollNumber >= 0))
                {
                    int propertyCount = 0;
                    ulong* properties = null;
                    XErrors.Trap();
                    try
                    {
                        properties = Xi.XIListProperties(display, deviceId, &propertyCount);
                    }
                    catch (EntryPointNotFoundException)
                    {
                        properties = null;
                    }
                    finally
                    {
                        XErrors.Untrap();
                    }
                    if (properties != null)
                    {
                        try
                        {
                            info.IsTouchpad = propertyCount > 0 && X11Input2Logic.HasTouchpadProperty(
                                new ReadOnlySpan<ulong>(properties, propertyCount), tapping, synaptics);
                        }
                        finally { XFree(properties); }
                    }
                }
                result._devices[deviceId] = info;
            }
        }
        finally
        {
            Xi.XIFreeDeviceInfo(devices);
        }
        return result;
    }

    static ulong InternExistingAtom(IntPtr display, string name)
    {
        var bytes = System.Text.Encoding.ASCII.GetBytes(name + '\0');
        fixed (byte* p = bytes) return XInternAtom(display, p, 1);
    }
}
