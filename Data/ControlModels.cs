// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System.Collections.Generic;

namespace SLDataAPI.Data;

public class ControlResponse
{
    public bool success { get; set; }
    public string message { get; set; } = "";
    public object? data { get; set; }

    /// <summary>稳定错误码（snake_case，不随 language 变化）；成功响应不带该字段。</summary>
    [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
    public string? code { get; set; }

    /// <summary>当前输出语言：zh-CN / en。</summary>
    public string lang { get; set; } = SLDataAPI.Services.Localization.Language;
}

/// <summary>POST /control/command</summary>
public class CommandRequest
{
    /// <summary>原始服务器控制台命令，等价于本机控制台权限执行。</summary>
    public string command { get; set; } = "";
}

/// <summary>POST /control/player/{kick|ban|role|teleport}</summary>
public class PlayerActionRequest
{
    /// <summary>玩家标识，支持 PlayerId / UserId / IP / 昵称模糊匹配（交给 Player.Get 解析）。</summary>
    public string target { get; set; } = "";

    /// <summary>kick / ban 用的理由。</summary>
    public string reason { get; set; } = "";

    /// <summary>ban 用，单位：分钟，0 表示永久。</summary>
    public int duration { get; set; } = 0;

    /// <summary>role 用，RoleTypeId 的字符串名（如 "Scp173"、"ClassD"）。</summary>
    public string role { get; set; } = "";

    /// <summary>teleport 用，世界坐标。</summary>
    public float x { get; set; }
    public float y { get; set; }
    public float z { get; set; }

    /// <summary>mute 用：true=语音禁言，false=解除。</summary>
    public bool? mute { get; set; }

    /// <summary>mute 用：作用范围 voice（全局语音，默认）| intercom（仅对讲机）。</summary>
    public string mute_scope { get; set; } = "voice";

    /// <summary>
    /// mute 用：是否持久。false = 临时（重连失效，默认）；true = 持久（写入游戏本地静音存储，重连仍生效）。
    /// </summary>
    public bool? persistent { get; set; }

    /// <summary>msg 用：消息内容。</summary>
    public string message { get; set; } = "";

    /// <summary>msg 用："hint"（屏幕下方提示）或 "broadcast"（屏幕中央广播），默认 hint。</summary>
    public string msg_type { get; set; } = "hint";

    /// <summary>msg 用：显示时长（秒），默认 5。</summary>
    public float duration_seconds { get; set; } = 5f;

    /// <summary>effect 用：EffectType 枚举名（如 Invigorated / Flashed）。</summary>
    public string effect { get; set; } = "";

    /// <summary>effect 用：效果时长（秒），默认 10。</summary>
    public float effect_duration { get; set; } = 10f;

    /// <summary>
    /// effect 用：效果强度 0-255，默认 1；0 = 关闭该效果。
    /// 例：TemporaryBypass 强度 1 = SCP 越权（ScpOverride），≥2 = 全部门权限（游戏 14.2.8+ 生效）。
    /// </summary>
    public int effect_intensity { get; set; } = 1;

    /// <summary>state 用：无敌模式（true/false）。</summary>
    public bool? godmode { get; set; }

    /// <summary>state 用：绕过权限（true/false）。</summary>
    public bool? bypass { get; set; }

    /// <summary>state 用：设置生命值（0 起）。</summary>
    public float? health { get; set; }

    /// <summary>state 用：强制玩家使用对讲机频道（true=切到 Intercom，false=切回近距语音）。</summary>
    public bool? intercom { get; set; }
}

/// <summary>POST /control/round，action: restart | end | start</summary>
public class RoundActionRequest
{
    public string action { get; set; } = "";
}

/// <summary>POST /control/broadcast —— 全服屏幕中央广播。</summary>
public class BroadcastRequest
{
    /// <summary>广播文本（必填）。</summary>
    public string message { get; set; } = "";

    /// <summary>显示时长（秒）。≤0 回落到 5，上限 60（与 /control/moderation/msg 一致）。</summary>
    public float duration_seconds { get; set; } = 5f;

    /// <summary>可选：发送前清空玩家当前广播队列。默认 false。</summary>
    public bool clear_previous { get; set; }
}

/// <summary>POST /control/staffchat —— RA 管理聊天（仅有 AdminChat 权限的玩家可见）。</summary>
public class StaffChatRequest
{
    /// <summary>聊天文本（必填）。</summary>
    public string message { get; set; } = "";

    /// <summary>
    /// 可选：true 时不附带管理聊天的屏幕广播提示（LabAPI isSilent）。默认 false。
    /// </summary>
    public bool is_silent { get; set; }
}

/// <summary>POST /control/cassie</summary>
public class CassieRequest
{
    /// <summary>
    /// 可选操作（仅 15.0 构建支持）：省略或 <c>"send"</c> 为播报（默认），
    /// <c>"clear"</c> 清空当前与排队播报，<c>"status"</c> 查询播报队列状态。
    /// </summary>
    public string? action { get; set; }

