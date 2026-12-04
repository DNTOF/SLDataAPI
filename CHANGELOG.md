# Changelog

## Unreleased

### 远程系统终端（默认关闭，仅限 admin Key）

- 新增可选的远程系统终端功能（`terminal_enabled: false` 默认关闭；关闭时返回 `404` `service_unavailable`，绝不派生任何子进程）：
  - 单次执行：`POST /control/terminal/exec`（以及 `control_transport: ws` 下 `/control` / `/ws/control` 的同名 `call`），接收 `command` 与受配置上限钳制的可选 `timeout_seconds`，经配置的 Shell 执行并返回 `stdout`、`stderr`、`exit_code`、`timed_out`、`truncated`、`duration_ms`；超时强制终止整棵子进程树；与交互式 WS 会话共用 `terminal_max_sessions` 总并发进程上限，超限返回 `429` `too_many_requests`（中英文随 `language` 切换）、不派生子进程并写入 `reason: "too_many_requests"` 审计条目
  - 交互式终端：`WS /control/terminal/ws`（复用既有 `HttpServer` 端口与同端口自签 TLS 嗅探，不新增监听端口），使用标准流重定向的持久 Shell 会话（Windows 默认 `cmd.exe /Q` 或 `powershell -NoLogo -NoProfile`；Linux 优先 `/bin/bash` 否则 `/bin/sh`），支持流式输出 `stdout`/`stderr`、空闲超时（`terminal_idle_timeout_seconds`，默认 300s）、最长会话时长（`terminal_max_session_seconds`，默认 1800s）、总并发上限（`terminal_max_sessions`，默认 2，与 `exec` 共用，超限返回 `429` `too_many_requests`）与单会话输出上限（`terminal_max_output_bytes`，默认 1 MiB；达到上限发送最终截断输出帧后自动终止整棵子进程树，发送 `reason: "output_limit"` 的 `exit` 事件并写入 `reason: "output_limit"`、`truncated: true` 的 `ws_close` 审计记录）；插件卸载时清理全部活跃会话与子进程树
- 权限硬隔离：仅允许创建时固定为 `admin` 模板的 API Key 访问；`duty` Key 一律返回 `403` `forbidden`（中英文随 `language` 切换），终端端点不加入 `duty` 默认表，且即便手工修改 `apikey.config` 的 `endpoints_override` 或模板也无法向 `duty` Key 放行
- 终端专用追加式审计日志：默认写入插件配置目录 `terminal-audit.log`（可经 `terminal_audit_log` 自定义路径，JSON Lines 格式），记录每次 `exec`（含超并发上限拒绝）、每次 WS 会话开启/关闭（`ws_open` / `ws_close`）与每行 WS 输入（`ws_input`），包含 UTC 时间、事件类型、`key_id`（仅记 ID，永不写密钥明文）、远端地址、会话 ID、脱敏后命令、退出码、耗时与超时/截断标记；内置纯逻辑脱敏器覆盖 `password=`/`passwd=`/`pwd=`/`token=`/`secret=`/`apikey=`/`api_key=`/`key=`、`--password`/`--token`、PowerShell 单横线命名参数（`-Password`、`-Token`、`-ApiKey`、`-Secret`、`-AccessToken`、`-Credential` 空格与冒号写法，大小写不敏感）、URL userinfo 口令（`scheme://user:***@127.0.0.1`）、curl `-u user:pass` / `--user user:pass`、Windows 工具 `/p:xxx` / `/password:xxx`（大小写不敏感）、`-p x`/`-pxxx`、`Authorization`/`Bearer` 及 `sld_live_`/`sld_duty_` 密钥
- 远程终端始终只允许普通操作系统用户权限（硬编码，无配置覆盖）：启动终端（exec 与交互式 WS）前检测 SLDataAPI 进程是否以管理员 / root 运行（Linux/Unix：`geteuid`，回退 `id -u`；Windows：令牌提升、`BUILTIN\Administrators`、`SYSTEM` / `LocalService` / `NetworkService`）；若是或检测失败，返回 HTTP `403`，顶层 `code: "terminal_privileged_process"`（中英文），不派生子进程、不尝试降权，写入 `reason: "privileged_process"` 审计记录；`terminal_enabled: true` 且进程为高权限时插件启用输出控制台告警。建议用专用低权限操作系统账户运行服务器
- 新增提权命令黑名单（尽力而为的纵深防御，不是安全边界）：exec 命令与交互式输入行中以 `sudo` / `sudoedit` / `su` / `doas` / `pkexec` / `runas` / `gsudo` / `gosu` / `run0` 开头（跳过环境变量赋值与 `command` / `exec` / `env` 等前缀）的命令段，以及 `Start-Process ... -Verb RunAs`、`psexec -s` 被拒绝，返回 / 发送 `403` 或 `error` 帧，顶层 `code: "terminal_escalation_blocked"`，审计 `reason: "escalation_blocked"`
- 新增远程终端配置钳制、权限判定、敏感参数脱敏、超时/空闲/寿命到期、会话并发上限与 UTF-8 输出截断的纯逻辑单元测试，更新中英文 README、SECURITY 与本地控制台提示

