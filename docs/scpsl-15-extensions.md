# SCP:SL 15.0 扩展接口、事件与配置说明 / SCP:SL 15.0 Extensions, Events & Configuration

> 本文档说明 SLDataAPI 针对 **SCP:SL 15.0（LabAPI 1.2）** 提供的扩展字段、设施快照、低频 WebSocket 事件、别名映射与配置项。
> 全部扩展严格保持向后兼容：**在 SCP:SL 14.x（LabAPI 1.1）构建与运行时中，既有 HTTP/WebSocket JSON 字段、端点行为与配置默认值均保持完全不变。**
>
> *English*: This document specifies the extensions provided by SLDataAPI for **SCP:SL 15.0 (LabAPI 1.2)** — covering additive JSON fields, facility snapshots, low-frequency WebSocket events, alias mappings, and configuration options. Backward compatibility is strict: **on SCP:SL 14.x (LabAPI 1.1), existing JSON schemas, endpoint behavior, and configuration defaults remain completely unchanged.**

---

## 1. 可用性边界 / Availability Matrix

文中各项扩展按生效条件分为两类，请在客户端做好缺省容错：

| 标注 / Tag | 含义 / Meaning | SCP:SL 14.x 行为 / 14.x Behavior |
|---|---|---|
| **仅 15.0 构建可用**（`SCPSL15`） | 仅在针对 SCP:SL 15.0 托管程序集（`Northwood.SCPSL.dll` / LabAPI 1.2）编译出的产物中启用 | 字段/事件/配置逻辑不生效，响应结构与 14.x 基线一致 |
| **15.0 运行时可用**（反射探测） | 运行时经缓存反射探测 15.0 游戏类型或角色状态 | 14.x 宿主或非对应角色下返回 `null` 并从 JSON 中省略，不报错 |

---

## 2. 玩家与数据接口扩展 / Player & Data Endpoint Extensions

### 2.1 `GET /get_sl_data`（`players[*]`）

以下字段仅在 **15.0 运行时可用**（14.x 或非对应实体自动省略，不含 IP）：

| 字段 / Field | 类型 / Type | 条件与说明 / Condition & Description |
|---|---|---|
| `on_landline` | `bool` | 玩家当前是否正在使用设施座机通话（探测 `LandlineCallManager.SyncPhoneUsers`；14.x 省略） |
| `scp953` | `object` | 仅玩家角色为 `Scp953` 时输出精简摘要：`{ is_disguised, disguise_role?, essence, max_essence, is_hunting, pounce_state }` |
| `vehicle` | `object` | 仅玩家角色为 `DrivableChaosCar` 时输出精简载具摘要：`{ type: "DrivableChaosCar", seat_mode: "driver_only", has_health: false, yaw, is_braking, free_flight, scale }`；同时该玩家的 `x`/`y`/`z` 自动修正为载具真实世界坐标 |

### 2.2 `POST /control/player/data`

| 字段 / Field | 类型 / Type | 可用范围 / Availability | 说明 / Description |
|---|---|---|---|
| `is_global_intercom_enabled` | `bool` | **仅 15.0 构建可用** | 是否开启全局广播台权限（`Player.IsGlobalIntercomEnabled`） |
| `noclip_active` | `bool` | **仅 15.0 构建可用** | 是否正在穿墙飞行中（`Player.IsNoclipActive`，与既有权限字段 `noclip` 区分） |
| `last_role` | `string` | **仅 15.0 构建可用** | 上一个角色枚举名（`Player.LastRole`，无历史角色时省略） |
| `room_sublevel` | `string` | **仅 15.0 构建可用** | 位于多楼层房间（`MultiLevelRoomIdentifier`，如 `Hcz049` / `HczWarhead`）时的垂直子层名（`Main` / `NukeSilo` / `Hcz049Sublevel`；非多层房间省略） |
| `on_landline` | `bool` | **15.0 运行时可用** | 玩家是否处于座机通话中（14.x 省略） |
| `scp953` | `object` | **15.0 运行时可用** | 仅 `Scp953` 角色输出完整状态块（伪装进度与目标角色/名称、窃取昵称与单位 ID、Essence 精粹与回复状态、`FoxHunt` / `Bewitch` / `Pounce` 技能状态、`grapple_decision` 与被擒拿目标昵称/角色/PlayerId，不含 IP） |
| `chaos_car` | `object` | **15.0 运行时可用** | 仅 `DrivableChaosCar` 角色输出完整载具状态块（`is_vehicle: true`、`seat_mode: "driver_only"`、`has_health: false`、`has_sync_frame`、`driver`、`position`、`yaw`、`is_braking`、`steering_angle`、`free_flight`、`scale`、`motor_torque`、`brake_torque`）；顶层 `position`/`room`/`zone` 同步修正为载具真实位置 |
| `items[*].flags` | `string[]` | **仅 15.0 构建可用** | 物品属性标记（来自 `Item.TierFlags` / `InventorySystem.Items.ItemFlags`，按位拆分为字符串数组） |
| `items[*].rarity` | `string` | **仅 15.0 构建可用** | 物品稀有度枚举名（`Item.Rarity` / `InventorySystem.Items.ItemRarity`） |

