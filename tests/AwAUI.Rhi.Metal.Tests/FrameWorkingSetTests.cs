using System.Numerics;
using AwAUI.Render.Gpu.Frame;
using AwAUI.Render.Rhi;

namespace AwAUI.Rhi.Metal.Tests;

public sealed class FrameWorkingSetTests
{
    [Fact]
    public void Small_graph_grows_in_one_step_and_preserves_the_batch_chain_across_reservations()
    {
        var graph = new FrameGraph();
        int initial = graph.AvailableInstances.Length;
        Assert.InRange(initial, 1, 128);
        var draw = graph.RentDrawOp(0, 1, default, default, null, GpuBlendState.PremultipliedOver);
        for (int i = 0; i <= initial; i++)
        {
            int index = graph.Add(new GpuQuadInstance { Bounds = new Vector4(i) });
            if (i > 0) graph.AppendContiguousToDrawOp(draw, index, default);
        }
        int capacity = graph.InstanceCount + graph.AvailableInstances.Length;
        Assert.Equal(1024, capacity);
        for (int i = 0; i <= initial; i++)
        {
            Assert.Equal(new Vector4(i), graph.Instances[i].Bounds);
            Assert.Equal(i == initial ? -1 : i + 1, graph.NextInstance(i));
        }
        graph.Reset(default);
        Assert.Equal(capacity, graph.AvailableInstances.Length);
        graph.AppendStaticInstancesContiguous(new GpuQuadInstance[capacity * 2 + 1]);
        Assert.Equal(capacity * 2 + 1, graph.InstanceCount);
    }

    [Fact]
    public void Large_graph_keeps_the_small_buckets_and_reorders_interleaved_batches()
    {
        var graph = new FrameGraph();
        var even = graph.RentDrawOp(0, 1, default, default, null, GpuBlendState.PremultipliedOver);
        var odd = graph.RentDrawOp(1, 1, default, default, null, GpuBlendState.PremultipliedOver);
        graph.Main.Ops.Add(even);
        graph.Main.Ops.Add(odd);
        const int large = (768 << 10) / GpuQuadInstance.SizeInBytes;
        int capacity = graph.AvailableInstances.Length, growths = 0;
        for (int i = 0; i < large; i++)
        {
            int index = graph.Add(new GpuQuadInstance { Bounds = new Vector4(i) });
            if (i >= 2) graph.AppendToDrawOp((i & 1) == 0 ? even : odd, index, default, default, default, null);
            int next = graph.InstanceCount + graph.AvailableInstances.Length;
            if (next != capacity) growths++;
            capacity = next;
            if (i == 1023) Assert.Equal(1024, capacity);
            if (i == 2047) Assert.Equal(2048, capacity);
        }
        Assert.Equal(3, growths);
        Assert.Equal(large, capacity);
        Assert.True(graph.NeedsReorder);
        graph.FinalizeOrder();
        Assert.Equal(large, graph.InstanceCount);
        for (int i = 0; i < large; i++)
        {
            int original = i < even.Count ? i * 2 : (i - even.Count) * 2 + 1;
            Assert.Equal(new Vector4(original), graph.Instances[i].Bounds);
        }
        graph.Reset(default);
        Assert.Equal(large, graph.AvailableInstances.Length);
        graph.AppendStaticInstancesContiguous(new GpuQuadInstance[large + 1]);
        Assert.Equal(large * 2, graph.InstanceCount + graph.AvailableInstances.Length);
    }

    [Fact]
    public void Perspective_storage_can_start_empty_grow_and_be_reused()
    {
        var graph = new FrameGraph();
        Assert.True(graph.PerspectiveInstances.IsEmpty);
        for (int i = 0; i < 65; i++)
            Assert.Equal(i, graph.AddPerspective(new GpuPerspectiveQuadInstance { V0 = new Vector4(i) }));
        for (int i = 0; i < 65; i++)
            Assert.Equal(new Vector4(i), graph.PerspectiveInstances[i].V0);
        graph.Reset(default);
        Assert.True(graph.PerspectiveInstances.IsEmpty);
        Assert.Equal(0, graph.AddPerspective(default));
        Assert.Equal(Vector4.Zero, graph.PerspectiveInstances[0].V0);
    }
}
