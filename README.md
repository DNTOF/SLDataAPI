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

| **40+** | **19** | **48 kHz** | **1** | **180+** |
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
全频道 48 kHz PCM 实时转发；分轨 WAV + 时间轴 TSV 按局归档，可自动上传到 WebDAV。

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
| **控制面** | `/control/*`：玩家 / 物品栏 / 管理 / 回合 / 地图（设施状态快照、灯光颜色、布局导出）/ CASSIE / 全服广播 / 管理聊天 / 控制台 / 插件 / 文件 / 日志 / 举报 / 假人；可选远程系统终端（`/control/terminal/exec`、`/control/terminal/ws`，默认关，仅 admin Key）；`/control/player/data` 含生命、护盾、体力、物品、弹药、当前效果与 TemporaryBypass 开门权限 |
| **事件流** | 控制 WS 订阅：回合开始 / 结束、进出、死亡、角色变化、逃脱、封禁 / 踢出、重生波次、核弹、去污、发电机、SCP 收容播报、举报等 |
| **节日玩法** | 万圣节糖果 / 棉花糖人 / 节日物品：跟随游戏当前节日自动启用，未开启时返回结构化 `409 holiday_inactive`，无需改代码 |
| **语音转发** | 独立端口 WebSocket，全频道 48 kHz PCM（SPY） |
| **语音录音** | 分轨 WAV + 时间轴 TSV，按局保留；可选 WebDAV（仅 https）自动上传定稿 zip |
| **举报** | Esc 服务器设置面板 + `/control/reports`（默认关） |
| **审计** | 侵入性控制操作写入 `control_log.json`（默认开） |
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

webdav_upload_enabled: false        # 定稿 zip 自动上传（默认关）
webdav_url: ""                      # 仅 https:// 目录 URL，或含 {filename} 的模板
webdav_username: ""
webdav_password: ""

report_enabled: false
control_log_enabled: true
# apikey_copy_to_clipboard: false   # Windows 创建 Key 后是否复制剪贴板（默认关）

terminal_enabled: false             # 远程系统终端（高危，默认关；仅限 admin Key）
terminal_shell: ""                  # 空 = OS 默认（Windows: cmd.exe；Linux: /bin/bash 或 /bin/sh）
terminal_working_directory: ""      # 空 = 服务器当前工作目录
terminal_exec_timeout_seconds: 30   # 单次 exec 超时上限（秒）
terminal_idle_timeout_seconds: 300  # WS 交互终端无输入空闲超时（秒）
terminal_max_session_seconds: 1800  # WS 交互终端单会话最长存活（秒）
terminal_max_sessions: 2            # 终端最大并发进程数（单次 exec 与 WS 交互会话共用）
terminal_max_output_bytes: 1048576  # 单次 exec / 单会话累计输出字节上限（1 MiB；WS 触顶自动以 output_limit 关闭）
terminal_audit_log: ""              # 空 = 配置目录下 terminal-audit.log（JSON Lines）
```

</details>

完整字段、YAML 常见坑、token 写法见 Wiki [Configuration](https://github.com/DNTOF/SLDataAPI/wiki/Configuration)。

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

### API Key 管理

```text
sldataapi apikey create <id> <duty|admin> [note]
sldataapi apikey list
sldataapi apikey revoke <id>
```

- **仅限本地控制台（LocalAdmin）**：RemoteAdmin 与远程控制通道一律拒绝（与 `cert` 一致）；`sldataapi` / `slda` 经 `/control/console/command`（HTTP 与 WS）同样拒绝。
- **一次性交付**：`create` 成功后明文写入配置目录的 `apikey_once_<id>.txt`，命令只返回文件路径，不回显密钥；文件约 **5 分钟后自动删除**，请尽快存入密码管理器。
- **不可找回**：丢失明文只能 `revoke` 后重新 `create`。
- **分级授权**：`duty` 偏只读，默认不授予 `/control/audit/list`、广播、管理聊天；`admin` 按端点目录授权，控制台 / 插件 / 文件等需通过 `endpoints_override` 单独放开。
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
| 终端 HTTP / WS | `POST http://<host>:8081/control/terminal/exec` · `ws://<host>:8081/control/terminal/ws` + `admin` API Key 头（`terminal_enabled: true`） |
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

