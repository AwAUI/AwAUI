using System;
using System.Runtime.InteropServices;

namespace AwAUI.X11.Interop;

/// <summary>Minimal XInput 2 bindings (libXi.so.6), LP64 only. Event struct fields are read with explicit byte offsets.</summary>
internal static unsafe class Xi
{
    public const string LibXi = "libXi.so.6";

    public const int XIAllDevices = 0;
    public const int XIAllMasterDevices = 1;

    public const int XIMasterPointer = 1;
    public const int XIMasterKeyboard = 2;
    public const int XISlavePointer = 3;
    public const int XISlaveKeyboard = 4;
    public const int XIFloatingSlave = 5;

    public const int XIValuatorClass = 2;
    public const int XIScrollClass = 3;

    public const int XIScrollTypeVertical = 1;
    public const int XIScrollTypeHorizontal = 2;

    public const int XIKeyPress = 2;
    public const int XIKeyRelease = 3;
    public const int XIButtonPress = 4;
    public const int XIButtonRelease = 5;
    public const int XIMotion = 6;
    public const int XIHierarchyChanged = 11;
    public const int XITouchBegin = 18;
    public const int XITouchUpdate = 19;
    public const int XITouchEnd = 20;

    public const int XIPointerEmulated = 1 << 16;
    public const int XITouchEmulatingPointer = 1 << 17;

    [DllImport(LibXi, ExactSpelling = true)]
    public static extern int XIQueryVersion(IntPtr display, int* major, int* minor);

    [DllImport(LibXi, ExactSpelling = true)]
    public static extern IntPtr XIQueryDevice(IntPtr display, int deviceid, int* ndevices_return);

    [DllImport(LibXi, ExactSpelling = true)]
    public static extern void XIFreeDeviceInfo(IntPtr devices);

    [DllImport(LibXi, ExactSpelling = true)]
    public static extern int XISelectEvents(IntPtr display, ulong window, XIEventMask* masks, int num_masks);

    [StructLayout(LayoutKind.Sequential)]
    public struct XIEventMask
    {
        public int deviceid;
        public ushort mask_len;
        public byte* mask;
    }

    public static void SetMask(byte* mask, int evtype) => mask[evtype >> 3] |= (byte)(1 << (evtype & 7));
}