```json
// 示例：15.0 构建下 /control/player/data 中物品条目与多层子层片段（节选）
{
  "room": "Hcz049",
  "room_sublevel": "Hcz049Sublevel",
  "noclip": true,
  "noclip_active": false,
  "last_role": "Scientist",
  "is_global_intercom_enabled": false,
  "on_landline": true,
  "items": [
    { "type": "KeycardO5", "serial": 42, "flags": [], "rarity": "Legendary" },
    { "type": "GunE11SR", "serial": 43, "flags": ["Lethal", "Firearm", "Metal"], "rarity": "Standard" }
  ]
}
```

### 2.3 `POST /control/player/inventory`

- **仅 15.0 构建可用**：`items[*]`（及 `action: "add"` 返回的 `added[*]`）在既有 `{ type, serial }` 基础上追加 `flags`（`string[]`）与 `rarity`（`string`）。14.x 构建仍仅输出 `{ type, serial }`。

### 2.4 `POST /control/player/effects`（15.0 新状态效果别名）

支持直接传入 15.0 规范效果名或以下别名（大小写不敏感；14.x 上对应效果不存在时仍按既有逻辑返回无效效果名）：

| 别名 / Alias | 规范效果名 / Canonical Effect | 本地化显示（zh-CN / en） |
|---|---|---|
| `barbed_wire`、`wire` | `BarbedWire` | 铁丝网 / Barbed Wire |
| `grapple`、`scp953grapple` | `Grappled` | 擒拿 / Grappled |
| `hex`、`bewitched` | `Hexed` | 魅惑 / Hexed |
| `mouse_lock`、`lockmouse` | `MouseLock` | 视角锁定 / Mouse Lock |

*English*: On SCP:SL 15.0, `/get_sl_data` and `/control/player/data` expose additive `on_landline`, `scp953`, and `vehicle`/`chaos_car` blocks (auto-omitted on 14.x or non-matching roles; `DrivableChaosCar` positions/rooms/zones are resolved from vehicle state). 15.0 builds additionally expose `is_global_intercom_enabled`, `noclip_active`, `last_role`, `room_sublevel`, and item `flags`/`rarity`, plus aliases for the four new 15.0 status effects.

---

## 3. 地图、设施状态与设施控制扩展 / Map & Facility Extensions

### 3.1 `POST /control/map/status`（仅 15.0 构建扩展）

在保留 14.x 全部既有字段兼容的前提下，**仅 15.0 构建可用**以下扩展字段：

- **`round`**：在保留既有 `players`（`Player.ReadyList`，含假人）不变的前提下，额外追加 `authenticated_players`（`Player.AuthenticatedList`，仅真实已认证玩家）与 `dummies`（`Player.DummyList`）。
- **`generators`**：保留既有 `total`、`engaged` 与 `list`，额外补充：
  - 顶层分类计数：`scp079_total`、`scp079_engaged`、`emergency_total`、`emergency_engaged`；
  - `list[*]` 单台扩展字段：`type`（如 `"Scp079Generator"` / `"EmergencyGenerator"`）、`is_emergency`、`zone`、`position: { x, y, z }`；应急发电机另附 `emergency: { warhead_countdown, forced_countdown, was_activated, post_warhead_time, post_warhead_activation_seconds }`。
- **`intercom`**：基于 `IntercomRoom` 的只读广播台快照：
  - `{ exists, state, in_use, remaining_time, bypass_mode, override_display_text, speaker }`；
  - `speaker` 仅在 `state` 为 `"Starting"` 或 `"InUse"` 时填充 `{ nickname, userid, player_id }`（不含 IP），其余状态（含冷却/就绪期）恒为 `null`。
