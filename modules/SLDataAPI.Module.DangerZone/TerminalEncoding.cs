// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Runtime.InteropServices;
using System.Text;

namespace SLDataAPI.Services;

/// <summary>
/// 终端子进程标准流编码解析（纯逻辑，无 Unity / LabAPI 依赖）。
/// Windows 下 cmd.exe / powershell.exe 重定向到管道时按系统 OEM 代码页（中文系统为 936/GBK）输出，
/// 而 Unity Mono 的默认编码是 UTF-8，直接解码会出现乱码；本类按 <c>terminal_encoding</c> 选择正确的解码编码。
/// 非 Windows 一律 UTF-8（行为不变）。
/// </summary>
public static class TerminalEncoding
{
    public const string AutoSetting = "auto";

    private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

    /// <summary>
    /// 解析 <c>terminal_encoding</c>：
    /// <c>auto</c>（默认；Windows=系统 OEM 代码页，其它=UTF-8）、<c>utf-8</c>、<c>oem</c>、<c>ansi</c>、
    /// 代码页数字（如 <c>936</c>）、代码页名称（如 <c>gbk</c> / <c>gb2312</c> / <c>big5</c> / <c>shift_jis</c>）。
    /// 无法识别或运行时不支持时回退 UTF-8（<paramref name="valid"/>=false，调用方可告警）。
    /// </summary>
    public static Encoding Resolve(string? setting, bool isWindows, out string description, out bool valid)
    {
        string s = (setting ?? "").Trim();
        valid = true;

        if (s.Length == 0 || s.Equals(AutoSetting, StringComparison.OrdinalIgnoreCase))
        {
            if (!isWindows)
            {
                description = "utf-8";
                return Utf8NoBom;
            }
            return FromCodePage(GetOemCodePage(), "oem", out description, out valid);
        }

        string lower = s.ToLowerInvariant();
        if (lower == "utf-8" || lower == "utf8")
        {
            description = "utf-8";
            return Utf8NoBom;
        }

        if (lower == "oem")
        {
            if (!isWindows)
            {
                description = "utf-8";
                return Utf8NoBom;
            }
            return FromCodePage(GetOemCodePage(), "oem", out description, out valid);
        }

        if (lower == "ansi" || lower == "acp")
        {
            if (!isWindows)
            {
                description = "utf-8";
                return Utf8NoBom;
            }
            return FromCodePage(GetAnsiCodePage(), "ansi", out description, out valid);
        }

        if (int.TryParse(s, out int cp) && cp > 0 && cp <= 65535)
            return FromCodePage(cp, "cp" + cp, out description, out valid);

        Encoding? named = TryGetByName(s);
        if (named != null)
        {
            description = named.WebName;
            return named;
        }

        valid = false;
        description = "utf-8";
        return Utf8NoBom;
    }

    private static Encoding FromCodePage(int cp, string label, out string description, out bool valid)
    {
        valid = true;
        if (cp == 65001)
        {
            description = "utf-8";
            return Utf8NoBom;
        }

        if (cp <= 0)
        {
            valid = false;
            description = "utf-8";
            return Utf8NoBom;
        }

        try
        {
            Encoding e = Encoding.GetEncoding(cp);
            description = label + "(" + cp + ")";
            return e;
        }
        catch
        {
            // Unity Mono 不随带 I18N.CJK：Windows 下改用 kernel32 的 MultiByteToWideChar 兜底
            if (IsWindowsRuntime())
            {
                try
                {
                    var win = new WinCodePageEncoding(cp);
                    // 自检：能解码一个 ASCII 字节才算可用
                    if (win.GetString(new byte[] { 0x41 }) == "A")
                    {
                        description = label + "(" + cp + ",win32)";
                        return win;
                    }
                }
                catch
                {
                    // 落入下方回退
                }
            }
        }

        valid = false;
        description = "utf-8";
        return Utf8NoBom;
    }

    private static Encoding? TryGetByName(string name)
    {
        try { return Encoding.GetEncoding(name); }
        catch
        {
            // 常见别名兜底（Mono 缺 I18N 时依赖 Win32）
            int cp = name.ToLowerInvariant() switch
            {
                "gbk" => 936,
                "gb2312" => 936,
                "gb18030" => 54936,
                "big5" => 950,
                "shift_jis" or "shift-jis" or "sjis" => 932,
                "euc-kr" => 949,
                _ => 0,
            };
            if (cp == 0 || !IsWindowsRuntime())
                return null;
            return FromCodePage(cp, name, out _, out bool ok) is { } e && ok ? e : null;
        }
    }

    public static bool IsWindowsRuntime() =>
        Environment.OSVersion.Platform == PlatformID.Win32NT;

    public static int GetOemCodePage()
    {
        if (!IsWindowsRuntime()) return 0;
        try { return (int)NativeMethods.GetOEMCP(); } catch { return 0; }
    }

    public static int GetAnsiCodePage()
    {
        if (!IsWindowsRuntime()) return 0;
        try { return (int)NativeMethods.GetACP(); } catch { return 0; }
    }

    internal static class NativeMethods
    {
        [DllImport("kernel32.dll")] internal static extern uint GetOEMCP();
        [DllImport("kernel32.dll")] internal static extern uint GetACP();

        // CharSet.Unicode：char[] 按 UTF-16 原样传递；输出缓冲区必须 [Out]，否则 CLR 不会把结果拷回托管数组
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        internal static extern int MultiByteToWideChar(uint codePage, uint flags, [In] byte[] bytes, int byteCount, [Out] char[]? chars, int charCount);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        internal static extern int WideCharToMultiByte(uint codePage, uint flags, [In] char[] chars, int charCount, [Out] byte[]? bytes, int byteCount, IntPtr defaultChar, IntPtr usedDefault);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool IsDBCSLeadByteEx(uint codePage, byte testChar);
    }
}

