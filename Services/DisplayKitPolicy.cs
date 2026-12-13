// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Text;
using SLDataAPI.Control;

namespace SLDataAPI.Services;

/// <summary>SCP:SL 15.0 DisplayKit 画布 9 宫格屏幕锚点预设。</summary>
public enum DisplayAnchor
{
    TopLeft,
    TopCenter,
    TopRight,
    MiddleLeft,
    Center,
    MiddleRight,
    BottomLeft,
    BottomCenter,
    BottomRight,
}

/// <summary>Flex 主轴/交叉轴通用对齐方向（纯逻辑抽象，隔离 Unity UIElements 枚举依赖）。</summary>
public enum DisplayAlignAxis
{
    Start,
    Center,
    End,
}

/// <summary>锚点对应的容器 Flexbox 布局与文本水平对齐方案。</summary>
public readonly struct DisplayAnchorLayout
{
    public DisplayAlignAxis VerticalJustify { get; }
    public DisplayAlignAxis HorizontalAlign { get; }
    public DisplayAlignAxis TextHorizontalAlign { get; }

    public DisplayAnchorLayout(
        DisplayAlignAxis verticalJustify,
        DisplayAlignAxis horizontalAlign,
        DisplayAlignAxis textHorizontalAlign)
    {
        VerticalJustify = verticalJustify;
        HorizontalAlign = horizontalAlign;
        TextHorizontalAlign = textHorizontalAlign;
    }
}

/// <summary>规整后的 DisplayKit 画布样式参数（纯逻辑结果）。</summary>
public sealed class DisplayNormalizedStyle
{
    public DisplayAnchor Anchor { get; set; } = DisplayAnchor.TopCenter;
    public string AnchorName { get; set; } = "top_center";
    public string FontName { get; set; } = "Default";
    public string FontStyleName { get; set; } = "Normal";
    public float FontSize { get; set; } = DisplayKitPolicy.DefaultFontSize;

    public float TextR { get; set; } = 1f;
    public float TextG { get; set; } = 1f;
    public float TextB { get; set; } = 1f;
    public float TextA { get; set; } = 1f;

    public bool HasBackground { get; set; } = true;
    public float BgR { get; set; }
    public float BgG { get; set; }
    public float BgB { get; set; }
    public float BgA { get; set; } = DisplayKitPolicy.DefaultBackgroundAlpha;

    public bool HasBorder { get; set; }
    public float BorderWidth { get; set; }
    public float BorderR { get; set; } = 1f;
    public float BorderG { get; set; } = 1f;
    public float BorderB { get; set; } = 1f;
    public float BorderA { get; set; } = 0.6f;

    public float Padding { get; set; } = DisplayKitPolicy.DefaultPadding;
    public float BorderRadius { get; set; } = DisplayKitPolicy.DefaultBorderRadius;
    public float MaxWidthPercent { get; set; } = DisplayKitPolicy.DefaultMaxWidthPercent;
    public float Opacity { get; set; } = DisplayKitPolicy.DefaultOpacity;
    public float OffsetX { get; set; }
    public float OffsetY { get; set; }
    public int SortOrder { get; set; }
}

/// <summary>单条由 SLDataAPI 托管的 DisplayKit 画布状态摘要（不含 IP）。</summary>
public sealed class DisplayKitEntryInfo
{
    public string key { get; set; } = "";
    public int canvas_id { get; set; }
    public string scope { get; set; } = "global";
    public string? target_userid { get; set; }
    public string? target_nickname { get; set; }
    public int? target_player_id { get; set; }
    public bool visible { get; set; }
    public bool persist_across_rounds { get; set; }
    public string anchor { get; set; } = "top_center";
    public int sort_order { get; set; }
    public int text_length { get; set; }
    public int observer_count { get; set; }
    public int constructed_count { get; set; }
    public string created_at { get; set; } = "";
    public string? expires_at { get; set; }
}

/// <summary>DisplayKit 托管画布完整只读列表响应。</summary>
public sealed class DisplayKitStatusSummary
{
    public bool available { get; set; }
    public int managed_count { get; set; }
    public int max_managed { get; set; } = DisplayKitPolicy.MaxManagedCanvases;
    public int server_total_canvases { get; set; }
    public List<DisplayKitEntryInfo> entries { get; set; } = new();
}

