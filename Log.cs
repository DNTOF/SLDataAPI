// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using LabApi.Features.Console;
using SLDataAPI.Services;

namespace SLDataAPI;

/// <summary>
/// 日志门面：统一走 LabAPI 的 Logger，同时保持项目原有的 Log.Info/Warn/Error/Debug 调用形态。
/// LabAPI 的 Logger.Debug 没有全局开关（只有逐调用参数），这里按 Config.Debug 统一门控。
/// 所有写入统一经 <see cref="LogSanitizer.SanitizeLine"/> 转义换行与控制字符，防止日志注入伪造行。
/// </summary>
public static class Log
{
    public static void Debug(string message) =>
        Logger.Debug(LogSanitizer.SanitizeLine(message), Plugin.Instance?.Config?.Debug ?? false);

    public static void Info(string message) => Logger.Info(LogSanitizer.SanitizeLine(message));

    public static void Warn(string message) => Logger.Warn(LogSanitizer.SanitizeLine(message));

    public static void Error(string message) => Logger.Error(LogSanitizer.SanitizeLine(message));
}
