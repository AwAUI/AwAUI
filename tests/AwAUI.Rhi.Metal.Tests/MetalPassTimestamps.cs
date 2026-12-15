using AwAUI.Rhi.Metal.Interop;
using static AwAUI.Rhi.Metal.Interop.ObjC;

namespace AwAUI.Rhi.Metal.Tests;

/// <summary>Samples real encoders on the same command buffer (not separate submissions).</summary>
internal sealed unsafe class MetalPassTimestamps : IDisposable
{
    const int Capacity = 32;
    readonly IntPtr _buffer;
    readonly List<(bool Render, int First)> _passes = [];
    int _count;

    public static bool IsSupported(MetalDevice device) =>
        OperatingSystem.IsMacOSVersionAtLeast(11) && SendByte(device.Handle, Sel("supportsCounterSampling:"), 0UL) != 0;

    public MetalPassTimestamps(MetalDevice device)
    {
        using var pool = AutoreleasePool.Push();
        var sets = Send(device.Handle, Sel("counterSets"));
        var n = SendULong(sets, Sel("count"));
        for (ulong i = 0; i < n; i++)
        {
            var set = Send(sets, Sel("objectAtIndex:"), i);
            if (!string.Equals(GetString(Send(set, Sel("name"))), "timestamp", StringComparison.OrdinalIgnoreCase)) continue;
            var desc = New("MTLCounterSampleBufferDescriptor");
            try
            {
                SendVoid(desc, Sel("setCounterSet:"), set);
                SendVoid(desc, Sel("setSampleCount:"), (ulong)Capacity);
                SendVoid(desc, Sel("setStorageMode:"), Mtl.StorageModeShared);
                IntPtr error = IntPtr.Zero;
                _buffer = Send(device.Handle, Sel("newCounterSampleBufferWithDescriptor:error:"), desc, (IntPtr)(&error));
                if (_buffer == IntPtr.Zero) throw new InvalidOperationException(ErrorDescription(error));
            }
            finally { Release(desc); }
            return;
        }
        throw new NotSupportedException("Metal has no timestamp counter set.");
    }

    public void Begin(MetalCommandList commands)
    {
        _passes.Clear();
        _count = 0;
        commands.ConfigurePassSampling = Attach;
    }

    void Attach(IntPtr desc, bool render)
    {
        // Both vertex and fragment boundaries are requested on tile GPUs.
        int size = render ? 4 : 2;
        Assert.True(_count + size <= Capacity);
        var attachments = Send(desc, Sel("sampleBufferAttachments"));
        var a = Send(attachments, Sel("objectAtIndexedSubscript:"), 0UL);
        SendVoid(a, Sel("setSampleBuffer:"), _buffer);
        if (render)
        {
            SendVoid(a, Sel("setStartOfVertexSampleIndex:"), (ulong)_count);
            SendVoid(a, Sel("setEndOfVertexSampleIndex:"), (ulong)(_count + 1));
            SendVoid(a, Sel("setStartOfFragmentSampleIndex:"), (ulong)(_count + 2));
            SendVoid(a, Sel("setEndOfFragmentSampleIndex:"), (ulong)(_count + 3));
        }
        else
        {
            SendVoid(a, Sel("setStartOfEncoderSampleIndex:"), (ulong)_count);
            SendVoid(a, Sel("setEndOfEncoderSampleIndex:"), (ulong)(_count + 1));
        }
        _passes.Add((render, _count));
        _count += size;
    }

    public PassTime[] Resolve()
    {
        using var pool = AutoreleasePool.Push();
        // resolveCounterRange: takes an NSRange (two consecutive 64-bit values).
        var data = Send(_buffer, Sel("resolveCounterRange:"), 0UL, (ulong)_count);
        Assert.Equal((ulong)_count * sizeof(ulong), SendULong(data, Sel("length")));
        var ticks = new ReadOnlySpan<ulong>((void*)Send(data, Sel("bytes")), _count);
        foreach (ulong t in ticks) Assert.True(t != 0 && t != ulong.MaxValue, $"Invalid GPU timestamp: {t}");
        var result = new PassTime[_passes.Count];
        for (int i = 0; i < result.Length; i++)
        {
            var (render, first) = _passes[i];
            result[i] = render
                ? new PassTime(true, ticks[first + 2], ticks[first + 3], ticks[first])
                : new PassTime(false, ticks[first], ticks[first + 1], ticks[first]);
            Assert.True(result[i].End >= result[i].Start, "GPU stage timestamps ran backwards.");
        }
        return result;
    }

    public readonly record struct PassTime(bool Render, ulong Start, ulong End, ulong FirstStageStart)
    {
        public double Milliseconds => (End - (double)Start) / 1e6;
    }

    public void Dispose() => Release(_buffer);
}
