// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

/// <summary>
/// 命中细分区 LabAPI 1.2 事件队列（<see cref="HitboxFineEventQueue"/>）与配置开关单元测试。
/// </summary>
public class HitboxFineEventQueueTests
{
    [Fact]
    public void EnqueueAndDequeue_PreservesFifoOrderPerPair()
    {
        long now = 1000;
        var queue = new HitboxFineEventQueue(ttlMs: 250, clockMs: () => now);

        var pellet1 = new HitboxFineHint("Chest", 1, 0.70, 0.02);
        var pellet2 = new HitboxFineHint("Arm.L", 5, 0.68, -0.22);
        var otherVictim = new HitboxFineHint("Head", 0, 0.92, 0.0);

        queue.Enqueue(10, 20, pellet1);
        queue.Enqueue(10, 20, pellet2);
        queue.Enqueue(10, 30, otherVictim);

        Assert.Equal(3, queue.Count);

        Assert.True(queue.TryDequeue(10, 20, out var first));
        Assert.Same(pellet1, first);

        Assert.True(queue.TryDequeue(10, 20, out var second));
        Assert.Same(pellet2, second);

        Assert.False(queue.TryDequeue(10, 20, out var none));
        Assert.Null(none);

        Assert.True(queue.TryDequeue(10, 30, out var third));
        Assert.Same(otherVictim, third);
        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public void TryDequeue_SkipsExpiredHintsAndReturnsFreshOne()
    {
        long now = 5000;
        var queue = new HitboxFineEventQueue(ttlMs: 200, clockMs: () => now);

        var stale = new HitboxFineHint("Chest", 1, 0.70, 0.0);
        queue.Enqueue(1, 2, stale);

        now = 5150;
        var fresh = new HitboxFineHint("Head", 0, 0.95, 0.0);
        queue.Enqueue(1, 2, fresh);

        // 推到 5250ms：stale 已过 250ms (>200ms)，fresh 仅过 100ms
        now = 5250;
        Assert.True(queue.TryDequeue(1, 2, out var got));
        Assert.Same(fresh, got);
        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public void TryDequeue_AllExpiredReturnsFalseAndCleansUp()
    {
        long now = 100;
        var queue = new HitboxFineEventQueue(ttlMs: 100, clockMs: () => now);

        queue.Enqueue(7, 8, new HitboxFineHint("Leg.R", 11, 0.25, 0.14));
        Assert.Equal(1, queue.Count);

        now = 250;
        Assert.False(queue.TryDequeue(7, 8, out var got));
        Assert.Null(got);
        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public void Enqueue_EnforcesPerPairAndTotalLimits()
    {
        long now = 1000;
        var queue = new HitboxFineEventQueue(ttlMs: 500, maxPerPair: 3, maxTotalEntries: 6, clockMs: () => now);

        // 单对超限时淘汰最旧条目，保留最新 3 条
        for (int i = 0; i < 5; i++)
            queue.Enqueue(1, 2, new HitboxFineHint($"H{i}", i));

        Assert.Equal(3, queue.Count);
        Assert.True(queue.TryDequeue(1, 2, out var h2));
        Assert.Equal("H2", h2!.HitboxName);
        Assert.True(queue.TryDequeue(1, 2, out var h3));
        Assert.Equal("H3", h3!.HitboxName);
        Assert.True(queue.TryDequeue(1, 2, out var h4));
        Assert.Equal("H4", h4!.HitboxName);

        // 达到全局上限且均未过期时，清空旧积压兜底并保留最新写入
        for (uint v = 1; v <= 6; v++)
            queue.Enqueue(9, v, new HitboxFineHint($"V{v}"));
        Assert.Equal(6, queue.Count);

        queue.Enqueue(9, 99, new HitboxFineHint("Latest"));
        Assert.Equal(1, queue.Count);
        Assert.True(queue.TryDequeue(9, 99, out var latest));
        Assert.Equal("Latest", latest!.HitboxName);
    }

    [Fact]
    public void Enqueue_IgnoresNullAndClearEmptiesQueue()
    {
        var queue = new HitboxFineEventQueue();
        queue.Enqueue(1, 2, null);
        Assert.Equal(0, queue.Count);

        queue.Enqueue(1, 2, new HitboxFineHint("Head"));
        Assert.Equal(1, queue.Count);
        queue.Clear();
        Assert.Equal(0, queue.Count);
        Assert.False(queue.TryDequeue(1, 2, out _));
    }

    [Fact]
    public void Config_HitboxFineUseHitregEvent_DefaultsFalseAndIsLiveReloadable()
    {
        var cfg = new Config();
        Assert.False(cfg.HitboxFineUseHitregEvent);

        var updated = ConfigReloadDiff.Clone(cfg);
        updated.HitboxFineUseHitregEvent = true;
        var diff = ConfigReloadDiff.Compare(cfg, updated);
        Assert.Contains("hitbox_fine_use_hitreg_event", diff.Applied);
        Assert.Empty(diff.RestartRequired);
    }

    [Fact]
    public async System.Threading.Tasks.Task ConcurrentEnqueueDequeue_IsThreadSafeAndBounded()
    {
        long now = 1000;
        var queue = new HitboxFineEventQueue(ttlMs: 500, maxPerPair: 16, maxTotalEntries: 128, clockMs: () => now);

        var writers = new System.Threading.Tasks.Task[4];
        var readers = new System.Threading.Tasks.Task[4];
        for (int t = 0; t < 4; t++)
        {
            uint attacker = (uint)(t + 1);
            writers[t] = System.Threading.Tasks.Task.Run(() =>
            {
                for (int i = 0; i < 300; i++)
                    queue.Enqueue(attacker, (uint)(i % 8 + 100), new HitboxFineHint("Chest", i));
            });
            readers[t] = System.Threading.Tasks.Task.Run(() =>
            {
                for (int i = 0; i < 300; i++)
                    queue.TryDequeue(attacker, (uint)(i % 8 + 100), out _);
            });
        }

        await System.Threading.Tasks.Task.WhenAll(writers);
        await System.Threading.Tasks.Task.WhenAll(readers);
        Assert.InRange(queue.Count, 0, 128);
        queue.Clear();
        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public void TryDequeue_WithExpectedCoarse_SkipsMismatchedOrphanHintsAndMatchesExactCoarse()
    {
        long now = 2000;
        var queue = new HitboxFineEventQueue(ttlMs: 250, clockMs: () => now);

        // 模拟第 1 颗弹丸命中 Head（被其它插件在 Hurting 取消而未触发 Hurt），第 2 颗弹丸命中 Chest 并触发 Hurt
        var orphanHead = new HitboxFineHint("Head", 0, 0.95, 0.0);
        var actualChest = new HitboxFineHint("Chest", 1, 0.72, 0.04);
        var actualLimb = new HitboxFineHint("Arm.L", 5, 0.68, -0.25);

        queue.Enqueue(10, 20, orphanHead, HitboxCoarse.Head);
        queue.Enqueue(10, 20, actualChest, HitboxCoarse.Body);
        queue.Enqueue(10, 20, actualLimb, HitboxCoarse.Limb);

        // 出队期望 Body：自动跳过错区孤儿 Head，精确匹配 Chest
        Assert.True(queue.TryDequeue(10, 20, HitboxCoarse.Body, out var gotBody));
        Assert.Same(actualChest, gotBody);
        Assert.Equal(1, queue.Count);

        // 后续出队期望 Limb：精确匹配 Arm.L
        Assert.True(queue.TryDequeue(10, 20, HitboxCoarse.Limb, out var gotLimb));
        Assert.Same(actualLimb, gotLimb);
        Assert.Equal(0, queue.Count);

        // 无匹配项时排空孤儿条目并返回 false，避免脏数据残留
        queue.Enqueue(10, 20, new HitboxFineHint("Head", 0), HitboxCoarse.Head);
        Assert.False(queue.TryDequeue(10, 20, HitboxCoarse.Limb, out var miss));
        Assert.Null(miss);
        Assert.Equal(0, queue.Count);
    }
}