## 2.6.3 Saluton

SLDataAPI **2.6.3 Saluton**（相对 2.6.2-patch Holiday26），发布日期 **2026-11-15**。以 GitHub **正式版（Latest）**发布，程序集版本 **2.6.3** / **2.6.3.0**，强名称签名（公钥令牌 `3ec73bb20070fa9c`）。本版本主题为接口输出多语言（中文 / 英文）与稳定机器码；默认 `zh-CN` 下既有输出逐字不变，旧版客户端无需改动。本版本按 **14.2.x / LabApi 1.1.7** 编译，不包含任何游戏 15.0 专有内容。

### 多语言（i18n）

- 新增配置项 `language`：`zh-CN`（默认）或 `en`；大小写与首尾空白不敏感，非法值回退 `zh-CN` 并在启动日志告警；在插件启用时读取，修改后需重启服务器或重载插件
- `zh-CN` 下所有 HTTP / WebSocket 输出与 2.6.2-patch 逐字一致：既有字段名、字段顺序、中文文本均不变，新增字段只追加在既有字段之后
- `en` 下本插件生成的文本（回合阶段、核弹状态、阵营 / 角色名、控制面与语音提示、错误信息、控制台提示）输出英文
- 玩家昵称、控制台回显、封禁 / 踢出 / 解封原因、日志内容、第三方插件返回内容等外部内容原样透传，不翻译

### 稳定 code 字段（不随语言变化）

- `get_sl_data` 根对象：`phase_code`（`waiting` / `in_progress` / `ended`）、`warhead_code`（`inactive` / `armed` / `detonating` / `detonated`）
- `get_sl_data` 玩家项：`role_code`（`RoleTypeId` 枚举成员名，如 `Spectator` / `Tutorial` / `NtfCaptain`）、`team_code`（`Team` 枚举成员名，如 `ClassD` / `ChaosInsurgency` / `FoundationForces` / `SCPs` / `Dead` / `OtherAlive`）
- 语音 `/status` 的 speaker 项与 WS `speaker` 帧：`role_code`
- 错误响应顶层 `code`（snake_case）：`timeout` / `symlink_forbidden` / `unauthorized` / `forbidden` / `not_found` / `invalid_argument` / `bad_request` / `method_not_allowed` / `payload_too_large` / `request_header_too_large` / `conflict` / `internal_error` / `not_implemented` / `service_unavailable` / `too_many_requests` / `operation_failed` / `auth_locked` / `token_not_configured` / `empty_response`；既有 `data.code` 机器码（如 `tls_required` / `transport_mismatch` / `holiday_inactive` / `feature_unavailable` / `dummy_limit` 等）原值提升为顶层 `code`
- 所有插件生成的 JSON 根对象新增 `lang`（`zh-CN` / `en`）
- `en` 下错误码推断先还原为中文文本再复用 `zh-CN` 规则，保证中英文 code 一致；错误响应补 `code` 时只在末尾追加，不重新序列化既有字段
- 兼容说明：`zh-CN` 下回合结束仍显示「等待开始」（`phase_code` = `ended`），核弹拉杆已拉起但未倒计时仍显示「未激活」（`warhead_code` = `armed`）

### 其他

