// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Tls.Tests;

/// <summary>
/// 原生 TLS 证书生命周期：off / optional / required 三种模式、首次生成、二次加载、
/// 损坏或密码不匹配时留档重建、required 下 fail-closed、热替换（regen）与证书属性。
/// </summary>
public sealed class TlsCertificateServiceTests : IDisposable
{
    private readonly string _root;

    public TlsCertificateServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "sld-tls-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        Log.Clear();
    }

    public void Dispose()
    {
        TlsCertificateService.Init("off", Path.Combine(_root, "reset"));
        try { Directory.Delete(_root, true); } catch { /* 忽略 */ }
    }

    private string Dir(string name = "SLDataAPI") => Path.Combine(_root, name);

    [Fact]
    public void Off_ReturnsOffBanner_AndCreatesNoCertificateFiles()
    {
        string dir = Dir();
        string banner = TlsCertificateService.Init("off", dir);

        Assert.Equal("TLS: off", banner);
        Assert.Equal(TlsMode.Off, TlsCertificateService.Mode);
        Assert.Null(TlsCertificateService.Current);
        Assert.Null(TlsCertificateService.Fingerprint);
        Assert.False(File.Exists(Path.Combine(dir, TlsCertificateService.PfxFileName)));
        Assert.False(File.Exists(Path.Combine(dir, TlsCertificateService.PasswordFileName)));
    }

    [Fact]
    public void Optional_FirstStart_GeneratesPfxAndPassword_WithPrivateKey()
    {
        string dir = Dir();
        string banner = TlsCertificateService.Init("optional", dir);

        Assert.Equal(TlsMode.Optional, TlsCertificateService.Mode);
        var cert = TlsCertificateService.Current;
        Assert.NotNull(cert);
        Assert.True(cert!.HasPrivateKey);
        Assert.Equal(TlsCertificateService.SubjectName, cert.Subject);
        Assert.Equal("bouncycastle", TlsCertificateService.Source);
        Assert.True(File.Exists(TlsCertificateService.PfxPath));
        Assert.True(File.Exists(TlsCertificateService.PasswordPath));
        Assert.Equal(Path.Combine(dir, TlsCertificateService.PfxFileName), TlsCertificateService.PfxPath);

        string fp = TlsPolicy.ComputeFingerprint(cert.RawData);
        Assert.Equal(fp, TlsCertificateService.Fingerprint);
        Assert.Matches("^([0-9A-F]{2}:){31}[0-9A-F]{2}$", fp);
        Assert.Equal($"TLS: optional, SHA-256 {fp}", banner);
        Assert.Equal(banner, TlsCertificateService.Banner());
        Assert.False(File.Exists(TlsCertificateService.PfxPath + ".tmp"));
        Assert.False(File.Exists(TlsCertificateService.PasswordPath + ".tmp"));
    }

    [Fact]
    public void GeneratedPassword_IsUrlSafeRandom_AndUnlocksThePfx()
    {
        TlsCertificateService.Init("optional", Dir());
        string password = File.ReadAllText(TlsCertificateService.PasswordPath);

        Assert.Matches("^[A-Za-z0-9_-]{43}$", password);
        using var loaded = new X509Certificate2(File.ReadAllBytes(TlsCertificateService.PfxPath), password);
        Assert.True(loaded.HasPrivateKey);
        Assert.Equal(TlsCertificateService.Fingerprint, TlsPolicy.ComputeFingerprint(loaded.RawData));
    }

    [Fact]
    public void GeneratedCertificate_IsRsa2048_ServerAuth_NotCa_TenYears()
    {
        TlsCertificateService.Init("optional", Dir());
        var cert = TlsCertificateService.Current!;

        using (RSA? rsa = cert.GetRSAPublicKey())
        {
            Assert.NotNull(rsa);
            Assert.Equal(2048, rsa!.KeySize);
        }
        Assert.Equal("sha256RSA", cert.SignatureAlgorithm.FriendlyName);

        var basic = cert.Extensions.OfType<X509BasicConstraintsExtension>().Single();
        Assert.False(basic.CertificateAuthority);
        var eku = cert.Extensions.OfType<X509EnhancedKeyUsageExtension>().Single();
        Assert.Contains(eku.EnhancedKeyUsages.Cast<Oid>(), o => o.Value == "1.3.6.1.5.5.7.3.1");

        DateTime now = DateTime.UtcNow;
        Assert.True(cert.NotBefore.ToUniversalTime() <= now);
        Assert.InRange(cert.NotAfter.ToUniversalTime(), now.AddYears(10).AddDays(-2), now.AddYears(10).AddDays(1));
    }

    [Fact]
    public void SecondStart_LoadsExistingCertificate_FingerprintStable()
    {
        string dir = Dir();
        TlsCertificateService.Init("optional", dir);
        string first = TlsCertificateService.Fingerprint!;

        TlsCertificateService.Init("required", dir);

        Assert.Equal(TlsMode.Required, TlsCertificateService.Mode);
        Assert.Equal("loaded", TlsCertificateService.Source);
        Assert.Equal(first, TlsCertificateService.Fingerprint);
        Assert.Empty(Directory.GetFiles(dir, "*.bad-*"));
    }

    [Fact]
    public void CorruptPfx_IsRejected_Quarantined_AndRegenerated()
    {
        string dir = Dir();
        TlsCertificateService.Init("optional", dir);
        string old = TlsCertificateService.Fingerprint!;
        File.WriteAllBytes(TlsCertificateService.PfxPath, new byte[] { 0x30, 0x82, 0x00, 0x01, 0xFF });
        Log.Clear();

        TlsCertificateService.Init("optional", dir);

        Assert.Equal(TlsMode.Optional, TlsCertificateService.Mode);
        Assert.NotEqual(old, TlsCertificateService.Fingerprint);
        Assert.Equal("bouncycastle", TlsCertificateService.Source);
        Assert.Single(Directory.GetFiles(dir, TlsCertificateService.PfxFileName + ".bad-*"));
        Assert.Single(Directory.GetFiles(dir, TlsCertificateService.PasswordFileName + ".bad-*"));
        Assert.True(Log.Contains("warn", "无法加载"));
    }

    [Fact]
    public void WrongPassword_IsRejected_Quarantined_AndRegenerated()
    {
        string dir = Dir();
        TlsCertificateService.Init("optional", dir);
        string old = TlsCertificateService.Fingerprint!;
        File.WriteAllText(TlsCertificateService.PasswordPath, "definitely-not-the-password");

        TlsCertificateService.Init("optional", dir);

        Assert.NotEqual(old, TlsCertificateService.Fingerprint);
        Assert.Single(Directory.GetFiles(dir, TlsCertificateService.PfxFileName + ".bad-*"));
        Assert.True(TlsCertificateService.Current!.HasPrivateKey);
    }

    [Fact]
    public void CertificateWithoutPrivateKey_IsRejected_AndRegenerated()
    {
        string dir = Dir();
        TlsCertificateService.Init("optional", dir);
        string old = TlsCertificateService.Fingerprint!;
        string password = File.ReadAllText(TlsCertificateService.PasswordPath);
        using (var publicOnly = new X509Certificate2(TlsCertificateService.Current!.RawData))
            File.WriteAllBytes(TlsCertificateService.PfxPath, publicOnly.Export(X509ContentType.Pkcs12, password));

        TlsCertificateService.Init("optional", dir);

        Assert.NotEqual(old, TlsCertificateService.Fingerprint);
        Assert.True(TlsCertificateService.Current!.HasPrivateKey);
        Assert.Single(Directory.GetFiles(dir, TlsCertificateService.PfxFileName + ".bad-*"));
    }

    [Fact]
    public void OnlyPfxWithoutPasswordFile_GeneratesFreshPair()
    {
        string dir = Dir();
        TlsCertificateService.Init("optional", dir);
        string old = TlsCertificateService.Fingerprint!;
        File.Delete(TlsCertificateService.PasswordPath);

        TlsCertificateService.Init("optional", dir);

        Assert.NotEqual(old, TlsCertificateService.Fingerprint);
        Assert.True(File.Exists(TlsCertificateService.PasswordPath));
        Assert.Equal("bouncycastle", TlsCertificateService.Source);
    }

    [Theory]
    [InlineData("on")]
    [InlineData("tls")]
    [InlineData("REQUIRED!")]
    public void InvalidMode_FallsBackToOptional_AndWarns(string mode)
    {
        TlsCertificateService.Init(mode, Dir());

        Assert.Equal(TlsMode.Optional, TlsCertificateService.Mode);
        Assert.NotNull(TlsCertificateService.Current);
        Assert.True(Log.Contains("warn", "tls_mode"));
    }

    [Fact]
    public void Required_WhenCertificateUnavailable_StaysRequired_FailClosed()
    {
        string blocker = Path.Combine(_root, "not-a-dir");
        File.WriteAllText(blocker, "x");
        string dir = Path.Combine(blocker, "SLDataAPI");

        string banner = TlsCertificateService.Init("required", dir);

        Assert.Equal(TlsMode.Required, TlsCertificateService.Mode);
        Assert.Null(TlsCertificateService.Current);
        Assert.Null(TlsCertificateService.Fingerprint);
        Assert.Equal("TLS: required", banner);
        Assert.True(Log.Contains("error", "fail-closed"));
    }

    [Fact]
    public void Optional_WhenCertificateUnavailable_DegradesToOff()
    {
        string blocker = Path.Combine(_root, "not-a-dir");
        File.WriteAllText(blocker, "x");

        string banner = TlsCertificateService.Init("optional", Path.Combine(blocker, "SLDataAPI"));

        Assert.Equal(TlsMode.Off, TlsCertificateService.Mode);
        Assert.Null(TlsCertificateService.Current);
        Assert.Equal("TLS: off", banner);
    }

    [Fact]
    public void Regenerate_WhenOff_IsRefused()
    {
        TlsCertificateService.Init("off", Dir());

        Assert.False(TlsCertificateService.TryRegenerate(out _, out string newFp, out string error));
        Assert.Equal("", newFp);
        Assert.Contains("off", error);
    }

    [Fact]
    public void Regenerate_HotSwapsCertificate_AndPersistsIt()
    {
        string dir = Dir();
        TlsCertificateService.Init("required", dir);
        var before = TlsCertificateService.Current;
        string beforeFp = TlsCertificateService.Fingerprint!;

        Assert.True(TlsCertificateService.TryRegenerate(out string oldFp, out string newFp, out string error));

        Assert.Equal("", error);
        Assert.Equal(beforeFp, oldFp);
        Assert.NotEqual(oldFp, newFp);
        Assert.Equal(newFp, TlsCertificateService.Fingerprint);
        Assert.NotSame(before, TlsCertificateService.Current);
        Assert.True(before!.HasPrivateKey); // 旧证书不被 Dispose，已建立的连接可继续使用

        TlsCertificateService.Init("required", dir);
        Assert.Equal("loaded", TlsCertificateService.Source);
        Assert.Equal(newFp, TlsCertificateService.Fingerprint);
    }

    [Fact]
    public void OnUnix_DedicatedDirectoryAndSecrets_AreOwnerOnly()
    {
        if (OperatingSystem.IsWindows()) return;
        string dir = Dir();
        TlsCertificateService.Init("optional", dir);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
            File.GetUnixFileMode(dir));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(TlsCertificateService.PfxPath));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(TlsCertificateService.PasswordPath));
    }

    [Fact]
    public void WriteSensitiveFileAtomicallyCore_HardensTempFileBeforeWritingSecretPayload()
    {
        var steps = new List<string>();
        string target = Path.Combine(Dir(), TlsCertificateService.PasswordFileName);
        byte[] secret = System.Text.Encoding.ASCII.GetBytes("top-secret-tls-password");

        PathPermissionHardener.WriteSensitiveFileAtomicallyCore(
            target,
            secret,
            createEmptyTemp: tmp => steps.Add("create:" + Path.GetFileName(tmp)),
            hardenBeforeWrite: tmp => steps.Add("harden_before:" + Path.GetFileName(tmp)),
            writePayload: (tmp, data) => steps.Add($"write:{Path.GetFileName(tmp)}:{data.Length}"),
            replaceTarget: (tmp, dst) => steps.Add($"move:{Path.GetFileName(tmp)}->{Path.GetFileName(dst)}"),
            hardenAfterReplace: dst => steps.Add("harden_after:" + Path.GetFileName(dst)),
            cleanupTempOnFailure: tmp => steps.Add("cleanup:" + Path.GetFileName(tmp)));

        Assert.Equal(
            new[]
            {
                "create:sld_tls.pwd.tmp",
                "harden_before:sld_tls.pwd.tmp",
                $"write:sld_tls.pwd.tmp:{secret.Length}",
                "move:sld_tls.pwd.tmp->sld_tls.pwd",
                "harden_after:sld_tls.pwd",
            },
            steps);
    }

    [Fact]
    public void WriteSensitiveFileAtomicallyCore_WriteFailure_CleansTempWithoutTouchingTarget()
    {
        var steps = new List<string>();
        string target = Path.Combine(Dir(), TlsCertificateService.PasswordFileName);

        Assert.Throws<IOException>(() => PathPermissionHardener.WriteSensitiveFileAtomicallyCore(
            target,
            new byte[] { 1, 2, 3 },
            createEmptyTemp: _ => steps.Add("create"),
            hardenBeforeWrite: _ => steps.Add("harden_before"),
            writePayload: (_, _) => { steps.Add("write_fail"); throw new IOException("disk full"); },
            replaceTarget: (_, _) => steps.Add("move"),
            hardenAfterReplace: _ => steps.Add("harden_after"),
            cleanupTempOnFailure: _ => steps.Add("cleanup")));

        Assert.Equal(new[] { "create", "harden_before", "write_fail", "cleanup" }, steps);
    }

    [Fact]
    public void OnUnix_CreateHardenedEmptySensitiveFile_Is0600AndEmptyBeforeAnySecretIsWritten_AndRefusesSymlink()
    {
        if (OperatingSystem.IsWindows()) return;

        string dir = Dir();
        Directory.CreateDirectory(dir);
        string tmpPwd = Path.Combine(dir, TlsCertificateService.PasswordFileName + ".tmp");

        PathPermissionHardener.CreateHardenedEmptySensitiveFile(tmpPwd);
        Assert.True(File.Exists(tmpPwd));
        Assert.Equal(0L, new FileInfo(tmpPwd).Length);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(tmpPwd));

        // 若 .tmp 路径被预置为符号链接，必须拒绝写入
        File.Delete(tmpPwd);
        string decoy = Path.Combine(_root, "decoy.txt");
        File.WriteAllText(decoy, "untouched");
        File.CreateSymbolicLink(tmpPwd, decoy);

        Assert.Throws<IOException>(() =>
            PathPermissionHardener.WriteSensitiveFileAtomically(
                Path.Combine(dir, TlsCertificateService.PasswordFileName),
                System.Text.Encoding.ASCII.GetBytes("secret")));
        Assert.Equal("untouched", File.ReadAllText(decoy));
    }
}

