// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System.Collections.Generic;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

/// <summary>
/// SCP:SL 15.0 座机电话状态反射探测（<see cref="LandlineCallProbe"/>）单元测试。
/// </summary>
public class LandlineCallProbeTests
{
    private sealed class FakeHub
    {
        public string Id { get; }
        public FakeHub(string id) => Id = id;
    }

    private static class FakeLandlineManager
    {
        public static readonly Dictionary<FakeHub, float> SyncPhoneUsers = new Dictionary<FakeHub, float>();
    }

    private static class FakeEmptyManager
    {
    }

    [Fact]
    public void EvaluateIsOnLandline_HandlesDictionaryPresentAndAbsent()
    {
        var hubA = new FakeHub("A");
        var hubB = new FakeHub("B");
        var dict = new Dictionary<FakeHub, float>
        {
            [hubA] = 0.85f,
        };

        Assert.True(LandlineCallProbe.EvaluateIsOnLandline(dict, hubA));
        Assert.False(LandlineCallProbe.EvaluateIsOnLandline(dict, hubB));
        Assert.Equal(1, LandlineCallProbe.EvaluateActiveUserCount(dict));
    }

    [Fact]
    public void EvaluateIsOnLandline_ReturnsNullOnNullOrInvalidContainer()
    {
        var hub = new FakeHub("A");
        Assert.Null(LandlineCallProbe.EvaluateIsOnLandline(null, hub));
        Assert.Null(LandlineCallProbe.EvaluateIsOnLandline(new Dictionary<FakeHub, float>(), null));
        Assert.Null(LandlineCallProbe.EvaluateIsOnLandline("not_a_dictionary", hub));
        Assert.Null(LandlineCallProbe.EvaluateActiveUserCount(null));
        Assert.Null(LandlineCallProbe.EvaluateActiveUserCount("not_a_collection"));
    }

    [Fact]
    public void EvaluateFromManagerType_ReadsStaticSyncPhoneUsersField()
    {
        FakeLandlineManager.SyncPhoneUsers.Clear();
        var hub1 = new FakeHub("P1");
        var hub2 = new FakeHub("P2");
        FakeLandlineManager.SyncPhoneUsers[hub1] = 1.0f;

        Assert.True(LandlineCallProbe.EvaluateFromManagerType(typeof(FakeLandlineManager), hub1));
        Assert.False(LandlineCallProbe.EvaluateFromManagerType(typeof(FakeLandlineManager), hub2));

        // 类型缺少 SyncPhoneUsers 或类型为 null 时安全返回 null
        Assert.Null(LandlineCallProbe.EvaluateFromManagerType(typeof(FakeEmptyManager), hub1));
        Assert.Null(LandlineCallProbe.EvaluateFromManagerType(null, hub1));
    }

    [Fact]
    public void TryIsOnLandline_InNonGameEnvironmentReturnsNullSafely()
    {
        // 纯 net8.0 单测环境无游戏程序集，首次探测后缓存不可用状态，后续热路径调用零重复反射解析
        ReflectionLookup.ResetForTests();
        LandlineCallProbe.ResetCacheForTests();

        Assert.False(LandlineCallProbe.IsAvailable);
        int resolvesAfterFirstProbe = ReflectionLookup.ResolveCount;
        Assert.True(resolvesAfterFirstProbe >= 1);

        var hub = new FakeHub("X");
        for (int i = 0; i < 200; i++)
            Assert.Null(LandlineCallProbe.TryIsOnLandline(hub));

        Assert.Null(LandlineCallProbe.TryIsOnLandline(null));
        Assert.Null(LandlineCallProbe.TryGetActiveUserCount());
        Assert.Equal(resolvesAfterFirstProbe, ReflectionLookup.ResolveCount);
    }

    private sealed class CustomLookupContainer
    {
        private readonly HashSet<object> _set = new();
        public void Add(object key) => _set.Add(key);
        public int Count => _set.Count;
        public bool ContainsKey(object key) => _set.Contains(key);
    }

    private sealed class ThrowingLookupContainer
    {
        public int Count => throw new System.InvalidOperationException("boom");
        public bool ContainsKey(object key) => throw new System.InvalidOperationException("boom");
    }

    [Fact]
    public void EvaluateIsOnLandline_NonIDictionaryFallbackAndThrowingContainer()
    {
        var hubA = new FakeHub("A");
        var hubB = new FakeHub("B");
        var custom = new CustomLookupContainer();
        custom.Add(hubA);

        Assert.True(LandlineCallProbe.EvaluateIsOnLandline(custom, hubA));
        Assert.False(LandlineCallProbe.EvaluateIsOnLandline(custom, hubB));
        Assert.Equal(1, LandlineCallProbe.EvaluateActiveUserCount(custom));

        // 重复调用命中缓存后的反射元数据依然一致
        custom.Add(hubB);
        Assert.True(LandlineCallProbe.EvaluateIsOnLandline(custom, hubB));
        Assert.Equal(2, LandlineCallProbe.EvaluateActiveUserCount(custom));

        var broken = new ThrowingLookupContainer();
        Assert.Null(LandlineCallProbe.EvaluateIsOnLandline(broken, hubA));
        Assert.Null(LandlineCallProbe.EvaluateActiveUserCount(broken));
    }
}