- 控制台 `sldataapi` / `sldataapi apikey` 用法提示补充 `language` 与 code 字段说明；README 新增「多语言与稳定 code」章节（中英文）
- 新增本地化与错误码纯逻辑类及回归测试（`zh-CN` 逐字锁定、`en` 输出、全仓中英文文案对 code 一致性扫描、错误码追加不改既有字段），功能测试共 410 项全部通过

### 许可证

- 由 **GPL-3.0-only** 变更为 **Apache-2.0**（允许闭源使用；须保留版权 / SPDX 头、NOTICE，并注明来自 DNTOF/SLDataAPI；禁止删改署名后换皮发布）。语音转发 / 录音仍标注为本项目原创。详见 `LICENSE`、`NOTICE`、README「许可证」。

### English

SLDataAPI **2.6.3 Saluton** (since 2.6.2-patch Holiday26), released **2026-11-15** as the GitHub **Latest** release. Assembly version **2.6.3** / **2.6.3.0**, strong-name signed (public key token `3ec73bb20070fa9c`). Built against **14.2.x / LabApi 1.1.7**; contains no game-15.0-specific content.

- **Language setting**: new `language` config, `zh-CN` (default) or `en`. Invalid values fall back to `zh-CN` with a startup warning. Read when the plugin is enabled; restart the server or reload the plugin after changing it.
- **Backward compatible**: with `zh-CN`, every HTTP / WebSocket output is byte-for-byte identical to 2.6.2-patch (same field names, field order and Chinese text). New fields are only appended after existing ones.
- **English output**: with `en`, plugin-generated text (round phase, warhead status, team / role names, control and voice messages, errors, console hints) is in English. Player nicknames, console output, ban / kick / unban reasons, log contents and third-party plugin responses are passed through unchanged.
- **Stable codes** (independent of language): `phase_code`, `warhead_code` on the `get_sl_data` root; `role_code`, `team_code` on each player (enum member names); `role_code` on voice `/status` speakers and WS `speaker` frames; a top-level snake_case `code` on error responses (existing `data.code` values are promoted unchanged); and `lang` on every plugin-generated JSON root object.
- **Consistent error codes**: in `en`, error-code inference maps the message back to Chinese and reuses the `zh-CN` rules, so codes are identical in both languages. The `code` field is appended without re-serializing existing fields.
- **Compatibility notes**: in `zh-CN`, an ended round still shows 「等待开始」 (`phase_code` = `ended`), and an armed-but-not-counting-down warhead still shows 「未激活」 (`warhead_code` = `armed`).
- **Docs & tests**: console usage hints and README (Chinese and English) document `language` and the code fields. New pure-logic localization / error-code classes with regression tests; all 410 functional tests pass.
- **License**: changed from GPL-3.0-only to Apache-2.0 (attribution required; see `LICENSE`, `NOTICE`).
## 2.6.2-patch Holiday26

SLDataAPI **2.6.2-patch Holiday26**（相对 2.6.2 Holiday26）。版本号仍为 **2.6.2**，仅在 `InformationalVersion` / Release 标签增加 `-patch` 后缀。以 GitHub **正式版（Latest）**发布；原先的 `v2.6.2_Holiday26` 仍保留为上一正式版。本 patch 合入安全加固与 `/control/dummies` 实现，并对正式包恢复强名称签名。

> 说明：程序集 `Version` / `AssemblyVersion` 仍为 2.6.2 / 2.6.2.0。更新检查在同三位版本号下识别 `-patch` 渠道：已运行 2.6.2 正式版（或 2.6.2-preview）的服务器会把 `v2.6.2-patch_Holiday26` 视为更新；已是 `2.6.2-patch` 则不再提示。本 Release 为 GitHub Latest，走 `/releases/latest`。

### 安全加固