- **`cassie`**：基于 `Announcer.IsSpeaking` 与 `CassieAnnouncementDispatcher` 的播报队列只读快照：
  - `{ is_speaking, queue_count, current: { content, priority, play_background, glitch_scale } | null, queued: [...] }`（`queued` 预览上限 20 条，`queue_count` 为实际总排队数）。
- **`display_kit`**：基于 `DisplayKitManager` 与 SLDataAPI 托管画布表的精简只读状态摘要：
  - `{ available, managed_count, max_managed: 16, server_total_canvases }`（不含其它插件的画布明细）。
- **`facilities_15`**：每回合缓存静态设施 + 实时动态汇总快照：
  - `doors`：`{ total, by_type: { breakable, bulkhead, gate, checkpoint, cargo_elevator, elevator, non_interactable, dummy, other }, named_unmapped_tags: [...] }`；
  - `linked_door_group_count` / `linked_door_groups`（`MultipleDoorController` 联动门组，如车库联动双门）；
  - `barbed_wire_count` / `barbed_wire_hazards`（`BarbedWireHazard` 房间与坐标）；
  - `metal_gate_count` / `metal_gate_hazards`（`MetalGateHazard` 房间与坐标）；
  - `emergency_door_release_count`、`environmental_hazard_count`；
  - `landline_phones`：`{ total, in_call, ringing, active_users, list: [{ name, state, room, zone, x, y, z }] }`（直接读取静态 `LandlinePhone.AllInstances` 与 `LandlineCallManager.SyncPhoneUsers` 计数）；
  - `admin_toys`：`{ total, by_type: { text, primitive, light, interactable, speaker, waypoint, camera, shooting_target, capybara, other } }`（基于 `AdminToy.List` 统计当前场景中非预制体且未销毁的 AdminToys 分布）。

> 说明：`/control/map/status` 的 `decontamination.server_time` 与 `scp914` 在 15.0 构建下已自动兼容 LabAPI 1.2 的 `Decontamination.ElapsedTime` 与 `Scp914Room`，对外 JSON 字段名保持不变。

### 3.2 `POST /control/map/layout` 与 `POST /control/map/export`

- **15.0 非网格地表房间布局**：对标记 `NotAlignedWithGrid == true` 的 15.0 地表房间（`SzExterior`、`SzGateA`、`SzGateB`、`SzCassie`、`SzGarage`），布局矩形直接使用 `WorldspaceBounds` 真实边界（避免 15 m 网格吸附失真）；网格对齐房间（含全部 14.x 房间）算法保持完全不变。
- **仅 15.0 构建可用**以下增量字段：
  - 房间明细（`layout.rooms[*]` 与 `export.actual_layout[*]`）：追加 `has_grid`、`not_aligned_with_grid`，以及多楼层房间（`MultiLevelRoomIdentifier`）的 `sublevels: ["Main", ...]`；
  - `POST /control/map/export` 顶层追加 `generators`（含 `EmergencyGenerator`）与 `facilities_15`。

### 3.3 `POST /control/map/facility`（新别名与 15.0 批量防护）

- **房间别名（`lights` 与 15.0 门回退共用）**：双向兼容 `Outside` ↔ `SzExterior`，并新增别名：
  - `SurfaceExterior` / `Surface` → `SzExterior` / `Outside`
  - `SurfaceGateA` → `SzGateA`、`SurfaceGateB` → `SzGateB`
  - `SurfaceCassie` / `Cassie` → `SzCassie`
  - `SurfaceGarage` / `Garage` → `SzGarage`
  - `CheckpointC` → `LczCheckpointC` / `HczCheckpointC`
  - `Greenhouse2` / `VT01` → `LczGreenhouse2`
- **电梯别名（`action: "elevators"`）**：除既有别名外新增：
  - `LczC` / `LiftC` → `LczC01`、`LczC02`
  - `Scp914` / `914` → `Scp914`
  - `SzMiniwave` / `Miniwave` → `SzMiniwaveSpawn01`..`SzMiniwaveSpawn05`