/// <summary>用于 <c>/control/map/status</c> 的精简 DisplayKit 只读状态摘要。</summary>
public sealed class DisplayKitCompactStatus
{
    public bool available { get; set; }
    public int managed_count { get; set; }
    public int max_managed { get; set; } = DisplayKitPolicy.MaxManagedCanvases;
    public int server_total_canvases { get; set; }
}

/// <summary>
/// SCP:SL 15.0 <c>DisplayKit</c> 受控端点的纯逻辑校验与参数规整策略（无 Unity / LabAPI 依赖，供单元测试直接链接）。
/// </summary>
public static class DisplayKitPolicy
{
    public const int MaxManagedCanvases = 16;
    public const int MaxKeyLength = 64;
    public const int MaxTextLength = 2048;
    public const float MaxDurationSeconds = 3600f;

    public const float MinFontSize = 8f;
    public const float MaxFontSize = 120f;
    public const float DefaultFontSize = 20f;

    public const float MinOpacity = 0f;
    public const float MaxOpacity = 1f;
    public const float DefaultOpacity = 1f;

    public const float MinPadding = 0f;
    public const float MaxPadding = 100f;
    public const float DefaultPadding = 10f;

    public const float MinBorderRadius = 0f;
    public const float MaxBorderRadius = 64f;
    public const float DefaultBorderRadius = 6f;

    public const float MinBorderWidth = 0f;
    public const float MaxBorderWidth = 16f;

    public const float MinMaxWidthPercent = 10f;
    public const float MaxMaxWidthPercent = 100f;
    public const float DefaultMaxWidthPercent = 60f;

    public const float MinOffsetPercent = -50f;
    public const float MaxOffsetPercent = 50f;

    public const int MinSortOrder = -1000;
    public const int MaxSortOrder = 1000;

    public const float DefaultBackgroundAlpha = 0.65f;

    public static readonly string[] ValidActions = { "list", "show", "update", "visibility", "remove", "clear" };

