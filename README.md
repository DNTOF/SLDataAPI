<div align="center">

# SLDataAPI

📖 **[快速开始 · 新手完全入门指南](https://github.com/DNTOF/SLDataAPI/wiki/Quick-Start-Guide)**

**把你的 SCP:SL 服务器变成一个可编程的平台**

LabAPI 原生插件 · 数据查询 · 远程控制 · 实时事件流 · 语音转发与录音取证

[![Release](https://img.shields.io/github/v/release/DNTOF/SLDataAPI?style=flat-square&label=release&color=2ea44f)](https://github.com/DNTOF/SLDataAPI/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/DNTOF/SLDataAPI/total?style=flat-square&color=blue)](https://github.com/DNTOF/SLDataAPI/releases)
[![Tests](https://img.shields.io/github/actions/workflow/status/DNTOF/SLDataAPI/functional-tests.yml?branch=main&style=flat-square&label=tests)](https://github.com/DNTOF/SLDataAPI/actions/workflows/functional-tests.yml)
[![License](https://img.shields.io/badge/license-Apache--2.0-orange?style=flat-square)](LICENSE)
<br>
[![SCP:SL](https://img.shields.io/badge/SCP%3ASL-Dedicated%20Server-c0392b?style=flat-square)](https://scpslgame.com/)
[![LabAPI](https://img.shields.io/badge/LabAPI-native-8e44ad?style=flat-square)](https://github.com/northwood-studios/LabAPI)
[![.NET Framework](https://img.shields.io/badge/.NET%20Framework-4.8-512bd4?style=flat-square)](https://dotnet.microsoft.com/)
![QQ 群](https://img.shields.io/badge/QQ%20群-984840871-12b7f5?style=flat-square)

[快速开始](#-快速开始) · [配置](#-配置) · [鉴权](#-鉴权与安全) · [为什么选择](#-为什么选择-sldataapi) · [功能一览](#-功能一览) · [文档](#-文档) · [Wiki](https://github.com/DNTOF/SLDataAPI/wiki) · [Q&A](https://github.com/DNTOF/SLDataAPI/wiki/Q%26A)

</div>

<br>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/sldataapi-overview-dark.svg">
  <img src="docs/assets/sldataapi-overview-light.svg" alt="SLDataAPI 架构总览：SCP:SL 服务器（LabAPI）→ SLDataAPI 核心（数据快照、远程控制、事件流、语音转发、录音取证、审计日志）→ :8081 HTTP / WS、:8082 语音 WS，同端口可选自签 TLS → SLConsole、Foundation Console、AstrBot 与自定义集成" width="100%">
</picture>

<br>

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

## ✨ 简介

SLDataAPI 是跑在 SCP:SL 服务器上的 LabAPI 插件。它把人数、回合、玩家这些状态，连同远程控制和实时事件，收成 HTTP 与 WebSocket，控制台、面板和机器人可以直接接。语音转发与按局录音由伴随插件 EchoExpress 提供；命中统计由伴随插件 HitINF 提供。

## 📦 功能一览

核心是 `SLDataAPI.dll`。其余能力按模块或伴随插件安装；对应 DLL 未加载时，相关端点返回 **`503 module_not_loaded`**，核心仍可启动。

| 组件 | 程序集 | 能力 |
|------|--------|------|
| **核心** | `SLDataAPI.dll` | 数据查询、常规远程控制、实时事件、节日玩法、审计、日志空间、自动更新、适配插件注册 |
| **DangerZone** | `SLDataAPI.Module.DangerZone.dll` | 危险区：全盘文件、远程终端、录音与回放读取、插件安装；以及受限的 `/control/files/*`。默认全部关闭 |
| **Replay** | `SLDataAPI.Module.Replay.dll` | 回合移动回放录制。`Config` 默认 `round_replay: true`；安装器写出的初始配置为 `false`。读取走危险区 |
| **Map** | `SLDataAPI.Module.Map.dll` | 地图布局、导出、种子与设施控制（`/control/map/*`） |
| **DisplayKit** | `SLDataAPI.Module.DisplayKit.dll` | SCP:SL 15.0 受控屏幕 UI（`/control/admin/display`） |
| **Reports** | `SLDataAPI.Module.Reports.dll` | 游戏内举报与 `/control/reports`。默认关闭 |
| **SlPlayer** | `SLDataAPI.Module.SlPlayer.dll` | 远程控制 SLPlayer（`/control/plugins/slplayer`） |
| **WebDav** | `SLDataAPI.Module.WebDav.dll` | 定稿文件自动上传到 WebDAV（仅 `https://`）。默认关闭 |
| **EchoExpress** | `EchoExpress.dll`（伴随插件） | 全频道语音转发与按玩家分轨录音。未安装时语音口不由核心提供 |
| **HitINF** | `HitINF.dll`（伴随插件） | 11 区命中统计。未安装时 `GET /get_hitbox_stats` 返回 `503 module_not_loaded` |

模块 DLL 放在插件目录，或同级的 `modules/`（例如 `plugins/global/modules/`）。加载器两处都会扫描。

## 🚀 快速开始

先按游戏版本选包：

| 游戏 | 用哪一版 |
|------|----------|
| **SCP:SL 14.x** | 继续用正式版 **[2.6.4 Profundis](https://github.com/DNTOF/SLDataAPI/releases/tag/v2.6.4_Profundis)**（[Latest](https://github.com/DNTOF/SLDataAPI/releases/latest)） |
| **SCP:SL 15.0** | 用预发布 **[v2.6.5-preview2_MEGAPATCH](https://github.com/DNTOF/SLDataAPI/releases/tag/v2.6.5-preview2_MEGAPATCH)**。自动更新不会把预发布推给生产服 |

### 1. 推荐：离线安装器

从该预发布下载独立离线安装器 `SLDataAPI-Setup-Offline`（Linux）或 `SLDataAPI-Setup-Offline.exe`（Windows）。安装器自包含，插件、仓内模块、伴随插件和依赖都打在包内。

1. 运行安装器。它会先查找 LabAPI（Windows：`%APPDATA%\SCP Secret Laboratory\LabAPI`；Linux：`~/.config/SCP Secret Laboratory/LabAPI`）
2. 选择作用域 `global` 或端口目录
3. 勾选需要的模块和伴随插件。核心 `SLDataAPI.dll` 始终安装
4. 若尚无配置，安装器写入 `config.yml`，生成强随机 `verify_token`，并另存 `verify_token.once`（阅读后删除）

安装器把核心写入 `LabAPI/plugins/<scope>/`，模块写入 `modules/`（若该目录里已经有模块 DLL，则继续写到插件目录），依赖写入 `LabAPI/dependencies/global/`。已有同名依赖默认保留。详见 [`installer/`](installer/) 与 Wiki [Offline-Installer](https://github.com/DNTOF/SLDataAPI/wiki/Offline-Installer)。

### 2. 手动安装

运行时仍需要两个依赖，放到 `LabAPI/dependencies/global/`：

| 文件 | 从哪拿 | 缺了会怎样 |
|------|--------|------------|
| `0Harmony.dll` | [Harmony Releases](https://github.com/pardeike/Harmony/releases)，选 **net472**；已经装好 LabAPI 的机器上直接复制那一份即可 | 插件加载失败，或事件补丁不生效 |
| `Newtonsoft.Json.dll` | [NuGet](https://www.nuget.org/packages/Newtonsoft.Json) | 插件加载失败，或一启动就崩 |

1. 把核心 `SLDataAPI.dll` 放入 `LabAPI/plugins/global/`（或对应端口目录）。自动更新只替换这一份独立程序集
2. 把需要的 `SLDataAPI.Module.*.dll` 放入同一插件目录，或放入 `modules/` 子目录
3. 需要语音或命中统计时，再放入伴随插件 `EchoExpress.dll` / `HitINF.dll`
4. 启动服务器。配置会自动出现在 `LabAPI/configs/<端口或 global>/SLDataAPI/config.yml`

若从旧版单体核心升级、或模块化核心首次启动时发现历史审计日志且缺少对应模块，默认会按曾用过的功能从匹配当前版本的 GitHub Release 下载缺失 DLL（校验 SHA-256 后写入 `modules/`，不覆盖已有文件）。严格离线环境把 `auto_install_modules_from_audit` 设为 `false`，改为手动放置模块。

自行构建见 [Building](https://github.com/DNTOF/SLDataAPI/wiki/Building)。模块拆分与从 2.6.4 升级见 Wiki [Module-Split-and-Upgrade](https://github.com/DNTOF/SLDataAPI/wiki/Module-Split-and-Upgrade)。

### 3. 用 Setting 改配置

配置助手 `Setting`（Linux）/ `Setting.exe`（Windows）可读写 `config.yml`、查看模块，并编辑 `apikey.config` 的端点目录。可从预发布附件下载，或等插件启动后按平台尝试拉取（写入配置目录，并校验 SHA-256）。详见 [`config-studio/`](config-studio/) 与 Wiki [Setting-Config-Assistant](https://github.com/DNTOF/SLDataAPI/wiki/Setting-Config-Assistant)。

### 4. 改口令并放行端口

1. 把 `verify_token` 改成强随机值，然后重启。出厂值或太弱的口令会把数据口关掉。安装器已生成强口令时，核对该值即可
2. 防火墙放行 `http_port`（默认 `8081`）。装了 EchoExpress 并打开语音时，再放行它的语音端口（默认 `8082`）
3. 要远程控制时，在**服务器本地控制台**执行 `sldataapi apikey create <id> admin`（只看状态可以用 `duty`），并把 `control_enabled` 设为 `true`

### 5. 发出第一个请求

```bash
curl -H "Authorization: Bearer <verify_token>" http://<host>:8081/get_sl_data
```

接上之后，常用入口就这几个。每个端点的参数、错误码和示例在 Wiki，不在这里展开。

| 用途 | 怎么连 |
|------|--------|
| 看状态 | `GET http://<host>:8081/get_sl_data`，头里带 `verify_token` |
| 发控制 | `POST http://<host>:8081/control/...`，头里带 API Key。先把 `control_enabled` 打开，并且 `control_transport` 为 `http` |
| 控制长连接 | `ws://<host>:8081/control`，握手头里带 API Key。`control_transport` 要设为 `ws` |
| 听语音 | 安装 EchoExpress 后，按其配置连接语音口。未安装时相关能力不可用 |

`tls_mode` 不是 `off` 时，上面的地址可以换成 `https://` / `wss://`。证书是自签的，客户端要固定指纹。字段级说明见 [HTTP-API](https://github.com/DNTOF/SLDataAPI/wiki/HTTP-API)、[WS-Control-Protocol](https://github.com/DNTOF/SLDataAPI/wiki/WS-Control-Protocol)、[Voice-Forwarding](https://github.com/DNTOF/SLDataAPI/wiki/Voice-Forwarding)。未安装对应模块时，控制端点返回 `503`，`code` 为 `module_not_loaded`。

## 🔧 配置

路径：`LabAPI/configs/<端口或 global>/SLDataAPI/config.yml`。键名是 **snake_case**。

起步通常只改这些：

```yaml
verify_token: "your_secret_token"   # 必须改成强随机值
language: "zh-CN"                   # zh-CN 或 en
http_port: 8081
tls_mode: optional                  # off | optional | required

control_enabled: false              # 要远程控制再开
control_transport: http             # http 或 ws，二选一
```

改端口、`tls_mode`、`control_transport` 之后要重启。危险区、举报默认关闭。语音与录音由伴随插件 EchoExpress 的配置控制。`Config` 里 `round_replay` 默认 `true`，但安装器写出的初始配置把它设为 `false`。全部键、哪些能热重载、YAML 怎么写，见 [Configuration](https://github.com/DNTOF/SLDataAPI/wiki/Configuration)。升级前请先看 [Q&A](https://github.com/DNTOF/SLDataAPI/wiki/Q%26A) 与 [Module-Split-and-Upgrade](https://github.com/DNTOF/SLDataAPI/wiki/Module-Split-and-Upgrade)。

## 🔐 鉴权与安全

数据口用 `verify_token`，请求头：

```http
Authorization: Bearer <verify_token>
```

控制面、控制长连接和语音用 API Key。只能在服务器本地控制台管理，远程控制台执行这些命令会被拒绝：

```text
sldataapi apikey create <id> <duty|admin> [note]
sldataapi apikey list
sldataapi apikey revoke <id>
```

控制请求头二选一：`Authorization: Bearer <api_key>` 或 `X-SLDataAPI-Key: <api_key>`。明文只给一次，丢了就 `revoke` 再 `create`。磁盘上只存指纹。

危险区（全盘文件、远程终端、录音与回放读取、插件安装）、语音转发、录音上传和游戏内举报默认都是关的，要主动打开才会出现。分级授权、`root` Key、TLS 和出厂重置见 [Security-Model](https://github.com/DNTOF/SLDataAPI/wiki/Security-Model) 与 [Danger-Zone](https://github.com/DNTOF/SLDataAPI/wiki/Danger-Zone)。

## 📚 文档

| 页面 | 内容 |
|------|------|
| [Wiki 首页](https://github.com/DNTOF/SLDataAPI/wiki) | 总目录 |
| [HTTP-API](https://github.com/DNTOF/SLDataAPI/wiki/HTTP-API) | 数据口与常规控制 |
| [WS-Control-Protocol](https://github.com/DNTOF/SLDataAPI/wiki/WS-Control-Protocol) | 控制通道与事件 |
| [Voice-Forwarding](https://github.com/DNTOF/SLDataAPI/wiki/Voice-Forwarding) | 语音转发 |
| [Voice-Recording](https://github.com/DNTOF/SLDataAPI/wiki/Voice-Recording) | 录音格式与保留 |
| [Danger-Zone](https://github.com/DNTOF/SLDataAPI/wiki/Danger-Zone) | 危险区 |
| [Log-Usage](https://github.com/DNTOF/SLDataAPI/wiki/Log-Usage) | 日志空间与告警 |
| [Configuration](https://github.com/DNTOF/SLDataAPI/wiki/Configuration) | 配置项与热重载 |
| [Security-Model](https://github.com/DNTOF/SLDataAPI/wiki/Security-Model) | 鉴权、TLS、root Key |
| [Holiday-Features](https://github.com/DNTOF/SLDataAPI/wiki/Holiday-Features) | 节日功能 |
| [Q&A](https://github.com/DNTOF/SLDataAPI/wiki/Q%26A) | 常见问题 |
| [Building](https://github.com/DNTOF/SLDataAPI/wiki/Building) | 编译与部署 |
| [Development-Guide](https://github.com/DNTOF/SLDataAPI/wiki/Development-Guide) | 开发、测试与 CI |
| [Architecture](https://github.com/DNTOF/SLDataAPI/wiki/Architecture) | 架构 |
| [Ecosystem](https://github.com/DNTOF/SLDataAPI/wiki/Ecosystem) | 客户端与集成 |
| [Offline-Installer](https://github.com/DNTOF/SLDataAPI/wiki/Offline-Installer) | 离线安装器 |
| [Setting-Config-Assistant](https://github.com/DNTOF/SLDataAPI/wiki/Setting-Config-Assistant) | Setting 配置助手 |
| [Module-Split-and-Upgrade](https://github.com/DNTOF/SLDataAPI/wiki/Module-Split-and-Upgrade) | 模块拆分与升级 |
| [`installer/`](installer/) | 离线安装器源码与构建说明 |
| [`config-studio/`](config-studio/) | Setting 配置助手源码与构建说明 |
| [`docs/assets`](docs/assets) | 上文架构图 |
| [`docs/terminal-websocket.md`](docs/terminal-websocket.md) | 危险区终端的帧格式 |
| [`docs/danger-recordings-replay-plugins.md`](docs/danger-recordings-replay-plugins.md) | 录音、插件与回放的字段说明 |
| [`docs/scpsl-15-extensions.md`](docs/scpsl-15-extensions.md) | SCP:SL 15.0 扩展字段与事件 |

## 🌐 生态

| 项目 | 说明 |
|------|------|
| [SLConsole](https://github.com/DNTOF/SLConsole) | Android 管理与监控客户端，直连本插件，凭据只存本机 |
| [Foundation Console](https://github.com/DNT-118/FoundationConsole) | 服主自部署的 Web 管理平台，游戏服凭据留在平台后端 |
| [astrbot_plugin_sl_query](https://github.com/DNTOF/astrbot_plugin_sl_query) | 在 AstrBot 里查询服务器状态 |
| [AdaptedPluginSample](examples/AdaptedPluginSample) | 把自己的插件挂到 SLDataAPI 上的示例 |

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
