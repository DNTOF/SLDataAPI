// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using LabApi.Features.Wrappers;
using SLDataAPI.Services;

namespace SLDataAPI.Modules;

/// <summary>
/// 仓内模块初始化上下文：由 SLDataAPI Core 在加载或初始化模块时传入。
/// </summary>
public sealed class SLDataApiModuleContext
{
    public Config Config { get; }
    public string ConfigDirectory { get; }
    public string CoreVersion { get; }

    public SLDataApiModuleContext(Config config, string configDirectory, string coreVersion)
    {
        Config = config ?? throw new ArgumentNullException(nameof(config));
        ConfigDirectory = configDirectory ?? "";
        CoreVersion = coreVersion ?? "";
    }
}

/// <summary>
/// SLDataAPI 仓内模块统一契约。所有仓内子项目（DangerZone / Replay / DisplayKit / Map / SlPlayer / WebDav / Reports）实现此接口，
/// 通过 <see cref="SLDataApiModuleHost"/> 接受 Core 的生命周期管理与能力挂载。
/// </summary>
public interface ISLDataApiModule
{
    string Id { get; }
    string Name { get; }
    string Version { get; }

    void Initialize(SLDataApiModuleContext context);
    void OnConfigReloaded(Config before, Config after, IReadOnlyCollection<string> appliedKeys, string configDir);
    void Shutdown();
}

/// <summary>
/// 仓内模块可选基类，提供默认空实现，避免各模块重复样板代码。
/// </summary>
public abstract class SLDataApiModuleBase : ISLDataApiModule
{
    public abstract string Id { get; }
    public abstract string Name { get; }
    public virtual string Version => "2.6.5-preview";

    public virtual void Initialize(SLDataApiModuleContext context) { }
    public virtual void OnConfigReloaded(Config before, Config after, IReadOnlyCollection<string> appliedKeys, string configDir) { }
    public virtual void Shutdown() { }
}

/// <summary>
/// 危险区门控判定结果（Core 与 DangerZone 模块间的最小契约类型）。
/// </summary>
public readonly struct DangerGateResult
{
    public bool Allowed { get; }
    public int Status { get; }
    public string Code { get; }
    public string Message { get; }

    public DangerGateResult(bool allowed, int status, string code, string message)
    {
        Allowed = allowed;
        Status = status;
        Code = code ?? "";
        Message = message ?? "";
    }

    public static DangerGateResult Allow() => new DangerGateResult(true, 200, "", "");
}

/// <summary>
/// 启动横幅所需的危险区运行时摘要。
/// </summary>
public sealed class DangerZoneBannerInfo
{
    public string TerminalAuditPath { get; set; } = "";
    public string DangerAuditPath { get; set; } = "";
    public string TerminalShell { get; set; } = "";
    public string TerminalEncoding { get; set; } = "";
    public int TerminalMaxSessions { get; set; }
    public int TerminalExecTimeoutSeconds { get; set; }
    public int TerminalIdleTimeoutSeconds { get; set; }
    public int TerminalMaxSessionSeconds { get; set; }
    public int TerminalMaxOutputBytes { get; set; }
    public int DangerMaxWholeFileBytes { get; set; }
    public int DangerMaxChunkBytes { get; set; }
    public int DangerMaxBodyBytes { get; set; }
    public int DangerPluginMaxBytes { get; set; }
    public int DangerRecordingChunkBytes { get; set; }
}

/// <summary>
/// 危险区模块能力契约（与 SLDataAPI Core 强绑定，复用 Core 的鉴权、root Key 与原生 TLS）。
/// </summary>
public interface IDangerZoneModule : ISLDataApiModule
{
    bool TryHandleControl(
        string path,
        string body,
        string? actor,
        string? remoteAddress,
        bool isTls,
        out (int status, string json) result);

    bool TryHandleHttpUpgrade(
        TcpClient client,
        Stream stream,
        string method,
        string path,
        string query,
        Dictionary<string, string> headers,
        string remoteIp,
        Config config,
        bool isTls);

    DangerGateResult EvaluateGate(
        string path,
        Config? config,
        bool authenticated,
        bool isNativeTls,
        bool isRoot);

    bool IsLargeBodyDangerPath(string? path);
    int ClampMaxBodyBytes(long configuredBytes);
    void DisconnectTerminalByIp(string? remoteIp, string reason);

    void RecordAudit(string? actor, string? remoteIp, string path, string body, bool success, int status, string message);
    void RecordGateDenial(DangerGateResult gate, string? actor, string? remoteIp, string path, string body);
    void TryProbeAuditRecoveryIfActive();
    DangerAuditHealthSnapshot GetAuditHealthSnapshot();
    string GetTerminalAuditLogPath(Config? config, string configDir);
    string GetDangerAuditLogPath(Config? config, string configDir);
    string GetDangerUploadIndexPath(string configDir);
    string GetPluginStagingDir(string configDir);
    DangerZoneBannerInfo GetBannerInfo(Config? config);
}

/// <summary>
/// 回合移动回放模块能力契约。
/// </summary>
public interface IReplayModule : ISLDataApiModule
{
    string EffectiveDir { get; }
    int ClampMaxRounds(int maxRounds);
    long ClampMaxFrameBytes(long maxFrameBytes);

    bool TryHandleControl(
        string path,
        string body,
        string? actor,
        string? remoteAddress,
        bool isTls,
        out (int status, string json) result);

    bool TryHandleHttpStream(
        Stream stream,
        string method,
        string path,
        string query,
        Dictionary<string, string> headers,
        string remoteIp,
        Config config,
        bool isTls);

    void OnWaitingForPlayers();
    void OnRoundStarted();
    void OnRoundEnded();
}

/// <summary>
/// DisplayKit 显示扩展模块能力契约。
/// </summary>
public interface IDisplayKitModule : ISLDataApiModule
{
    bool TryHandleControl(
        string path,
        string body,
        string? actor,
        string? remoteAddress,
        bool isTls,
        out (int status, string json) result);

    object? GetCompactStatus();
    void OnWaitingForPlayers();
    void OnPlayerLeft(Player player);
}

/// <summary>
/// WebDAV 自动上传模块能力契约。
/// </summary>
public interface IWebDavModule : ISLDataApiModule
{
    bool IsEnabled { get; }
    void Enqueue(string filePath);
}

/// <summary>
/// 地图布局、导出与设施控制模块能力契约。
/// </summary>
public interface IMapModule : ISLDataApiModule
{
    bool TryHandleControl(
        string path,
        string body,
        string? actor,
        string? remoteAddress,
        bool isTls,
        out (int status, string json) result);

    object? GetLayout();
    int ReadSeed();
    List<Dictionary<string, object?>> ExportRooms();
    void OnWaitingForPlayers();
    void OnRoundStarted();
    void Clear();
}

/// <summary>
/// SLPlayer 音乐控制模块能力契约。
/// </summary>
public interface ISlPlayerModule : ISLDataApiModule
{
    bool TryHandleControl(
        string path,
        string body,
        string? actor,
        string? remoteAddress,
        bool isTls,
        out (int status, string json) result);
}

/// <summary>
/// 游戏内举报面板与举报记录管理模块能力契约。
/// </summary>
public interface IReportsModule : ISLDataApiModule
{
    bool TryHandleControl(
        string path,
        string body,
        string? actor,
        string? remoteAddress,
        bool isTls,
        out (int status, string json) result);

    void OnPlayerJoined(Player player);
    void OnPlayerLeft(Player player);
}
