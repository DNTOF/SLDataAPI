// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Reflection;
using HarmonyLib;

namespace SLDataAPI.Capture;

/// <summary>
/// 捕获服务器控制台输出（命令执行的"回显"）。
///
/// 背景：Server.RunCommand 只返回命令的直接返回值，而插件注册的命令
/// （如 SLPlayer 的 .m 系列、游戏内控制台命令）通过 CommandSender 消息通道
/// 输出 —— 最终都汇聚到 ServerConsole.AddLog（LocalAdmin 上看到的就是它）。
/// 这里用 Harmony Postfix patch AddLog 与 CommandSender.Respond/Print，
/// 并通过 <see cref="CommandOutputCaptureRouter"/> 按发送者实例与执行线程严格隔离会话，
/// 仅收集本次远程命令执行上下文产生的输出，防止无关控制台输出混入及并发执行串号。
/// </summary>
public static class CommandOutputCapture
{
    private static readonly CommandOutputCaptureRouter Router = new();

    private static Harmony? _harmony;

    /// <summary>服务器启动时调用一次（Plugin.Enable）。任何失败只警告，不影响插件其他功能。</summary>
    public static void Init()
    {
        if (_harmony != null)
            return;

        try
        {
            _harmony = new Harmony("com.dntof.sldataapi");
            int patched = 0;

            // 通道 1：ServerConsole.AddLog —— EXILED 日志等控制台日志
            // 优先精确匹配 (string, ConsoleColor, bool)；若后续 15.0 更新追加可选尾参，回退匹配唯一以 string 起头的静态具体重载
            if (PatchIfFound(typeof(ServerConsole), "AddLog",
                new[] { typeof(string), typeof(ConsoleColor), typeof(bool) },
                nameof(OnAddLogPostfix),
                requiredPrefixArgTypes: new[] { typeof(string) },
                isStatic: true))
                patched++;

            // 通道 2：CommandSender.Respond / Print —— 命令系统响应主通道。
            // 注意：这些是 CommandSender 基类声明的虚方法，Harmony 规定虚方法
            // 必须在声明类型上 patch（在子类上 patch 会抛 ArgumentException）。
            // 在基类声明处 patch 并在 Postfix 中按 __instance 过滤，仅捕获当前远程命令发送者实例的输出。
            Type? senderType = typeof(ServerConsole).Assembly.GetType("CommandSender")
                ?? SLDataAPI.Services.ReflectionLookup.FindType("CommandSender");
            if (senderType != null)
            {
                if (PatchIfFound(senderType, "Respond", new[] { typeof(string), typeof(bool) }, nameof(OnMessagePostfix), isStatic: false))
                    patched++;
                if (PatchIfFound(senderType, "Print", new[] { typeof(string) }, nameof(OnMessagePostfix), isStatic: false))
                    patched++;
                if (PatchIfFound(senderType, "Print", new[] { typeof(string), typeof(ConsoleColor) }, nameof(OnMessagePostfix), isStatic: false))
                    patched++;
                if (PatchIfFound(senderType, "Print", new[] { typeof(string), typeof(ConsoleColor), typeof(UnityEngine.Color) }, nameof(OnMessagePostfix), isStatic: false))
                    patched++;
            }

            if (patched == 0)
                Log.Warn("[SLDataAPI] 命令输出捕获 patch 全部失败，控制台回显不可用");
            else
                Log.Debug($"[SLDataAPI] 命令输出捕获已就绪（{patched} 个 patch）");
        }
        catch (Exception ex)
        {
            // 捕获初始化失败绝不能让插件 enable 崩溃
            Log.Error($"[SLDataAPI] 命令输出捕获初始化失败（不影响其他功能）: {ex.Message}");
            _harmony = null;
        }
    }

    /// <summary>按签名查找非抽象具体目标方法并 patch postfix；找不到/不可 patch 返回 false。</summary>
    private static bool PatchIfFound(
        Type targetType,
        string method,
        Type[] argTypes,
        string postfixName,
        Type[]? requiredPrefixArgTypes = null,
        bool? isStatic = null)
    {
        MethodInfo? target = SLDataAPI.Services.ReflectionLookup.FindConcreteMethod(
            targetType, method, argTypes, requiredPrefixArgTypes, isStatic);
        // 抽象方法或签名不匹配时跳过，避免 Harmony 抛异常
        if (target == null)
            return false;

        MethodInfo? postfix = typeof(CommandOutputCapture).GetMethod(postfixName, BindingFlags.Static | BindingFlags.NonPublic);
        if (postfix == null)
            return false;

        try
        {
            _harmony!.Patch(target, postfix: new HarmonyMethod(postfix));
            return true;
        }
        catch (Exception ex)
        {
            // 单个方法 patch 失败不影响其他通道
            Log.Warn($"[SLDataAPI] patch {method} 失败（忽略）: {ex.Message}");
            return false;
        }
    }

    /// <summary>服务器关闭时调用（Plugin.Disable）。</summary>
    public static void Shutdown()
    {
        Router.Clear();
        if (_harmony == null)
            return;
        try
        {
            _harmony.UnpatchAll("com.dntof.sldataapi");
        }
        catch { /* 卸载期间异常忽略 */ }
        _harmony = null;
    }

    /// <summary>
    /// 在命令实际执行线程上开启一个隔离捕获会话，绑定至本次命令专用的发送者实例；
    /// 退出 using 块或调用 <see cref="CommandCaptureSession.Complete"/> 即精确回收本会话输出。
    /// </summary>
    public static CommandCaptureSession BeginSession(object? sender = null) =>
        Router.BeginSession(sender);

    // Harmony Postfix：AddLog(string message, ConsoleColor color, bool fromConsole)
    private static void OnAddLogPostfix(string __0)
    {
        Router.RecordConsoleLog(__0);
    }

    // Harmony Postfix：CommandSender.Respond(string, bool) / Print(...)
    // __instance 为发送者实例，__0 始终是消息文本（不带 "[UNENCRYPTED FROM SERVER]" 前缀）
    private static void OnMessagePostfix(object __instance, string __0)
    {
        Router.RecordSenderOutput(__instance, __0);
    }
}
