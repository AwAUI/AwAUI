using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AwAUI.X11;
using Xunit;

namespace AwAUI.Platform.UnitTests;

public sealed class X11PollCoordinatorTests
{
    [Fact]
    public void Poll_descriptor_layout_matches_linux_pollfd_and_glib_gpollfd()
    {
        Assert.Equal(8, Marshal.SizeOf<X11PollDescriptor>());
        Assert.Equal(0, (int)Marshal.OffsetOf<X11PollDescriptor>(nameof(X11PollDescriptor.Fd)));
        Assert.Equal(4, (int)Marshal.OffsetOf<X11PollDescriptor>(nameof(X11PollDescriptor.Events)));
        Assert.Equal(6, (int)Marshal.OffsetOf<X11PollDescriptor>(nameof(X11PollDescriptor.Revents)));
    }

    [Fact]
    public void Merges_x11_wake_and_external_fds_and_delivers_revents_in_order()
    {
        var coordinator = new X11PollCoordinator();
        var srcA = new FakePollSource(
            [new X11PollDescriptor { Fd = 10, Events = 1 }, new X11PollDescriptor { Fd = 11, Events = 4 }],
            timeoutMs: 75);
        var srcB = new FakePollSource(
            [new X11PollDescriptor { Fd = 20, Events = 1 }],
            timeoutMs: 200);

        int observedCount = -1;
        int observedTimeout = int.MinValue;
        int[]? observedFds = null;

        int n = coordinator.RunWait(
            xFd: 3, wakeFd: 4, pollInFlag: 1,
            hostTimeoutMs: 500, hasImmediateHostWork: false,
            sources: new X11PollSource[] { srcA, srcB },
            pollFunc: (fds, count, timeout) =>
            {
                observedCount = count;
                observedTimeout = timeout;
                observedFds = new int[count];
                for (int i = 0; i < count; i++) observedFds[i] = fds[i].Fd;
                fds[0].Revents = 1;
                fds[1].Revents = 0;
                fds[2].Revents = 1; // srcA[0]
                fds[3].Revents = 4; // srcA[1]
                fds[4].Revents = 1; // srcB[0]
                return 4;
            },
            out short xRevents,
            out short wakeRevents);

        Assert.Equal(4, n);
        Assert.Equal(5, observedCount);
        Assert.Equal(75, observedTimeout);
        Assert.Equal(new[] { 3, 4, 10, 11, 20 }, observedFds);
        Assert.Equal((short)1, xRevents);
        Assert.Equal((short)0, wakeRevents);

        Assert.Equal(1, srcA.CompleteCalls);
        Assert.True(srcA.LastPolled);
        Assert.Equal(2, srcA.LastRevents!.Length);
        Assert.Equal((short)1, srcA.LastRevents[0]);
        Assert.Equal((short)4, srcA.LastRevents[1]);

        Assert.Equal(1, srcB.CompleteCalls);
        Assert.True(srcB.LastPolled);
        Assert.Equal(new short[] { 1 }, srcB.LastRevents);
    }

    [Fact]
    public void Allows_infinite_blocking_when_neither_host_nor_sources_have_deadlines()
    {
        var coordinator = new X11PollCoordinator();
        var glib = new FakePollSource([new X11PollDescriptor { Fd = 30, Events = 1 }], timeoutMs: -1);
        int observedTimeout = 999;

        coordinator.RunWait(3, 4, 1, hostTimeoutMs: -1, hasImmediateHostWork: false,
            sources: new X11PollSource[] { glib },
            pollFunc: (_, _, timeout) => { observedTimeout = timeout; return 1; },
            out _, out _);

        Assert.Equal(-1, observedTimeout);
        Assert.True(glib.LastPolled);
    }

    [Fact]
    public void Immediate_host_work_still_polls_prepared_sources_with_zero_timeout_to_avoid_starvation()
    {
        var coordinator = new X11PollCoordinator();
        var glib = new FakePollSource([new X11PollDescriptor { Fd = 30, Events = 1 }], timeoutMs: -1);
        int observedTimeout = 999;

        coordinator.RunWait(3, 4, 1, hostTimeoutMs: 16, hasImmediateHostWork: true,
            sources: new X11PollSource[] { glib },
            pollFunc: (fds, _, timeout) =>
            {
                observedTimeout = timeout;
                fds[2].Revents = 1;
                return 1;
            },
            out _, out _);

        Assert.Equal(0, observedTimeout);
        Assert.Equal(1, glib.CompleteCalls);
        Assert.True(glib.LastPolled);
        Assert.Equal(new short[] { 1 }, glib.LastRevents);
    }

