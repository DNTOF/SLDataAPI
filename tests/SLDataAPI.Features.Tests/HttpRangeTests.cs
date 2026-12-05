// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public sealed class HttpRangeTests
{
    [Theory]
    [InlineData(null, HttpRangeParseKind.None, 0, 0, 0)]
    [InlineData("", HttpRangeParseKind.None, 0, 0, 0)]
    [InlineData("   ", HttpRangeParseKind.None, 0, 0, 0)]
    [InlineData("bytes=0-0", HttpRangeParseKind.Closed, 0, 0, 0)]
    [InlineData("bytes=0-99", HttpRangeParseKind.Closed, 0, 99, 0)]
    [InlineData("BYTES=10-20", HttpRangeParseKind.Closed, 10, 20, 0)]
    [InlineData("  bytes = 5-15  ", HttpRangeParseKind.Closed, 5, 15, 0)]
    [InlineData("bytes=0-", HttpRangeParseKind.OpenEnded, 0, 0, 0)]
    [InlineData("bytes=12345-", HttpRangeParseKind.OpenEnded, 12345, 0, 0)]
    [InlineData("bytes=-1", HttpRangeParseKind.Suffix, 0, 0, 1)]
    [InlineData("bytes=-500", HttpRangeParseKind.Suffix, 0, 0, 500)]
    [InlineData("bytes=0-10, 20-30", HttpRangeParseKind.Ignored, 0, 0, 0)]
    [InlineData("bytes=0-1,2-3,4-5", HttpRangeParseKind.Ignored, 0, 0, 0)]
    [InlineData("items=0-5", HttpRangeParseKind.Ignored, 0, 0, 0)]
    [InlineData("noequals", HttpRangeParseKind.Ignored, 0, 0, 0)]
    [InlineData("bytes=", HttpRangeParseKind.Invalid, 0, 0, 0)]
    [InlineData("bytes=-", HttpRangeParseKind.Invalid, 0, 0, 0)]
    [InlineData("bytes=-0", HttpRangeParseKind.Invalid, 0, 0, 0)]
    [InlineData("bytes=50-10", HttpRangeParseKind.Invalid, 0, 0, 0)]
    [InlineData("bytes=abc-def", HttpRangeParseKind.Invalid, 0, 0, 0)]
    [InlineData("bytes=1-2-3", HttpRangeParseKind.Invalid, 0, 0, 0)]
    [InlineData("bytes=-1-2", HttpRangeParseKind.Invalid, 0, 0, 0)]
    [InlineData("bytes=+0-10", HttpRangeParseKind.Invalid, 0, 0, 0)]
    [InlineData("bytes=0- 10", HttpRangeParseKind.Invalid, 0, 0, 0)]
    [InlineData("bytes=9999999999999999999999999-", HttpRangeParseKind.Invalid, 0, 0, 0)]
    [InlineData("bytes=0-9999999999999999999999999", HttpRangeParseKind.Invalid, 0, 0, 0)]
    [InlineData("bytes=9999999999999999999999999-9999999999999999999999999", HttpRangeParseKind.Invalid, 0, 0, 0)]
    [InlineData("bytes=-9999999999999999999999999", HttpRangeParseKind.Invalid, 0, 0, 0)]
    public void Parse_AllFormsInvalidOverflowAndIgnored(
        string? header,
        HttpRangeParseKind expectedKind,
        long expectedStart,
        long expectedEnd,
        long expectedSuffix)
    {
        ParsedHttpRange parsed = HttpRange.Parse(header);
        Assert.Equal(expectedKind, parsed.Kind);
        Assert.Equal(expectedStart, parsed.Start);
        Assert.Equal(expectedEnd, parsed.End);
        Assert.Equal(expectedSuffix, parsed.SuffixLength);
    }

    [Theory]
    // header, total -> status, start, length, contentRange, shouldAudit
    [InlineData(null, 100, 200, 0, 100, null, true)]
    [InlineData("", 100, 200, 0, 100, null, true)]
    [InlineData(null, 0, 200, 0, 0, null, true)]
    // Multi-range ignored -> 200 full
    [InlineData("bytes=0-10, 20-30", 100, 200, 0, 100, null, true)]
    [InlineData("bytes=0-10, 20-30", 0, 200, 0, 0, null, true)]
    // Unknown unit ignored -> 200 full
    [InlineData("items=0-5", 100, 200, 0, 100, null, true)]
    // Valid closed range
    [InlineData("bytes=0-0", 100, 206, 0, 1, "bytes 0-0/100", true)]
    [InlineData("bytes=0-9", 100, 206, 0, 10, "bytes 0-9/100", true)]
    [InlineData("bytes=10-19", 100, 206, 10, 10, "bytes 10-19/100", false)]
    [InlineData("bytes=90-500", 100, 206, 90, 10, "bytes 90-99/100", false)]
    [InlineData("bytes=0-500", 100, 206, 0, 100, "bytes 0-99/100", true)]
    // Valid open-ended range
    [InlineData("bytes=0-", 100, 206, 0, 100, "bytes 0-99/100", true)]
    [InlineData("bytes=99-", 100, 206, 99, 1, "bytes 99-99/100", false)]
    // Valid suffix range (including suffix > total and suffix == total)
    [InlineData("bytes=-20", 100, 206, 80, 20, "bytes 80-99/100", false)]
    [InlineData("bytes=-100", 100, 206, 0, 100, "bytes 0-99/100", true)]
    [InlineData("bytes=-500", 100, 206, 0, 100, "bytes 0-99/100", true)]
    // Unsatisfiable / invalid -> 416 with bytes */total
    [InlineData("bytes=100-150", 100, 416, 0, 0, "bytes */100", false)]
    [InlineData("bytes=100-", 100, 416, 0, 0, "bytes */100", false)]
    [InlineData("bytes=50-10", 100, 416, 0, 0, "bytes */100", false)]
    [InlineData("bytes=-0", 100, 416, 0, 0, "bytes */100", false)]
    [InlineData("bytes=abc", 100, 416, 0, 0, "bytes */100", false)]
    [InlineData("bytes=999999999999999999999999-", 100, 416, 0, 0, "bytes */100", false)]
    // Total 0 with any single bytes range -> 416
    [InlineData("bytes=0-0", 0, 416, 0, 0, "bytes */0", true)]
    [InlineData("bytes=0-", 0, 416, 0, 0, "bytes */0", true)]
    [InlineData("bytes=-1", 0, 416, 0, 0, "bytes */0", false)]
    [InlineData("bytes=-500", 0, 416, 0, 0, "bytes */0", false)]
    public void Select_ReturnsExpectedStatusStartLengthAndContentRange(
        string? header,
        long total,
        int expectedStatus,
        long expectedStart,
        long expectedLength,
        string? expectedContentRange,
        bool expectedAudit)
    {
        HttpRangeSelection sel = HttpRange.Select(header, total);
        Assert.Equal(expectedStatus, sel.Status);
        Assert.Equal(expectedStart, sel.Start);
        Assert.Equal(expectedLength, sel.Length);
        Assert.Equal(total, sel.TotalLength);
        Assert.Equal(expectedContentRange, sel.ContentRangeHeader);
        Assert.Equal(expectedAudit, sel.ShouldAudit);
    }

    [Fact]
    public void Select_SupportsMultiGigabyteOffsetsWithoutOverflow()
    {
        long total = 5_000_000_000L; // ~5 GB
        HttpRangeSelection sel = HttpRange.Select("bytes=4000000000-4000065535", total);
        Assert.Equal(206, sel.Status);
        Assert.Equal(4_000_000_000L, sel.Start);
        Assert.Equal(65_536L, sel.Length);
        Assert.Equal("bytes 4000000000-4000065535/5000000000", sel.ContentRangeHeader);
        Assert.False(sel.ShouldAudit);

        HttpRangeSelection tail = HttpRange.Select("bytes=-1048576", total);
        Assert.Equal(206, tail.Status);
        Assert.Equal(total - 1_048_576L, tail.Start);
        Assert.Equal(1_048_576L, tail.Length);
        Assert.False(tail.ShouldAudit);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("bytes=0-65535", true)]
    [InlineData("bytes=0-", true)]
    [InlineData("bytes=0-10, 20-30", true)]
    [InlineData("bytes=65536-131071", false)]
    [InlineData("bytes=1-", false)]
    [InlineData("bytes=-1024", false)]
    [InlineData("bytes=bad", false)]
    public void ShouldAuditPreRangeError_OnlyAuditsMissingOrZeroStartRanges(string? header, bool expected)
    {
        Assert.Equal(expected, HttpRange.ShouldAuditPreRangeError(header));
    }

    [Theory]
    [InlineData("0", true, 0.0)]
    [InlineData("5000", true, 5000.0)]
    [InlineData("1234.5", true, 1234.5)]
    [InlineData("  250  ", true, 250.0)]
    [InlineData("", false, 0.0)]
    [InlineData(null, false, 0.0)]
    [InlineData("-1", false, 0.0)]
    [InlineData("+10", false, 0.0)]
    [InlineData("1e5", false, 0.0)]
    [InlineData("NaN", false, 0.0)]
    [InlineData("Infinity", false, 0.0)]
    [InlineData("abc", false, 0.0)]
    public void TryParseTimeSeekMs_ValidatesNonNegativeDecimalMilliseconds(string? raw, bool expectedOk, double expectedMs)
    {
        bool ok = HttpRange.TryParseTimeSeekMs(raw, out double actual);
        Assert.Equal(expectedOk, ok);
        if (expectedOk)
            Assert.Equal(expectedMs, actual, precision: 6);
    }

    [Fact]
    public void SelectForWavTimeSeek_MapsMsTo48kWavByteOffsetAndAlwaysAudits()
    {
        // 10s WAV = 44 + 480000 * 2 = 960044 bytes
        long total = 44L + 10_000L * 48L * 2L;

        HttpRangeSelection atZero = HttpRange.SelectForWavTimeSeek(0.0, total);
        Assert.Equal(206, atZero.Status);
        Assert.Equal(44L, atZero.Start);
        Assert.Equal(total - 44L, atZero.Length);
        Assert.Equal($"bytes 44-{total - 1}/{total}", atZero.ContentRangeHeader);
        Assert.True(atZero.ShouldAudit);

        HttpRangeSelection atMid = HttpRange.SelectForWavTimeSeek(5000.0, total);
        Assert.Equal(206, atMid.Status);
        Assert.Equal(44L + 240_000L * 2L, atMid.Start);
        Assert.Equal(480_000L, atMid.Length);
        Assert.Equal($"bytes 480044-{total - 1}/{total}", atMid.ContentRangeHeader);
        Assert.True(atMid.ShouldAudit);

        // At exact end -> 416
        HttpRangeSelection atEnd = HttpRange.SelectForWavTimeSeek(10000.0, total);
        Assert.Equal(416, atEnd.Status);
        Assert.Equal($"bytes */{total}", atEnd.ContentRangeHeader);
        Assert.True(atEnd.ShouldAudit);

        // Empty 44-byte WAV at t=0 -> 416
        HttpRangeSelection emptyWav = HttpRange.SelectForWavTimeSeek(0.0, 44L);
        Assert.Equal(416, emptyWav.Status);
        Assert.Equal("bytes */44", emptyWav.ContentRangeHeader);
        Assert.True(emptyWav.ShouldAudit);
    }
}