- **仅 15.0 构建可用安全行为**：
  - 门操作（`action: "doors"`）：`scope=all` / `scope=all_not_list` 自动跳过 `DummyDoor` 与标记 `IgnoreRemoteAdmin` 的 `NonInteractableDoor`，响应附带 `skipped` 计数；单门查找在 `DoorName`/`NameTag` 未命中时回退匹配对象名与房间名（如 `Garage`、`SzGarage`、`HczCheckpointC`、`BulkDoor`）。
  - 电梯操作（`action: "elevators"`）：`scope=all` 过滤已销毁/预制体电梯并自动跳过地表小波次重生演出电梯（`MiniwaveElevatorChamber` / `SzMiniwaveSpawn*`），响应附带 `skipped` 计数（显式按 `elevator_type` 指定时仍允许操作）；无楼层门（0 层）的电梯统一计入 `invalid` 跳过。
  - **广播台屏幕与状态控制（`action: "intercom"`）**：基于 `IntercomRoom` 与 `IntercomDisplay`（须至少提供以下参数之一；广播台缺失返回 `409 intercom_not_found`，显示屏未就绪返回 `409 intercom_display_unavailable`）：
    - `display_text`（字符串，≤ 512 字符）：覆盖广播台实体显示屏文案（`IntercomRoom.OverrideDisplayText`）；自动过滤 Unicode `Cf` 不可见格式字符、控制字符与 TMP 富文本标签（`<...>`）；传入空串 `""` 清除覆盖并恢复游戏原生状态文案；
    - `reset`（布尔）：设为 `true` 时立即将广播台重置为 `Ready` 状态并清零冷却；
    - `cooldown_seconds`（非负浮点，上限 `600`）：设置冷却秒数（`0` 等效立即 `Ready`）；成功返回最新 `intercom` 状态快照。

*English*: On SCP:SL 15.0 builds, `/control/map/status` extends `round` with `authenticated_players`/`dummies`, extends `generators` with `type`/`is_emergency`/`zone`/`position`/`emergency` and per-type totals, and adds read-only `intercom`, `cassie`, `display_kit`, and `facilities_15` snapshots (doors by wrapper type, linked doors, barbed wire/metal gate hazards, `landline_phones`, and `admin_toys`). `/control/map/layout` and `/control/map/export` use true `WorldspaceBounds` for non-grid surface rooms and add `has_grid`, `not_aligned_with_grid`, `sublevels`, `generators`, and `facilities_15`. `/control/map/facility` skips `DummyDoor`/`IgnoreRemoteAdmin` doors and `MiniwaveElevatorChamber` elevators in bulk scopes (reporting `skipped`) and adds `action: "intercom"` for `IntercomDisplay` text override and state/cooldown control.

---

## 4. CASSIE 队列、玩家描边、DisplayKit 与语音控制 / CASSIE Queue, Outlines, DisplayKit & Voice Control

### 4.1 `POST /control/cassie`（仅 15.0 构建扩展）

在保留既有播报请求完全兼容的前提下，**仅 15.0 构建可用**以下扩展能力：

- **`action`**（可选，省略或 `"send"` 为播报）：
  - `"clear"`：调用 `Announcer.Clear()` 清空当前与排队播报（无需 `message`）；
  - `"status"`：返回与 `/control/map/status` 一致的 `cassie` 队列只读快照（不计入写操作审计）。
- **`isSubtitles: true` 自动字幕修复**：当 `translation` 为空且 `isSubtitles` 为 `true` 时，构造 `CassieTtsPayload(message, autoGenerateSubtitles: true, playBackground)` 启用游戏内置自动字幕；提供 `translation` 时沿用自定义字幕模式。
- **队列参数**：可选 `priority`（默认 `0`，钳制 `-1000..1000`）与 `glitch_scale`（默认 `1`，钳制 `0..10`）；非有限数值返回 `400 invalid_argument`。
- **字幕净化与播报流控（14.x / 15.0 通用）**：`translation`（字幕/翻译文本）上限 `500` 字符并过滤控制字符与 Unicode `Cf` 不可见字符（超长返回 `400 cassie_invalid_translation`）；全局待播队列上限默认 `16`（超限返回 `429 cassie_queue_full` 且不消耗 Key 限频配额），单 API Key 滑动窗口默认每 `30` 秒最多 `5` 次播报（超限返回 `429 cassie_rate_limited` 并附带 `retry_after_seconds`）。

### 4.2 `POST /control/admin/outline`（仅 15.0 构建可用）

