using System;
using System.Runtime.InteropServices;

namespace AwAUI.Framebuffer;

/// <summary>Linux framebuffer 与 evdev 所需的最小 libc 互操作。</summary>
internal static unsafe class FramebufferNative
{
    const string LibC = "libc.so.6";

    [DllImport(LibC, ExactSpelling = true, SetLastError = true)]
    internal static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, int mode);

    [DllImport(LibC, ExactSpelling = true, SetLastError = true)]
    internal static extern int close(int descriptor);

    [DllImport(LibC, ExactSpelling = true, SetLastError = true)]
    internal static extern int ioctl(int descriptor, nuint request, IntPtr argument);

    [DllImport(LibC, ExactSpelling = true, SetLastError = true)]
    internal static extern int ioctl(int descriptor, nuint request, ref FbFixScreenInfo argument);

    [DllImport(LibC, ExactSpelling = true, SetLastError = true)]
    internal static extern int ioctl(int descriptor, nuint request, ref FbVarScreenInfo argument);

    [DllImport(LibC, ExactSpelling = true, SetLastError = true)]
    internal static extern int ioctl(int descriptor, nuint request, ref FbInputAbsInfo argument);

    [DllImport(LibC, ExactSpelling = true, SetLastError = true)]
    internal static extern int ioctl(int descriptor, nuint request, ref int argument);

    // glibc 的 mmap 使用原生 off_t（ARMv7 为 32 位）。64 位偏移对应另一个入口 mmap64。
    [DllImport(LibC, ExactSpelling = true, SetLastError = true)]
    internal static extern IntPtr mmap(IntPtr address, nuint length, int protection, int flags, int descriptor, nint offset);

    [DllImport(LibC, ExactSpelling = true, SetLastError = true)]
    internal static extern int munmap(IntPtr address, nuint length);

    [DllImport(LibC, ExactSpelling = true, SetLastError = true)]
    internal static extern int poll(PollFd* fds, nuint count, int timeout);

    [DllImport(LibC, ExactSpelling = true, SetLastError = true)]
    internal static extern int eventfd(uint initialValue, int flags);

    [DllImport(LibC, ExactSpelling = true, SetLastError = true)]
    internal static extern int eventfd_write(int descriptor, ulong value);

    [DllImport(LibC, ExactSpelling = true, SetLastError = true)]
    internal static extern int eventfd_read(int descriptor, out ulong value);

    [DllImport(LibC, ExactSpelling = true, SetLastError = true)]
    internal static extern IntPtr read(int descriptor, byte* buffer, nuint count);

    internal const int O_RDONLY = 0;
    internal const int O_RDWR = 2;
    internal const int O_NONBLOCK = 0x800;
    internal const int O_CLOEXEC = 0x80000;
    internal const int PROT_READ = 0x1;
    internal const int PROT_WRITE = 0x2;
    internal const int MAP_SHARED = 0x01;
    internal const short POLLIN = 0x1;
    internal const short POLLERR = 0x8;
    internal const short POLLHUP = 0x10;
    internal const short POLLNVAL = 0x20;

    internal const nuint FBIOGET_VSCREENINFO = 0x4600;
    internal const nuint FBIOGET_FSCREENINFO = 0x4602;
    internal const nuint FBIO_WAITFORVSYNC = 0x40044620;
    internal const uint FB_TYPE_PACKED_PIXELS = 0;
    internal const uint FB_VISUAL_TRUECOLOR = 2;

    internal const ushort EV_SYN = 0x00;
    internal const ushort EV_KEY = 0x01;
    internal const ushort EV_REL = 0x02;
    internal const ushort EV_ABS = 0x03;
    internal const ushort SYN_REPORT = 0x00;
    internal const ushort SYN_DROPPED = 0x03;
    internal const ushort REL_X = 0x00;
    internal const ushort REL_Y = 0x01;
    internal const ushort REL_HWHEEL = 0x06;
    internal const ushort REL_WHEEL = 0x08;
    internal const ushort BTN_LEFT = 0x110;
    internal const ushort BTN_RIGHT = 0x111;
    internal const ushort BTN_MIDDLE = 0x112;
    internal const ushort BTN_SIDE = 0x113;
    internal const ushort BTN_EXTRA = 0x114;
    internal const ushort BTN_TOUCH = 0x14a;
    internal const ushort BTN_TOOL_FINGER = 0x145;
    internal const ushort ABS_X = 0x00;
    internal const ushort ABS_Y = 0x01;
    internal const ushort ABS_PRESSURE = 0x18;
    internal const ushort ABS_MT_SLOT = 0x2f;
    internal const ushort ABS_MT_TRACKING_ID = 0x39;
    internal const ushort ABS_MT_POSITION_X = 0x35;
    internal const ushort ABS_MT_POSITION_Y = 0x36;
    internal const ushort ABS_MT_PRESSURE = 0x3a;

    internal static nuint EvIoCGBit(int eventType, int length) => Ioc(2, (byte)'E', (nuint)(0x20 + eventType), (nuint)length);
    internal static nuint EvIoCGAbs(int axis) => Ioc(2, (byte)'E', (nuint)(0x40 + axis), (nuint)Marshal.SizeOf<FbInputAbsInfo>());
    internal static nuint EvIoCGMtSlots(int length) => Ioc(2, (byte)'E', 0x0a, (nuint)length);

    static nuint Ioc(nuint direction, nuint type, nuint number, nuint size) =>
        (direction << 30) | (size << 16) | (type << 8) | number;

    internal static bool IsMapFailed(IntPtr address) => address == new IntPtr(-1);

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct FbFixScreenInfo
    {
        public fixed byte Id[16];
        public IntPtr SmemStart;
        public uint SmemLen;
        public uint Type;
        public uint TypeAux;
        public uint Visual;
        public ushort XPanStep;
        public ushort YPanStep;
        public ushort YWrapStep;
        public uint LineLength;
        public IntPtr MmioStart;
        public uint MmioLen;
        public uint Accel;
        public ushort Capabilities;
        public ushort Reserved0;
        public ushort Reserved1;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FbBitField
    {
        public uint Offset;
        public uint Length;
        public uint MsbRight;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FbVarScreenInfo
    {
        public uint XRes;
        public uint YRes;
        public uint XResVirtual;
        public uint YResVirtual;
        public uint XOffset;
        public uint YOffset;
        public uint BitsPerPixel;
        public uint Grayscale;
        public FbBitField Red;
        public FbBitField Green;
        public FbBitField Blue;
        public FbBitField Transparent;
        public uint NonStandard;
        public uint Activate;
        public uint Height;
        public uint Width;
        public uint AccelFlags;
        public uint PixClock;
        public uint LeftMargin;
        public uint RightMargin;
        public uint UpperMargin;
        public uint LowerMargin;
        public uint HSyncLen;
        public uint VSyncLen;
        public uint Sync;
        public uint VMode;
        public uint Rotate;
        public uint ColorSpace;
        public fixed uint Reserved[4];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FbInputAbsInfo
    {
        public int Value;
        public int Minimum;
        public int Maximum;
        public int Fuzz;
        public int Flat;
        public int Resolution;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PollFd
    {
        public int Fd;
        public short Events;
        public short Revents;
    }
}