### 远程系统终端（可选）/ Remote System Terminal (Opt-in)

> [!CAUTION]
> **高危权限警告 / Security Warning**
> - 开启 `terminal_enabled: true` 后，持有 `admin` API Key 的调用方能够以**运行游戏服务器的操作系统账户权限**执行任意系统命令。
> - **非必要请保持默认关闭（`terminal_enabled: false`）**；确需开启时，务必启用 `tls_mode: required`（固定证书指纹）或仅在受信内网 / HTTPS 反向代理后暴露，并定期轮换（`revoke` + `create`）`admin` API Key。
> - Enabling `terminal_enabled: true` grants **arbitrary OS command execution as the game server's OS user** to any caller holding an `admin` API key. Keep it disabled (`false`) unless strictly needed, only expose it over TLS (`tls_mode: required` with certificate pinning or a trusted HTTPS/WSS reverse proxy) on a trusted network, and rotate `admin` API keys regularly.

#### 鉴权与门控 / Access Control & Gating

- **默认关闭 / Disabled by default**：`terminal_enabled: false` 时，`/control/terminal/exec` 与 `/control/terminal/ws` 均返回 `404`（`code: "service_unavailable"`），**不会启动任何子进程**。同时受 `control_enabled` 与 `tls_mode` 约束，不新增端口或监听地址（完全复用 `http_port`）。
- **仅限 `admin` API Key / Admin keys only**：`duty` 角色 Key 一律返回 `403`（顶层 `code: "forbidden"`，消息随 `language` 输出中英文）。终端端点不在 `duty` 默认列表中，且服务端硬性校验 Key 创建时的模板必须为 `admin`——即使手工编辑 `apikey.config` 的 `endpoints_override` 或模板也无法向 `duty` Key 授予终端权限。未携带有效 Key 的请求返回 `401`（`code: "unauthorized"`）。
- **始终只允许普通操作系统用户权限（硬编码，无配置覆盖）/ Always normal OS user privileges only (hard-coded, no config override)**：每次启动终端（单次 exec 与交互式 WS）前，服务端检测 SLDataAPI 进程自身的操作系统权限：Linux/Unix 检查有效用户 ID（`geteuid`，失败时回退 `id -u`）；Windows 检查进程令牌是否已提升、有效令牌是否属于 `BUILTIN\Administrators`、是否以 `SYSTEM` / `LocalService` / `NetworkService` 运行。若进程以管理员 / root 权限运行，或权限检测失败（按高权限处理），终端一律拒绝：HTTP `403`，顶层 `code: "terminal_privileged_process"`（中英文随 `language` 切换），不派生任何子进程，不尝试降权，并写入 `reason: "privileged_process"` 的审计记录；`terminal_enabled: true` 且进程为高权限时，插件启用时会在控制台输出告警。**建议使用专用的低权限操作系统账户运行游戏服务器。** / Before every terminal start (single exec and interactive WS), the server checks the OS privileges of the SLDataAPI process itself: on Linux/Unix the effective user ID (`geteuid`, falling back to `id -u`); on Windows whether the process token is elevated, whether the effective token is a member of `BUILTIN\Administrators`, and whether it runs as `SYSTEM` / `LocalService` / `NetworkService`. If the process runs as administrator/root, or the check fails (treated as privileged), the terminal always refuses: HTTP `403`, top-level `code: "terminal_privileged_process"` (localized zh-CN/en), no child process is spawned, no privilege drop is attempted, and an audit entry with `reason: "privileged_process"` is written; when `terminal_enabled: true` and the process is privileged, a console warning is logged at plugin enable. **Running the game server under a dedicated low-privilege OS account is recommended.**
- **提权命令黑名单（尽力而为，不是安全边界）/ Privilege-escalation command blocklist (best-effort, not a security boundary)**：作为纵深防御，exec 的命令文本与交互式 WS 输入行中，若某个命令段在跳过环境变量赋值和 `command` / `exec` / `env` 等简单前缀（含路径形式）后以 `sudo`、`sudoedit`、`su`、`doas`、`pkexec`、`runas`、`gsudo`、`gosu`、`run0` 开头，或为 `Start-Process ... -Verb RunAs`、`psexec -s`，则被拒绝：exec 返回 HTTP `403`，顶层 `code: "terminal_escalation_blocked"`；交互式会话不把该行写入 Shell，并向客户端发送 `error` 帧（`code: "terminal_escalation_blocked"`）；两者都写入 `reason: "escalation_blocked"` 的审计记录。交互式输入按行检查：行首尚未完成、且仍可能是提权工具名前缀的片段会短暂暂存，防止逐字符发送绕过。Shell 语法非常灵活（变量展开、编码命令、脚本文件、别名等），黑名单无法穷尽，**真正的安全边界是上面的进程权限检查**。 / As defence in depth, exec command text and interactive WS input lines are rejected when a command segment, after skipping environment assignments and simple prefixes such as `command` / `exec` / `env` (including path forms), starts with `sudo`, `sudoedit`, `su`, `doas`, `pkexec`, `runas`, `gsudo`, `gosu`, `run0`, or is `Start-Process ... -Verb RunAs` or `psexec -s`: exec returns HTTP `403` with top-level `code: "terminal_escalation_blocked"`; interactive sessions do not write that line to the shell and send an `error` frame (`code: "terminal_escalation_blocked"`); both write an audit entry with `reason: "escalation_blocked"`. Interactive input is checked line by line: an unfinished line-start fragment that could still become an escalation tool name is briefly held back to prevent bypass by sending characters one by one. Shell syntax is very flexible (variable expansion, encoded commands, script files, aliases, etc.), so the blocklist cannot be exhaustive; **the real security boundary is the process privilege check above**.

