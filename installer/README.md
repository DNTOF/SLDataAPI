# SLDataAPI 安装器

独立于配置助手 `Setting` 的初始安装程序。核心插件 `SLDataAPI.dll` 不包含本安装器，也不携带安装载荷。

Copyright (C) 2026 DNT_OF  
SPDX-License-Identifier: Apache-2.0

本安装器用 Rust 编写，发布为自包含原生可执行文件，不需要另装运行时。

## 两个版本

| 程序 | 作用 |
|------|------|
| `SLDataAPI-Setup-Offline` | 使用安装包内的插件文件完成初始安装，不下载插件 DLL |
| `SLDataAPI-Setup-Online` | 体积更小；从发布页拉取所需 DLL，核对 SHA-256 后再执行同一套初始安装 |

界面是自定义黑白全窗口界面，不使用系统原生对话框。有图形环境时使用桌面窗口；Linux 经 SSH 管理时使用同一套黑白终端界面。中英文可切换。标题使用大号无衬线字，按钮为细白描边，步骤切换带淡入和位移，背景有克制的细线移动，安装时显示明显的进度动画和当前文件名。校验失败会立刻显示错误，不会被过渡动画盖住。

界面字体包含 Barlow Condensed 与 Noto Sans，二者均为 SIL Open Font License。许可证文本位于 `installer/assets/fonts/`。

两个版本都会：

1. 定位 LabAPI 根目录（Windows：`%AppData%/SCP Secret Laboratory/LabAPI`；Linux：`~/.config/SCP Secret Laboratory/LabAPI`）
2. 选择作用域 `global` 或端口目录（例如 `7777`）
3. 把核心 `SLDataAPI.dll` 写入 `LabAPI/plugins/<scope>/`
4. 安装仓内模块。加载器同时扫描 `plugins/<scope>/` 与 `plugins/<scope>/modules/`。若该端口目录里已经有模块 DLL，安装器继续写到插件目录；否则写入 `modules/`
5. 把选中的伴随插件 `EchoExpress.dll` / `HitINF.dll` 写入同一插件目录
6. 若尚无配置，则在 `LabAPI/configs/<scope>/SLDataAPI/config.yml` 写入初始配置，并生成强随机 `verify_token`
7. 检查 `LabAPI/dependencies/global/` 中的 `0Harmony.dll` 与 `Newtonsoft.Json.dll`
8. 提示重启后需要核对的事项

口令不会打印到屏幕。安装器把它写入配置，并另存为本机文件 `verify_token.once`，阅读后应删除。

危险区、控制面、语音在初始配置中保持关闭。已有 `config.yml` 默认保留。

## 安全约束

- 只写入上述插件目录、模块目录和配置目录
- 拒绝路径穿越、非法作用域名、符号链接和重解析点
- 下载只接受 HTTPS 与 GitHub Releases 白名单主机
- 缺少或不匹配 SHA-256 时拒绝安装，不留下目标 DLL
- 不把安装逻辑或载荷打进 `SLDataAPI.dll`

当前公开的 SLDataAPI 正式发布仍是旧核心，且不包含仓内模块。EchoExpress 与 HitINF 目前没有可用的 latest 发布。在线安装器因此优先读取安装器旁经过 SHA-256 校验的完整 `payload/`。若发布页返回旧核心，或组件缺失且本地也没有对应载荷，安装会明确失败，不会安装未校验文件。

## 构建

需要 Rust 工具链。构建离线版前先准备载荷：

```bash
python3 installer/prepare_payload.py
cargo build --release --manifest-path installer/Cargo.toml
```

`prepare_payload.py` 只接受当前源码构建出的核心、七个仓内模块、EchoExpress 与 HitINF。缺少任一文件即失败。不会下载旧正式发布的 `SLDataAPI.dll`。

在线安装器优先使用安装器旁经过 SHA-256 校验的完整 `payload/`。当前公开 GitHub 发布不能提供这些精简组件；若本地载荷也没有，安装会明确失败。

## 使用

直接运行对应程序进入图形或终端向导。

非交互示例：

```bash
./SLDataAPI-Setup-Offline --yes --labapi "/path/to/LabAPI" --scope 7777 --modules danger,map --companions echo
./SLDataAPI-Setup-Online --yes --labapi "/path/to/LabAPI" --scope global
```

## 验证

```bash
python3 installer/verify.py
cargo test --manifest-path installer/Cargo.toml -p setup-core
```
