// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System.Collections.Generic;
using SLDataAPI.Auth;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Auth.Tests;

public class RootKeyPolicyTests
{
    [Fact]
    public void CreateRoot_AllowedOnce_SecondCreateRefusedWithRootKeyExists()
    {
        var empty = new List<RootKeyRecordInfo>
        {
            new RootKeyRecordInfo("ops", "admin", "sha256:111"),
            new RootKeyRecordInfo("watch", "duty", "sha256:222"),
        };

        Assert.True(RootKeyPolicy.ValidateCreateRoot(empty, out string code1, out string err1));
        Assert.Empty(code1);
        Assert.Empty(err1);

        var withRoot = new List<RootKeyRecordInfo>(empty)
        {
            new RootKeyRecordInfo("root", "root", "sha256:333"),
        };

        Assert.False(RootKeyPolicy.ValidateCreateRoot(withRoot, out string code2, out string err2));
        Assert.Equal("root_key_exists", code2);
        Assert.NotEmpty(err2);

        // 即使手工改了 id 但模板仍是 root，二次 create-root 依然拒绝
        var withRenamedRoot = new List<RootKeyRecordInfo>
        {
            new RootKeyRecordInfo("custom-id", "root", "sha256:444"),
        };
        Assert.False(RootKeyPolicy.ValidateCreateRoot(withRenamedRoot, out string code3, out _));
        Assert.Equal("root_key_exists", code3);
    }

    [Fact]
    public void RevokeAndModify_RefusedForRootWithRootKeyLocked()
    {
        Assert.False(RootKeyPolicy.ValidateRevoke("root", "root", out string c1, out _));
        Assert.Equal("root_key_locked", c1);

        Assert.False(RootKeyPolicy.ValidateRevoke("ROOT", "admin", out string c2, out _));
        Assert.Equal("root_key_locked", c2);

        Assert.False(RootKeyPolicy.ValidateRevoke("custom-root", "root", out string c3, out _));
        Assert.Equal("root_key_locked", c3);

        Assert.False(RootKeyPolicy.ValidateModify("root", "root", out string c4, out _));
        Assert.Equal("root_key_locked", c4);

        Assert.True(RootKeyPolicy.ValidateRevoke("ops", "admin", out string c5, out _));
        Assert.Empty(c5);
    }

    [Fact]
    public void NormalCreate_RefusesTemplateRootAndReservedRootId()
    {
        Assert.False(RootKeyPolicy.ValidateNormalCreate("my-key", "root", out string c1, out _));
        Assert.Equal("root_key_locked", c1);

        Assert.False(RootKeyPolicy.ValidateNormalCreate("my-key", "ROOT", out string c2, out _));
        Assert.Equal("root_key_locked", c2);

        Assert.False(RootKeyPolicy.ValidateNormalCreate("root", "admin", out string c3, out _));
        Assert.Equal("root_key_locked", c3);

        Assert.False(RootKeyPolicy.ValidateNormalCreate("root", "duty", out string c4, out _));
        Assert.Equal("root_key_locked", c4);

        Assert.True(RootKeyPolicy.ValidateNormalCreate("ops-1", "admin", out string c5, out _));
        Assert.Empty(c5);
        Assert.True(RootKeyPolicy.ValidateNormalCreate("duty-1", "duty", out string c6, out _));
        Assert.Empty(c6);
    }

    [Fact]
    public void TemplateRedefinition_RefusesRoot()
    {
        Assert.False(RootKeyPolicy.CanRedefineTemplate("root"));
        Assert.False(RootKeyPolicy.CanRedefineTemplate("ROOT"));
        Assert.False(RootKeyPolicy.CanRedefineTemplate(" root "));
        Assert.True(RootKeyPolicy.CanRedefineTemplate("admin"));
        Assert.True(RootKeyPolicy.CanRedefineTemplate("duty"));
    }

