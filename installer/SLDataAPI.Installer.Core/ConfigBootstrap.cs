// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System.Security.Cryptography;
using System.Text;

namespace SLDataAPI.Installer;

public sealed class ConfigBootstrapResult
{
    public bool WroteConfig { get; init; }
    public bool WroteTokenFile { get; init; }
    public string ConfigPath { get; init; } = "";
    public string TokenFilePath { get; init; } = "";
    public bool ConfigAlreadyExisted { get; init; }
}

public static class ConfigBootstrap
{
    public const string TokenFileName = "verify_token.once";
    public const string ConfigFileName = "config.yml";

    public static ConfigBootstrapResult Prepare(LabApiLayout layout, bool overwriteExistingConfig)
    {
        Directory.CreateDirectory(layout.PluginConfigDir);
        PathGuard.EnsureNoReparsePoints(layout.LabApiRoot, layout.PluginConfigDir);

        string configPath = PathGuard.CombineUnder(layout.LabApiRoot, "configs", layout.Scope, "SLDataAPI", ConfigFileName);
        string tokenPath = PathGuard.CombineUnder(layout.LabApiRoot, "configs", layout.Scope, "SLDataAPI", TokenFileName);

        bool existed = File.Exists(configPath);
        if (existed && PathGuard.IsReparsePoint(configPath))
            throw new InstallerException("现有 config.yml 是符号链接，已拒绝改写。");

        if (existed && !overwriteExistingConfig)
        {
            return new ConfigBootstrapResult
            {
                WroteConfig = false,
                WroteTokenFile = false,
                ConfigPath = configPath,
                TokenFilePath = tokenPath,
                ConfigAlreadyExisted = true,
            };
        }

        string token = GenerateVerifyToken();
        string yaml = BuildInitialYaml(token);
        WriteRestrictedFile(layout.LabApiRoot, configPath, Encoding.UTF8.GetBytes(yaml));
        WriteRestrictedFile(layout.LabApiRoot, tokenPath, Encoding.UTF8.GetBytes(token + Environment.NewLine));

        return new ConfigBootstrapResult
        {
            WroteConfig = true,
            WroteTokenFile = true,
            ConfigPath = configPath,
            TokenFilePath = tokenPath,
            ConfigAlreadyExisted = existed,
        };
    }

    public static string GenerateVerifyToken()
    {
        const string upper = "ABCDEFGHJKLMNPQRSTUVWXYZ";
        const string lower = "abcdefghijkmnopqrstuvwxyz";
        const string digits = "23456789";
        const string special = "!@#$%^&*-_=+";
        const string all = upper + lower + digits + special;

        Span<char> chars = stackalloc char[24];
        chars[0] = upper[RandomNumberGenerator.GetInt32(upper.Length)];
        chars[1] = lower[RandomNumberGenerator.GetInt32(lower.Length)];
        chars[2] = digits[RandomNumberGenerator.GetInt32(digits.Length)];
        chars[3] = special[RandomNumberGenerator.GetInt32(special.Length)];
        for (int i = 4; i < chars.Length; i++)
            chars[i] = all[RandomNumberGenerator.GetInt32(all.Length)];

        for (int i = chars.Length - 1; i > 0; i--)
        {
            int j = RandomNumberGenerator.GetInt32(i + 1);
            (chars[i], chars[j]) = (chars[j], chars[i]);
        }

        return new string(chars);
    }

    public static bool IsAcceptableVerifyToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
            return false;
        string trimmed = token.Trim();
        if (trimmed.Length < 8)
            return false;
        if (string.Equals(trimmed, "your_secret_token", StringComparison.Ordinal))
            return false;
        bool upper = false, lower = false, digit = false, special = false;
        foreach (char c in trimmed)
        {
            if (char.IsUpper(c)) upper = true;
            else if (char.IsLower(c)) lower = true;
            else if (char.IsDigit(c)) digit = true;
            else special = true;
        }
        return upper && lower && digit && special;
    }

    private static string BuildInitialYaml(string token)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# SLDataAPI 初始配置。由安装器生成。");
        sb.AppendLine("# 危险区、控制面、语音默认关闭。请在本机阅读 verify_token.once 后删除该文件。");
        sb.AppendLine("debug: false");
        sb.AppendLine("developer_mode: false");
        sb.AppendLine("language: \"zh-CN\"");
        sb.Append("verify_token: \"").Append(EscapeYaml(token)).AppendLine("\"");
        sb.AppendLine("http_port: 8081");
        sb.AppendLine("tls_mode: optional");
        sb.AppendLine("control_enabled: false");
        sb.AppendLine("control_transport: http");
        sb.AppendLine("voice_enabled: false");
        sb.AppendLine("voice_port: 8082");
        sb.AppendLine("voice_record_enabled: false");
        sb.AppendLine("round_replay: false");
        sb.AppendLine("report_enabled: false");
        sb.AppendLine("danger_zone_enabled: false");
        sb.AppendLine("danger_files_enabled: false");
        sb.AppendLine("danger_terminal_enabled: false");
        sb.AppendLine("danger_recordings_enabled: false");
        sb.AppendLine("danger_plugins_enabled: false");
        sb.AppendLine("danger_replays_enabled: false");
        return sb.ToString();
    }

    private static string EscapeYaml(string value) =>
        value.Replace("\\", "\\\\").Replace("\"", "\\\"");

    internal static void WriteRestrictedFile(string labApiRoot, string path, byte[] bytes)
    {
        PathGuard.EnsureNoReparsePoints(labApiRoot, path);
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
            PathGuard.EnsureNoReparsePoints(labApiRoot, dir);
        }

        string tmp = path + ".tmp";
        PathGuard.EnsureNoReparsePoints(labApiRoot, tmp);
        try
        {
            File.WriteAllBytes(tmp, bytes);
            TryRestrictFile(tmp);
            if (File.Exists(path))
            {
                if (PathGuard.IsReparsePoint(path))
                    throw new InstallerException("目标文件是符号链接，已拒绝覆盖。");
                File.Replace(tmp, path, destinationBackupFileName: null);
            }
            else
            {
                File.Move(tmp, path);
            }
            TryRestrictFile(path);
        }
        finally
        {
            if (File.Exists(tmp) && !PathGuard.IsReparsePoint(tmp))
            {
                try { File.Delete(tmp); } catch { /* 尽力清理临时文件 */ }
            }
        }
    }

    internal static void TryRestrictFile(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                return;
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch
        {
            // 权限收紧失败不阻断安装，但文件仍只写在配置目录内
        }
    }
}
