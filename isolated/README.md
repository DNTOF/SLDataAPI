# 已独立拆分源码（不参与 SLDataAPI.dll 编译）

本目录下的源码对应已从 SLDataAPI 独立出去的公开插件项目：

- `Voice/` -> 独立公开项目 **EchoExpress**（语音流、多轨录音、时间线与混音）
- `Hitbox11/` -> 独立公开项目 **HitINF**（人体 11 区细分命中统计与公开事件库）

## 编译与运行时约定

1. `SLDataAPI.csproj` 通过 `<Compile Remove="isolated\**\*.cs" />` 彻底排除本目录，核心 `SLDataAPI.dll` **不编译、不包含**本目录下的任何源码。
2. Core 对语音录音与 11 区命中统计端点改为通过 `PluginEndpointRegistry` 桥接对应独立插件；未安装独立插件时返回 `503 module_not_loaded` 或安全降级，不影响核心运行。
3. 本目录仅保留纯逻辑源文件用于仓库内单元测试套件的回归链接验证。
