// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System.Collections.Generic;
using SLDataAPI.Auth;
using Xunit;

namespace SLDataAPI.Auth.Tests;

public class FingerprintTests
{
    [Fact]
    public void Fingerprint_IsDeterministic_AndPrefixed()
    {
        string a = EndpointAcl.Fingerprint("sld_live_abc");
        string b = EndpointAcl.Fingerprint("sld_live_abc");
        string c = EndpointAcl.Fingerprint("sld_live_abd");
        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
        Assert.StartsWith("sha256:", a);
        Assert.Equal(7 + 64, a.Length);
    }

    [Fact]
    public void Fingerprint_Empty_IsStable()
    {
        Assert.Equal(EndpointAcl.Fingerprint(""), EndpointAcl.Fingerprint(string.Empty));
    }
}

public class EndpointGrantTests
{
    [Fact]
    public void BoolTrue_PermitsReadAndWrite()
    {
        var g = EndpointGrant.FromBool(true);
        Assert.True(g.Permits(false));
        Assert.True(g.Permits(true));
    }

    [Fact]
    public void ReadWrite_Split()
    {
        var g = EndpointGrant.FromReadWrite(read: true, write: false);
        Assert.True(g.Permits(wantWrite: false));
        Assert.False(g.Permits(wantWrite: true));
    }

    [Fact]
    public void TryParse_Object()
    {
        var raw = new Dictionary<string, object> { ["read"] = true, ["write"] = false };
        Assert.True(EndpointGrant.TryParse(raw, out var g));
        Assert.True(g.Permits(false));
        Assert.False(g.Permits(true));
    }
}

public class AclMatchTests
{
    [Fact]
    public void LongestPrefix_Wins()
    {
        var grants = new Dictionary<string, EndpointGrant>
        {
            ["/control/map/"] = EndpointGrant.FromReadWrite(true, false),
            ["/control/map/facility"] = EndpointGrant.FromBool(false),
        };
        Assert.True(EndpointAcl.IsAllowed(grants, "/control/map/layout", wantWrite: false));
        Assert.False(EndpointAcl.IsAllowed(grants, "/control/map/facility", wantWrite: true));
        Assert.False(EndpointAcl.IsAllowed(grants, "/control/map/facility", wantWrite: false));
    }

    [Fact]
    public void PrefixSlash_MatchesChildren()
    {
        var grants = new Dictionary<string, EndpointGrant>
        {
            ["/control/moderation/"] = EndpointGrant.FromBool(true),
        };
        Assert.True(EndpointAcl.IsAllowed(grants, "/control/moderation/kick", true));
        Assert.False(EndpointAcl.IsAllowed(grants, "/control/admin/teleport", true));
    }

    [Fact]
    public void ExactPath_WithoutSlash()
    {
        var grants = new Dictionary<string, EndpointGrant>
        {
            ["/control/logs"] = EndpointGrant.FromBool(true),
        };
        Assert.True(EndpointAcl.IsAllowed(grants, "/control/logs", false));
        Assert.False(EndpointAcl.IsAllowed(grants, "/control/logs/extra", false));
    }

    [Fact]
    public void Miss_Denies()
    {
        var grants = new Dictionary<string, EndpointGrant>();
        Assert.False(EndpointAcl.IsAllowed(grants, "/control/cassie", true));
    }
}

public class TemplateMergeTests
{
    [Fact]
    public void Duty_Default_AllowsMapRead_DeniesTeleport()
    {
        var g = EndpointAcl.MergeEffective("duty", null, null);
        Assert.True(EndpointAcl.IsAllowed(g, "/control/map/layout", wantWrite: false));
        Assert.False(EndpointAcl.IsAllowed(g, "/control/map/facility", wantWrite: true));
        Assert.False(EndpointAcl.IsAllowed(g, "/control/admin/teleport", wantWrite: true));
        Assert.True(EndpointAcl.IsAllowed(g, "/control/logs", wantWrite: false));
        Assert.True(EndpointAcl.IsAllowed(g, "ws:subscribe_events", wantWrite: false));
        Assert.False(EndpointAcl.IsAllowed(g, "voice:/ws", wantWrite: false));
        Assert.False(EndpointAcl.IsAllowed(g, "/control/audit/list", wantWrite: false));
        Assert.False(EndpointAcl.IsAllowed(g, "/control/audit/list", wantWrite: true));
    }