#### 1. 单次命令执行 / Single-Command HTTP (`POST /control/terminal/exec`)

在 `control_transport: http` 下直接 `POST /control/terminal/exec`（`control_transport: ws` 下可通过 `/control` WS 的 `call` 信封调用同一路径）：

```http
POST /control/terminal/exec
Authorization: Bearer <admin_key>
Content-Type: application/json

{"command":"whoami","timeout_seconds":10}
```

响应示例 / Response (`200 OK`)：

```json
{
  "success": true,
  "message": "ok",
  "data": {
    "stdout": "scpsl\n",
    "stderr": "",
    "exit_code": 0,
    "timed_out": false,
    "truncated": false,
    "duration_ms": 18
  },
  "lang": "zh-CN"
}
```

- `timeout_seconds`（可选）：单次超时秒数，大于 `terminal_exec_timeout_seconds` 时按配置上限钳制；超时后强制终止**整棵子进程树**并返回 `timed_out: true`。
- **并发上限 / Concurrency cap**：`POST /control/terminal/exec`（HTTP 与 `/ws/control` 的 `call` 路径）与交互式 WS 会话共用 `terminal_max_sessions` 总并发终端进程上限；超限时返回 `429`（顶层 `code: "too_many_requests"`，文案随 `language` 本地化为中英文），**不派生任何子进程**，并写入 `reason: "too_many_requests"` 的审计记录。 / Shares the `terminal_max_sessions` concurrent process cap with interactive WS sessions; requests over the cap return `429` (`code: "too_many_requests"`, localized in `zh-CN`/`en`), spawn no process, and log an audit entry with `reason: "too_many_requests"`.
- 输出字节数（`stdout` + `stderr` UTF-8 合计）超过 `terminal_max_output_bytes` 时按完整字符边界截断并标记 `truncated: true`。

#### 2. 交互式终端会话 / Interactive WebSocket (`WS /control/terminal/ws`)