- `sldataapi apikey create|revoke|list` 默认仅限本地服务器控制台（与 `cert` 对齐）；RemoteAdmin 面板用户不能创建 / 吊销 / 列出 API Key。远程控制通道拒绝逻辑保持不变
- 自动更新安装前在公钥令牌快筛之外，对下载 DLL 调用 `StrongNameSignatureVerificationEx`（mscoree）强制验签；API 不可用或验签失败则拒绝自动安装（fail-closed）
- **未签名当前构建**可自动引导升级到已验签的正式包（入站须正式令牌 `3ec73bb20070fa9c` + 真验签）；已签名当前仍要求令牌一致并对当前文件验签
- 正式发布包重新使用本机 `key.snk` 强名称签名（公钥令牌 `3ec73bb20070fa9c`）；`key.snk` 不入库
- 本 tag（`v2.6.2-patch_Holiday26`）附件已按上述闸门重签覆盖；版本号与 tag 不变
- 更新检查：同三位版本号下，远端 tag / 当前 `InformationalVersion` 含 `patch` 段时，正式版 → patch 视为更新（镜像 preview → 正式）；已是 patch 则同号不再提示

### 控制面

- `/control/dummies` 由 501 占位改为实现：`spawn` / `list`（只读，不写审计）/ `remove`。同时硬上限 5；超限返回 409 `dummy_limit`；`remove` 缺 target 返回 400，目标不存在返回 404 `dummy_not_found`；目标可为 PlayerId / 昵称 / `all`。`spawn` 支持可选 `nickname`（默认 Dummy，最长 32）与 `role`（RoleTypeId）。游戏版本缺少 `DummyUtils` 时返回 501 `feature_unavailable`，不抛 500

## 2.6.2 Holiday26

SLDataAPI **2.6.2 Holiday26**（相对 2.6.1 Mores）。以 GitHub **正式版**发布。节日相关接口曾于 2026-10-17 以 **2.6.2-preview Holiday26** 预发布（见下方条目）；本正式版包含其全部内容，并新增物品栏 / 糖果 / 设施状态端点、节日自动回退与事件流扩展。游戏公开分支已更新到 **14.2.8**（万圣节版本），本版本按 14.2.8 编译。2.6.1 Mores 与 2.6.2-preview 的更新检查都会提示本版本。

### 自预发布版并入

- `get_sl_data`：`game_version`、`active_holiday`
- `/control/player/data`：`effects`、`temporary_bypass`、`effect_door_permissions`
- `/control/player/effects`：`effect_intensity`（0-255，0 = 关闭）
- 预发布构建在同版本号正式版发布后提示更新

### 控制面

- `/control/player/inventory` 由 501 占位改为实现：`list`（默认，只读）/ `add` / `remove` / `clear`。`add`、`remove` 单次上限 8；弹药类型不走本端点（400 `ammo_not_supported`）；物品栏满返回 409 `inventory_full`。支持 `Lantern`、`MarshmallowItem` 等节日物品，节日未开启时返回 409 `holiday_inactive`
- 新增 `/control/player/candy`：给 SCP-330 糖果（指定 `candy` 或随机），单次上限 6。糖果池跟随游戏当前节日（万圣节 13 种，否则 8 种普通糖果），节日专属糖果在节日未开启时返回 409 `holiday_inactive`
- 新增 `/control/map/status`（只读）：回合统计、LCZ 去污、发电机、核弹（拉杆 / 锁定 / 倒计时）、SCP-914 旋钮、节日状态快照
- `/control/map/facility` 的 `lights` 新增 `color`（`#RGB` / `#RRGGBB` / `#RRGGBBAA` / `reset`）、`flicker_seconds`（0.1-300）与 `scope: "all"`（全部房间）
- `/control/player/data` 新增 `max_health`、`artificial_health` / `max_artificial_health`、`hume_shield` / `max_hume_shield`、`stamina`、`items`、`ammo`、`group`、`godmode`、`noclip`、`bypass`、`overwatch`、`spectating`、`zone`、`is_speaking`、`is_muted`、`is_intercom_muted`、`voice_channel`、`is_dummy`（不含 IP）；`target` 在 UserId 未命中时按 PlayerId / 昵称解析（**不按 IP 匹配**）
- `/control/player/effects` 开启节日效果（如 `MarshmallowEffect` 棉花糖人）前检查节日是否开启，未开启返回 409 `holiday_inactive`；关闭效果（`effect_intensity: 0`）不受限制

### 节日门控