    [Fact]
    public void Duty_Default_DoesNotGrantAuditList()
    {
        Assert.True(EndpointAcl.DutyDefaults.TryGetValue("/control/audit/list", out var grant));
        Assert.False(grant.Permits(false));
        Assert.False(grant.Permits(true));
    }

    [Fact]
    public void Admin_StillGrantsAuditList_FromCatalog()
    {
        var g = EndpointAcl.MergeEffective("admin", null, null);
        Assert.True(EndpointAcl.IsAllowed(g, "/control/audit/list", wantWrite: false));
    }

    [Fact]
    public void Duty_Override_CanOpenAuditList()
    {
        var ov = new Dictionary<string, object> { ["/control/audit/list"] = true };
        var g = EndpointAcl.MergeEffective("duty", null, ov);
        Assert.True(EndpointAcl.IsAllowed(g, "/control/audit/list", wantWrite: false));
    }

    [Fact]
    public void Admin_OpensCatalog()
    {
        var g = EndpointAcl.MergeEffective("admin", null, null);
        Assert.True(EndpointAcl.IsAllowed(g, "/control/moderation/ban", true));
        Assert.True(EndpointAcl.IsAllowed(g, "/control/admin/teleport", true));
        Assert.True(EndpointAcl.IsAllowed(g, "/control/broadcast", true));
        Assert.True(EndpointAcl.IsAllowed(g, "/control/staffchat", true));
        Assert.True(EndpointAcl.IsAllowed(g, "voice:/ws", false));
    }

    [Fact]
    public void Duty_Default_DeniesBroadcastAndStaffChat()
    {
        var g = EndpointAcl.MergeEffective("duty", null, null);
        Assert.False(EndpointAcl.IsAllowed(g, "/control/broadcast", true));
        Assert.False(EndpointAcl.IsAllowed(g, "/control/broadcast", false));
        Assert.False(EndpointAcl.IsAllowed(g, "/control/staffchat", true));
        Assert.False(EndpointAcl.IsAllowed(g, "/control/staffchat", false));
        Assert.False(EndpointAcl.IsAllowed(g, "/control/cassie", true));
    }

    [Fact]
    public void Catalog_BroadcastAndStaffChat_AdminTrue_DutyFalse()
    {
        Assert.True(EndpointAcl.DefaultCatalog["/control/broadcast"]);
        Assert.True(EndpointAcl.DefaultCatalog["/control/staffchat"]);
        Assert.True(EndpointAcl.DutyDefaults.TryGetValue("/control/broadcast", out var bc));
        Assert.True(EndpointAcl.DutyDefaults.TryGetValue("/control/staffchat", out var sc));
        Assert.False(bc.Permits(true));
        Assert.False(sc.Permits(true));
    }

    [Fact]
    public void Admin_RespectsCatalogFalse()
    {
        var g = EndpointAcl.MergeEffective("admin", null, null);
        Assert.False(EndpointAcl.IsAllowed(g, "/control/console/command", true));
        Assert.False(EndpointAcl.IsAllowed(g, "/control/console/command", false));
        Assert.False(EndpointAcl.IsAllowed(g, "/control/plugins", true));
        Assert.False(EndpointAcl.IsAllowed(g, "/control/files/read", false));
    }

    [Fact]
    public void InventoryAndCandy_AdminTrue_DutyWriteDenied()
    {
        var admin = EndpointAcl.MergeEffective("admin", null, null);
        Assert.True(EndpointAcl.IsAllowed(admin, "/control/player/inventory", true));
        Assert.True(EndpointAcl.IsAllowed(admin, "/control/player/candy", true));
        Assert.True(EndpointAcl.IsAllowed(admin, "/control/dummies", true));

        var duty = EndpointAcl.MergeEffective("duty", null, null);
        Assert.False(EndpointAcl.IsAllowed(duty, "/control/player/inventory", true));
        Assert.False(EndpointAcl.IsAllowed(duty, "/control/player/inventory", false));
        Assert.False(EndpointAcl.IsAllowed(duty, "/control/player/candy", true));
        Assert.False(EndpointAcl.IsAllowed(duty, "/control/dummies", true));
        Assert.False(EndpointAcl.IsAllowed(duty, "/control/dummies", false));
        // 设施状态快照属于 /control/map/ 只读，值班可读
        Assert.True(EndpointAcl.IsAllowed(duty, "/control/map/status", false));
    }

