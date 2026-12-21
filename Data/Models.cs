// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SLDataAPI.Data;

/// <summary>SCP-953 精简状态摘要（挂在 <c>/get_sl_data</c> 的 <c>PlayerInfo.scp953</c>，非 SCP-953 与 14.x 一律省略）。</summary>
public sealed class Scp953Summary
{
    public bool is_disguised { get; set; }

    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public string? disguise_role { get; set; }

    public double essence { get; set; }
    public double max_essence { get; set; }
    public bool is_hunting { get; set; }
    public string pounce_state { get; set; } = "None";
}

/// <summary>混沌装甲车精简摘要（挂在 <c>/get_sl_data</c> 的 <c>PlayerInfo.vehicle</c>，非载具角色与 14.x 一律省略）。</summary>
public sealed class ChaosCarSummary
{
    public string type { get; set; } = "DrivableChaosCar";
    public string seat_mode { get; set; } = "driver_only";
    public bool has_health { get; set; }
    public double yaw { get; set; }
    public bool is_braking { get; set; }
    public bool free_flight { get; set; }
    public double scale { get; set; } = 1.0;
}

public class PlayerInfo
{
    public string nickname { get; set; } = "";
    public string steam_id { get; set; } = "";
    public string role { get; set; } = "";
    public string team { get; set; } = "";

    /// <summary>世界坐标（地图追踪用，只取平面 x/z + 高度 y）。</summary>
    public float x { get; set; }
    public float y { get; set; }
    public float z { get; set; }

    /// <summary>角色稳定代码：RoleTypeId 枚举成员名（不随 language 变化）。</summary>
    public string role_code { get; set; } = "";

    /// <summary>阵营稳定代码：Team 枚举成员名（不随 language 变化）。</summary>
    public string team_code { get; set; } = "";

    /// <summary>SCP:SL 15.0 座机电话通话状态（仅在运行时存在 LandlineCallManager 时输出；14.x 或不可用时为 null 并省略）。</summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public bool? on_landline { get; set; }

    /// <summary>SCP:SL 15.0 SCP-953 伪装与精粹精简状态（仅当前角色为 SCP-953 时输出；其他角色与 14.x 为 null 并省略）。</summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public Scp953Summary? scp953 { get; set; }

    /// <summary>SCP:SL 15.0 混沌装甲车载具精简状态（仅当前角色为 DrivableChaosCar 时输出；其他角色与 14.x 为 null 并省略）。</summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public ChaosCarSummary? vehicle { get; set; }
}

public class ServerData
{
    public bool success { get; set; } = true;
    public string server_name { get; set; } = "";
    public bool online { get; set; }
    public int players_count { get; set; }
    public int max_players { get; set; }
    public bool round_started { get; set; }
    public int round_duration { get; set; }
    public string current_phase { get; set; } = "";
    public string nuke_status { get; set; } = "";
    public int nuke_countdown { get; set; }

    /// <summary>语音转发端口（VoiceEnabled=true 时非 0；前端据此建立 WebSocket）。</summary>
    public int voice_port { get; set; }

    /// <summary>游戏版本串（如 "14.2.8"）。</summary>
    public string game_version { get; set; } = "";

    /// <summary>当前生效的节日：None / Christmas / Halloween / AprilFools（GameCore.Version.ActiveHoliday）。</summary>
    public string active_holiday { get; set; } = "None";
    public int d_count { get; set; }
    public int foundation_count { get; set; }
    public int scp_count { get; set; }
    public int spectator_count { get; set; }
    public int ping { get; set; }
    public List<PlayerInfo> players { get; set; } = new();

    // ★ 新增：DNT_OF 系列插件（SLPlayer / OmegaWarhead）运行时信息。
    // 两个子字段均可能为 null（对应插件未加载时），由 DntofDetector 每个刷新周期采集一次。
    public DntofInfo dntof_plugins { get; set; } = new();

    /// <summary>
    /// All in-process adapted plugins registered via PluginEndpointRegistry
    /// (including DNT_OF wrappers and third-party plugins). No allowlist.
    /// </summary>
    public List<AdaptedPluginInfo> adapted_plugins { get; set; } = new();

    /// <summary>回合阶段稳定代码：waiting / in_progress / ended（不随 language 变化）。</summary>
    public string phase_code { get; set; } = "";

    /// <summary>核弹状态稳定代码：inactive / armed / detonating / detonated（不随 language 变化）。</summary>
    public string warhead_code { get; set; } = "";

    /// <summary>当前输出语言：zh-CN / en。</summary>
    public string lang { get; set; } = "zh-CN";

    /// <summary>本局枪械命中部位精简汇总（只读统计锁快照，不阻塞游戏主线程）。</summary>
    public JObject? hitbox_summary { get; set; }

    /// <summary>浅拷贝快照（players 列表只读共享，序列化不修改）。</summary>
    internal ServerData ShallowCopy() => (ServerData)MemberwiseClone();
}

/// <summary>Discovery entry for one adapted plugin (get_sl_data + /plugins/adapted).</summary>
public class AdaptedPluginInfo
{
    public string id { get; set; } = "";
    public string name { get; set; } = "";
    public string version { get; set; } = "";
    public List<string> capabilities { get; set; } = new();
    public List<string> routes { get; set; } = new();

    /// <summary>
    /// Write / action routes (POST /control/adapted/&lt;id&gt;/&lt;action&gt; on the control plane).
    /// Omitted entirely unless adapted_plugin_actions is on (read-only discovery shape unchanged).
    /// </summary>
    [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
    public List<string>? actions { get; set; }

    /// <summary>Small JSON status object from the plugin's status callback (≤4KB); null if none.</summary>
    public JToken? status { get; set; }
}

// ===================== DNT_OF 系列插件信息 =====================

public class DntofInfo
{
    /// <summary>SLPlayer 未加载时为 null。</summary>
    public SlPlayerInfo? sl_player { get; set; }

    /// <summary>OmegaWarhead 未加载时为 null。</summary>
    public OmegaWarheadInfo? omega_warhead { get; set; }
}

public class SlPlayerInfo
{
    public bool present { get; set; } = true;

    /// <summary>"local" 或 "remote"。</summary>
    public string source_mode { get; set; } = "local";

    /// <summary>source_mode 为 remote 时，最近一次 .music fetch 的歌单地址；未获取过时为 null。</summary>
    public string? remote_url { get; set; }

    /// <summary>当前正在播放的曲目显示名，未播放时为 null。</summary>
    public string? now_playing { get; set; }
}

public class CoinHolderInfo
{
    public string nickname { get; set; } = "";
    public int count { get; set; }
    public string position { get; set; } = "";
}

public class OmegaWarheadInfo
{
    public bool present { get; set; } = true;

    /// <summary>none / collecting / idle_holding / confirming / locked / counting / detonation。</summary>
    public string phase { get; set; } = "none";

    /// <summary>phase == collecting 时有意义：正在拾取放射性元素（硬币）的玩家列表。</summary>
    public List<CoinHolderInfo> coin_holders { get; set; } = new();

    /// <summary>phase 处于 idle_holding 及之后阶段时有意义：控制器持有人昵称；无人持有时为 null。</summary>
    public string? controller_holder { get; set; }

    /// <summary>phase == counting 时有意义：倒计时剩余秒数。</summary>
    public int? countdown { get; set; }
}