    [Fact]
    public void RootAcl_PassesAllPaths_AndIgnoresOverridesAndTemplates()
    {
        var hostileTemplate = new Dictionary<string, object>
        {
            ["/control/console/"] = false,
            ["/control/files/"] = false,
            ["/control/audit/list"] = false,
        };
        var hostileOverride = new Dictionary<string, object>
        {
            ["/control/console/command"] = false,
            ["/control/plugins"] = false,
            ["/control/adapted/"] = false,
            ["/control/files/write"] = false,
            ["/control/moderation/"] = false,
            ["voice:/ws"] = false,
        };
        var emptyCatalog = new Dictionary<string, bool>();

        var grants = EndpointAcl.MergeEffective("root", hostileTemplate, hostileOverride, emptyCatalog);

        string[] paths =
        {
            "/control/console/command",
            "/control/plugins",
            "/control/plugins/slplayer",
            "/control/files/list",
            "/control/files/read",
            "/control/files/write",
            "/control/files/write_chunk",
            "/control/adapted/sample/run",
            "/control/audit/list",
            "/control/logs",
            "/control/logs/status",
            "/control/moderation/ban",
            "/control/broadcast",
            "voice:/ws",
            "voice:/status",
            "ws:subscribe_events",
        };

        foreach (string path in paths)
        {
            Assert.True(EndpointAcl.IsAllowed(grants, path, wantWrite: false), $"read failed: {path}");
            Assert.True(EndpointAcl.IsAllowed(grants, path, wantWrite: true), $"write failed: {path}");
        }
    }

    [Fact]
    public void DuplicateRootRecordsOnLoad_FailClosed_NoneOfRootsAuthenticate()
    {
        var records = new List<RootKeyRecordInfo>
        {
            new RootKeyRecordInfo("ops", "admin", "sha256:aaa"),
            new RootKeyRecordInfo("root", "root", "sha256:bbb"),
            new RootKeyRecordInfo("root2", "root", "sha256:ccc"),
            new RootKeyRecordInfo("watch", "duty", "sha256:ddd"),
        };

        var eval = RootKeyPolicy.EvaluateLoadedRecords(records);

        Assert.True(eval.RootIntegrityFailed);
        Assert.Equal(2, eval.RootRecordCount);
        Assert.Contains("apikey.config", eval.ErrorMessage);
        Assert.DoesNotContain("factory-reset", eval.ErrorMessage);

        // 两条 root 记录全部 fail-closed
        Assert.False(eval.IsAuthenticableIndex(1));
        Assert.False(eval.IsAuthenticableIndex(2));

        // 普通 admin / duty Key 仍正常鉴权
        Assert.True(eval.IsAuthenticableIndex(0));
        Assert.True(eval.IsAuthenticableIndex(3));
    }

    [Fact]
    public void SingleRootRecordOnLoad_AuthenticatesNormally()
    {
        var records = new List<RootKeyRecordInfo>
        {
            new RootKeyRecordInfo("ops", "admin", "sha256:aaa"),
            new RootKeyRecordInfo("root", "root", "sha256:bbb"),
        };

        var eval = RootKeyPolicy.EvaluateLoadedRecords(records);

        Assert.False(eval.RootIntegrityFailed);
        Assert.Equal(1, eval.RootRecordCount);
        Assert.True(eval.IsAuthenticableIndex(0));
        Assert.True(eval.IsAuthenticableIndex(1));
    }

    [Fact]
    public void TamperedRootIdWithNonRootTemplate_FailsClosed()
    {
        var records = new List<RootKeyRecordInfo>
        {
            new RootKeyRecordInfo("root", "admin", "sha256:aaa"),
        };

        var eval = RootKeyPolicy.EvaluateLoadedRecords(records);
        Assert.True(eval.RootIntegrityFailed);
        Assert.False(eval.IsAuthenticableIndex(0));
    }

    [Fact]
    public void FormatFingerprintPrefix_ShowsPrefixOnly()
    {
        string full = EndpointAcl.Fingerprint("sld_root_unit_test_dummy_value");
        string prefix = RootKeyPolicy.FormatFingerprintPrefix(full);

        Assert.StartsWith("sha256:", prefix);
        Assert.EndsWith("...", prefix);
        Assert.True(prefix.Length < full.Length);
        Assert.DoesNotContain(full, prefix);
    }
}
