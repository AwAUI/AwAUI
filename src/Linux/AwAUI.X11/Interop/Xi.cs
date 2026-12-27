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
    public const int XITouchClass = 8;
    public const int XIDependentTouch = 2;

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

    // Grab modes (XI2.h)
    public const int XIGrabModeSync = 0;
    public const int XIGrabModeAsync = 1;

    // Grab reply status codes (XI2.h / X.h)
    public const int XIGrabSuccess = 0;
    public const int XIAlreadyGrabbed = 1;
    public const int XIGrabInvalidTime = 2;
    public const int XIGrabNotViewable = 3;
    public const int XIGrabFrozen = 4;

    [DllImport(LibXi, ExactSpelling = true)]
    public static extern int XIQueryVersion(IntPtr display, int* major, int* minor);

    [DllImport(LibXi, ExactSpelling = true)]
    public static extern IntPtr XIQueryDevice(IntPtr display, int deviceid, int* ndevices_return);

    [DllImport(LibXi, ExactSpelling = true)]
    public static extern void XIFreeDeviceInfo(IntPtr devices);

    [DllImport(LibXi, ExactSpelling = true)]
    public static extern ulong* XIListProperties(IntPtr display, int deviceid, int* num_props_return);

    /// <summary>
    /// <c>int XISelectEvents(Display*, Window, XIEventMask*, int)</c>. The return value only reports client-side failures
    /// (NoSuchExtension); BadValue / BadWindow from the server arrive asynchronously and must be checked with
    /// <see cref="XErrors.Trap"/> + <c>XSync</c>.
    /// </summary>
    [DllImport(LibXi, ExactSpelling = true)]
    public static extern int XISelectEvents(IntPtr display, ulong window, XIEventMask* masks, int num_masks);

    /// <summary>
    /// <c>Status XIGrabDevice(Display*, int deviceid, Window grab_window, Time time, Cursor cursor,
    /// int grab_mode, int paired_device_mode, Bool owner_events, XIEventMask* mask)</c>.
    /// <paramref name="deviceid"/> must be a specific device ID (not <see cref="XIAllDevices"/> or <see cref="XIAllMasterDevices"/>).
    /// Returns <see cref="XIGrabSuccess"/> (0) on success; callers must also check <see cref="XErrors.Trap"/> because libXi
    /// sets <c>reply.status = GrabSuccess</c> when <c>_XReply</c> fails due to an X protocol error.
    /// </summary>
    [DllImport(LibXi, ExactSpelling = true)]
    public static extern int XIGrabDevice(IntPtr display, int deviceid, ulong grab_window, ulong time, ulong cursor,
        int grab_mode, int paired_device_mode, int owner_events, XIEventMask* mask);

    /// <summary><c>Status XIUngrabDevice(Display*, int deviceid, Time)</c>: releases an active (including implicit) grab of this client on the device.</summary>
    [DllImport(LibXi, ExactSpelling = true)]
    public static extern int XIUngrabDevice(IntPtr display, int deviceid, ulong time);

    /// <summary><c>Bool XIGetClientPointer(Display*, Window win, int* deviceid)</c>.</summary>
    [DllImport(LibXi, ExactSpelling = true)]
    public static extern int XIGetClientPointer(IntPtr display, ulong window, int* deviceid);

    /// <summary>
    /// XInput2.h: <c>typedef struct { int deviceid; int mask_len; unsigned char* mask; } XIEventMask;</c> (16 bytes on LP64).
    /// <c>mask_len</c> must be a 32-bit int: a 16-bit field would leave the high half to whatever padding bytes the struct holds.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct XIEventMask
    {
        public int deviceid;
        public int mask_len;
        public byte* mask;
    }

    public static void SetMask(byte* mask, int evtype) => mask[evtype >> 3] |= (byte)(1 << (evtype & 7));
}
