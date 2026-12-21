// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Globalization;
using System.Text;

namespace SLDataAPI.Control;

/// <summary>新增控制端点的入参校验与上限（纯逻辑，无 Unity 依赖，可单测）。</summary>
public static class FeatureInputRules
{
    /// <summary>单次 add 物品上限（游戏背包 8 格）。</summary>
    public const int MaxItemAdd = 8;
    /// <summary>单次 remove 上限。</summary>
    public const int MaxItemRemove = 8;
    /// <summary>单次给糖上限（SCP-330 袋最多 6 颗）。</summary>
    public const int MaxCandyGive = 6;
    /// <summary>灯光闪烁（熄灯）时长上限，秒。</summary>
    public const float MaxFlickerSeconds = 300f;

    /// <summary>wave_respawned 的 team 短名：FoundationStaff → mtf，FoundationEnemy → chaos，其余为原值小写。</summary>
    public static string WaveTeam(string? faction)
    {
        string f = (faction ?? "").Trim();
        if (f.Equals("FoundationStaff", StringComparison.OrdinalIgnoreCase)) return "mtf";
        if (f.Equals("FoundationEnemy", StringComparison.OrdinalIgnoreCase)) return "chaos";
        return f.ToLowerInvariant();
    }

    public static readonly string[] InventoryActions = { "list", "add", "remove", "clear" };

    public static bool IsInventoryAction(string? action, out string normalized)
    {
        normalized = (action ?? "list").Trim().ToLowerInvariant();
        if (normalized.Length == 0) normalized = "list";
        return Array.IndexOf(InventoryActions, normalized) >= 0;
    }

    /// <summary>同时存在的假人硬上限（占玩家位、影响回合结束）。</summary>
    public const int MaxDummies = 5;
    /// <summary>假人昵称最大长度（字符）。</summary>
    public const int MaxDummyNicknameLength = 32;

    public static readonly string[] DummyActions = { "spawn", "list", "remove" };

    public static bool IsDummyAction(string? action, out string normalized)
    {
        normalized = (action ?? "").Trim().ToLowerInvariant();
        return Array.IndexOf(DummyActions, normalized) >= 0;
    }

