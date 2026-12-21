# SLDataAPI Config Studio

纯原生 Rust 编写的 SLDataAPI 配置与模块管理助手，提供共享核心库（`studio-core`）、桌面图形界面（`sldataapi-studio-gui`）与终端界面（`sldataapi-studio-tui`），零 WASM 依赖，单文件绿色运行。

## 功能概览

- **106 项配置全覆盖**：内置 `SLDataAPI/config.yml`（74 项）、`EchoExpress/config.yml`（18 项）、`HitINF/config.yml`（14 项）的全部配置键与通俗中文说明，以及 9 个模块元数据和 DisplayKit 内置常量。
- **游戏版本自动探测**：自动扫描本机 LabAPI 目录并只读展示探测到的游戏版本；未找到本地服务器目录时自动进入演示模式，不污染磁盘。
- **真实 YAML 读写、Diff 与自动备份**：保存前自动生成 `.bak` 时间戳快照并原子写入，支持实时查看 Unified Diff 与一键回滚；未安装模块的配置键自动跳过写入。
- **真实端点配置（`SLDataAPI/apikey.config`）**：内置核心、DangerZone、Replay、DisplayKit、WebDav、Map、SlPlayer、Reports、EchoExpress、HitINF 的完整真实端点目录，支持可视化开关 26 项 `endpoint_catalog`、配置 `duty` 值班模板读写权限、快捷编辑监听端口/加密模式并无损保留已有 API Key 指纹。
- **模块探测与 SHA-256 校验拉取**：探测已安装的模块 DLL，支持从 GitHub Releases 拉取预编译资产并校验 SHA-256。

## 目录结构

- `crates/studio-core`：共享配置 Schema、自动探测、YAML 读写、Diff、`.bak` 备份回滚与模块拉取核心库
- `crates/studio-gui`：原生桌面 GUI（`eframe` / `egui` glow 渲染，暖浅灰白工程风 + 深石墨暗色主题，自动加载系统中文字体）
- `crates/studio-tui`：原生终端 TUI（`ratatui` + `crossterm`，深炭三窗格布局，面向 Linux VPS / SSH 与 Windows 终端）

## 构建与运行

```bash
# 运行全部单元测试
cargo test --workspace

# 编译 Linux 原生 Release，并生成交付文件 bin-artifacts/Setting（终端 TUI）
cargo build --release --workspace
mkdir -p bin-artifacts
cp target/release/sldataapi-studio-tui bin-artifacts/Setting

# 交叉编译 Windows x86_64，并生成交付文件 bin-artifacts/Setting.exe（桌面 GUI）
cargo build --release -p studio-gui --target x86_64-pc-windows-gnu
cp target/x86_64-pc-windows-gnu/release/sldataapi-studio-gui.exe bin-artifacts/Setting.exe

Windows 配置助手可执行文件嵌入黑白图标 `config-studio/assets/icons/setting.ico`，图形窗口也使用同一图标。Authenticode 签名规则与安装器相同：没有合适的代码签名证书时，文件保持未签名。

# 界面语言：默认按 SLDataAPI/config.yml 的 language，其次系统语言；可用 --lang zh|en 指定。
# 运行中切换：桌面 GUI 点击顶部「中 / EN」，终端 TUI 按 L。

# 无头自检（不启动界面）
./bin-artifacts/Setting --check --demo
```

## 开源协议

本项目基于 [Apache-2.0](LICENSE) 协议开源。