- 节日专属功能运行时判定：以游戏自身的 `IsAvailable` 与当前节日为准，游戏重新开启节日时无需改代码即可用
- 不可用时统一返回 `{"success":false,"message":…,"data":{"code":"holiday_inactive","feature":…,"active_holiday":…,"required":[…]}}`（409）；游戏版本缺少所需类型 / 成员时返回 `feature_unavailable`（501），不抛 500
- 节日相关类型 / 成员按名称反射查找并缓存，未来游戏版本删除或改名时 fail-closed
- 测试辅助（随正式版保留）：环境变量 `SLDATAAPI_HOLIDAY_OVERRIDE`（`None` / `Christmas` / `Halloween` / `AprilFools`）只影响插件的门控判定、只收紧不放宽，用于在节日版本上演练「节日未开启」路径；设置时启动告警

### 事件流（控制 WS）

- 新增低频事件：`player_banned`、`player_kicked`、`player_escaped`、`player_role_changed`、`player_reported`（游戏内举报与插件举报面板）、`wave_respawned`（原始 `faction` + 短名 `team`：`mtf` / `chaos`，其他阵营为原值小写）、`decontamination_started`、`generator_activated`、`scp_terminated`、`warhead_started`、`warhead_stopped`、`warhead_detonated`。事件数据不含 IP

### ACL

- 端点目录：`/control/player/inventory` 改为 `true`（admin 默认获得），新增 `/control/player/candy`（admin 默认获得）；duty 默认均拒绝。`/control/map/status` 属于 `/control/map/`，duty 默认可读
- 旧 `apikey.config` 自动迁移：文件没有 `endpoint_catalog_version`（旧版生成）且 `endpoint_catalog` 中 `/control/player/inventory` 为旧 501 占位值 `false` 时，加载时按 `true` 处理并打一行 info 日志；文件本身不改写，只改这一项（模板与 `endpoints_override` 不动，duty 仍拒绝）。新生成 / 保存的文件写 `endpoint_catalog_version: 2`，此后显式写 `false` 会被尊重

### 测试

- 新增 `tests/SLDataAPI.Features.Tests`：节日门控、反射缓存、新端点入参规则

### 已知限制

- 以下只用假人和控制面在测试服验证，**尚未有真人实测**：`player_escaped`、`generator_activated`、`player_reported`、`player_banned`、`decontamination_started` 事件；带 TemporaryBypass 的真人开门；`is_speaking` / `spectating` / 体力等真人状态字段；灯光颜色的实际观感
- `MarshmallowEffect` 开启时游戏会让玩家丢出全部物品（游戏行为）

## 2.6.2-preview Holiday26

> 历史条目：本预发布版内容已并入 2.6.2 Holiday26 正式版。

SLDataAPI **2.6.2-preview Holiday26**（相对 2.6.1 Mores，含其全部 TLS 改动）。以 GitHub **预发布（Pre-release）** 形式发布，适配游戏 **14.2.8（万圣节测试版，Steam `holiday` 分支）** 新增的两处接口。编译引用 14.2.8 的 `Assembly-CSharp.dll`（无法用 14.2.7 的程序集编译）；设计上在 14.2.7 运行时缺少新成员会自动回落，但未实测。

### 数据口

- `get_sl_data` 新增 `game_version`（游戏版本串）与 `active_holiday`（`None` / `Christmas` / `Halloween` / `AprilFools`）

### 控制面

- `/control/player/data` 新增：
  - `effects`：玩家当前生效的效果（`name` / `intensity` / `duration`（0=无限期）/ `time_left` / `classification` / `door_permissions`）。14.2.8 起读 `PlayerEffectsController.EnabledEffects`，14.2.7 回落为 `AllEffects` 中已启用的项
  - `temporary_bypass`：`active` / `intensity` / `level`（`none` / `scp_override`（强度 1）/ `all`（强度 ≥2））/ `time_left` / `grants_door_access`（本服游戏版本中该效果是否参与开门判定：14.2.8+ 为 `true`）
  - `effect_door_permissions`：所有生效效果提供的开门权限合集（`DoorPermissionFlags`，如 `None` / `ScpOverride` / `All`）
- `/control/player/effects` 新增可选 `effect_intensity`（0-255，默认 1 与旧行为一致；0 = 关闭该效果）。例如 `{"target":"2","effect":"TemporaryBypass","effect_intensity":2,"effect_duration":30}` 给玩家 30 秒全部门权限。ACL 与审计沿用原端点（admin 默认开放、duty 默认拒绝，写入 `control_log`）