    public string message { get; set; } = "";
    public bool isNoisy { get; set; } = true;
    public bool isSubtitles { get; set; } = false;

    /// <summary>
    /// 字幕翻译文本（可选）：提供时语音仍播报 message 原文（含音效代码），
    /// 游戏内字幕显示 translation（纯文本，不解析音效代码）。空 = 现有行为。
    /// </summary>
    public string translation { get; set; } = "";

    /// <summary>仅 15.0 构建可选：CASSIE 队列优先级（默认 0，钳制 -1000..1000）。</summary>
    public float? priority { get; set; }

    /// <summary>仅 15.0 构建可选：CASSIE 故障音效比例（默认 1，钳制 0..10）。</summary>
    public float? glitch_scale { get; set; }
}

/// <summary>POST /control/wave —— 重生波次控制</summary>
public class WaveRequest
{
    /// <summary>阵营：mtf（九尾狐主波）| chaos（混沌分裂者主波）。</summary>
    public string faction { get; set; } = "mtf";

    /// <summary>action：instant（立即生成）| set（设置倒计时）| status（查询状态）。</summary>
    public string action { get; set; } = "";

    /// <summary>action=set 时：剩余秒数（≥0）。</summary>
    public float seconds { get; set; } = -1f;
}

/// <summary>POST /control/warhead，action: start | stop | detonate</summary>
public class WarheadActionRequest
{
    public string action { get; set; } = "";
}

/// <summary>POST /control/slplayer —— 直接控制 SLPlayer_GUI 音乐播放（不经过控制台命令）。</summary>
public class SlPlayerRequest
{
    /// <summary>
    /// 操作：status（完整状态+播放列表）| list | play | next | stop |
    /// volume | shuffle | reload | fetch。
    /// </summary>
    public string action { get; set; } = "";

    /// <summary>play 用：歌曲序号（播放列表中的 index）。</summary>
    public int index { get; set; } = -1;

    /// <summary>volume 用：0-100。</summary>
    public int volume { get; set; } = -1;

    /// <summary>shuffle 用："on" / "off" / "toggle"（默认 toggle）。</summary>
    public string shuffle { get; set; } = "toggle";

    /// <summary>fetch 用：YAML 歌单直链（http/https）。</summary>
    public string url { get; set; } = "";
}

/// <summary>POST /control/ban/revoke —— 解除封禁。</summary>
public class BanRevokeRequest
{
    /// <summary>被封禁者的 Id（Steam UserId 形如 76561198XXXXXXXXX@steam，或 IP 地址）。</summary>
    public string user_id { get; set; } = "";

    /// <summary>封禁类型："steam"（默认）或 "ip"。</summary>
    public string ban_type { get; set; } = "steam";

    /// <summary>解除原因（会记入封禁记录）。</summary>
    public string reason { get; set; } = "";
}

/// <summary>POST /control/ban/add —— 新增封禁（支持离线玩家，按 UserId 或 IP）。</summary>
public class BanAddRequest
{
    /// <summary>被封禁者 Id：Steam UserId（形如 76561198XXXXXXXXX@steam）或 IP 地址。</summary>
    public string user_id { get; set; } = "";

    /// <summary>可选：被封禁者的显示名（会写入封禁记录的 OriginalName）。</summary>
    public string original_name { get; set; } = "";

    /// <summary>封禁理由。</summary>
    public string reason { get; set; } = "";

    /// <summary>封禁时长（分钟），0 = 永久。默认 0。</summary>
    public int duration { get; set; } = 0;

    /// <summary>封禁类型："steam"（默认）或 "ip"。</summary>
    public string ban_type { get; set; } = "steam";
}

/// <summary>POST /control/logs —— 读取服务器日志尾部。</summary>
public class LogsRequest
{
    /// <summary>"list" = 列出所有可用日志文件；空 = 尾部读取。</summary>
    public string action { get; set; } = "";

    /// <summary>可选：指定要读取的日志文件绝对路径（必须位于服务器日志目录内且为 .log/.txt）。</summary>
    public string path { get; set; } = "";

    /// <summary>读取的末尾行数，默认 200，上限 2000。</summary>
    public int lines { get; set; } = 200;

    /// <summary>可选：仅返回包含该关键词的行（大小写不敏感）。</summary>
    public string filter { get; set; } = "";
}

/// <summary>POST /control/plugins —— 插件列表 / 重载 / 启停。</summary>
public class PluginsRequest
{
    /// <summary>空 = 列表；"reload" = 重载全部插件；"set" = 启用/禁用单个插件。</summary>
    public string action { get; set; } = "";

    /// <summary>set 用：插件名（Name，大小写不敏感）。</summary>
    public string name { get; set; } = "";

    /// <summary>set 用：true=启用，false=禁用（写入插件配置的 is_enabled 后全局重载）。</summary>
    public bool enabled { get; set; }
}

/// <summary>POST /control/files/list|read|write —— 文件管理。</summary>
public class FilesRequest
{
    /// <summary>相对 FileRoot 的路径；空 = 根目录。list/read/write 通用。</summary>
    public string path { get; set; } = "";

