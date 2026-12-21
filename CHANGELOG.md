# Changelog

## [v2.6.5-preview2_MEGAPATCH] - 2026-12-21

### 2.6.5-preview2（代号 MEGAPATCH）— 合入 `main`、模块化、离线安装器与 Setting

本预发布版本（GitHub Pre-release，tag `v2.6.5-preview2_MEGAPATCH`）把模块化拆解、独立离线安装程序和配置助手收拢到 `main`（`0bf9fd1`）。面向 **SCP:SL 15.0**（当前 `Plugin.RequiredApiVersion` 为 `2.0.0`）。**SCP:SL 14.x 服务器请继续使用正式版 2.6.4 Profundis**。自动更新不会把本预发布推给生产服。完整的 15.0 预览适配与安全审计改动见上一份预览 [v2.6.5-preview_MEGAPATCH](https://github.com/DNTOF/SLDataAPI/releases/tag/v2.6.5-preview_MEGAPATCH)。

- **合入 `main`**：预发布源码与当前维护线都在 `main` 上推进，不再使用 `preview/*` 分支承载预发布。CI 工作流 `.github/workflows/functional-tests.yml` 在推送、Pull Request 与手动触发时运行逻辑测试，并编译安装器与配置助手。
- **核心瘦身与模块化**：主插件 `SLDataAPI.dll` 由 `SLDataApiModuleHost` 发现并加载 7 个仓内模块：`DangerZone`、`Replay`、`Map`、`DisplayKit`、`Reports`、`SlPlayer`、`WebDav`。模块 DLL 名为 `SLDataAPI.Module.*.dll`，可放在插件目录或同级 `modules/`。未加载对应模块时，相关端点统一返回 `503 module_not_loaded`，不阻止核心启动。旧的受限文件管理并入 DangerZone 模块。
- **伴随插件**：语音流转发与分轨录音拆到独立插件 **EchoExpress**；11 区命中统计拆到独立插件 **HitINF**。核心通过 `PluginEndpointRegistry` 桥接；未安装时相关入口返回 `503 module_not_loaded` 或按横幅显示为关闭。启动横幅读取 EchoExpress 的实时语音与录音状态。
- **独立离线安装器（`installer/`）**：发布 `SLDataAPI-Setup-Offline`（Linux）与 `SLDataAPI-Setup-Offline.exe`（Windows）。CI 下载 SCP:SL 专用服务器 `public-beta` 的 Managed 程序集**仅作编译引用**，不入库、不打进安装包；再用当前源码编译真实插件 DLL，打包核心、七个仓内模块、固定修订的 EchoExpress / HitINF，以及校验过的 `0Harmony.dll` 与 `Newtonsoft.Json.dll`。正式离线包拒绝占位载荷。安装器默认不覆盖已有依赖；若尚无配置则写入初始 `config.yml` 并生成强随机 `verify_token`。
- **配置助手 Setting（`config-studio/`）**：发布 `Setting`（Linux TUI）与 `Setting.exe`（Windows GUI）。可读写 SLDataAPI / EchoExpress / HitINF 配置、探测已安装模块，并编辑 `apikey.config` 端点目录。插件启动后按平台从 GitHub Releases 尝试拉取对应文件，校验 SHA-256 后写入配置目录。
- **独立 `SLDataAPI.dll` 发布附件**：本预发布同时附带独立主插件程序集 `SLDataAPI.dll`，供自动更新检查与替换，避免只发安装器而阻断后续升级路径。同批附件还有离线安装器、Setting 与 `SHA256SUMS.txt`。
- **升级后按审计日志按需安装仓内模块（`Services/AuditModuleUsage.cs`、`Services/ModuleDllFetcher.cs`、`Services/ModuleAuditMigration.cs`、`Plugin.cs`、`Config.cs`）**：模块化核心启动时、模块发现之前，读取配置目录中的 `control_log.json`、`danger-audit.log`、`terminal-audit.log` 及功能残留（`reports.json`、`config.yml` 开关、回放压缩包），把历史 HTTP 路径 / 终端事件映射到 `DangerZone` / `Replay` / `Map` / `DisplayKit` / `Reports` / `SlPlayer` / `WebDav`。缺失模块从匹配当前版本的 GitHub Release 拉取独立 DLL 或 `SLDataAPI.Modules.zip`，经 SHA-256（资产 `digest` 或 `SHA256SUMS.txt`）校验后原子写入 `modules/`，已存在的 DLL 绝不覆盖。配置项 `auto_install_modules_from_audit` 默认开启，关闭后完全手动放置模块。完成标记 `module_audit_migration.json` 保证幂等；校验失败 fail-closed，不留下半成品 DLL，下次启动可重试。新增 `AuditModuleMigrationTests`。CI 在保留离线安装器的同时，把 7 个模块 DLL 与模块包列入未来 preview 发布资产。
- **文档**：README 与 Wiki 按模块化结构、离线安装器、Setting 以及 14.x / 15.0 兼容边界更新。

### English

This GitHub Pre-release consolidates modularization, the standalone offline installer, and the Setting config assistant onto `main` (`0bf9fd1`). It targets **SCP:SL 15.0**. **SCP:SL 14.x servers should stay on the formal 2.6.4 Profundis release.** Auto-update does not push this pre-release to production servers.

- **`main`-only workflow**: pre-release sources live on `main`; CI compiles plugin DLLs, the offline installer, and Setting. Game Managed assemblies are compile references only and are not committed or packed.
- **Modular host**: `SLDataAPI.dll` loads seven in-repo modules (`DangerZone`, `Replay`, `Map`, `DisplayKit`, `Reports`, `SlPlayer`, `WebDav`) from the plugin directory or `modules/`. Missing modules return `503 module_not_loaded`.
- **Companion plugins**: voice/recording moved to **EchoExpress**; 11-zone hit stats moved to **HitINF**.
- **Offline installer**: `SLDataAPI-Setup-Offline` / `.exe`, packed with CI-built real plugin DLLs.
- **Setting**: `Setting` / `Setting.exe` config assistant.
- **Standalone `SLDataAPI.dll`**: kept as a release asset so auto-update can still replace the core assembly.
- **Audit-log module install after upgrade**: on modular-core startup, historical `control_log.json` / `danger-audit.log` / `terminal-audit.log` entries map to the seven in-repo modules. Missing `SLDataAPI.Module.*.dll` files are downloaded from the matching GitHub Release (or `SLDataAPI.Modules.zip`), SHA-256 verified, and written atomically into `modules/` without overwriting existing files. Toggle: `auto_install_modules_from_audit` (on by default).

## [v2.6.5-preview_MEGAPATCH] - 2026-12-13

### 2.6.5p（2.6.5-preview，代号 MEGAPATCH）— SCP:SL 15.0 预览适配与探测

本预发布版本（`2.6.5p` / `2.6.5-preview`，程序集版本 `2.6.5.0`）面向 SCP:SL 15.0 public-beta（拆包程序集与 LabAPI 2.0.0）做预览适配与探测，已完成 14.2.8 / 15.0 双目标编译与纯逻辑单元测试验证，保持对 SCP:SL 14.x / LabAPI 1.1.7 的向后兼容；并已完成本机 SCP:SL 15.0 实服空服启动、数据面、WS 控制面与核心安全加固验证；真人进服场景（客户端画面渲染、单播、玩家描边、SCP-953、混沌装甲车、语音转发等）仍属预览验证，下列条目中标注“待 15.0 实服验证”的部分以此为准：

- **15.0 拆包程序集条件编译与引用（`SLDataAPI.csproj`、`Plugin.cs`）**：按 `$(SCPSL_DIR)` 文件存在性条件引入 `Northwood.SCPSL`、`Northwood.Versioning`、`DigitalDust`、`Northwood.Centrals`、`Northwood.UnityTools` 以及仅 15.0 DisplayKit 所需的 `UnityEngine.UIElementsModule` / `UnityEngine.TextRenderingModule`（全部 `Private=false`），并在检测到 `Northwood.SCPSL.dll` 时自动定义 `SCPSL15` 编译常量；`Plugin.RequiredApiVersion` 按编译目标自动切换（15.0 构建为 `2.0.0`，14.x 构建保持 `1.1.7`），旧版 14.x 编译环境无需额外配置。
- **跨拆包反射查找与迁移别名（`Services/ReflectionLookup.cs`、`Capture/CommandOutputCapture.cs`）**：`FindType` 自动识别并剥离旧版程序集限定名（`Assembly-CSharp` / `Assembly-CSharp-firstpass`），按 15.0 拆包与 14.x 程序集优先级跨程序集解析，内置 15 对 14.x ↔ 15.0 迁移/改名类型双向别名（涵盖 `ItemType`、`ItemCategory`、`ItemTierFlags`↔`InventorySystem.Items.ItemFlags`、`BreakableWindow`↔`MapGeneration.Spawnables.BreakableGlass`、`DecontaminationController` 内嵌枚举/阶段外提、`Scp914`↔`Scp914Room`、`ParticleDisruptorItem`↔`ParticleDisruptorFirearm`、`PocketDimension`↔`PocketDimensionRoom`、`TeslaDamageHandler`、`CentralServer`、`ItemIdentifier`、`ItemSerialGenerator`、`LastHumanTracker`），新增 `FindFirstType` 与 `FindFirstMember`；`CommandOutputCapture` 的 `CommandSender` 查找同步接入跨程序集回退。
- **独立游戏版本与节日探测（`Services/GameVersionInfo.cs`、`Services/HolidayFeatures.cs`）**：新增无 Unity/LabAPI 依赖的纯逻辑版本解析与反射探测模块，兼容 14.x（`Assembly-CSharp`）与 15.0（`Northwood.Versioning`）下的 `GameCore.Version` / `BuildData`（含 `public-beta` 预发布后缀与 `ActiveHoliday`）；`HolidayFeatures.GameVersion()` / `ActiveHoliday()` 通过 `NoInlining` 隔离直接访问并接入跨程序集反射安全降级。
- **15.0 兼容恢复壳自识别与 2×2 矩阵加固（`Services/Sl15CompatRecovery.cs`）**：拆分宿主运行环境探测（`Is15Runtime()` / `EvaluateIs15Runtime()`，仍供 `UpdateChecker` 按宿主挑选 15.0 资产）与构建不匹配判定（`IsIncompatible15Runtime()` / `IsCurrentBuildTargeting15()`）；15.0 原生构建在 15.0 宿主上不再误报兼容告警或触发自覆盖，异常兜底触发恢复时同样按实际宿主版本决定资产（14.x 宿主绝不下载 `SLDataAPI-15.dll`）。
- **LabAPI 1.2 设施接口双版本兼容（`Control/ControlController.Features.cs`、`Services/ScpSl15Compat.cs`）**：移除对已改名包装类 `LabApi.Features.Wrappers.Scp914` 与已删除属性 `Decontamination.ServerTime` 的编译期硬绑定，改为经进程级缓存的反射成员双版本读取 `Scp914Room` / `Scp914` 与 `ElapsedTime (float)` / `ServerTime (double)`（保持外部 JSON `server_time` 与 `scp914` 字段兼容）；`/control/map/status` 的发电机列表仅在 15.0 构建（`#if SCPSL15`）下扩展区分地表 `EmergencyGenerator` 与常规 `Scp079Generator`（详见下方应急发电机条目，14.x JSON 结构完全不变；15.0 实服待验证）。
- **15.0 新增角色、状态效果、房间、电梯与地图网格适配（`Services/ScpSl15Compat.cs`、`Services/Localization.cs`、`Services/HitboxStatsPolicy.cs`、`Capture/HitboxStatsBridge.cs`、`Capture/HitboxFineHintPatch.cs`、`Control/ControlController.cs`、`Map/MapLayoutService.cs`）**：
  - 本地化新增 15.0 角色 `Scp953`（`SCP-953`）与 `DrivableChaosCar`（`混沌装甲车` / `Chaos Insurgency Car`）；补全 15.0 改名/新增 8 个房间的 `RoomText` 中英文映射（既有 14.x 房间名保持原样回退），新增多层房间垂直子层 `RoomLevelText`（`Main` / `NukeSilo` / `Hcz049Sublevel`）、`EffectText`（覆盖 15.0 新状态效果 `BarbedWire`、`Grappled`、`Hexed`、`MouseLock` 及常用效果）与 `ElevatorText`（覆盖 14.x 全部电梯与 15.0 新增 8 个电梯组）；
  - `/control/player/effects` 效果别名表迁入纯逻辑 `ScpSl15Compat.ResolveEffectCanonicalName`，兼容既有 14.x 全部别名并补充 15.0 新状态效果别名（`barbed_wire`/`wire`、`grapple`/`scp953grapple`、`hex`/`bewitched`、`mouse_lock`/`lockmouse`，15.0 实服待验证）；
  - 枪械命中部位统计显式排除 `DrivableChaosCar`（归属 `Team.OtherAlive`，游戏侧 `IsHuman` 为 `true`）及全部 `Scp*` 角色，防止载具受击污染人体解剖统计（15.0 实服待验证）；
  - `/control/map/facility` 灯光控制双向兼容 14.x `Outside` 与 15.0 `SzExterior`；电梯控制改为动态枚举别名解析并新增 15.0 电梯别名（`LczC` / `LiftC`、`Scp914` / `914`、`SzMiniwave` / `Miniwave`，15.0 实服待验证）；
  - 修复 `MapLayoutService.ExportRooms()` 读取 `Vector3Int` 网格坐标的反射缺陷，兼容 15.0 可空 `MainCoords (Vector3Int?)` 与 `NotAlignedWithGrid`，并仅在 `#if SCPSL15` 下输出 `has_grid` / `not_aligned_with_grid` 与多层房间 `sublevels` 字段供回放房间查找表过滤无网格房间（14.x 保持原 9 字段结构不变；15.0 地表实服待验证）。
- **15.0 命中细分区 LabAPI 1.2 原生事件可选路径（预览实验项，默认关闭；`Config.cs`、`Services/HitboxFineEventQueue.cs`、`Capture/HitboxStatsBridge.cs`、`Capture/HitboxFineHintPatch.cs`、`Plugin.cs`）**：新增可热重载配置 `hitbox_fine_use_hitreg_event`（默认 `false`，保持既有 Harmony 路径不变，14.x 下忽略）；在 15.0 构建下开启时先订阅 `PlayerEvents.HitregApplyingDamage`（失败则告警并自动回退 Harmony 路径，`HitboxFineHintPatch` 改为判定实际激活态 `IsHitregEventActive` 确保回退时正常采集）再卸载 Harmony；原生事件处理器同步排除 `DisruptorHitregModule`、攻击者物品消耗阻塞、已死亡/无敌/出生保护受击者并镜像 `BuckshotHitreg` 单目标 `MaxHits` 弹丸上限，队列出队携带预期粗分区（`HitboxCoarse`）并早于 `damage <= 0` 返回消费以防零伤或被取消的命中遗留幻影条目（待 15.0 实服验证多弹丸与热重载切换）。
- **15.0 座机电话通话状态探测（预览，待 15.0 实服验证）与语音状态 JSON 修复（`Services/LandlineCallProbe.cs`、`Data/Models.cs`、`Services/DataCollector.cs`、`Control/ControlController.Features.cs`、`Voice/VoiceService.cs`）**：经进程级缓存反射读取 `LandlineCallManager.SyncPhoneUsers`（14.x 热路径零反射与零分配，非 `IDictionary`/`ICollection` 兜底容器亦按 `Type` 缓存反射成员），为 `/get_sl_data`、`/control/player/data`、语音 `/status` 与 WS `speaker` 帧补充 `on_landline` 布尔字段（14.x 或不可用时自动省略，不改变 14.x 输出结构）；同步修复 `VoiceService.BuildStatusJson()` 中 `role_code` 值尾部缺少闭合双引号的既有缺陷。
- **15.0 WS 低频事件预览扩展（`Services/WsEventBridge.cs`、`Services/WsEvent15Payloads.cs`）**：仅于 `#if SCPSL15` 逐项异常隔离注册 15 个 LabAPI 1.2 新增低频事件（`player_leaving`、`cassie_queued` / `cassie_played` / `cassie_finished` / `cassie_cancelled` / `cassie_queue_cleared`、`scp079_scan_started` / `scp079_scan_successful` / `scp079_scan_failed` / `scp079_lost_signal_changed`、`scp096_attacked_player` / `scp096_attacked_door` / `scp096_attacked_window`、`scp106_attacked`、`thrown_keycard_interacted_door`），统一做空参/异常隔离与逐项安全退订且不含 IP；同步在 `#if SCPSL15` 下的 `generator_activated` 事件中补充 `type` / `is_emergency` / `zone` 及按类型拆分计数（14.x 构建不受影响，15.0 实服待验证）。
- **15.0 新实体深度拼入：SCP-953 与 DrivableChaosCar（预览，待 15.0 实服验证；`Services/Scp953StateProbe.cs`、`Services/ChaosCarStateProbe.cs`、`Services/ScpSl15EntityBridge.cs`、`Data/Models.cs`、`Services/DataCollector.cs`、`Control/ControlController.cs`、`Control/ControlController.Features.cs`、`Replay/ReplayRecorder.cs`、`Replay/ReplayFrameBuilder.cs`、`Voice/VoiceRecorder.cs`）**：
  - **SCP-953 状态探测**：经进程级缓存反射安全读取 `Scp953Role` 伪装状态（`is_disguised` / `fully_disguised` / `fully_revealed` / `transitioning` / `disguise_progress` / `disguise_role` / `disguise_name` / `stolen_nickname` / `stolen_unit_id`；同步校正生成首帧/池重置时 `CurDisguiseProcess.Target == null` 引发的 `TargetDisguised` 假阳性）、Essence 精粹（`essence` / `max_essence` / `essence_regen_allowed` / `is_last_scp_standing` / `drain_cooldown`）及技能状态（`FoxHunt`、`Bewitch`、`Pounce` 与 `LandGrapple` 擒拿决策/目标摘要，不含 IP）；在 `/control/player/data` 输出完整 `scp953` 扩展块，在 `/get_sl_data` 输出精简 `PlayerInfo.scp953` 摘要，并在回放关键帧记录 `disguise_role`（伪装切换时立即触发单人关键帧）；非 SCP-953 角色与 14.x 下全部省略。
  - **DrivableChaosCar 载具坐标修正与状态探测**：按 15.0 程序集核对 `ChaosCarRole` 为单人驾驶沙盒角色（无乘客座位、`seat_mode: "driver_only"`）、未实现 `IHealthbarRole`（无载具血条、`has_health: false`），且未实现 `IFpcRole` 导致 LabAPI `Player.Position` 恒返回零向量；新增反射桥接优先从 `ChaosCarSynchronizer._frameToSend`（经父级 Transform 转换至世界坐标）及载具实例 Transform 还原真实世界位置、朝向、房间与区域（同时按 `UniqueLifeIdentifier` 识别并屏蔽 `ChaosCarSynchronizer.ResetObject()` 未清零导致的跨驾驶者对象池残留 `_frameToSend`），一并输出 `is_braking` / `steering_angle` / `free_flight` / `scale` / `motor_torque` / `brake_torque` 及驾驶者标识；同步修正 `/get_sl_data`（附精简 `vehicle` 摘要）、`/control/player/data`（附完整 `chaos_car` 块与正确 `position`/`room`/`zone`）、回放录制（实时轨迹 + 载具帧 `"vehicle": true` 标记）与语音分轨录音 `VoiceRecorder` 说话人时间线房间/区域快照（普通玩家与 14.x 零变更；待 15.0 实服验证载具驾驶与对象池复用表现）。
- **15.0 地表非网格房间、EmergencyGenerator 与新设施适配（预览，待 15.0 实服验证；`Services/ScpSl15FacilityLogic.cs`、`Services/ScpSl15FacilityProbe.cs`、`Services/ScpSl15Compat.cs`、`Map/MapLayoutService.cs`、`Map/MapExportService.cs`、`Control/ControlController.cs`、`Control/ControlController.Features.cs`、`Replay/ReplayRecorder.cs`、`Replay/ReplayFrameBuilder.cs`）**：
  - **地表新房间与多楼层房间**：`MapLayoutService.BuildLayout()` 对 `NotAlignedWithGrid == true` 的 15.0 地表房间（`SzExterior` / `SzGateA` / `SzGateB` / `SzCassie` / `SzGarage`）直接采用 `WorldspaceBounds` 真实边界矩形（消除 15 m 网格吸附变形，14.x 网格房间算法逐位不变），`#if SCPSL15` 下于布局与房间导出补充 `has_grid` / `not_aligned_with_grid` 及 `MultiLevelRoomIdentifier` 的 `sublevels`；新增 15.0 地表非网格房间最小包围盒兜底定位（`ScpSl15FacilityLogic.SelectTightestContainingRoomIndex` + `ScpSl15FacilityProbe.TryResolveRoomAtPosition`），在 `Room.TryGetRoomAtPosition` 15 m 射线漏检时优先选最小包含 `WorldspaceBounds`（避免大范围 `SzExterior` 遮蔽室内建筑），统一服务于装甲车、地表应急发电机、座机、危险设施以及 `#if SCPSL15` 下的回放/语音快照/玩家详情；`MapExportService.Export()` 兼容 `SingleRoomZoneGenerator._spawnPosition` 高度采集并在 `#if SCPSL15` 附加 `generators` 与 `facilities_15`；扩展房间别名解析（`SurfaceGateA`/`SurfaceGateB`/`SurfaceCassie`/`Garage`/`SurfaceGarage`/`CheckpointC`/`VT01`）。
  - **EmergencyGenerator 完整表示**：新增 `ResolveGeneratorRoom` 坐标兜底防止地表 `ParentRoom` 为空时丢失房间名；`#if SCPSL15` 下 `/control/map/status` 保持既有 `total`/`engaged` 字段不变的同时补充 `scp079_total`/`scp079_engaged` 与 `emergency_total`/`emergency_engaged`，单台条目补充 `zone`、`position`、`is_emergency` 及经缓存反射读取的应急发电机 `emergency` 状态（核爆后倒计时/强制启动）；回放 `map.json` 仅在 `#if SCPSL15` 下追加 `generators`（14.x 保持原结构）。
  - **15.0 新设施、广播台/座机状态与门梯控制安全加固**：`/control/map/status` 在 `#if SCPSL15` 下新增 `intercom` 广播台只读快照（基于 `IntercomRoom` 读取 `state`/`in_use`/`remaining_time`/`bypass_mode`/`override_display_text`，仅在 `Starting`/`InUse` 阶段附带当前发言者标识、规避冷却期残留 `_curSpeaker` 且不含 IP），并在 `facilities_15` 快照中汇总门包装类分类与未映射 `NameTag` 清单、`MultipleDoorController` 联动门组、`BarbedWireHazard`、`MetalGateHazard`、`EmergencyDoorRelease` 数量以及经静态 `LandlinePhone.AllInstances` 零场景扫描读取的 `landline_phones` 设施座机位置与通话状态；`/control/player/data` 在 `#if SCPSL15` 下追加 `noclip_active`（`Player.IsNoclipActive`）、`last_role`（`Player.LastRole`，空时省略）与多层房间垂直子层 `room_sublevel`（`MultiLevelRoomIdentifier.TryGetLevel`，非多层房间时省略）；`/control/map/facility` 批量门操作在 `#if SCPSL15` 下自动跳过 `DummyDoor` 与 `IgnoreRemoteAdmin` 不可交互门并统计 `skipped`，批量电梯操作（`scope=all`）在 `#if SCPSL15` 下过滤已销毁/预制体电梯并跳过地表小波次重生演出电梯（`MiniwaveElevatorChamber` / `SzMiniwaveSpawn*`）统计 `skipped`，同时防护 0 楼层门电梯跳过误发 `SetDestination(0)`；`FindDoor` 仅在 `#if SCPSL15` 下于既有 `DoorName`/`NameTag` 之后补充对象名与房间名回退，支持按 `Garage`/`SzGarage`/`HczCheckpointC`/`BulkDoor` 定位 15.0 无枚举门（14.x 匹配与输出行为保持不变，15.0 实服待验证）。
- **15.0 VoiceChat、广播台权限、伤害死因映射与物品属性扩展（预览，待 15.0 实服验证；`Voice/VoiceService.cs`、`Control/ControlController.cs`、`Control/ControlController.Features.cs`、`Services/ScpSl15Compat.cs`、`Services/ScpSl15DamageInfo.cs`、`Services/Localization.cs`、`Services/ReflectionLookup.cs`、`Plugin.cs`）**：
  - **VoiceChat 15.0 与 SCP-939 拟声/广播台适配**：按 15.0 程序集核对服务端语音包与 `OpusDecoder.Decode` 仍保持 48 kHz / 单声道 / 10 ms（480 采样），既有录音与混音链路无需改动；为 SCP-939 拟声录音（`VoiceChatChannel.Mimicry`，客户端独立 `OpusEncoder`）新增独立 `MimicryDecoders` 与去重表，防止主麦与拟声并发（含 15.0 Intercom 拟声广播）相互污染解码状态；在 `#if SCPSL15` 下于 `SendingVoiceMessage` 中对齐 `StandardVoiceModule.ValidateReceive` 优先级（回合结算阶段 `RoundSummary.SummaryActive` 除 `Mimicry` 外优先映射为 `RoundSummary`，非结算阶段满足 `Intercom.CheckPerms` 映射为 `Intercom`），使实时语音流与分段录音频道归类与游戏一致；
  - **全局对讲机权限与 `ServerIsSending` 兼容**：`/control/admin/state`（`intercom` 字段）在 `#if SCPSL15` 下改为直接写入 LabAPI 1.2 的 `Player.IsGlobalIntercomEnabled`，避免沿用反射写 `VoiceModuleBase.CurrentChannel` 触发 15.0 的 `ServerIsSending = true` 副作用；`/control/player/data` 仅在 `#if SCPSL15` 下附带 `is_global_intercom_enabled`（14.x 保持原行为与原字段不变）；
  - **15.0 新伤害处理器死因与本地化**：新增纯逻辑 `Services/ScpSl15DamageInfo.cs` 与中英文死因文案 `Localization.DamageCauseText`，支持 `Scp953DamageHandler`（`Slash` / `Pounce` / `Grappled`）与 `_Scripts.Multiplayer_Core.PlayerStats.TeslaDamageHandler`（`PlayerTriggering` / `Scp079` / `Scp2176` / `Custom`）及常规伤害处理器识别，并在 `ReflectionLookup` 补充 `TeslaDamageHandler` 命名空间双向别名；`Plugin.OnPlayerDeath` 仅在 `#if SCPSL15` 下向 `player_died` WS 事件追加 `damage_type`、`death_cause_code`、`death_cause_detail` 与本地化 `death_cause`（14.x 载荷保持不变）；
  - **15.0 物品标记与稀有度输出**：`ControlController.Features.cs` 的 `/control/player/inventory` 与 `/control/player/data` 物品项仅在 `#if SCPSL15` 下追加 `flags`（`ItemFlags` 拆分为字符串数组，`None` 输出空数组 `[]`）与 `rarity`（`ItemRarity`），14.x 仍只输出 `{ type, serial }`；
  - **15.0 CASSIE 队列控制、自动字幕与受控玩家描边（预览，待 15.0 实服验证）**：`/control/map/status` 仅在 `#if SCPSL15` 下新增 `cassie` 播报队列只读快照（`is_speaking`/`queue_count`/`current`/`queued`）；`/control/cassie` 仅在 `#if SCPSL15` 下修复无译文时 `isSubtitles: true` 未启用 `SubtitleMode.Automatic` 的问题，并支持可选 `priority`、`glitch_scale` 与 `action: "clear" | "status"`；新增仅在 `#if SCPSL15` 注册的受控端点 `POST /control/admin/outline`（归属既有 `/control/admin/` 权限前缀，支持 `list`/`add`/`remove`/`clear` 及按观众过滤模式 `visibility: all | team | roles | viewers` 分别对应 `OutlineEffect` / `TeamBasedOutlineEffect` / `RoleBasedOutlineEffect` / `SelectionBasedOutlineEffect`，`list` 与 `add` 统一基于 `AllAvailableOutlines` 并内置单人 16 条上限、64 角色/64 观众上限与同 `Priority` 冲突防护以规避底层 `SortedSet<OutlineEffect>` 去重错位；14.x 构建未注册该路径且行为不变）。
  - **15.0 DisplayKit 受控屏幕 UI、广播台屏幕控制与 AdminToys 场景只读统计（预览，待 15.0 实服验证；`Auth/EndpointAcl.cs`、`Services/DisplayKitPolicy.cs`、`Services/DisplayKitService.cs`、`Services/ScpSl15FacilityLogic.cs`、`Services/ScpSl15FacilityProbe.cs`、`Control/ControlController.cs`、`Control/ControlController.Features.cs`、`Data/ControlModels.cs`、`Plugin.cs`）**：
    - 新增仅在 `#if SCPSL15` 注册的受控端点 `POST /control/admin/display`（归属既有 `/control/admin/` 权限前缀，`list` 只读，支持 `list`/`show`/`update`/`visibility`/`remove`/`clear`、9 宫格锚点、22 个官方 `FontType`、文本/字号/背景/边框/偏移/层级/TTL 定时销毁、全局与真实玩家单播，内置 16 画布硬上限、全建树期异常防泄漏、单播断连竞态检测、显式 `Font` 写入规避 15.0 beta `TextData` 脏位反转缺陷、握手完成补发显隐与非零 `SortOrder`、重设 TTL 时递增代数防旧协程误删、统一 `invalid_display_style` 校验错误码、长文本审计摘要，以及玩家离线、回合重置与插件停用自动回收；不触碰其它插件画布；待 15.0 实服验证客户端 UIElements 实际渲染）；
    - 新增仅在 `#if SCPSL15` 可用的 `POST /control/map/facility` `action: "intercom"` 子动作，支持覆盖/清除广播台实体屏幕文案（`IntercomRoom.OverrideDisplayText`，上限 512 字符）与重置/设定冷却时间（`reset` / `cooldown_seconds`；14.x 构建未开放该动作且错误提示不变）；
    - 在 `#if SCPSL15` 下的 `/control/map/status` 追加 `display_kit` 精简状态摘要、`round.authenticated_players`/`round.dummies` 计数拆分与 `facilities_15.admin_toys` 活动 AdminToys 分类计数汇总（跳过预制体与已销毁对象；14.x 构建零变更）；
    - 同步加固 `EndpointAcl.IsWriteOperation` 为零外部依赖的顶层 JSON 键值扫描器（防止嵌套对象、转义字符串、尾随杂字符/拼接对象或未加引号非法原语伪造 `"action":"list"` 绕过只读授权），按编译目标区分 15.0 只读子动作（`/control/cassie` `status`、`/control/admin/outline` `list`、`/control/admin/display` `list`）同时保证 14.x 保守视为写操作防越权。
- **全仓库反射与 Harmony 补丁目标系统性核查与加固（`Services/ReflectionLookup.cs`、`Map/MapExportService.cs`、`Capture/CommandOutputCapture.cs`、`Capture/HitboxFineHintPatch.cs`、`Control/ControlController.Features.cs`）**：
  - 修复 `ReflectionLookup.FindMember` 未沿基类链查找私有成员的缺陷（跳过索引器属性避免误抛异常），并同步修复 `MapExportService` 读取继承自 `AtlasZoneGenerator` 的私有 `_zoneHeight` 字段在 `EntranceZoneGenerator` / `LightContainmentZoneGenerator` 子类实例上失效的问题；
  - 扩充 `ReflectionLookup.MovedTypeAliases` 双向迁移别名表（累计覆盖 15 对 14.x ↔ 15.0 改名/外提/迁移类型）；
  - 新增纯逻辑 `ReflectionLookup.FindConcreteMethod`，接入 `CommandOutputCapture` 与 `HitboxFineHintPatch` 的全部 Harmony 目标方法解析：精确签名优先、自动跳过抽象方法（如 `CommandSender.Print(string)`），并在 `ServerConsole.AddLog` / `HitboxIdentity.Damage` 精确签名缺失时仅允许唯一兼容可选尾参的重载回退；
  - 为 `ControlController.Features.cs` 中隔离 `DummyUtils` 的辅助方法补齐 `NoInlining`，防止 Release 内联绕过前置类型探测。
- **生命周期退订成对与运行时稳健性加固（`Plugin.cs`、`Services/WsEventBridge.cs`、`Voice/VoiceService.cs`、`Services/DataCollector.cs`、`Replay/ReplayRecorder.cs`、`Services/ScpSl15EntityBridge.cs`、`Control/ControlController.cs`）**：
  - 修复 `Plugin.DisableCore()` 在 `voice_enabled: false` 时无条件退订 `PlayerEvents.SendingVoiceMessage` 及 `WsEventBridge.Unregister()` 裸退订 13 个基础事件在 LabAPI 1.2 `LabEvent.Remove` 中可能触发 `KeyNotFoundException` 并中断后续资源清理的问题（统一改为按订阅标记成对退订并全量逐项异常隔离）；
  - `VoiceService.Cleanup()` 补充清扫未进入 `Activities` 的孤立 `OpusDecoder` / `MimicryDecoders` 与去重键，避免 0 采样帧遗留原生解码器泄漏；
  - `DataCollector` 与 `ReplayRecorder` 采样热路径复用已计算的 `roleCode` 传入 `ScpSl15EntityBridge`，消除非 15.0 实体玩家的重复枚举字符串分配；`MapFacilityAction` 统一对 `action` 做首尾空白修剪。
- **安全审计加固（请求体规范化、WS 异步有界队列、Key 实时失效、可信代理与会话准入；`Control/ControlRequestBodyNormalizer.cs`、`Auth/EndpointAcl.cs`、`Services/HttpServer.cs`、`Control/WsBoundedSendQueue.cs`、`Control/WsControlService.cs`、`Auth/ApiKeySessionPolicy.cs`、`Auth/ApiKeyService.cs`、`Control/WsTerminalService.cs`、`Voice/VoiceService.cs`、`Auth/TrustedProxyPolicy.cs`、`Control/ControlAuth.cs`、`Auth/IpBanPolicy.cs`、`Control/WsSessionAdmissionPolicy.cs`、`Config.cs`）**：
  - HTTP 控制接口在权限判定与分发前统一校验请求体为 JSON 对象并以 `Formatting.None` 规范化重序列化（非对象/解析失败/裸 NUL 直接返回 400），`EndpointAcl.IsWriteOperation` 对非空且无法严格扫描的请求体一律 fail-closed 按写处理（覆盖 `inventory` / `plugins` / `slplayer` 等缺省只读端点），消除单引号、无引号键、注释与尾随 `\u0000` 等解析差异绕过；
  - `/ws/control` 每会话引入有界异步发送队列与独立单写者写循环，彻底移除 `_sendLock`，`PushEvent` / `BroadcastEvent` / `BroadcastIpBanned` 仅做非阻塞入队，队列满时立即判定慢消费者并以关闭码 `1013` 异步断开，主线程永不阻塞写 socket；
  - `ApiKeyService` 新增单调递增 `Generation`、`KeysChanged` 事件、可选 `expires_at` 过期字段与定时过期巡检；`WsControlService`、`WsTerminalService` 与 `VoiceService` 订阅后对已吊销、过期、删除或权限被降的会话立即以关闭码 `1008` 断开，`WsControlService.HandleCall` 入口实时复验 Key 状态并使用最新权限；
  - 新增热重载配置 `trusted_proxies`（支持单 IP 与 CIDR，默认空列表）：仅当 TCP 来源命中可信代理时才从右向左解析 `X-Forwarded-For` 取首个非可信代理地址作为客户端 IP，否则忽略 XFF；可信代理本身永不被鉴权锁定或自动封禁；鉴权锁定与 IP 封禁计数键改为 IPv4 按完整地址、IPv6 按 `/64` 前缀聚合；
  - 新增热重载配置 `ws_control_max_sessions_per_key`（默认 `8`，钳制 `1..32`）：为 `/ws/control` 强制单 Key 并发会话上限并在全局连接池中为 `root` 预留专属名额，满额时优先淘汰最旧的低权限会话（以关闭码 `1013` 断开并说明原因），无可淘汰对象则拒绝新连接。
- **安全审计低危项深度加固（沙箱路径、命令输出隔离、CASSIE 限流、富文本与画布隔离、兼容自愈策略、SSRF 防护、错误路径脱敏、日志防注入与敏感临时文件前置收紧；`Services/FileSandbox.cs`、`Capture/CommandOutputCaptureRouter.cs`、`Capture/CommandOutputCapture.cs`、`Services/CassiePolicy.cs`、`Services/RichTextSanitizer.cs`、`Services/DisplayKitPolicy.cs`、`Services/DisplayKitService.cs`、`Control/ControlMessageValidation.cs`、`Services/ScpSl15FacilityLogic.cs`、`Services/Sl15CompatRecovery.cs`、`Config.cs`、`Services/ConfigLive.cs`、`Services/OutboundUrlGuard.cs`、`Services/ErrorMessageSanitizer.cs`、`Services/LogSanitizer.cs`、`Log.cs`、`Services/PathPermissionHardener.cs`、`Services/TlsCertificateService.cs`）**：
  - `FileSandbox` 按运行时平台区分路径前缀比较语义（Linux 使用 `StringComparison.Ordinal`，Windows 使用 `OrdinalIgnoreCase`，提供纯逻辑显式重载便于测试），`EnsureNoReparsePoints` 改为按完整路径 `full` 自沙箱根下一级至目标逐级前缀校验每一级重解析点/符号链接；
  - `CommandOutputCapture` 迁移至纯逻辑 `CommandOutputCaptureRouter`，在命令实际执行线程按专用 `CommandSender` 实例与线程上下文严格隔离捕获，防止无关控制台输出混入及并发执行串号；
  - CASSIE 播报新增 `CassiePolicy`：`translation` 字幕限长 500 字符并过滤控制字符与 Unicode `Cf` 不可见字符，增加全局待播队列上限（默认 16，超限返回 `429 cassie_queue_full` 且不消耗限频配额）与按 API Key 滑动窗口限频（默认 5 次/30 秒，超限返回 `429 cassie_rate_limited`）；
  - DisplayKit、广播台实体屏幕与全服/私聊广播文本统一经 `RichTextSanitizer` 清除 Unicode `Cf` 不可见字符与控制字符，DisplayKit 与广播台屏幕剥离全部 TMP 富文本标签并转义未闭合起始符，广播/管理频道采用严格安全白名单（仅放行 `b`/`i`/`u`/`s` 与合法 `color`）；DisplayKit 画布键改为按创建者 Key 隔离且替换画布时先创建新画布再销毁旧画布（避免空窗与新建失败丢画布）；
  - 15.0 兼容自愈逻辑（`Sl15CompatRecovery`）严格遵守 `auto_update_install`（关闭时只输出告警，绝不自动安装）；开启时默认仅安装正式版，新增需重启配置项 `auto_update_compat_allow_prerelease`（默认 `false`）单独控制是否允许自动安装预发布版兼容包；
  - `slplayer fetch` 请求前经 `OutboundUrlGuard` 校验目标 URL 并解析全部 DNS 地址，拦截环回、私网（`10/8`、`172.16/12`、`192.168/16`、`100.64/10`、`fc00::/7`）、链路本地（`169.254/16`、`fe80::/10`）、未指定地址及云元数据地址（`169.254.169.254`），并以非自动跟随重定向探测逐跳校验每个跳转目标；
  - 客户端错误响应统一经 `ErrorMessageSanitizer` 脱敏异常消息中的 Windows/Unix/UNC/`file://` 绝对路径（替换为文件名或 `<path>`，保留正常接口路由与 HTTP/WS URL）；
  - 统一日志入口（`Log.cs`、`Plugin.cs` 兼容日志与 `VoiceRecorder` 时间轴）接入 `LogSanitizer`，转义 `\r`、`\n`、`\0`、C0/C1 控制字符及 `U+2028`/`U+2029`，防止日志注入伪造行；
  - `PathPermissionHardener` 新增先以 `0600`（Windows 先建空文件再写受保护 DACL）创建空 `.tmp` 文件再写入敏感载荷并原子替换的 `WriteSensitiveFileAtomically`，统一用于 TLS 密码/证书、API Key 与 IP 封禁持久化，消除敏感文件明文落盘前的权限窗口。
- **启动横幅动态版本探测（`Plugin.cs`、`Services/GameVersionInfo.cs`、`Services/StartupBanner.cs`）**：启动横幅不再写死 `LabAPI 1.2` / `SCPSL 15.0`，改为运行时经 `GameVersionInfo` 反射安全读取 LabAPI 版本（优先 `LabApiProperties`，不可用时回退已加载 `LabApi` 程序集元数据）与 SCP:SL 游戏版本（`GameCore.Version`），经 `StartupBannerVersion` / `StartupBannerContent.FormatVersionText` 规范化输出，探测失败时显示“未知”。
- **启动横幅语音 / 录音改读 EchoExpress 实况（`Plugin.cs`、`Services/EchoExpressBannerState.cs`、`Integrations/EchoExpressBannerProbe.cs`）**：语音流转发与分轨录音已拆到独立插件 EchoExpress 后，启动横幅不再把 SLDataAPI 残留的 `voice_enabled` / `voice_port` / `voice_record_enabled` / `voice_record_max_rounds` 当成当前生效状态。横幅改为读取 EchoExpress 桥接 status、公开 API 或插件配置；EchoExpress 未加载时显示语音关、录音关。`/control/logs/status` 的 recordings 摘要、`recordings.size_warning` 推送与日志告警保持不变。
- **文档与示例同步（`docs/scpsl-15-extensions.md`、`docs/danger-recordings-replay-plugins.md`、`docs/terminal-websocket.md`、`examples/AdaptedPluginSample/`）**：新增 15.0 扩展接口、事件、配置与权限契约文档，补充回放/录音 15.0 字段、终端 `1008 key_invalidated` 关闭码、可信代理/并发会话配置说明及适配插件示例双目标条件编译支持（遵循约定不在文档正文写入版本号）。
- **单元测试补充**：新增 `GameVersionInfoTests`、`ScpSl15CompatTests`、`HitboxFineEventQueueTests`、`LandlineCallProbeTests`、`WsEvent15PayloadsTests`、`Scp953StateProbeTests`、`ChaosCarStateProbeTests`、`ScpSl15FacilityTests`、`ScpSl15DamageInfoTests`、`DisplayKitPolicyTests`、`ControlBodyNormalizerTests`、`WsBoundedSendQueueTests`、`ApiKeySessionPolicyTests`、`TrustedProxyPolicyTests`、`WsSessionAdmissionPolicyTests`、`CommandOutputCaptureRouterTests`、`CassiePolicyTests`、`OutboundUrlGuardTests`、`ErrorMessageSanitizerTests`、`LogSanitizerTests` 与 `StartupBannerVersionTests`，扩展 `StartupBannerTests`（动态版本行格式化、构建元数据规范化与中英文“未知”回退）、`GameVersionInfoTests`（版本号规范化、程序集元数据读取与 LabAPI 属性/程序集回退）、`EndpointAclTests`（14.x/15.0 读写判定矩阵、顶层 JSON 防伪造与尾随杂字符/非法原语 fail-closed 用例）、`FileSandboxTests`（Linux 大小写敏感前缀与逐级重解析点前缀回归）、`ControlMessageValidationTests`（广播富文本白名单与 Unicode `Cf` 净化）、`DisplayKitPolicyTests`（TMP 剥离、按 Key 隔离与先建后删替换）、`ScpSl15FacilityTests`（广播台屏幕富文本与 `Cf` 净化）、`IpBanPolicyTests`（IPv6 `/64` 聚合持久化）、`TerminalFeatureTests`（`key_invalidated` 1008 关闭码）、`ReflectionLookupTests`（基类私有成员链查找、15.0 迁移别名与 Harmony 具体方法解析）、`Sl15CompatRecoveryTests`（宿主 × 构建 2×2 矩阵、`auto_update_install` 门控与预发布开关用例）、`TlsCertificateServiceTests`（敏感 `.tmp` 前置 `0600` 建空文件与写入顺序验证）、`LocalizationTests`、`ConfigLiveTests`（`trusted_proxies`、`ws_control_max_sessions_per_key` 与 `auto_update_compat_allow_prerelease` 默认值与重载分类）与 `ReplayFrameBuilderTests`（14.x 无 `has_grid` / 无 `generators` 兼容回归）。

## 2.6.4 Profundis

SLDataAPI **2.6.4 Profundis**（相对 2.6.3 Saluton），发布日期 **2026-12-12**。以 GitHub **正式版（Latest）**发布，程序集版本 **2.6.4** / **2.6.4.0**，强名称签名（公钥令牌 `3ec73bb20070fa9c`）。本版本按 **14.2.x / LabApi 1.1.7** 编译；此前安装 2.6.4-preview Profundis 预发布构建的服务器，更新检查会提示升级到本正式版。

### 修复与改进（正式版纳入）

- **内测功能转正（`adapted_plugin_actions`、`file_root_ws`、`round_replay`）**：三项功能正式转正，移除全部「内测 / 勿用于公网」标签与 `beta_` 前缀，默认开启（`adapted_plugin_actions: true`、`file_root_ws: true`、`round_replay: true`）；配置键同步改名为 `adapted_plugin_actions`、`file_root_ws`、`round_replay`、`replay_max_rounds`、`replay_max_frame_bytes`，**不保留旧 `beta_*` 键兼容**（旧键将被忽略，需改名后才会生效）；未启用的端点报错改为「功能未开启（config: …）」；WS `hello` 的 `beta` 数组改名为 `features`；回放列表项移除 `beta` 字段；启动横幅的「内测 勿用于公网」行改为中性的「扩展功能」行。`file_root_ws` 仍需配置 `file_root` 才会真正可用；`round_replay` 默认开启意味着每局会录制玩家移动回放，读取仍需危险区回放开关与 root Key。
- **配置热重载真正生效**：`HttpServer` 与 `/ws/control` 会话此前缓存启动时的 `Config` 实例，导致 `labapi reload configs` 后危险区门控仍按旧值判定（而 `/control/*` 已按新值）。现统一通过实时访问器读取当前配置；`Plugin.LoadConfigs()` 覆写后会对比前后配置，日志给出“立即生效”与“需重启”键名（仅键名）；重启项与启动时的配置快照比较，改回启动值不再告警。端口/TLS、`control_transport`、语音、回放录制、WebDAV、上报/控制日志存储、审计路径与自动更新开关保持仅重启生效，并写入 README。新增 `ConfigLiveTests`。
- **终端中文乱码**：Windows 下 `cmd.exe` / `powershell.exe` 以 OEM 代码页（简中 936/GBK）写管道，按 UTF-8 解码会乱码。`exec` 与 WS 交互终端的 stdout/stderr/stdin 现按 `terminal_encoding`（新增，默认 `auto`：Windows=OEM 代码页，其他系统=UTF-8；可填 `oem`/`ansi`/`utf-8`/代码页）编解码；Unity Mono 缺少 I18N 编码表时使用 Win32 `MultiByteToWideChar` 兜底，并正确处理双字节首字节跨块。非 Windows 行为不变。新增 `TerminalEncodingTests`（含真实 cmd/PowerShell 中文文件名回归）。
- **日志降噪**：每个控制通道连接的 INFO 降为开发者模式；改为按 `log_summary_interval_minutes`（默认 5）汇总一行 + 同一 IP 每小时首次一行；同一 IP + 同一错误码的重复 WARN 在 `log_throttle_seconds`（默认 60）内节流并带“已抑制 N 条”；终端会话开启 INFO 精简；语音心跳等降为开发者模式。审计文件与 `control_log` 仍逐条完整记录。新增 `LogNoiseTests`。
- **启动横幅重做**：改为 70 列 `=` 矩形框，按显示宽度对齐（CJK=2），逐行单次日志；长值缩进续行换行，不截断、不省略；版本号、指纹等每项只出现一次。新增 `developer_mode`（默认 `false`）：关闭时把端口/传输/TLS、语音/录音/回放、危险区与子开关、扩展功能压缩到尽量少的几行（学第三方插件紧凑 INFO 风格，仍保留矩形框），扩展功能与 API Key 数量写入框内，危险区终端最多保留一条短 WARN，完整指纹与长路径完全省略；开启时输出带标签的完整详情框（指纹、全部路径与限额），并恢复逐连接 INFO。zh-CN / en 对齐规则一致。新增 `StartupBannerTests`。
- **SCP:SL 15.0 临时兼容恢复壳（`Services/Sl15CompatRecovery.cs`）**：将 `Plugin.Enable`/`Disable` 核心逻辑经 `NoInlining` 隔离并将根命令延后至 `EnableCore` 注册；在 15.0 运行时（或加载异常提及 `Assembly-CSharp` / `MEC`）因程序集/类型缺失启动失败时，在后台单次绕过检查间隔与 `auto_update_install=false` 强制拉取兼容版本（优先 `SLDataAPI-15.dll`，回退 `releases?per_page=10` 允许预发布并跳过草稿），完整复用程序集/强名称真验签并按 SHA-256 去重后经 `.tmp` 原子替换磁盘 DLL（重启生效）；常规 `UpdateChecker` 稳定版策略不变。新增 `Sl15CompatRecoveryTests`。
- **5 分钟暴力破解自动 IP 封禁与本地控制台解封（`Auth/IpBanPolicy.cs`、`Auth/IpBanService.cs`）**：新增热重载配置 `auth_ban_threshold`（默认 `40`，`0`/负数关闭，钳制 `0..100000`），在 5 分钟滑动窗口内合并统计普通鉴权失败与 `auth_locked` 锁定期间的继续请求；环回地址（`127.0.0.0/8`、`::1`、`::ffff:127.x.x.x`、`localhost`）绝对免疫、永不计次或封禁；非环回地址达阈值立即永久封禁并原子写入 `ip-bans.json`（规范化 IPv4 映射 IPv6，容错缺失/损坏文件），后续 HTTP / WebSocket（含语音口）请求在入口处早于鉴权直接返回 `403 ip_banned`（限频记日志）；触发封禁时输出单条 WARN 并仅向已连接的 `root` `/ws/control` 会话推送 `security.ip_banned`（`duty`/`admin` 永不接收）；新增仅限本地控制台命令 `sldataapi ipban <list|unban <ip>|clear>`（解封同时清理失败计数与 `ControlAuth` 锁定状态）。新增 `IpBanPolicyTests`。
- **录音目录总大小告警（`Voice/RecordingUsagePolicy.cs`、`Services/RecordingUsageService.cs`）**：新增热重载配置 `voice_record_warn_total_bytes`（默认 `2147483648` = 2 GiB，`0`/负数关闭）；在启动时、每局录音定稿清理后与配置热重载时于后台线程递归扫描 `VoiceRecords` 总字节与文件数（IO 异常容错）；达到或超过阈值时仅在状态跃迁时输出单条 WARN 并向有权读取 `/control/logs/status` 的已连接 `/ws/control` 客户端推送 `recordings.size_warning`（`total_bytes` / `warn_total_bytes` / `file_count` / `exceeded`），回落时输出 INFO 并推送恢复事件，`/control/logs/status` 兼容性追加 `recordings` 摘要字段。新增 `RecordingUsagePolicyTests`。
- **缩短本地控制台重置命令**：新增简短子命令 `sldataapi reset`（保留 `sldataapi factory-reset` 与 `factoryreset` 完全向后兼容），第 1 步签发 120 秒有效加密随机 4 位数字确认码，第 2 步直接执行 `sldataapi reset <code>`（同时兼容旧版 `confirm <code> ERASE`；输错确认码立即作废要求重新生成）；重置同步清空 `ip-bans.json` 与内存封禁状态，继续保留三类审计日志、录音、回放与已安装游戏插件。同步更新 `FactoryResetPlanTests`。
- **收紧非 root 对 SLDataAPI 自身文件的保护（`AuditFileGuard`）**：新增 `apikey.config`、`apikey_once_*`、`ip-bans.json` 与 `sld_tls.*` 文件名规则（含 `.tmp`/`.bak` 变体），启动与配置热重载时原子注册 `SLDataAPI.dll` 自身、TLS 证书/密码文件、`ip-bans.json` 及 SLDataAPI 配置/数据目录，并在相对路径上补充 Windows 8.3 短目录名拦截；非 root `/control/files/*` 与 `/control/logs/*` 无法读取、写入、列表、stat，root 危险区行为不变。同步扩展 `AuditFileGuardTests`。
- **操作系统级目录与敏感文件权限加固（`Services/PathPermissionHardener.cs`）**：统一收紧 SLDataAPI 专用目录（配置/数据目录及专属 `VoiceRecords` / `Replays` / `danger-plugin-staging` / 审计子目录）与敏感文件（`apikey.config`、`apikey_once_*`、`ip-bans.json`、`sld_tls.pfx`/`sld_tls.pwd`、`control_log*`、`terminal-audit*`、`danger-audit*`、`danger-upload-index*`，含原子替换前的 `.tmp`）权限：Windows NTFS 下直接经 Win32 `advapi32.dll`（不依赖 `System.Security.AccessControl` 以兼容 Unity 嵌入式 Mono，不派生子进程）写入受保护 DACL，禁用继承并移除其它主体规则，仅授予 `SYSTEM`、`BUILTIN\Administrators` 与当前进程用户完全控制（目录 `OICI`，文件无继承）；Linux/Unix 下经 libc `chmod` 设为目录 `0700`、敏感文件 `0600`（不派生 Shell）。在启动、配置热重载、目录创建及每次写入/原子替换/追加后执行，内置严格路径安全守卫与符号链接防护（绝不修改共享父目录、系统目录、游戏目录或非敏感文件，绝不跟随符号链接），异常安全兜底并限频输出单条 WARN。新增 `PathPermissionHardenerTests` 与 `AuditAndUploadPermissionTests`。
- **枪械命中部位统计（`GET /get_hitbox_stats` 与 `/get_sl_data.hitbox_summary`）**：新增热重载配置项 `hitbox_stats_enabled`（默认 `true`）；使用独立 Harmony 实例（`com.dntof.sldataapi.hitbox`）前置采集 `HitboxIdentity.Damage` 的名称、相对身高与受击者局部横向偏移（经 `ConditionalWeakTable` 传递，失败时仅告警一次并安全降级至原生粗分区），结合 `PlayerEvents.Hurt` 仅统计人类有效枪械命中，保留忠实于游戏原生 `HitboxType` 的粗分区（`head`/`body`/`limb`），并优先按真实骨骼名称推导 11 个解剖细分区（`head`/`chest`/`stomach`/`left_upper_arm`/`left_forearm`/`right_upper_arm`/`right_forearm`/`left_thigh`/`left_calf`/`right_thigh`/`right_calf`；游戏将手臂标为 Body 时细分区仍判为手臂）；提供全局、按武器（上限 64）与按玩家（`dealt`/`taken`，上限 200）统计及 `?player_id=` / `?userid=`（兼容 `?user_id=`）/ `?recent=1`（最近 50 条校准环形缓冲），与 `/get_sl_data` 共用只读数据口鉴权，并在 `/get_sl_data` 顶层追加非阻塞 `hitbox_summary` 精简摘要；等待玩家与回合开始自动清零，回合结束保留供查询。新增纯逻辑 `HitboxStatsPolicy`、`HitboxStatsService` 与单元测试 `HitboxStatsTests`。

### English (fixes included in this release)

- **Beta features promoted to GA (`adapted_plugin_actions`, `file_root_ws`, `round_replay`)**: all internal-test / public-network warnings and the `beta_` prefix are removed and the three features are now enabled by default (`adapted_plugin_actions: true`, `file_root_ws: true`, `round_replay: true`). Config keys are renamed to `adapted_plugin_actions`, `file_root_ws`, `round_replay`, `replay_max_rounds`, and `replay_max_frame_bytes` with **no backward-compatible `beta_*` aliases** (old keys are ignored until renamed). Disabled-endpoint errors now read "Feature is disabled (config: …)"; the WS `hello` `beta` array is renamed `features`; the replay list items no longer carry a `beta` field; the startup banner's beta warning line became a neutral `Features` line. `file_root_ws` still requires `file_root` to be set; with `round_replay` on by default every round records movement replays (reading still needs the danger replay switch and the root key).
- **Hot reload really applies**: `HttpServer` and `/ws/control` sessions cached the startup `Config` instance, so danger gates ignored `labapi reload configs`. They now read the live config; `Plugin.LoadConfigs()` is overridden to diff old/new config and log which keys were applied and which need a restart (key names only). Restart-only keys are compared against the startup snapshot, so reverting to the startup value no longer warns. Ports/TLS, `control_transport`, voice, replay recording, WebDAV, report/control-log storage, audit paths and auto-update switches remain restart-only (documented in the README).
- **Terminal mojibake**: on Windows, `cmd.exe`/`powershell.exe` write the OEM code page (e.g. 936/GBK) to pipes. Exec and the interactive WS terminal now use `terminal_encoding` (new, default `auto`: OEM code page on Windows, UTF-8 elsewhere; also `oem`/`ansi`/`utf-8`/code page). A Win32 `MultiByteToWideChar` fallback covers Unity Mono without I18N tables and handles lead bytes split across chunks. Non-Windows is unchanged.
- **Log noise**: per-connection control-channel INFO is developer-only; a rate-limited summary (`log_summary_interval_minutes`, default 5) and a first-seen-per-IP line replace it; repeated identical WARNs per IP+code are throttled (`log_throttle_seconds`, default 60) with a suppressed count. Audit files and `control_log` still record everything.
- **Startup banner**: a 70-column `=` frame aligned by display width (CJK = 2), one log call per line, long values wrapped (never truncated), each fact printed once. New `developer_mode` (default `false`): off packs related facts onto a few lines (ports/TLS, voice/record/replay, danger zone, features), folds the features line and API Key count into the frame, and keeps at most one short WARN for the danger terminal; on keeps the full labeled block (fingerprint, all paths and limits) and restores per-connection INFO.
- **Startup banner voice/recording now follow EchoExpress live state (`Plugin.cs`, `Services/EchoExpressBannerState.cs`, `Integrations/EchoExpressBannerProbe.cs`)**: after voice streaming and per-player recording moved to the independent EchoExpress plugin, the banner no longer treats leftover SLDataAPI `voice_enabled` / `voice_port` / `voice_record_enabled` / `voice_record_max_rounds` as the live state. It reads EchoExpress bridge status, the public API, or plugin config; if EchoExpress is not loaded, voice and recording are shown as off. `/control/logs/status` recording summaries, `recordings.size_warning` pushes, and log warnings are unchanged.
- **Temporary SCP:SL 15.0 compatibility recovery shell (`Services/Sl15CompatRecovery.cs`)**: isolates `Plugin.Enable`/`Disable` core bodies via `NoInlining` and defers root command registration into `EnableCore`; on 15.0 assembly/type-load failures, triggers a single-flight background recovery download (preferring `SLDataAPI-15.dll`, falling back to `releases?per_page=10` allowing prereleases while skipping drafts), reusing full assembly/StrongName verification with SHA-256 skip and atomic `.tmp` replacement (restart required). Normal `UpdateChecker` keeps its stable-only policy.
- **5-minute brute-force auto IP ban & local console unban (`Auth/IpBanPolicy.cs`, `Auth/IpBanService.cs`)**: adds live-reloadable `auth_ban_threshold` (default `40`, `0`/negative disables, clamped `0..100000`) counting both failed auth attempts and `auth_locked` rejections in a 5-minute sliding window; loopback addresses (`127.0.0.0/8`, `::1`, `::ffff:127.x.x.x`, `localhost`) are permanently immune; non-loopback IPs reaching the threshold are banned permanently and persisted atomically to `ip-bans.json` (normalizing IPv4-mapped IPv6, tolerating missing/corrupt files), rejected before auth on HTTP and WebSocket (including voice) with `403 ip_banned` and throttled logging; emits one WARN and pushes `security.ip_banned` exclusively to connected `root` `/ws/control` sessions; adds local-console-only `sldataapi ipban <list|unban <ip>|clear>` (also clearing `ControlAuth` lock state). Added `IpBanPolicyTests`.
- **Recording directory total size warning (`Voice/RecordingUsagePolicy.cs`, `Services/RecordingUsageService.cs`)**: adds live-reloadable `voice_record_warn_total_bytes` (default `2147483648` = 2 GiB, `0`/negative disables); recursively scans `VoiceRecords` off the main thread on startup, after each round finalizes, and on config reload (tolerating IO errors); logs one WARN on transition to exceeded and INFO on recovery, pushing `recordings.size_warning` (`total_bytes`, `warn_total_bytes`, `file_count`, `exceeded`) to `/ws/control` sessions authorized for `/control/logs/status` (and appends an additive `recordings` summary to `/control/logs/status`). Added `RecordingUsagePolicyTests`.
- **Shortened local console reset command**: adds `sldataapi reset` (keeping `sldataapi factory-reset` as a backward-compatible alias) with a cryptographically random 4-digit numeric code valid for 120 seconds, confirmed directly via `sldataapi reset <code>` (while still accepting legacy `confirm <code> ERASE`; wrong codes invalidate the challenge and require regenerating); also wipes `ip-bans.json` and in-memory ban state while preserving all three audit logs, recordings, replays, and installed game plugins. Updated `FactoryResetPlanTests`.
- **Tightened non-root self-file protection (`AuditFileGuard`)**: adds protected filename rules for `apikey.config`, `apikey_once_*`, `ip-bans.json`, and `sld_tls.*` (including `.tmp`/`.bak` variants), atomically registers `SLDataAPI.dll`, TLS cert/password paths, `ip-bans.json`, and SLDataAPI config/data directories on startup and config reload, and adds Windows 8.3 short-name segment checks for relative paths across non-root `/control/files/*` and `/control/logs/*` without changing root danger-zone access. Expanded `AuditFileGuardTests`.
- **OS-level directory and sensitive-file permission hardening (`Services/PathPermissionHardener.cs`)**: unifies and hardens filesystem permissions for SLDataAPI-dedicated directories (config/data dirs and dedicated `VoiceRecords` / `Replays` / `danger-plugin-staging` / audit subfolders) and sensitive files (`apikey.config`, `apikey_once_*`, `ip-bans.json`, `sld_tls.pfx`/`sld_tls.pwd`, `control_log*`, `terminal-audit*`, `danger-audit*`, `danger-upload-index*`, including `.tmp` before atomic move) on startup, config reload, directory creation, and every write/atomic replace/append: on Windows NTFS, applies a protected DACL directly via Win32 `advapi32.dll` (bypassing `System.Security.AccessControl` for Unity embedded Mono compatibility, without spawning child processes), disabling inheritance, stripping other principals, and granting `FullControl` only to `SYSTEM`, `BUILTIN\Administrators`, and the current process user (`OICI` on dirs, no inheritance on files); on Linux/Unix, applies `0700` on dedicated dirs and `0600` on sensitive files via libc `chmod` without spawning a shell. Includes strict path-safety and symlink guards (never touches shared/parent/system/game directories or non-sensitive files, never follows symlinks) with best-effort throttled WARN handling. Added `PathPermissionHardenerTests` and `AuditAndUploadPermissionTests`.
- **Firearm hitbox statistics (`GET /get_hitbox_stats` and `/get_sl_data.hitbox_summary`)**: adds live-reloadable `hitbox_stats_enabled` (default `true`); uses a dedicated Harmony instance (`com.dntof.sldataapi.hitbox`) prefix on `HitboxIdentity.Damage` to capture hitbox name, relative height ratio, and victim-local lateral offset via `ConditionalWeakTable` (fail-safe fallback to native coarse stats on failure) paired with `PlayerEvents.Hurt` for valid human firearm hits. Keeps coarse zones (`head`/`body`/`limb`) faithful to the native `HitboxType` and derives 11 anatomical fine zones (`head`/`chest`/`stomach`/`left_upper_arm`/`left_forearm`/`right_upper_arm`/`right_forearm`/`left_thigh`/`left_calf`/`right_thigh`/`right_calf`) preferring real bone names (arms the game tags as Body still map to arm zones), per-weapon breakdown (capped at 64), per-player `dealt`/`taken` stats (capped at 200), `?player_id=` / `?userid=` (`?user_id=`) filtering, and `?recent=1` (50-entry calibration ring); uses the same read-only data-plane authentication as `/get_sl_data`, adds a non-blocking `hitbox_summary` field to `/get_sl_data`, resets on waiting-for-players/round-start, and remains readable after round end. Adds pure-logic `HitboxStatsPolicy`, `HitboxStatsService`, and `HitboxStatsTests`.

### 危险区重构（Danger Zone）、唯一 `root` Key、出厂重置、日志空间告警、按玩家分轨录音与服务端实时混音、插件上传安装及回合移动回放

- **回合移动回放（危险区只读 `/control/danger/replays/*`）**：
  - **配置与目录**：新增独立于语音录音的配置键 `round_replay`（默认 `true`）、`replay_max_rounds`（默认 `5`，`≤0` 取默认，钳制 `1..50`）与 `replay_max_frame_bytes`（默认 `33554432` = 32 MiB，`≤0` 取默认，钳制 `1 MiB..512 MiB`）；产物存放于与 `VoiceRecords` 同级的 `Replays/` 目录，纳入启动摘要、`AuditFileGuard` 目录守卫与 `factory-reset` 用户数据保留
  - **录制器（`Replay/ReplayRecorder.cs` + 纯逻辑 `Replay/ReplayFrameBuilder.cs`、`Replay/ReplayFiles.cs`）**：回合开始捕获 `MapLayoutService.GetLayout()`、`ExportRooms()` 与 `ReadSeed()` 并构建 `(zone, room) -> (gx, gz)` 房间查找表（地表无网格与房间外回落 `null`）；回合进行中经 MEC 协程每 200 ms 在主线程采集轻量玩家结构体并投递有界队列（主线程零序列化与零磁盘 IO；跳过主机与未就绪/未认证玩家；假人/NPC 标记 `"npc": true`），后台写盘线程写入 `<base>.frames.jsonl.sldtmp`（UTF-8 无 BOM，`\n`）：`t=0` 及每 5000 ms 全员关键帧（`kf: true` + `role_code`/`team_code`/`userid`/`nickname`/`alive`），期间仅在位移 `>= 0.05 m`、朝向 `>= 5°` 或房间/区域变化时写增量帧；角色/阵营/存活变化或加入立即单人关键帧，离场写 `event: "leave"`；达到 `replay_max_frame_bytes` 停止写帧并标记 `truncated: true` 与单次 Warn；回合结束/重启/停用时后台构建 `map.json`，流式打包进 `<base>.sldreplay.zip.sldtmp` 后原子改名为 `<base>.sldreplay.zip`、删散件并执行保留清理
  - **危险区回放只读与流式 API（`Replay/ReplayCatalog.cs` + `ControlController` + `HttpServer`）**：严格经 `DangerZoneGate`（`root` + 原生 TLS + `danger_zone_enabled` + `danger_replays_enabled`）并记入 `danger-audit.log`，支持 HTTP `POST` / `/ws/control` `call` 与原生 TLS `stream`（与录音一致，不发射 WS 定稿事件）：
    - `POST /control/danger/replays/list`：最新在前返回 `items`（已定稿含 `duration_ms`/`size_bytes`/`sha256`[按 length+mtime 缓存]/`frame_count`/`player_count`/`truncated`；进行中仅含 `id`/`round_number`/`started_at`/`finalized: false`/`size_bytes`）
    - `POST /control/danger/replays/frames`：流式读取 zip 内 `frames.jsonl`（不整文件载入内存），支持 `from_ms`/`to_ms`/`max_frames`（默认 5000，上限 20000），`from_ms > 0` 时线性扫描先输出每位活跃玩家截至 `from_ms` 的最新关键帧（`"seed": true`）并返回 `next_from_ms` 与 `truncated_window`
    - `POST /control/danger/replays/map`：返回 `map.json` 内容
    - `POST /control/danger/replays/read_chunk`：与录音共用信封与 `danger_recording_chunk_bytes` 上限，支持 `file: "zip" | "map" | "frames"`（`map`/`frames` 流式解压并跳过前 `offset` 字节）
    - `GET` / `HEAD /control/danger/replays/stream?id=&file=zip|map|frames`：忽略 `control_transport`（`POST`/WS `call` 返回 `405`），仅从请求头读 API Key，支持单范围 `206`（`zip` seek、`map`/`frames` 条目跳过）、`Cache-Control: no-store`、`X-Content-Type-Options: nosniff` 与同录音 Range 审计策略
    - 新增稳定错误码 `invalid_replay_id`、`replay_not_found`、`replay_not_finalized`、`replay_file_missing`；`/control/danger/status` 补充 `replay_recording_enabled` 及 `limits.{replay_chunk_bytes,replay_max_frame_bytes,replay_max_frames}`；WS `hello.features` 在开启 `round_replay` 时追加 `"round_replay"`
  - 整理 `docs/danger-recordings-replay-plugins.md` 为三项危险区能力的完整应用契约（新增顶层「门控与通用规则」含检查顺序、三功能公共错误码表、通用 `read_chunk`/`stream` 规则与 WS 事件清单，补全第 4 节回放契约），同步更新 README、SECURITY 与单元测试

- **语音录音按玩家分轨、`speakers.json` v2 与服务端按需实时混音（相对 2.6.3 按频道 WAV 归档升级）**：
  - **存储布局升级（相对 2.6.3）**：从 2.6.3 的按频道分轨 WAV 归档升级为按玩家分轨原始语音 WAV + `speakers.json` v2 + 服务端按需实时混音；目录中遗留的 2.6.3 频道归档 `.zip` 仍可在 `list` 中列出（`layout: "legacy_channels"`、`mix_available: false`）并正常下载 `.zip`
  - **按玩家分轨写入（`VoiceRecorder`）**：每位说话人独立一条 48 kHz / 16-bit / 单声道原始语音 WAV（`<base>.player_<track_id>.wav`，`track_id` = `p<PlayerId>` 当 `PlayerId > 0`，否则 `n<netId>`，匹配 `^(p[0-9]{1,9}|n[0-9]{1,10})$`），仅保存该说话人按到达顺序拼接的原始解码采样（无静默填充、无降采样、无增益；跨频道共用同一音轨，频道记录于分段）；全部磁盘 IO 留在后台写盘线程，主线程严格遵循 R-01（仅帧成功入队才推进每轨游标）；`timeline.log` 保留并在 `说话开始` 行补充音轨文件名列，`文件采样号` 指向玩家音轨偏移；后台定稿回填 WAV 头、计算每轨 `sha256`、写 UTF-8 无 BOM `<base>.speakers.json` v2，经 `<base>.zip.sldtmp` 原子打包 `.zip`（含全部玩家音轨、`timeline.log` 与 `speakers.json`），打包后仅删除散件 `timeline.log`，散件音轨与 `speakers.json` 保留在 `.zip` 同目录供流式读取与实时混音；WebDAV 回调仍只传 `.zip`；`RecordingFiles` 保留清理整组归并所有玩家音轨、索引、归档与遗留频道 WAV
  - **`speakers.json` v2（`SpeakerTimelineBuilder`）**：升级至 `version: 2`、`layout: "player_tracks"`、ISO-8601 UTC `started_at`、`audio` 参数对象、`tracks[]`（含 `samples`/`duration_ms`/`size_bytes`/`sha256`）、去重 `snapshots`、`segments[]`（含 `track_id`/`sample_offset`/`sample_count`/`byte_offset`/`byte_length` 与墙钟放置锚点 `parts[]`：游标落后墙钟 > 100 ms 或超前 > 1000 ms 时重锚开新 part，段内音频推导 `end_ms`）及带 `track_id` 的 `participants[]`
  - **服务端按需确定性混音（`Voice/RecordingMixer.cs`）**：输出确定性 48 kHz / 16-bit / 单声道 WAV（`total_samples = round(duration_ms * 48)`，`total_bytes = 44 + total_samples * 2`；字节 `b >= 44` 对应 `t_ms = (b - 44) / 96`）；支持 `include` / `exclude` 按 `track_id` 或 `player_id` 独奏/静音（未知 ID 在 `read_chunk`/`timeline` 报 `unknown_ids`，`stream` 静默忽略；空集输出合法静音 WAV）；仅读取窗口命中的音轨采样区（`FileShare.Read` seek），`int32` 叠加后经无状态软削波（`|x| <= 24576` 严格线性，其上平滑 tanh 膝盖永不回绕），支持奇数起止偏移并按 64 KiB 子窗口流式写出，绝不整轨落内存或磁盘；解析后的 `speakers.json` 索引按录音 ID 与 `(length, mtime)` 缓存
  - **录音端点（`/control/danger/recordings/*`）**：
    - `list` 返回 `layout`、`mix_available`、`tracks[]`、`files: {zip, speakers}`，`size_bytes` 为 zip + 散件音轨 + speakers.json 之和
    - `timeline` 返回 `speakers.json` v2（支持可选 `include`/`exclude` 过滤并报告 `unknown_ids`；旧版 zip 返回 `404 recording_speakers_missing`）
    - `read_chunk` 支持 `file: "mix" | "track" | "zip" | "speakers"`（`track` 需 `track_id`，`mix` 支持 `include`/`exclude` 并返回 `unknown_ids`；返回 `404 recording_track_not_found` 与 `409 recording_mix_unavailable`）
    - `GET/HEAD /control/danger/recordings/stream` 支持 `?id=&file=mix|track|zip[&track_id=][&include=][&exclude=][&t_ms=]`：`Content-Disposition` 统一为 `attachment`（`<id>.mix.wav` / `<id>.player_<track_id>.wav` / `<id>.zip`）；无 `Range` 头时支持可选 `t_ms` 返回 `206`（起点字节 `44 + round(t_ms * 48) * 2`）；保留原生 TLS + `root` + 审计与 64 KiB 分块流式传输
  - 完善 `docs/danger-recordings-replay-plugins.md` 第 2 节并同步更新 README、SECURITY 与单元测试（覆盖 `RecordingMixer`、放置锚点、`RecordingCatalog` v2/旧版兼容、`HttpRange` `t_ms` 与 `RecordingFiles` 玩家音轨）

- **危险区插件上传、检查、安装与确认重启（`/control/danger/plugins/*`）**：
  - 按策略允许 `root` 安装任意合法 .NET DLL（不强制签名，责任归属 `root`；`strong_name` 仅信息展示），每笔安装写入含 `sha256` 的危险区审计，新 DLL 仅重启后生效且**绝不自动重启**
  - 新增配置 `danger_plugin_max_bytes`（默认 16 MiB，`≤0` 取默认，钳制 64 KiB..64 MiB；超限返回 `413 plugin_too_large` 并保留 `.sldpart` 供 `upload_abort`）；扩展 `DangerLimits.IsLargeBodyDangerPath` 覆盖 `/control/danger/plugins/upload_chunk`，`/control/danger/status` 新增 `limits.plugin_max_bytes`；`DangerAuditStore.PrepareAuditBody` 折叠 `upload_chunk` 载荷避免泄露 base64 字节
  - 新增纯逻辑 `Services/PluginInspector.cs` 与 `ExiledInterop.GetPluginsDirectory()`（反射 `Exiled.API.Features.Paths.Plugins`），固定暂存路径 `<configDir>/danger-plugin-staging/<upload_id>.dll`（按需创建，客户端永不传入路径）：
    - `POST /control/danger/plugins/upload_chunk`：复用 `DangerFileService.WriteChunkUpload`（`overwrite: true`），沿用 `409 danger_upload_offset_mismatch` / `422 danger_upload_checksum_mismatch` / `413 danger_chunk_too_large` 并叠加 `danger_plugin_max_bytes` 总大小上限（`413 plugin_too_large`）
    - `POST /control/danger/plugins/upload_status` 与 `upload_abort`：复用 `UploadStatus` / `UploadAbort`，状态追加 `staged: bool`，`upload_abort` 一并删除已完成的暂存 `.dll`
    - `POST /control/danger/plugins/inspect`（干跑，仅 `AssemblyName.GetAssemblyName` + 字节启发式扫描 + `StrongNameVerifier`，绝不加载/执行 DLL）：按 ASCII 区分大小写扫描 `"Exiled.API"` → `exiled`、`"LabApi"` → `labapi`、其余 → `unknown`（支持 `target` 覆盖）；目标文件名严格校验 `[A-Za-z0-9._-]`；返回完整元信息与阻断项列表（`plugin_self_overwrite_forbidden` / `exiled_not_installed` / `plugin_framework_unknown` / `plugin_invalid_name` / `plugin_target_unavailable`）
    - `POST /control/danger/plugins/install`：重跑 `inspect`（阻断映射 403/409/422/503 并带 `data.inspect`），校验 `expected_sha256`（`409 plugin_sha256_mismatch`）、覆盖冲突（`409 conflict` 带 `data.inspect`）与重启精确确认 `confirm: "RESTART"`（`400 restart_confirmation_required`，不安装任何文件）；经 `<target_path>.sldtmp` 原子替换/移动后删除暂存 `.dll`；额外写入显式 `plugin_install`（及 `plugin_restart`）审计行
    - `POST /control/danger/plugins/restart`：精确校验 `confirm: "RESTART"`，向 `/ws/control` 广播 `server.restart_scheduled`（`{reason, in_seconds: 5, by_key_id}`），打 Warn 日志并写 `plugin_restart` 审计，约 5 秒后在主线程调用 `Server.Restart()`（使 HTTP/WS 响应先送达）
  - 扩展 `DangerUploadCleanupService` 在 `danger_plugins_enabled` 开启时同样启动，并在清扫中对 `danger-plugin-staging/` 做有界非递归清理（仅删直接子文件内过期 `*.dll` 与 `*.sldpart`，均记 `system:upload_part_cleanup` 审计）
  - `Plugin.Enable` 将 `danger-plugin-staging` 注册至 `AuditFileGuard` 保护非 `root` 路径；`FactoryResetCommand` 仅保留用户数据目录（`VoiceRecords`），确保 `sldataapi factory-reset` 清空 `danger-plugin-staging` 而绝不触碰 LabAPI / EXILED 已安装插件
  - 更新 `docs/danger-recordings-replay-plugins.md` 第 3 节、README、SECURITY 与单元测试（启发式探测、文件名规整、阻断矩阵与自覆盖、确认规则、真实程序集 `Newtonsoft.Json.dll` 端到端安装流、暂存清扫与出厂重置测试）
- **危险区新增录音 / 插件 / 回放子开关与录音只读 / 流式框架**：
  - 新增三个默认关闭的危险区子开关 `danger_recordings_enabled`、`danger_plugins_enabled`、`danger_replays_enabled`（仅在 `danger_zone_enabled: true` 时生效）；扩展 `DangerFeature`（`Recordings` / `Plugins` / `Replays`）与 `DangerZoneGate.EvaluateForPath` 覆盖全部调用点（`HttpServer`、`WsControlService`、`WsTerminalService`、`ControlController`），在既有的 `401` → `404 danger_zone_disabled` → `403 danger_zone_tls_required` → `403 danger_zone_root_required` 之后分别返回 `404` `danger_recordings_disabled` / `danger_plugins_disabled` / `danger_replays_disabled`；`POST /control/danger/status` 新增 `recordings_enabled`、`plugins_enabled`、`replays_enabled` 与 `limits.recording_chunk_bytes`；启动配置摘要同步打印新子开关状态
  - 新增纯逻辑 `Voice/RecordingCatalog.cs`、`Services/HttpRange.cs` 与 `VoiceRecorder.CurrentRoundBase`，接入 `/control/danger/recordings/{list,timeline,read_chunk}`（HTTP POST 与 `/ws/control` `call` 共用）与原生 TLS 流式端点 `GET`/`HEAD /control/danger/recordings/stream`（忽略 `control_transport`，仅从请求头提取 API Key 绝不读查询串；支持单范围 `206`、多范围忽略 `200`、不可满足 `416 range_not_satisfiable` 带 `Content-Range: bytes */total`、`Cache-Control: no-store`、`X-Content-Type-Options: nosniff`；仅无 `Range` 或范围从 `0` 开始时写入一条 `danger-audit.log` 条目）；新增配置 `danger_recording_chunk_bytes`（默认 4 MiB，钳制 64 KiB..16 MiB，无整文件上限）
  - 扩展 `AuditFileGuard` 保护录音与回放：新增文件名前缀 `voice_round_*` 与 `replay_round_*`（Windows 大小写不敏感）及 `RegisterProtectedDirectory`（插件启动即注册生效录音目录 `VoiceRecords`，精确按路径边界判定不误伤同前缀目录如 `VoiceRecords2`），覆盖全部非 `root` 文件与日志端点；出厂重置将录音与回放视作用户数据原样保留
- **危险区审计写失败告警（fail-open 保持不变）**：
  - 危险区审计写盘失败仍**不阻断业务请求**（`root` 本就拥有最高权限，继续执行危险操作并向运维告警），但会立即通过既有日志状态机制触发警告
  - 新增纯逻辑 `DangerAuditHealth`（成功热路径先读 volatile 标志免锁；不保存错误文本避免泄露路径），记录连续失败次数、启动后总失败次数、最近失败/成功 UTC；`DangerAuditService.Init` / `Shutdown` 重置状态并暴露 `HealthSnapshot()`
  - `POST /control/logs/status` 与 WS 事件 `logs.size_warning` 新增原因 `write_failed` 与稳定机器码 `danger_audit_write_failed`（追加在体积原因之后，`code` 仍保持首个 code；`warning` 置为 `true`）；`danger_audit` 分类项**始终**携带 `write_failure: {active, failure_count, total_failures, last_failure_utc}`（其余分类不携带），故障清除后保留 `total_failures` 与 `last_failure_utc`
  - 首次失败与恢复时经 `LogUsageService.NotifyStateChange()` 在线程池异步立即推送 `logs.size_warning`（不阻塞审计写入路径；状态签名仅含 `reasons`，连续重复失败不刷屏）；除下一次危险审计写成功自动清除外，60 秒后台扫描在告警激活期间会调用 `DangerAuditStore.TryProbeWritable`（0 字节追加刷盘，不写入记录）检测恢复
- **遗弃 `.sldpart` 上传临时文件自动清理**：
  - 新增有界持久化索引 `<配置目录>/danger-upload-index.json`（`{"parts":[...]}`，无全盘扫描；原子临时文件替换写入，仅集合变化时落盘），仅在 `danger_zone_enabled && danger_files_enabled` 同时启用时由 `DangerUploadCleanupService` 挂接 `DangerFileService.UploadIndex`
  - 新增配置 `danger_upload_part_max_age_hours`（默认 `24`，`≤0` 取 `24`，钳制 `1..8760`），按 `LastWriteTimeUtc < nowUtc - maxAge` 判定过期；启动时异步清扫一次，之后每小时清扫一次；清扫强制校验「绝对路径且以 `.sldpart` 结尾」（篡改索引绝不会删除其他文件），删除失败保留索引待重试，缺失文件静默移除索引
  - 每个自动清理的 part 文件均向危险区审计写入一条记录（`key_id: "system"`、`endpoint: "system:upload_part_cleanup"`、`body: {"path","age_hours","bytes"}`）
  - `AuditFileGuard` 同步保护 `danger-upload-index*` 前缀（非 root 无法经受限文件或日志端点读取）；出厂重置**不保留** `danger-upload-index.json`（索引丢失或重置前遗留的孤儿 `.sldpart` 不会被自动发现，需手工通过 `upload_abort` 或 `files/delete` 清理）
- **版本升级**：版本号升级至 **2.6.4 Profundis**（`Version` `2.6.4` / `AssemblyVersion` `2.6.4.0` / `InformationalVersion` `2.6.4 Profundis`）；2.6.4-preview Profundis 预发布构建会将本正式版视为可升级

- **危险区子开关、探测端点与可续传上传**：
  - 新增 `danger_files_enabled`、`danger_terminal_enabled`（默认均为 `false`，仅在 `danger_zone_enabled: true` 时有意义）；门控顺序在原有 `401` → `404 danger_zone_disabled` → `403 danger_zone_tls_required` → `403 danger_zone_root_required` 之后追加子开关判定：`404 danger_files_disabled`（`files/*`）、`404 danger_terminal_disabled`（`terminal/*`，含 WSS 握手）；`audit/*` 仅受总开关控制
  - 新增 `POST /control/danger/status`（`{enabled, files_enabled, terminal_enabled, native_tls, root_key_exists, caller_is_root, limits}`）与 `POST /control/whoami`（`{key_id, role}`，`role` 为 `root` / `admin` / `duty`）：任意已鉴权 Key 可调用，绕过 ACL 与危险区门控，不写审计
  - `files/write_chunk` 支持 `upload_id` 可续传上传：严格 offset（`409 danger_upload_offset_mismatch`）、`final` + 整文件 `sha256` 校验（`422 danger_upload_checksum_mismatch`）、`overwrite`（已存在且未覆盖 → `409 conflict`），并新增 `files/upload_status` 与 `files/upload_abort`；`files/write` 的 `overwrite: false` 对已存在目标返回 `409 conflict`
  - 终端 WebSocket 关闭码区分结束原因：`1000` 正常/客户端关闭，`1001` 服务停用，`4001` 空闲超时，`4002` 达最长会话，`4003` 输出触顶；协议文档见 `docs/terminal-websocket.md`
  - `AuditFileGuard` 在 Windows 语义下额外拦截含 `~数字` 的 8.3 短文件名（非 root 路径）
- **远程系统终端（归入危险区，无操作系统权限限制）**：
  - 新增可选的远程系统终端：单次执行 `POST /control/danger/terminal/exec`（含 `control_transport: ws` 下同名 `call`）与交互式 `WSS GET /control/danger/terminal/ws`（复用既有端口与同端口原生 TLS，不新增监听端口；标准流重定向，非 PTY）
  - 终端没有独立开关，仅在 `danger_zone_enabled: true` 时存在；**以服务器进程当前的操作系统权限运行，不做权限检测或命令黑名单**（开发期曾尝试的 `terminal_enabled`、`/control/terminal/*`、宿主权限检测与提权命令黑名单均未发布，已移除）
  - 终端专用追加式 JSONL 审计日志（`terminal-audit.log`，可经 `terminal_audit_log` 自定义）、敏感参数脱敏（含 `sld_live_` / `sld_duty_` / `sld_root_` 密钥）、单次执行超时、空闲 / 最长会话时长、exec 与 WS 共享并发上限（`terminal_max_sessions`，超限 `429 too_many_requests`）与单会话输出上限（`terminal_max_output_bytes`，WS 触顶以 `output_limit` 自动关闭）
- **新增唯一 `root` 角色与 `root` API Key**：
  - 模板名固定 `root`、Key id 固定 `root`、前缀 `sld_root_`；只能通过服务器本地控制台 `sldataapi apikey create-root [note]` 创建（与 `apikey` 同级 `ServerConsoleSender` 硬限制，沿用一次性文件交付，绝不回显或写日志）
  - 每台服务器最多一把 `root` Key，二次创建返回 `root_key_exists`；永久锁定，禁止 `revoke` / 轮换 / 修改（返回 `root_key_locked`）；普通 `create` 拒绝 `template=root` 与占用 `id=root`
  - `root` 权限固定全开，忽略 `apikey.config` 的 `templates.root` 重定义与 `endpoints_override`，放行所有常规控制面 ACL
  - 加载 `apikey.config` 发现多条 `root` 记录时 **fail-closed**：所有 `root` 记录均拒绝鉴权，并在错误日志提示执行 `sldataapi factory-reset`；`apikey list` 展示含 `root` 在内的 id、template、created 与指纹前缀
- **危险区 `/control/danger/*`（默认关闭，仅限 `root` + SLDataAPI 原生 TLS）**：
  - 新增配置 `danger_zone_enabled`（默认 `false`），替代已移除的 `terminal_enabled`
  - 全部 `/control/danger/*` 端点使用独立门控 `DangerZoneGate`（绕过常规 `EndpointAcl`，不加入默认目录），严格按序校验：`401 unauthorized` → `404 danger_zone_disabled` → `403 danger_zone_tls_required` → `403 danger_zone_root_required`；**仅认可 SLDataAPI 同端口原生 TLS**，忽略 `X-Forwarded-Proto` / `Forwarded` 等任何反向代理头且无配置覆盖
  - **无沙箱全文件系统与大文件保护**：新增 `POST /control/danger/files/{list,stat,read,read_chunk,write,write_chunk,delete,mkdir,move}`（接受任意绝对路径，相对路径返回 `400 bad_request`，无扩展名白名单；目标已存在且未设 `overwrite: true` 返回 `409 conflict`，缺失返回 `404 not_found`，IO 错误返回 `500 internal_error`）。新增上限配置 `danger_max_whole_file_bytes`（默认 8 MiB，钳制 1 KiB..256 MiB）、`danger_max_chunk_bytes`（默认 4 MiB，钳制 1 KiB..64 MiB）与 `danger_max_body_bytes`（默认 16 MiB，钳制 64 KiB..512 MiB，仅用于危险区 `write`/`write_chunk` HTTP 请求体，其余危险端点维持 64 KiB；拒绝缺失/非法 `Content-Length` 与 `Transfer-Encoding` 绕过）：
    - `files/read` 读前检查文件长度，超限返回 `413 danger_file_too_large`（`data: {limit_bytes, size, use: "read_chunk"}`）；`files/write` 解码前按 base64 长度与填充估算字节数，超限返回 `413 danger_file_too_large`（`data: {limit_bytes, use: "write_chunk"}`）
    - `files/read_chunk` 默认 `length = min(danger_max_chunk_bytes, 1048576)`，超限返回 `413 danger_chunk_too_large`（`data: {limit_bytes}`），响应返回 `{data_base64, offset, length, next_offset, total_bytes, size, eof}`；`files/write_chunk` 解码前估算超限返回 `413 danger_chunk_too_large`，经 `FileStream` 按偏移流式落盘（无整文件内存缓冲，保留 `truncate`），返回 `{path, offset, written, next_offset, total_bytes, size}`
    - HTTP 超 `danger_max_body_bytes` 在完成门控预检后、分配/读取请求体前返回 `413 payload_too_large`（`data: {limit_bytes}`）；WS `call` 通道保持 `256 KiB` 消息上限（WS 分块建议 `≤ ~180 KiB`，HTTP 可达 `danger_max_chunk_bytes`）；既有受限 `/control/files/*` 保持不变
  - **终端迁入危险区**：`POST /control/danger/terminal/exec` 与 `WSS GET /control/danger/terminal/ws`（握手顺序：`control_enabled` → `401` → `404 danger_zone_disabled` → `403 danger_zone_tls_required` → `403 danger_zone_root_required` → 升级校验 `400` → 并发上限 `429` → 派生子进程 → `101`）
  - **独立受保护危险区审计与三来源合并检索**：
    - 新增独立危险区审计服务 `DangerAuditService`（JSONL，默认 `<配置目录>/danger-audit.log`；配置 `danger_audit_log` 与 `danger_audit_max_records`，默认 100000，钳制上限 10000000，锁内追加并在超过上限 10% 以上时原子 tmp+replace 保留最新上限条；写失败仅记 Error 不中断请求）。所有 `/control/danger/*` 调用（含只读端点）及已鉴权 403 门控拒绝（`danger_zone_tls_required` / `danger_zone_root_required`，跨 HTTP / WS call / WS 终端握手；不记 401 与 404 `danger_zone_disabled`）均写入该文件而**不再进入 `control_log.json`**（命令脱敏、`data_base64` 与大字段替换为长度标记）
    - 新增 `AuditFileGuard`：注册全部三类审计路径（尊重自定义 `terminal_audit_log` / `danger_audit_log`）并匹配 `control_log*`、`terminal-audit*`、`danger-audit*`（含轮转/`.tmp`/`.bak` 变体，Windows 大小写不敏感）；在所有非 `root` 路径强制拒绝（`/control/files/*` 经 `FileSandbox.Resolve` 返回 `403 forbidden` 且不泄露内容、`files/list` 省略受保护文件；`/control/logs` 永不列出或读取，即使 `log_directory` 指向配置目录）；仅 `root` + 原生 TLS 的 `/control/danger/files/*` 与 `/control/danger/audit/*` 可读；`/control/audit/list` 永不返回危险区或终端条目
    - 新增 `POST /control/danger/audit/query`（合并 `control_log.json`、`terminal-audit.log` 与 `danger-audit.log` 三来源，支持 `from`/`to` ISO-8601 UTC 或 unix ms、`key_id`、`endpoint` 精确/末尾 `*` 前缀、`ip`、`source`=`all|control|terminal|danger` 与三来源稳定不透明 `cursor` 翻页，最新在前；`danger` 条目含 `source/time_utc/key_id/ip/endpoint/success/message/body/status`）与 `POST /control/danger/audit/export`（全量导出，最旧在前）
- **控制审计变更（`admin` 破坏性变更）**：
  - `ControlLogEntry` 新增 `ip` 字段，HTTP 与 WS 调用均记录远端 IP；危险区调用不再写入 `control_log.json`
  - **破坏性变更**：`/control/audit/list` 仅返回常规控制审计并新增 `data.scope: "self" | "all"`；`duty` 与 `admin` **仅可见自身条目**（`scope: "self"`）且省略 `ip` 字段；仅 `root` 可见全量条目（`scope: "all"`）并包含 `ip` 字段
- **本地控制台出厂重置**：
  - 新增 `sldataapi factory-reset` / `sldataapi factory-reset confirm <code> ERASE`（仅限 `ServerConsoleSender`，无 HTTP/WS 端点）：第 1 步列出精确删除/保留清单并签发 120 秒有效 6 位随机码；第 2 步校验通过后清空 SLDataAPI 配置与数据目录（含 `apikey.config`/`root`、自签 TLS 证书与密码、举报、缓存与插件 `config.yml`），**保留**控制、终端与危险区审计日志（含 `danger-audit*` 及自定义 `terminal_audit_log` / `danger_audit_log` 路径），随后自动调用 LabAPI `Server.Restart()` 重启服务器
- **日志空间使用状态与 WS 告警**：
  - 新增配置 `log_warn_total_bytes`（默认 1 GiB）、`log_warn_file_bytes`（默认 100 MiB）、`log_warn_file_count`（默认 1000），按 `control_audit`、`terminal_audit`、`danger_audit`、`sldataapi`、`server` 五分类独立评估（严格大于阈值触发，等于阈值不触发；`danger_audit` 仅统计数量与字节数不露内容；`sldataapi` 与 `server` 排除全部三类审计文件防重复计数）
  - 新增只读端点 `POST /control/logs/status`（`duty` / `admin` / `root` 默认均可读），返回顶层与 `data` 稳定码 `logs_size_warning` 及分类原因码 `logs_too_large` / `logs_too_many_files` / `logs_file_too_large`
  - 新增后台周期扫描（60 秒）与 `/ws/control` 事件 `logs.size_warning`：鉴权建连后若 `warning: true` 立即推送一次，之后在状态（`warning` 标志或各分类原因集合）每次变化时（含回落至 `warning: false`）向全部有权读取 `/control/logs/status` 的已连接会话推送
- 新增 `RootKeyPolicy`、`DangerZoneGate`、`DangerFileService`、`DangerLimits`、`DangerAuditStore`、`DangerAuditHealth`、`DangerUploadIndex`、`AuditFileGuard`、`DangerAuditQuery`、`FactoryResetPlan`、`LogUsagePolicy` 纯逻辑单元测试，更新中英文 README 与 SECURITY 文档

### English

SLDataAPI **2.6.4 Profundis** (since 2.6.3 Saluton), published as a GitHub **formal release (Latest)** on **2026-12-12**. Assembly version **2.6.4** / **2.6.4.0**, strong-name signed (public key token `3ec73bb20070fa9c`), built against **14.2.x / LabApi 1.1.7**. Servers running the 2.6.4-preview Profundis pre-release build are offered this formal release as an upgrade by the update checker.

- **Round movement replay (root-only read `/control/danger/replays/*`)**:
  - **Config & storage**: added `round_replay` (default `true`, independent of voice recording), `replay_max_rounds` (default `5`, `<=0` -> 5, clamped `1..50`), and `replay_max_frame_bytes` (default `33554432` = 32 MiB, `<=0` -> 32 MiB, clamped `1 MiB..512 MiB`). Replays are stored in `Replays/` next to `VoiceRecords`, logged in startup summary, protected from non-root paths via `AuditFileGuard`, and kept untouched by `factory-reset`.
  - **Recorder (`Replay/ReplayRecorder.cs`, pure `Replay/ReplayFrameBuilder.cs` & `Replay/ReplayFiles.cs`)**: captures `MapLayoutService.GetLayout()`, `ExportRooms()`, and `ReadSeed()` on round start to build a `(zone, room) -> (gx, gz)` lookup (null outside rooms / on `Surface` without grid); samples minimal player structs every 200 ms via MEC coroutine into a bounded queue (zero main-thread serialization/IO; skips host and not-ready/unauthenticated players; NPCs/dummies marked `"npc": true`); background writer emits UTF-8 (no BOM, `\n`) `<base>.frames.jsonl.sldtmp` with `t=0` and 5000 ms keyframes (`kf: true` + `role_code`/`team_code`/`userid`/`nickname`/`alive`), deltas on move `>= 0.05 m`, yaw `>= 5 deg`, or room/zone change, immediate single-player keyframes on join or role/team/alive change, and `event: "leave"` on disconnect; stops writing at `replay_max_frame_bytes` with `truncated: true` and one log warning; finalizes in background on round end/restart/disable by writing `map.json` + streaming `frames.jsonl` into `<base>.sldreplay.zip.sldtmp`, atomic rename to `<base>.sldreplay.zip`, loose temp cleanup, and retention.
  - **Danger-zone replay API (`Replay/ReplayCatalog.cs`, `ControlController`, `HttpServer`)**: gated by `DangerZoneGate` (`root` + native TLS + `danger_zone_enabled` + `danger_replays_enabled`), audited to `danger-audit.log`, with no WS finalize event (matching recordings):
    - `POST /control/danger/replays/list`: newest-first `items` (`finalized: true` with `duration_ms`, `size_bytes`, cached `sha256`, `frame_count`, `player_count`, `truncated`; in-progress with only `id`, `round_number`, `started_at`, `finalized: false`, `size_bytes`).
    - `POST /control/danger/replays/frames`: streams `frames.jsonl` from inside the zip (`from_ms`, `to_ms`, `max_frames` default `5000` max `20000`), prepending latest per-player keyframes at or before `from_ms` marked `"seed": true` when `from_ms > 0`, returning `header`, `next_from_ms`, and `truncated_window`.
    - `POST /control/danger/replays/map`: returns `map.json` verbatim.
    - `POST /control/danger/replays/read_chunk`: shares envelope and `danger_recording_chunk_bytes` limit for `file: "zip" | "map" | "frames"` (entry streaming + skip for `map`/`frames`).
    - `GET`/`HEAD /control/danger/replays/stream?id=&file=zip|map|frames`: ignores `control_transport` (`405` on `POST`/WS `call`), header-only API key, single-range `206` (file seek for `zip`, entry skip for `map`/`frames`), `Cache-Control: no-store`, `X-Content-Type-Options: nosniff`, and the same Range audit policy as recordings.
    - Added stable codes `invalid_replay_id`, `replay_not_found`, `replay_not_finalized`, `replay_file_missing`, extended `/control/danger/status` with `replay_recording_enabled` and `limits.{replay_chunk_bytes,replay_max_frame_bytes,replay_max_frames}`, and added `"round_replay"` to WS `hello.features` when `round_replay` is enabled.
  - Consolidated `docs/danger-recordings-replay-plugins.md` with a top "Gating & Common Rules" section (check order, common error codes, shared `read_chunk`/`stream` rules, WS events list) and full Section 4 Replay contract; updated README, `SECURITY.md`, and unit tests.
- **Danger-zone plugin upload, inspect, install & confirmed restart (`/control/danger/plugins/*`)**:
  - Policy: any valid .NET DLL may be installed (`root`'s responsibility, no signature requirement; `strong_name` is informational only), every install is audited with `sha256`, new DLLs take effect only after a restart, and the server NEVER restarts automatically.
  - Added config `danger_plugin_max_bytes` (default 16 MiB, `<=0` -> default, clamped 64 KiB..64 MiB; `413 plugin_too_large` keeping the part), allowed `/control/danger/plugins/upload_chunk` in `DangerLimits.IsLargeBodyDangerPath`, added `limits.plugin_max_bytes` to `POST /control/danger/status`, and added redaction handling for `plugins/upload_chunk` in `DangerAuditStore.PrepareAuditBody`.
  - Added pure `Services/PluginInspector.cs` and reflection helper `ExiledInterop.GetPluginsDirectory()` (`Exiled.API.Features.Paths.Plugins`). Staged files always live at `<configDir>/danger-plugin-staging/<upload_id>.dll` (created on demand; client never supplies a path):
    - `POST /control/danger/plugins/upload_chunk`: reuses `DangerFileService.WriteChunkUpload` (`overwrite: true`) with `danger_plugin_max_bytes` enforcement (`413 plugin_too_large`).
    - `POST /control/danger/plugins/upload_status` & `upload_abort`: reuse `UploadStatus` / `UploadAbort`, adding `staged: bool` to status and deleting completed staged `.dll` files on abort.
    - `POST /control/danger/plugins/inspect`: dry-run parse only (`AssemblyName.GetAssemblyName`, ASCII byte heuristic `"Exiled.API"` -> `exiled`, `"LabApi"` -> `labapi`, else `unknown`, optional `target` override, `StrongNameVerifier` informational only, `[A-Za-z0-9._-]` filename validation, never loads or executes DLL; blockers `plugin_self_overwrite_forbidden`, `exiled_not_installed`, `plugin_framework_unknown`, `plugin_invalid_name`, `plugin_target_unavailable`).
    - `POST /control/danger/plugins/install`: re-runs inspect (mapping blockers to 403/409/422/503 with `data.inspect`), checks `expected_sha256` (`409 plugin_sha256_mismatch`), target conflict (`409 conflict` with `data.inspect`), and exact `confirm: "RESTART"` (`400 restart_confirmation_required`, installing nothing); atomically copies via `.sldtmp` + `File.Replace`/`Move`, deletes the staged DLL, and records explicit `plugin_install` (plus `plugin_restart` if scheduled) danger-audit rows.
    - `POST /control/danger/plugins/restart`: requires exact `confirm: "RESTART"`, broadcasts `/ws/control` event `server.restart_scheduled` (`{reason, in_seconds: 5, by_key_id}`), logs a warning, writes a `plugin_restart` audit row, and schedules `Server.Restart()` on the main thread ~5 s later so HTTP/WS responses deliver first.
  - Extended `DangerUploadCleanupService` to also start when `danger_plugins_enabled` is on and boundedly (non-recursively) sweep expired `*.dll` and `*.sldpart` directly inside `danger-plugin-staging/` (audited as `system:upload_part_cleanup`).
  - Registered `danger-plugin-staging` as a protected directory in `AuditFileGuard` for non-root paths while ensuring `sldataapi factory-reset` wipes `danger-plugin-staging` and never touches installed LabAPI/EXILED plugins.
  - Filled section 3 of `docs/danger-recordings-replay-plugins.md`, updated README (zh+en) & `SECURITY.md`, and added unit tests covering heuristics, sanitising, blockers matrix, confirm rule, real-assembly (`Newtonsoft.Json.dll`) install/conflict/replace flow, bounded staging sweep, guard, and factory reset.
- **Per-player voice tracks, `speakers.json` v2 & deterministic on-the-fly server mix (replaces 2.6.3 per-channel WAV zips)**:
  - **Storage layout change (relative to 2.6.3)**: replaces 2.6.3 per-channel WAV archives (`<base>.<Channel>.wav`) with per-player tracks + `speakers.json` v2 + on-the-fly server mix. Legacy 2.6.3 channel-split zips remain listable (`layout: "legacy_channels"`, `mix_available: false`) and downloadable.
  - **Per-player writer (`VoiceRecorder`)**: writes one 48 kHz / 16-bit / mono speech-only PCM WAV per speaker (`<base>.player_<track_id>.wav`, where `track_id` is `p<PlayerId>` when `PlayerId > 0`, else `n<netId>`, matching `^(p[0-9]{1,9}|n[0-9]{1,10})$`), preserving original decoded samples concatenated in arrival order (no silence padding, resampling, or gain; one track per speaker across channels). Disk IO remains on the background writer thread with R-01 main-thread cursor accounting; `timeline.log` references player track offsets and adds the track filename column to speech-start rows. Background finalization patches WAV headers, hashes each track (`sha256`), writes UTF-8 (no BOM) `<base>.speakers.json` v2, builds `<base>.zip` atomically via `.zip.sldtmp` (containing all player tracks, `timeline.log`, and `speakers.json`), keeps loose player tracks and `speakers.json` next to the zip (deleting only loose `timeline.log`), and triggers WebDAV with the zip only.
  - **`speakers.json` v2 (`SpeakerTimelineBuilder`)**: `version: 2`, `layout: "player_tracks"`, ISO-8601 UTC `started_at`, `audio` metadata, per-track metadata (`samples`, `duration_ms`, `size_bytes`, `sha256`), deduplicated `snapshots`, `segments` (800 ms burst gap, channel change, 1000 ms throttled snapshot change, `track_id`, `sample_offset`, `byte_offset`, audio-derived `end_ms`, and wall-clock alignment `parts` re-anchoring when cursor drifts >100 ms behind or >1000 ms ahead), and `participants` with `track_id`.
  - **On-the-fly deterministic mixer (`Voice/RecordingMixer.cs`)**: generates deterministic 48 kHz / 16-bit / mono WAV bytes (`total_samples = round(duration_ms * 48)`, `size = 44 + total_samples * 2`, `t_ms = (b - 44) / 96`), supports solo/mute via `include`/`exclude` (by `track_id` or `player_id`; unknown IDs reported in `unknown_ids` on `read_chunk`/`timeline` and silently ignored on `stream`; empty selection returns a valid silent WAV), reads only overlapping track ranges (`FileShare.Read` seek), sums in `int32` with a stateless soft clipper (linear up to `|x| <= 24576`, smooth tanh knee bounded within `[-32767, 32767]`), handles odd byte offsets, streams in 64 KiB blocks without materializing the full mix, and caches parsed `speakers.json` per recording ID by `(length, mtime)`.
  - **Recordings API (`/control/danger/recordings/*`)**: `list` returns `layout`, `mix_available`, `tracks[]`, `files: {zip, speakers}`, and summed `size_bytes` (zip + loose tracks + speakers.json); `timeline` returns `speakers.json` v2 (with optional `include`/`exclude` filtering + `unknown_ids`; `404 recording_speakers_missing` for legacy zips); `read_chunk` supports `file: "mix" | "track" | "zip" | "speakers"` (`404 recording_track_not_found`, `409 recording_mix_unavailable`); `GET`/`HEAD /control/danger/recordings/stream` supports `?id=&file=mix|track|zip[&track_id=][&include=][&exclude=][&t_ms=]` with `attachment` `Content-Disposition` filenames and optional `t_ms` time-seek (`206` starting at `44 + round(t_ms * 48) * 2` when no `Range` header is present).
  - Updated Section 2 of `docs/danger-recordings-replay-plugins.md`, README (zh+en), `SECURITY.md`, and unit tests for `RecordingMixer`, placement `parts`, `RecordingCatalog` (v2 + legacy), `HttpRange` `t_ms`, and `RecordingFiles`.
- **Danger sub-switches for recordings/plugins/replays, recording guard & HTTP Range streaming**:
  - Added three default-off danger sub-switches (`danger_recordings_enabled`, `danger_plugins_enabled`, `danger_replays_enabled`, effective only when `danger_zone_enabled: true`), extended `DangerFeature` (`Recordings`, `Plugins`, `Replays`) and `DangerZoneGate.EvaluateForPath` across all callers (`HttpServer`, `WsControlService`, `WsTerminalService`, `ControlController`) returning `404` `danger_recordings_disabled` / `danger_plugins_disabled` / `danger_replays_disabled` after the 401/404/403 gate, expanded `POST /control/danger/status` with `recordings_enabled`, `plugins_enabled`, `replays_enabled`, and `limits.recording_chunk_bytes`, and updated the startup summary log.
  - Added pure `Voice/RecordingCatalog.cs`, `Services/HttpRange.cs`, `VoiceRecorder.CurrentRoundBase`, and config `danger_recording_chunk_bytes` (default 4 MiB, clamped 64 KiB..16 MiB, no whole-file cap): strict recording/track ID regex validation, full-path prefix containment, single-range `206` / ignored multi-range `200` / `416 range_not_satisfiable` with `Content-Range: bytes */total`, `Cache-Control: no-store`, `X-Content-Type-Options: nosniff`, headers-only API key on `stream`, and one danger-audit entry per `GET`/`HEAD` only when no `Range` header is present or the range starts at byte `0`.
  - Extended `AuditFileGuard` to protect `voice_round_*` and `replay_round_*` patterns (case-insensitive on Windows) and registered directories (`RegisterProtectedDirectory`, with strict path-boundary containment so sibling prefixes like `VoiceRecords2` are not matched) on all non-root file/log endpoints, while root danger file endpoints stay unrestricted. Factory reset keeps recordings and replays untouched as user data.
- **Danger-audit write-failure warning (fail-open)**: danger-audit write failures continue to fail open (danger operations keep running since `root` already has full control, while operators are alerted immediately). Added pure `DangerAuditHealth` (lock-free fast path on success via volatile flag; stores no error text to avoid leaking paths), new reason `write_failed` and stable code `danger_audit_write_failed`, and an always-present `write_failure: {active, failure_count, total_failures, last_failure_utc}` object on the `danger_audit` item of `/control/logs/status` and `logs.size_warning` (omitted on other categories). First failure and recovery trigger an immediate async thread-pool push via `LogUsageService.NotifyStateChange()` (repeated failures do not spam because the state signature uses `reasons` only). Clears on the next successful danger-audit write or via the 60s background 0-byte writable probe (`DangerAuditStore.TryProbeWritable`, only run while active, appends no records).
- **Auto-clean abandoned `.sldpart` upload parts**: bounded persisted index `<configDir>/danger-upload-index.json` (`{"parts":[...]}` — no disk scans), enabled only when `danger_zone_enabled && danger_files_enabled`. New config `danger_upload_part_max_age_hours` (default `24`, `<=0` -> `24`, clamped `1..8760`). Sweeps asynchronously on startup and hourly by `LastWriteTimeUtc`, strictly deleting only absolute paths ending in `.sldpart`, and records each cleanup in `danger-audit.log` (`key_id: "system"`, `endpoint: "system:upload_part_cleanup"`, `body: {"path","age_hours","bytes"}`). `AuditFileGuard` also protects prefix `danger-upload-index*`; factory reset deletes `danger-upload-index.json` (not kept, so pre-index or post-reset orphan parts must be removed via `upload_abort` or `files/delete`).
- **Danger zone sub-switches, probes & resumable upload**: added `danger_files_enabled` and `danger_terminal_enabled` (default `false`; evaluated after the 401/404/403 gate as `404 danger_files_disabled` / `404 danger_terminal_disabled`; `audit/*` depends only on `danger_zone_enabled`), authenticated-only probes `POST /control/danger/status` and `POST /control/whoami` (bypass ACL & danger gate, not audited), `write_chunk` resumable upload mode (`upload_id`, `409 danger_upload_offset_mismatch`, `final` + streaming `sha256` -> `422 danger_upload_checksum_mismatch`, `upload_status`, `upload_abort`), distinct terminal WS close codes (`1000` / `1001` / `4001` / `4002` / `4003`, see `docs/terminal-websocket.md`), and Windows 8.3 short-name blocking in `AuditFileGuard`.
- **Version bump**: bumped version to **2.6.4 Profundis** (`Version` `2.6.4` / `AssemblyVersion` `2.6.4.0` / `InformationalVersion` `2.6.4 Profundis`). The 2.6.4-preview Profundis pre-release build treats this formal release as an upgrade.

- **Danger zone & remote terminal**: all high-risk features live under `/control/danger/*` behind `danger_zone_enabled` (default `false`), requiring SLDataAPI's native TLS (reverse-proxy TLS headers ignored) and the single `root` key, evaluated in exact order: `401 unauthorized` → `404 danger_zone_disabled` → `403 danger_zone_tls_required` → `403 danger_zone_root_required`. New optional remote terminal (`POST /control/danger/terminal/exec`, `WSS /control/danger/terminal/ws`) runs with the server process's OS privileges (no privilege detection or command blocklist) and keeps terminal JSONL audit logging, redaction (including `sld_root_*`), timeouts, shared session caps (`429`) and output byte caps (`output_limit`). The development-only `terminal_enabled` switch and `/control/terminal/*` paths were never released and are gone.
- **Single locked `root` key**: created only on the local server console via `sldataapi apikey create-root [note]` (`id: root`, `template: root`, prefix `sld_root_`, one-time file delivery). Second creation fails with `root_key_exists`; revoking/modifying/normal-creating fails with `root_key_locked`; passes all normal ACLs ignoring templates and overrides; duplicate root records in `apikey.config` fail closed and log an error telling the operator to run `sldataapi factory-reset`.
- **Separate protected danger audit & `AuditFileGuard`**: all `/control/danger/*` calls (including read-only endpoints) and authenticated 403 gate denials (`danger_zone_tls_required` / `danger_zone_root_required` from HTTP, WS `call`, and WS terminal handshake; unauthenticated 401s and 404 `danger_zone_disabled` excluded) now log to a dedicated JSONL file (`danger_audit_log`, default `<configDir>/danger-audit.log`; `danger_audit_max_records`, default 100000, clamped max 10000000, atomic tmp+replace trim when exceeding cap by >10%) instead of `control_log.json`, with command redaction and length markers for `data_base64`/large fields. `AuditFileGuard` protects all registered audit paths (including custom `terminal_audit_log` / `danger_audit_log`) and `control_log*` / `terminal-audit*` / `danger-audit*` patterns (including rotated/`.tmp`/`.bak` variants, case-insensitive on Windows) on every non-root path: `/control/files/*` returns `403 forbidden` without leaking contents and omits them from `files/list`; `/control/logs` never lists or reads them even if `log_directory` points at the config dir; `/control/audit/list` never returns danger or terminal entries.
- **Full fileroot, large file caps & 3-source root audit**: added unjailed `/control/danger/files/{list,stat,read,read_chunk,write,write_chunk,delete,mkdir,move}` (absolute paths only, `bad_request` on relative paths, no extension whitelist) with bounded memory limits: `danger_max_whole_file_bytes` (default 8 MiB, clamp 1 KiB..256 MiB; `413 danger_file_too_large` with `use: "read_chunk"|"write_chunk"` checked before read/decode), `danger_max_chunk_bytes` (default 4 MiB, clamp 1 KiB..64 MiB; `413 danger_chunk_too_large`; `read_chunk` default `min(chunk_cap, 1048576)` returning `{data_base64, offset, length, next_offset, total_bytes, size, eof}`; `write_chunk` streaming directly to disk via `FileStream` returning `{path, offset, written, next_offset, total_bytes, size}`), and `danger_max_body_bytes` (default 16 MiB, clamp 64 KiB..512 MiB; HTTP body cap for danger `write`/`write_chunk` checked after gate pre-checks and before allocating/reading, returning `413 payload_too_large` with `{limit_bytes}`; missing/invalid `Content-Length` and `Transfer-Encoding` rejected; other danger endpoints keep 64 KiB; WS `call` channel keeps its 256 KiB message cap, so WS clients should use `<= ~180 KiB` chunks). `/control/danger/audit/{query,export}` merges all 3 sources (`source: "all" | "control" | "terminal" | "danger"`) with stable cursor paging.
- **Audit breaking change for `admin`**: control audit now records remote `ip` (and no longer stores danger calls). `/control/audit/list` only ever returns control audit entries and now includes `data.scope: "self" | "all"`: `duty` and `admin` see only their own entries (`scope: "self"`) without `ip`; only `root` sees all entries (`scope: "all"`) with `ip`.
- **Factory reset (local console only)**: added two-step `sldataapi factory-reset` / `sldataapi factory-reset confirm <code> ERASE` (6-char code valid 120s), wiping SLDataAPI state and `config.yml` while keeping control, terminal, and danger audit logs (including `danger-audit*` and custom paths), then restarting via LabAPI `Server.Restart()`.
- **Log usage warning**: added `log_warn_total_bytes`, `log_warn_file_bytes`, `log_warn_file_count`, read-only `POST /control/logs/status` (allowed for `duty`, `admin`, `root`), and `/ws/control` event `logs.size_warning` across 5 ordered categories (`control_audit`, `terminal_audit`, `danger_audit`, `sldataapi`, `server`; counts/sizes only, `sldataapi` and `server` exclude all three audit files) with stable codes `logs_size_warning`, `logs_too_large`, `logs_too_many_files`, `logs_file_too_large`, `danger_audit_write_failed` (plus `write_failure` on `danger_audit`).

## 2.6.3 Saluton

SLDataAPI **2.6.3 Saluton**（相对 2.6.2-patch Holiday26），发布日期 **2026-11-15**。以 GitHub **正式版（Latest）**发布，程序集版本 **2.6.3** / **2.6.3.0**，强名称签名（公钥令牌 `3ec73bb20070fa9c`）。本版本主题为接口输出多语言（中文 / 英文）与稳定机器码；默认 `zh-CN` 下既有输出逐字不变，旧版客户端无需改动。本版本按 **14.2.x / LabApi 1.1.7** 编译，不包含任何游戏 15.0 专有内容。

### 多语言（i18n）

- 新增配置项 `language`：`zh-CN`（默认）或 `en`；大小写与首尾空白不敏感，非法值回退 `zh-CN` 并在启动日志告警；在插件启用时读取，修改后需重启服务器或重载插件
- `zh-CN` 下所有 HTTP / WebSocket 输出与 2.6.2-patch 逐字一致：既有字段名、字段顺序、中文文本均不变，新增字段只追加在既有字段之后
- `en` 下本插件生成的文本（回合阶段、核弹状态、阵营 / 角色名、控制面与语音提示、错误信息、控制台提示）输出英文
- 玩家昵称、控制台回显、封禁 / 踢出 / 解封原因、日志内容、第三方插件返回内容等外部内容原样透传，不翻译

### 稳定 code 字段（不随语言变化）

- `get_sl_data` 根对象：`phase_code`（`waiting` / `in_progress` / `ended`）、`warhead_code`（`inactive` / `armed` / `detonating` / `detonated`）
- `get_sl_data` 玩家项：`role_code`（`RoleTypeId` 枚举成员名，如 `Spectator` / `Tutorial` / `NtfCaptain`）、`team_code`（`Team` 枚举成员名，如 `ClassD` / `ChaosInsurgency` / `FoundationForces` / `SCPs` / `Dead` / `OtherAlive`）
- 语音 `/status` 的 speaker 项与 WS `speaker` 帧：`role_code`
- 错误响应顶层 `code`（snake_case）：`timeout` / `symlink_forbidden` / `unauthorized` / `forbidden` / `not_found` / `invalid_argument` / `bad_request` / `method_not_allowed` / `payload_too_large` / `request_header_too_large` / `conflict` / `internal_error` / `not_implemented` / `service_unavailable` / `too_many_requests` / `operation_failed` / `auth_locked` / `token_not_configured` / `empty_response`；既有 `data.code` 机器码（如 `tls_required` / `transport_mismatch` / `holiday_inactive` / `feature_unavailable` / `dummy_limit` 等）原值提升为顶层 `code`
- 所有插件生成的 JSON 根对象新增 `lang`（`zh-CN` / `en`）
- `en` 下错误码推断先还原为中文文本再复用 `zh-CN` 规则，保证中英文 code 一致；错误响应补 `code` 时只在末尾追加，不重新序列化既有字段
- 兼容说明：`zh-CN` 下回合结束仍显示「等待开始」（`phase_code` = `ended`），核弹拉杆已拉起但未倒计时仍显示「未激活」（`warhead_code` = `armed`）

### 其他

- 控制台 `sldataapi` / `sldataapi apikey` 用法提示补充 `language` 与 code 字段说明；README 新增「多语言与稳定 code」章节（中英文）
- 新增本地化与错误码纯逻辑类及回归测试（`zh-CN` 逐字锁定、`en` 输出、全仓中英文文案对 code 一致性扫描、错误码追加不改既有字段），功能测试共 410 项全部通过

### 许可证

- 由 **GPL-3.0-only** 变更为 **Apache-2.0**（允许闭源使用；须保留版权 / SPDX 头、NOTICE，并注明来自 DNTOF/SLDataAPI；禁止删改署名后换皮发布）。语音转发 / 录音仍标注为本项目原创。详见 `LICENSE`、`NOTICE`、README「许可证」。

### English

SLDataAPI **2.6.3 Saluton** (since 2.6.2-patch Holiday26), released **2026-11-15** as the GitHub **Latest** release. Assembly version **2.6.3** / **2.6.3.0**, strong-name signed (public key token `3ec73bb20070fa9c`). Built against **14.2.x / LabApi 1.1.7**; contains no game-15.0-specific content.

- **Language setting**: new `language` config, `zh-CN` (default) or `en`. Invalid values fall back to `zh-CN` with a startup warning. Read when the plugin is enabled; restart the server or reload the plugin after changing it.
- **Backward compatible**: with `zh-CN`, every HTTP / WebSocket output is byte-for-byte identical to 2.6.2-patch (same field names, field order and Chinese text). New fields are only appended after existing ones.
- **English output**: with `en`, plugin-generated text (round phase, warhead status, team / role names, control and voice messages, errors, console hints) is in English. Player nicknames, console output, ban / kick / unban reasons, log contents and third-party plugin responses are passed through unchanged.
- **Stable codes** (independent of language): `phase_code`, `warhead_code` on the `get_sl_data` root; `role_code`, `team_code` on each player (enum member names); `role_code` on voice `/status` speakers and WS `speaker` frames; a top-level snake_case `code` on error responses (existing `data.code` values are promoted unchanged); and `lang` on every plugin-generated JSON root object.
- **Consistent error codes**: in `en`, error-code inference maps the message back to Chinese and reuses the `zh-CN` rules, so codes are identical in both languages. The `code` field is appended without re-serializing existing fields.
- **Compatibility notes**: in `zh-CN`, an ended round still shows 「等待开始」 (`phase_code` = `ended`), and an armed-but-not-counting-down warhead still shows 「未激活」 (`warhead_code` = `armed`).
- **Docs & tests**: console usage hints and README (Chinese and English) document `language` and the code fields. New pure-logic localization / error-code classes with regression tests; all 410 functional tests pass.
- **License**: changed from GPL-3.0-only to Apache-2.0 (attribution required; see `LICENSE`, `NOTICE`).
## 2.6.2-patch Holiday26

SLDataAPI **2.6.2-patch Holiday26**（相对 2.6.2 Holiday26）。版本号仍为 **2.6.2**，仅在 `InformationalVersion` / Release 标签增加 `-patch` 后缀。以 GitHub **正式版（Latest）**发布；原先的 `v2.6.2_Holiday26` 仍保留为上一正式版。本 patch 合入安全加固与 `/control/dummies` 实现，并对正式包恢复强名称签名。

> 说明：程序集 `Version` / `AssemblyVersion` 仍为 2.6.2 / 2.6.2.0。更新检查在同三位版本号下识别 `-patch` 渠道：已运行 2.6.2 正式版（或 2.6.2-preview）的服务器会把 `v2.6.2-patch_Holiday26` 视为更新；已是 `2.6.2-patch` 则不再提示。本 Release 为 GitHub Latest，走 `/releases/latest`。

### 安全加固

- `sldataapi apikey create|revoke|list` 默认仅限本地服务器控制台（与 `cert` 对齐）；RemoteAdmin 面板用户不能创建 / 吊销 / 列出 API Key。远程控制通道拒绝逻辑保持不变
- 自动更新安装前在公钥令牌快筛之外，对下载 DLL 调用 `StrongNameSignatureVerificationEx`（mscoree）强制验签；API 不可用或验签失败则拒绝自动安装（fail-closed）
- **未签名当前构建**可自动引导升级到已验签的正式包（入站须正式令牌 `3ec73bb20070fa9c` + 真验签）；已签名当前仍要求令牌一致并对当前文件验签
- 正式发布包重新使用本机 `key.snk` 强名称签名（公钥令牌 `3ec73bb20070fa9c`）；`key.snk` 不入库
- 本 tag（`v2.6.2-patch_Holiday26`）附件已按上述闸门重签覆盖；版本号与 tag 不变
- 更新检查：同三位版本号下，远端 tag / 当前 `InformationalVersion` 含 `patch` 段时，正式版 → patch 视为更新（镜像 preview → 正式）；已是 patch 则同号不再提示

### 控制面

- `/control/dummies` 由 501 占位改为实现：`spawn` / `list`（只读，不写审计）/ `remove`。同时硬上限 5；超限返回 409 `dummy_limit`；`remove` 缺 target 返回 400，目标不存在返回 404 `dummy_not_found`；目标可为 PlayerId / 昵称 / `all`。`spawn` 支持可选 `nickname`（默认 Dummy，最长 32）与 `role`（RoleTypeId）。游戏版本缺少 `DummyUtils` 时返回 501 `feature_unavailable`，不抛 500

## 2.6.2 Holiday26

SLDataAPI **2.6.2 Holiday26**（相对 2.6.1 Mores）。以 GitHub **正式版**发布。节日相关接口曾于 2026-10-17 以 **2.6.2-preview Holiday26** 预发布（见下方条目）；本正式版包含其全部内容，并新增物品栏 / 糖果 / 设施状态端点、节日自动回退与事件流扩展。游戏公开分支已更新到 **14.2.8**（万圣节版本），本版本按 14.2.8 编译。2.6.1 Mores 与 2.6.2-preview 的更新检查都会提示本版本。

### 自预发布版并入

- `get_sl_data`：`game_version`、`active_holiday`
- `/control/player/data`：`effects`、`temporary_bypass`、`effect_door_permissions`
- `/control/player/effects`：`effect_intensity`（0-255，0 = 关闭）
- 预发布构建在同版本号正式版发布后提示更新

### 控制面

- `/control/player/inventory` 由 501 占位改为实现：`list`（默认，只读）/ `add` / `remove` / `clear`。`add`、`remove` 单次上限 8；弹药类型不走本端点（400 `ammo_not_supported`）；物品栏满返回 409 `inventory_full`。支持 `Lantern`、`MarshmallowItem` 等节日物品，节日未开启时返回 409 `holiday_inactive`
- 新增 `/control/player/candy`：给 SCP-330 糖果（指定 `candy` 或随机），单次上限 6。糖果池跟随游戏当前节日（万圣节 13 种，否则 8 种普通糖果），节日专属糖果在节日未开启时返回 409 `holiday_inactive`
- 新增 `/control/map/status`（只读）：回合统计、LCZ 去污、发电机、核弹（拉杆 / 锁定 / 倒计时）、SCP-914 旋钮、节日状态快照
- `/control/map/facility` 的 `lights` 新增 `color`（`#RGB` / `#RRGGBB` / `#RRGGBBAA` / `reset`）、`flicker_seconds`（0.1-300）与 `scope: "all"`（全部房间）
- `/control/player/data` 新增 `max_health`、`artificial_health` / `max_artificial_health`、`hume_shield` / `max_hume_shield`、`stamina`、`items`、`ammo`、`group`、`godmode`、`noclip`、`bypass`、`overwatch`、`spectating`、`zone`、`is_speaking`、`is_muted`、`is_intercom_muted`、`voice_channel`、`is_dummy`（不含 IP）；`target` 在 UserId 未命中时按 PlayerId / 昵称解析（**不按 IP 匹配**）
- `/control/player/effects` 开启节日效果（如 `MarshmallowEffect` 棉花糖人）前检查节日是否开启，未开启返回 409 `holiday_inactive`；关闭效果（`effect_intensity: 0`）不受限制

### 节日门控

- 节日专属功能运行时判定：以游戏自身的 `IsAvailable` 与当前节日为准，游戏重新开启节日时无需改代码即可用
- 不可用时统一返回 `{"success":false,"message":…,"data":{"code":"holiday_inactive","feature":…,"active_holiday":…,"required":[…]}}`（409）；游戏版本缺少所需类型 / 成员时返回 `feature_unavailable`（501），不抛 500
- 节日相关类型 / 成员按名称反射查找并缓存，未来游戏版本删除或改名时 fail-closed
- 测试辅助（随正式版保留）：环境变量 `SLDATAAPI_HOLIDAY_OVERRIDE`（`None` / `Christmas` / `Halloween` / `AprilFools`）只影响插件的门控判定、只收紧不放宽，用于在节日版本上演练「节日未开启」路径；设置时启动告警

### 事件流（控制 WS）

- 新增低频事件：`player_banned`、`player_kicked`、`player_escaped`、`player_role_changed`、`player_reported`（游戏内举报与插件举报面板）、`wave_respawned`（原始 `faction` + 短名 `team`：`mtf` / `chaos`，其他阵营为原值小写）、`decontamination_started`、`generator_activated`、`scp_terminated`、`warhead_started`、`warhead_stopped`、`warhead_detonated`。事件数据不含 IP

### ACL

- 端点目录：`/control/player/inventory` 改为 `true`（admin 默认获得），新增 `/control/player/candy`（admin 默认获得）；duty 默认均拒绝。`/control/map/status` 属于 `/control/map/`，duty 默认可读
- 旧 `apikey.config` 自动迁移：文件没有 `endpoint_catalog_version`（旧版生成）且 `endpoint_catalog` 中 `/control/player/inventory` 为旧 501 占位值 `false` 时，加载时按 `true` 处理并打一行 info 日志；文件本身不改写，只改这一项（模板与 `endpoints_override` 不动，duty 仍拒绝）。新生成 / 保存的文件写 `endpoint_catalog_version: 2`，此后显式写 `false` 会被尊重

### 测试

- 新增 `tests/SLDataAPI.Features.Tests`：节日门控、反射缓存、新端点入参规则

### 已知限制

- 以下只用假人和控制面在测试服验证，**尚未有真人实测**：`player_escaped`、`generator_activated`、`player_reported`、`player_banned`、`decontamination_started` 事件；带 TemporaryBypass 的真人开门；`is_speaking` / `spectating` / 体力等真人状态字段；灯光颜色的实际观感
- `MarshmallowEffect` 开启时游戏会让玩家丢出全部物品（游戏行为）

## 2.6.2-preview Holiday26

> 历史条目：本预发布版内容已并入 2.6.2 Holiday26 正式版。

SLDataAPI **2.6.2-preview Holiday26**（相对 2.6.1 Mores，含其全部 TLS 改动）。以 GitHub **预发布（Pre-release）** 形式发布，适配游戏 **14.2.8（万圣节测试版，Steam `holiday` 分支）** 新增的两处接口。编译引用 14.2.8 的 `Assembly-CSharp.dll`（无法用 14.2.7 的程序集编译）；设计上在 14.2.7 运行时缺少新成员会自动回落，但未实测。

### 数据口

- `get_sl_data` 新增 `game_version`（游戏版本串）与 `active_holiday`（`None` / `Christmas` / `Halloween` / `AprilFools`）

### 控制面

- `/control/player/data` 新增：
  - `effects`：玩家当前生效的效果（`name` / `intensity` / `duration`（0=无限期）/ `time_left` / `classification` / `door_permissions`）。14.2.8 起读 `PlayerEffectsController.EnabledEffects`，14.2.7 回落为 `AllEffects` 中已启用的项
  - `temporary_bypass`：`active` / `intensity` / `level`（`none` / `scp_override`（强度 1）/ `all`（强度 ≥2））/ `time_left` / `grants_door_access`（本服游戏版本中该效果是否参与开门判定：14.2.8+ 为 `true`）
  - `effect_door_permissions`：所有生效效果提供的开门权限合集（`DoorPermissionFlags`，如 `None` / `ScpOverride` / `All`）
- `/control/player/effects` 新增可选 `effect_intensity`（0-255，默认 1 与旧行为一致；0 = 关闭该效果）。例如 `{"target":"2","effect":"TemporaryBypass","effect_intensity":2,"effect_duration":30}` 给玩家 30 秒全部门权限。ACL 与审计沿用原端点（admin 默认开放、duty 默认拒绝，写入 `control_log`）

> 游戏侧说明：14.2.8 开门判定顺序变为「效果 → 角色 → 手持物品」，任一效果给出足够权限即放行。

### 更新检查

- 预发布构建（`InformationalVersion` 含 `preview` 等标记）在同版本号的正式版发布后也会提示更新（例如 2.6.2-preview → 2.6.2）；正式版构建行为不变

### 已知限制

- 本版本无法针对 14.2.7 编译；14.2.7 回落是运行时设计（缺少新成员时自动回落），未在 14.2.7 服务器上运行实测
- 带 TemporaryBypass 的真人开门未实测（假人无法开门）

## 2.6.1 Mores

SLDataAPI **2.6.1 Mores**（相对 2.6.0 PEAK）。以 GitHub **正式版**发布：2.6.1 曾于 2026-10-04 以 **2.6.1-preview RIDGE** 预发布；本正式版在其两项默认关闭的内测功能之上，加入同端口自签 TLS。2.6.0 PEAK 的更新检查会提示本版本。

> TLS：`tls_mode` 默认 `optional`，同端口同时接受 TLS 与明文，现有明文客户端无需改动。

> 内测功能：两个开关默认 `false`，关闭时新端点一律 404、行为与 2.6.0 PEAK 一致。

### 自签 TLS（同端口，contract v1）

- 新配置 `tls_mode: off | optional | required`（默认 `optional`；非法值按 `optional` 处理并告警）
- 首次启动在 `configs/<port>/SLDataAPI/` 生成自签证书 `sld_tls.pfx` 与随机口令 `sld_tls.pwd`（RSA-2048 / SHA-256 / 约 10 年，`CN=SLDataAPI`）；优先用游戏自带 Mono.Security 生成，失败回退 BouncyCastle（DER + 3DES PKCS#12）；口令与证书文件尽力收紧 ACL（Windows 上实际未收紧，见下方已知限制）。证书损坏时改名 `.bad-<时间>` 后重新生成
- HTTP/WS 主端口与语音端口**同端口**首字节嗅探：`0x16` → TLS（服务端 TLS 1.2 / 1.3，以运行时支持为准；Unity Mono 实际协商 TLS 1.2），否则明文。主端口握手计入 Slowloris 时限并另设 10s 上限；语音端口握手与读取在后台线程进行，主线程只做非阻塞收发（发送前仍有可写性检查）
- 启动横幅 `TLS: <mode>, SHA-256 <指纹>`（DER 的 SHA-256，大写十六进制冒号分隔）
- 控制 WS / 语音 WS `hello` 增加 `tls`（本连接是否加密）与 `cert_fingerprint`（`off` 时为 `null`）
- `tls_mode: required`：明文 HTTP 与明文 WS（控制 + 语音）返回 `426`，`data.code = "tls_required"`
- `tls_mode: off`：不生成/加载证书，行为与此前一致
- 新命令 `sldataapi cert show` / `sldataapi cert regen`（仅服务器本地控制台；RemoteAdmin 与远程控制通道均拒绝）。`regen` 热替换证书（仅对新连接生效），提示已固定指纹的客户端须重新确认，并写入控制审计日志
- 修复：语音端口未完成握手的连接超时改用真实时钟——服务器处于 idle mode 时 `Time.time` 停滞，原先静默连接可无限期占用 pending 名额

#### TLS 已知限制

- Windows 上 `sld_tls.pfx` / `sld_tls.pwd` 的 ACL 实际未收紧（沿用目录继承权限），请自行限制配置目录的访问
- `required` 模式的 `426` 响应未带 `Upgrade` 头
- `cert show|regen` 在 RemoteAdmin / 远程通道被拒绝的逻辑尚未在运行时实测
- 游戏自带 Mono 实际只协商 TLS 1.2

### 适配插件写操作（`beta_adapted_plugin_actions`）

- 新增 `PluginEndpointRegistry.TryRegisterActions(id, actions, out error)`：已 `TryRegister` 的插件可追加写 / 动作路由（每插件 ≤16，请求体 ≤64KB）；`TryRegister` 签名不变，只读插件无需改动
- 控制面 `POST /control/adapted/<plugin_id>/<action>`（HTTP 与 WS `call` 同一路由）；处理器在主线程执行，超时 3s；`AdaptedActionException` → 4xx
- ACL：新键 `/control/adapted/` **默认拒绝**，admin / duty / `all_control_true` 均不自动授予，须 `endpoints_override` 显式放开（可按插件 `"/control/adapted/<id>/": true`）
- 一律按写操作计，全部写入 `control_log`
- 开关打开时 `/plugins/adapted` 与 `get_sl_data.adapted_plugins[*]` 额外列出 `actions`；内置探测包装（SLPlayer / OmegaWarhead）不可追加动作
- 示例插件 `examples/AdaptedPluginSample` 增加 `echo` / `bump` 动作（旧版 SLDataAPI 下自动降级只读）

### FileRoot 的 WS 适配（`beta_file_root_ws`）

- `files/list|read|write` 本就可经 WS `call` 使用；受限于单条消息上限（WS 256KB / HTTP 64KB），大文件读写不可行
- 新增 `/control/files/stat`、`/control/files/read_chunk`（offset/length，base64，单块 ≤160KB，offset 0 附整文件 sha256）、`/control/files/write_chunk`（分块上传会话：连续 offset、整体 ≤512KB、120s 过期、每调用方 ≤2 个；`final` 时可校验 sha256，原子替换写入）
- 与原文件端点同一 ACL 键 `/control/files/`（默认拒绝）、同一 `file_root` 沙箱与写入防线；`write_chunk` 写入审计（块数据只记长度）
- WS `hello` 增加 `beta` 数组（`adapted_actions` / `file_chunks`）

### 安全加固（不受开关影响）

- FileRoot 沙箱拒绝路径中的符号链接 / junction（reparse point），防止经链接逃逸出 `file_root`；对全部文件端点（`files/list|read|write` 及新增分块端点）生效

### 修复

- 适配插件动作注册日志不再附带依赖加载顺序的「未开启」提示（适配插件可能先于 SLDataAPI 启用；discovery 实时读取开关，原提示会误导）

### 许可证 / 文档

- 全部源码文件加 SPDX 头（`GPL-3.0-only`，`Copyright (C) 2026 DNT_OF`）；新增双语 `NOTICE`；README 增加许可证说明；`SLDataAPI.csproj` 补充 `Authors` / `Copyright` / `PackageLicenseExpression`
- README 按 2.6.0 PEAK 重写，恢复 Harmony / Newtonsoft 依赖下载链接并修正库来源链接格式
- 版本号 2.6.1（`InformationalVersion` `2.6.1 Mores`）；示例插件 `AdaptedPluginSample` 1.1.0

## 2.6.0 PEAK

SLDataAPI **2.6.0 PEAK**。自 `preview/v2.6.0-DevOnly` 合入 `main`；产品版本是 2.6.0。

### 相对 2.5.5 Nexus

- 控制面 / 语音 / 控制 WS 走 **API Key**（`apikey.config`，仅指纹）；`control_token` **已废弃**（启动警告后忽略）
- 控制路径与 RemoteAdmin 对齐；旧路径别名已移除
- `/control/broadcast`（全服屏幕广播）与 `/control/staffchat`（RA 管理聊天）已实现；admin 默认开放，duty 默认拒绝
- 适配插件发现：`GET /plugins/adapted` + `get_sl_data.adapted_plugins`
- 语音定稿 zip 可选 WebDAV 自动上传（默认关，**仅 https://**）
- 更新检查：启动 + 默认 72h 静默复查同一 GitHub Releases 通道
- 安全加固（含 PR #10）：`verify_token` fail-closed、远程 `sldataapi`/`slda` 硬拒绝、API Key 一次性文件交付、无确认窗口

### 鉴权要点

- 数据口：`verify_token`；优先 `Authorization: Bearer` / `X-SLDataAPI-Token`。`?token=` 仍兼容但已弃用
- 控制面 / 语音：API Key 头；不再接受 `X-Control-Token`、控制面 `?token=` / `?key=`
- 出厂默认 `your_secret_token` **不能当有效口令**（fail-closed 关闭数据口）
