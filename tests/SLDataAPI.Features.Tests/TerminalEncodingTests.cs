// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.IO;
using System.Text;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public class TerminalEncodingTests
{
    static TerminalEncodingTests()
    {
        // net8 测试宿主默认没有 GBK 等代码页，注册后才能做对照
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    private static readonly byte[] ZhongWenGbk = { 0xD6, 0xD0, 0xCE, 0xC4 }; // "中文"

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("auto")]
    [InlineData("AUTO")]
    [InlineData("oem")]
    [InlineData("ansi")]
    public void NonWindows_AlwaysUtf8(string? setting)
    {
        Encoding e = TerminalEncoding.Resolve(setting, isWindows: false, out string desc, out bool valid);
        Assert.True(valid);
        Assert.Equal(65001, e.CodePage);
        Assert.Equal("utf-8", desc);
        Assert.Empty(e.GetPreamble());
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("UTF8")]
    [InlineData("65001")]
    public void ExplicitUtf8_IsUtf8NoBom(string setting)
    {
        Encoding e = TerminalEncoding.Resolve(setting, isWindows: true, out _, out bool valid);
        Assert.True(valid);
        Assert.Equal(65001, e.CodePage);
        Assert.Empty(e.GetPreamble());
    }

    [Fact]
    public void ExplicitCodePageNumber_And_Name_DecodeGbk()
    {
        Encoding byNumber = TerminalEncoding.Resolve("936", isWindows: false, out _, out bool v1);
        Assert.True(v1);
        Assert.Equal("中文", byNumber.GetString(ZhongWenGbk));

        Encoding byName = TerminalEncoding.Resolve("gbk", isWindows: false, out _, out bool v2);
        Assert.True(v2);
        Assert.Equal("中文", byName.GetString(ZhongWenGbk));
    }

    [Theory]
    [InlineData("no-such-encoding")]
    [InlineData("99999999")]
    [InlineData("-5")]
    public void Unknown_FallsBackToUtf8_AndReportsInvalid(string setting)
    {
        Encoding e = TerminalEncoding.Resolve(setting, isWindows: true, out string desc, out bool valid);
        Assert.False(valid);
        Assert.Equal(65001, e.CodePage);
        Assert.Equal("utf-8", desc);
    }

    [Fact]
    public void Windows_Auto_UsesSystemOemCodePage()
    {
        if (!TerminalEncoding.IsWindowsRuntime()) return;

        int oem = TerminalEncoding.GetOemCodePage();
        Assert.True(oem > 0);
        Encoding e = TerminalEncoding.Resolve("auto", isWindows: true, out string desc, out bool valid);
        Assert.True(valid);
        Assert.Equal(oem, e.CodePage);
        Assert.Contains("oem", desc, StringComparison.OrdinalIgnoreCase);
    }

    // ────────────── Win32 兜底编码（Unity Mono 缺 I18N 时使用） ──────────────

    [Fact]
    public void WinCodePageEncoding_MatchesManagedGbk()
    {
        if (!TerminalEncoding.IsWindowsRuntime()) return;

        var win = new WinCodePageEncoding(936);
        Encoding managed = Encoding.GetEncoding(936);
        string sample = "Hello 中文，路径 D:\\测试\\文件.txt";
        byte[] bytes = managed.GetBytes(sample);

        Assert.Equal(sample, win.GetString(bytes));
        Assert.Equal(bytes, win.GetBytes(sample));
        Assert.Equal(managed.GetString(ZhongWenGbk), win.GetString(ZhongWenGbk));
    }

    [Fact]
    public void WinCodePageEncoding_Decoder_KeepsLeadByteAcrossChunks()
    {
        if (!TerminalEncoding.IsWindowsRuntime()) return;

        var win = new WinCodePageEncoding(936);
        Decoder d = win.GetDecoder();
        var sb = new StringBuilder();

        // "中文" = D6 D0 CE C4：在每个可能的位置切开，都不能出现乱码
        for (int split = 0; split <= ZhongWenGbk.Length; split++)
        {
            d.Reset();
            sb.Clear();
            byte[] a = ZhongWenGbk[..split];
            byte[] b = ZhongWenGbk[split..];
            char[] buf = new char[16];
            int n1 = d.GetChars(a, 0, a.Length, buf, 0);
            sb.Append(buf, 0, n1);
            int n2 = d.GetChars(b, 0, b.Length, buf, 0);
            sb.Append(buf, 0, n2);
            Assert.Equal("中文", sb.ToString());
        }
    }

    [Fact]
    public void WinCodePageEncoding_StreamReader_DecodesChunkedGbkOutput()
    {
        if (!TerminalEncoding.IsWindowsRuntime()) return;

        Encoding managed = Encoding.GetEncoding(936);
        string text = string.Concat(System.Linq.Enumerable.Repeat("中文输出测试ABC\r\n", 400));
        byte[] bytes = managed.GetBytes(text);

        using var slow = new TrickleStream(bytes, chunk: 7); // 7 字节一块，必然切开双字节字符
        using var reader = new StreamReader(slow, new WinCodePageEncoding(936), false, 16);
        Assert.Equal(text, reader.ReadToEnd());
    }

    private sealed class TrickleStream : Stream
    {
        private readonly byte[] _data;
        private readonly int _chunk;
        private int _pos;

        public TrickleStream(byte[] data, int chunk)
        {
            _data = data;
            _chunk = chunk;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = Math.Min(Math.Min(_chunk, count), _data.Length - _pos);
            Array.Copy(_data, _pos, buffer, offset, n);
            _pos += n;
            return n;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _data.Length;
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    // ────────────── 真实子进程：cmd.exe / powershell.exe 中文输出 ──────────────

    private static TerminalSettings Settings(string shell, string encoding) => new TerminalSettings(
        enabled: true,
        shell: shell,
        workingDirectory: "",
        execTimeoutSeconds: 20,
        idleTimeoutSeconds: 60,
        maxSessionSeconds: 120,
        maxSessions: 2,
        maxOutputBytes: 1048576,
        auditLog: "",
        defaultConfigDir: Path.GetTempPath(),
        encoding: encoding);

    [Theory]
    [InlineData("")]
    [InlineData("powershell")]
    public void Windows_Exec_ChineseFileNames_AreNotGarbled(string shell)
    {
        if (!TerminalEncoding.IsWindowsRuntime()) return;
        int oem = TerminalEncoding.GetOemCodePage();
        if (oem != 936) return; // 仅在简体中文系统（GBK）上有意义

        string dir = Path.Combine(Path.GetTempPath(), "sld_enc_" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "测试中文文件.txt"), "x");
            string cmd = shell == "powershell"
                ? $"Get-ChildItem -LiteralPath '{dir}' -Name"
                : $"dir /b \"{dir}\"";

            TerminalSettings s = Settings(shell, "auto");
            Assert.True(TerminalRunner.TryExecute(s, cmd, 20, out TerminalExecResult? res, out string err, out string code), err + code);
            Assert.NotNull(res);
            Assert.Contains("测试中文文件.txt", res!.Stdout);
            Assert.DoesNotContain('\uFFFD', res.Stdout);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void Windows_Exec_ChineseErrorMessage_OnStderr_IsReadable()
    {
        if (!TerminalEncoding.IsWindowsRuntime()) return;
        if (TerminalEncoding.GetOemCodePage() != 936) return;

        TerminalSettings s = Settings("", "auto");
        Assert.True(TerminalRunner.TryExecute(s, "nosuchcmd_sld264", 20, out TerminalExecResult? res, out string err, out string code), err + code);
        Assert.NotNull(res);
        // 中文系统报错形如 "'nosuchcmd_sld264' 不是内部或外部命令，也不是可运行的程序"
        Assert.Contains("不是内部或外部命令", res!.Stderr);
    }

    [Fact]
    public void Windows_ExplicitUtf8_OnGbkSystem_StaysGarbled_ProvingSettingIsHonored()
    {
        if (!TerminalEncoding.IsWindowsRuntime()) return;
        if (TerminalEncoding.GetOemCodePage() != 936) return;

        TerminalSettings s = Settings("", "utf-8");
        Assert.True(TerminalRunner.TryExecute(s, "nosuchcmd_sld264", 20, out TerminalExecResult? res, out _, out _));
        Assert.DoesNotContain("不是内部或外部命令", res!.Stderr);
    }

    [Fact]
    public void Settings_DefaultEncoding_IsAuto_AndTrimmed()
    {
        Assert.Equal("auto", Settings("", "").EncodingSetting);
        Assert.Equal("gbk", Settings("", "  gbk ").EncodingSetting);
    }

    [Fact]
    public void ResolveStreamEncoding_FollowsSettings()
    {
        Encoding e = TerminalRunner.ResolveStreamEncoding(Settings("", "utf-8"));
        Assert.Equal(65001, e.CodePage);
    }

    [Fact]
    public void CreateStartInfo_AppliesEncoding_WhenGiven()
    {
        var spec = TerminalPolicy.ResolveShell("", isWindows: true);
        Encoding gbk = Encoding.GetEncoding(936);
        var psi = TerminalRunner.CreateExecStartInfo(spec, "echo hi", Path.GetTempPath(), gbk);
        Assert.Equal(936, psi.StandardOutputEncoding!.CodePage);
        Assert.Equal(936, psi.StandardErrorEncoding!.CodePage);

        var psi2 = TerminalRunner.CreateInteractiveStartInfo(spec, Path.GetTempPath(), gbk);
        Assert.Equal(936, psi2.StandardOutputEncoding!.CodePage);

        var psi3 = TerminalRunner.CreateExecStartInfo(spec, "echo hi", Path.GetTempPath());
        Assert.Null(psi3.StandardOutputEncoding);
    }
}