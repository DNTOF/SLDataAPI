// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public class DisplayKitPolicyTests
{
    [Theory]
    [InlineData("list", "list")]
    [InlineData(" SHOW ", "show")]
    [InlineData("Update", "update")]
    [InlineData("VISIBILITY", "visibility")]
    [InlineData("remove", "remove")]
    [InlineData("clear", "clear")]
    public void TryNormalizeAction_AcceptsValidActions(string raw, string expected)
    {
        Assert.True(DisplayKitPolicy.TryNormalizeAction(raw, out string act));
        Assert.Equal(expected, act);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("create")]
    [InlineData("delete")]
    public void TryNormalizeAction_RejectsInvalidActions(string? raw)
    {
        Assert.False(DisplayKitPolicy.TryNormalizeAction(raw, out _));
    }

    [Theory]
    [InlineData("banner.top", "banner.top")]
    [InlineData("  notice_01:hud-main  ", "notice_01:hud-main")]
    [InlineData("A", "A")]
    public void TryValidateKey_AcceptsSafeKeys(string raw, string expected)
    {
        Assert.True(DisplayKitPolicy.TryValidateKey(raw, out string key));
        Assert.Equal(expected, key);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("has space")]
    [InlineData("bad/slash")]
    [InlineData("bad\\slash")]
    [InlineData("中文键")]
    [InlineData("key\nline")]
    public void TryValidateKey_RejectsUnsafeKeys(string? raw)
    {
        Assert.False(DisplayKitPolicy.TryValidateKey(raw, out _));
    }

    [Fact]
    public void TryValidateKey_RejectsOverMaxLength()
    {
        string exact = new string('a', DisplayKitPolicy.MaxKeyLength);
        string tooLong = new string('a', DisplayKitPolicy.MaxKeyLength + 1);
        Assert.True(DisplayKitPolicy.TryValidateKey(exact, out string ok));
        Assert.Equal(exact, ok);
        Assert.False(DisplayKitPolicy.TryValidateKey(tooLong, out _));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("   ", true)]
    [InlineData("all", true)]
    [InlineData("ALL", true)]
    [InlineData("*", true)]
    [InlineData("76561198000000000@steam", false)]
    [InlineData("12", false)]
    public void IsGlobalTarget_ClassifiesCorrectly(string? raw, bool expected)
    {
        Assert.Equal(expected, DisplayKitPolicy.IsGlobalTarget(raw));
    }

    [Fact]
    public void TrySanitizeText_NormalizesNewlinesStripsControlCharsAndEnforcesLimit()
    {
        Assert.True(DisplayKitPolicy.TrySanitizeText("Line1\r\nLine2\rLine3\0\u0007\tEnd", allowEmpty: false, out string clean));
        Assert.Equal("Line1\nLine2\nLine3\tEnd", clean);

        Assert.False(DisplayKitPolicy.TrySanitizeText("   \r\n\t ", allowEmpty: false, out _));
        Assert.True(DisplayKitPolicy.TrySanitizeText("", allowEmpty: true, out string empty));
        Assert.Equal("", empty);

        string maxOk = new string('X', DisplayKitPolicy.MaxTextLength);
        Assert.True(DisplayKitPolicy.TrySanitizeText(maxOk, allowEmpty: false, out string okText));
        Assert.Equal(DisplayKitPolicy.MaxTextLength, okText.Length);

        string tooLong = new string('X', DisplayKitPolicy.MaxTextLength + 1);
        Assert.False(DisplayKitPolicy.TrySanitizeText(tooLong, allowEmpty: false, out _));
    }

    [Theory]
    [InlineData(null, DisplayAnchor.TopCenter, "top_center")]
    [InlineData("", DisplayAnchor.TopCenter, "top_center")]
    [InlineData("top", DisplayAnchor.TopCenter, "top_center")]
    [InlineData("top-left", DisplayAnchor.TopLeft, "top_left")]
    [InlineData("TopRight", DisplayAnchor.TopRight, "top_right")]
    [InlineData("left", DisplayAnchor.MiddleLeft, "middle_left")]
    [InlineData("center", DisplayAnchor.Center, "center")]
    [InlineData("middle", DisplayAnchor.Center, "center")]
    [InlineData("right", DisplayAnchor.MiddleRight, "middle_right")]
    [InlineData("bottom_left", DisplayAnchor.BottomLeft, "bottom_left")]
    [InlineData("bottom", DisplayAnchor.BottomCenter, "bottom_center")]
    [InlineData("BOTTOM-RIGHT", DisplayAnchor.BottomRight, "bottom_right")]
    public void TryNormalizeAnchor_MapsAllNinePresetsAndAliases(string? raw, DisplayAnchor expected, string expectedName)
    {
        Assert.True(DisplayKitPolicy.TryNormalizeAnchor(raw, out DisplayAnchor anchor, out string name));
        Assert.Equal(expected, anchor);
        Assert.Equal(expectedName, name);
    }

    [Fact]
    public void TryNormalizeAnchor_RejectsUnknown()
    {
        Assert.False(DisplayKitPolicy.TryNormalizeAnchor("upper_corner", out _, out _));
    }

    [Fact]
    public void GetAnchorLayout_MapsNineGridConsistently()
    {
        var tl = DisplayKitPolicy.GetAnchorLayout(DisplayAnchor.TopLeft);
        Assert.Equal(DisplayAlignAxis.Start, tl.VerticalJustify);
        Assert.Equal(DisplayAlignAxis.Start, tl.HorizontalAlign);
        Assert.Equal(DisplayAlignAxis.Start, tl.TextHorizontalAlign);

        var c = DisplayKitPolicy.GetAnchorLayout(DisplayAnchor.Center);
        Assert.Equal(DisplayAlignAxis.Center, c.VerticalJustify);
        Assert.Equal(DisplayAlignAxis.Center, c.HorizontalAlign);
        Assert.Equal(DisplayAlignAxis.Center, c.TextHorizontalAlign);

        var br = DisplayKitPolicy.GetAnchorLayout(DisplayAnchor.BottomRight);
        Assert.Equal(DisplayAlignAxis.End, br.VerticalJustify);
        Assert.Equal(DisplayAlignAxis.End, br.HorizontalAlign);
        Assert.Equal(DisplayAlignAxis.End, br.TextHorizontalAlign);
    }

    [Theory]
    [InlineData(null, "Default")]
    [InlineData("default", "Default")]
    [InlineData("liberationsans", "LiberationSans")]
    [InlineData("RobotoBold", "RobotoBold")]
    [InlineData("robotomonoitalic", "RobotoMonoItalic")]
    [InlineData("RobotoMonoThinItalic", "RobotoMonoThinItalic")]
    public void TryNormalizeFontName_AcceptsOfficial15Fonts(string? raw, string expected)
    {
        Assert.True(DisplayKitPolicy.TryNormalizeFontName(raw, out string canonical));
        Assert.Equal(expected, canonical);
    }

    [Fact]
    public void TryNormalizeFontName_RejectsUnknownFont()
    {
        Assert.False(DisplayKitPolicy.TryNormalizeFontName("ComicSans", out _));
    }

    [Theory]
    [InlineData(null, "Normal")]
    [InlineData("bold", "Bold")]
    [InlineData("ITALIC", "Italic")]
    [InlineData("bold_italic", "BoldAndItalic")]
    [InlineData("BoldAndItalic", "BoldAndItalic")]
    public void TryNormalizeFontStyle_AcceptsValidStyles(string? raw, string expected)
    {
        Assert.True(DisplayKitPolicy.TryNormalizeFontStyle(raw, out string style));
        Assert.Equal(expected, style);
    }

    [Fact]
    public void TryNormalizeFontStyle_RejectsUnknown()
    {
        Assert.False(DisplayKitPolicy.TryNormalizeFontStyle("Underline", out _));
    }

    [Fact]
    public void TryNormalizeDuration_ClampsAndRejectsInvalid()
    {
        Assert.True(DisplayKitPolicy.TryNormalizeDuration(null, out float d0));
        Assert.Equal(0f, d0);

        Assert.True(DisplayKitPolicy.TryNormalizeDuration(0f, out float dZero));
        Assert.Equal(0f, dZero);

        Assert.True(DisplayKitPolicy.TryNormalizeDuration(15.5f, out float d15));
        Assert.Equal(15.5f, d15);

        Assert.True(DisplayKitPolicy.TryNormalizeDuration(99999f, out float dMax));
        Assert.Equal(DisplayKitPolicy.MaxDurationSeconds, dMax);

        Assert.False(DisplayKitPolicy.TryNormalizeDuration(-1f, out _));
        Assert.False(DisplayKitPolicy.TryNormalizeDuration(float.NaN, out _));
        Assert.False(DisplayKitPolicy.TryNormalizeDuration(float.PositiveInfinity, out _));
    }

    [Fact]
    public void TryNormalizeStyle_DefaultsAndClampsNumericBounds()
    {
        Assert.True(DisplayKitPolicy.TryNormalizeStyle(
            anchor: null,
            font: null,
            fontStyle: null,
            fontSize: 999f,
            textColor: null,
            backgroundColor: null,
            borderColor: null,
            borderWidth: 50f,
            borderRadius: 200f,
            padding: -10f,
            maxWidthPercent: 200f,
            opacity: 5f,
            offsetX: -120f,
            offsetY: 120f,
            sortOrder: 9999,
            out DisplayNormalizedStyle style,
            out string errField));

        Assert.Equal("", errField);
        Assert.Equal("top_center", style.AnchorName);
        Assert.Equal("Default", style.FontName);
        Assert.Equal("Normal", style.FontStyleName);
        Assert.Equal(DisplayKitPolicy.MaxFontSize, style.FontSize);
        Assert.True(style.HasBackground);
        Assert.True(style.HasBorder);
        Assert.Equal(DisplayKitPolicy.MaxBorderWidth, style.BorderWidth);
        Assert.Equal(DisplayKitPolicy.MaxBorderRadius, style.BorderRadius);
        Assert.Equal(DisplayKitPolicy.MinPadding, style.Padding);
        Assert.Equal(DisplayKitPolicy.MaxMaxWidthPercent, style.MaxWidthPercent);
        Assert.Equal(DisplayKitPolicy.MaxOpacity, style.Opacity);
        Assert.Equal(DisplayKitPolicy.MinOffsetPercent, style.OffsetX);
        Assert.Equal(DisplayKitPolicy.MaxOffsetPercent, style.OffsetY);
        Assert.Equal(DisplayKitPolicy.MaxSortOrder, style.SortOrder);
    }

    [Fact]
    public void TryNormalizeStyle_TransparentBackgroundAndBorderColorDefaultsWidth()
    {
        Assert.True(DisplayKitPolicy.TryNormalizeStyle(
            anchor: "bottom_right",
            font: "RobotoMonoBold",
            fontStyle: "bold",
            fontSize: 18f,
            textColor: "#00FF88",
            backgroundColor: "transparent",
            borderColor: "#FF0000CC",
            borderWidth: null,
            borderRadius: 4f,
            padding: 12f,
            maxWidthPercent: 40f,
            opacity: 0.9f,
            offsetX: -5f,
            offsetY: 2.5f,
            sortOrder: -20,
            out DisplayNormalizedStyle style,
            out _));

        Assert.False(style.HasBackground);
        Assert.True(style.HasBorder);
        Assert.Equal(1f, style.BorderWidth);
        Assert.Equal(1f, style.BorderR, 2);
        Assert.Equal(0f, style.BorderG, 2);
        Assert.Equal(0f, style.BorderB, 2);
        Assert.Equal(0.8f, style.BorderA, 2);
        Assert.Equal(0f, style.TextR, 2);
        Assert.Equal(1f, style.TextG, 2);
    }

    [Theory]
    [InlineData("bad_anchor", null, null, null, null, null, null, null, "anchor")]
    [InlineData(null, "NoSuchFont", null, null, null, null, null, null, "font")]
    [InlineData(null, null, "Strike", null, null, null, null, null, "font_style")]
    [InlineData(null, null, null, float.NaN, null, null, null, null, "font_size")]
    [InlineData(null, null, null, null, "transparent", null, null, null, "color")]
    [InlineData(null, null, null, null, null, "not-a-color", null, null, "background_color")]
    [InlineData(null, null, null, null, null, null, "badhex", null, "border_color")]
    [InlineData(null, null, null, null, null, null, null, float.PositiveInfinity, "opacity")]
    public void TryNormalizeStyle_ReportsExactInvalidField(
        string? anchor,
        string? font,
        string? fontStyle,
        float? fontSize,
        string? color,
        string? bg,
        string? borderColor,
        float? opacity,
        string expectedField)
    {
        Assert.False(DisplayKitPolicy.TryNormalizeStyle(
            anchor, font, fontStyle, fontSize, color, bg, borderColor,
            null, null, null, null, opacity, null, null, null,
            out _, out string errField));
        Assert.Equal(expectedField, errField);
    }

    [Fact]
    public void TryClampFontSizeAndSortOrder_ClampBoundsAndRejectNonFinite()
    {
        Assert.True(DisplayKitPolicy.TryClampFontSize(2f, out float minFs));
        Assert.Equal(DisplayKitPolicy.MinFontSize, minFs);
        Assert.True(DisplayKitPolicy.TryClampFontSize(999f, out float maxFs));
        Assert.Equal(DisplayKitPolicy.MaxFontSize, maxFs);
        Assert.False(DisplayKitPolicy.TryClampFontSize(float.NaN, out _));
        Assert.False(DisplayKitPolicy.TryClampFontSize(float.NegativeInfinity, out _));

        Assert.Equal(DisplayKitPolicy.MinSortOrder, DisplayKitPolicy.ClampSortOrder(-99999));
        Assert.Equal(DisplayKitPolicy.MaxSortOrder, DisplayKitPolicy.ClampSortOrder(99999));
        Assert.Equal(42, DisplayKitPolicy.ClampSortOrder(42));
    }

    [Fact]
    public void SummarizeAuditText_KeepsShortAndTruncatesLong()
    {
        Assert.Equal("", DisplayKitPolicy.SummarizeAuditText(null));
        Assert.Equal("hello", DisplayKitPolicy.SummarizeAuditText("hello", 120));

        string longText = new string('A', 300);
        string summarized = DisplayKitPolicy.SummarizeAuditText(longText, 120);
        Assert.StartsWith(new string('A', 120) + "...", summarized);
        Assert.Contains("300 chars", summarized);
    }
}