归属既有 `/control/admin/` 权限前缀（`admin` 默认可用、`duty` 默认拒绝；`add`/`remove`/`clear` 记入控制审计，`list` 只读；14.x 构建未注册该路径）。基于 LabAPI 1.2 `Player.TryAddOutline` / `TryRemoveOutline` / `RemoveAllOutlines` 及 15.0 `Effects.Outlines` 可见性子类，仅适用于存活的第一人称角色（`IFpcRole`，否则返回 `409 outline_unsupported_role`）：

| `action` | 必填 / 可选参数 | 说明 / Description |
|---|---|---|
| `list` | `target` | 返回该玩家当前全部已注册描边清单 `{ nickname, userid, player_id, count, max: 16, outlines: [{ outline_id, priority, color, thickness, stencil_shrink, see_through_walls, fill, visibility, visible_team?, excluded_roles?, visible_roles?, viewer_count? }] }`（不含 IP） |
| `add` | `target`；可选 `color`（默认 `#FFFF00`，支持 `#RGB`/`#RRGGBB`/`#RRGGBBAA`）、`thickness`（`0.1..10.0`，默认 `2.0`）、`stencil_shrink`（`0..1`，默认 `0`）、`priority`（`-100..100`，默认 `0`）、`see_through_walls`、`fill`；可选按观众过滤：`visibility`（`all` 默认 \| `team` \| `roles` \| `viewers`）、`visible_team` + `excluded_roles`（`team` 模式）、`visible_roles`（`roles` 模式）、`viewers`（`viewers` 模式，玩家标识列表且不含 IP，上限 `64`） | 单人上限 `16` 条（超限 `409 outline_limit_reached`）；因游戏底层按 `Priority` 排序去重，同玩家若已存在同优先级描边将返回 `409 outline_priority_conflict`；按 `visibility` 自动实例化 `OutlineEffect` / `TeamBasedOutlineEffect` / `RoleBasedOutlineEffect` / `SelectionBasedOutlineEffect`，成功返回服务器分配的 `outline_id` 与可见性摘要 |
| `remove` | `target`、`outline_id`（非负整数） | 按 ID 移除单条描边；不存在返回 `404 outline_not_found` |
| `clear` | `target` | 清空目标玩家全部描边 |

### 4.3 `POST /control/admin/display`（仅 15.0 构建可用）

归属既有 `/control/admin/` 权限前缀（`admin` 默认可用、`duty` 默认拒绝；`show`/`update`/`visibility`/`remove`/`clear` 记入控制审计，`list` 只读；14.x 构建未注册该路径）。基于 SCP:SL 15.0 原生 `DisplayKit`（Unity UIElements 网络同步屏幕画布），由 SLDataAPI 按创建者 Key 与逻辑 `key` 独立隔离托管（全局上限 `16` 个，不同 API Key 不可互相查看、修改、覆盖或删除彼此的画布，绝不触碰其它插件的画布）：

| `action` | 必填 / 可选参数 | 说明 / Description |
|---|---|---|
| `list` | 无 | 返回当前调用者 Key 名下的托管画布摘要 `{ available, managed_count, max_managed: 16, server_total_canvases, entries: [...] }`（不含 IP） |
| `show` | `key`（1..64 位 `[A-Za-z0-9._:-]`）、`text`（≤ 2048 字符，自动清除 Unicode `Cf` 不可见字符与 TMP 富文本标签，拒绝净化后无可见内容的载荷）；可选 `target`（省略 / `all` / `*` 表示全局，否则单播真实已连接玩家，Host/NPC/假人返回 `409 display_unsupported_target`）、`visible`（默认 `true`）、`duration`（秒，`0` 表示本回合内持久，上限 `3600`）、`persist_across_rounds`（默认 `false`）、`anchor`（9 宫格：`top_left`/`top_center`/`top_right`/`middle_left`/`center`/`middle_right`/`bottom_left`/`bottom_center`/`bottom_right`，默认 `top_center`）、`font`（15.0 全部 22 个官方 `FontType`，默认 `Default`）、`font_style`（`Normal`/`Bold`/`Italic`/`BoldAndItalic`）、`font_size`（`8..120`，默认 `20`）、`color`（默认 `#FFFFFF`）、`background_color`（默认半透明深色，支持 `none`/`transparent`）、`border_color`、`border_width`（`0..16`）、`border_radius`（`0..64`，默认 `6`）、`padding`（`0..100`，默认 `10`）、`max_width_percent`（`10..100`，默认 `60`）、`opacity`（`0..1`，默认 `1`）、`offset_x`/`offset_y`（`-50..50`）、`sort_order`（`-1000..1000`） | 创建或平滑替换本 Key 同 `key` 画布（先创建新画布再销毁旧画布，避免闪烁空窗，新建失败时保留旧画布）；新键超限返回 `409 display_limit_reached`；`DisplayKitManager` 未就绪返回 `503 display_kit_unavailable` |
| `update` | `key`；至少提供 `text` / `font_size` / `color` / `background_color` / `opacity` / `sort_order` / `visible` / `duration` 之一 | 原地增量更新本 Key 已有画布（经 `UpdateCanvasMessage` 零闪烁同步）；不存在或归属其它 Key 返回 `404 display_not_found` |
| `visibility` | `key`、`visible`（布尔） | 切换本 Key 指定托管画布显隐（同步更新 `DefaultVisibility` 并兜底构建握手窗口期）；不存在或归属其它 Key 返回 `404 display_not_found` |
| `remove` | `key` | 销毁并移除本 Key 单个托管画布；不存在或归属其它 Key 返回 `404 display_not_found` |
| `clear` | 无 | 销毁当前调用者 Key 托管的全部画布（不影响其它 Key 或其它插件创建的画布） |

