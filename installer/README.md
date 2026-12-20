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

界面是自定义黑白全窗口界面，不使用系统原生对话框。有图形环境时使用桌面窗口；需要终端时使用同一套黑白终端界面。中英文可切换。标题使用大号无衬线字，按钮为细白描边，步骤切换带淡入和位移，安装时显示进度动画和当前文件名。校验失败会立刻显示错误。Windows 图形启动不会另开控制台窗口。

界面字体包含 Barlow Condensed 与 Noto Sans，二者均为 SIL Open Font License。许可证文本位于 `installer/assets/fonts/`。

两个版本都会：

1. 先在默认位置查找 LabAPI（Windows：`%APPDATA%\SCP Secret Laboratory\LabAPI`；Linux：`~/.config/SCP Secret Laboratory/LabAPI`）。找到后，图形界面和终端界面都跳过填写目录。找不到时才显示填写页，并且必须填写绝对路径
2. 选择作用域 `global` 或端口目录（例如 `7777`）
3. 把核心 `SLDataAPI.dll` 写入 `LabAPI/plugins/<scope>/`
4. 安装仓内模块。加载器同时扫描 `plugins/<scope>/` 与 `plugins/<scope>/modules/`。若该端口目录里已经有模块 DLL，安装器继续写到插件目录；否则写入 `modules/`
5. 把选中的伴随插件 `EchoExpress.dll` / `HitINF.dll` 写入同一插件目录
6. 若尚无配置，则在 `LabAPI/configs/<scope>/SLDataAPI/config.yml` 写入初始配置，并生成强随机 `verify_token`
7. 把 `0Harmony.dll` 与 `Newtonsoft.Json.dll` 写入 `LabAPI/dependencies/global/`。已有同名依赖默认保留，只有选择覆盖时才替换
8. 提示重启后需要核对的事项

口令不会打印到屏幕。安装器把它写入配置，并另存为本机文件 `verify_token.once`，阅读后应删除。

危险区、控制面、语音在初始配置中保持关闭。已有 `config.yml` 默认保留。

## 安全约束

- 只写入上述插件目录、模块目录、配置目录和依赖目录
- `--labapi` 以及填写页只接受绝对路径
- 拒绝路径穿越、非法作用域名、符号链接和重解析点
- 下载只接受 HTTPS 与 GitHub Releases 白名单主机
- 缺少或不匹配 SHA-256 时拒绝安装，不留下目标 DLL
- 不把安装逻辑或载荷打进 `SLDataAPI.dll`

在线安装器从公开 GitHub 发布拉取资源，并核对 SHA-256。它不要求安装器旁另放 `payload/`。当前公开源的实际情况是：`DNTOF/SLDataAPI` 的预发布只提供旧的 `SLDataAPI-15.dll`，没有当前精简核心和仓内模块；`DNTOF/EchoExpress` 与 `DNTOF/HitINF` 没有公开发布。缺少任一当前文件时，在线安装会指出缺失的仓库和文件名，并拒绝安装。

## 构建

需要 Rust 工具链。构建离线版前先准备载荷：

```bash
python3 installer/prepare_payload.py
cargo build --release --manifest-path installer/Cargo.toml
```

`prepare_payload.py` 只接受当前源码构建出的核心、七个仓内模块、EchoExpress 与 HitINF，并打包已固定校验的 `0Harmony.dll`（Harmony 2.4.3 net472）和 `Newtonsoft.Json.dll`（13.0.3 net45）。缺少任一文件即失败。不会下载旧正式发布的 `SLDataAPI.dll`。

在线安装器在依赖缺失时，从 Harmony 的 GitHub 发布和 NuGet 上的 Newtonsoft.Json 13.0.3 下载，并核对压缩包与 DLL 的 SHA-256。

在线安装器只从公开下载源获取当前构建。公开源缺少当前文件时会写明仓库和文件名，不会改用未校验文件。

## 使用

直接运行对应程序进入图形或终端向导。

非交互示例：

```bash
./SLDataAPI-Setup-Offline --yes --labapi "/absolute/path/to/LabAPI" --scope 7777 --modules danger,map --companions echo
./SLDataAPI-Setup-Online --yes --labapi "/path/to/LabAPI" --scope global
```

## 验证

```bash
python3 installer/verify.py
cargo test --manifest-path installer/Cargo.toml -p setup-core
```