    [Fact]
    public void LegacyCatalog_InventoryPlaceholderFalse_MigratedToTrue()
    {
        var cat = EndpointAcl.DefaultCatalog.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        cat["/control/player/inventory"] = false;   // 旧文件写入的 501 占位值
        cat["/control/console/"] = false;           // 无关条目：保持
        cat["/control/broadcast"] = false;          // 管理员自己改的无关条目：保持

        var migrated = EndpointAcl.MigrateLegacyCatalog(cat, 1);

        Assert.Equal(new[] { "/control/player/inventory" }, migrated);
        Assert.True(cat["/control/player/inventory"]);
        Assert.False(cat["/control/console/"]);
        Assert.False(cat["/control/broadcast"]);

        var admin = EndpointAcl.MergeEffective("admin", null, null, cat);
        Assert.True(EndpointAcl.IsAllowed(admin, "/control/player/inventory", true));
        var duty = EndpointAcl.MergeEffective("duty", null, null, cat);
        Assert.False(EndpointAcl.IsAllowed(duty, "/control/player/inventory", true));
    }

    [Fact]
    public void CurrentCatalogVersion_ExplicitFalse_Respected()
    {
        var cat = new Dictionary<string, bool>(StringComparer.Ordinal) { ["/control/player/inventory"] = false };
        Assert.Empty(EndpointAcl.MigrateLegacyCatalog(cat, EndpointAcl.CurrentCatalogVersion));
        Assert.False(cat["/control/player/inventory"]);
    }

    [Fact]
    public void LegacyCatalog_AlreadyTrueOrMissing_NoChange()
    {
        var cat = new Dictionary<string, bool>(StringComparer.Ordinal) { ["/control/player/inventory"] = true };
        Assert.Empty(EndpointAcl.MigrateLegacyCatalog(cat, 1));
        var empty = new Dictionary<string, bool>(StringComparer.Ordinal);
        Assert.Empty(EndpointAcl.MigrateLegacyCatalog(empty, 1));
        Assert.Empty(empty);
    }

    [Theory]
    [InlineData("/control/player/inventory", "{\"target\":\"2\"}", false)]
    [InlineData("/control/player/inventory", "{\"target\":\"2\",\"action\":\"list\"}", false)]
    [InlineData("/control/player/inventory", "{\"target\":\"2\",\"action\":\"LIST\"}", false)]
    [InlineData("/control/player/inventory", "{\"target\":\"2\",\"action\":\"add\",\"item\":\"Lantern\"}", true)]
    [InlineData("/control/player/inventory", "{\"target\":\"2\",\"action\":\"clear\"}", true)]
    [InlineData("/control/player/candy", "{\"target\":\"2\"}", true)]
    [InlineData("/control/dummies", "{\"action\":\"list\"}", false)]
    [InlineData("/control/dummies", "{\"action\":\"LIST\"}", false)]
    [InlineData("/control/dummies", "{\"action\":\"spawn\",\"nickname\":\"Bot\"}", true)]
    [InlineData("/control/dummies", "{\"action\":\"remove\",\"target\":\"all\"}", true)]
    [InlineData("/control/map/status", "", false)]
    public void NewEndpoints_ReadWriteClassification(string path, string body, bool write)
    {
        Assert.Equal(write, EndpointAcl.IsWriteOperation(path, body));
    }

    [Fact]
    public void Admin_ExplicitTemplateAllControlTrue_RespectsCatalogFalse()
    {
        var tmpl = new Dictionary<string, object> { [""] = EndpointAcl.AllControlTrue };
        var g = EndpointAcl.MergeEffective("admin", tmpl, null);
        Assert.True(EndpointAcl.IsAllowed(g, "/control/moderation/ban", true));
        Assert.False(EndpointAcl.IsAllowed(g, "/control/console/command", true));
    }

    [Fact]
    public void Duty_AllControlTrue_RespectsCatalogFalse()
    {
        var tmpl = new Dictionary<string, object> { ["*"] = EndpointAcl.AllControlTrue };
        var g = EndpointAcl.MergeEffective("duty", tmpl, null);
        Assert.True(EndpointAcl.IsAllowed(g, "/control/moderation/ban", true));
        Assert.False(EndpointAcl.IsAllowed(g, "/control/console/command", true));
    }

