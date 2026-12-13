// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using SLDataAPI.Control;
using Xunit;

namespace SLDataAPI.Auth.Tests;

public class ControlMessageValidationTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\n")]
    public void MissingOrBlankMessage_Fails(string? message)
    {
        Assert.False(ControlMessageValidation.TryValidateMessage(message, out string error));
        Assert.Equal("缺少 message 字段", error);
    }

    [Fact]
    public void MessageAtLimit_Ok()
    {
        string msg = new string('a', ControlMessageValidation.MaxMessageLength);
        Assert.True(ControlMessageValidation.TryValidateMessage(msg, out string error));
        Assert.Equal("", error);
    }

    [Fact]
    public void MessageTooLong_FailsWithChineseLength()
    {
        string msg = new string('a', ControlMessageValidation.MaxMessageLength + 1);
        Assert.False(ControlMessageValidation.TryValidateMessage(msg, out string error));
        Assert.Equal($"message 过长（{msg.Length} 字符，上限 {ControlMessageValidation.MaxMessageLength}）", error);
    }

    [Fact]
    public void NormalMessage_Ok()
    {
        Assert.True(ControlMessageValidation.TryValidateMessage("服务器将重启", out string error));
        Assert.Equal("", error);
    }

    [Theory]
    [InlineData(0f, 5f)]
    [InlineData(-1f, 5f)]
    [InlineData(5f, 5f)]
    [InlineData(10.5f, 10.5f)]
    [InlineData(60f, 60f)]
    [InlineData(61f, 60f)]
    [InlineData(999f, 60f)]
    public void DurationClamp_MatchesModerationMsg(float input, float expected)
    {
        Assert.Equal(expected, ControlMessageValidation.ClampDurationSeconds(input));
    }

    [Fact]
    public void BroadcastSanitize_AllowsSafeFormattingTags_AndStripsDangerousTmpTags()
    {
        string raw = "<color=#FF0000><b>重要</b></color><size=9999>巨字</size><voffset=500>假UI</voffset><sprite=0><noparse>x</noparse>";
        Assert.True(ControlMessageValidation.TryValidateAndSanitizeMessage(raw, out string clean, out string err));
        Assert.Equal("", err);
        Assert.Contains("<color=#FF0000><b>重要</b></color>", clean);
        Assert.Contains("巨字", clean);
        Assert.Contains("假UI", clean);
        Assert.DoesNotContain("<size", clean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<voffset", clean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<sprite", clean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<noparse", clean, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BroadcastSanitize_StripsUnicodeCfAndDefeatsSplitTagBypass()
    {
        // 夹杂零宽空格 U+200B、双向覆盖 U+202E、双向隔离 U+2066..U+2069 与 BOM U+FEFF
        string raw = "\uFEFF<si\u200Bze=9999>公告\u202E反转\u2066隔离\u2069</size>\u200F";
        Assert.True(ControlMessageValidation.TryValidateAndSanitizeMessage(raw, out string clean, out _));
        Assert.Equal("公告反转隔离", clean);
        Assert.DoesNotContain("\u200B", clean, StringComparison.Ordinal);
        Assert.DoesNotContain("\u202E", clean, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2066", clean, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2069", clean, StringComparison.Ordinal);
        Assert.DoesNotContain("\uFEFF", clean, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\u200B\u200C\u200D\uFEFF")]
    [InlineData("\u202A\u202E\u2066\u2069")]
    [InlineData("<size=999></size>")]
    [InlineData("<b>   </b>")]
    public void BroadcastSanitize_RejectsInvisibleOrTagOnlyPayloads(string payload)
    {
        Assert.False(ControlMessageValidation.TryValidateAndSanitizeMessage(payload, out _, out string err));
        Assert.Equal("缺少 message 字段", err);
    }

    [Fact]
    public void BroadcastSanitize_EscapesUnclosedDangerousTagOpener()
    {
        Assert.True(ControlMessageValidation.TryValidateAndSanitizeMessage("警报 <size=999 文本", out string clean, out _));
        Assert.DoesNotContain("<size", clean, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("＜size=999", clean);
    }
}
