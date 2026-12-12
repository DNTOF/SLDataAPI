// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System.Collections;
using System.Security.Cryptography;

// 测试运行时（.NET 8）没有 Unity Mono 自带的 Mono.Security。这里提供同名最小桩：
// 构造即抛 PlatformNotSupportedException，让 TlsCertificateService 走真实的 BouncyCastle 回退路径，
// 与插件在 .NET Framework / 缺少 Mono.Security 环境下的行为一致。桩本身不参与任何证书生成。
namespace Mono.Security.X509
{
    public class X509Extension { }

    public sealed class X509ExtensionCollection : List<X509Extension> { }

    public sealed class X509CertificateBuilder
    {
        public X509CertificateBuilder(int version) =>
            throw new PlatformNotSupportedException("Mono.Security is not available in the test runtime");

        public byte[] SerialNumber { get; set; } = Array.Empty<byte>();
        public string IssuerName { get; set; } = "";
        public string SubjectName { get; set; } = "";
        public DateTime NotBefore { get; set; }
        public DateTime NotAfter { get; set; }
        public AsymmetricAlgorithm? SubjectPublicKey { get; set; }
        public string Hash { get; set; } = "";
        public X509ExtensionCollection Extensions { get; } = new();
        public byte[] Sign(AsymmetricAlgorithm key) => throw new PlatformNotSupportedException();
    }

    public sealed class X509Certificate
    {
        public X509Certificate(byte[] data) => throw new PlatformNotSupportedException();
    }

    public sealed class PKCS12
    {
        public string Password { get; set; } = "";
        public void AddCertificate(X509Certificate cert, IDictionary attributes) => throw new PlatformNotSupportedException();
        public void AddPkcs8ShroudedKeyBag(AsymmetricAlgorithm key, IDictionary attributes) => throw new PlatformNotSupportedException();
        public byte[] GetBytes() => throw new PlatformNotSupportedException();
    }
}

namespace Mono.Security.X509.Extensions
{
    public sealed class BasicConstraintsExtension : Mono.Security.X509.X509Extension
    {
        public bool CertificateAuthority { get; set; }
    }

    public sealed class ExtendedKeyUsageExtension : Mono.Security.X509.X509Extension
    {
        public ArrayList KeyPurpose { get; } = new();
    }
}
