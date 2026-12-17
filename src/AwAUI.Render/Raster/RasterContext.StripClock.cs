using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AwAUI.Render.Raster;

internal sealed partial class RasterContext
{
    // Sample only paired work, on its executing thread. This clock excludes
    // time spent off CPU, but cannot distinguish a context switch from a block.
    internal readonly record struct StripTime(long Execution, long OffCpu)
    {
        // Darwin CLOCK_THREAD_CPUTIME_ID. Use the native nanosecond clock only
        // where it shares the Stopwatch time unit. Else keep wall-time feedback.
        const int ClockThreadCpuTimeId = 16;

        [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "clock_gettime_nsec_np", ExactSpelling = true)]
        static extern ulong ThreadNanoseconds(int clock);

        internal static long Read() => OperatingSystem.IsMacOS() && Stopwatch.Frequency == 1_000_000_000
            ? (long)ThreadNanoseconds(ClockThreadCpuTimeId) : 0;

        internal static StripTime Measure(long elapsed, long start, long end)
        {
            long cpu = end - start;
            if (start <= 0 || cpu <= 0 || cpu >= elapsed) return new(elapsed, 0);
            return new(cpu, elapsed - cpu);
        }
    }
}
