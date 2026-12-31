using static AwAUI.Rhi.Metal.Interop.ObjC;

namespace AwAUI.Rhi.Metal.Tests;

public class EmbeddedLibraryTests
{
    [MetalFact]
    public void Apple_and_generic_libraries_open_and_export_the_required_functions()
    {
        var device = MTLCreateSystemDefaultDevice();
        Assert.NotEqual(IntPtr.Zero, device);
        try
        {
            foreach (bool apple in new[] { true, false })
            {
                var library = MetalDevice.TryOpenMacEmbeddedMetallib(device, apple, out uint fingerprint);
                Assert.NotEqual(IntPtr.Zero, library);
                try
                {
                    Assert.Equal(apple ? MetalShaders.AppleFingerprint : MetalShaders.GenericFingerprint, fingerprint);
                    foreach (string name in new[] { MetalShaders.VertexFunction, MetalShaders.FragmentFunction,
                                 MetalShaders.PerspectiveVertexFunction, MetalShaders.PerspectiveFragmentFunction })
                    {
                        var text = NewString(name);
                        var fn = Send(library, Sel("newFunctionWithName:"), text);
                        Release(text);
                        Assert.NotEqual(IntPtr.Zero, fn);
                        Release(fn);
                    }
                }
                finally { Release(library); }
            }
        }
        finally { Release(device); }
    }

    [Fact]
    public void Invalid_patch_bounds_are_rejected_before_decoding()
    {
        Span<byte> output = stackalloc byte[8];
        Assert.False(MetalShaders.ApplyPatch(output, 9, []));
        Assert.False(MetalShaders.ApplyPatch(output, 8, [1, 2, 3]));
        Assert.False(MetalShaders.ApplyPatch(output, 8, [1, 0, 8, 0]));
        Assert.False(MetalShaders.ApplyPatch(output, 8, [1, 0, 0xff, 0xff, 1]));
    }
}
