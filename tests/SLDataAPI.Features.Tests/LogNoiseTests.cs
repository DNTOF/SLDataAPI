// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public class LogNoiseTests
{
    private sealed class FakeClock
    {
        public DateTime Now = new DateTime(2026, 12, 5, 14, 0, 0, DateTimeKind.Utc);
        public DateTime Get() => Now;
        public void Advance(TimeSpan t) => Now += t;
    }

    [Fact]
    public void Throttle_FirstPasses_RepeatsAreSuppressed_AndCountedOnNextWindow()
    {
        var clock = new FakeClock();
        var th = new LogThrottle(clock.Get);
        TimeSpan w = TimeSpan.FromSeconds(60);

        Assert.True(th.TryAcquire("1.2.3.4|auth", w, out int s0));
        Assert.Equal(0, s0);

        for (int i = 0; i < 5; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(5));
            Assert.False(th.TryAcquire("1.2.3.4|auth", w, out _));
        }

        clock.Advance(TimeSpan.FromSeconds(60));
        Assert.True(th.TryAcquire("1.2.3.4|auth", w, out int suppressed));
        Assert.Equal(5, suppressed);

        // 新窗口重新计数
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.False(th.TryAcquire("1.2.3.4|auth", w, out _));
        clock.Advance(TimeSpan.FromSeconds(61));
        Assert.True(th.TryAcquire("1.2.3.4|auth", w, out int again));
        Assert.Equal(1, again);
    }

    [Fact]
    public void Throttle_KeysAreIndependent_ByIpAndCategory()
    {
        var clock = new FakeClock();
        var th = new LogThrottle(clock.Get);
        TimeSpan w = TimeSpan.FromMinutes(1);

        Assert.True(th.TryAcquire("1.1.1.1|auth", w, out _));
        Assert.True(th.TryAcquire("2.2.2.2|auth", w, out _));
        Assert.True(th.TryAcquire("1.1.1.1|gate:danger_zone_tls_required", w, out _));
        Assert.False(th.TryAcquire("1.1.1.1|auth", w, out _));
        Assert.False(th.TryAcquire("2.2.2.2|auth", w, out _));
    }

    [Fact]
    public void Throttle_ZeroWindow_NeverThrottles()
    {
        var th = new LogThrottle();
        for (int i = 0; i < 10; i++)
            Assert.True(th.TryAcquire("k", TimeSpan.Zero, out int s) && s == 0);
        Assert.True(th.TryAcquire("k", TimeSpan.FromSeconds(-5), out _));
        Assert.Equal(0, th.TrackedKeys);
    }

    [Fact]
    public void Throttle_BoundedMemory_PrunesOrClears()
    {
        var clock = new FakeClock();
        var th = new LogThrottle(clock.Get, maxKeys: 32);
        TimeSpan w = TimeSpan.FromMinutes(1);
        for (int i = 0; i < 500; i++)
            th.TryAcquire("ip" + i + "|auth", w, out _);
        Assert.True(th.TrackedKeys <= 33);
    }

    [Fact]
    public void Aggregator_EmitsSummaryOnlyAfterInterval()
    {
        var clock = new FakeClock();
        var agg = new ConnectionAggregator(clock.Get);
        TimeSpan interval = TimeSpan.FromMinutes(5);

        Assert.False(agg.TryTakeSummary(interval, false, out _, out _, out _)); // 无记录

        for (int i = 0; i < 37; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(7));
            agg.Record("127.0.0.1");
        }

        // 第一次记录至今 ~4.3 分钟，未满 5 分钟
        Assert.False(agg.TryTakeSummary(interval, false, out _, out _, out _));

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(agg.TryTakeSummary(interval, false, out int count, out int addrs, out TimeSpan span));
        Assert.Equal(37, count);
        Assert.Equal(1, addrs);
        Assert.True(span >= interval);

        // 取出后清零，开启新周期
        Assert.False(agg.TryTakeSummary(interval, true, out _, out _, out _));
    }

    [Fact]
    public void Aggregator_CountsDistinctAddresses_AndForceFlushes()
    {
        var clock = new FakeClock();
        var agg = new ConnectionAggregator(clock.Get);
        agg.Record("10.0.0.1");
        agg.Record("10.0.0.2");
        agg.Record("10.0.0.1");
        agg.Record(null);

        Assert.True(agg.TryTakeSummary(TimeSpan.FromHours(1), force: true, out int count, out int addrs, out _));
        Assert.Equal(4, count);
        Assert.Equal(3, addrs);
    }
}