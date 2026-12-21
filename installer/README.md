# SLDataAPI 安装器

独立于配置助手 `Setting` 的初始安装程序。核心插件 `SLDataAPI.dll` 不包含本安装器，也不携带安装载荷。

Copyright (C) 2026 DNT_OF  
SPDX-License-Identifier: Apache-2.0

本安装器用 Rust 编写，发布为自包含原生可执行文件，不需要另装运行时。当前只提供离线安装器 `SLDataAPI-Setup-Offline`，插件、模块、伴随插件和依赖都打在安装包内。

界面是自定义黑白全窗口界面，不使用系统原生对话框。有图形环境时使用桌面窗口；需要终端时使用同一套黑白终端界面。中英文可切换。标题使用大号无衬线字，按钮为细白描边，步骤切换带淡入和位移，安装时显示进度动画和当前文件名。校验失败会立刻显示错误。Windows 图形启动不会另开控制台窗口。

界面字体包含 Barlow Condensed 与 Noto Sans，二者均为 SIL Open Font License。许可证文本位于 `installer/assets/fonts/`。

Windows 安装器可执行文件嵌入黑白图标 `installer/assets/icons/setup.ico`，图形窗口也使用同一图标。Authenticode 签名只接受带 Code Signing 用途的证书，通过受保护环境变量 `AUTHENTICODE_PFX_PATH` 或 `AUTHENTICODE_PFX_BASE64` 以及 `AUTHENTICODE_PFX_PASSWORD` 提供。没有合适证书时，签名步骤会明确报告未签名。服务器 TLS 证书不能用于文件签名。

安装器会：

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

组件页用日常说法说明每个模块和伴随插件做什么，以及一般要不要装。核心始终安装。

## 安全约束

- 只写入上述插件目录、模块目录、配置目录和依赖目录
- `--labapi` 以及填写页只接受绝对路径
- 拒绝路径穿越、非法作用域名、符号链接和重解析点
- 缺少或不匹配 SHA-256 时拒绝安装，不留下目标 DLL
- 不把安装逻辑或载荷打进 `SLDataAPI.dll`

## 构建

需要 Rust 工具链。构建前先准备载荷：

```bash
python3 installer/prepare_companions.py
python3 installer/prepare_payload.py
cargo build --release --manifest-path installer/Cargo.toml -p setup-offline
```

GitHub Actions 会下载 SCP:SL 专用服务器 `public-beta` 的 Managed 程序集，仅作编译引用，不入库、不打进安装包。随后用当前源码和 `companion-sources.json` 中的固定修订编译真实插件 DLL，并打包正式离线载荷。`prepare_ci_payload.py` 只留给本地缺少游戏程序集时的编译测试，CI 保留的安装器不再使用占位载荷。正式离线安装包必须使用真实插件 DLL；构建脚本默认拒绝 `ci_stub` 占位载荷。没有合适的 Authenticode 证书时跳过签名，文件保持未签名。

`prepare_companions.py` 按 `companion-sources.json` 检出固定修订并构建伴随插件：EchoExpress 使用 `DNTOF/EchoExpress` 的 `cursor/fix-voicebridge-usage-race-088a` @ `c057b4a24ab7c189c9c2660378bd237e134762ea81f8ba6934f35f344cef2670`，HitINF 使用 `DNTOF/HitINF` 的 `wip/full-test-security-20261220` @ `872a04bbe2e55751db0ef752d9f13796401b30cda6a1683bd19ed14fd9785e14`。构建结果和实际使用的修订写入 `local-dlls/`。

`prepare_payload.py` 只接受当前源码构建出的核心、七个仓内模块，以及上述固定修订的 EchoExpress 与 HitINF，并打包已固定校验的 `0Harmony.dll`（Harmony 2.3.6 Fat，net48）和 `Newtonsoft.Json.dll`（13.0.3 net45）。缺少任一文件、来源记录不符，或仍是这两个仓库 main 分支的旧 DLL 时即失败。不会下载旧正式发布的 `SLDataAPI.dll`。

## 使用

直接运行 `SLDataAPI-Setup-Offline` 进入图形或终端向导。

非交互示例：

```bash
./SLDataAPI-Setup-Offline --yes --labapi "/absolute/path/to/LabAPI" --scope 7777 --modules danger,map --companions echo
```

## 验证

```bash
python3 installer/verify.py
cargo test --manifest-path installer/Cargo.toml -p setup-core
```