    [Fact]
    public void Poll_timeout_zero_still_completes_with_polled_true_while_eintr_releases_without_dispatch()
    {
        var coordinator = new X11PollCoordinator();
        var timer = new FakePollSource([], timeoutMs: 25);

        coordinator.RunWait(3, 4, 1, hostTimeoutMs: -1, hasImmediateHostWork: false,
            sources: new X11PollSource[] { timer },
            pollFunc: (_, _, _) => 0, // timeout expired (GLib timer ready with 0 fds)
            out _, out _);
        Assert.Equal(1, timer.CompleteCalls);
        Assert.True(timer.LastPolled);

        coordinator.RunWait(3, 4, 1, hostTimeoutMs: -1, hasImmediateHostWork: false,
            sources: new X11PollSource[] { timer },
            pollFunc: (_, _, _) => -1, // EINTR
            out _, out _);
        Assert.Equal(2, timer.CompleteCalls);
        Assert.False(timer.LastPolled);
    }

    [Fact]
    public void Failed_acquire_clamps_timeout_to_retry_interval_and_skips_complete_for_failed_source()
    {
        var coordinator = new X11PollCoordinator();
        var busy = new FakePollSource([], timeoutMs: -1) { AcquireSucceeds = false };
        int observedTimeout = -1;

        coordinator.RunWait(3, 4, 1, hostTimeoutMs: -1, hasImmediateHostWork: false,
            sources: new X11PollSource[] { busy },
            pollFunc: (_, _, timeout) => { observedTimeout = timeout; return 0; },
            out _, out _);

        Assert.Equal(X11PollCoordinator.AcquireRetryTimeoutMs, observedTimeout);
        Assert.Equal(0, busy.CompleteCalls);
    }

    [Fact]
    public void Grows_fd_buffer_beyond_initial_capacity_and_releases_all_prepared_sources_on_exception()
    {
        var coordinator = new X11PollCoordinator();
        var many = new X11PollDescriptor[24];
        for (int i = 0; i < many.Length; i++)
            many[i] = new X11PollDescriptor { Fd = 100 + i, Events = 1 };
        var bigSource = new FakePollSource(many, timeoutMs: 50);

        int observedCount = 0;
        coordinator.RunWait(3, 4, 1, hostTimeoutMs: -1, hasImmediateHostWork: false,
            sources: new X11PollSource[] { bigSource },
            pollFunc: (fds, count, _) =>
            {
                observedCount = count;
                fds[count - 1].Revents = 1;
                return 1;
            },
            out _, out _);

        Assert.Equal(26, observedCount);
        Assert.Equal(24, bigSource.LastRevents!.Length);
        Assert.Equal((short)1, bigSource.LastRevents[23]);

        // Exception during poll must still release context ownership with polled == false.
        Assert.Throws<InvalidOperationException>(() =>
            coordinator.RunWait(3, 4, 1, hostTimeoutMs: -1, hasImmediateHostWork: false,
                sources: new X11PollSource[] { bigSource },
                pollFunc: (_, _, _) => throw new InvalidOperationException("boom"),
                out _, out _));

        Assert.Equal(2, bigSource.CompleteCalls);
        Assert.False(bigSource.LastPolled);
    }

    [Fact]
    public void Invalid_descriptor_count_still_releases_acquired_source_context()
    {
        var coordinator = new X11PollCoordinator();
        var broken = new OversizedCountSource();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            coordinator.RunWait(3, 4, 1, hostTimeoutMs: -1, hasImmediateHostWork: false,
                sources: new X11PollSource[] { broken },
                pollFunc: (_, _, _) => 0,
                out _, out _));

        Assert.Equal(1, broken.CompleteCalls);
        Assert.False(broken.LastPolled);
    }

    sealed class OversizedCountSource : X11PollSource
    {
        public int CompleteCalls { get; private set; }
        public bool LastPolled { get; private set; } = true;

        public override bool Prepare(out X11PollDescriptor[] fds, out int count, out int timeoutMs)
        {
            fds = new X11PollDescriptor[1];
            count = 5; // intentionally exceeds buffer length
            timeoutMs = -1;
            return true;
        }

        public override void Complete(ReadOnlySpan<X11PollDescriptor> polledFds, bool polled)
        {
            CompleteCalls++;
            LastPolled = polled;
        }
    }

    sealed class FakePollSource : X11PollSource
    {
        readonly X11PollDescriptor[] _fds;
        readonly int _timeoutMs;

        public FakePollSource(X11PollDescriptor[] fds, int timeoutMs)
        {
            _fds = fds;
            _timeoutMs = timeoutMs;
        }

        public bool AcquireSucceeds { get; set; } = true;
        public int CompleteCalls { get; private set; }
        public bool LastPolled { get; private set; }
        public short[]? LastRevents { get; private set; }

        public override bool Prepare(out X11PollDescriptor[] fds, out int count, out int timeoutMs)
        {
            if (!AcquireSucceeds)
            {
                fds = Array.Empty<X11PollDescriptor>();
                count = 0;
                timeoutMs = -1;
                return false;
            }
            fds = _fds;
            count = _fds.Length;
            timeoutMs = _timeoutMs;
            return true;
        }

        public override void Complete(ReadOnlySpan<X11PollDescriptor> polledFds, bool polled)
        {
            CompleteCalls++;
            LastPolled = polled;
            LastRevents = new short[polledFds.Length];
            for (int i = 0; i < polledFds.Length; i++) LastRevents[i] = polledFds[i].Revents;
        }
    }
}
