// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System.Security.Cryptography;
using System.Text;

namespace SLDataAPI.Installer;

public static class Checksum
{
    public static string Sha256Hex(ReadOnlySpan<byte> data)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(data, hash);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static string Sha256Hex(byte[] data) => Sha256Hex(data.AsSpan());

    public static string Sha256File(string path)
    {
        using var stream = File.OpenRead(path);
        byte[] hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>
    /// 解析 SHA-256 文本：纯 64 位十六进制，或 sha256sum 格式 <c>&lt;hex&gt;  &lt;file&gt;</c>。
    /// 也接受 GitHub 资产 digest 前缀 <c>sha256:</c>。
    /// </summary>
    public static bool TryParseSha256(string? text, out string hex)
    {
        hex = "";
        if (string.IsNullOrWhiteSpace(text))
            return false;

        string trimmed = text.Trim().TrimStart('\uFEFF');
        if (trimmed.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed.Substring("sha256:".Length).Trim();

        string token = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[0];
        if (token.Length != 64)
            return false;
        for (int i = 0; i < token.Length; i++)
        {
            char c = token[i];
            bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!ok)
                return false;
        }

        hex = token.ToLowerInvariant();
        return true;
    }

    public static bool EqualsHex(string? left, string? right)
    {
        if (!TryParseSha256(left, out string a) || !TryParseSha256(right, out string b))
            return false;
        byte[] ba = Encoding.ASCII.GetBytes(a);
        byte[] bb = Encoding.ASCII.GetBytes(b);
        return CryptographicOperations.FixedTimeEquals(ba, bb);
    }

    public static void RequireMatch(byte[] data, string expected, string label)
    {
        string actual = Sha256Hex(data);
        if (!EqualsHex(actual, expected))
            throw new InstallerException($"SHA-256 校验失败，已拒绝安装：{label}");
    }
}