    /// <summary>15.0 <c>DisplayKit.Enums.FontType</c> 全部 22 个官方字体名称（不区分大小写映射至规范名）。</summary>
    private static readonly Dictionary<string, string> OfficialFontNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Default"] = "Default",
        ["LiberationSans"] = "LiberationSans",
        ["RobotoRegular"] = "RobotoRegular",
        ["RobotoItalic"] = "RobotoItalic",
        ["RobotoBold"] = "RobotoBold",
        ["RobotoBoldItalic"] = "RobotoBoldItalic",
        ["RobotoLight"] = "RobotoLight",
        ["RobotoLightItalic"] = "RobotoLightItalic",
        ["RobotoMedium"] = "RobotoMedium",
        ["RobotoMediumItalic"] = "RobotoMediumItalic",
        ["RobotoThin"] = "RobotoThin",
        ["RobotoThinItalic"] = "RobotoThinItalic",
        ["RobotoMonoRegular"] = "RobotoMonoRegular",
        ["RobotoMonoItalic"] = "RobotoMonoItalic",
        ["RobotoMonoBold"] = "RobotoMonoBold",
        ["RobotoMonoBoldItalic"] = "RobotoMonoBoldItalic",
        ["RobotoMonoLight"] = "RobotoMonoLight",
        ["RobotoMonoLightItalic"] = "RobotoMonoLightItalic",
        ["RobotoMonoMedium"] = "RobotoMonoMedium",
        ["RobotoMonoMediumItalic"] = "RobotoMonoMediumItalic",
        ["RobotoMonoThin"] = "RobotoMonoThin",
        ["RobotoMonoThinItalic"] = "RobotoMonoThinItalic",
    };

    private static readonly Dictionary<string, string> OfficialFontStyles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Normal"] = "Normal",
        ["Bold"] = "Bold",
        ["Italic"] = "Italic",
        ["BoldAndItalic"] = "BoldAndItalic",
        ["BoldItalic"] = "BoldAndItalic",
    };

    /// <summary>校验并规整 <c>/control/admin/display</c> 的 <c>action</c>。</summary>
    public static bool TryNormalizeAction(string? rawAction, out string normalized)
    {
        if (string.IsNullOrWhiteSpace(rawAction))
        {
            normalized = "";
            return false;
        }

        string a = rawAction!.Trim().ToLowerInvariant();
        if (a is "list" or "show" or "update" or "visibility" or "remove" or "clear")
        {
            normalized = a;
            return true;
        }

        normalized = "";
        return false;
    }

    /// <summary>
    /// 校验逻辑画布键（<c>key</c>）：必填、去首尾空白后 1..64 字符，
    /// 仅允许 ASCII 字母、数字、点、下划线、连字符与冒号（<c>[A-Za-z0-9._:-]</c>）。
    /// </summary>
    public static bool TryValidateKey(string? rawKey, out string key)
    {
        key = "";
        if (string.IsNullOrWhiteSpace(rawKey))
            return false;

        string trimmed = rawKey!.Trim();
        if (trimmed.Length == 0 || trimmed.Length > MaxKeyLength)
            return false;

        for (int i = 0; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            bool ok = (c >= 'a' && c <= 'z') ||
                      (c >= 'A' && c <= 'Z') ||
                      (c >= '0' && c <= '9') ||
                      c == '.' || c == '_' || c == '-' || c == ':';
            if (!ok)
                return false;
        }

        key = trimmed;
        return true;
    }

    /// <summary>判断目标参数是否表示全局画布（空、null、<c>all</c> 或 <c>*</c>）。</summary>
    public static bool IsGlobalTarget(string? rawTarget)
    {
        if (string.IsNullOrWhiteSpace(rawTarget))
            return true;
        string t = rawTarget!.Trim();
        return t.Equals("all", StringComparison.OrdinalIgnoreCase) || t == "*";
    }

    /// <summary>
    /// 清洗并校验画布文本内容：清除 Unicode <c>Cf</c> 不可见字符、NUL 与非换行/制表控制字符，
    /// 剥离全部 TMP 富文本标签（DisplayKit 已有独立样式参数，不允许正文注入 <c>&lt;size&gt;</c>/<c>&lt;sprite&gt;</c> 等标签），
    /// 统一换行符为 <c>\n</c>，限制长度不超过 <see cref="MaxTextLength"/>；<paramref name="allowEmpty"/> 为 false 时拒绝纯空白文本。
    /// </summary>
    public static bool TrySanitizeText(string? rawText, bool allowEmpty, out string sanitized)
    {
        sanitized = "";
        if (rawText == null)
            return allowEmpty;

        string stripped = RichTextSanitizer.StripControlAndFormatChars(
            rawText,
            allowNewlines: true,
            allowTabs: true,
            maxOutputLength: MaxTextLength * 4,
            out bool exceededRaw);
        if (exceededRaw)
            return false;

        string result = RichTextSanitizer.StripAllTmpTags(stripped);
        if (result.Length > MaxTextLength)
            return false;

        if (!allowEmpty && string.IsNullOrWhiteSpace(result))
            return false;

        sanitized = result;
        return true;
    }

    /// <summary>将调用方 API Key 标识规整为用于画布隔离的归属者键（空值统一归入匿名槽位）。</summary>
    public static string NormalizeOwnerKey(string? rawOwnerKey) =>
        string.IsNullOrWhiteSpace(rawOwnerKey) ? "__anonymous__" : rawOwnerKey!.Trim();

    /// <summary>解析 9 宫格锚点名称（缺省默认 <c>top_center</c>；兼容短别名与连字符/驼峰写法）。</summary>
    public static bool TryNormalizeAnchor(string? rawAnchor, out DisplayAnchor anchor, out string canonicalName)
    {
        if (string.IsNullOrWhiteSpace(rawAnchor))
        {
            anchor = DisplayAnchor.TopCenter;
            canonicalName = "top_center";
            return true;
        }

        string token = rawAnchor!.Trim().Replace("-", "_").Replace(" ", "_").ToLowerInvariant();
        switch (token)
        {
            case "top_left":
            case "topleft":
                anchor = DisplayAnchor.TopLeft;
                canonicalName = "top_left";
                return true;
            case "top_center":
            case "topcenter":
            case "top":
                anchor = DisplayAnchor.TopCenter;
                canonicalName = "top_center";
                return true;
            case "top_right":
            case "topright":
                anchor = DisplayAnchor.TopRight;
                canonicalName = "top_right";
                return true;
            case "middle_left":
            case "middleleft":
            case "center_left":
            case "left":
                anchor = DisplayAnchor.MiddleLeft;
                canonicalName = "middle_left";
                return true;
            case "center":
            case "middle":
            case "middle_center":
            case "middlecenter":
                anchor = DisplayAnchor.Center;
                canonicalName = "center";
                return true;
            case "middle_right":
            case "middleright":
            case "center_right":
            case "right":
                anchor = DisplayAnchor.MiddleRight;
                canonicalName = "middle_right";
                return true;
            case "bottom_left":
            case "bottomleft":
                anchor = DisplayAnchor.BottomLeft;
                canonicalName = "bottom_left";
                return true;
            case "bottom_center":
            case "bottomcenter":
            case "bottom":
                anchor = DisplayAnchor.BottomCenter;
                canonicalName = "bottom_center";
                return true;
            case "bottom_right":
            case "bottomright":
                anchor = DisplayAnchor.BottomRight;
                canonicalName = "bottom_right";
                return true;
            default:
                anchor = DisplayAnchor.TopCenter;
                canonicalName = "";
                return false;
        }
    }

    /// <summary>将 9 宫格锚点映射为 Flexbox 容器布局与文本对齐方向。</summary>
    public static DisplayAnchorLayout GetAnchorLayout(DisplayAnchor anchor) => anchor switch
    {
        DisplayAnchor.TopLeft => new DisplayAnchorLayout(DisplayAlignAxis.Start, DisplayAlignAxis.Start, DisplayAlignAxis.Start),
        DisplayAnchor.TopCenter => new DisplayAnchorLayout(DisplayAlignAxis.Start, DisplayAlignAxis.Center, DisplayAlignAxis.Center),
        DisplayAnchor.TopRight => new DisplayAnchorLayout(DisplayAlignAxis.Start, DisplayAlignAxis.End, DisplayAlignAxis.End),
        DisplayAnchor.MiddleLeft => new DisplayAnchorLayout(DisplayAlignAxis.Center, DisplayAlignAxis.Start, DisplayAlignAxis.Start),
        DisplayAnchor.Center => new DisplayAnchorLayout(DisplayAlignAxis.Center, DisplayAlignAxis.Center, DisplayAlignAxis.Center),
        DisplayAnchor.MiddleRight => new DisplayAnchorLayout(DisplayAlignAxis.Center, DisplayAlignAxis.End, DisplayAlignAxis.End),
        DisplayAnchor.BottomLeft => new DisplayAnchorLayout(DisplayAlignAxis.End, DisplayAlignAxis.Start, DisplayAlignAxis.Start),
        DisplayAnchor.BottomCenter => new DisplayAnchorLayout(DisplayAlignAxis.End, DisplayAlignAxis.Center, DisplayAlignAxis.Center),
        DisplayAnchor.BottomRight => new DisplayAnchorLayout(DisplayAlignAxis.End, DisplayAlignAxis.End, DisplayAlignAxis.End),
        _ => new DisplayAnchorLayout(DisplayAlignAxis.Start, DisplayAlignAxis.Center, DisplayAlignAxis.Center),
    };

    /// <summary>校验并规整 15.0 <c>DisplayKit.Enums.FontType</c> 字体名（省略默认 <c>Default</c>）。</summary>
    public static bool TryNormalizeFontName(string? rawFont, out string canonicalFont)
    {
        if (string.IsNullOrWhiteSpace(rawFont))
        {
            canonicalFont = "Default";
            return true;
        }

        string trimmed = rawFont!.Trim();
        if (OfficialFontNames.TryGetValue(trimmed, out string? found))
        {
            canonicalFont = found;
            return true;
        }

        canonicalFont = "";
        return false;
    }

    /// <summary>校验并规整字体粗斜样式（省略默认 <c>Normal</c>）。</summary>
    public static bool TryNormalizeFontStyle(string? rawStyle, out string canonicalStyle)
    {
        if (string.IsNullOrWhiteSpace(rawStyle))
        {
            canonicalStyle = "Normal";
            return true;
        }

        string trimmed = rawStyle!.Trim().Replace("_", "").Replace("-", "");
        if (OfficialFontStyles.TryGetValue(trimmed, out string? found))
        {
            canonicalStyle = found;
            return true;
        }

        canonicalStyle = "";
        return false;
    }

    /// <summary>校验并钳制自动销毁时长（秒）：省略或 0 表示持久（本回合内）；负数或非有限浮点拒绝；上限 3600 秒。</summary>
    public static bool TryNormalizeDuration(float? rawDuration, out float durationSeconds)
    {
        durationSeconds = 0f;
        if (!rawDuration.HasValue)
            return true;

        float v = rawDuration.Value;
        if (float.IsNaN(v) || float.IsInfinity(v) || v < 0f)
            return false;

        durationSeconds = Math.Min(MaxDurationSeconds, v);
        return true;
    }

    /// <summary>校验并规整可选颜色字符串；<paramref name="allowTransparent"/> 为 true 时允许 <c>none</c>/<c>transparent</c>/<c>clear</c>。</summary>
    public static bool TryParseDisplayColor(
        string? rawColor,
        bool allowTransparent,
        out bool isTransparent,
        out float r,
        out float g,
        out float b,
        out float a)
    {
        isTransparent = false;
        r = g = b = a = 0f;

        if (string.IsNullOrWhiteSpace(rawColor))
            return false;

        string trimmed = rawColor!.Trim();
        if (trimmed.Equals("transparent", StringComparison.OrdinalIgnoreCase))
        {
            if (!allowTransparent)
                return false;
            isTransparent = true;
            return true;
        }

        if (!FeatureInputRules.TryParseColor(trimmed, out r, out g, out b, out a, out bool isReset))
            return false;

        if (isReset)
        {
            if (!allowTransparent)
                return false;
            isTransparent = true;
            return true;
        }

        return true;
    }

    /// <summary>校验并规整整组 DisplayKit 画布样式参数（非法参数返回具体错误字段名）。</summary>
    public static bool TryNormalizeStyle(
        string? anchor,
        string? font,
        string? fontStyle,
        float? fontSize,
        string? textColor,
        string? backgroundColor,
        string? borderColor,
        float? borderWidth,
        float? borderRadius,
        float? padding,
        float? maxWidthPercent,
        float? opacity,
        float? offsetX,
        float? offsetY,
        int? sortOrder,
        out DisplayNormalizedStyle style,
        out string errorField)
    {
        style = new DisplayNormalizedStyle();
        errorField = "";

        if (!TryNormalizeAnchor(anchor, out DisplayAnchor parsedAnchor, out string anchorName))
        {
            errorField = "anchor";
            return false;
        }
        style.Anchor = parsedAnchor;
        style.AnchorName = anchorName;

        if (!TryNormalizeFontName(font, out string canonicalFont))
        {
            errorField = "font";
            return false;
        }
        style.FontName = canonicalFont;

        if (!TryNormalizeFontStyle(fontStyle, out string canonicalFontStyle))
        {
            errorField = "font_style";
            return false;
        }
        style.FontStyleName = canonicalFontStyle;

        if (!TryClampFinite(fontSize, DefaultFontSize, MinFontSize, MaxFontSize, out float fs))
        {
            errorField = "font_size";
            return false;
        }
        style.FontSize = fs;

        if (!string.IsNullOrWhiteSpace(textColor))
        {
            if (!TryParseDisplayColor(textColor, allowTransparent: false, out _, out float tr, out float tg, out float tb, out float ta))
            {
                errorField = "color";
                return false;
            }
            style.TextR = tr;
            style.TextG = tg;
            style.TextB = tb;
            style.TextA = ta;
        }

        if (!string.IsNullOrWhiteSpace(backgroundColor))
        {
            if (!TryParseDisplayColor(backgroundColor, allowTransparent: true, out bool transparent, out float br, out float bg, out float bb, out float ba))
            {
                errorField = "background_color";
                return false;
            }
            if (transparent)
            {
                style.HasBackground = false;
            }
            else
            {
                style.HasBackground = true;
                style.BgR = br;
                style.BgG = bg;
                style.BgB = bb;
                style.BgA = ba;
            }
        }

        if (!TryClampFinite(borderWidth, 0f, MinBorderWidth, MaxBorderWidth, out float bw))
        {
            errorField = "border_width";
            return false;
        }
        style.BorderWidth = bw;

        if (!string.IsNullOrWhiteSpace(borderColor))
        {
            if (!TryParseDisplayColor(borderColor, allowTransparent: true, out bool transparent, out float bdr, out float bdg, out float bdb, out float bda))
            {
                errorField = "border_color";
                return false;
            }
            if (transparent)
            {
                style.HasBorder = false;
                style.BorderWidth = 0f;
            }
            else
            {
                style.BorderR = bdr;
                style.BorderG = bdg;
                style.BorderB = bdb;
                style.BorderA = bda;
                style.HasBorder = true;
                if (style.BorderWidth <= 0f)
                    style.BorderWidth = 1f;
            }
        }
        else if (bw > 0f)
        {
            style.HasBorder = true;
        }

        if (!TryClampFinite(borderRadius, DefaultBorderRadius, MinBorderRadius, MaxBorderRadius, out float rad))
        {
            errorField = "border_radius";
            return false;
        }
        style.BorderRadius = rad;

        if (!TryClampFinite(padding, DefaultPadding, MinPadding, MaxPadding, out float pad))
        {
            errorField = "padding";
            return false;
        }
        style.Padding = pad;

        if (!TryClampFinite(maxWidthPercent, DefaultMaxWidthPercent, MinMaxWidthPercent, MaxMaxWidthPercent, out float mw))
        {
            errorField = "max_width_percent";
            return false;
        }
        style.MaxWidthPercent = mw;

        if (!TryClampFinite(opacity, DefaultOpacity, MinOpacity, MaxOpacity, out float op))
        {
            errorField = "opacity";
            return false;
        }
        style.Opacity = op;

        if (!TryClampFinite(offsetX, 0f, MinOffsetPercent, MaxOffsetPercent, out float ox))
        {
            errorField = "offset_x";
            return false;
        }
        style.OffsetX = ox;

        if (!TryClampFinite(offsetY, 0f, MinOffsetPercent, MaxOffsetPercent, out float oy))
        {
            errorField = "offset_y";
            return false;
        }
        style.OffsetY = oy;

        style.SortOrder = sortOrder.HasValue
            ? Math.Max(MinSortOrder, Math.Min(MaxSortOrder, sortOrder.Value))
            : 0;

        return true;
    }

    private static bool TryClampFinite(float? raw, float defaultValue, float min, float max, out float result)
    {
        if (!raw.HasValue)
        {
            result = defaultValue;
            return true;
        }

        float v = raw.Value;
        if (float.IsNaN(v) || float.IsInfinity(v))
        {
            result = defaultValue;
            return false;
        }

        result = Math.Max(min, Math.Min(max, v));
        return true;
    }

    /// <summary>校验并钳制单个字号值（用于 <c>action=update</c> 增量更新）。</summary>
    public static bool TryClampFontSize(float raw, out float result) =>
        TryClampFinite(raw, DefaultFontSize, MinFontSize, MaxFontSize, out result);

    /// <summary>钳制层级排序值到允许范围（<see cref="MinSortOrder"/>..<see cref="MaxSortOrder"/>）。</summary>
    public static int ClampSortOrder(int raw) =>
        Math.Max(MinSortOrder, Math.Min(MaxSortOrder, raw));

    /// <summary>
    /// 审计日志落盘整形：短文本原样保留；超过 <paramref name="maxPreview"/> 字符的长文本保留前缀预览并附总字符数，
    /// 防止高频下发 2 KiB HUD 文案导致 <c>control_log.json</c> 体积膨胀。
    /// </summary>
    public static string SummarizeAuditText(string? text, int maxPreview = 120)
    {
        if (string.IsNullOrEmpty(text))
            return "";
        int cap = maxPreview < 16 ? 16 : maxPreview;
        string s = text!;
        if (s.Length <= cap)
            return s;
        return $"{s.Substring(0, cap)}... <truncated {s.Length} chars>";
    }
}

