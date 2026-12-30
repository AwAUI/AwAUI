using System;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Interop;

namespace AwAUI.Rhi.Metal.Tests;

public class ObjCNameCacheTests
{
    [Fact]
    public void Missing_classes_can_be_resolved_after_loading_a_framework()
    {
        int calls = 0;
        var cache = new ObjCNameCache(_ => ++calls == 1 ? IntPtr.Zero : (IntPtr)123);
        Assert.Equal(IntPtr.Zero, cache.Get("LateClass"));
        Assert.Equal((IntPtr)123, cache.Get("LateClass"));
        Assert.Equal((IntPtr)123, cache.Get(new string("LateClass".ToCharArray())));
        Assert.Equal(2, calls);
    }

    [Fact]
    public void Concurrent_registration_and_overflow_keep_distinct_names_and_aliases_correct()
    {
        int calls = 0;
        var cache = new ObjCNameCache(name =>
        {
            Interlocked.Increment(ref calls);
            return (IntPtr)(name == "render:" ? 1 : 2);
        });
        Parallel.For(0, 5000, i =>
        {
            bool lower = (i & 1) == 0;
            string name = new((lower ? "render:" : "Render:").ToCharArray());
            Assert.Equal((IntPtr)(lower ? 1 : 2), cache.Get(name));
        });
        Assert.Equal(2, calls);
    }
}
