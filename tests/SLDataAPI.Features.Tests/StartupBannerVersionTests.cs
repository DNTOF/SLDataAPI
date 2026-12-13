// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

/// <summary>启动横幅版本行动态探测文案的纯逻辑回归。</summary>
public class StartupBannerVersionTests
{
    [Fact]
    public void Format_UsesDetectedLabApiAndGameVersions()
    {
        Assert.Equal(
            "2.6.5-preview (LabAPI 1.1.7 / SCPSL 14.2.8)",
            StartupBannerVersion.Format("1.1.7", "14.2.8"));
        Assert.Equal(
            "2.6.5-preview (LabAPI 1.2.0 / SCPSL 15.0.0-public-beta-early-750ba439)",
            StartupBannerVersion.Format("1.2.0", "15.0.0-public-beta-early-750ba439"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\r\n")]
    public void Format_ShowsUnknownWhenProbeFails(string? missing)
    {
        Assert.Equal("未知", StartupBannerVersion.Normalize(missing));
        Assert.Equal("2.6.5-preview (LabAPI 未知 / SCPSL 14.2.8)", StartupBannerVersion.Format(missing, "14.2.8"));
        Assert.Equal("2.6.5-preview (LabAPI 1.2.0 / SCPSL 未知)", StartupBannerVersion.Format("1.2.0", missing));
        Assert.Equal("2.6.5-preview (LabAPI 未知 / SCPSL 未知)", StartupBannerVersion.Format(missing, missing));
    }

    [Fact]
    public void Normalize_TrimsAndStripsControlCharacters()
    {
        Assert.Equal("1.2.0", StartupBannerVersion.Normalize("  1.2.0\r\n"));
        Assert.Equal("15.0.0", StartupBannerVersion.Normalize("15.0\0.0"));
    }

    [Fact]
    public void Format_NeverContainsHardcodedFrameworkVersions()
    {
        string text = StartupBannerVersion.Format(null, null);
        Assert.DoesNotContain("LabAPI 1.2 /", text);
        Assert.DoesNotContain("SCPSL 15.0)", text);
    }
}