/// <summary>按创建者（API Key）与逻辑键组合的 DisplayKit 画布隔离键（纯值类型，按 Ordinal 比较）。</summary>
public readonly struct DisplayCanvasKey : IEquatable<DisplayCanvasKey>
{
    public string OwnerKey { get; }
    public string LogicalKey { get; }

    public DisplayCanvasKey(string? ownerKey, string logicalKey)
    {
        OwnerKey = DisplayKitPolicy.NormalizeOwnerKey(ownerKey);
        LogicalKey = logicalKey ?? "";
    }

    public bool Equals(DisplayCanvasKey other) =>
        string.Equals(OwnerKey, other.OwnerKey, StringComparison.Ordinal) &&
        string.Equals(LogicalKey, other.LogicalKey, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is DisplayCanvasKey other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            return (StringComparer.Ordinal.GetHashCode(OwnerKey) * 397) ^
                   StringComparer.Ordinal.GetHashCode(LogicalKey);
        }
    }

    public override string ToString() => $"{OwnerKey}:{LogicalKey}";
}

/// <summary>
/// DisplayKit 画布生命周期与归属隔离注册表（纯逻辑，无 Unity / LabAPI 依赖，可供单元测试直接链接）：
///   - 所有画布按 <see cref="DisplayCanvasKey"/>（创建者 Key + 逻辑 key）严格隔离，
///     不同 Key 无法覆盖、更新、显隐、删除或清空彼此的画布；
///   - 全局共享 <see cref="MaxManaged"/> 上限，同创建者替换自身已有画布在满额时仍允许；
///   - 替换画布严格遵循「先创建并下发新画布，成功后再销毁旧画布」顺序，消除空窗并在新画布创建失败时完整保留旧画布。
/// </summary>
public sealed class DisplayKitCanvasRegistry<TCanvas> where TCanvas : class
{
    private readonly object _sync = new();
    private readonly Dictionary<DisplayCanvasKey, TCanvas> _entries = new();

