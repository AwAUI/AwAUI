using System.Runtime.InteropServices;
using AwAUI.Platform;

namespace AwAUI.Wayland.UnitTests;

public unsafe class WaylandProtocolTests
{
    [Fact]
    public void Wire_protocol_struct_sizes_match_c_abi()
    {
        Assert.Equal(8, sizeof(WlArgument));
        Assert.Equal(3 * IntPtr.Size, sizeof(WlArray));
        Assert.Equal(3 * IntPtr.Size, sizeof(WlMessage));
        Assert.Equal(IntPtr.Size == 8 ? 40 : 24, sizeof(WlInterface));
    }

    [Theory]
    [InlineData(0, 0.0)]
    [InlineData(256, 1.0)]
    [InlineData(384, 1.5)]
    [InlineData(-256, -1.0)]
    [InlineData(64, 0.25)]
    public void WlFixed_converts_between_fixed_24_8_and_double(int wlFixed, double expected)
    {
        Assert.Equal(expected, WaylandNative.WlFixedToDouble(wlFixed), precision: 6);
        Assert.Equal(wlFixed, WaylandNative.DoubleToWlFixed(expected));
    }

    [Fact]
    public void WlArgument_union_packs_all_field_types()
    {
        Assert.Equal(-42, WlArgument.FromInt(-42).i);
        Assert.Equal(0xDEADBEEFu, WlArgument.FromUint(0xDEADBEEFu).u);
        Assert.Equal(512, WlArgument.FromFixed(512).f);
        Assert.Equal(7, WlArgument.FromFd(7).h);
        var ptr = new IntPtr(0x123456);
        Assert.Equal(ptr, WlArgument.FromPointer(ptr).o);
    }

    [Fact]
    public void WlProtocols_descriptors_are_initialized()
    {
        Assert.True(WlProtocols.WlCompositor != null);
        Assert.Equal("wl_compositor", WaylandNative.PtrToStringUtf8(WlProtocols.WlCompositor->name));
        Assert.Equal("wl_shm", WaylandNative.PtrToStringUtf8(WlProtocols.WlShm->name));
        Assert.Equal("xdg_wm_base", WaylandNative.PtrToStringUtf8(WlProtocols.XdgWmBase->name));
        Assert.Equal("xdg_toplevel", WaylandNative.PtrToStringUtf8(WlProtocols.XdgToplevel->name));
        Assert.Equal("wp_fractional_scale_v1", WaylandNative.PtrToStringUtf8(WlProtocols.WpFractionalScaleV1->name));
    }

    [Fact]
    public void WlArray_reads_uint32_span_safely()
    {
        uint[] data = { WaylandNative.XDG_TOPLEVEL_STATE_MAXIMIZED, WaylandNative.XDG_TOPLEVEL_STATE_ACTIVATED };
        fixed (uint* p = data)
        {
            var arr = new WlArray
            {
                size = (UIntPtr)(data.Length * sizeof(uint)),
                alloc = (UIntPtr)(data.Length * sizeof(uint)),
                data = (IntPtr)p,
            };
            var (state, activated, resizing) = WaylandGeometry.ParseToplevelStates(arr.AsUInt32Span());
            Assert.Equal(WindowState.Maximized, state);
            Assert.True(activated);
            Assert.False(resizing);
        }
    }

    [Fact]
    public void ParseToplevelStates_prefers_fullscreen_over_maximized()
    {
        uint[] states =
        {
            WaylandNative.XDG_TOPLEVEL_STATE_MAXIMIZED,
            WaylandNative.XDG_TOPLEVEL_STATE_FULLSCREEN,
            WaylandNative.XDG_TOPLEVEL_STATE_RESIZING,
        };
        var (state, activated, resizing) = WaylandGeometry.ParseToplevelStates(states);
        Assert.Equal(WindowState.FullScreen, state);
        Assert.False(activated);
        Assert.True(resizing);
    }
}