> 游戏侧说明：14.2.8 开门判定顺序变为「效果 → 角色 → 手持物品」，任一效果给出足够权限即放行。

### 更新检查

- 预发布构建（`InformationalVersion` 含 `preview` 等标记）在同版本号的正式版发布后也会提示更新（例如 2.6.2-preview → 2.6.2）；正式版构建行为不变

### 已知限制

- 本版本无法针对 14.2.7 编译；14.2.7 回落是运行时设计（缺少新成员时自动回落），未在 14.2.7 服务器上运行实测
- 带 TemporaryBypass 的真人开门未实测（假人无法开门）

## 2.6.1 Mores

SLDataAPI **2.6.1 Mores**（相对 2.6.0 PEAK）。以 GitHub **正式版**发布：2.6.1 曾于 2026-10-04 以 **2.6.1-preview RIDGE** 预发布；本正式版在其两项默认关闭的内测功能之上，加入同端口自签 TLS。2.6.0 PEAK 的更新检查会提示本版本。

> TLS：`tls_mode` 默认 `optional`，同端口同时接受 TLS 与明文，现有明文客户端无需改动。

> 内测功能：两个开关默认 `false`，关闭时新端点一律 404、行为与 2.6.0 PEAK 一致。

### 自签 TLS（同端口，contract v1）

- 新配置 `tls_mode: off | optional | required`（默认 `optional`；非法值按 `optional` 处理并告警）
- 首次启动在 `configs/<port>/SLDataAPI/` 生成自签证书 `sld_tls.pfx` 与随机口令 `sld_tls.pwd`（RSA-2048 / SHA-256 / 约 10 年，`CN=SLDataAPI`）；优先用游戏自带 Mono.Security 生成，失败回退 BouncyCastle（DER + 3DES PKCS#12）；口令与证书文件尽力收紧 ACL（Windows 上实际未收紧，见下方已知限制）。证书损坏时改名 `.bad-<时间>` 后重新生成
- HTTP/WS 主端口与语音端口**同端口**首字节嗅探：`0x16` → TLS（服务端 TLS 1.2 / 1.3，以运行时支持为准；Unity Mono 实际协商 TLS 1.2），否则明文。主端口握手计入 Slowloris 时限并另设 10s 上限；语音端口握手与读取在后台线程进行，主线程只做非阻塞收发（发送前仍有可写性检查）
- 启动横幅 `TLS: <mode>, SHA-256 <指纹>`（DER 的 SHA-256，大写十六进制冒号分隔）
- 控制 WS / 语音 WS `hello` 增加 `tls`（本连接是否加密）与 `cert_fingerprint`（`off` 时为 `null`）
- `tls_mode: required`：明文 HTTP 与明文 WS（控制 + 语音）返回 `426`，`data.code = "tls_required"`
- `tls_mode: off`：不生成/加载证书，行为与此前一致
- 新命令 `sldataapi cert show` / `sldataapi cert regen`（仅服务器本地控制台；RemoteAdmin 与远程控制通道均拒绝）。`regen` 热替换证书（仅对新连接生效），提示已固定指纹的客户端须重新确认，并写入控制审计日志
- 修复：语音端口未完成握手的连接超时改用真实时钟——服务器处于 idle mode 时 `Time.time` 停滞，原先静默连接可无限期占用 pending 名额

#### TLS 已知限制

- Windows 上 `sld_tls.pfx` / `sld_tls.pwd` 的 ACL 实际未收紧（沿用目录继承权限），请自行限制配置目录的访问
- `required` 模式的 `426` 响应未带 `Upgrade` 头
- `cert show|regen` 在 RemoteAdmin / 远程通道被拒绝的逻辑尚未在运行时实测
- 游戏自带 Mono 实际只协商 TLS 1.2

### 适配插件写操作（`beta_adapted_plugin_actions`）