    [Fact]
    public void Admin_CatalogFalse_StillGrantableViaOverride()
    {
        var ov = new Dictionary<string, object> { ["/control/console/"] = true };
        var g = EndpointAcl.MergeEffective("admin", null, ov);
        Assert.True(EndpointAcl.IsAllowed(g, "/control/console/command", true));
    }

    [Fact]
    public void Admin_UsesSuppliedCatalogValues()
    {
        var catalog = new Dictionary<string, bool>
        {
            ["/control/round"] = true,
            ["/control/console/"] = true,
            ["/control/cassie"] = false,
        };
        var g = EndpointAcl.MergeEffective("admin", null, null, catalog);
        Assert.True(EndpointAcl.IsAllowed(g, "/control/round", true));
        Assert.True(EndpointAcl.IsAllowed(g, "/control/console/command", true));
        Assert.False(EndpointAcl.IsAllowed(g, "/control/cassie", true));
    }

    [Fact]
    public void Override_CanDenyAdminTeleport()
    {
        var ov = new Dictionary<string, object>
        {
            ["/control/admin/"] = false,
        };
        var g = EndpointAcl.MergeEffective("admin", null, ov);
        Assert.False(EndpointAcl.IsAllowed(g, "/control/admin/teleport", true));
        Assert.True(EndpointAcl.IsAllowed(g, "/control/moderation/kick", true));
    }

    [Fact]
    public void Override_CanOpenVoiceOnDuty()
    {
        var ov = new Dictionary<string, object> { ["voice:/ws"] = true };
        var g = EndpointAcl.MergeEffective("duty", null, ov);
        Assert.True(EndpointAcl.IsAllowed(g, "voice:/ws", false));
    }
}

public class WriteDetectionTests
{
    [Fact]
    public void MapLayout_IsRead()
    {
        Assert.False(EndpointAcl.IsWriteOperation("/control/map/layout", "{}"));
        Assert.True(EndpointAcl.IsWriteOperation("/control/map/facility", "{\"action\":\"doors\"}"));
    }

    [Fact]
    public void AdminState_DependsOnBody()
    {
        Assert.False(EndpointAcl.IsWriteOperation("/control/admin/state", "{\"target\":\"1\"}"));
        Assert.True(EndpointAcl.IsWriteOperation("/control/admin/state", "{\"target\":\"1\",\"godmode\":true}"));
    }

    [Fact]
    public void Reports_ListIsRead()
    {
        Assert.False(EndpointAcl.IsWriteOperation("/control/reports", "{\"action\":\"list\"}"));
        Assert.True(EndpointAcl.IsWriteOperation("/control/reports", "{\"action\":\"handle\",\"id\":\"x\"}"));
    }

    [Fact]
    public void BroadcastAndStaffChat_AreWrites()
    {
        Assert.True(EndpointAcl.IsWriteOperation("/control/broadcast", "{\"message\":\"hi\"}"));
        Assert.True(EndpointAcl.IsWriteOperation("/control/staffchat", "{\"message\":\"hi\"}"));
    }

