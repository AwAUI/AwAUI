using AwAUI.Mobile;
using Xunit;

namespace AwAUI.Mobile.UnitTests;

public class IdleCollectionTests
{
    [Fact]
    public void Collects_only_after_enough_new_allocation()
    {
        var idle = new IdleCollection();
        Assert.Equal(0, idle.OnIdle(IdleCollection.MinAllocatedBytes - 1));
        // 启动：大批存活对象要推进两代
        Assert.Equal(2, idle.OnIdle(40L << 20));
        // 静止页面反复走一帧又停下，不会反复回收
        Assert.Equal(0, idle.OnIdle((40L << 20) + 100_000));
        Assert.Equal(1, idle.OnIdle((40L << 20) + IdleCollection.MinAllocatedBytes));
    }
}