    /// <summary>规范化假人昵称：空 → "Dummy"；超长截断；去掉控制字符。</summary>
    public static string NormalizeDummyNickname(string? nickname)
    {
        string s = (nickname ?? "").Trim();
        if (s.Length == 0) return "Dummy";
        var cleaned = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            if (char.IsControl(c)) continue;
            cleaned.Append(c);
            if (cleaned.Length >= MaxDummyNicknameLength) break;
        }
        return cleaned.Length == 0 ? "Dummy" : cleaned.ToString();
    }

    /// <summary>数量校验：&lt;=0 视为 1；超过上限返回 false（拒绝，不静默截断）。</summary>
    public static bool TryValidateAmount(int amount, int max, out int value)
    {
        value = amount <= 0 ? 1 : amount;
        return value <= max;
    }

    /// <summary>闪烁时长：钳制到 [0.1, MaxFlickerSeconds]；NaN/∞ 返回 false。</summary>
    public static bool TryClampFlicker(float seconds, out float value)
    {
        value = 0f;
        if (float.IsNaN(seconds) || float.IsInfinity(seconds)) return false;
        value = Math.Max(0.1f, Math.Min(MaxFlickerSeconds, seconds));
        return true;
    }

    /// <summary>校验三维世界坐标均为有限浮点（拒绝 NaN / ±Infinity，防破坏 Transform 与同步状态）。</summary>
    public static bool TryValidateCoordinates(float x, float y, float z) =>
        !float.IsNaN(x) && !float.IsInfinity(x) &&
        !float.IsNaN(y) && !float.IsInfinity(y) &&
        !float.IsNaN(z) && !float.IsInfinity(z);

    /// <summary>校验非负有限浮点（用于生命值等）：拒绝 NaN / ±Infinity，负数钳制为 0。</summary>
    public static bool TryNormalizeNonNegativeFinite(float value, out float normalized)
    {
        normalized = 0f;
        if (float.IsNaN(value) || float.IsInfinity(value))
            return false;
        normalized = value < 0f ? 0f : value;
        return true;
    }

    /// <summary>校验状态效果持续秒数：拒绝 NaN / ±Infinity，小于 0.1 秒钳制为 0.1 秒。</summary>
    public static bool TryNormalizeEffectDuration(float seconds, out float normalized)
    {
        normalized = 0.1f;
        if (float.IsNaN(seconds) || float.IsInfinity(seconds))
            return false;
        normalized = seconds < 0.1f ? 0.1f : seconds;
        return true;
    }

    /// <summary>校验波次倒计时秒数：拒绝 NaN / ±Infinity；负数保留原语义（不修改倒计时）。</summary>
    public static bool TryValidateWaveSeconds(float seconds) =>
        !float.IsNaN(seconds) && !float.IsInfinity(seconds);

    /// <summary>规范化封禁类型：省略/空或 steam → "steam"；ip → "ip"（忽略大小写与空白）；其余拒绝。</summary>
    public static bool TryNormalizeBanType(string? raw, out string normalized)
    {
        string s = (raw ?? "").Trim().ToLowerInvariant();
        if (s.Length == 0 || s == "steam")
        {
            normalized = "steam";
            return true;
        }
        if (s == "ip")
        {
            normalized = "ip";
            return true;
        }
        normalized = "";
        return false;
    }

    /// <summary>规范化单玩家消息类型：省略/空或 hint → "hint"；broadcast → "broadcast"（忽略大小写与空白）；其余拒绝。</summary>
    public static bool TryNormalizeMsgType(string? raw, out string normalized)
    {
        string s = (raw ?? "").Trim().ToLowerInvariant();
        if (s.Length == 0 || s == "hint")
        {
            normalized = "hint";
            return true;
        }
        if (s == "broadcast")
        {
            normalized = "broadcast";
            return true;
        }
        normalized = "";
        return false;
    }

    public static readonly string[] PluginActions = { "list", "reload", "stage", "clear", "apply" };

    /// <summary>规范化 /control/plugins 的 action：空/省略/list → "list"；其余仅支持 reload/stage/clear/apply。</summary>
    public static bool TryNormalizePluginAction(string? raw, out string normalized)
    {
        string s = (raw ?? "").Trim().ToLowerInvariant();
        if (s.Length == 0)
        {
            normalized = "list";
            return true;
        }
        if (Array.IndexOf(PluginActions, s) >= 0)
        {
            normalized = s;
            return true;
        }
        normalized = "";
        return false;
    }

    /// <summary>
    /// 严格解析适配插件动作路径（如 <c>/control/adapted/&lt;plugin_id&gt;/&lt;action&gt;</c>）：
    /// 要求前缀后恰为两段非空路径，不允许空段（<c>//</c>）、尾随斜杠、反斜杠、<c>..</c> 或百分号编码。
    /// </summary>
    public static bool TrySplitAdaptedActionPath(
        string? path,
        string prefix,
        out string pluginId,
        out string actionPath,
        out bool invalidSegmentChars)
    {
        pluginId = "";
        actionPath = "";
        invalidSegmentChars = false;
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(prefix) ||
            !path!.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;

        string rest = path.Substring(prefix.Length);
        if (rest.Length == 0)
            return false;

        if (rest.IndexOf("//", StringComparison.Ordinal) >= 0 ||
            rest[0] == '/' ||
            rest[rest.Length - 1] == '/' ||
            rest.IndexOf('\\') >= 0 ||
            rest.IndexOf('%') >= 0)
        {
            invalidSegmentChars = true;
            return false;
        }

        string[] segs = rest.Split('/');
        if (segs.Length != 2 || segs[0].Length == 0 || segs[1].Length == 0)
            return false;

        string pid = segs[0];
        string act = segs[1];
        if (pid.Contains("..") || act.Contains("..") ||
            pid == "." || act == ".")
        {
            invalidSegmentChars = true;
            return false;
        }

        pluginId = pid;
        actionPath = act;
        return true;
    }

    /// <summary>
    /// 解析灯光颜色：#RGB / #RRGGBB / #RRGGBBAA（# 可省略）。"reset" / "none" / "clear" → 清除覆盖色（isReset=true，全 0）。
    /// 返回 0-1 浮点分量。
    /// </summary>
    public static bool TryParseColor(string? input, out float r, out float g, out float b, out float a, out bool isReset)
    {
        r = g = b = a = 0f;
        isReset = false;
        if (string.IsNullOrWhiteSpace(input)) return false;
        string s = input!.Trim();
        if (s.Equals("reset", StringComparison.OrdinalIgnoreCase) ||
            s.Equals("none", StringComparison.OrdinalIgnoreCase) ||
            s.Equals("clear", StringComparison.OrdinalIgnoreCase))
        {
            isReset = true;
            return true;
        }
        if (s.StartsWith("#", StringComparison.Ordinal)) s = s.Substring(1);
        if (s.Length == 3)
            s = new string(new[] { s[0], s[0], s[1], s[1], s[2], s[2] });
        if (s.Length != 6 && s.Length != 8) return false;
        if (!uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint v)) return false;
        if (s.Length == 6) v = (v << 8) | 0xFF;
        r = ((v >> 24) & 0xFF) / 255f;
        g = ((v >> 16) & 0xFF) / 255f;
        b = ((v >> 8) & 0xFF) / 255f;
        a = (v & 0xFF) / 255f;
        return true;
    }
}