    /// <summary>write 用：要写入的内容。</summary>
    public string content { get; set; } = "";
}

/// <summary>POST /control/player/inventory —— 玩家物品栏。</summary>
public class InventoryRequest
{
    /// <summary>玩家标识（PlayerId / UserId / 昵称）。</summary>
    public string target { get; set; } = "";

    /// <summary>list（默认，只读）| add | remove | clear。</summary>
    public string action { get; set; } = "list";

    /// <summary>add / remove 用：ItemType 枚举名（如 Medkit / Lantern / MarshmallowItem）。</summary>
    public string item { get; set; } = "";

    /// <summary>add / remove 用：数量，默认 1，上限 8。</summary>
    public int amount { get; set; } = 1;

    /// <summary>clear 用：是否同时清空弹药（默认 false，只清物品）。</summary>
    public bool clear_ammo { get; set; }
}

/// <summary>POST /control/player/candy —— 给 SCP-330 糖果（节日糖果按当前游戏节日自动可用 / 不可用）。</summary>
public class CandyRequest
{
    public string target { get; set; } = "";

    /// <summary>CandyKindID 名（如 Red / Rainbow / Evil）；为空或 "random" = 从当前糖果池随机。</summary>
    public string candy { get; set; } = "";

    /// <summary>数量，默认 1，上限 6（糖果袋容量）。</summary>
    public int amount { get; set; } = 1;
}

/// <summary>POST /control/reports —— 举报记录管理（需 report_enabled=true）</summary>
public class ReportRequest
{
    /// <summary>action：list（读取全部未处理记录）| handle（标记已处理，需 id）。</summary>
    public string action { get; set; } = "";

    /// <summary>action=handle 时：举报记录 id（list 返回中的 id 字段）。</summary>
    public string id { get; set; } = "";
}

/// <summary>POST /control/dummies —— 假人 spawn / list / remove。</summary>
public class DummiesRequest
{
    /// <summary>spawn | list | remove。</summary>
    public string action { get; set; } = "";

    /// <summary>spawn 用：昵称，默认 Dummy，最长 32。</summary>
    public string nickname { get; set; } = "";

    /// <summary>spawn 用：可选 RoleTypeId 名（如 ClassD / Scientist）；省略则保持生成时默认角色。</summary>
    public string role { get; set; } = "";

    /// <summary>remove 用：假人 PlayerId / 昵称，或 "all" 清除全部。</summary>
    public string target { get; set; } = "";
}

/// <summary>POST /control/admin/outline —— SCP:SL 15.0 玩家描边高亮控制（仅 15.0 构建可用）。</summary>
public class OutlineRequest
{
    /// <summary>目标玩家标识（PlayerId / UserId / 昵称，不按 IP 匹配）。</summary>
    public string target { get; set; } = "";

    /// <summary>操作：list | add | remove | clear。</summary>
    public string action { get; set; } = "";

    /// <summary>remove 用：由 add / list 返回的服务器描边 ID（非负整数）。</summary>
    public int? outline_id { get; set; }

    /// <summary>add 用：颜色（#RGB / #RRGGBB / #RRGGBBAA），默认 #FFFF00。</summary>
    public string? color { get; set; }

    /// <summary>add 用：线宽（默认 2.0，钳制 0.1..10.0）。</summary>
    public float? thickness { get; set; }

    /// <summary>add 用：模板收缩（默认 0.0，钳制 0.0..1.0）。</summary>
    public float? stencil_shrink { get; set; }

    /// <summary>add 用：优先级（默认 0，钳制 -100..100；同玩家不得与现有激活描边重复）。</summary>
    public int? priority { get; set; }

    /// <summary>add 用：是否穿墙可见（默认 false）。</summary>
    public bool see_through_walls { get; set; }

    /// <summary>add 用：是否填充角色轮廓内部（默认 false）。</summary>
    public bool fill { get; set; }

    /// <summary>add 用：可见观众范围（all 默认 | team | roles | viewers）。</summary>
    public string? visibility { get; set; }

    /// <summary>add 且 visibility=team 时必填：可见阵营（如 FoundationForces / ChaosInsurgency / SCPs / Scientists / ClassD）。</summary>
    public string? visible_team { get; set; }

    /// <summary>add 且 visibility=team 时可选：同阵营中需要排除的角色列表（RoleTypeId 名称）。</summary>
    public List<string>? excluded_roles { get; set; }

    /// <summary>add 且 visibility=roles 时必填：可见角色列表（RoleTypeId 名称）。</summary>
    public List<string>? visible_roles { get; set; }

    /// <summary>add 且 visibility=viewers 时必填：可见观众玩家列表（PlayerId / UserId / 昵称，不含 IP；上限 64）。</summary>
    public List<string>? viewers { get; set; }
}
