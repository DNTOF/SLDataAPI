// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using SLDataAPI.Services;

namespace SLDataAPI.Control;

/// <summary>
/// /control/broadcast 与 /control/staffchat 的请求校验与时长钳制。
/// 时长规则与 /control/moderation/msg 一致：≤0 回落到 5 秒，上限 60 秒。
/// 无 Unity / LabAPI 依赖，可供单元测试直接链接。
/// </summary>
public static class ControlMessageValidation
{
    public const int MaxMessageLength = 500;
    public const float DefaultDurationSeconds = 5f;
    public const float MaxDurationSeconds = 60f;

    /// <summary>
    /// 校验必填 message：空白或仅含不可见/空标签 → 缺少字段；超长 → 带实际长度的中文错误。
    /// </summary>
    public static bool TryValidateMessage(string? message, out string error) =>
        TryValidateAndSanitizeMessage(message, out _, out error);

    /// <summary>
    /// 校验并净化广播/提示文本：
    ///   - 清除全部 Unicode <c>Cf</c> 不可见字符与控制字符（保留换行）；
    ///   - 富文本标签按广播安全白名单过滤（仅放行 b/i/u/s 与合法 color，剥离 size/voffset/pos/sprite 等高危标签）；
    ///   - 去除标签后无可见字符拒绝为空白；净化后长度上限 <see cref="MaxMessageLength"/>。
    /// </summary>
    public static bool TryValidateAndSanitizeMessage(string? message, out string sanitized, out string error)
    {
        sanitized = "";
        if (string.IsNullOrWhiteSpace(message))
        {
            error = Localization.B(185);
            return false;
        }

        string stripped = RichTextSanitizer.StripControlAndFormatChars(
            message,
            allowNewlines: true,
            allowTabs: false,
            maxOutputLength: MaxMessageLength * 8,
            out bool exceededRaw);
        if (exceededRaw)
        {
            error = Localization.BF(183,
                message!.Length, MaxMessageLength);
            return false;
        }

        string filtered = RichTextSanitizer.SanitizeBroadcastTmpTags(stripped);
        if (!RichTextSanitizer.HasVisibleContent(filtered))
        {
            error = Localization.B(185);
            return false;
        }

        if (filtered.Length > MaxMessageLength)
        {
            error = Localization.BF(183,
                filtered.Length, MaxMessageLength);
            return false;
        }

        sanitized = filtered;
        error = "";
        return true;
    }

    /// <summary>
    /// 与 /control/moderation/msg 相同的显示时长钳制：NaN 或 ≤0 回落到 5 秒，+∞ 或超限钳制到 60 秒。
    /// </summary>
    public static float ClampDurationSeconds(float durationSeconds)
    {
        if (float.IsNaN(durationSeconds) || durationSeconds <= 0f)
            return DefaultDurationSeconds;
        if (float.IsPositiveInfinity(durationSeconds) || durationSeconds > MaxDurationSeconds)
            return MaxDurationSeconds;
        return durationSeconds;
    }
}
