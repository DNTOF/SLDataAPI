// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using SLDataAPI.Services;

namespace SLDataAPI.Auth;

/// <summary>apikey.config 中单条记录的纯逻辑快照（供 RootKeyPolicy 校验，无 IO / LabAPI 依赖）。</summary>
public sealed class RootKeyRecordInfo
{
    public string Id { get; }
    public string Template { get; }
    public string Fingerprint { get; }

    public RootKeyRecordInfo(string? id, string? template, string? fingerprint = "")
    {
        Id = (id ?? "").Trim();
        Template = (template ?? "").Trim();
        Fingerprint = (fingerprint ?? "").Trim();
    }
}

/// <summary>加载 apikey.config 时的 root 完整性评估结果。</summary>
public sealed class RootLoadEvaluation
{
    private readonly HashSet<int> _authenticableIndices;

    public bool RootIntegrityFailed { get; }
    public int RootRecordCount { get; }
    public string ErrorMessage { get; }

    public RootLoadEvaluation(
        bool rootIntegrityFailed,
        int rootRecordCount,
        HashSet<int> authenticableIndices,
        string errorMessage)
    {
        RootIntegrityFailed = rootIntegrityFailed;
        RootRecordCount = rootRecordCount;
        _authenticableIndices = authenticableIndices;
        ErrorMessage = errorMessage ?? "";
    }

    public bool IsAuthenticableIndex(int index) => _authenticableIndices.Contains(index);
}

/// <summary>
/// 唯一 root API Key 策略（纯逻辑，无 Unity / LabAPI / IO 依赖，可供单元测试直接链接）。
///
/// 安全约束：
///   - 角色/模板名固定为 <c>root</c>，id 固定为 <c>root</c>，密钥前缀 <c>sld_root_</c>；
///   - 每台服务器最多一把 root Key；二次创建返回 <c>root_key_exists</c>；
///   - 权限固定全开，忽略模板重定义与 <c>endpoints_override</c>；
///   - 永久锁定：禁止吊销、轮换、重建或修改（统一返回 <c>root_key_locked</c>），只能通过本地控制台 <c>sldataapi factory-reset</c> 重置；
///   - 加载 <c>apikey.config</c> 时若发现超过一条 root 记录则 fail-closed：全部 root 记录均不可鉴权，并提示执行 <c>sldataapi factory-reset</c>。
/// </summary>
public static class RootKeyPolicy
{
    public const string RootRole = "root";
    public const string RootKeyId = "root";
    public const string RootKeyPrefix = "sld_root_";

    public const string CodeRootKeyExists = Localization.CodeRootKeyExists;
    public const string CodeRootKeyLocked = Localization.CodeRootKeyLocked;

    /// <summary>模板名是否为 root（忽略大小写与首尾空白）。</summary>
    public static bool IsRootTemplate(string? template) =>
        !string.IsNullOrWhiteSpace(template) &&
        string.Equals(template!.Trim(), RootRole, StringComparison.OrdinalIgnoreCase);

    /// <summary>Key id 是否为内置保留 id root（忽略大小写与首尾空白）。</summary>
    public static bool IsRootId(string? id) =>
        !string.IsNullOrWhiteSpace(id) &&
        string.Equals(id!.Trim(), RootKeyId, StringComparison.OrdinalIgnoreCase);

    /// <summary>记录是否属于 root Key（id 为 root 或模板为 root）。</summary>
    public static bool IsRootRecord(string? id, string? template) =>
        IsRootId(id) || IsRootTemplate(template);

    /// <summary>templates 配置段是否允许定义/重定义该模板名（root 为内置不可重定义）。</summary>
    public static bool CanRedefineTemplate(string? templateName) =>
        !IsRootTemplate(templateName);

    /// <summary>校验 <c>sldataapi apikey create-root</c>：已存在任意 root 记录时拒绝并返回 <c>root_key_exists</c>。</summary>
    public static bool ValidateCreateRoot(
        IEnumerable<RootKeyRecordInfo>? existingKeys,
        out string code,
        out string error)
    {
        if (existingKeys != null)
        {
            foreach (var rec in existingKeys)
            {
                if (rec != null && IsRootRecord(rec.Id, rec.Template))
                {
                    code = CodeRootKeyExists;
                    error = Localization.T(
                        "root API Key 已存在（每台服务器仅允许一把 root Key；如需重置请在本地控制台执行 sldataapi factory-reset）",
                        "A root API key already exists (only one root key is allowed per server; run sldataapi factory-reset from the local console to reset)");
                    return false;
                }
            }
        }

        code = "";
        error = "";
        return true;
    }