通过 `GET /control/terminal/ws`（携带 `Upgrade: websocket` 与 `Authorization: Bearer <admin_key>` 或 `X-SLDataAPI-Key: <admin_key>`）建立持久 Shell 会话；并发终端进程总数（`exec` + WS 会话）达到 `terminal_max_sessions` 时返回 HTTP `429`（`code: "too_many_requests"`）。

- **服务端 → 客户端（UTF-8 JSON 文本帧）/ Server to Client**：
  - `hello`：`{"type":"hello","server":"SLDataAPI","version":"2.6.3","session_id":"...","shell":"cmd.exe","pty":false,"idle_timeout_seconds":300,"max_session_seconds":1800,"max_output_bytes":1048576,"tls":true,"cert_fingerprint":"...","lang":"zh-CN"}`
  - `output`：`{"type":"output","stream":"stdout","data":"...","truncated":false,"lang":"zh-CN"}`（`stream` 为 `"stdout"` 或 `"stderr"`；累计输出触及 `terminal_max_output_bytes` 上限时发送带 `truncated: true` 的最终截断帧，随后立即终止子进程树并以 `output_limit` 关闭会话 / when `terminal_max_output_bytes` is reached, sends the final truncated `output` frame with `truncated: true` and immediately closes the session with `output_limit`）
  - `exit`：`{"type":"exit","session_id":"...","exit_code":0,"reason":"process_exited","timed_out":false,"truncated":false,"duration_ms":4200,"message":"...","lang":"zh-CN"}`（`reason` 取值：`process_exited` / `idle_timeout` / `max_session_timeout` / `output_limit` / `client_closed` / `server_shutdown`；超时、达到输出上限或插件停用时先终止整棵子进程树再发送 `exit` 与 Close 帧，`output_limit` 同时写入 `reason: "output_limit"` 且 `truncated: true` 的 `ws_close` 审计条目）
  - `pong` / `error`：`{"type":"pong","lang":"zh-CN"}`、`{"type":"error","message":"...","code":"...","lang":"zh-CN"}`
- **客户端 → 服务端 / Client to Server**：
  - 发送输入：`{"type":"input","data":"ls -la\n"}` 或按行自动补换行的 `{"type":"input","line":"ls -la"}`
  - 关闭标准输入（EOF）：`{"type":"eof"}`
  - 主动结束会话：`{"type":"close"}`
  - 心跳保活：`{"type":"ping"}`（仅保活连接，不刷新终端无输入空闲计时）
- **重定向流限制（无 PTY）/ Redirected-process limitation (No PTY)**：
  .NET Framework 4.8 不引入原生依赖时无法跨平台创建真伪终端（PTY），会话采用标准流重定向的子进程（Windows 默认 `cmd.exe /Q` 或 `powershell -NoLogo -NoProfile`；Linux 优先 `/bin/bash`，不存在则 `/bin/sh`）。因此**无 TTY 终端特性**：不支持全屏/光标控制程序（如 `vim`、`nano`、`top`、`htop`）、不支持依赖终端设备的交互式密码输入（如 `sudo`、`ssh` 口令提示）及终端尺寸调节信号。

#### 配置项与默认值 / Configuration Keys & Defaults