- 新增 `PluginEndpointRegistry.TryRegisterActions(id, actions, out error)`：已 `TryRegister` 的插件可追加写 / 动作路由（每插件 ≤16，请求体 ≤64KB）；`TryRegister` 签名不变，只读插件无需改动
- 控制面 `POST /control/adapted/<plugin_id>/<action>`（HTTP 与 WS `call` 同一路由）；处理器在主线程执行，超时 3s；`AdaptedActionException` → 4xx
- ACL：新键 `/control/adapted/` **默认拒绝**，admin / duty / `all_control_true` 均不自动授予，须 `endpoints_override` 显式放开（可按插件 `"/control/adapted/<id>/": true`）
- 一律按写操作计，全部写入 `control_log`
- 开关打开时 `/plugins/adapted` 与 `get_sl_data.adapted_plugins[*]` 额外列出 `actions`；内置探测包装（SLPlayer / OmegaWarhead）不可追加动作
- 示例插件 `examples/AdaptedPluginSample` 增加 `echo` / `bump` 动作（旧版 SLDataAPI 下自动降级只读）

### FileRoot 的 WS 适配（`beta_file_root_ws`）

- `files/list|read|write` 本就可经 WS `call` 使用；受限于单条消息上限（WS 256KB / HTTP 64KB），大文件读写不可行
- 新增 `/control/files/stat`、`/control/files/read_chunk`（offset/length，base64，单块 ≤160KB，offset 0 附整文件 sha256）、`/control/files/write_chunk`（分块上传会话：连续 offset、整体 ≤512KB、120s 过期、每调用方 ≤2 个；`final` 时可校验 sha256，原子替换写入）
- 与原文件端点同一 ACL 键 `/control/files/`（默认拒绝）、同一 `file_root` 沙箱与写入防线；`write_chunk` 写入审计（块数据只记长度）
- WS `hello` 增加 `beta` 数组（`adapted_actions` / `file_chunks`）

### 安全加固（不受开关影响）

- FileRoot 沙箱拒绝路径中的符号链接 / junction（reparse point），防止经链接逃逸出 `file_root`；对全部文件端点（`files/list|read|write` 及新增分块端点）生效

### 修复

- 适配插件动作注册日志不再附带依赖加载顺序的「未开启」提示（适配插件可能先于 SLDataAPI 启用；discovery 实时读取开关，原提示会误导）

### 许可证 / 文档

- 全部源码文件加 SPDX 头（`GPL-3.0-only`，`Copyright (C) 2026 DNT_OF`）；新增双语 `NOTICE`；README 增加许可证说明；`SLDataAPI.csproj` 补充 `Authors` / `Copyright` / `PackageLicenseExpression`
- README 按 2.6.0 PEAK 重写，恢复 Harmony / Newtonsoft 依赖下载链接并修正库来源链接格式
- 版本号 2.6.1（`InformationalVersion` `2.6.1 Mores`）；示例插件 `AdaptedPluginSample` 1.1.0

## 2.6.0 PEAK

SLDataAPI **2.6.0 PEAK**。自 `preview/v2.6.0-DevOnly` 合入 `main`；产品版本是 2.6.0。

### 相对 2.5.5 Nexus

- 控制面 / 语音 / 控制 WS 走 **API Key**（`apikey.config`，仅指纹）；`control_token` **已废弃**（启动警告后忽略）
- 控制路径与 RemoteAdmin 对齐；旧路径别名已移除
- `/control/broadcast`（全服屏幕广播）与 `/control/staffchat`（RA 管理聊天）已实现；admin 默认开放，duty 默认拒绝
- 适配插件发现：`GET /plugins/adapted` + `get_sl_data.adapted_plugins`
- 语音定稿 zip 可选 WebDAV 自动上传（默认关，**仅 https://**）
- 更新检查：启动 + 默认 72h 静默复查同一 GitHub Releases 通道
- 安全加固（含 PR #10）：`verify_token` fail-closed、远程 `sldataapi`/`slda` 硬拒绝、API Key 一次性文件交付、无确认窗口

### 鉴权要点

- 数据口：`verify_token`；优先 `Authorization: Bearer` / `X-SLDataAPI-Token`。`?token=` 仍兼容但已弃用
- 控制面 / 语音：API Key 头；不再接受 `X-Control-Token`、控制面 `?token=` / `?key=`
- 出厂默认 `your_secret_token` **不能当有效口令**（fail-closed 关闭数据口）