    [Fact]
    public void ScpSl15ReadOnlyActions_RespectBuildTargetAndPrevent14xBypass()
    {
        // 14.x 构建（scpsl15=false）：全部保守视为写操作，防止 14.x 下 /control/cassie 忽略 action 导致越权播报
        Assert.True(EndpointAcl.IsWriteOperation("/control/cassie", "{\"action\":\"status\",\"message\":\"HI\"}", scpsl15: false));
        Assert.True(EndpointAcl.IsWriteOperation("/control/admin/outline", "{\"action\":\"list\",\"target\":\"1\"}", scpsl15: false));
        Assert.True(EndpointAcl.IsWriteOperation("/control/admin/display", "{\"action\":\"list\"}", scpsl15: false));

        // 15.0 构建（scpsl15=true）：只读子动作识别为读操作，写子动作与缺省/非法体识别为写操作
        Assert.False(EndpointAcl.IsWriteOperation("/control/cassie", "{\"action\":\"status\"}", scpsl15: true));
        Assert.False(EndpointAcl.IsWriteOperation("/control/cassie", "{\"action\":\" STATUS \"}", scpsl15: true));
        Assert.True(EndpointAcl.IsWriteOperation("/control/cassie", "{\"action\":\"send\",\"message\":\"hi\"}", scpsl15: true));
        Assert.True(EndpointAcl.IsWriteOperation("/control/cassie", "{\"action\":\"clear\"}", scpsl15: true));
        Assert.True(EndpointAcl.IsWriteOperation("/control/cassie", "{\"message\":\"hi\"}", scpsl15: true));

        Assert.False(EndpointAcl.IsWriteOperation("/control/admin/outline", "{\"action\":\"list\",\"target\":\"1\"}", scpsl15: true));
        Assert.True(EndpointAcl.IsWriteOperation("/control/admin/outline", "{\"action\":\"add\",\"target\":\"1\"}", scpsl15: true));
        Assert.True(EndpointAcl.IsWriteOperation("/control/admin/outline", "{\"action\":\"remove\",\"target\":\"1\",\"outline_id\":1}", scpsl15: true));
        Assert.True(EndpointAcl.IsWriteOperation("/control/admin/outline", "{\"action\":\"clear\",\"target\":\"1\"}", scpsl15: true));

        Assert.False(EndpointAcl.IsWriteOperation("/control/admin/display", "{\"action\":\"list\"}", scpsl15: true));
        Assert.True(EndpointAcl.IsWriteOperation("/control/admin/display", "{\"action\":\"show\",\"key\":\"k\",\"text\":\"hi\"}", scpsl15: true));
        Assert.True(EndpointAcl.IsWriteOperation("/control/admin/display", "{\"action\":\"update\",\"key\":\"k\",\"text\":\"hi\"}", scpsl15: true));
        Assert.True(EndpointAcl.IsWriteOperation("/control/admin/display", "{\"action\":\"visibility\",\"key\":\"k\",\"visible\":false}", scpsl15: true));
        Assert.True(EndpointAcl.IsWriteOperation("/control/admin/display", "{\"action\":\"remove\",\"key\":\"k\"}", scpsl15: true));
        Assert.True(EndpointAcl.IsWriteOperation("/control/admin/display", "{\"action\":\"clear\"}", scpsl15: true));
        Assert.True(EndpointAcl.IsWriteOperation("/control/admin/display", "not-json", scpsl15: true));
    }

    [Fact]
    public void WriteDetection_IgnoresNestedOrEscapedSpoofedActionFields()
    {
        // 嵌套对象内伪造 "action":"list" 不得绕过顶层写动作
        Assert.True(EndpointAcl.IsWriteOperation(
            "/control/admin/display",
            "{\"extra\":{\"action\":\"list\"},\"action\":\"show\",\"key\":\"k\",\"text\":\"hi\"}",
            scpsl15: true));

        // 字符串值内含转义引号的伪造 "action":"list" 不得绕过顶层写动作
        Assert.True(EndpointAcl.IsWriteOperation(
            "/control/admin/display",
            "{\"text\":\"{\\\"action\\\":\\\"list\\\"}\",\"action\":\"show\",\"key\":\"k\"}",
            scpsl15: true));

        // 重复顶层键以最后出现为准（对齐 Newtonsoft.Json）
        Assert.True(EndpointAcl.IsWriteOperation(
            "/control/admin/display",
            "{\"action\":\"list\",\"action\":\"clear\"}",
            scpsl15: true));

        // 嵌套字段内的 godmode 不应误判顶层 /control/admin/state 为写操作；顶层 godmode:null 也不应误判
        Assert.False(EndpointAcl.IsWriteOperation("/control/admin/state", "{\"target\":\"1\",\"meta\":{\"godmode\":true}}"));
        Assert.False(EndpointAcl.IsWriteOperation("/control/admin/state", "{\"target\":\"1\",\"godmode\":null}"));
        Assert.True(EndpointAcl.IsWriteOperation("/control/admin/state", "{\"target\":\"1\",\"intercom\":true}"));
    }

