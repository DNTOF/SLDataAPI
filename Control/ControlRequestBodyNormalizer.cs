// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SLDataAPI.Services;

namespace SLDataAPI.Control;

/// <summary>
/// 控制接口 JSON 请求体校验与规范化器（纯逻辑，无 Unity / LabAPI 依赖，可供单元测试直接链接）。
///
/// 职责：
///   - 在权限判定（<c>EndpointAcl.IsWriteOperation</c>）与业务分发（<c>ControlController</c>）之前，
///     将非空 HTTP 请求体解析并校验为 JSON 对象，再以 <see cref="Formatting.None"/> 规范化重序列化，
///     消除手写扫描器与 Newtonsoft.Json 解析器在非标准语法（单引号、无引号键、注释、尾随 NUL 等）上的解析差异；
///   - 空字符串或纯空白请求体允许透传为空串（供无参只读端点使用）；
///   - 任何非对象 JSON（数组、标量、null）、解析失败、超深嵌套、尾随多余内容或裸 NUL 字符一律拒绝（HTTP 400）。
/// </summary>
public static class ControlRequestBodyNormalizer
{
    /// <summary>允许解析的最大 JSON 嵌套深度（防深层嵌套触发栈溢出 DoS）。</summary>
    public const int MaxJsonDepth = 64;

    private static readonly JsonLoadSettings StrictLoadSettings = new JsonLoadSettings
    {
        CommentHandling = CommentHandling.Ignore,
        DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Replace,
    };

    /// <summary>
    /// 校验并规范化 HTTP 控制接口请求体。
    /// 空白文本返回 true 且 <paramref name="normalizedBody"/> 为空串；
    /// 合法 JSON 对象经规范化重序列化（<see cref="Formatting.None"/>）后返回；
    /// 非 JSON 对象、语法非法、存在尾随杂字符或包含裸 <c>\u0000</c> 时返回 false。
    /// </summary>
    public static bool TryNormalizeJsonObjectBody(string? rawBody, out string normalizedBody, out string error)
    {
        normalizedBody = "";
        error = "";

        if (string.IsNullOrWhiteSpace(rawBody))
            return true;

        string text = rawBody!;
        // RFC 8259 禁止未转义的 NUL 字节（Newtonsoft JsonTextReader 会静默吞掉末尾 \u0000，必须显式拦截）
        if (text.IndexOf('\0') >= 0)
        {
            error = Localization.B(218);
            return false;
        }

        try
        {
            using var sr = new StringReader(text);
            using var jr = new JsonTextReader(sr)
            {
                DateParseHandling = DateParseHandling.None,
                MaxDepth = MaxJsonDepth,
            };

            JToken token = JToken.Load(jr, StrictLoadSettings);

            // 检查根值之后是否残留多余 token（如拼接第二个 JSON 对象或尾随文本）
            while (jr.Read())
            {
                if (jr.TokenType != JsonToken.Comment)
                {
                    error = Localization.B(219);
                    return false;
                }
            }

            if (token is not JObject obj)
            {
                error = Localization.B(220);
                return false;
            }

            if (HasCaseCollidingTopLevelProperties(obj))
            {
                error = Localization.B(215);
                return false;
            }

            normalizedBody = obj.ToString(Formatting.None);
            return true;
        }
        catch (Exception)
        {
            error = Localization.B(215);
            return false;
        }
    }

    /// <summary>
    /// 校验并规范化 WebSocket <c>call</c> 信封中的 <c>body</c> 字段：
    /// 省略或 <c>null</c> 返回空串；<see cref="JObject"/> 按 <see cref="Formatting.None"/> 规范化；
    /// 其他非对象类型（数组/标量）拒绝并返回 false。
    /// </summary>
    public static bool TryNormalizeWsCallBody(JToken? bodyToken, out string normalizedBody, out string error)
    {
        normalizedBody = "";
        error = "";

        if (bodyToken == null || bodyToken.Type == JTokenType.Null)
            return true;

        if (bodyToken is not JObject obj)
        {
            error = Localization.B(221);
            return false;
        }

        if (HasCaseCollidingTopLevelProperties(obj))
        {
            error = Localization.B(215);
            return false;
        }

        normalizedBody = obj.ToString(Formatting.None);
        return true;
    }

    private static bool HasCaseCollidingTopLevelProperties(JObject obj)
    {
        var seen = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JProperty prop in obj.Properties())
        {
            if (!seen.Add(prop.Name))
                return true;
        }
        return false;
    }
}
