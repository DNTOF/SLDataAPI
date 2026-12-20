# SLDataAPI 安装器

独立于配置助手 `Setting` 的初始安装程序。核心插件 `SLDataAPI.dll` 不包含本安装器，也不携带安装载荷。

Copyright (C) 2026 DNT_OF  
SPDX-License-Identifier: Apache-2.0

## 两个版本

按常见的离线 / 在线安装方式提供两个程序：

| 程序 | 作用 |
|------|------|
| `SLDataAPI-Setup-Offline` | 使用安装包内的插件文件完成初始安装，不下载插件 DLL |
| `SLDataAPI-Setup-Online` | 体积更小；从发布页拉取所需 DLL，核对 SHA-256 后再执行同一套初始安装 |

两个版本都会：

1. 定位 LabAPI 根目录（Windows：`%AppData%/SCP Secret Laboratory/LabAPI`；Linux：`~/.config/SCP Secret Laboratory/LabAPI`）
2. 选择作用域 `global` 或端口目录（例如 `7777`）
3. 把核心 `SLDataAPI.dll` 写入 `LabAPI/plugins/<scope>/`
4. 把选中的仓内模块写入 `LabAPI/plugins/<scope>/modules/`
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

当前公开的 SLDataAPI 正式发布提供核心 DLL。仓内模块与 EchoExpress / HitINF 若尚未出现在对应发布页，在线安装器会在选中这些组件时明确失败，而不会安装未校验文件。离线包可在本地备齐这些 DLL 后完成安装。

## 构建

需要 .NET 8 SDK。

```bash
dotnet build installer/SLDataAPI.Setup.Offline/SLDataAPI.Setup.Offline.csproj -c Release
dotnet build installer/SLDataAPI.Setup.Online/SLDataAPI.Setup.Online.csproj -c Release
```

Windows 与 Linux 使用同一套工程。发布时可分别指定 `win-x64` 与 `linux-x64`。

### 制作离线包

先准备核心、模块和伴随插件 DLL，再打包：

```bash
python3 installer/pack_offline.py \
  --from /path/to/built-dlls \
  --out installer/SLDataAPI.Setup.Offline/payload \
  --zip installer/SLDataAPI.Setup.Offline/payload/payload.zip
```

把 `payload` 目录或 `payload.zip` 与离线安装器放在一起；也可以在构建前把 `payload.zip` 放到离线工程的 `payload` 目录，使其嵌入安装器。

## 使用

交互安装：直接运行对应程序。

非交互示例：

```bash
./SLDataAPI-Setup-Offline --yes --labapi "/path/to/LabAPI" --scope 7777 --modules danger,map --companions echo --payload ./payload
./SLDataAPI-Setup-Online --yes --labapi "/path/to/LabAPI" --scope global
```

## 验证

```bash
python3 installer/verify.py
dotnet test tests/SLDataAPI.Installer.Tests/SLDataAPI.Installer.Tests.csproj -c Release
```

验证覆盖离线安装、在线安装、路径守卫，以及在线 SHA-256 不匹配时拒绝写入。
