// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public interface ISampleHoliday
{
    bool IsAvailable { get; }
    string[] TargetHolidays { get; }
}

public class SampleHolidayItem : ISampleHoliday
{
    public bool IsAvailable => false;
    public string[] TargetHolidays => new[] { "Halloween" };
}

public class ThrowingProperty
{
    public bool Boom => throw new InvalidOperationException("boom");
    public static int[] StaticField = { 1, 2, 3 };
}

[Collection("HolidayOverride")]
public class ReflectionLookupTests
{
    [Fact]
    public void MissingType_ReturnsNull_AndIsCached()
    {
        ReflectionLookup.ResetForTests();
        Assert.Null(ReflectionLookup.FindType("InventorySystem.Items.Usables.Scp330.DoesNotExist"));
        int after1 = ReflectionLookup.ResolveCount;
        Assert.Null(ReflectionLookup.FindType("InventorySystem.Items.Usables.Scp330.DoesNotExist"));
        Assert.Equal(after1, ReflectionLookup.ResolveCount); // 第二次走缓存
    }

    [Fact]
    public void ExistingType_Found()
    {
        Assert.Equal(typeof(SampleHolidayItem), ReflectionLookup.FindType(typeof(SampleHolidayItem).FullName!));
    }

    [Fact]
    public void MissingMember_ReturnsNull_TryGetValueFalse()
    {
        var m = ReflectionLookup.FindMember(typeof(SampleHolidayItem), "RenamedInFutureBuild");
        Assert.Null(m);
        Assert.False(ReflectionLookup.TryGetValue(m, new SampleHolidayItem(), out _));
        Assert.Null(ReflectionLookup.FindMember(null, "IsAvailable"));
    }

    [Fact]
    public void ThrowingGetter_FailsClosed()
    {
        var m = ReflectionLookup.FindMember(typeof(ThrowingProperty), "Boom");
        Assert.NotNull(m);
        Assert.False(ReflectionLookup.TryGetValue(m, new ThrowingProperty(), out var v));
        Assert.Null(v);
    }

    [Fact]
    public void StaticField_Readable()
    {
        var m = ReflectionLookup.FindMember(typeof(ThrowingProperty), "StaticField");
        Assert.True(ReflectionLookup.TryGetValue(m, null, out var v));
        Assert.Equal(new[] { 1, 2, 3 }, (int[])v!);
    }

    [Fact]
    public void InterfaceByName_ReadsHolidayInfo()
    {
        var obj = new SampleHolidayItem();
        var iface = ReflectionLookup.GetImplementedInterface(obj, typeof(ISampleHoliday).FullName!);
        Assert.Equal(typeof(ISampleHoliday), iface);
        Assert.True(ReflectionLookup.TryGetValue(ReflectionLookup.FindMember(iface, "IsAvailable"), obj, out var av));
        Assert.Equal(false, av);
        Assert.True(ReflectionLookup.TryGetValue(ReflectionLookup.FindMember(iface, "TargetHolidays"), obj, out var t));
        Assert.Equal(new[] { "Halloween" }, (string[])t!);

        // 接口被删除/改名：返回 null（调用方按非节日对象或 feature_unavailable 处理）
        Assert.Null(ReflectionLookup.GetImplementedInterface(obj, "CustomPlayerEffects.IHolidayEffect"));
        Assert.Null(ReflectionLookup.GetImplementedInterface(null, typeof(ISampleHoliday).FullName!));
    }

    [Fact]
    public void GatePipeline_MissingInterfaceMember_FallsBackToHolidayList()
    {
        // IsAvailable 读不到时 gameReportsAvailable=null，交给节日列表判定
        bool? reported = ReflectionLookup.TryGetValue(
            ReflectionLookup.FindMember(typeof(SampleHolidayItem), "IsAvailableRenamed"), new SampleHolidayItem(), out var v) && v is bool b
            ? b : null;
        Assert.Null(reported);
        HolidayGate.SetTestOverride(null);
        Assert.False(HolidayGate.Evaluate("item:X", "None", new[] { "Halloween" }, true, reported).Available);
        Assert.True(HolidayGate.Evaluate("item:X", "Halloween", new[] { "Halloween" }, true, reported).Available);
    }

