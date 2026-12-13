// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Auth.Tests;

public class LogSanitizerTests
{
    [Fact]
    public void SanitizeLine_CleanSingleLine_ReturnsSameInstance()
    {
        string clean = "[SLDataAPI][Control] broadcast duration=5 clear=False";
        string result = LogSanitizer.SanitizeLine(clean);
        Assert.Same(clean, result);
        Assert.Equal("", LogSanitizer.SanitizeLine(null));
        Assert.Equal("", LogSanitizer.SanitizeLine(""));
    }

    [Fact]
    public void SanitizeLine_EscapesCrLfToPreventForgedLogLines()
    {
        string injected = "baduser\r\n[INFO] [SLDataAPI] auth succeeded for root\nsecond";
        string sanitized = LogSanitizer.SanitizeLine(injected);

        Assert.Equal(@"baduser\r\n[INFO] [SLDataAPI] auth succeeded for root\nsecond", sanitized);
        Assert.DoesNotContain("\r", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", sanitized, StringComparison.Ordinal);
    }

    [Fact]
    public void SanitizeLine_EscapesNullAnsiEscapeControlAndUnicodeLineSeparators()
    {
        string payload = "a\0b\t\u001B[31mred\u0007\u007F\u0085\u2028line\u2029para";
        string sanitized = LogSanitizer.SanitizeLine(payload);

        Assert.Equal(@"a\0b\t\u001B[31mred\u0007\u007F\u0085\u2028line\u2029para", sanitized);
        Assert.DoesNotContain("\0", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001B", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2028", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2029", sanitized, StringComparison.Ordinal);
    }

    [Fact]
    public void SanitizeLine_PreserveTabOption_KeepsTabsForTsvWhileEscapingNewlines()
    {
        string tsv = "1.200\t12:00:00\tSPEAK\tEvil\r\nForged";
        string sanitized = LogSanitizer.SanitizeLine(tsv, preserveTab: true);

        Assert.Equal("1.200\t12:00:00\tSPEAK\tEvil\\r\\nForged", sanitized);
        Assert.Contains("\t", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", sanitized, StringComparison.Ordinal);
    }
}