    public int MaxManaged { get; }

    public DisplayKitCanvasRegistry(int maxManaged = DisplayKitPolicy.MaxManagedCanvases)
    {
        MaxManaged = maxManaged <= 0 ? DisplayKitPolicy.MaxManagedCanvases : maxManaged;
    }

    /// <summary>当前全局托管画布总数（跨所有创建者）。</summary>
    public int TotalCount
    {
        get
        {
            lock (_sync)
                return _entries.Count;
        }
    }

    /// <summary>按创建者查询画布（仅返回归属于 <paramref name="ownerKey"/> 的条目）。</summary>
    public bool TryGet(string? ownerKey, string logicalKey, out TCanvas? canvas)
    {
        var composite = new DisplayCanvasKey(ownerKey, logicalKey);
        lock (_sync)
            return _entries.TryGetValue(composite, out canvas);
    }

    /// <summary>获取仅属于 <paramref name="ownerKey"/> 的全部画布（按逻辑键 Ordinal 排序）。</summary>
    public List<TCanvas> SnapshotForOwner(string? ownerKey)
    {
        string normalizedOwner = DisplayKitPolicy.NormalizeOwnerKey(ownerKey);
        var list = new List<KeyValuePair<string, TCanvas>>();
        lock (_sync)
        {
            foreach (var kv in _entries)
            {
                if (string.Equals(kv.Key.OwnerKey, normalizedOwner, StringComparison.Ordinal))
                    list.Add(new KeyValuePair<string, TCanvas>(kv.Key.LogicalKey, kv.Value));
            }
        }

        list.Sort((a, b) => StringComparer.Ordinal.Compare(a.Key, b.Key));
        var result = new List<TCanvas>(list.Count);
        for (int i = 0; i < list.Count; i++)
            result.Add(list[i].Value);
        return result;
    }

