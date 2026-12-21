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

SLDataAPI 是跑在 SCP:SL 服务器上的 LabAPI 插件。它把人数、回合、玩家这些状态，连同远程控制和实时事件，收成 HTTP 与 WebSocket，控制台、面板和机器人可以直接接。需要时也可以转发语音，并按局留下录音。

## 📦 功能一览

| 模块 | 能力 |
|------|------|
| **数据查询** | 一次请求查看人数、回合、核弹、玩家、当前节日和已装插件的状态 |
| **远程控制** | 玩家、物品、回合、地图、广播、封禁、控制台、插件与文件等日常运维 |
| **实时事件** | 回合、进出、死亡、逃脱、核弹等游戏事件即时推送 |
| **节日玩法** | 糖果、棉花糖人和节日物品跟随游戏当前节日自动启用 |
| **语音转发** | 全频道语音经独立端口实时转发 |
| **语音录音** | 按玩家分轨保存，服务端可按需混音，也可上传到 WebDAV |
| **回合回放** | 记录局内移动，默认关闭；读取走危险区 |
| **举报** | 游戏内举报入口，默认关闭 |
| **审计** | 常规控制写入审计日志；危险区另有独立审计 |
| **危险区** | 全盘文件、远程终端、录音与回放读取、插件安装，默认全部关闭 |
| **日志空间** | 日志体积过大或危险区审计写失败时给出状态与告警 |
| **自动更新** | 定期检查正式发布，只安装验签通过的包 |
| **扩展** | 其它插件可注册为适配插件，经 SLDataAPI 暴露状态与操作 |

## 🚀 快速开始

### 1. 准备依赖

运行时还需要两个程序集，放到所有端口共享的全局依赖目录 `%AppData%/SCP Secret Laboratory/LabAPI/dependencies/global/`：

| 文件 | 从哪拿 | 缺了会怎样 |
|------|--------|------------|
| `0Harmony.dll` | [Harmony Releases](https://github.com/pardeike/Harmony/releases)，选 **net472**；已经装好 LabAPI 的机器上直接复制那一份即可 | 插件加载失败，或事件补丁不生效 |
| `Newtonsoft.Json.dll` | [NuGet](https://www.nuget.org/packages/Newtonsoft.Json) | 插件加载失败，或一启动就崩 |

用哪一个文件，见 [Building](https://github.com/DNTOF/SLDataAPI/wiki/Building)。

### 2. 安装插件

1. 从 [**最新 Release**](https://github.com/DNTOF/SLDataAPI/releases/latest) 下载 `SLDataAPI.dll`（或自行构建，见 [Building](https://github.com/DNTOF/SLDataAPI/wiki/Building)）
2. 放入 `%AppData%/SCP Secret Laboratory/LabAPI/plugins/global/`
3. 启动服务器。配置会自动出现在 `LabAPI/configs/<端口或 global>/SLDataAPI/config.yml`

### 3. 改口令并放行端口

1. 把 `verify_token` 改成强随机值，然后重启。出厂值或太弱的口令会把数据口关掉
2. 防火墙放行 `http_port`（默认 `8081`）。要听语音时再放行 `voice_port`（默认 `8082`）
3. 要远程控制时，在**服务器本地控制台**执行 `sldataapi apikey create <id> admin`（只看状态可以用 `duty`），并把 `control_enabled` 设为 `true`

### 4. 发出第一个请求

```bash
curl -H "Authorization: Bearer <verify_token>" http://<host>:8081/get_sl_data
```

接上之后，常用入口就这几个。每个端点的参数、错误码和示例在 Wiki，不在这里展开。

| 用途 | 怎么连 |
|------|--------|
| 看状态 | `GET http://<host>:8081/get_sl_data`，头里带 `verify_token` |
| 发控制 | `POST http://<host>:8081/control/...`，头里带 API Key。先把 `control_enabled` 打开，并且 `control_transport` 为 `http` |
| 控制长连接 | `ws://<host>:8081/control`，握手头里带 API Key。`control_transport` 要设为 `ws` |
| 听语音 | `ws://<host>:8082/ws`，头里带 API Key。先打开 `voice_enabled` |

`tls_mode` 不是 `off` 时，上面的地址可以换成 `https://` / `wss://`。证书是自签的，客户端要固定指纹。字段级说明见 [HTTP-API](https://github.com/DNTOF/SLDataAPI/wiki/HTTP-API)、[WS-Control-Protocol](https://github.com/DNTOF/SLDataAPI/wiki/WS-Control-Protocol)、[Voice-Forwarding](https://github.com/DNTOF/SLDataAPI/wiki/Voice-Forwarding)。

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

voice_enabled: false
voice_port: 8082
```

改端口、`tls_mode`、`control_transport` 和语音相关项之后要重启。危险区、录音、举报、回放默认都是关的。全部键、哪些能热重载、YAML 怎么写，见 [Configuration](https://github.com/DNTOF/SLDataAPI/wiki/Configuration)。升级前请先看 [Q&A](https://github.com/DNTOF/SLDataAPI/wiki/Q%26A)。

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
| [`docs/assets`](docs/assets) | 上文架构图 |
| [`docs/terminal-websocket.md`](docs/terminal-websocket.md) | 危险区终端的帧格式 |
| [`docs/danger-recordings-replay-plugins.md`](docs/danger-recordings-replay-plugins.md) | 录音、插件与回放的字段说明 |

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