    /// <summary>校验普通 <c>create</c>：拒绝 template=root 与非 root 模板占用 id=root。</summary>
    public static bool ValidateNormalCreate(
        string? id,
        string? template,
        out string code,
        out string error)
    {
        if (IsRootTemplate(template))
        {
            code = CodeRootKeyLocked;
            error = Localization.T(
                "不能使用 create 创建 root Key；请使用 sldataapi apikey create-root [note]",
                "Cannot create a root key with create; use sldataapi apikey create-root [note]");
            return false;
        }

        if (IsRootId(id))
        {
            code = CodeRootKeyLocked;
            error = Localization.T(
                "id \"root\" 为内置 root API Key 保留，不能用于其他模板",
                "The id \"root\" is reserved for the built-in root API key and cannot be used for other templates");
            return false;
        }

        code = "";
        error = "";
        return true;
    }

    /// <summary>校验 <c>revoke</c>：id=root 或 template=root 永久锁定，返回 <c>root_key_locked</c>。</summary>
    public static bool ValidateRevoke(
        string? targetId,
        string? targetTemplate,
        out string code,
        out string error)
    {
        if (IsRootRecord(targetId, targetTemplate))
        {
            code = CodeRootKeyLocked;
            error = Localization.T(
                "root API Key 已永久锁定，不允许吊销、轮换或修改；如需重置请在本地控制台执行 sldataapi factory-reset",
                "The root API key is permanently locked and cannot be revoked, rotated, or modified; run sldataapi factory-reset from the local console to reset");
            return false;
        }

        code = "";
        error = "";
        return true;
    }

    /// <summary>校验任何轮换/重建/更新/编辑操作：对 root 一律返回 <c>root_key_locked</c>。</summary>
    public static bool ValidateModify(
        string? targetId,
        string? targetTemplate,
        out string code,
        out string error) =>
        ValidateRevoke(targetId, targetTemplate, out code, out error);

    /// <summary>
    /// 评估从 <c>apikey.config</c> 加载的全部记录：
    /// 若存在超过一条 root 记录（<c>template == root</c> 或 <c>id == root</c>），fail-closed——
    /// 全部 root 记录均不进入可鉴权集合，且返回错误提示要求执行 <c>sldataapi factory-reset</c>。
    /// 普通非 root 记录不受影响。
    /// </summary>
    public static RootLoadEvaluation EvaluateLoadedRecords(IReadOnlyList<RootKeyRecordInfo>? records)
    {
        var authenticable = new HashSet<int>();
        if (records == null || records.Count == 0)
            return new RootLoadEvaluation(false, 0, authenticable, "");

        var rootIndices = new List<int>();
        for (int i = 0; i < records.Count; i++)
        {
            var r = records[i];
            if (r == null) continue;
            if (IsRootRecord(r.Id, r.Template))
                rootIndices.Add(i);
            else
                authenticable.Add(i);
        }

        if (rootIndices.Count > 1)
        {
            string err = Localization.F(
                "apikey.config 中检测到 {0} 条 root 记录（每台服务器仅允许 1 条）。已触发 fail-closed：所有 root Key 均拒绝鉴权。请在服务器本地控制台执行 sldataapi factory-reset 重置。",
                "Detected {0} root records in apikey.config (only 1 is allowed per server). Fail-closed triggered: none of the root keys will authenticate. Run sldataapi factory-reset from the local server console.",
                rootIndices.Count);
            return new RootLoadEvaluation(true, rootIndices.Count, authenticable, err);
        }

        if (rootIndices.Count == 1)
        {
            int idx = rootIndices[0];
            var single = records[idx];
            // 仅当该唯一 root 记录确为 template=root 时允许以 root 身份鉴权；若有人手工把普通模板改成 id=root，同样拒绝
            if (single != null && IsRootTemplate(single.Template))
            {
                authenticable.Add(idx);
            }
            else
            {
                string err = Localization.T(
                    "apikey.config 中 id=\"root\" 的记录模板不是 root，已拒绝该记录鉴权。请检查配置或在本地控制台执行 sldataapi factory-reset。",
                    "The record with id=\"root\" in apikey.config does not have template \"root\"; authentication for it has been refused. Inspect the config or run sldataapi factory-reset from the local console.");
                return new RootLoadEvaluation(true, rootIndices.Count, authenticable, err);
            }
        }

        return new RootLoadEvaluation(false, rootIndices.Count, authenticable, "");
    }

    /// <summary>格式化指纹前缀（仅展示前缀，供 <c>apikey list</c> 展示）。</summary>
    public static string FormatFingerprintPrefix(string? fingerprint)
    {
        if (string.IsNullOrWhiteSpace(fingerprint))
            return "";

        string fp = fingerprint!.Trim();
        const string shaPrefix = "sha256:";
        if (fp.StartsWith(shaPrefix, StringComparison.OrdinalIgnoreCase))
        {
            int take = Math.Min(fp.Length, shaPrefix.Length + 12);
            return take < fp.Length ? fp.Substring(0, take) + "..." : fp;
        }

        int max = Math.Min(fp.Length, 12);
        return max < fp.Length ? fp.Substring(0, max) + "..." : fp;
    }
}