/// <summary>
/// 基于 Win32 MultiByteToWideChar / WideCharToMultiByte 的代码页编码（仅 Windows；用于运行时缺少 I18N 时兜底）。
/// 解码器跨块保留未完成的双字节前导字节，避免流式读取时在块边界出现乱码。
/// </summary>
internal sealed class WinCodePageEncoding : Encoding
{
    private readonly uint _cp;

    public WinCodePageEncoding(int codePage) : base(codePage)
    {
        _cp = (uint)codePage;
    }

    public override string WebName => "cp" + _cp;

    public override int GetByteCount(char[] chars, int index, int count)
    {
        if (count == 0) return 0;
        var slice = new char[count];
        Array.Copy(chars, index, slice, 0, count);
        int n = TerminalEncoding.NativeMethods.WideCharToMultiByte(_cp, 0, slice, count, null, 0, IntPtr.Zero, IntPtr.Zero);
        return n;
    }

    public override int GetBytes(char[] chars, int charIndex, int charCount, byte[] bytes, int byteIndex)
    {
        if (charCount == 0) return 0;
        var slice = new char[charCount];
        Array.Copy(chars, charIndex, slice, 0, charCount);
        int need = TerminalEncoding.NativeMethods.WideCharToMultiByte(_cp, 0, slice, charCount, null, 0, IntPtr.Zero, IntPtr.Zero);
        var tmp = new byte[need];
        TerminalEncoding.NativeMethods.WideCharToMultiByte(_cp, 0, slice, charCount, tmp, need, IntPtr.Zero, IntPtr.Zero);
        Array.Copy(tmp, 0, bytes, byteIndex, need);
        return need;
    }

    public override int GetCharCount(byte[] bytes, int index, int count)
    {
        if (count == 0) return 0;
        var slice = new byte[count];
        Array.Copy(bytes, index, slice, 0, count);
        return TerminalEncoding.NativeMethods.MultiByteToWideChar(_cp, 0, slice, count, null, 0);
    }

    public override int GetChars(byte[] bytes, int byteIndex, int byteCount, char[] chars, int charIndex)
    {
        if (byteCount == 0) return 0;
        var slice = new byte[byteCount];
        Array.Copy(bytes, byteIndex, slice, 0, byteCount);
        int need = TerminalEncoding.NativeMethods.MultiByteToWideChar(_cp, 0, slice, byteCount, null, 0);
        var tmp = new char[need];
        TerminalEncoding.NativeMethods.MultiByteToWideChar(_cp, 0, slice, byteCount, tmp, need);
        Array.Copy(tmp, 0, chars, charIndex, need);
        return need;
    }

    public override int GetMaxByteCount(int charCount) => (charCount + 1) * 4;

    public override int GetMaxCharCount(int byteCount) => byteCount + 1;

    public override Decoder GetDecoder() => new WinDecoder(this, _cp);

    private sealed class WinDecoder : Decoder
    {
        private readonly WinCodePageEncoding _enc;
        private readonly uint _cp;
        private int _pending = -1; // 上一块末尾的双字节前导字节

        public WinDecoder(WinCodePageEncoding enc, uint cp)
        {
            _enc = enc;
            _cp = cp;
        }

        public override int GetCharCount(byte[] bytes, int index, int count) =>
            GetCharCount(bytes, index, count, false);

        public override int GetCharCount(byte[] bytes, int index, int count, bool flush)
        {
            byte[] joined = Join(bytes, index, count, flush, out _);
            return joined.Length == 0 ? 0 : _enc.GetCharCount(joined, 0, joined.Length);
        }

        public override int GetChars(byte[] bytes, int byteIndex, int byteCount, char[] chars, int charIndex) =>
            GetChars(bytes, byteIndex, byteCount, chars, charIndex, false);

        public override int GetChars(byte[] bytes, int byteIndex, int byteCount, char[] chars, int charIndex, bool flush)
        {
            byte[] joined = Join(bytes, byteIndex, byteCount, flush, out int newPending);
            _pending = newPending;
            return joined.Length == 0 ? 0 : _enc.GetChars(joined, 0, joined.Length, chars, charIndex);
        }

        public override void Reset() => _pending = -1;

        private byte[] Join(byte[] bytes, int index, int count, bool flush, out int newPending)
        {
            int total = count + (_pending >= 0 ? 1 : 0);
            var buf = new byte[total];
            int o = 0;
            if (_pending >= 0) buf[o++] = (byte)_pending;
            Array.Copy(bytes, index, buf, o, count);

            newPending = -1;
            if (!flush && total > 0 && TerminalEncoding.NativeMethods.IsDBCSLeadByteEx(_cp, buf[total - 1]) && CountTrailingLeads(buf) % 2 == 1)
            {
                newPending = buf[total - 1];
                var trimmed = new byte[total - 1];
                Array.Copy(buf, trimmed, total - 1);
                return trimmed;
            }
            return buf;
        }

        // 末尾连续出现的"前导字节"个数奇偶性无法单靠前导判断（GBK 的尾字节范围与前导重叠），
        // 这里按从头扫描的方式确定最后一个字节是否为未配对前导。
        private int CountTrailingLeads(byte[] buf)
        {
            int i = 0;
            int lastLeadAt = -1;
            while (i < buf.Length)
            {
                if (TerminalEncoding.NativeMethods.IsDBCSLeadByteEx(_cp, buf[i]))
                {
                    if (i == buf.Length - 1) { lastLeadAt = i; break; }
                    i += 2;
                }
                else
                {
                    i++;
                }
            }
            return lastLeadAt >= 0 ? 1 : 0;
        }
    }
}