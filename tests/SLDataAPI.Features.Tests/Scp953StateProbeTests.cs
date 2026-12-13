// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SLDataAPI.Data;
using SLDataAPI.Replay;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public sealed class Scp953StateProbeTests
{
    private sealed class FakeOtherRole
    {
        public bool TargetDisguised => true;
    }

    private class FakeDisguiseBase
    {
        public virtual string DisplayName => "";
        public virtual bool InventoryEnabled => false;
    }

    private class FakeRoleDisguise : FakeDisguiseBase
    {
        public string TargetRole { get; set; } = "Scientist";
        public override string DisplayName => "Scientist";
        public override bool InventoryEnabled => true;
    }

    private sealed class Scp953RevealForm : FakeRoleDisguise
    {
        public new string TargetRole => "Scp953";
        public override string DisplayName => "SCP-953";
        public override bool InventoryEnabled => false;
    }

    private sealed class FakeDisguiseProcess
    {
        public FakeDisguiseBase? Target { get; set; }
        public bool InProgress { get; set; }
        public float Progress { get; set; }
    }

    private sealed class Scp953DisguiseController
    {
        public FakeDisguiseBase? CurrentDisguise { get; set; }
        public bool HasStolenNickname { get; set; }
        public bool HasStolenUnitId { get; set; }
        public byte StolenUnitId { get; set; }
        public string CurrentNickname { get; set; } = "";
    }

    private sealed class FakeEssenceStat
    {
        public float CurValue { get; set; }
        public float MaxValue { get; set; } = 100f;
    }

    private sealed class Scp953EssenceController
    {
        public FakeEssenceStat? Essence { get; set; }
        public bool IsEssenceRegenerationAllowed { get; set; }
        public bool IsLastScpStanding { get; set; }
        public float DrainCooldown { get; set; }
    }

    private sealed class FakeSmoothBoolean
    {
        public bool TargetState { get; set; }
        public bool FullyTrue { get; set; }
    }

    private sealed class FakeAbilityCooldown
    {
        public float Remaining { get; set; }
    }

    private sealed class Scp953FoxHuntAbility
    {
        public FakeSmoothBoolean IsHunting { get; } = new();
        public FakeAbilityCooldown Cooldown { get; } = new();
    }

    private sealed class Scp953BewitchAbility
    {
        public bool CanActivate { get; set; }
        public FakeAbilityCooldown Cooldown { get; } = new();
    }

    private sealed class Scp953PounceAbility
    {
        public string State { get; set; } = "None";
    }

    private struct FakeFootprint
    {
        public bool IsSet;
        public int PlayerId;
        public string Role;
        public string Nickname;
        public string DisplayName;
    }

    private sealed class Scp953GrappleHandler
    {
        private string _grappleDecision = "NotDecidedYet";
        private FakeFootprint _grappledPlayerFootprint;

        public void SetGrapple(string decision, FakeFootprint fp)
        {
            _grappleDecision = decision;
            _grappledPlayerFootprint = fp;
        }
    }

    private sealed class FakeSubroutineModule
    {
        public object[] AllSubroutines { get; set; } = Array.Empty<object>();
    }

    private sealed class Scp953Role
    {
        public bool TargetDisguised { get; set; }
        public bool FullyDisguised { get; set; }
        public bool FullyRevealed { get; set; }
        public bool FlashbangImmunity { get; set; }
        public FakeDisguiseProcess? CurDisguiseProcess { get; set; }
        public FakeDisguiseBase? TargetDisguiseSafe { get; set; }
        public FakeSubroutineModule SubroutineModule { get; } = new();
    }

    [Fact]
    public void TryRead_NullOrNonScp953Role_ReturnsNull()
    {
        Assert.False(Scp953StateProbe.IsScp953Role(null));
        Assert.False(Scp953StateProbe.IsScp953Role(new FakeOtherRole()));
        Assert.Null(Scp953StateProbe.TryRead(null));
        Assert.Null(Scp953StateProbe.TryRead(new FakeOtherRole()));
        Assert.Null(Scp953StateProbe.TryReadDisguiseRole(new FakeOtherRole()));
    }

    [Fact]
    public void TryRead_DisguisedWithStolenIdentityAndEssence_ExtractsAllFields()
    {
        var disguise = new FakeRoleDisguise { TargetRole = "NtfSergeant" };
        var dc = new Scp953DisguiseController
        {
            CurrentDisguise = disguise,
            HasStolenNickname = true,
            CurrentNickname = "Alice\r\n",
            HasStolenUnitId = true,
            StolenUnitId = 4,
        };
        var ec = new Scp953EssenceController
        {
            Essence = new FakeEssenceStat { CurValue = 73.46f, MaxValue = 100f },
            IsEssenceRegenerationAllowed = true,
            IsLastScpStanding = false,
            DrainCooldown = 4.24f,
        };
        var fh = new Scp953FoxHuntAbility();
        fh.Cooldown.Remaining = 0f;
        var bw = new Scp953BewitchAbility { CanActivate = true };
        bw.Cooldown.Remaining = 0f;
        var pounce = new Scp953PounceAbility { State = "None" };

        var role = new Scp953Role
        {
            TargetDisguised = true,
            FullyDisguised = true,
            FullyRevealed = false,
            FlashbangImmunity = false,
            CurDisguiseProcess = new FakeDisguiseProcess
            {
                Target = disguise,
                InProgress = false,
                Progress = 1f,
            },
            TargetDisguiseSafe = disguise,
        };
        role.SubroutineModule.AllSubroutines = new object[] { dc, ec, fh, bw, pounce };

        Scp953StateSnapshot? snap = Scp953StateProbe.TryRead(role);
        Assert.NotNull(snap);
        Assert.True(snap!.is_disguised);
        Assert.True(snap.fully_disguised);
        Assert.False(snap.fully_revealed);
        Assert.False(snap.transitioning);
        Assert.Equal(1.0, snap.disguise_progress);
        Assert.Equal("NtfSergeant", snap.disguise_role);
        Assert.Equal("Scientist", snap.disguise_name);
        Assert.True(snap.inventory_enabled);
        Assert.True(snap.has_stolen_nickname);
        Assert.Equal("Alice", snap.stolen_nickname);
        Assert.Equal(4, snap.stolen_unit_id);
        Assert.Equal(73.5, snap.essence);
        Assert.Equal(100.0, snap.max_essence);
        Assert.True(snap.essence_regen_allowed);
        Assert.False(snap.is_last_scp_standing);
        Assert.Equal(4.2, snap.drain_cooldown);
        Assert.False(snap.is_hunting);
        Assert.True(snap.bewitch_can_activate);
        Assert.Equal("None", snap.pounce_state);
        Assert.Null(snap.grapple_decision);
        Assert.Null(snap.grappled_target_nickname);

        Assert.Equal("NtfSergeant", Scp953StateProbe.TryReadDisguiseRole(role));

        Scp953Summary summary = snap.ToSummary();
        Assert.True(summary.is_disguised);
        Assert.Equal("NtfSergeant", summary.disguise_role);
        Assert.Equal(73.5, summary.essence);
        Assert.Equal(100.0, summary.max_essence);
        Assert.False(summary.is_hunting);
        Assert.Equal("None", summary.pounce_state);
    }

    [Fact]
    public void TryRead_RevealedFoxHuntAndLandGrapple_ExtractsGrappleTargetAndOmitsDisguiseRole()
    {
        var revealForm = new Scp953RevealForm();
        var dc = new Scp953DisguiseController
        {
            CurrentDisguise = revealForm,
            HasStolenNickname = false,
            HasStolenUnitId = false,
        };
        var ec = new Scp953EssenceController
        {
            Essence = new FakeEssenceStat { CurValue = 55.0f, MaxValue = 100f },
            IsEssenceRegenerationAllowed = false,
            IsLastScpStanding = true,
            DrainCooldown = 0f,
        };
        var fh = new Scp953FoxHuntAbility();
        fh.IsHunting.TargetState = true;
        fh.IsHunting.FullyTrue = true;
        fh.Cooldown.Remaining = 6.5f;
        var bw = new Scp953BewitchAbility { CanActivate = false };
        bw.Cooldown.Remaining = 12.3f;
        var pounce = new Scp953PounceAbility { State = "LandGrapple" };
        var grapple = new Scp953GrappleHandler();
        grapple.SetGrapple("Disguise", new FakeFootprint
        {
            IsSet = true,
            PlayerId = 17,
            Role = "FacilityGuard",
            Nickname = "BobRaw",
            DisplayName = "BobDisplay",
        });

        var role = new Scp953Role
        {
            TargetDisguised = false,
            FullyDisguised = false,
            FullyRevealed = true,
            FlashbangImmunity = true,
            CurDisguiseProcess = new FakeDisguiseProcess
            {
                Target = revealForm,
                InProgress = false,
                Progress = 1f,
            },
            TargetDisguiseSafe = revealForm,
        };
        role.SubroutineModule.AllSubroutines = new object[] { dc, ec, fh, bw, pounce, grapple };

        Scp953StateSnapshot? snap = Scp953StateProbe.TryRead(role);
        Assert.NotNull(snap);
        Assert.False(snap!.is_disguised);
        Assert.True(snap.fully_revealed);
        Assert.True(snap.flashbang_immunity);
        Assert.Null(snap.disguise_role);
        Assert.Null(snap.disguise_name);
        Assert.Null(snap.stolen_nickname);
        Assert.Null(snap.stolen_unit_id);
        Assert.True(snap.is_last_scp_standing);
        Assert.True(snap.is_hunting);
        Assert.True(snap.fox_hunt_fully_active);
        Assert.Equal(6.5, snap.fox_hunt_cooldown);
        Assert.False(snap.bewitch_can_activate);
        Assert.Equal(12.3, snap.bewitch_cooldown);
        Assert.Equal("LandGrapple", snap.pounce_state);
        Assert.Equal("Disguise", snap.grapple_decision);
        Assert.Equal("BobDisplay", snap.grappled_target_nickname);
        Assert.Equal("FacilityGuard", snap.grappled_target_role);
        Assert.Equal(17, snap.grappled_target_player_id);
        Assert.Null(Scp953StateProbe.TryReadDisguiseRole(role));

        // 序列化校验：null 项自动省略
        JObject json = JObject.Parse(JsonConvert.SerializeObject(snap));
        Assert.Null(json["disguise_role"]);
        Assert.Null(json["stolen_nickname"]);
        Assert.Equal("LandGrapple", json["pounce_state"]?.Value<string>());
        Assert.Equal("BobDisplay", json["grappled_target_nickname"]?.Value<string>());
    }

    [Fact]
    public void ReplayFrameBuilder_Scp953DisguiseRole_EmitsOnKeyframeAndTriggersKeyframeOnChange()
    {
        var builder = new ReplayFrameBuilder(ReplayRoomLookup.Empty);

        // 1. 初始伪装为 Scientist：首帧关键帧带 disguise_role
        var tick0 = builder.ProcessTick(0, new[]
        {
            new ReplayPlayerSample(7, "u7@steam", "Fox", "Scp953", "SCPs", "HeavyContainment", "HczArmory", 1.0, 2.0, 90, true, disguiseRole: "Scientist"),
        });
        Assert.Single(tick0);
        var f0 = JObject.Parse(tick0[0]);
        Assert.True(f0["kf"]!.Value<bool>());
        Assert.Equal("Scientist", f0["disguise_role"]!.Value<string>());
        Assert.Null(f0["vehicle"]);

        // 2. 轻微移动但不换伪装：增量帧不重复写 disguise_role
        var tick1 = builder.ProcessTick(200, new[]
        {
            new ReplayPlayerSample(7, "u7@steam", "Fox", "Scp953", "SCPs", "HeavyContainment", "HczArmory", 2.0, 2.0, 90, true, disguiseRole: "Scientist"),
        });
        Assert.Single(tick1);
        var f1 = JObject.Parse(tick1[0]);
        Assert.Null(f1["kf"]);
        Assert.Null(f1["disguise_role"]);

        // 3. 显形（disguiseRole 变为 null）：立即触发单人关键帧且省略 disguise_role
        var tick2 = builder.ProcessTick(400, new[]
        {
            new ReplayPlayerSample(7, "u7@steam", "Fox", "Scp953", "SCPs", "HeavyContainment", "HczArmory", 2.0, 2.0, 90, true, disguiseRole: null),
        });
        Assert.Single(tick2);
        var f2 = JObject.Parse(tick2[0]);
        Assert.True(f2["kf"]!.Value<bool>());
        Assert.Null(f2["disguise_role"]);
    }

    [Fact]
    public void TryRead_MinimalRoleWithEmptySubroutinesAndTransitionTargetFallback()
    {
        // 非 SCP-953 或 null 拒绝
        Assert.False(Scp953StateProbe.IsScp953Role(null));
        Assert.False(Scp953StateProbe.IsScp953Role(new FakeOtherRole()));
        Assert.Null(Scp953StateProbe.TryRead(null));
        Assert.Null(Scp953StateProbe.TryRead(new FakeOtherRole()));
        Assert.Null(Scp953StateProbe.TryReadDisguiseRole(null));

        // 缺少 DisguiseController 子例程但在伪装过渡中：仍可从 CurDisguiseProcess.Target / TargetDisguiseSafe 推导伪装角色
        var classDForm = new FakeRoleDisguise { TargetRole = "ClassD" };
        var bareRole = new Scp953Role
        {
            TargetDisguised = true,
            FullyDisguised = false,
            FullyRevealed = false,
            CurDisguiseProcess = new FakeDisguiseProcess
            {
                Target = classDForm,
                InProgress = true,
                Progress = 0.5f,
            },
            TargetDisguiseSafe = classDForm,
        };
        bareRole.SubroutineModule.AllSubroutines = Array.Empty<object>();

        Scp953StateSnapshot? snap = Scp953StateProbe.TryRead(bareRole);
        Assert.NotNull(snap);
        Assert.True(snap!.is_disguised);
        Assert.True(snap.transitioning);
        Assert.Equal(0.5, snap.disguise_progress);
        Assert.Equal("ClassD", snap.disguise_role);
        Assert.Equal("ClassD", Scp953StateProbe.TryReadDisguiseRole(bareRole));
        Assert.Equal(0.0, snap.essence);
        Assert.Equal(0.0, snap.max_essence);
        Assert.Null(snap.grapple_decision);
        Assert.Null(snap.grappled_target_nickname);
    }

    [Fact]
    public void TryRead_InitialSpawnNullDisguiseProcessTarget_NormalizesFalseDisguisedFlagToRevealed()
    {
        // 复现 15.0 Scp953Role.TargetDisguised = !(CurDisguiseProcess.Target is Scp953RevealForm) 的生成首帧边界：
        // CurDisguiseProcess 为默认结构体（Target == null），TargetDisguised/FullyDisguised 误返 true，
        // 而 TargetDisguiseSafe 安全回退到 Scp953RevealForm。
        var revealForm = new Scp953RevealForm();
        var roleWithRevealFallback = new Scp953Role
        {
            TargetDisguised = true,
            FullyDisguised = true,
            FullyRevealed = false,
            CurDisguiseProcess = new FakeDisguiseProcess
            {
                Target = null,
                InProgress = false,
                Progress = 1f,
            },
            TargetDisguiseSafe = revealForm,
        };

        Scp953StateSnapshot? snap = Scp953StateProbe.TryRead(roleWithRevealFallback);
        Assert.NotNull(snap);
        Assert.False(snap!.is_disguised);
        Assert.False(snap.fully_disguised);
        Assert.True(snap.fully_revealed);
        Assert.Null(snap.disguise_role);
        Assert.Null(snap.disguise_name);
        Assert.Null(Scp953StateProbe.TryReadDisguiseRole(roleWithRevealFallback));

        // 即使 TargetDisguiseSafe 也为 null（对象池刚重置尚未初始化），同样不得输出无目标的假伪装状态
        var roleWithNullDisguise = new Scp953Role
        {
            TargetDisguised = true,
            FullyDisguised = true,
            FullyRevealed = false,
            CurDisguiseProcess = new FakeDisguiseProcess { Target = null, InProgress = false, Progress = 1f },
            TargetDisguiseSafe = null,
        };
        Scp953StateSnapshot? snap2 = Scp953StateProbe.TryRead(roleWithNullDisguise);
        Assert.NotNull(snap2);
        Assert.False(snap2!.is_disguised);
        Assert.False(snap2.fully_disguised);
        Assert.True(snap2.fully_revealed);
        Assert.Null(snap2.disguise_role);
    }
}