    /// <summary>
    /// 创建或替换指定创建者名下的画布：
    ///   1. 若非替换且全局已达 <see cref="MaxManaged"/>，直接拒绝且不调用 <paramref name="createAndSpawn"/>；
    ///   2. 先调用 <paramref name="createAndSpawn"/> 创建并下发新画布，期间旧画布保持完好无空窗；
    ///   3. 若创建失败（返回 null 或抛异常），旧画布原样保留且不触发 <paramref name="destroy"/>；
    ///   4. 新画布就绪并原子切换入表后，再调用 <paramref name="destroy"/> 销毁旧画布。
    /// </summary>
    public bool TryShowOrReplace(
        string? ownerKey,
        string logicalKey,
        Func<DisplayCanvasKey, TCanvas?> createAndSpawn,
        Action<TCanvas> destroy,
        out TCanvas? activeCanvas,
        out bool replaced,
        out bool limitReached)
    {
        if (createAndSpawn == null) throw new ArgumentNullException(nameof(createAndSpawn));
        if (destroy == null) throw new ArgumentNullException(nameof(destroy));

        var composite = new DisplayCanvasKey(ownerKey, logicalKey);
        activeCanvas = null;
        replaced = false;
        limitReached = false;

        lock (_sync)
        {
            bool exists = _entries.ContainsKey(composite);
            if (!exists && _entries.Count >= MaxManaged)
            {
                limitReached = true;
                return false;
            }
        }

        // 先创建并下发新画布，期间旧画布保持存在（避免空窗；若创建失败或抛异常旧画布不受损）
        TCanvas? created = createAndSpawn(composite);
        if (created == null)
            return false;

        TCanvas? previous = null;
        bool exceededOnCommit = false;
        lock (_sync)
        {
            if (_entries.TryGetValue(composite, out TCanvas? existing))
            {
                previous = existing;
                replaced = true;
                _entries[composite] = created;
            }
            else if (_entries.Count >= MaxManaged)
            {
                exceededOnCommit = true;
            }
            else
            {
                _entries[composite] = created;
            }
        }

        if (exceededOnCommit)
        {
            destroy(created);
            limitReached = true;
            return false;
        }

        if (previous != null)
            destroy(previous);

        activeCanvas = created;
        return true;
    }