/// <summary>同端口 TLS 嗅探与服务端握手：用生成的自签证书在回环地址上完成真实握手并校验指纹固定。</summary>
public sealed class TlsTransportTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sld-tls-transport-" + Guid.NewGuid().ToString("N"));

    public TlsTransportTests() => TlsCertificateService.Init("required", _dir);

    public void Dispose()
    {
        TlsCertificateService.Init("off", _dir);
        try { Directory.Delete(_dir, true); } catch { /* 忽略 */ }
    }

    private static (Socket server, TcpClient client) Connect()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var client = new TcpClient();
            client.Connect(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
            Socket server = listener.AcceptSocket();
            return (server, client);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public void Handshake_Succeeds_AndClientCanPinFingerprint()
    {
        var cert = TlsCertificateService.Current!;
        string expected = TlsCertificateService.Fingerprint!;
        var (server, client) = Connect();
        using var _s = server;
        using var _c = client;

        string? seen = null;
        using var clientSsl = new SslStream(client.GetStream(), false, (_, c, _, _) =>
        {
            seen = c == null ? null : TlsPolicy.ComputeFingerprint(c.GetRawCertData());
            return seen == expected;
        });
        var clientTask = clientSsl.AuthenticateAsClientAsync("SLDataAPI");

        // 客户端 ClientHello 首字节 0x16 → 嗅探判定为 TLS
        int first = TlsTransport.PeekFirstByte(server, 5000);
        Assert.Equal(0x16, first);
        Assert.True(TlsPolicy.IsTlsClientHello(TlsMode.Required, first));

        using var serverSsl = TlsTransport.TryAuthenticateServer(new NetworkStream(server, false), cert, 10000, out string error);
        Assert.True(clientTask.Wait(10000));

        Assert.NotNull(serverSsl);
        Assert.Equal("", error);
        Assert.Equal(expected, seen);
        Assert.True(clientSsl.IsAuthenticated);
        Assert.True(clientSsl.SslProtocol is SslProtocols.Tls12 or SslProtocols.Tls13);

        byte[] ping = "ping"u8.ToArray();
        clientSsl.Write(ping);
        clientSsl.Flush();
        byte[] buf = new byte[4];
        int read = 0;
        while (read < buf.Length) read += serverSsl!.Read(buf, read, buf.Length - read);
        Assert.Equal(ping, buf);
    }

    [Fact]
    public void PlaintextClient_IsRejectedByHandshake_AndSniffedAsNonTls()
    {
        var cert = TlsCertificateService.Current!;
        var (server, client) = Connect();
        using var _s = server;
        using var _c = client;

        var stream = client.GetStream();
        stream.Write("GET /get_sl_data HTTP/1.1\r\nHost: x\r\n\r\n"u8.ToArray());
        stream.Flush();

        int first = TlsTransport.PeekFirstByte(server, 5000);
        Assert.Equal((int)'G', first);
        Assert.False(TlsPolicy.IsTlsClientHello(TlsMode.Required, first));
        Assert.True(TlsPolicy.IsPlaintextRejected(TlsMode.Required, connectionIsTls: false));

        var ssl = TlsTransport.TryAuthenticateServer(new NetworkStream(server, false), cert, 5000, out string error);
        Assert.Null(ssl);
        Assert.StartsWith("TLS 握手失败", error);
    }

    [Fact]
    public void PeekFirstByte_TimesOutWithoutData_AndReportsClosedPeer()
    {
        var (server, client) = Connect();
        using var _s = server;

        Assert.Equal(-1, TlsTransport.PeekFirstByte(server, 50));

        client.Client.Shutdown(SocketShutdown.Both);
        client.Dispose();
        Assert.Equal(-2, TlsTransport.PeekFirstByte(server, 5000));
    }
}
