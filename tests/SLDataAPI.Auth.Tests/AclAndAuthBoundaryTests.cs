// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SLDataAPI.Auth;
using SLDataAPI.Control;
using Xunit;

namespace SLDataAPI.Auth.Tests;

/// <summary>
/// 鉴权与 ACL 权限边界对抗测试：
/// 覆盖路径规范化绕过、大小写绕过、重复 JSON 键差异解析、严格 RFC 8259 数字校验、
/// 插件管理只读/写判定、查询令牌边界、并发鉴权限流与会话降权边界。
/// </summary>
public class AclAndAuthBoundaryTests
{
    [Theory]
    [InlineData("/control/player/data", true)]
    [InlineData("/control/map/", true)]
    [InlineData("/control/adapted/com.example.shop/grant", true)]
    [InlineData("voice:/ws", true)]
    [InlineData("ws:subscribe_events", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("/control//round", false)]
    [InlineData("/control/map//", false)]
    [InlineData("/control/./round", false)]
    [InlineData("/control/map/../console/command", false)]
    [InlineData("/control/..", false)]
    [InlineData("/control\\round", false)]
    [InlineData("/control/%72ound", false)]
    [InlineData("/control/round?x=1", false)]
    [InlineData("/control/round#frag", false)]
    [InlineData("/control/round ", false)]
    [InlineData("/control/round\n", false)]
    [InlineData("/control/round\0", false)]
    [InlineData("relative/path", false)]
    public void IsCanonicalAclPath_RejectsAdversarialPaths(string? path, bool expected)
    {
        Assert.Equal(expected, EndpointAcl.IsCanonicalAclPath(path));
    }

    [Theory]
    [InlineData("/control//console/command")]
    [InlineData("/control/map/../console/command")]
    [InlineData("/control/./console/command")]
    [InlineData("/control/console\\command")]
    [InlineData("/control/console/%63ommand")]
    [InlineData("/control/console/command?foo=1")]
    [InlineData("/control/console/command#bar")]
    [InlineData("/control/console/command\r\n")]
    public void NonCanonicalPath_DeniedForDutyAdminAndRoot(string adversarialPath)
    {
        var dutyGrants = EndpointAcl.MergeEffective("duty", null, null);
        var adminGrants = EndpointAcl.MergeEffective("admin", null, null);
        var rootGrants = EndpointAcl.MergeEffective("root", null, null);

        var rootPrincipal = new ApiKeyPrincipal
        {
            Id = "root",
            Template = "root",
            Grants = rootGrants,
        };
        var adminPrincipal = new ApiKeyPrincipal
        {
            Id = "admin-1",
            Template = "admin",
            Grants = adminGrants,
        };

        Assert.False(EndpointAcl.IsAllowed(dutyGrants, adversarialPath, wantWrite: false));
        Assert.False(EndpointAcl.IsAllowed(adminGrants, adversarialPath, wantWrite: false));
        Assert.False(EndpointAcl.IsAllowed(rootGrants, adversarialPath, wantWrite: true));
        Assert.False(adminPrincipal.Allows(adversarialPath, wantWrite: false));
        Assert.False(rootPrincipal.Allows(adversarialPath, wantWrite: true));
        // 写判定同样 fail-closed
        Assert.True(EndpointAcl.IsWriteOperation(adversarialPath, "{}"));
    }

    [Fact]
    public void AdaptedDenyOverride_CannotBeBypassedByMixedCaseOrTraversal()
    {
        var overrides = new Dictionary<string, object>
        {
            ["/control/adapted/"] = true,
            ["/control/adapted/secret.plugin/"] = false,
        };
        var grants = EndpointAcl.MergeEffective("admin", null, overrides);

        Assert.True(EndpointAcl.IsAllowed(grants, "/control/adapted/public.plugin/ping", wantWrite: true));
        Assert.False(EndpointAcl.IsAllowed(grants, "/control/adapted/secret.plugin/nuke", wantWrite: true));
        Assert.False(EndpointAcl.IsAllowed(grants, "/control/adapted/SECRET.PLUGIN/nuke", wantWrite: true));
        Assert.False(EndpointAcl.IsAllowed(grants, "/control/adapted/Secret.Plugin/Nuke", wantWrite: false));
        Assert.False(EndpointAcl.IsAllowed(grants, "/control/adapted//secret.plugin/nuke", wantWrite: true));
        Assert.False(EndpointAcl.IsAllowed(grants, "/control/adapted/public.plugin/../secret.plugin/nuke", wantWrite: true));
        Assert.False(EndpointAcl.IsAllowed(grants, "/control/adapted/%73ecret.plugin/nuke", wantWrite: true));
    }

    [Fact]
    public void EqualLengthMixedCaseGrantConflict_FailsClosedDenyWins()
    {
        var grants = new Dictionary<string, EndpointGrant>(StringComparer.Ordinal)
        {
            ["/control/adapted/demo/"] = EndpointGrant.FromBool(true),
            ["/control/adapted/DEMO/"] = EndpointGrant.FromBool(false),
        };

        Assert.False(EndpointAcl.IsAllowed(grants, "/control/adapted/demo/action", wantWrite: false));
        Assert.False(EndpointAcl.IsAllowed(grants, "/control/adapted/DEMO/action", wantWrite: false));
    }

    [Fact]
    public void PluginsEndpoint_ClassifiesListAsReadOnlyAndMutationsAsWrite()
    {
        Assert.False(EndpointAcl.IsWriteOperation("/control/plugins", null));
        Assert.False(EndpointAcl.IsWriteOperation("/control/plugins", ""));
        Assert.False(EndpointAcl.IsWriteOperation("/control/plugins", "{}"));
        Assert.False(EndpointAcl.IsWriteOperation("/control/plugins", "{\"action\":\"list\"}"));
        Assert.False(EndpointAcl.IsWriteOperation("/control/plugins", "{\"action\":\"  LIST  \"}"));

        Assert.True(EndpointAcl.IsWriteOperation("/control/plugins", "{\"action\":\"reload\"}"));
        Assert.True(EndpointAcl.IsWriteOperation("/control/plugins", "{\"action\":\"stage\",\"name\":\"Demo\"}"));
        Assert.True(EndpointAcl.IsWriteOperation("/control/plugins", "{\"action\":\"clear\"}"));
        Assert.True(EndpointAcl.IsWriteOperation("/control/plugins", "{\"action\":\"apply\"}"));
        Assert.True(EndpointAcl.IsWriteOperation("/control/plugins", "{\"action\":\"unknown\"}"));
        Assert.True(EndpointAcl.IsWriteOperation("/control/plugins", "not-json"));
    }

    [Theory]
    [InlineData("/control/player/inventory", "{\"action\":\"add\",\"ACTION\":\"list\"}")]
    [InlineData("/control/player/inventory", "{\"ACTION\":\"add\",\"action\":\"list\"}")]
    [InlineData("/control/admin/state", "{\"godmode\":true,\"GODMODE\":null}")]
    [InlineData("/control/plugins", "{\"action\":\"apply\",\"Action\":\"list\"}")]
    [InlineData("/control/cassie", "{\"action\":\"send\",\"ACTION\":\"status\",\"message\":\"hi\"}")]
    public void CaseCollidingDuplicateJsonKeys_RejectedByNormalizerAndFailClosedInAcl(string path, string body)
    {
        // ACL 必须 fail-closed 判为写操作，不能按其中一个键放行为只读
        Assert.True(EndpointAcl.IsWriteOperation(path, body));

        // HTTP 与 WS 规范化器必须直接拒绝大小写碰撞重名键
        Assert.False(ControlRequestBodyNormalizer.TryNormalizeJsonObjectBody(body, out _, out _));

        var wsObj = JObject.Parse(body);
        Assert.False(ControlRequestBodyNormalizer.TryNormalizeWsCallBody(wsObj, out _, out _));
    }

    [Theory]
    [InlineData("{\"action\":\"list\",\"amount\":+1}")]
    [InlineData("{\"action\":\"list\",\"amount\":.5}")]
    [InlineData("{\"action\":\"list\",\"amount\":1.}")]
    [InlineData("{\"action\":\"list\",\"amount\":01}")]
    [InlineData("{\"action\":\"list\",\"amount\":-01}")]
    [InlineData("{\"action\":\"list\",\"amount\":1e}")]
    [InlineData("{\"action\":\"list\",\"amount\":1e+}")]
    public void NonRfc8259JsonNumbers_FailClosedAsWriteInAcl(string body)
    {
        Assert.True(EndpointAcl.IsWriteOperation("/control/player/inventory", body));
    }

    [Theory]
    [InlineData("{\"action\":\"list\",\"n\":0}")]
    [InlineData("{\"action\":\"list\",\"n\":-0}")]
    [InlineData("{\"action\":\"list\",\"n\":42}")]
    [InlineData("{\"action\":\"list\",\"n\":-12.34}")]
    [InlineData("{\"action\":\"list\",\"n\":1.5e-2}")]
    [InlineData("{\"action\":\"list\",\"n\":1E+10}")]
    public void ValidRfc8259JsonNumbers_AllowReadOnlyInAcl(string body)
    {
        Assert.False(EndpointAcl.IsWriteOperation("/control/player/inventory", body));
    }

    [Theory]
    [InlineData("?token=abc123", true, "abc123")]
    [InlineData("token=abc123", true, "abc123")]
    [InlineData("?foo=1&token=abc%20def&bar=2", true, "abc def")]
    [InlineData("?TOKEN=CaseValue", true, "CaseValue")]
    [InlineData("?foo=1&bar=2", false, "")]
    [InlineData("?", false, "")]
    [InlineData("", false, "")]
    [InlineData(null, false, "")]
    public void ControlAuth_QueryTokenParsing_HandlesOptionalLeadingQuestionMark(
        string? query, bool hasToken, string expectedToken)
    {
        Assert.Equal(hasToken, ControlAuth.QueryHasTokenParam(query));
        Assert.Equal(expectedToken, ControlAuth.ExtractDataPlaneToken(null, query));
    }

    [Fact]
    public void ControlMessageValidation_ClampDurationSeconds_HandlesNaNAndInfinities()
    {
        Assert.Equal(ControlMessageValidation.DefaultDurationSeconds, ControlMessageValidation.ClampDurationSeconds(float.NaN));
        Assert.Equal(ControlMessageValidation.DefaultDurationSeconds, ControlMessageValidation.ClampDurationSeconds(float.NegativeInfinity));
        Assert.Equal(ControlMessageValidation.DefaultDurationSeconds, ControlMessageValidation.ClampDurationSeconds(0f));
        Assert.Equal(ControlMessageValidation.DefaultDurationSeconds, ControlMessageValidation.ClampDurationSeconds(-3f));
        Assert.Equal(ControlMessageValidation.MaxDurationSeconds, ControlMessageValidation.ClampDurationSeconds(float.PositiveInfinity));
        Assert.Equal(ControlMessageValidation.MaxDurationSeconds, ControlMessageValidation.ClampDurationSeconds(120f));
        Assert.Equal(12.5f, ControlMessageValidation.ClampDurationSeconds(12.5f));
    }

    [Fact]
    public async Task ControlAuth_ConcurrentFailures_LockoutIsThreadSafeAndIpv6PrefixBucketed()
    {
        const string secret = "s3cr3t-test-token-value-1234567890";
        var noProxies = TrustedProxyList.Parse(Array.Empty<string>());

        // 并发从同一 /64 IPv6 网段不同后缀发起失败鉴权
        var tasks = new Task[16];
        for (int i = 0; i < tasks.Length; i++)
        {
            int idx = i;
            tasks[i] = Task.Run(() =>
            {
                string ip = $"2001:db8:9f4a:c301::{idx + 1:x}";
                ControlAuth.TryAuthenticate(ip, "wrong-token", secret, out _, highPrivilege: false, trustedProxies: noProxies);
            });
        }
        await Task.WhenAll(tasks);

        // 同一 /64 下的另一个地址也应已被锁定（即使用正确 token 也拒绝并返回锁定提示）
        bool ok = ControlAuth.TryAuthenticate("2001:db8:9f4a:c301::ffff", secret, secret, out string err, highPrivilege: false, trustedProxies: noProxies);
        Assert.False(ok);
        Assert.Contains("锁定", err);

        // 另一个 /64 网段不受影响
        bool otherOk = ControlAuth.TryAuthenticate("2001:db8:9f4a:c302::1", secret, secret, out string otherErr, highPrivilege: false, trustedProxies: noProxies);
        Assert.True(otherOk);
        Assert.Equal("", otherErr);
    }

    [Fact]
    public void ApiKeySessionPolicy_DetectsDowngradeOnPrefixAndExpiryAndRevocation()
    {
        var now = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
        var originalGrants = EndpointAcl.MergeEffective("admin", null, null);
        var original = new ApiKeyPrincipal
        {
            Id = "k1",
            Template = "admin",
            Fingerprint = "sha256:aaa",
            ExpiresAtUtc = now.AddHours(1),
            Grants = originalGrants,
        };

        // 权限下调（撤销 /control/map/）应被检测为 PermissionDowngraded
        var downgradedGrants = EndpointAcl.MergeEffective("admin", null, new Dictionary<string, object>
        {
            ["/control/map/"] = false,
        });
        var downgraded = new ApiKeyPrincipal
        {
            Id = "k1",
            Template = "admin",
            Fingerprint = "sha256:aaa",
            ExpiresAtUtc = now.AddHours(1),
            Grants = downgradedGrants,
        };
        Assert.True(ApiKeySessionPolicy.IsPermissionDowngraded(original, downgraded));

        var checkDowngraded = ApiKeySessionPolicy.EvaluateSession(
            original, downgraded, now, requireRoot: false, requiredReadPath: null);
        Assert.False(checkDowngraded.IsValid);
        Assert.Equal(ApiKeySessionInvalidReason.PermissionDowngraded, checkDowngraded.Reason);

        // 过期边界（now == ExpiresAtUtc）视为已过期
        var checkExpired = ApiKeySessionPolicy.EvaluateSession(
            original, original, now.AddHours(1), requireRoot: false, requiredReadPath: null);
        Assert.False(checkExpired.IsValid);
        Assert.Equal(ApiKeySessionInvalidReason.Expired, checkExpired.Reason);

        // 吊销（current == null）
        var checkRevoked = ApiKeySessionPolicy.EvaluateSession(
            original, null, now, requireRoot: false, requiredReadPath: null);
        Assert.False(checkRevoked.IsValid);
        Assert.Equal(ApiKeySessionInvalidReason.RevokedOrDeleted, checkRevoked.Reason);
    }

    [Theory]
    [InlineData("/control/Map/Layout", "{}", false)]
    [InlineData("/control/MAP/SEED", "{}", false)]
    [InlineData("/control/Logs", "{}", false)]
    [InlineData("/control/Logs/Status", "{}", false)]
    [InlineData("/control/Admin/Display", "{\"action\":\"list\"}", false)]
    [InlineData("/control/Admin/Display", "{\"action\":\"show\",\"key\":\"k\",\"text\":\"hi\"}", true)]
    [InlineData("/control/Plugins/SlPlayer", "{\"action\":\"status\"}", false)]
    [InlineData("/control/Plugins/SlPlayer", "{\"action\":\"play\"}", true)]
    [InlineData("/control/Map/Facility", "{\"action\":\"doors\"}", true)]
    [InlineData("/control/Reports", "{\"action\":\"list\"}", false)]
    [InlineData("/control/Reports", "{\"action\":\"handle\"}", true)]
    public void IsWriteOperation_HandlesMixedCasePathsConsistentlyWithAclMatching(
        string path, string body, bool expectedWrite)
    {
        Assert.Equal(expectedWrite, EndpointAcl.IsWriteOperation(path, body, scpsl15: true));
        Assert.True(EndpointAcl.IsCanonicalAclPath(path));

        var dutyGrants = EndpointAcl.MergeEffective("duty", null, null);
        if (path.StartsWith("/control/map/", StringComparison.OrdinalIgnoreCase))
        {
            Assert.Equal(!expectedWrite, EndpointAcl.IsAllowed(dutyGrants, path, expectedWrite));
        }
    }

    [Theory]
    [InlineData("sldataapi apikey create test duty", true)]
    [InlineData(".SLDA apikey list", true)]
    [InlineData("  \"sldataapi\"  cert show", true)]
    [InlineData("wrapper_cmd\t/slda\nstatus", true)]
    [InlineData("broadcast hello world", false)]
    [InlineData("sldataapi_other status", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void RemoteCommandGuard_BlocksManagementCliVariants(string? command, bool expectedBlocked)
    {
        Assert.Equal(expectedBlocked, RemoteCommandGuard.IsManagementCommand(command));
    }
}