    /// <summary>仅允许创建者本人移除其名下指定键的画布。</summary>
    public bool TryRemove(string? ownerKey, string logicalKey, out TCanvas? removed)
    {
        var composite = new DisplayCanvasKey(ownerKey, logicalKey);
        lock (_sync)
        {
            if (!_entries.TryGetValue(composite, out removed))
                return false;
            _entries.Remove(composite);
            return true;
        }
    }

    /// <summary>按完整隔离键与条件原子摘除单个画布（用于 TTL 到期协程，防止误删已替换的新代画布）。</summary>
    public bool TryRemoveIf(DisplayCanvasKey compositeKey, Func<TCanvas, bool> predicate, out TCanvas? removed)
    {
        if (predicate == null) throw new ArgumentNullException(nameof(predicate));
        lock (_sync)
        {
            if (!_entries.TryGetValue(compositeKey, out TCanvas? current) || !predicate(current))
            {
                removed = null;
                return false;
            }
            _entries.Remove(compositeKey);
            removed = current;
            return true;
        }
    }

    /// <summary>仅清空并摘除归属于 <paramref name="ownerKey"/> 的全部画布（绝不影响其它 Key 创建的画布）。</summary>
    public List<TCanvas> ClearOwner(string? ownerKey)
    {
        string normalizedOwner = DisplayKitPolicy.NormalizeOwnerKey(ownerKey);
        var toRemoveKeys = new List<DisplayCanvasKey>();
        var removed = new List<TCanvas>();
        lock (_sync)
        {
            foreach (var kv in _entries)
            {
                if (string.Equals(kv.Key.OwnerKey, normalizedOwner, StringComparison.Ordinal))
                {
                    toRemoveKeys.Add(kv.Key);
                    removed.Add(kv.Value);
                }
            }

            for (int i = 0; i < toRemoveKeys.Count; i++)
                _entries.Remove(toRemoveKeys[i]);
        }
        return removed;
    }

    /// <summary>摘除满足条件的全局画布（用于玩家断连回收、回合重置等系统生命周期清理）。</summary>
    public List<TCanvas> RemoveWhere(Func<TCanvas, bool> predicate)
    {
        if (predicate == null) throw new ArgumentNullException(nameof(predicate));
        var toRemoveKeys = new List<DisplayCanvasKey>();
        var removed = new List<TCanvas>();
        lock (_sync)
        {
            foreach (var kv in _entries)
            {
                if (predicate(kv.Value))
                {
                    toRemoveKeys.Add(kv.Key);
                    removed.Add(kv.Value);
                }
            }

            for (int i = 0; i < toRemoveKeys.Count; i++)
                _entries.Remove(toRemoveKeys[i]);
        }
        return removed;
    }

    /// <summary>摘除并返回全部画布（用于插件停用 / 重载）。</summary>
    public List<TCanvas> ClearAll()
    {
        lock (_sync)
        {
            var all = new List<TCanvas>(_entries.Values);
            _entries.Clear();
            return all;
        }
    }
}