    [Fact]
    public void AdminAndDutyAcl_CoversDisplayAndOutlineWithReadOnlyOverride()
    {
        var admin = EndpointAcl.MergeEffective("admin", null, null);
        Assert.True(EndpointAcl.IsAllowed(admin, "/control/admin/display", wantWrite: true));
        Assert.True(EndpointAcl.IsAllowed(admin, "/control/admin/outline", wantWrite: true));

        var duty = EndpointAcl.MergeEffective("duty", null, null);
        Assert.False(EndpointAcl.IsAllowed(duty, "/control/admin/display", wantWrite: false));
        Assert.False(EndpointAcl.IsAllowed(duty, "/control/admin/outline", wantWrite: false));

        var dutyReadOnlyDisplay = EndpointAcl.MergeEffective("duty", null, new Dictionary<string, object>
        {
            ["/control/admin/display"] = new Dictionary<string, object> { ["read"] = true, ["write"] = false },
            ["/control/admin/outline"] = new Dictionary<string, object> { ["read"] = true, ["write"] = false },
        });
        Assert.True(EndpointAcl.IsAllowed(dutyReadOnlyDisplay, "/control/admin/display",
            EndpointAcl.IsWriteOperation("/control/admin/display", "{\"action\":\"list\"}", scpsl15: true)));
        Assert.False(EndpointAcl.IsAllowed(dutyReadOnlyDisplay, "/control/admin/display",
            EndpointAcl.IsWriteOperation("/control/admin/display", "{\"action\":\"show\",\"key\":\"a\",\"text\":\"x\"}", scpsl15: true)));
        Assert.True(EndpointAcl.IsAllowed(dutyReadOnlyDisplay, "/control/admin/outline",
            EndpointAcl.IsWriteOperation("/control/admin/outline", "{\"action\":\"list\",\"target\":\"1\"}", scpsl15: true)));
        Assert.False(EndpointAcl.IsAllowed(dutyReadOnlyDisplay, "/control/admin/outline",
            EndpointAcl.IsWriteOperation("/control/admin/outline", "{\"action\":\"add\",\"target\":\"1\"}", scpsl15: true)));
    }

    [Fact]
    public void WriteDetection_FailsClosedOnTrailingGarbageAndInvalidPrimitives()
    {
        // 尾随杂字符或拼接第二个 JSON 对象必须 fail-closed 视为写操作
        Assert.True(EndpointAcl.IsWriteOperation(
            "/control/admin/display",
            "{\"action\":\"list\"}{\"action\":\"clear\"}",
            scpsl15: true));
        Assert.True(EndpointAcl.IsWriteOperation(
            "/control/admin/display",
            "{\"action\":\"list\"} trailing",
            scpsl15: true));
        Assert.True(EndpointAcl.IsWriteOperation(
            "/control/admin/state",
            "{\"target\":\"1\"} garbage"));

        // 未加引号的非法标识符不得被当成 action 字符串放行
        Assert.True(EndpointAcl.IsWriteOperation(
            "/control/admin/display",
            "{\"action\":list}",
            scpsl15: true));
        Assert.True(EndpointAcl.IsWriteOperation(
            "/control/cassie",
            "{\"action\":status}",
            scpsl15: true));
        Assert.True(EndpointAcl.IsWriteOperation(
            "/control/admin/display",
            "{\"action\":true}",
            scpsl15: true));
        Assert.True(EndpointAcl.IsWriteOperation(
            "/control/admin/display",
            "{\"action\":123}",
            scpsl15: true));

        // 合法数字/布尔原语在 /control/admin/state 下仍精确判定，非法原语 fail-closed
        Assert.True(EndpointAcl.IsWriteOperation("/control/admin/state", "{\"target\":\"1\",\"health\":75.5}"));
        Assert.True(EndpointAcl.IsWriteOperation("/control/admin/state", "{\"target\":\"1\",\"godmode\":false}"));
        Assert.False(EndpointAcl.IsWriteOperation("/control/admin/state", "{\"target\":\"1\",\"health\":null}  \r\n"));
        Assert.True(EndpointAcl.IsWriteOperation("/control/admin/state", "{\"target\":\"1\",\"other\":invalid_token}"));

        // 合法尾部空白允许通过只读判定；/control/map/facility 的 intercom 动作恒为写操作
        Assert.False(EndpointAcl.IsWriteOperation("/control/admin/display", " { \"action\" : \"list\" } \n", scpsl15: true));
        Assert.True(EndpointAcl.IsWriteOperation("/control/map/facility", "{\"action\":\"intercom\",\"display_text\":\"hi\"}", scpsl15: true));
        Assert.True(EndpointAcl.IsWriteOperation("/control/map/facility", "{\"action\":\"intercom\",\"reset\":true}", scpsl15: false));
    }
}