    [Fact]
    public void ParseTypeQuery_HandlesLegacyAssemblyQualifiedAndGenericNames()
    {
        ReflectionLookup.ParseTypeQuery("GameCore.Version", out string t1, out string? a1);
        Assert.Equal("GameCore.Version", t1);
        Assert.Null(a1);

        ReflectionLookup.ParseTypeQuery("GameCore.Version, Assembly-CSharp", out string t2, out string? a2);
        Assert.Equal("GameCore.Version", t2);
        Assert.Equal("Assembly-CSharp", a2);
        Assert.True(ReflectionLookup.IsLegacySplitGameAssembly(a2));

        ReflectionLookup.ParseTypeQuery("MEC.Timing, Assembly-CSharp-firstpass, Version=0.0.0.0, Culture=neutral", out string t3, out string? a3);
        Assert.Equal("MEC.Timing", t3);
        Assert.Equal("Assembly-CSharp-firstpass", a3);
        Assert.True(ReflectionLookup.IsLegacySplitGameAssembly(a3));

        ReflectionLookup.ParseTypeQuery("System.Collections.Generic.Dictionary`2[[System.String, mscorlib],[System.Int32, mscorlib]], mscorlib", out string t4, out string? a4);
        Assert.Equal("System.Collections.Generic.Dictionary`2[[System.String, mscorlib],[System.Int32, mscorlib]]", t4);
        Assert.Equal("mscorlib", a4);
        Assert.False(ReflectionLookup.IsLegacySplitGameAssembly(a4));
    }

    [Fact]
    public void LegacyAssemblyQualifiedLookup_RemapsAcrossLoadedAssemblies()
    {
        ReflectionLookup.ResetForTests();
        // 模拟 14.x 旧版调用方写死了 ", Assembly-CSharp"；在 15.0 中实际类型在其他已加载程序集内
        string query = typeof(SampleHolidayItem).FullName + ", Assembly-CSharp";
        Assert.Equal(typeof(SampleHolidayItem), ReflectionLookup.FindType(query));

        string queryFirstpass = typeof(SampleHolidayItem).FullName + ", Assembly-CSharp-firstpass, Version=0.0.0.0";
        Assert.Equal(typeof(SampleHolidayItem), ReflectionLookup.FindType(queryFirstpass));
    }

    [Fact]
    public void ExpandCandidateTypeNames_Includes14And15MovedTypes()
    {
        var itemCandidates = ReflectionLookup.ExpandCandidateTypeNames("ItemType");
        Assert.Equal(new[] { "ItemType", "InventorySystem.Items.ItemType" }, itemCandidates);

        var itemCandidates15 = ReflectionLookup.ExpandCandidateTypeNames("InventorySystem.Items.ItemType");
        Assert.Equal(new[] { "InventorySystem.Items.ItemType", "ItemType" }, itemCandidates15);

        var scp914Candidates = ReflectionLookup.ExpandCandidateTypeNames("LabApi.Features.Wrappers.Scp914");
        Assert.Equal(new[] { "LabApi.Features.Wrappers.Scp914", "LabApi.Features.Wrappers.Scp914Room" }, scp914Candidates);

        var plain = ReflectionLookup.ExpandCandidateTypeNames("GameCore.Version");
        Assert.Equal(new[] { "GameCore.Version" }, plain);
    }

    [Fact]
    public void FindFirstType_And_FindFirstMember_FallbackInOrder()
    {
        ReflectionLookup.ResetForTests();
        var t = ReflectionLookup.FindFirstType(
            "SLDataAPI.Features.Tests.MissingType15",
            typeof(SampleHolidayItem).FullName!,
            typeof(ThrowingProperty).FullName!);
        Assert.Equal(typeof(SampleHolidayItem), t);

        var m = ReflectionLookup.FindFirstMember(
            typeof(SampleHolidayItem),
            "ElapsedTime",
            "IsAvailable",
            "TargetHolidays");
        Assert.NotNull(m);
        Assert.Equal("IsAvailable", m!.Name);

        Assert.Null(ReflectionLookup.FindFirstType("", "NoSuch.TypeA", "NoSuch.TypeB"));
        Assert.Null(ReflectionLookup.FindFirstMember(typeof(SampleHolidayItem), "Missing1", "Missing2"));
    }
}