| 配置键 (`config.yml`) | 默认值 | 说明 / Description |
|---|---|---|
| `terminal_enabled` | `false` | 是否启用远程系统终端 / Enable remote terminal (`false` = disabled, never spawns processes) |
| `terminal_shell` | `""` | Shell 可执行程序；空 = OS 默认（Windows `cmd.exe`，Linux `/bin/bash` 或 `/bin/sh`）/ Shell binary (empty = OS default) |
| `terminal_working_directory` | `""` | 子进程工作目录；空 = 服务器当前目录 / Working directory (empty = server working directory) |
| `terminal_exec_timeout_seconds` | `30` | 单次 `exec` 超时上限（秒）/ Max timeout in seconds per `exec` call |
| `terminal_idle_timeout_seconds` | `300` | WS 会话无输入空闲断开秒数 / WS session idle timeout in seconds |
| `terminal_max_session_seconds` | `1800` | WS 单会话最长存活秒数 / Maximum WS session lifetime in seconds |
| `terminal_max_sessions` | `2` | 最大并发终端进程总数（单次 `exec` 与 WS 会话共用，超限 `429 too_many_requests`）/ Max total concurrent terminal processes (`exec` + WS sessions) |
| `terminal_max_output_bytes` | `1048576` | 单次 `exec` 或单会话输出上限（字节，超出截断并标 `truncated: true`；WS 会话发送截断末帧后以 `output_limit` 自动关闭）/ Output byte cap (1 MiB; WS sessions auto-close with `output_limit` after the final truncated frame) |
| `terminal_audit_log` | `""` | 追加式 JSONL 审计日志路径；空 = 配置目录下 `terminal-audit.log` / Audit log file path |

#### 终端专用审计日志 / Audit Log Format (`terminal-audit.log`)

所有 `exec` 调用、WS 会话建立（`ws_open`）、每行 WS 输入（`ws_input`）与会话关闭（`ws_close`）均以追加方式写入 JSON Lines（每行一条 UTF-8 JSON 对象）：

```json
{"utc":"2026-12-04T13:00:00.0000000Z","event":"exec","key_id":"ops-admin","remote_address":"127.0.0.1","session_id":null,"command":"mysql -u root -p*** --token ***","exit_code":0,"duration_ms":37,"timed_out":false,"truncated":false}
```

- `key_id` 仅记录 API Key 的 ID 名称，**绝不写入密钥明文**。
- `command` 落盘前自动对敏感参数脱敏：`password=`、`passwd=`、`pwd=`、`token=`、`secret=`、`apikey=`/`api_key=`、`key=`、`--password x`、`--password=x`、`--token x`、PowerShell 单横线命名参数（`-Password x`、`-Password:x`、`-Token`、`-ApiKey`、`-Secret`、`-AccessToken`、`-Credential`，大小写不敏感）、URL userinfo 口令（如 `scheme://user:password@127.0.0.1` → `scheme://user:***@127.0.0.1`）、curl `-u user:pass` / `--user user:pass`、Windows 工具 `/p:xxx` / `/password:xxx`（大小写不敏感）、`-p x` / `-pxxx`（MySQL 风格）、`Authorization` / `Bearer` 凭据以及 `sld_live_*` / `sld_duty_*` API Key。 / Commands are redacted before logging, masking `password=`/`passwd=`/`pwd=`/`token=`/`secret=`/`apikey=`/`api_key=`/`key=`, `--password`/`--token`, case-insensitive PowerShell parameters (`-Password`, `-Password:...`, `-Token`, `-ApiKey`, `-Secret`, `-AccessToken`, `-Credential`), URL userinfo passwords (`scheme://user:***@127.0.0.1`), curl `-u user:pass` / `--user user:pass`, case-insensitive Windows `/p:xxx` and `/password:xxx`, MySQL `-p`, `Authorization`/`Bearer`, and `sld_live_*`/`sld_duty_*` keys.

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
| `SLDataAPI.Features.Tests` | 节日闸门、端点入参规则、远程终端超时 / 会话上限 / 输出截断 / 审计、玩家查找、反射查找 |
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

推送、Pull Request 和手动 `workflow_dispatch` 会触发 `.github/workflows/functional-tests.yml`：在 GitHub 托管的 `ubuntu-24.04` 上分别运行四套测试。任一失败会使该检查失败，其余套件仍会跑完；控制台日志和作业摘要中有每套的通过 / 失败 / 跳过数量。

仓库的 Actions 策略只允许 DNTOF 拥有的 action，所以工作流用 git 检出、官方 `dotnet-install.sh` 安装 .NET 8，不调用其他组织的 action。可下载的 TRX 制品目前不可用，要等所有者允许官方的 artifact action 之后才能保留。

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