> 权限与生命周期说明：`/control/cassie`（`action: "status"`）、`/control/admin/outline`（`action: "list"`）与 `/control/admin/display`（`action: "list"`）在 15.0 构建下均支持只读 `endpoints_override`（`{ read: true, write: false }`），并经顶层 JSON 键值扫描防止嵌套/转义字段伪造绕过；写操作审计会自动摘要超过 200 字符的长文本。单玩家画布在目标离线或下发瞬间断连时自动回收槽位；`persist_across_rounds: false` 的画布在 `WaitingForPlayers` 回合切换时自动清理；插件停用或重载时销毁全部托管画布并取消到期协程。客户端本地 HUD 开关与 `DisplayKitElements` 选项可覆盖显示。

### 4.4 语音流与对讲机控制 / Voice Stream & Intercom Control

- **`on_landline`（15.0 运行时可用）**：语音 HTTP `/status` 的 `speakers[*]` 与语音 WebSocket `speaker` 帧均附带 `"on_landline": true|false`（14.x 或不可用时省略）。
- **广播台有效频道与 SCP-939 拟声（仅 15.0 构建可用）**：
  - `SendingVoiceMessage` 中对齐 `StandardVoiceModule.ValidateReceive` 优先级：回合结算阶段（`RoundSummary.SummaryActive`）除 `Mimicry` 外优先归入 `RoundSummary`（频道值 `5`），非结算阶段依据 `Intercom.CheckPerms` 将人类、伪装 SCP-953、在广播台播放拟声录音的 SCP-939 及全局广播管理员发出的语音归入 `Intercom`（频道值 `6`）；
  - SCP-939 拟声录音使用独立 Opus 解码器槽位，与主麦克风并发时不串扰；
  - `POST /control/admin/state` 携带 `intercom: true|false` 时，在 15.0 构建下直接切换 `Player.IsGlobalIntercomEnabled`。

---

## 5. WebSocket 事件扩展（`/ws/control`，仅 15.0 构建可用）

以下全部事件与扩展字段均**仅在 15.0 构建下注册或附加**，遵循既有不含 IP 原则，并做逐项异常隔离与安全退订：

### 5.1 既有事件扩展字段

| 事件名 / Event | 15.0 构建新增字段 / 15.0-Only Fields | 说明 / Description |
|---|---|---|
| `player_died` | `damage_type`, `death_cause_code`, `death_cause_detail`（可选）, `death_cause` | 覆盖 `Scp953DamageHandler`（`slash`/`pounce`/`grappled`）、`TeslaDamageHandler`（`player_triggering`/`scp079`/`scp2176`/`custom`）及标准伤害处理器本地化死因 |
| `generator_activated` | `zone`, `type`, `is_emergency`, `scp079_engaged`, `scp079_total`, `emergency_engaged`, `emergency_total` | 兼容既有 `room`/`engaged`/`total`，补充发电类型与分类计数 |

### 5.2 新增低频事件（15 个）

