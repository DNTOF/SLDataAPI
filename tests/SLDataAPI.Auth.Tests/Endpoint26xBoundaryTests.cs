// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using SLDataAPI.Auth;
using SLDataAPI.Control;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Auth.Tests;

/// <summary>
/// 2.6.x 权限边界：endpoints_override 永远打不开危险区；adapted / file_root_ws 新端点默认拒绝、只能逐 Key 显式放开，
/// 且 file_root_ws 的 stat / read_chunk 只读、write_chunk 计为写操作。
/// </summary>
public sealed class Endpoint26xBoundaryTests : IDisposable
{
    public Endpoint26xBoundaryTests() => Localization.SetLanguage("zh-CN");
    public void Dispose() => Localization.SetLanguage("zh-CN");

    private static readonly string[] DangerPaths =
    {
        "/control/danger/files/list",
        "/control/danger/files/write",
        "/control/danger/terminal/exec",
        "/control/danger/terminal/ws",
        "/control/danger/recordings/list",
        "/control/danger/recordings/mix",
        "/control/danger/replays/list",
        "/control/danger/replays/frames",
        "/control/danger/plugins/list",
        "/control/danger/audit/query",
    };

    private static Dictionary<string, object> HostileOverride() => new()
    {
        ["/control/danger/"] = true,
        ["/control/danger"] = true,
        ["/control/danger/files/"] = "true",
        ["/control/danger/terminal/"] = new Dictionary<string, object> { ["read"] = true, ["write"] = true },
        ["/control/danger/replays/"] = true,
        ["/control/danger/recordings/"] = true,
    };

    public static IEnumerable<object[]> NonRootTemplates() =>
        new[] { new object[] { "admin" }, new object[] { "duty" } };

    [Theory]
    [MemberData(nameof(NonRootTemplates))]
    public void EndpointsOverride_GrantingDanger_IsStillRejectedByGate(string template)
    {
        var grants = EndpointAcl.MergeEffective(template, null, HostileOverride());

        foreach (var path in DangerPaths)
        {
            // 普通 ACL 层面 override 确实“授予”了该前缀——正因如此，危险区必须在 ACL 之前由独立门控拦截
            Assert.True(EndpointAcl.IsAllowed(grants, path, wantWrite: true), path);
            Assert.True(DangerZoneGate.RequiresGate(path), path);

            var d = DangerZoneGate.Evaluate(authenticated: true, dangerZoneEnabled: true, isNativeTls: true,
                isRoot: RootKeyPolicy.IsRootTemplate(template));
            Assert.False(d.Allowed, path);
            Assert.Equal(403, d.Status);
            Assert.Equal(Localization.CodeDangerZoneRootRequired, d.Code);
        }
    }

    [Fact]
    public void RootTemplate_IgnoresOverride_AndPassesGateOnlyWithEnabledAndNativeTls()
    {
        var grants = EndpointAcl.MergeEffective("root", null, new Dictionary<string, object> { ["/control/danger/"] = false });
        Assert.True(EndpointAcl.IsAllowed(grants, "/control/danger/replays/list", wantWrite: false));

        Assert.True(DangerZoneGate.Evaluate(true, true, true, isRoot: true).Allowed);
        Assert.Equal(404, DangerZoneGate.Evaluate(true, false, true, true).Status);
        var noTls = DangerZoneGate.Evaluate(true, true, false, true);
        Assert.Equal(403, noTls.Status);
        Assert.Equal(Localization.CodeDangerZoneTlsRequired, noTls.Code);
    }

    [Theory]
    [InlineData("/control/danger/replays/list", DangerFeature.Replays)]
    [InlineData("/control/danger/replays/abc/frames", DangerFeature.Replays)]
    [InlineData("/control/danger/recordings/mix", DangerFeature.Recordings)]
    [InlineData("/control/danger/files/read", DangerFeature.Files)]
    public void NewDangerSubAreas_AreClassified(string path, DangerFeature expected)
    {
        Assert.Equal(expected, DangerZoneGate.ClassifyPath(path));
        Assert.True(DangerZoneGate.RequiresGate(path));
    }

    [Theory]
    [InlineData("/control/danger/status")]
    [InlineData("/control/whoami")]
    public void ProbeEndpoints_AreAuthOnly_NotGated(string path)
    {
        Assert.True(DangerZoneGate.IsAuthOnlyPath(path));
        Assert.False(DangerZoneGate.RequiresGate(path));
    }

    [Theory]
    [MemberData(nameof(NonRootTemplates))]
    public void AdaptedActions_DeniedByDefault_EvenForAllControlTrue(string template)
    {
        var tmpl = new Dictionary<string, object> { ["*"] = "all_control_true" };
        var grants = EndpointAcl.MergeEffective(template, template == "admin" ? tmpl : null, null);

        Assert.False(EndpointAcl.IsAllowed(grants, "/control/adapted/com.example.shop/give", wantWrite: true));
        Assert.False(EndpointAcl.IsAllowed(grants, "/control/adapted/com.example.shop/give", wantWrite: false));
    }

    [Fact]
    public void AdaptedActions_OverrideCanOpenSinglePlugin_Only()
    {
        var grants = EndpointAcl.MergeEffective("duty", null, new Dictionary<string, object>
        {
            ["/control/adapted/com.example.shop/"] = true,
        });

        Assert.True(EndpointAcl.IsAllowed(grants, "/control/adapted/com.example.shop/give", wantWrite: true));
        Assert.False(EndpointAcl.IsAllowed(grants, "/control/adapted/com.example.other/give", wantWrite: true));
    }

    [Theory]
    [MemberData(nameof(NonRootTemplates))]
    public void FileRootWs_EndpointsDeniedByDefault(string template)
    {
        var grants = EndpointAcl.MergeEffective(template, null, null);
        foreach (var p in new[] { "/control/files/stat", "/control/files/read_chunk", "/control/files/write_chunk" })
        {
            Assert.False(EndpointAcl.IsAllowed(grants, p, wantWrite: false), p);
            Assert.False(EndpointAcl.IsAllowed(grants, p, wantWrite: true), p);
        }
    }

    [Fact]
    public void FileRootWs_ReadChunkAndStatAreReads_WriteChunkIsWrite()
    {
        Assert.False(EndpointAcl.IsWriteOperation("/control/files/stat", "{\"path\":\"a.txt\"}"));
        Assert.False(EndpointAcl.IsWriteOperation("/control/files/read_chunk", "{\"path\":\"a.txt\",\"offset\":0}"));
        Assert.True(EndpointAcl.IsWriteOperation("/control/files/write_chunk", "{\"path\":\"a.txt\"}"));
    }

    [Fact]
    public void FileRootWs_ReadOnlyOverride_AllowsStatAndReadChunk_ButNotWriteChunk()
    {
        var grants = EndpointAcl.MergeEffective("admin", null, new Dictionary<string, object>
        {
            ["/control/files/"] = new Dictionary<string, object> { ["read"] = true, ["write"] = false },
        });

        bool Allowed(string path, string body) =>
            EndpointAcl.IsAllowed(grants, path, EndpointAcl.IsWriteOperation(path, body));

        Assert.True(Allowed("/control/files/stat", "{}"));
        Assert.True(Allowed("/control/files/read_chunk", "{}"));
        Assert.False(Allowed("/control/files/write_chunk", "{}"));
    }
}
