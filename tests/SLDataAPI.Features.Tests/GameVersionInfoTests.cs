// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public class GameVersionInfoTests
{
    private static class FakeVersion14
    {
        public static readonly byte Major = 14;
        public static readonly byte Minor = 2;
        public static readonly byte Revision = 8;
        public static readonly string VersionString = "14.2.8";
        public static readonly string ActiveHoliday = "Halloween";
        public static readonly string BuildType = "Release";
    }

    private static class FakeBuildData14
    {
        internal const string BuildDescription = "release-halloween-963b276a";
        internal const string BuildTimestamp = "2026-10-12 18:32:38Z";
    }

    private static class FakeVersion15
    {
        public static readonly byte Major = 15;
        public static readonly byte Minor = 0;
        public static readonly byte Revision = 0;
        public static readonly string VersionString = "15.0.0-public-beta-early-750ba439";
        public static readonly string ActiveHoliday = "None";
        public static readonly string BuildType = "PublicBeta";
    }

    private static class FakeBuildData15
    {
        public const string BuildDescription = "public-beta-early-750ba439";
        public const string BuildTimestamp = "2026-12-07 22:36:09Z";
    }

    private static class FakeVersionNumericOnly15
    {
        public static readonly byte Major = 15;
        public static readonly byte Minor = 1;
        public static readonly byte Revision = 2;
    }

    private static class FakeLabApiProps12
    {
        public const string CompiledVersion = "1.2.0";
    }

    [Theory]
    [InlineData("14.2.8", 14, 2, 8, "", false, false)]
    [InlineData("14.2.8-release-halloween-963b276a", 14, 2, 8, "release-halloween-963b276a", false, false)]
    [InlineData("15.0.0-public-beta-early-750ba439", 15, 0, 0, "public-beta-early-750ba439", true, true)]
    [InlineData("15.0.0", 15, 0, 0, "", true, false)]
    [InlineData("v15.2.3-rc1", 15, 2, 3, "rc1", true, true)]
    [InlineData("15.0", 15, 0, 0, "", true, false)]
    public void Parse_ValidVersionStrings(
        string raw,
        int major,
        int minor,
        int rev,
        string suffix,
        bool is15OrNewer,
        bool isPreRelease)
    {
        ParsedGameVersion v = GameVersionInfo.Parse(raw);
        Assert.True(v.IsValid);
        Assert.Equal(major, v.Major);
        Assert.Equal(minor, v.Minor);
        Assert.Equal(rev, v.Revision);
        Assert.Equal(suffix, v.Suffix);
        Assert.Equal(is15OrNewer, v.Is15OrNewer);
        Assert.Equal(isPreRelease, v.IsPreRelease);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("unknown")]
    [InlineData("15")]
    public void Parse_InvalidStrings_ReturnsInvalid(string? raw)
    {
        ParsedGameVersion v = GameVersionInfo.Parse(raw);
        Assert.False(v.IsValid);
        Assert.False(v.Is15OrNewer);
        Assert.False(v.IsPreRelease);
    }

    [Fact]
    public void ReadFromTypes_14xLayout_ReadsInternalBuildDataAndHalloween()
    {
        var snap = GameVersionInfo.ReadFromTypes(typeof(FakeVersion14), typeof(FakeBuildData14), null);
        Assert.Equal("14.2.8", snap.VersionString);
        Assert.True(snap.Parsed.IsValid);
        Assert.Equal(14, snap.Parsed.Major);
        Assert.False(snap.Parsed.Is15OrNewer);
        Assert.False(snap.Is15Runtime);
        Assert.Equal("Halloween", snap.ActiveHoliday);
        Assert.Equal("Release", snap.BuildType);
        Assert.Equal("release-halloween-963b276a", snap.BuildDescription);
        Assert.Equal("2026-10-12 18:32:38Z", snap.BuildTimestamp);
        Assert.Equal("", snap.LabApiVersion);
    }

    [Fact]
    public void ReadFromTypes_15Layout_ReadsPublicBetaAndLabApi12()
    {
        var snap = GameVersionInfo.ReadFromTypes(typeof(FakeVersion15), typeof(FakeBuildData15), typeof(FakeLabApiProps12));
        Assert.Equal("15.0.0-public-beta-early-750ba439", snap.VersionString);
        Assert.True(snap.Parsed.IsValid);
        Assert.True(snap.Parsed.Is15OrNewer);
        Assert.True(snap.Parsed.IsPreRelease);
        Assert.True(snap.Is15Runtime);
        Assert.Equal("None", snap.ActiveHoliday);
        Assert.Equal("PublicBeta", snap.BuildType);
        Assert.Equal("public-beta-early-750ba439", snap.BuildDescription);
        Assert.Equal("2026-12-07 22:36:09Z", snap.BuildTimestamp);
        Assert.Equal("1.2.0", snap.LabApiVersion);
    }

    [Fact]
    public void ReadFromTypes_MissingVersionString_FallsBackToNumericFields()
    {
        var snap = GameVersionInfo.ReadFromTypes(typeof(FakeVersionNumericOnly15));
        Assert.Equal("15.1.2", snap.VersionString);
        Assert.True(snap.Parsed.Is15OrNewer);
        Assert.True(snap.Is15Runtime);
        Assert.Equal("None", snap.ActiveHoliday);
    }

    [Fact]
    public void ReadFromTypes_NullTypes_SafeDefaults()
    {
        var snap = GameVersionInfo.ReadFromTypes(null, null, null);
        Assert.Equal("", snap.VersionString);
        Assert.False(snap.Parsed.IsValid);
        Assert.False(snap.Is15Runtime);
        Assert.Equal("None", snap.ActiveHoliday);
    }

    private static class FakeLabApiPropsCurrentOnly
    {
        public const string CurrentVersion = "1.2.0-beta";
    }

    private static class FakeVersionBlankHolidayAndBadNumeric
    {
        public static readonly string Major = "not_a_number";
        public static readonly string ActiveHoliday = "   ";
    }

    [Fact]
    public void ParsedGameVersion_EqualityHashCodeAndToString()
    {
        var a = GameVersionInfo.Parse("15.0.0-Public-Beta");
        var b = GameVersionInfo.Parse("v15.0.0-public-beta");
        var c = GameVersionInfo.Parse("15.0.0");
        var invalid = GameVersionInfo.Parse("bad");

        Assert.True(a.Equals(b));
        Assert.True(a.Equals((object)b));
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.False(a.Equals(c));
        Assert.False(a.Equals("15.0.0"));
        Assert.Equal("15.0.0-Public-Beta", a.ToString());
        Assert.Equal("15.0.0", c.ToString());
        Assert.Equal("bad", invalid.ToString());
    }

    [Theory]
    [InlineData("public-beta-early-750ba439", true)]
    [InlineData("private-beta-1", true)]
    [InlineData("preview-2", true)]
    [InlineData("nightly-20261213", true)]
    [InlineData("dev3", true)]
    [InlineData("demo", true)]
    [InlineData("canary", true)]
    [InlineData("release-halloween-963b276a", false)]
    [InlineData("holiday", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsPreReleaseSuffix_ClassifiesPreReleaseAndReleaseTokens(string? suffix, bool expected)
    {
        Assert.Equal(expected, GameVersionInfo.IsPreReleaseSuffix(suffix));
    }

    [Fact]
    public void ReadFromTypes_LabApiCurrentVersionFallbackAndInvalidNumericFields()
    {
        var snap = GameVersionInfo.ReadFromTypes(
            typeof(FakeVersionBlankHolidayAndBadNumeric),
            null,
            typeof(FakeLabApiPropsCurrentOnly));

        Assert.Equal("", snap.VersionString);
        Assert.False(snap.Parsed.IsValid);
        Assert.Equal("None", snap.ActiveHoliday);
        Assert.Equal("1.2.0-beta", snap.LabApiVersion);
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData("1.1.7+84b0da472e3ce42bf86cb49bde8379d00605a8f6", "1.1.7")]
    [InlineData("1.2.0.0", "1.2.0")]
    [InlineData("1.2.0.3", "1.2.0.3")]
    [InlineData("v15.0.0-public-beta-early-750ba439", "15.0.0-public-beta-early-750ba439")]
    [InlineData("2.6.5-preview+abcdef", "2.6.5-preview")]
    public void NormalizeVersionText_CleansMetadataAndTrailingZeroQuad(string? raw, string expected)
    {
        Assert.Equal(expected, GameVersionInfo.NormalizeVersionText(raw));
    }

    [Fact]
    public void ReadAssemblyVersionAndReadLabApiVersion_SupportsPropertyPriorityAndAssemblyFallback()
    {
        Assert.Equal("", GameVersionInfo.ReadAssemblyVersion(null));
        Assert.Equal("", GameVersionInfo.ReadLabApiVersion(null, null));

        // 属性优先于程序集回退
        string fromProps = GameVersionInfo.ReadLabApiVersion(
            typeof(FakeLabApiProps12),
            typeof(GameVersionInfoTests).Assembly);
        Assert.Equal("1.2.0", fromProps);

        // 属性类型缺失时安全回退读取指定程序集版本
        string fromAsm = GameVersionInfo.ReadLabApiVersion(
            null,
            typeof(GameVersionInfoTests).Assembly);
        Assert.False(string.IsNullOrWhiteSpace(fromAsm));
        Assert.DoesNotContain("+", fromAsm);
    }
}