| 事件名 / Event | 来源（LabAPI 1.2） | 载荷关键字段 / Key Payload Fields |
|---|---|---|
| `player_leaving` | `PlayerEvents.Leaving` | `nickname`, `userid`, `player_id` |
| `cassie_queued` | `ServerEvents.CassieQueuedAnnouncement` | `content`, `priority`, `play_background`, `glitch_scale` |
| `cassie_played` | `ServerEvents.CassiePlayedAnnouncement` | 同上 |
| `cassie_finished` | `ServerEvents.CassieFinishedAnnouncement` | 同上 |
| `cassie_cancelled` | `ServerEvents.CassieCancelledAnnouncement` | 同上 |
| `cassie_queue_cleared` | `ServerEvents.CassieClearedQueue` | `{}` |
| `scp079_scan_started` | `Scp079Events.ScanStarted` | `nickname`, `userid`, `player_id`, `teams`, `zones` |
| `scp079_scan_successful` | `Scp079Events.ScanSuccessful` | 同上 + `target_nickname`, `target_userid`, `target_player_id` |
| `scp079_scan_failed` | `Scp079Events.ScanFailed` | `nickname`, `userid`, `player_id`, `teams`, `zones` |
| `scp079_lost_signal_changed` | `Scp079Events.LostSignalChanged` | `nickname`, `userid`, `player_id`, `lost`, `lockout_duration` |
| `scp096_attacked_player` | `Scp096Events.AttackedPlayer` | `nickname`, `userid`, `player_id`, `attack_type`, `is_tracked`, `target_*` |
| `scp096_attacked_door` | `Scp096Events.AttackedDoor` | `nickname`, `userid`, `player_id`, `attack_type`, `door` |
| `scp096_attacked_window` | `Scp096Events.AttackedWindow` | `nickname`, `userid`, `player_id`, `attack_type` |
| `scp106_attacked` | `Scp106Events.Attacked` | `nickname`, `userid`, `player_id`, `is_traumatized`, `is_corroding`, `target_*` |
| `thrown_keycard_interacted_door` | `ServerEvents.ThrownKeycardInteractedDoor` | `door`, `keycard_type`, `room`（可选）, 投掷者 `nickname`/`userid`/`player_id`（可选） |

*English*: On SCP:SL 15.0 builds, `/ws/control` enriches `player_died` (with `Scp953DamageHandler` / `TeslaDamageHandler` localized death causes) and `generator_activated` (with `EmergencyGenerator` classification), and registers 15 low-frequency LabAPI 1.2 events (`player_leaving`, CASSIE lifecycle, SCP-079 scan/signal loss, SCP-096/106 attacks, and `thrown_keycard_interacted_door`) — all without IP fields.

---

## 6. 15.0 扩展配置与规则 / 15.0 Configuration & Rules

| 配置键 (`config.yml`) | 默认值 | 热重载 / Hot Reload | 可用范围 / Availability | 说明 / Description |
|---|---|---|---|---|
| `hitbox_fine_use_hitreg_event` | `false` | 支持 / Yes | **仅 15.0 构建可用** | 关闭时保持既有 Harmony 前置采集路径；开启时在 15.0 构建下优先订阅 LabAPI 1.2 原生事件 `PlayerEvents.HitregApplyingDamage` 并经有界短 TTL 队列对接 `PlayerEvents.Hurt`（订阅失败自动告警并回退 Harmony）。在 14.x 下保持忽略 |
| `auto_update_compat_allow_prerelease` | `false` | 需重启 / Restart | **15.0 兼容恢复通用** | 15.0 兼容自愈逻辑同样严格遵守 `auto_update_install`（关闭时只记录告警，绝不自动下载或替换 DLL）；当 `auto_update_install: true` 时默认仅拉取正式版，需显式将本开关设为 `true` 才允许自动安装预发布版兼容包 |

- **载具排除规则**：`DrivableChaosCar`（归属 `Team.OtherAlive`）与全部 `Scp*` 角色（含 `Scp953`）均自动排除于 `/get_hitbox_stats` 人体枪械命中统计之外。

---

## 7. 回放与录音 15.0 扩展 / Replay & Recording 15.0 Notes

回合回放（`map.json`、`frames.jsonl`）与分轨语音录音（`speakers.json` v2）在 SCP:SL 15.0 下的新增字段与载具/伪装处理规则，详见 [danger-recordings-replay-plugins.md](danger-recordings-replay-plugins.md) 第 2.3 节与第 4.2–4.4 节。
