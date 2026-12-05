<div align="center">

# SLDataAPI

**把你的 SCP:SL 服务器变成一个可编程的平台**

LabAPI 原生插件 · 数据查询 · 远程控制 · 实时事件流 · 语音转发与录音取证

[![Release](https://img.shields.io/github/v/release/DNTOF/SLDataAPI?style=flat-square&label=release&color=2ea44f)](https://github.com/DNTOF/SLDataAPI/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/DNTOF/SLDataAPI/total?style=flat-square&color=blue)](https://github.com/DNTOF/SLDataAPI/releases)
[![Tests](https://img.shields.io/github/actions/workflow/status/DNTOF/SLDataAPI/functional-tests.yml?branch=main&style=flat-square&label=tests)](https://github.com/DNTOF/SLDataAPI/actions/workflows/functional-tests.yml)
[![License](https://img.shields.io/badge/license-Apache--2.0-orange?style=flat-square)](LICENSE)
<br>
[![SCP:SL](https://img.shields.io/badge/SCP%3ASL-14.2.8-c0392b?style=flat-square)](https://scpslgame.com/)
[![LabAPI](https://img.shields.io/badge/LabAPI-native-8e44ad?style=flat-square)](https://github.com/northwood-studios/LabAPI)
[![.NET Framework](https://img.shields.io/badge/.NET%20Framework-4.8-512bd4?style=flat-square)](https://dotnet.microsoft.com/)
![QQ 群](https://img.shields.io/badge/QQ%20群-984840871-12b7f5?style=flat-square)

[快速开始](#-快速开始) · [功能一览](#-功能一览) · [配置](#-配置) · [鉴权与安全](#-鉴权与安全) · [接口](#-接口速览) · [Wiki](https://github.com/DNTOF/SLDataAPI/wiki) · [Q&A](https://github.com/DNTOF/SLDataAPI/wiki/Q%26A)

</div>

<br>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/sldataapi-overview-dark.svg">
  <img src="docs/assets/sldataapi-overview-light.svg" alt="SLDataAPI 架构总览：SCP:SL 服务器（LabAPI）→ SLDataAPI 核心（数据快照、远程控制、事件流、语音转发、录音取证、审计日志）→ :8081 HTTP / WS、:8082 语音 WS，同端口可选自签 TLS → SLConsole、Foundation Console、AstrBot 与自定义集成" width="100%">
</picture>

<br>

<div align="center">

| **40+** | **19** | **48 kHz** | **1** | **1200+** |
|:---:|:---:|:---:|:---:|:---:|
| 控制端点 | 实时事件类型 | 全频道语音转发 | 端口同时承载 HTTP / WS / TLS | 自动化回归用例 |

</div>

## ✨ 为什么选择 SLDataAPI

<table>
<tr>
<td width="33%" valign="top">

### 📊 数据一手掌握
一个请求拿到人数、回合、核弹、玩家 SteamID 与坐标、游戏版本、当前节日，机器人和面板直接用。

</td>
<td width="33%" valign="top">

### 🎮 远程全面掌控
玩家、物品栏、回合、地图、CASSIE、封禁、控制台、文件……40+ 端点覆盖日常运维，HTTP 或 WebSocket 任选。

</td>
<td width="33%" valign="top">

### ⚡ 事件实时推送
回合、进出、死亡、逃脱、核弹、重生波次、SCP 收容……19 种游戏事件经 WebSocket 实时推送。

</td>
</tr>
<tr>
<td width="33%" valign="top">

### 🎙️ 语音转发与取证
全频道 48 kHz PCM 实时转发；按玩家分轨 WAV 与说话人索引按局归档，服务端可按需混音，也可自动上传到 WebDAV。

</td>
<td width="33%" valign="top">

### 🔐 安全默认开启
API Key 分级授权、仅存指纹；弱口令 fail-closed；同端口自签 TLS + 指纹固定；侵入性操作全程审计。

</td>
<td width="33%" valign="top">

### 🧩 开放可扩展
其它插件可注册为「适配插件」，通过 SLDataAPI 对外暴露状态与操作，无需自建 HTTP 服务。

</td>
</tr>
</table>

## 📦 功能一览

| 模块 | 能力 |
|------|------|
| **数据查询** | `GET /get_sl_data`：人数、回合、核弹、玩家（SteamID / 坐标）、`game_version` / `active_holiday`、DNT_OF 插件状态；`GET /plugins/adapted` 发现适配插件 |
| **控制面** | `/control/*`：玩家 / 物品栏 / 管理 / 回合 / 地图（设施状态快照、灯光颜色、布局导出）/ CASSIE / 全服广播 / 管理聊天 / 控制台 / 插件 / 文件 / 日志（含 `/control/logs/status` 空间告警）/ 举报 / 假人；可选危险区 `/control/danger/*`（默认关，仅唯一 `root` Key + SLDataAPI 原生 TLS，含无沙箱全文件系统（可续传上传）、全量审计、远程终端、插件安装、录音读取与回合回放）；`/control/player/data` 含生命、护盾、体力、物品、弹药、当前效果与 TemporaryBypass 开门权限 |
| **事件流** | 控制 WS 订阅：回合开始 / 结束、进出、死亡、角色变化、逃脱、封禁 / 踢出、重生波次、核弹、去污、发电机、SCP 收容播报、举报等；并自动向有权限会话推送 `logs.size_warning` 日志空间告警事件 |
| **节日玩法** | 万圣节糖果 / 棉花糖人 / 节日物品：跟随游戏当前节日自动启用，未开启时返回结构化 `409 holiday_inactive`，无需改代码 |
| **语音转发** | 独立端口 WebSocket，全频道 48 kHz PCM（SPY） |
| **语音录音** | 按玩家分轨 48 kHz 原始语音 WAV（`player_<track_id>.wav`）+ `speakers.json` v2 说话人索引与放置锚点 + 打包 zip，支持服务端按需确定性混音与独奏/静音（`include`/`exclude`），按局保留并受非 root 守卫保护；可选 WebDAV（仅 https）自动上传定稿 zip |
| **回合回放（beta）** | 默认关闭（`beta_round_replay`），独立于语音；200 ms 采样坐标/朝向/房间（5000 ms 关键帧 + 增量帧），后台原子打包 `<id>.sldreplay.zip` 存于 `Replays/`，读取仅限危险区 `root` + 原生 TLS + `danger_replays_enabled` |
| **举报** | Esc 服务器设置面板 + `/control/reports`（默认关） |
| **审计** | 侵入性常规控制操作写入 `control_log.json`（默认开，记录远端 IP）；全部危险区调用及已鉴权 403 门控拒绝写入独立的受保护 `danger-audit.log`（JSONL，绝不混入 `control_log.json`）；`/control/audit/list` 仅返回常规控制审计并按角色区分 `scope: "self" | "all"`（`admin`/`duty` 仅看自己且不含 IP，`root` 看全量并含 IP） |
| **自动更新** | 启动时 + 每 72 小时静默检查 GitHub Releases；仅安装经强名称验签的正式包 |

## 🚀 快速开始

### 1. 准备依赖

插件运行时需要两个程序集，放入所有端口共享的全局依赖目录：

```text
%AppData%/SCP Secret Laboratory/LabAPI/dependencies/global/0Harmony.dll
%AppData%/SCP Secret Laboratory/LabAPI/dependencies/global/Newtonsoft.Json.dll
```

| 依赖 | 版本 | 获取 | 缺失现象 |
|------|------|------|----------|
| `0Harmony.dll` | 2.3.x（建议与 LabAPI 自带一致） | [Harmony Releases](https://github.com/pardeike/Harmony/releases)（选 **net472**） | 插件加载失败 / 事件补丁不生效 |
| `Newtonsoft.Json.dll` | 13.0.x（程序集版本 13.0.0.0） | [NuGet](https://www.nuget.org/packages/Newtonsoft.Json) | 插件加载失败 / 启动即崩 |

### 2. 安装插件

1. 从 [**最新 Release**](https://github.com/DNTOF/SLDataAPI/releases/latest) 下载 `SLDataAPI.dll`（或自行构建，见 [Building](https://github.com/DNTOF/SLDataAPI/wiki/Building)）
2. 放入 `%AppData%/SCP Secret Laboratory/LabAPI/plugins/global/`
3. 启动服务器，自动生成配置文件

### 3. 完成初始化

1. **把 `verify_token` 改成强随机值**，然后重启
2. 需要控制面时，在本地控制台执行 `sldataapi apikey create <id> admin`（或 `duty`）
3. 防火墙按需放行 `http_port`（启用语音时还有 `voice_port`）

### 4. 发出第一个请求

```bash
curl -H "Authorization: Bearer <verify_token>" http://<host>:8081/get_sl_data
```

> [!TIP]
> **升级前**请备份 `config.yml` 与 `apikey.config`。从旧版 `control_token` 鉴权升级时，控制端需改用 API Key，路径改为 RA 对齐分组，对照表见 Wiki [HTTP-API](https://github.com/DNTOF/SLDataAPI/wiki/HTTP-API)。

## 🔧 配置

路径：`LabAPI/configs/<端口或 global>/SLDataAPI/config.yml`（键名 **snake_case**）。

<details>
<summary><b>展开查看常用配置项</b></summary>

```yaml
debug: false
developer_mode: false               # 开发者模式：启动横幅输出完整细节（TLS 指纹/全部路径/限额）并恢复逐连接 INFO；默认关，仅输出紧凑横幅
language: "zh-CN"                   # zh-CN（默认）| en：接口文本语言；zh-CN 下既有输出逐字不变
verify_token: "your_secret_token"   # 必须改成强随机值；默认/弱口令会 fail-closed 关闭数据口
http_port: 8081
push_interval_seconds: 8
tls_mode: optional                  # off | optional | required：同端口自签 TLS

control_enabled: false              # 关则所有 /control/* → 404
control_transport: http             # http | ws（硬互斥）
# control_token 已废弃：写了也会被忽略并警告

auto_update_check: true             # 启动 + 默认 72h 静默复查 GitHub Releases
auto_update_install: true           # 仅稳定正式包；入站须正式强签名验签；未签名当前可引导升级
# auto_update_check_interval_hours: 72

voice_enabled: false
voice_port: 8082
voice_record_enabled: false
voice_record_max_rounds: 10         # 最多保留局数（≤0 不清理；按局整组清理 zip/玩家音轨/speakers.json）

webdav_upload_enabled: false        # 定稿 zip 自动上传（默认关）
webdav_url: ""                      # 仅 https:// 目录 URL，或含 {filename} 的模板
webdav_username: ""
webdav_password: ""

report_enabled: false
control_log_enabled: true
# apikey_copy_to_clipboard: false   # Windows 创建 Key 后是否复制剪贴板（默认关）

beta_round_replay: false            # [内测] 回合移动回放录制（默认关，独立于语音）
beta_replay_max_rounds: 5           # [内测] 回放最多保留局数（≤0 取 5，钳制 1..50）
beta_replay_max_frame_bytes: 33554432 # [内测] 单局回放未压缩 frames.jsonl 上限（32 MiB，钳制 1 MiB..512 MiB）

danger_zone_enabled: false          # 危险区总开关（高危，默认关；仅限唯一 root Key + SLDataAPI 原生 TLS）
danger_files_enabled: false         # 危险区文件子开关（默认关；需 danger_zone_enabled=true）
danger_terminal_enabled: false      # 危险区终端子开关（默认关；需 danger_zone_enabled=true）
danger_recordings_enabled: false    # 危险区录音只读/流式子开关（默认关；需 danger_zone_enabled=true）
danger_plugins_enabled: false       # 危险区插件管理子开关（默认关；需 danger_zone_enabled=true）
danger_replays_enabled: false       # 危险区回放子开关（默认关；需 danger_zone_enabled=true）
terminal_shell: ""                  # 空 = OS 默认（Windows: cmd.exe；Linux: /bin/bash 或 /bin/sh）
terminal_encoding: auto             # 终端输出/输入编码：auto（Windows=OEM 代码页，如简中 936/GBK；其他系统=UTF-8）| oem | ansi | utf-8 | 代码页号/名称
terminal_working_directory: ""      # 空 = 服务器当前工作目录
terminal_exec_timeout_seconds: 30   # 单次 exec 超时上限（秒）
terminal_idle_timeout_seconds: 300  # WS 交互终端无输入空闲超时（秒）
terminal_max_session_seconds: 1800  # WS 交互终端单会话最长存活（秒）
terminal_max_sessions: 2            # 终端最大并发进程数（单次 exec 与 WS 交互会话共用）
terminal_max_output_bytes: 1048576  # 单次 exec / 单会话累计输出字节上限（1 MiB；WS 触顶自动以 output_limit 关闭）
terminal_audit_log: ""              # 空 = 配置目录下 terminal-audit.log（JSON Lines）
danger_audit_log: ""                # 空 = 配置目录下 danger-audit.log（JSON Lines；受保护，仅 root 危险区可读）
danger_audit_max_records: 100000    # 危险区审计最大保留条数（≤0 取默认，上限 10000000；超上限 10% 以上时原子裁剪）
danger_max_whole_file_bytes: 8388608 # 危险区整文件 read/write 上限（8 MiB，钳制 1 KiB..256 MiB；超限 413 danger_file_too_large）
danger_max_chunk_bytes: 4194304     # 危险区分块 read_chunk/write_chunk 单块上限（4 MiB，钳制 1 KiB..64 MiB；超限 413 danger_chunk_too_large）
danger_max_body_bytes: 16777216     # 危险区 files/write* 与 plugins/upload_chunk HTTP 请求体上限（16 MiB，钳制 64 KiB..512 MiB；超限 413 payload_too_large）
danger_recording_chunk_bytes: 4194304 # 危险区录音 read_chunk 单块上限（4 MiB，钳制 64 KiB..16 MiB；超限 413 danger_chunk_too_large）
danger_plugin_max_bytes: 16777216   # 危险区插件上传单个 DLL 总大小上限（16 MiB，钳制 64 KiB..64 MiB；超限 413 plugin_too_large）
danger_upload_part_max_age_hours: 24 # 遗弃 .sldpart 与过期插件暂存 .dll 最大保留小时数（默认 24，≤0 取 24，钳制 1..8760；按最后写入时间）

log_summary_interval_minutes: 5        # 控制通道建立汇总行的最小间隔（分钟；≤0 取 5）
log_throttle_seconds: 60            # 同一 IP + 同一错误码的重复 WARN 节流窗口（秒；0 = 不节流）

log_warn_total_bytes: 1073741824    # 单分类日志总字节告警阈值（默认 1 GiB，严格大于触发 logs_too_large）
log_warn_file_bytes: 104857600      # 单分类单个日志文件字节告警阈值（默认 100 MiB，严格大于触发 logs_file_too_large）
log_warn_file_count: 1000           # 单分类日志文件数告警阈值（默认 1000，严格大于触发 logs_too_many_files）
```

</details>

完整字段、YAML 常见坑、token 写法见 Wiki [Configuration](https://github.com/DNTOF/SLDataAPI/wiki/Configuration)。

### 配置热重载、日志降噪与启动横幅 / Hot reload, log noise & startup banner

- **热重载**：修改 `config.yml` 后执行 `labapi reload configs`，下列设置**立即生效**（HTTP、`/ws/control`、终端、危险区门控都按“当前”配置判定，不再停留在启动时的旧值）：`danger_*` 总/子开关与各上限、`terminal_*`（含 `terminal_encoding`）、`beta_adapted_plugin_actions`、`language`、`developer_mode`、日志降噪参数等。日志会列出“立即生效 N 项”与“需要重启 N 项”的键名（只列键名，不输出值）。
- **仅重启生效**（热重载后仍按启动值运行，并以 WARN 提示）：监听端口与 TLS（`http_port`、`tls_mode`）、`control_transport`、`push_interval_seconds`、语音服务与录音（`voice_*`）、回放录制（`beta_round_replay`、`beta_replay_*`）、WebDAV（`webdav_*`）、上报与控制日志存储（`report_*`、`control_log_*`）、`danger_audit_log` / `danger_audit_max_records`、`log_directory`、自动更新开关（`auto_update_*`）。
- **日志降噪**：每条控制通道连接不再各打一行 INFO（审计与 `control_log` 仍逐条完整记录）；改为每 `log_summary_interval_minutes` 分钟一条汇总，外加“同一 IP 每小时首次出现”一行；同一 IP + 同一错误码的重复鉴权/门控 WARN 在 `log_throttle_seconds` 内只输出一次，下一条带“已抑制 N 条相同告警”。开启 `developer_mode` 恢复逐连接 INFO。
- **启动横幅**：启动完成后输出一个 70 列的 `=` 矩形框，按显示宽度（中日韩字符计 2 列）对齐，每行一次日志调用；长值自动换到缩进续行，绝不截断或省略号；每个事实只出现一次。默认模式把相关事实压缩到很少几行（端口/传输/TLS、语音/录音/回放、危险区与子开关、内测），内测与 API Key 数量写进框内，危险区终端最多保留一条短 WARN；`developer_mode: true` 输出带标签的完整详情框（指纹、全部路径与限额）。
- English: `labapi reload configs` applies danger gates, terminal settings, language, `developer_mode` and log-noise knobs immediately; ports/TLS, transport, voice, replay, WebDAV, report/control-log storage, audit paths and auto-update switches stay restart-only and are listed in a WARN (key names only). Per-connection control-channel INFO is replaced by a rate-limited summary plus a first-seen-per-IP line, and repeated identical WARNs per IP+code are throttled with a suppressed count (`developer_mode: true` restores per-connection INFO). The startup banner is a fixed 70-column `=` frame aligned by display width (CJK = 2 columns); long values wrap and are never truncated; the default packs related facts onto a few lines (ports/TLS, voice/record/replay, danger zone, beta), folds the beta note and API Key count into the frame, and keeps at most one short WARN for the danger terminal; `developer_mode: true` keeps the full labeled block (fingerprint, all paths and limits).
### 多语言与稳定 code / Language & stable codes

- `language`：`"zh-CN"`（默认）或 `"en"`。非法值回退 `zh-CN` 并在启动日志告警。仅影响插件生成的 HTTP / WebSocket 文本；玩家昵称、控制台回显、封禁 / 踢出 / 解封原因等外部内容原样透传。
- 稳定 code 与语言无关（`language` 切换时值不变）。错误文本经 `Localization.T/F` 生成时，en 结果会在有界缓存中记录“英文结果 → 中文结果”映射；`error.code` 推断先还原成中文文本，再复用 zh-CN 的同一套规则，zh-CN 路径与既有结果完全一致：
  - `role_code`：`RoleTypeId` 枚举成员名（如 `Spectator` / `Tutorial` / `NtfCaptain`）
  - `team_code`：`Team` 枚举成员名（如 `ClassD` / `ChaosInsurgency` / `FoundationForces` / `SCPs` / `Dead` / `OtherAlive`）
  - `phase_code`：`waiting` / `in_progress` / `ended`
  - `warhead_code`：`inactive` / `armed` / `detonating` / `detonated`
  - `error.code`（控制面错误对象的 `code` 字段）：snake_case，至少包含 `timeout` / `symlink_forbidden` / `unauthorized` / `forbidden` / `not_found` / `invalid_argument`
- 所有插件生成的 JSON 根对象新增 `lang`（`"zh-CN"` / `"en"`）。新字段只追加在既有字段之后。
- English: set `language: "en"` to switch plugin-generated HTTP/WebSocket text to English. Stable codes and `lang` do not change with language; player nicknames, console output, and ban/kick/revoke reasons are passed through unchanged.

## 🔐 鉴权与安全

| 通道 | 凭据 | 存放位置 |
|------|------|----------|
| `GET /get_sl_data`、`GET /plugins/adapted` | `verify_token`（`Authorization: Bearer` / `X-SLDataAPI-Token`；`?token=` 兼容但已弃用） | `config.yml` |
| `/control/*`、控制 WS、语音口 | **API Key** | `apikey.config`（同配置目录，仅存指纹） |

控制面请求头（二选一）。`X-Control-Token`、控制面 URL 中的 `?token=` / `?key=` 均**不再接受**。

```http
Authorization: Bearer <api_key>
X-SLDataAPI-Key: <api_key>
```

### API Key 管理 / API Key Management

```text
sldataapi apikey create <id> <duty|admin> [note]
sldataapi apikey create-root [note]
sldataapi apikey list
sldataapi apikey revoke <id>
sldataapi factory-reset
sldataapi factory-reset confirm <code> ERASE
```

- **仅限本地控制台（LocalAdmin）/ Local console only**：`apikey`、`cert`、`factory-reset` 均仅限服务器本地控制台（`ServerConsoleSender`）；RemoteAdmin 与远程控制通道一律拒绝，`sldataapi` / `slda` 经 `/control/console/command`（HTTP 与 WS）同样拒绝。
- **一次性交付 / One-time delivery**：`create` 与 `create-root` 成功后明文写入配置目录的 `apikey_once_<id>.txt`（root 为 `apikey_once_root.txt`），命令只返回文件路径，不回显密钥、不写日志；文件约 **5 分钟后自动删除**，请尽快存入密码管理器。
- **分级角色 / Roles**：
  - `duty`（前缀 `sld_duty_`）：偏只读，默认授予 `/control/logs`、`/control/logs/status`（只读）等，不授予 `/control/audit/list`、广播、管理聊天。
  - `admin`（前缀 `sld_live_`）：按端点目录授权，控制台 / 插件 / 文件 / 适配插件写操作默认关闭，需通过 `endpoints_override` 单独放开。
  - `root`（前缀 `sld_root_`，固定 id `root`，固定模板 `root`）：**每台服务器唯一**。只能通过本地控制台 `sldataapi apikey create-root [note]` 创建；二次创建返回 `root_key_exists`；**永久锁定**，禁止 `revoke` / 轮换 / 重建 / 修改（返回 `root_key_locked`），也不能通过普通 `create` 创建或占用 `id=root`；`apikey.config` 的 `templates` 段禁止重定义 `root`，且忽略任何 `endpoints_override`；`root` 固定放行所有常规控制面 ACL。若加载 `apikey.config` 时发现多于一条 `root` 记录则 **fail-closed**：所有 `root` 记录均拒绝鉴权，并在错误日志中提示执行 `sldataapi factory-reset`。`apikey list` 展示全部 Key（含 `root`）的 id、template、created 与指纹前缀（不含明文）。
  - *English*: Each server allows at most one `root` key (`id: root`, `template: root`, prefix `sld_root_`), created solely via `sldataapi apikey create-root [note]` on the local server console. A second creation fails with `root_key_exists`. The `root` key is permanently locked: revoking, rotating, editing, or creating via normal `create` fails with `root_key_locked`. Its permissions are fixed (all normal control ACLs pass, ignoring `templates` and `endpoints_override`). If more than one `root` record exists when loading `apikey.config`, SLDataAPI fails closed (none of the root records authenticate) and logs an error instructing the operator to run `sldataapi factory-reset`.
- **审计变更（`admin` 破坏性变更）/ Audit Breaking Change for `admin`**：
  - 控制审计日志 `control_log.json` 新增 `ip` 字段记录请求远端 IP（HTTP 与 WS 均记录）。
  - `POST /control/audit/list` 仅返回常规控制审计（绝不包含危险区或终端审计条目），并按调用者角色返回 `data.scope`（`"self"` 或 `"all"`）：**`duty` 与 `admin` 只能看到自己的操作条目（`actor == 自身 key id`，`scope: "self"`），且响应省略 `ip` 字段**；仅 `root` 可查看全量条目（`scope: "all"`）并包含 `ip` 字段。
  - *English (BREAKING for `admin`)*: Control audit entries now record the remote `ip`. `POST /control/audit/list` only ever returns control audit entries (never danger or terminal audit entries) and includes `data.scope: "self" | "all"`: both `duty` and `admin` see **only their own entries** (`scope: "self"`) and the `ip` field is omitted; only `root` sees all entries (`scope: "all"`) with `ip` included.
- **出厂重置（仅本地控制台）/ Factory Reset (Local Console Only)**：
  - 唯一清除或重建已锁定 `root` Key 的方式是本地控制台双步确认：`sldataapi factory-reset` 会先列出将删除的文件清单与将保留的审计文件清单，并签发 120 秒有效的 6 位随机确认码；随后执行 `sldataapi factory-reset confirm <code> ERASE` 才会执行清空。错误或过期的确认码一律拒绝且不删除任何文件。
  - **清空**：SLDataAPI 配置与数据目录下的全部状态与配置文件（`apikey.config` 含 `root`、自签 TLS 证书与密码 `sld_tls.pfx`/`sld_tls.pwd`、`reports.json`、`update_check_state.json`、`danger-upload-index.json`、插件暂存目录 `danger-plugin-staging/`、缓存、以及插件 `config.yml`，重启后按默认值重新生成）。注意：`danger-upload-index.json` 不在保留清单中，重置后磁盘上尚未完成的 `.sldpart` 会成为孤儿文件，需后续手动通过 `upload_abort` 或 `files/delete` 删除；LabAPI / EXILED 插件目录中已安装的插件绝不会被出厂重置触碰。
  - **保留**：控制审计日志、终端审计日志与危险区审计日志（含 `danger-audit*` 及自定义 `terminal_audit_log` / `danger_audit_log` 路径）；语音录音与回放（`VoiceRecords` / `Replays` / `voice_round_*` / `replay_round_*`）属于用户数据，原样保留不触碰。清空后自动调用 LabAPI `Server.Restart()` 重启服务器。无任何 HTTP/WS 端点。
  - *English*: Factory reset is local-console-only with two-step confirmation (`sldataapi factory-reset` lists exact delete/keep paths and issues a 6-character code valid for 120s; `sldataapi factory-reset confirm <code> ERASE` executes it; wrong/expired codes delete nothing). It wipes all SLDataAPI state and config files (including `apikey.config` / `root`, generated TLS cert/password, reports, `danger-upload-index.json`, `danger-plugin-staging/`, caches, and plugin `config.yml`), **keeps** control, terminal, and danger audit logs (including `danger-audit*` and custom `terminal_audit_log` / `danger_audit_log` paths), and **keeps** recordings and replays untouched as user data (`VoiceRecords` / `Replays` / `voice_round_*` / `replay_round_*`), then restarts the server via LabAPI. Installed plugins in LabAPI/EXILED plugin directories are never touched. Note: `danger-upload-index.json` is deleted rather than kept, so any unfinished `.sldpart` files become orphans and must be removed manually via `upload_abort` or `files/delete`. No HTTP/WS endpoint exists.
- 权限插件收窄 RemoteAdmin 时，仍建议同时拒绝 `sldataapi` / `slda` 的其它子命令。

### 同端口自签 TLS

| `tls_mode` | 行为 |
|------------|------|
| `optional`（默认） | 主端口与语音端口**同端口**同时接受 TLS 与明文：首字节为 TLS 握手（`0x16`）走 TLS 1.2，否则按明文处理 |
| `required` | 明文 HTTP、明文控制 WS / 语音 WS 一律返回 `426`，`data.code = "tls_required"` |
| `off` | 不生成 / 加载证书，行为与旧版一致 |

- 首次启动在配置目录生成 `sld_tls.pfx` 与随机口令文件 `sld_tls.pwd`（RSA-2048 / SHA-256 / 约 10 年，`CN=SLDataAPI`）。Windows 上文件权限暂未收紧，请自行限制配置目录访问。
- 启动日志打印 `TLS: <mode>, SHA-256 <指纹>`，客户端应**固定（pin）该指纹**，而不是信任 CA。
- 控制 WS 与语音 WS 的 `hello` 消息带有 `tls`（本连接是否加密）与 `cert_fingerprint`（`tls_mode: off` 时为 `null`）。

```text
sldataapi cert show     # 查看模式 / 指纹 / 有效期
sldataapi cert regen    # 重新生成并热替换（仅对新连接生效；已 pin 的客户端须重新确认指纹）
```

`cert` 子命令同样**仅限本地控制台**，`regen` 会写入控制审计日志。

## 🔌 接口速览

| 类型 | 地址 |
|------|------|
| 数据 | `GET http://<host>:8081/get_sl_data` + `Authorization: Bearer <verify_token>` |
| 控制 HTTP | `POST http://<host>:8081/control/...` + API Key 头 |
| 控制 WS | `ws://<host>:8081/control` + 握手 API Key 头（`control_transport: ws`） |
| 日志空间状态 | `POST /control/logs/status`（只读，`duty`/`admin`/`root` 均可）· WS 事件 `logs.size_warning` |
| 危险区（仅原生 TLS + `root`） | `POST https://<host>:8081/control/danger/{files/*,audit/*,terminal/exec}` · `wss://<host>:8081/control/danger/terminal/ws`（`danger_zone_enabled: true`） |
| 语音 | `ws://<host>:8082/ws` · `GET :8082/status` + API Key |
| TLS | 以上均可同端口改用 `https://` / `wss://`（`tls_mode` 非 `off`；自签证书，按指纹固定） |

<details>
<summary><b>示例：全服广播</b></summary>

```http
POST /control/broadcast
Authorization: Bearer <admin_key>
Content-Type: application/json

{"message":"服务器将于 5 分钟后重启","duration_seconds":10}
```

</details>

<details>
<summary><b>示例：假人管理 <code>/control/dummies</code>（admin）</b></summary>

```http
POST /control/dummies
Authorization: Bearer <admin_key>
Content-Type: application/json

{"action":"spawn","nickname":"Bot","role":"ClassD"}
```

`action` 可选 `spawn` | `list` | `remove`；同时最多 5 个；`remove` 的 `target` 为假人 PlayerId / 昵称，或 `all`。

</details>

📚 完整文档：[HTTP-API](https://github.com/DNTOF/SLDataAPI/wiki/HTTP-API)（端点表与 curl 示例）· [WS-Control-Protocol](https://github.com/DNTOF/SLDataAPI/wiki/WS-Control-Protocol) · [Voice-Forwarding](https://github.com/DNTOF/SLDataAPI/wiki/Voice-Forwarding)

### 危险区（默认关闭，仅 `root` Key + 原生 TLS）/ Danger Zone (Opt-in, `root` Key + Native TLS Only)

> [!CAUTION]
> **高危权限警告 / Security Warning**
> - 开启 `danger_zone_enabled: true` 后，持有唯一 `root` API Key 且经 **SLDataAPI 原生 TLS** 直连的调用方拥有：**无沙箱全文件系统读写删移、全量合并审计检索/导出、以及无限制远程系统终端（以游戏服务器进程当前操作系统权限运行，不再做宿主提权限制或命令黑名单拦截）**。
> - **原 `/control/terminal/exec`、`/control/terminal/ws` 与 `terminal_enabled` 已彻底移除**，终端现统一归入危险区 `/control/danger/terminal/*`，并需额外开启子开关 `danger_terminal_enabled: true`（文件功能同理需 `danger_files_enabled: true`）。
> - **非必要请保持默认关闭（`danger_zone_enabled: false`）**；反向代理终止 TLS（`X-Forwarded-Proto` / `Forwarded` 等头部）一律不被接受。
> - Enabling `danger_zone_enabled: true` grants a caller holding the single `root` API key over **SLDataAPI's native TLS** full unjailed filesystem access, merged root audit query/export, and an **unrestricted remote terminal running with whatever OS privileges the server process has**. Legacy `/control/terminal/*` paths and `terminal_enabled` have been removed. Reverse-proxy TLS headers (`X-Forwarded-Proto`, `Forwarded`, etc.) are ignored.

#### 危险区门控顺序 / Danger Zone Gate Order

所有 `/control/danger/*` 端点（HTTP 与 `/ws/control` 的 `call` 帧）均绕过常规 `EndpointAcl`（`admin` / `duty` 即便配置 `endpoints_override` 也永不可达，危险端点不进入默认目录），在既有 `tls_mode: required`（426）/ `control_enabled`（404）/ `control_transport`（404 `transport_mismatch`）检查之后严格按以下顺序判定：

1. 未鉴权 → `401` `unauthorized`（或 `auth_locked`）
2. `danger_zone_enabled: false` → `404` `danger_zone_disabled`
3. 非 SLDataAPI 原生 TLS 连接（忽略一切代理转发头，无开关）→ `403` `danger_zone_tls_required`
4. 非 `root` API Key → `403` `danger_zone_root_required`
5. 子开关（仅在上面 1–4 全部通过后判定，`audit/*` 只受总开关控制；子开关 404 不写危险区审计）：

| 路径前缀 / Path Prefix | 子开关（默认 `false`） | 关闭时错误码（404） |
|---|---|---|
| `/control/danger/files/*` | `danger_files_enabled` | `danger_files_disabled` |
| `/control/danger/terminal/*` | `danger_terminal_enabled` | `danger_terminal_disabled` |
| `/control/danger/recordings/*` | `danger_recordings_enabled` | `danger_recordings_disabled` |
| `/control/danger/plugins/*` | `danger_plugins_enabled` | `danger_plugins_disabled` |
| `/control/danger/replays/*` | `danger_replays_enabled` | `danger_replays_disabled` |
| `/control/danger/audit/*` | （仅总开关 / master only） | — |

*English*: (5) Sub-switches are evaluated only after 1–4 pass (`audit/*` depends on the master switch only; sub-switch 404s are not written to the danger audit). All five sub-switches default to `false` and only take effect when `danger_zone_enabled: true`.

**仅需鉴权的探测端点 / Authenticated-only probes**（任意有效 API Key，绕过 ACL 与危险区门控，仅保留 401；不写审计；HTTP 与 `/ws/control` `call` 均可用）：

- `POST /control/danger/status` → `data: {"enabled","files_enabled","terminal_enabled","recordings_enabled","plugins_enabled","replays_enabled","replay_recording_enabled","native_tls","root_key_exists","caller_is_root","limits":{"whole_file_bytes","chunk_bytes","body_bytes","recording_chunk_bytes","plugin_max_bytes","replay_chunk_bytes","replay_max_frame_bytes","replay_max_frames"}}`（总开关关闭时同样返回 200；各子开关字段已与总开关合并；`replay_recording_enabled` 反映 `beta_round_replay`；`native_tls` 表示本连接是否为 SLDataAPI 原生 TLS）
- `POST /control/whoami` → `data: {"key_id","role"}`，`role` 为 `root` / `admin` / `duty`

*English*: Every `/control/danger/*` endpoint replaces normal `EndpointAcl` with `DangerZoneGate` (checked in exact order after `tls_mode: required` / `control_enabled` / transport mismatch): (1) unauthenticated → `401 unauthorized`, (2) `danger_zone_enabled: false` → `404 danger_zone_disabled`, (3) not SLDataAPI native TLS (reverse-proxy headers ignored, no toggle) → `403 danger_zone_tls_required`, (4) key is not `root` → `403 danger_zone_root_required`.

#### 独立受保护的危险区审计与文件保护 / Separate Protected Danger Audit & File Protection

- **独立 JSONL 文件**：所有 `/control/danger/*` 调用（包括只读端点 `files/list|stat|read|read_chunk`、`audit/query`、`audit/export`、`terminal/exec`、`terminal/ws`）以及已鉴权的 403 门控拒绝（来自 HTTP、`/ws/control` `call` 与 `/control/danger/terminal/ws` 握手的 `danger_zone_tls_required` / `danger_zone_root_required`，记为 `success: false`）均追加写入独立的 `danger-audit.log`（不再写入 `control_log.json`）；**不记录**未鉴权 401 与 404 `danger_zone_disabled`。每行 JSON 包含 `utc`（ISO-8601 `"o"`）、`key_id`、`ip`、`endpoint`、`body`（终端命令脱敏，`data_base64` 与其他大字段折叠为 `<base64 N chars>` / `<text N chars>` 长度标记）、`success`、`status`、`message`。
- **配置与保留策略**：`danger_audit_log`（默认空 = `<配置目录>/danger-audit.log`，相对路径按配置目录解析）；`danger_audit_max_records`（默认 `100000`，`≤0` 取默认，上限钳制 `10000000`）。锁内追加写入并在内存维护行数（启动时扫描初始化）；当行数严格超过上限 10% 时原子重写（临时文件 + 替换）保留最新 `danger_audit_max_records` 条。写盘失败采用 **fail-open**（记 Error 日志，不阻断 `root` 请求），并立即通过 `/control/logs/status` 与 WS `logs.size_warning` 发出 `write_failed` / `danger_audit_write_failed` 告警（详见下文「日志空间使用状态与告警」）。
- **可见性与非 root 文件保护（`AuditFileGuard`）**：仅持有 `root` Key 且经原生 TLS 的调用方可通过 `/control/danger/audit/*` 或 `/control/danger/files/*` 读取审计、录音与回放文件。所有已注册审计文件路径（`control_log.json`、自定义或默认 `terminal_audit_log` / `danger_audit_log` 及其 `.tmp`/`.bak`/轮转变体）、已注册受保护目录（语音录音目录 `VoiceRecords`、回合回放目录 `Replays`、危险区插件暂存目录 `danger-plugin-staging` 及其下任意子路径）以及文件名模式（`control_log*`、`terminal-audit*`、`danger-audit*`、`danger-upload-index*`、`voice_round_*`、`replay_round_*`，Windows 下大小写不敏感）在全部非 root 文件/日志路径上强制拦截：
  - 受限 `/control/files/*`（含 `list`/`read`/`write`/`stat`/`read_chunk`/`write_chunk` 及覆盖/写入尝试）一律返回 HTTP `403` `forbidden`（文案不泄露文件内容或路径），且 `files/list` 省略全部受保护文件与目录；
  - `/control/logs`（名称/相对/绝对路径读取与文件列表）永远不列出、不读取任何受保护审计、上传索引或录音/回放文件（即使 `log_directory` 指向配置目录、录音目录或回放目录）；
  - `/control/audit/list` 仅返回常规控制审计，永不包含危险区或终端审计条目。
- *English*: Every `/control/danger/*` call (including read-only endpoints `files/list|stat|read|read_chunk`, `audit/query`, `audit/export`, `terminal/exec`, `terminal/ws`) plus authenticated 403 gate denials (`danger_zone_tls_required` / `danger_zone_root_required` across HTTP, WS `call`, and WS terminal handshake, logged with `success: false`) is appended to a dedicated JSON Lines file (`danger_audit_log`, default `<configDir>/danger-audit.log`; **not** `control_log.json`). Unauthenticated 401s and 404 `danger_zone_disabled` are not logged. Each line has `{utc, key_id, ip, endpoint, body, success, status, message}` (commands redacted; `data_base64` and other large fields replaced by length markers). Retention is controlled by `danger_audit_max_records` (default `100000`, `<=0` -> default, clamped max `10000000`): writes are lock-protected and append-only with an in-memory line counter initialized at startup; once count exceeds the cap by more than 10%, the file is atomically rewritten (tmp + replace) keeping the newest cap records. Write errors remain fail-open (logged without failing requests, since `root` already has full control), and immediately raise a `write_failed` / `danger_audit_write_failed` warning through `/control/logs/status` and `logs.size_warning`. Only `root` over native TLS can read audit, recording, and replay files (via `/control/danger/audit/*`, `/control/danger/recordings/*`, `/control/danger/replays/*`, or `/control/danger/files/*`). `AuditFileGuard` blocks all registered audit paths (including custom `terminal_audit_log` / `danger_audit_log`), registered protected directories (the resolved voice recording directory `VoiceRecords`, the replay directory `Replays`, the plugin staging directory `danger-plugin-staging`, and everything beneath them), and `control_log*` / `terminal-audit*` / `danger-audit*` / `danger-upload-index*` / `voice_round_*` / `replay_round_*` patterns (including rotated/`.tmp`/`.bak` variants, case-insensitive on Windows) on every non-root path: `/control/files/*` refuses with HTTP `403` `forbidden` without leaking contents and omits them from `files/list`; `/control/logs` never lists or reads them even if `log_directory` points at the config, recording, or replay directory; `/control/audit/list` never includes danger or terminal entries.

#### 1. 无沙箱全文件系统与大文件限制 / Full Unjailed Fileroot & Large File Handling (`/control/danger/files/*`)

接受任意绝对路径，无目录沙箱、无扩展名白名单；相对路径一律 `400` `bad_request`；缺失路径 `404` `not_found`；未设 `overwrite: true` 时目标已存在返回 `409` `conflict`；IO 错误返回 `500` `internal_error`。既有的受限 `/control/files/*` 端点保持不变（且对受保护审计文件返回 `403` `forbidden`）。

- **体积上限与 413 错误码**：
  - `danger_max_whole_file_bytes`（默认 `8388608` = 8 MiB，钳制 `1024..268435456`）：限制整文件 `files/read` 与 `files/write`。
    - `files/read` 在读取前先检查文件大小；超出返回 `413` `danger_file_too_large`，`data: { code: "danger_file_too_large", limit_bytes, size, use: "read_chunk" }`。
    - `files/write` 在 base64 解码前先按长度与填充估算解码字节数；超出返回 `413` `danger_file_too_large`，`data: { code: "danger_file_too_large", limit_bytes, use: "write_chunk" }`。
  - `danger_max_chunk_bytes`（默认 `4194304` = 4 MiB，钳制 `1024..67108864`）：限制单次 `read_chunk` 的 `length`（省略时默认 `min(danger_max_chunk_bytes, 1048576)`）与单次 `write_chunk` 的估算解码载荷；超出在读取/解码前返回 `413` `danger_chunk_too_large`，`data: { code: "danger_chunk_too_large", limit_bytes }`。
  - `danger_max_body_bytes`（默认 `16777216` = 16 MiB，钳制 `65536..536870912`）：限制 HTTP `POST /control/danger/files/write` 与 `write_chunk` 的请求体大小（其余所有危险区端点仍保持 `64 KiB` 请求体上限）。在 `HttpServer` 完成 `control_enabled` / `transport` / 鉴权 / `POST` / `DangerZoneGate` 预检之后、**分配或读取请求体之前**校验 `Content-Length`；超出返回 `413` `payload_too_large`，`data: { code: "payload_too_large", limit_bytes }`。缺失/非法/重复 `Content-Length` 或 `Transfer-Encoding` 请求均被拒绝，无法绕过上限。
- **内存与流式行为 / Memory behaviour**：整文件 `read`/`write` 与分块 `write_chunk` 在分配/读取/解码前即拒绝超限请求；`write_chunk` 通过 `FileStream` 按 `offset` 直接流式落盘（不做整文件内存缓冲，保留 `truncate` 语义），大于 `danger_max_whole_file_bytes` 的文件可通过分块读写在有界内存内完整传输。
- **WS `call` 通道 256 KiB 说明 / WS 256 KiB limit**：`/control`（`/ws/control`）单条 WebSocket 消息仍维持 `256 KiB` 上限；因此经 WS 分块传输时客户端应把单块控制在 **约 `≤ 180 KiB`**（预留 base64 膨胀与 JSON 信封空间），而 HTTP 通道可使用最高达 `danger_max_chunk_bytes` 的单块大小。
- *English*: Size caps prevent unbounded memory allocation: `danger_max_whole_file_bytes` (default 8 MiB, clamp 1 KiB..256 MiB) guards whole-file `read`/`write` (`413 danger_file_too_large` with `use: "read_chunk"|"write_chunk"`); `danger_max_chunk_bytes` (default 4 MiB, clamp 1 KiB..64 MiB) guards `read_chunk` `length` (default `min(chunk_cap, 1048576)`) and `write_chunk` pre-decode estimated size (`413 danger_chunk_too_large`); `danger_max_body_bytes` (default 16 MiB, clamp 64 KiB..512 MiB) caps HTTP bodies on danger `write`/`write_chunk` (other danger endpoints keep the 64 KiB cap; checked after auth/gate pre-checks and before body allocation/read, returning `413 payload_too_large` with `{limit_bytes}`; missing/invalid `Content-Length` or `Transfer-Encoding` cannot bypass the cap). `files/read` checks file length before reading, `write`/`write_chunk` estimate decoded size from base64 length and padding before decoding, and `write_chunk` streams directly to disk via `FileStream` at `offset` without whole-file buffering. Over the `/ws/control` `call` channel, the 256 KiB WS message limit still applies (use `<= ~180 KiB` chunks over WS; use HTTP for chunks up to `danger_max_chunk_bytes`).

| 端点 | 请求体 | 返回 `data` |
|------|--------|-------------|
| `POST /control/danger/files/list` | `{"path"}` | `{"path", "entries": [{"name","path","is_dir","size","modified_utc"}]}` |
| `POST /control/danger/files/stat` | `{"path"}` | `{"exists","is_dir","size","modified_utc","created_utc"}` |
| `POST /control/danger/files/read` | `{"path"}` | `{"data_base64","size"}`（超整文件上限 → `413 danger_file_too_large`） |
| `POST /control/danger/files/read_chunk` | `{"path","offset","length"?}` | `{"data_base64","offset","length","next_offset","total_bytes","size","eof"}`（`size` 为 `total_bytes` 别名；`length` 默认 `min(chunk_cap, 1048576)`） |
| `POST /control/danger/files/write` | `{"path","data_base64","overwrite":false}` | `{"path","size"}`（自动创建父目录；超整文件上限 → `413 danger_file_too_large`） |
| `POST /control/danger/files/write_chunk` | `{"path","offset","data_base64","truncate":false}` | `{"path","offset","written","next_offset","total_bytes","size"}`（超块上限 → `413 danger_chunk_too_large`） |
| `POST /control/danger/files/write_chunk`（上传模式） | `{"path","upload_id","offset","data_base64","final":false,"sha256"?,"overwrite":false}` | 非最终：`{"path","upload_id","offset","written","next_offset","received_bytes","completed":false}`；`final:true`：`{"path","upload_id","size","total_bytes","sha256","completed":true}` |
| `POST /control/danger/files/upload_status` | `{"path","upload_id"}` | `{"path","upload_id","exists","received_bytes"}` |
| `POST /control/danger/files/upload_abort` | `{"path","upload_id"}` | `{"path","upload_id","deleted"}` |
| `POST /control/danger/files/delete` | `{"path","recursive":false}` | `{"path","deleted":true,"is_dir"}` |
| `POST /control/danger/files/mkdir` | `{"path"}` | `{"path","created":true}` |
| `POST /control/danger/files/move` | `{"from","to","overwrite":false}` | `{"from","to","moved":true}` |

**可续传分块上传 / Resumable chunked upload（`write_chunk` + `upload_id`）**：

- `upload_id` 匹配 `[A-Za-z0-9_-]{8,64}`。数据先流式写入目标同目录的 `<文件名>.<upload_id>.sldpart`，已接收字节数 = part 文件当前长度（无服务端内存状态，服务器重启后可凭 part 文件继续；用 `upload_status` 查询 `received_bytes` 后接着传）。
- **严格 offset**：`offset` 必须等于 `received_bytes`，否则 `409` `danger_upload_offset_mismatch`（`data: {expected_offset, received_bytes}`）；重复发送已接收的分块同样返回该错误。
- `final: true` 时必须带 `sha256`（64 位十六进制，大小写不敏感），可同时携带最后一块数据或空数据；服务端流式计算整个 part 文件的 SHA-256，不一致 → `422` `danger_upload_checksum_mismatch`（`data: {expected, actual}`，part 文件被删除）；缺失或格式非法 → `400` `bad_request`。校验通过后：目标已存在且 `overwrite != true` → `409` `conflict`（part 保留，可带 `overwrite: true` 重试最终块）；否则原子替换到位。`final` / `sha256` 不能脱离 `upload_id` 使用。
- 单块大小受 `danger_max_chunk_bytes` 限制（超限 `413 danger_chunk_too_large`）；无 `upload_id` 的 `write_chunk` 保持原有随机偏移写入语义。
- **遗弃 `.sldpart` 与过期插件暂存自动清理（有界，无全盘扫描）**：当 `danger_zone_enabled` 且（`danger_files_enabled` 或 `danger_plugins_enabled`）为 `true` 时，插件将自己创建的 part 路径持久化登记到 `<配置目录>/danger-upload-index.json`（`{"parts":[...]}`，受 `AuditFileGuard` `danger-upload-index*` 前缀保护，非 root 不可读），并在提交成功、校验失败丢弃或 `upload_abort` 时取消登记。插件启动时异步清扫一次，之后每小时清扫一次：清扫索引中「绝对路径且以 `.sldpart` 结尾」的过期文件，并有界非递归清扫 `<配置目录>/danger-plugin-staging/` 直接子文件内过期的 `*.dll` 与 `*.sldpart`（超过 `danger_upload_part_max_age_hours`，默认 `24` 小时，`≤0` 取 `24`，钳制 `1..8760`），每删除一个文件向 `danger-audit.log` 写入一条 `key_id: "system"`、`endpoint: "system:upload_part_cleanup"`、`body: {"path","age_hours","bytes"}` 记录。**已知边界**：不扫描全盘，因此索引引入前已存在、索引文件丢失后或 `factory-reset` 删除 `danger-upload-index.json` 后残留的非暂存区孤儿 `.sldpart` 不会被自动发现，仍需手动使用 `upload_abort` 或 `files/delete` 删除。
- `files/write`：`overwrite: false`（默认）且目标已存在 → `409` `conflict`；`overwrite: true` 覆盖。
- *English*: `write_chunk` with `upload_id` is a stateless, restart-safe resumable upload: data streams into `<name>.<upload_id>.sldpart` next to the target; `received_bytes` is the part file length; `offset` must equal it or the call fails with `409 danger_upload_offset_mismatch` (`data.expected_offset`). `final:true` requires `sha256` (hex) and optionally the last chunk; the whole part file is hashed by streaming, a mismatch gives `422 danger_upload_checksum_mismatch` (part deleted), success commits atomically (existing target without `overwrite:true` → `409 conflict`, part kept). `upload_status` / `upload_abort` query or delete the part file. When `danger_zone_enabled` and (`danger_files_enabled` or `danger_plugins_enabled`) are `true`, created part paths are tracked in a bounded persisted index `<configDir>/danger-upload-index.json` (protected by `AuditFileGuard` prefix `danger-upload-index*`, unregistered on commit / checksum discard / `upload_abort`) and auto-cleaned asynchronously on startup and hourly once `LastWriteTimeUtc` is older than `danger_upload_part_max_age_hours` (default `24`, `<=0` -> `24`, clamped `1..8760`); the sweep also boundedly (non-recursively) removes expired `*.dll` and `*.sldpart` files directly inside `<configDir>/danger-plugin-staging/`, and each deletion is logged to `danger-audit.log` (`key_id: "system"`, `endpoint: "system:upload_part_cleanup"`, `body: {"path","age_hours","bytes"}`). Limitation (no disk scan): orphan `.sldpart` files outside staging created before indexing, or left behind if `danger-upload-index.json` is lost or wiped by `factory-reset`, are not discovered automatically and must be removed via `upload_abort` or `files/delete`. Whole-file `write` with `overwrite:false` on an existing target returns `409 conflict`.

#### 2. 危险区远程系统终端 / Unrestricted Remote Terminal (`/control/danger/terminal/*`)

- **单次执行 / Single exec**：`POST /control/danger/terminal/exec`（`control_transport: ws` 时可通过原生 TLS `/ws/control` 的 `call` 调用）。请求体 `{"command":"...","timeout_seconds":10}`，返回 `stdout`、`stderr`、`exit_code`、`timed_out`、`truncated`、`duration_ms`。
- **交互式会话 / Interactive WSS**：`WSS GET /control/danger/terminal/ws`（复用 `http_port` 原生 TLS）。握手校验顺序：`control_enabled`（404）→ `401` → `404 danger_zone_disabled` → `403 danger_zone_tls_required` → `403 danger_zone_root_required` → `404 danger_terminal_disabled` → 升级头校验（400）→ 并发上限（429 `too_many_requests`）→ 派生子进程 → `101`。
- **WebSocket 协议 / Protocol**：帧格式（`hello` / `output`（`stream` 区分 `stdout` / `stderr`）/ `exit` / `error` / `pong`；客户端 `input` / `eof` / `close` / `ping`）与关闭码（`1000` 正常结束、`1001` 服务停用、`4001` 空闲超时、`4002` 达最长会话、`4003` 输出触顶）见 [docs/terminal-websocket.md](docs/terminal-websocket.md)。
- **无权限限制说明 / Unrestricted execution**：远程终端以服务器进程当前拥有的操作系统权限直接运行，不再进行宿主权限检测或提权命令黑名单拦截。安全边界是 `danger_zone_enabled` + SLDataAPI 原生 TLS + 唯一锁定 `root` Key。
- **保留防护**：终端专用追加审计 `terminal-audit.log`、敏感参数脱敏（含 `sld_live_*` / `sld_duty_*` / `sld_root_*`）、执行/空闲/最大寿命超时、exec 与 WS 共享并发上限（`terminal_max_sessions`，429）与输出字节上限（`terminal_max_output_bytes`，WS 触顶自动以 `output_limit` 关闭）全部保留。
- **重定向流限制（无 PTY）/ No PTY**：采用标准流重定向持久 Shell，不支持 `vim` / `top` / `htop` 等全屏 TTY 程序或终端尺寸信号。

| 配置键 (`config.yml`) | 默认值 | 说明 / Description |
|---|---|---|
| `danger_zone_enabled` | `false` | 危险区总开关（替代已移除的 `terminal_enabled`）/ Master switch for `/control/danger/*` (replaces removed `terminal_enabled`) |
| `danger_files_enabled` | `false` | 危险区文件子开关（仅在总开关开启时有意义；关闭 → 404 `danger_files_disabled`）/ Files sub-switch |
| `danger_terminal_enabled` | `false` | 危险区终端子开关（仅在总开关开启时有意义；关闭 → 404 `danger_terminal_disabled`）/ Terminal sub-switch |
| `danger_recordings_enabled` | `false` | 危险区录音子开关（仅在总开关开启时有意义；关闭 → 404 `danger_recordings_disabled`）/ Recordings sub-switch |
| `danger_plugins_enabled` | `false` | 危险区插件管理子开关（仅在总开关开启时有意义；关闭 → 404 `danger_plugins_disabled`）/ Plugins sub-switch |
| `danger_replays_enabled` | `false` | 危险区回放子开关（仅在总开关开启时有意义；关闭 → 404 `danger_replays_disabled`）/ Replays sub-switch |
| `beta_round_replay` | `false` | [内测] 回合移动回放录制开关（独立于语音录音；仅控制是否录制，读取仍需 `danger_zone_enabled` + `danger_replays_enabled`）/ Record per-round movement replays (beta, off by default, independent of voice) |
| `beta_replay_max_rounds` | `5` | [内测] 回放保留局数（`≤0` 取 5，钳制 `1..50`）/ Max finalized replays retained (`<=0` -> 5, clamped `1..50`) |
| `beta_replay_max_frame_bytes` | `33554432` | [内测] 单局未压缩 `frames.jsonl` 上限（32 MiB；`≤0` 取 32 MiB，钳制 `1 MiB..512 MiB`）/ Max uncompressed `frames.jsonl` bytes per round |
| `terminal_shell` | `""` | Shell 可执行程序；空 = OS 默认 / Shell binary (empty = OS default) |
| `terminal_encoding` | `"auto"` | 终端 stdout/stderr/stdin 编码。`auto`：Windows 取系统 OEM 代码页（简中 `936`/GBK，避免 `cmd`/`powershell` 中文乱码），非 Windows 为 UTF-8；可填 `oem` / `ansi` / `utf-8` / 代码页数字或名称；非法值回退 UTF-8 并告警。**热重载生效**（新会话）/ Terminal stream encoding: `auto` = OEM code page on Windows (e.g. 936/GBK), UTF-8 elsewhere; hot-reloadable for new sessions |
| `developer_mode` | `false` | 开发者模式：启动横幅追加完整 TLS SHA-256 指纹、全部路径与限额，并恢复逐连接 INFO；默认关（仅紧凑横幅）。启动时读取，`labapi reload configs` 后新产生的日志立即遵循 / Developer mode: full banner details and per-connection INFO |
| `log_summary_interval_minutes` | `5` | 控制通道建立汇总日志间隔（分钟，≤0 取 5）/ Control-channel summary interval |
| `log_throttle_seconds` | `60` | 重复 WARN 节流窗口（秒，`0` 关闭节流）/ Repeated-WARN throttle window |
| `terminal_working_directory` | `""` | 子进程工作目录；空 = 服务器当前目录 / Working directory |
| `terminal_exec_timeout_seconds` | `30` | 单次 `exec` 超时上限（秒）/ Max timeout in seconds per `exec` call |
| `terminal_idle_timeout_seconds` | `300` | WS 会话无输入空闲断开秒数 / WS session idle timeout |
| `terminal_max_session_seconds` | `1800` | WS 单会话最长存活秒数 / Maximum WS session lifetime |
| `terminal_max_sessions` | `2` | 最大并发终端进程总数（`exec` 与 WS 共用，超限 `429 too_many_requests`）/ Shared max concurrent terminal processes |
| `terminal_max_output_bytes` | `1048576` | 单次 `exec` 或单会话输出字节上限（1 MiB；WS 触顶以 `output_limit` 自动关闭）/ Output byte cap |
| `terminal_audit_log` | `""` | 追加式 JSONL 终端审计日志路径；空 = 配置目录下 `terminal-audit.log`（受 `AuditFileGuard` 保护）/ Terminal audit JSONL path (protected) |
| `danger_audit_log` | `""` | 危险区专用追加式 JSONL 审计日志路径；空 = 配置目录下 `danger-audit.log`（受 `AuditFileGuard` 保护）/ Danger audit JSONL path (protected) |
| `danger_audit_max_records` | `100000` | 危险区审计最大保留条数（≤0 取默认，上限 10000000；超上限 10% 以上原子裁剪）/ Danger audit max retained records |
| `danger_max_whole_file_bytes` | `8388608` | 危险区整文件 `read`/`write` 字节上限（8 MiB，钳制 1024..268435456；超限 413 `danger_file_too_large`）/ Whole-file read/write cap |
| `danger_max_chunk_bytes` | `4194304` | 危险区分块 `read_chunk`/`write_chunk` 单块上限（4 MiB，钳制 1024..67108864；超限 413 `danger_chunk_too_large`）/ Single-chunk byte cap |
| `danger_max_body_bytes` | `16777216` | 危险区 `files/write*` 与 `plugins/upload_chunk` HTTP 请求体上限（16 MiB，钳制 65536..536870912；超限 413 `payload_too_large`）/ HTTP body cap for danger writes & plugin uploads |
| `danger_recording_chunk_bytes` | `4194304` | 危险区录音 `read_chunk` 单块上限（4 MiB，钳制 65536..16777216；超限 413 `danger_chunk_too_large`；无整文件上限）/ Recording `read_chunk` cap (no whole-file cap) |
| `danger_plugin_max_bytes` | `16777216` | 危险区插件上传单个 DLL 总大小上限（16 MiB，钳制 65536..67108864；超限 413 `plugin_too_large`）/ Max total plugin DLL size for `plugins/upload_chunk` |
| `danger_upload_part_max_age_hours` | `24` | 遗弃 `.sldpart` 与过期插件暂存 `.dll` 最大保留小时数（按最后写入时间；≤0 取 24，钳制 1..8760）/ Max age in hours for auto-cleaning tracked `.sldpart` files and expired plugin staging files |

#### 3. 危险区全量合并审计 / Root Audit Query & Export (`/control/danger/audit/*`)

- `POST /control/danger/audit/query`：支持 `{from?, to? (ISO-8601 UTC 或 unix ms), key_id?, endpoint? (精确或末尾 * 前缀), ip?, source? ("all"|"control"|"terminal"|"danger", 默认 all), cursor?, limit? (默认 100，最大 1000)}`。合并 `control_log.json`、`terminal-audit.log` 与 `danger-audit.log` 三个来源，按时间倒序（最新在前），返回 `data: { items: [...], next_cursor: string|null }`；游标不透明且在三来源间稳定分页（翻页期间新增记录不会重复）。
- `POST /control/danger/audit/export`：请求体 `{}`，返回 `data: { items: [...], count, exported_utc }`，包含全部三来源合并记录且按时间正序（最旧在前）。
- 统一条目字段：`{ source: "control"|"terminal"|"danger", time_utc, key_id, ip, endpoint (如 "/control/..." 或 "terminal:exec"), success, message, ...来源详情字段 }`；其中 `source: "danger"` 条目包含 `{ source: "danger", time_utc, key_id, ip, endpoint, success, message, body, status }`。
- *English*: `/control/danger/audit/query` accepts `source: "all" | "control" | "terminal" | "danger"` (`all` merges `control_log.json`, `terminal-audit.log`, and `danger-audit.log`) with stable cursor paging across all three sources; `/export` returns all merged entries oldest-first. Danger items have `{source:"danger", time_utc, key_id, ip, endpoint, success, message, body, status}`.

#### 4. 危险区语音录音、按玩家分轨与服务端实时混音 / Danger-Zone Recordings, Per-Player Tracks & On-the-Fly Mix (`/control/danger/recordings/*`)

需同时开启 `danger_zone_enabled: true` 与 `danger_recordings_enabled: true`（仅 `root` Key + SLDataAPI 原生 TLS）。录音 ID 必须严格匹配 `^voice_round_[0-9]{1,9}_[0-9]{8}_[0-9]{6}$`（否则 `400 invalid_recording_id`），`track_id` 必须严格匹配 `^(p[0-9]{1,9}|n[0-9]{1,10})$`，绝不接受客户端传入路径；仅 `<id>.zip` 存在时视为 `finalized: true`（进行中回合 `layout: null`、`finalized: false`，`timeline`/`read_chunk`/`stream` 返回 `409 recording_not_finalized`）；旧版按频道分轨的 zip 仍可列出并下载（`layout: "legacy_channels"`、`mix_available: false`）。完整字段、`speakers.json` v2、放置规则与示例见 [docs/danger-recordings-replay-plugins.md](docs/danger-recordings-replay-plugins.md)。

| 端点 | 请求参数 | 返回 / 行为 |
|---|---|---|
| `POST /control/danger/recordings/list` | `{"limit"?: 1..200 默认 50}` | `data: {"dir_configured","recording_enabled","count","recordings":[{id,round_number,started_at,finalized,layout,duration_ms,size_bytes,sha256,mix_available,speakers_available,participants,tracks,files}]}`（最新在前；`size_bytes` 为 zip + 散件音轨 + speakers.json 之和；`files: {zip, speakers}`；zip `sha256` 与 `speakers.json` 按 `(length,mtime)` 缓存） |
| `POST /control/danger/recordings/timeline` | `{"id","include"?,"exclude"?}` | `data` 返回 `<id>.speakers.json` v2 对象（传 `include`/`exclude` 时过滤 `segments` 并附带 `unknown_ids`；未定稿 `409 recording_not_finalized`，缺 sidecar / 旧版 zip `404 recording_speakers_missing`） |
| `POST /control/danger/recordings/read_chunk` | `{"id","file":"mix"\|"track"\|"zip"\|"speakers","track_id"?,"include"?,"exclude"?,"offset","length"?}` | `data: {"id","file","offset","length","next_offset","total_bytes","eof","data_base64","content_type",...}`（`mix` 返回确定性 48 kHz WAV 与 `unknown_ids`，`track` 需 `track_id`；超限 `413 danger_chunk_too_large`，`offset > total` → `416 range_not_satisfiable`，缺轨 `404 recording_track_not_found`，不可混音 `409 recording_mix_unavailable`） |
| `GET` / `HEAD /control/danger/recordings/stream` | 查询串 `?id=<id>&file=mix\|track\|zip[&track_id=][&include=p1,p2][&exclude=7][&t_ms=<ms>]`（API Key 仅限请求头，绝不读查询串） | 忽略 `control_transport`，按 64 KiB 块直接流式输出（`mix` 实时窗口混音不落内存/磁盘）；支持单范围 `206`（含奇数偏移）、无 `Range` 时的 `t_ms` 时间跳转 `206`（起点字节 `44 + round(t_ms*48)*2`）、多范围忽略回 `200` 全量、不可满足回 `416 range_not_satisfiable`；`Content-Disposition` 为 `attachment`；`HEAD` 仅返回头；仅无 `Range` 或范围从 `0` 开始时记一条 `danger-audit.log` |

- *English*: `/control/danger/recordings/{list,timeline,read_chunk}` (HTTP POST and `/ws/control` `call`) and `GET`/`HEAD /control/danger/recordings/stream?id=<id>&file=mix|track|zip[&track_id=][&include=][&exclude=][&t_ms=]` (native TLS byte stream, intentionally ignoring `control_transport`, header-only API key) require `root` + native TLS + `danger_zone_enabled` + `danger_recordings_enabled`. Recordings use per-player tracks (`layout: "player_tracks"`) with deterministic on-the-fly 48 kHz / 16-bit / mono WAV mixing (solo/mute via `include`/`exclude`, stateless soft clipper linear up to `|x| <= 24576`, streamed in 64 KiB windows without materializing the full mix), while legacy channel-split zips stay listable and downloadable with `layout: "legacy_channels"` and `mix_available: false`. `stream` also accepts optional `t_ms` (when no `Range` header is present) to start a `206` response at byte `44 + round(t_ms * 48) * 2`. Stable codes: `danger_recordings_disabled`, `danger_plugins_disabled`, `danger_replays_disabled`, `invalid_recording_id`, `recording_not_found`, `recording_not_finalized`, `recording_speakers_missing`, `recording_file_missing`, `recording_track_not_found`, `recording_mix_unavailable`, `danger_chunk_too_large`, `range_not_satisfiable`. Full specification in [docs/danger-recordings-replay-plugins.md](docs/danger-recordings-replay-plugins.md).

#### 5. 危险区插件上传、检查、安装与确认重启 / Danger-Zone Plugins Upload, Inspect, Install & Confirmed Restart (`/control/danger/plugins/*`)

需同时开启 `danger_zone_enabled: true` 与 `danger_plugins_enabled: true`（仅 `root` Key + SLDataAPI 原生 TLS）。允许安装任意合法 .NET DLL（不强制要求签名，由 `root` 自行负责；`strong_name` 仅作信息展示），暂存目录固定为 `<configDir>/danger-plugin-staging/<upload_id>.dll`（按需创建，客户端永不传入路径，受 `AuditFileGuard` 保护），禁止覆盖 `SLDataAPI` 自身（`403 plugin_self_overwrite_forbidden`），**新 DLL 重启后生效且绝不自动重启**（需要精确提供 `confirm: "RESTART"` 才会广播 `server.restart_scheduled` 并于 ~5 秒后在主线程执行 `Server.Restart()`）。每次安装与重启额外写入带完整 `sha256` 的显式 `plugin_install` / `plugin_restart` 审计记录。完整字段、错误码与示例见 [docs/danger-recordings-replay-plugins.md](docs/danger-recordings-replay-plugins.md)。

| 端点 | 请求参数 | 返回 / 行为 |
|---|---|---|
| `POST /control/danger/plugins/upload_chunk` | `{"upload_id","offset","data_base64","final"?,"sha256"?}` | 复用 `WriteChunkUpload`（`overwrite:true`）；额外校验 `danger_plugin_max_bytes`（默认 16 MiB，钳制 64 KiB..64 MiB；超限 `413 plugin_too_large`，保留 part 供 `upload_abort`） |
| `POST /control/danger/plugins/upload_status` | `{"upload_id"}` | `{"path","upload_id","exists","received_bytes","staged"}` |
| `POST /control/danger/plugins/upload_abort` | `{"upload_id"}` | `{"path","upload_id","deleted"}`（同时清理 `.sldpart` 与已完成暂存 `.dll`） |
| `POST /control/danger/plugins/inspect` | `{"upload_id","target"?}` | 干跑解析元数据与字节启发式（绝不加载/执行 DLL）：返回 `assembly_name`、`version`、`public_key_token`、`strong_name`、`framework`（`exiled`/`labapi`/`unknown`）、`target`、`target_dir`、`target_path`、`exists`、`existing_sha256`、`exiled_installed`、`self_overwrite`、`installable`、`blockers`、`restart_needed` |
| `POST /control/danger/plugins/install` | `{"upload_id","target"?,"overwrite"?:false,"expected_sha256"?,"restart"?:false,"confirm"?}` | 校验阻断项、`expected_sha256`、覆盖冲突与精确 `confirm: "RESTART"`，经 `.sldtmp` 原子替换并删除暂存 `.dll`；写显式 `plugin_install`（及 `plugin_restart`）审计；按需广播 `server.restart_scheduled` 并 ~5s 后主线程重启 |
| `POST /control/danger/plugins/restart` | `{"confirm":"RESTART"}` | 精确校验 `"RESTART"`（否则 `400 restart_confirmation_required`），广播 `server.restart_scheduled`（`reason: "manual"`），写 `plugin_restart` 审计，返回 `{"restart_scheduled":true,"restart_in_seconds":5}` |

- *English*: `/control/danger/plugins/{upload_chunk,upload_status,upload_abort,inspect,install,restart}` (HTTP POST and `/ws/control` `call`) require `root` + native TLS + `danger_zone_enabled` + `danger_plugins_enabled`. Any valid .NET DLL may be installed (`root`'s responsibility; no signature requirement; `strong_name` is informational only via `StrongNameVerifier`). Staged files live at `<configDir>/danger-plugin-staging/<upload_id>.dll` (created on demand, client never supplies a path, protected by `AuditFileGuard`, boundedly swept after `danger_upload_part_max_age_hours`, wiped on `factory-reset` while installed LabAPI/EXILED plugins stay untouched). `upload_chunk` enforces `danger_plugin_max_bytes` (default 16 MiB, clamped 64 KiB..64 MiB; `413 plugin_too_large` keeps the part). `inspect` never loads or executes the DLL and detects `Exiled.API` → `exiled`, `LabApi` → `labapi`, else `unknown` (overridable via `target`). `install` blocks self-overwrite (`403 plugin_self_overwrite_forbidden`), verifies `expected_sha256` (`409 plugin_sha256_mismatch`) and overwrite conflict (`409 conflict`), installs atomically via `.sldtmp` + `File.Replace`/`Move`, deletes the staged file, writes an explicit `plugin_install` audit row with `sha256`, and NEVER restarts automatically — restarting via `install` (`restart: true`) or `/control/danger/plugins/restart` requires exact `confirm: "RESTART"` (`400 restart_confirmation_required`), broadcasts `/ws/control` event `server.restart_scheduled` (`{reason, in_seconds: 5, by_key_id}`), logs a warning, writes a `plugin_restart` audit row, and triggers `Server.Restart()` on the main thread ~5 seconds later. Full specification in [docs/danger-recordings-replay-plugins.md](docs/danger-recordings-replay-plugins.md).

#### 6. 危险区回合移动回放（内测）/ Danger-Zone Round Movement Replays (Beta) (`/control/danger/replays/*`)

默认全部关闭，录制与读取分离：**录制**仅需开启 `beta_round_replay: true`（独立于语音录音；保留局数 `beta_replay_max_rounds` 默认 `5`，钳制 `1..50`；单局未压缩 `frames.jsonl` 上限 `beta_replay_max_frame_bytes` 默认 `32 MiB`，钳制 `1 MiB..512 MiB`）；**读取**仅限唯一 `root` Key + SLDataAPI 原生 TLS + `danger_zone_enabled: true` + `danger_replays_enabled: true`（全部访问写入 `danger-audit.log`）。每局 200 ms 主线程轻量采样、后台线程写 `<base>.frames.jsonl.sldtmp`（5000 ms 全员关键帧 + 位移 `>= 0.05 m` / 朝向 `>= 5°` / 房间变化增量帧；角色/阵营/存活/加入立即单人关键帧；离场 `event: "leave"`），回合结束/重启/停用时后台打包 `map.json` + `frames.jsonl` 经 `.sldreplay.zip.sldtmp` 原子改名为 `<base>.sldreplay.zip` 存于与 `VoiceRecords` 同级的 `Replays/` 目录。回放 ID 严格匹配 `^replay_round_[0-9]{1,9}_[0-9]{8}_[0-9]{6}$`（非法 `400 invalid_replay_id`），无 WS 定稿事件。完整协议与示例见 [docs/danger-recordings-replay-plugins.md](docs/danger-recordings-replay-plugins.md)。

| 端点 | 请求参数 | 返回 / 行为 |
|---|---|---|
| `POST /control/danger/replays/list` | `{"limit"?: 1..200 默认 50}` | `data: {"dir_configured","recording_enabled","count","items":[...]}`（最新在前；已定稿含 `duration_ms`/`size_bytes`/`sha256`/`frame_count`/`player_count`/`truncated`/`beta:true`；进行中仅含 `id`/`round_number`/`started_at`/`finalized:false`/`size_bytes`） |
| `POST /control/danger/replays/frames` | `{"id","from_ms"?:0,"to_ms"?,"max_frames"?:5000(上限20000)}` | 流式读取 zip 内 `frames.jsonl` 返回 `{id,header,from_ms,to_ms,frames,next_from_ms,truncated_window}`；`from_ms > 0` 时线性扫描先附带每位活跃玩家截至 `from_ms` 的最新关键帧（`"seed": true`） |
| `POST /control/danger/replays/map` | `{"id"}` | 返回压缩包内 `map.json`（含 `coord_space: "unity_world_xz"`、`units: "meters"`、`seed`、`players`、`layout`、`rooms`） |
| `POST /control/danger/replays/read_chunk` | `{"id","file":"zip"\|"map"\|"frames","offset"?,"length"?}` | 与录音共用信封与 `danger_recording_chunk_bytes` 上限（`map`/`frames` 流式解压并跳过前 `offset` 字节） |
| `GET` / `HEAD /control/danger/replays/stream` | 查询串 `?id=<id>&file=zip\|map\|frames`（API Key 仅限请求头） | 忽略 `control_transport`（`POST`/WS `call` 返回 `405`）；支持单范围 `206`（`zip` 文件 seek，`map`/`frames` 流式跳过）、`Cache-Control: no-store`、`X-Content-Type-Options: nosniff` 及同录音 Range 审计策略 |

- *English*: Round movement replays are **beta** and off by default. Recording is enabled via `beta_round_replay: true` independently of voice recording (retention `beta_replay_max_rounds` default `5`, clamped `1..50`; uncompressed `frames.jsonl` cap `beta_replay_max_frame_bytes` default `32 MiB`, clamped `1 MiB..512 MiB`), storing finalized `<id>.sldreplay.zip` archives (`map.json` + `frames.jsonl`) under `Replays/` next to `VoiceRecords`. Reading requires `root` + native TLS + `danger_zone_enabled` + `danger_replays_enabled` via `POST /control/danger/replays/{list,frames,map,read_chunk}` (HTTP POST and `/ws/control` `call`) and `GET`/`HEAD /control/danger/replays/stream?id=&file=zip|map|frames` (header-only API key, ignores `control_transport`). Coordinates use `unity_world_xz` meters (0.01 m) + integer yaw (`0..359`) + room grid `gx`/`gz` (`null` outside rooms / on `Surface` without grid), with 200 ms ticks, 5000 ms periodic keyframes, delta thresholds (`0.05 m` / `5 deg` / room or zone change), self-contained `seed: true` keyframes on `from_ms > 0`, and no WS finalize event. Protected by `AuditFileGuard` and kept untouched by `factory-reset`. Full contract in [docs/danger-recordings-replay-plugins.md](docs/danger-recordings-replay-plugins.md).

### 日志空间使用状态与告警 / Log Usage Status & Warning

- 配置阈值与告警原因（按五个分类独立判定；体积阈值**严格大于**才告警，等于不算超限）：
  - `log_warn_total_bytes`（默认 `1073741824`，1 GiB）→ `reason: "too_large"`，`code: "logs_too_large"`
  - `log_warn_file_bytes`（默认 `104857600`，100 MiB）→ `reason: "file_too_large"`，`code: "logs_file_too_large"`
  - `log_warn_file_count`（默认 `1000`）→ `reason: "too_many_files"`，`code: "logs_too_many_files"`
  - 危险区审计写入失败（仅 `danger_audit` 分类）→ `reason: "write_failed"`，`code: "danger_audit_write_failed"`（追加在体积原因之后，`code` 仍保持首个 code；完整 `reasons` 集合：`too_large` / `too_many_files` / `file_too_large` / `write_failed`，完整分类 `codes` 集合：`logs_too_large` / `logs_too_many_files` / `logs_file_too_large` / `danger_audit_write_failed`）
- 五个固定分类（按序）：`control_audit`、`terminal_audit`、`danger_audit`（仅统计文件数与字节数，绝不暴露任何内容）、`sldataapi`（SLDataAPI 自身 `.log`，已排除上述全部三类审计文件，避免重复计数，无则为 0）、`server`（既有 `ServerLogService` 日志目录，同样排除受保护审计文件）。
- **`POST /control/logs/status`**（只读，`duty` / `admin` / `root` 默认均可调用）：返回顶层 `"success": true`, `"code": "logs_size_warning"`, `"lang"`, 以及 `"data": { "code": "logs_size_warning", "warning": bool, "level": "warning", "items": [...] }`。每项包含 `category`, `file_count`, `total_bytes`, `largest_file_bytes`, `reasons`, `codes`, `code`（首个 code 或 `""`）, `limit_bytes`, `limit_file_bytes`, `limit_count`, `message`（本地化兜底文案，无告警原因时为 `""`；机器码为稳定契约）。
- **`danger_audit` 写失败字段与 fail-open 策略**：`danger_audit` 项**始终**额外携带 `write_failure: { "active": bool, "failure_count": int, "total_failures": int, "last_failure_utc": string|null }`（其余四个分类不携带该字段；不存任何错误文本，避免泄露磁盘路径）。**fail-open 考量**：`root` 本就对服务器拥有完全控制权，阻断请求既无法阻止真正拥有 `root` 权限的调用方，也会在磁盘满/权限异常时令运维失去排障手段，因此危险区操作仍继续执行，但会立即向运维发出高可见度告警。告警在下一次危险区审计写入成功时自动清除；若后续无危险区调用，60 秒后台扫描会在故障激活期间执行 0 字节可写性探测（`TryProbeWritable`，不追加记录），探测可写后自动清除故障并保留 `total_failures` 与 `last_failure_utc`。
- **WS 事件 `logs.size_warning`**（经 `/ws/control` 现有事件帧推送，不自动消除）：后台每 60 秒扫描一次，且危险区审计写健康状态发生首次失败或恢复跃迁时会立即在线程池异步触发扫描与推送（不阻塞审计写入）。鉴权建连后若 `warning: true` 且该 Key 有权读取 `/control/logs/status` 则立即推送一次；之后每当告警状态（`warning` 标志或任意分类的 `reasons` 集合）发生变化时（包括恢复为 `warning: false`，仍带 `code: "logs_size_warning"`）向所有已连接且有权读取 `/control/logs/status` 的会话推送一次；状态签名仅依据 `reasons`，连续重复写失败不会刷屏。
- *English*: `POST /control/logs/status` (read-only, allowed by default for `duty`, `admin`, and `root`) reports usage counts/sizes only (never file contents) across all 5 categories in order (`control_audit`, `terminal_audit`, `danger_audit`, `sldataapi`, `server`; `sldataapi` and `server` exclude all three audit files to prevent double counting) against per-category thresholds (`log_warn_total_bytes`, `log_warn_file_bytes`, `log_warn_file_count`; strict `>`, equal to limit is not over). Supported item `reasons` are `too_large`, `too_many_files`, `file_too_large`, and `write_failed`, mapped to stable `codes` `logs_too_large`, `logs_too_many_files`, `logs_file_too_large`, and `danger_audit_write_failed` (top-level code `logs_size_warning`). The `danger_audit` item always carries `write_failure: {active, failure_count, total_failures, last_failure_utc}` (omitted on other categories; no error text is stored to avoid path disclosure). Danger-audit write failures stay **fail-open** (rationale: `root` already has full control, so danger operations continue while the operator is immediately alerted). Over `/ws/control`, `logs.size_warning` (same `data` payload) is pushed once after auth if `warning` is `true`, immediately on first audit write failure or recovery (asynchronously on the thread pool; repeated failures do not spam because the state signature uses `reasons` only), and on every 60s scan transition (including back to `warning: false`). While `write_failure.active` is `true`, the 60s tick also runs a 0-byte append/flush writable probe (adding no record) so the warning clears automatically even without further danger calls.

### 语音录音按玩家分轨与服务端实时混音 / Per-Player Voice Tracks & Server-Side On-the-Fly Mix

开启 `voice_enabled: true` 与 `voice_record_enabled: true` 时，录音按说话人保存原始保真音轨，并由服务端按需实时混音：

- **`<base>.player_<track_id>.wav`（按玩家分轨原始语音 WAV）**：48 kHz / 16-bit / 单声道 PCM WAV，`track_id` 为 `p<PlayerId>`（`PlayerId > 0`）或 `n<netId>`。仅保存该说话人按到达顺序拼接的原始解码采样（无静默填充、无降采样、无增益），跨频道共用同一音轨。所有磁盘写入在后台写盘线程完成，主线程仅在帧实际入队时推进样本游标。定稿打包进 `.zip` 后，**散件音轨保留在 zip 同目录**以支持流式读取与实时混音。
- **`<base>.speakers.json`（v2 说话人索引与状态快照）**：UTF-8 无 BOM，与 `.zip` 同目录保留并在 `.zip` 内附带副本（`version: 2`，`layout: "player_tracks"`，`started_at` 为 ISO-8601 UTC，`timebase: "round_wall_ms"`）。记录 `audio` 参数、各玩家音轨元数据（含 `samples` / `size_bytes` / `sha256`）、去重快照表 `snapshots`（`s1`/`s2`…；开段与每 1000 ms 最多惰性重评一次，变化即切段）、`segments`（静默 > 800 ms / 频道切换 / 快照变化开新段，允许不同说话人重叠，附 `track_id` / `sample_offset` / `byte_offset` 与墙钟放置锚点 `parts`）以及 `participants`。
- **服务端按需确定性混音（支持独奏 / 静音）**：通过 `read_chunk` / `stream` 的 `file=mix` 实时生成确定性 48 kHz / 16-bit / 单声道 WAV（`size = 44 + round(duration_ms * 48) * 2`），支持 `include` / `exclude` 按 `track_id` 或 `player_id` 独奏或静音任意玩家。窗口内重叠采样在 `int32` 求和后经无状态软削波（`|x| <= 24576` 严格线性，其上平滑膝盖永不回绕），按 64 KiB 子窗口直接流式写出，绝不整轨落内存或落盘。
- **归档、WebDAV 与保留清理**：`<base>.zip`（经 `.zip.sldtmp` 原子改名）包含全部玩家音轨、`timeline.log`（散件在打包后删除）与 `speakers.json`；WebDAV 回调仍只上传 `.zip`；`voice_record_max_rounds` 按局基础名将 `.zip`、`.zip.sldtmp`、`.player_<track_id>.wav`、`.speakers.json`、`.timeline.log` 与遗留频道 WAV 一并清理。旧版按频道分轨的 `.zip` 仍可在列表中以 `layout: "legacy_channels"` 查看并下载。
- **非 root 文件守卫与出厂重置**：`AuditFileGuard` 保护 `voice_round_*` / `replay_round_*` 文件名模式与已注册的生效录音/回放目录（`VoiceRecords` / `Replays`），所有非 root 路径（`/control/files/*`、`/control/logs`）一律返回 `403 forbidden` 且从列表中省略；`root` + 原生 TLS 的 `/control/danger/files/*` 不受此限制。录音与回放属于用户数据，`sldataapi factory-reset` 原样保留不删除。
- *English*: When `voice_enabled` and `voice_record_enabled` are enabled, recordings use per-player speech-only tracks and deterministic server-side on-the-fly mixing:
  - **`<base>.player_<track_id>.wav`**: 48 kHz / 16-bit / mono PCM WAV (`track_id` = `p<PlayerId>` when `PlayerId > 0`, else `n<netId>`) containing only the original decoded samples concatenated in arrival order (no silence padding, no resampling, no gain; one track per speaker across channels; written strictly on the background writer thread with main-thread cursors advanced only on successful enqueue). Loose tracks and `speakers.json` stay next to `<base>.zip` (built atomically via `.zip.sldtmp`, containing all tracks, `timeline.log`, and `speakers.json`; loose `timeline.log` is deleted; WebDAV uploads the zip only).
  - **`<base>.speakers.json` (v2)**: UTF-8 (no BOM) index (`version: 2`, `layout: "player_tracks"`, ISO-8601 UTC `started_at`, `timebase: "round_wall_ms"`) storing `audio` params, per-track metadata (`samples`, `duration_ms`, `size_bytes`, `sha256`), deduplicated `snapshots` (`s1`/`s2`/… evaluated lazily at most once per 1000 ms), `segments` (800 ms gap / channel change / snapshot change, overlapping speakers allowed, with `sample_offset`/`byte_offset` and wall-clock alignment `parts` re-anchoring when cursor drifts >100 ms behind or >1000 ms ahead), and `participants`.
  - **On-the-fly server mix (solo/mute)**: `file=mix` on `read_chunk`/`stream` deterministically mixes only the requested 64 KiB window into a 48 kHz / 16-bit / mono WAV (`44 + round(duration_ms * 48) * 2` bytes) using `include`/`exclude` track/player selectors and a stateless per-sample soft clipper (linear up to `|x| <= 24576`), never materializing the whole round in memory or on disk. Legacy channel-split zips remain listable and downloadable with `layout: "legacy_channels"` and `mix_available: false`.
  - **Retention, guard & factory reset**: `voice_record_max_rounds` groups `.zip`, `.zip.sldtmp`, `.player_<track_id>.wav`, `.speakers.json`, `.timeline.log`, and legacy channel WAVs per round. `AuditFileGuard` blocks all non-root file/log endpoints (`403 forbidden`), and `sldataapi factory-reset` keeps recordings untouched as user data.

## 🌐 生态

### 官方客户端

<table>
<tr>
<td width="50%" valign="top">

#### 📱 [SLConsole](https://github.com/DNTOF/SLConsole)

Android 原生管理 + 监控客户端（Kotlin · Jetpack Compose），直连 SLDataAPI，无需中间平台，凭据经 AndroidKeyStore 加密只存本机。

- 概览监控、玩家管理、远程控制台
- 种子重建地图，玩家实时定位，灯光 / 门 / 电梯控制
- 实时事件流与 48 kHz 语音监听
- 封禁、日志、审计、插件、文件、举报管理
- 多服务器一键切换

</td>
<td width="50%" valign="top">

#### 🖥️ [Foundation Console](https://github.com/DNT-118/FoundationConsole)

服主团队自部署的 Web 管理平台（React 19 · Node.js），浏览器不持有游戏服凭据，全部由平台后端代理。

- 多服务器统一管理，单条 WebSocket 多路复用状态与控制
- `admin` / `user` / `guest` 三级角色，后端强制鉴权
- 注册登录、2FA、服务端会话
- 凭据 AES-256-GCM 加密存储，无外部数据库、无遥测
- 状态与语音 WebSocket 代理

</td>
</tr>
</table>

### 集成与扩展

| 项目 | 说明 |
|------|------|
| [astrbot_plugin_sl_query](https://github.com/DNTOF/astrbot_plugin_sl_query) | AstrBot 插件：`/bindlab <IP> <verify_token>` 后，`/sl` 显示 `[LAB]` 标记 |
| [AdaptedPluginSample](examples/AdaptedPluginSample) | 适配插件示例：把你自己的插件状态与操作挂到 SLDataAPI 上 |

## 🛠️ 开发

- 文档：[Development-Guide](https://github.com/DNTOF/SLDataAPI/wiki/Development-Guide) · [Architecture](https://github.com/DNTOF/SLDataAPI/wiki/Architecture) · [Building](https://github.com/DNTOF/SLDataAPI/wiki/Building)
- 开发 skill 与冒烟脚本：[最新 Release](https://github.com/DNTOF/SLDataAPI/releases/latest) 附件 `SLDataAPI-DevKit-v<版本>_<代号>.zip`

### 逻辑回归测试

`tests/` 下有四套独立的 net8.0 xUnit 项目，直接编译对应的纯逻辑源文件，**不引用**主工程 `SLDataAPI.csproj`，因此不需要游戏程序集、LabAPI 或 Unity，也不会编译、签名或打包 `SLDataAPI.dll`。

| 套件 | 覆盖范围 |
|------|----------|
| `SLDataAPI.Auth.Tests` | 鉴权、API Key 交付、端点 ACL、终端角色硬隔离与脱敏、路径沙箱、TLS 策略、WS 调用闸门 |
| `SLDataAPI.Features.Tests` | 节日闸门、端点入参规则、远程终端超时 / 会话上限 / 输出截断 / 审计、玩家查找、反射查找、录音 sidecar / 服务端实时混音 / 保留分组 / 非 root 录音与回放守卫、回合回放帧构建 / 目录与窗口查询、危险区插件探测 / 安装 / 暂存清扫 / 出厂重置 |
| `SLDataAPI.Update.Tests` | 更新检查与强名称判定 |
| `SLDataAPI.WebDav.Tests` | WebDAV 上传规则 |

```bash
dotnet test tests/SLDataAPI.Auth.Tests/SLDataAPI.Auth.Tests.csproj -c Release
dotnet test tests/SLDataAPI.Features.Tests/SLDataAPI.Features.Tests.csproj -c Release
dotnet test tests/SLDataAPI.Update.Tests/SLDataAPI.Update.Tests.csproj -c Release
dotnet test tests/SLDataAPI.WebDav.Tests/SLDataAPI.WebDav.Tests.csproj -c Release
```

> [!NOTE]
> 这些测试只做逻辑回归，不能代替进服集成，也不能说明完整插件在 SCP:SL 里可用。官方插件的编译与发布仍在本机完成。

<details>
<summary><b>CI 说明</b></summary>

推送（含版本 tag）、Pull Request 和手动 `workflow_dispatch` 会触发 `.github/workflows/functional-tests.yml`：在 GitHub 托管的 `ubuntu-24.04` 上分别运行四套测试，并核对本仓库必需文档与 `SLDataAPI.csproj` 的版本标记。任一测试套件失败会使该检查失败，其余套件仍会跑完；控制台日志和作业摘要中有每套的通过 / 失败 / 跳过数量。Pull Request 优先检出 `refs/pull/<n>/merge`，若该引用已随合并消失则回退到 PR head。推送 `v<主.次.修订>[-preview|-patch][_代号]` 形式的 tag 时，还会核对 tag 与程序集版本、预发布标记是否一致。

仓库的 Actions 策略只允许 DNTOF 拥有的 action，所以工作流用 git 检出、官方 `dotnet-install.sh` 安装 .NET 8，不调用其他组织的 action。可下载的 TRX 制品目前不可用，要等所有者允许官方的 artifact action 之后才能保留。官方插件 DLL 仍在本机签名与打包，CI 不构建、不上传 `SLDataAPI.dll`。

</details>

## 💬 支持

- 💭 QQ 群：**984840871**
- 🐛 问题反馈：[GitHub Issues](https://github.com/DNTOF/SLDataAPI/issues)
- ❓ 常见问题：[Wiki Q&A](https://github.com/DNTOF/SLDataAPI/wiki/Q%26A)
- ❤️ 赞助：[爱发电](https://afdian.com/a/DNT_OF)

## 📄 许可证

Copyright (C) 2026 DNT_OF · 以 [Apache-2.0](LICENSE) 授权，详见 [NOTICE](NOTICE)。

本项目已由 **GPL-3.0-only** 变更为 **Apache-2.0**：在遵守 Apache-2.0 与 NOTICE 的前提下允许闭源使用与再分发，不再要求衍生作品强制开源。

复用或改写本项目代码（尤其语音流相关实现）时，须：

1. 保留源文件版权 / SPDX 头与本仓库 [NOTICE](NOTICE)；
2. 注明来自 [DNTOF/SLDataAPI](https://github.com/DNTOF/SLDataAPI)；
3. 禁止删除或篡改版权与来源信息后重新发布（含「删名字 + 换皮当自己项目」）。

<div align="center">
<br>

**如果 SLDataAPI 对你有帮助，欢迎点一个 ⭐ Star！**

</div>
