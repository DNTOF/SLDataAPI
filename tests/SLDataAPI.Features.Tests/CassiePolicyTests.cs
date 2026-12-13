// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public class CassiePolicyTests : IDisposable
{
    public CassiePolicyTests() => Localization.SetLanguage("zh-CN");
    public void Dispose() => Localization.SetLanguage("zh-CN");

    [Fact]
    public void TrySanitizeTranslation_OptionalEmptyAndFiltersControlAndFormatChars()
    {
        Assert.True(CassiePolicy.TrySanitizeTranslation(null, out string sNull, out string eNull));
        Assert.Equal("", sNull);
        Assert.Equal("", eNull);

        Assert.True(CassiePolicy.TrySanitizeTranslation("   \0\u0007\u200B\uFEFF  ", out string sBlank, out _));
        Assert.Equal("", sBlank);

        // 换行/制表折叠为空格，控制字符与 Unicode Cf 不可见字符剔除
        string raw = "  警报\r\n第二行\0\u0007\u001B[31m\t\u202E反转\u200B完成  ";
        Assert.True(CassiePolicy.TrySanitizeTranslation(raw, out string clean, out _));
        Assert.Equal("警报 第二行[31m 反转完成", clean);
        Assert.DoesNotContain("\r", clean, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", clean, StringComparison.Ordinal);
        Assert.DoesNotContain("\0", clean, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001B", clean, StringComparison.Ordinal);
        Assert.DoesNotContain("\u202E", clean, StringComparison.Ordinal);
        Assert.DoesNotContain("\u200B", clean, StringComparison.Ordinal);
    }

    [Fact]
    public void TrySanitizeTranslation_EnforcesMaxLength()
    {
        string exact = new string('播', CassiePolicy.MaxTranslationLength);
        Assert.True(CassiePolicy.TrySanitizeTranslation(exact, out string ok, out string err));
        Assert.Equal(CassiePolicy.MaxTranslationLength, ok.Length);
        Assert.Equal("", err);

        string over = new string('播', CassiePolicy.MaxTranslationLength + 1);
        Assert.False(CassiePolicy.TrySanitizeTranslation(over, out _, out string overErr));
        Assert.Contains(CassiePolicy.MaxTranslationLength.ToString(), overErr);

        string huge = new string('X', CassiePolicy.MaxTranslationLength * 5);
        Assert.False(CassiePolicy.TrySanitizeTranslation(huge, out _, out string hugeErr));
        Assert.False(string.IsNullOrEmpty(hugeErr));
    }

    [Fact]
    public void AdmissionGuard_EnforcesGlobalPendingQueueLimit_WithoutConsumingKeyQuota()
    {
        DateTime now = new DateTime(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);
        var guard = new CassieAdmissionGuard(
            maxPendingQueue: 3,
            maxPerKeyInWindow: 2,
            rateWindow: TimeSpan.FromSeconds(30),
            utcNow: () => now);

        // 全局待播队列已满（3/3）-> 返回 429 与明确错误码 cassie_queue_full
        var full = guard.TryAdmit("key-a", currentPendingCount: 3);
        Assert.False(full.Allowed);
        Assert.Equal(429, full.Status);
        Assert.Equal(CassiePolicy.CodeQueueFull, full.Code);
        Assert.Equal(3, full.PendingCount);
        Assert.Equal(3, full.MaxPending);

        // 队满拒绝不应消耗 key-a 的限频配额：队列清空后仍可使用全部 2 次配额
        Assert.True(guard.TryAdmit("key-a", currentPendingCount: 0).Allowed);
        Assert.True(guard.TryAdmit("key-a", currentPendingCount: 1).Allowed);

        var rateLimited = guard.TryAdmit("key-a", currentPendingCount: 2);
        Assert.False(rateLimited.Allowed);
        Assert.Equal(429, rateLimited.Status);
        Assert.Equal(CassiePolicy.CodeRateLimited, rateLimited.Code);
        Assert.True(rateLimited.RetryAfterSeconds > 0);
    }

    [Fact]
    public void AdmissionGuard_RateLimitsPerKeyIndependently_AndRecoversAfterWindow()
    {
        DateTime now = new DateTime(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);
        var guard = new CassieAdmissionGuard(
            maxPendingQueue: 16,
            maxPerKeyInWindow: 2,
            rateWindow: TimeSpan.FromSeconds(30),
            utcNow: () => now);

        Assert.True(guard.TryAdmit("key-a", 0).Allowed);
        now = now.AddSeconds(5);
        Assert.True(guard.TryAdmit("key-a", 0).Allowed);

        // key-a 达上限
        var deniedA = guard.TryAdmit("key-a", 0);
        Assert.False(deniedA.Allowed);
        Assert.Equal(CassiePolicy.CodeRateLimited, deniedA.Code);
        Assert.Equal(25, deniedA.RetryAfterSeconds);

        // key-b 配额完全独立，不受 key-a 影响
        Assert.True(guard.TryAdmit("key-b", 0).Allowed);
        Assert.True(guard.TryAdmit("key-b", 0).Allowed);
        Assert.False(guard.TryAdmit("key-b", 0).Allowed);

        // 推进 26 秒：key-a 第一条记录（t=0）滑出 30 秒窗口，恢复放行
        now = now.AddSeconds(26);
        Assert.True(guard.TryAdmit("key-a", 0).Allowed);
    }
}
