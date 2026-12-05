# 安全策略

SLDataAPI 提供服务器数据查询和远程控制能力（含执行控制台命令、踢人/封禁、文件读写、语音转发等），这些接口一旦被未授权访问，影响面等同于拿到服务器控制台权限，请认真对待。

当前版本见 [最新 Release](https://github.com/DNTOF/SLDataAPI/releases/latest)。

## 支持的版本

只有最新发布版本会收到安全修复，旧版本不回溯打补丁，请保持更新到最新 release。

| 版本 | 是否维护 |
| --- | --- |
| 最新稳定版（Latest Release） | ✅ |
| 最新预发布版（Pre-release，仅限测试） | ✅（修复会进入下一个预发布或稳定版） |
| 其他旧版本 | ❌ |

## 如何报告漏洞

**请不要通过公开 Issue 或 Discussions 报告安全漏洞。** 在漏洞修复并发布之前，公开细节等于公开一份利用指南。

请通过 **[GitHub Security Advisory](../../security/advisories/new)** 私下提交（GitHub 仓库页面 Security 标签下的 "Report a vulnerability"），只有仓库维护者能看到。

提交时请尽量包含：

- 漏洞类型（鉴权绕过 / 越权 / 路径穿越 / 信息泄露 / 其他）
- 复现步骤，最好附带请求示例（`curl` 命令、请求体等）
- 影响范围：涉及哪个端点、需要什么前置条件（比如是否需要已知 token）
- 你认为的严重程度和理由

## 响应时间

这是个人业余维护的开源项目，不是商业产品，没有 SLA。会尽量在 **7 天内**回复确认收到，视问题严重程度评估修复优先级；高危漏洞（无需 token 即可越权/执行命令类）会优先处理。修复后会在 Release Notes 中致谢报告者（除非你要求匿名），并视情况申请 CVE。

## 范围说明

**在范围内（欢迎报告）：**

- 无需有效 `verify_token` / API Key 即可读取数据或执行控制操作
- 持有 `verify_token` 却能执行本应需要 API Key 才能做的操作（权限越级）
- API Key 越过自身 ACL：例如 `duty` / `admin` Key 调到未授权的端点、读到其他 Key 的审计记录或 IP、通过任何 ACL 覆盖获取仅限 `root` + 原生 TLS 的 `/control/danger/*` 权限，或任何非 `root` Key 拿到 `endpoint_catalog` 默认不授予（`/control/console/`、`/control/plugins`、`/control/files/`、`/control/adapted/`）却未显式放开的端点
- 危险区门控绕过：`danger_zone_enabled: false` 时 `/control/danger/*` 仍可执行或派生子进程；任一危险区子开关（`danger_files_enabled` / `danger_terminal_enabled` / `danger_recordings_enabled` / `danger_plugins_enabled` / `danger_replays_enabled`）关闭时对应路径仍可达；非原生 TLS（含通过 `X-Forwarded-Proto` / `Forwarded` 等反向代理头伪造 TLS）或非 `root` Key 触达 `/control/danger/*`（含 `GET/HEAD /control/danger/recordings/stream` 与 `GET/HEAD /control/danger/replays/stream`）；从 URL 查询串接受录音/回放流 API Key 或借录音/回放 ID 逃逸目标目录；`root` Key 可被重复创建、吊销/修改，或多条 `root` 记录未能 fail-closed；审计日志中泄露 `sld_live_` / `sld_duty_` / `sld_root_` 明文或未按规则脱敏；非 `root` Key 通过 `/control/files/*`、`/control/logs`、`/control/audit/list` 或其它非 `root` 通道读取、列举或改写受保护审计文件、危险区上传索引、插件暂存目录或录音/回放文件（`control_log*`、`terminal-audit*`、`danger-audit*`、`danger-upload-index*`、`voice_round_*`、`replay_round_*`、自定义 `terminal_audit_log` / `danger_audit_log` 路径及已注册的生效目录 `VoiceRecords`、`Replays` 与 `danger-plugin-staging`）；绕过危险区文件/分块/插件/HTTP 请求体大小上限（`danger_max_whole_file_bytes` / `danger_max_chunk_bytes` / `danger_max_body_bytes` / `danger_recording_chunk_bytes` / `danger_plugin_max_bytes`）；绕过危险区插件自覆盖保护（`SLDataAPI` / `SLDataAPI.dll`）或在缺少精确 `confirm: "RESTART"` 时触发自动重启
- `/control/files/*`（受限文件端点）的路径穿越、突破 `FileRoot` 限制、读写受保护目录
- 通过精心构造的输入造成插件崩溃、拒绝服务，或使服务器控制台权限被间接获取
- `UpdateChecker` 自动更新流程中的签名校验绕过（伪造/篡改下载的 DLL 被接受）
- Token 比较存在时序侧信道、日志或错误信息中意外泄露 token 明文
- WebSocket 控制通道（`/control`，别名 `/ws/control`）、语音转发通道鉴权与 HTTP 端不一致
- TLS 与本地控制台命令相关：`tls_mode: required` 下仍能用明文访问数据 / 控制 / 语音；证书私钥（`sld_tls.pfx` / `sld_tls.pwd`）经任何接口泄露；`sldataapi apikey` / `sldataapi cert` / `sldataapi factory-reset` 可被 RemoteAdmin 或远程通道执行

**不在范围内：**

- 已知需要控制面凭据（现为 API Key，旧版为已废弃的 `control_token`）才能触发的行为——持有凭据本身即代表获得对应角色的授权（例如持有控制台授权的 Key 可执行任意游戏控制台命令；在服主显式开启 `danger_zone_enabled: true` 后，持有唯一 `root` API Key 且经 SLDataAPI 原生 TLS 连接的调用方可通过 `/control/danger/*` 进行无沙箱文件操作并以服务器进程当前操作系统权限执行任意终端命令，这是危险区的设计目标而非漏洞）。**例外**：借远程控制通道增发/吊销 API Key 或触发 `factory-reset` 属越权提升，在范围内——`sldataapi` / `slda` 管理 CLI 已被远程执行路径与非本地控制台 sender 硬拒绝；任何绕过危险区原生 TLS 或 `root` 门控的路径都请报告。
- 纯粹的资源消耗类拒绝服务（比如无限制发包把带宽打满），除非能绕过已有的连接数/请求体大小限制
- 依赖社会工程学（骗管理员泄露 token）的攻击路径
- 对已经过期不再维护的旧版本的报告

## 部署建议（写给使用者）

以下不算"漏洞"，但是实际部署中最容易出问题的地方，强烈建议照做：

- **不要用默认 / 弱 `verify_token`（fail-closed）**：出厂默认值是 `your_secret_token`（**不能当有效口令用**）。空、仅空白、出厂默认、或未同时包含大写/小写/数字/特殊符号（长度≥8）时，**Enable 会打 Error 并关闭数据口**（`/get_sl_data`、`/plugins/adapted` 等拒绝服务）；若控制面也未启用则**不绑定 HTTP 端口**。已设置的强随机口令不受影响。数据口优先使用 `Authorization: Bearer` 或 `X-SLDataAPI-Token` / `X-SLDataAPI-Verify-Token`；`?token=` 目前**仍兼容但已弃用**（会入访问日志），后续版本将移除。
- **API Key 一次性文件**：`sldataapi apikey create` 不会把明文写进控制台 response / LocalAdmin 命令历史；明文只出现在配置目录的 `apikey_once_<id>.txt`（同 id 再次创建会覆盖）。创建 **5 分钟后自动删除**该路径（已不在则跳过）；也可自行提前删除。日志不记录明文。写入后会尽力把文件权限收成仅当前用户（Linux `0600` / Windows ACL）；**收紧失败不阻断创建**。Windows 剪贴板复制默认关闭（`apikey_copy_to_clipboard: true` 才开启）。
- **密钥、证书与出厂重置只允许本地控制台**：`sldataapi apikey create|create-root|revoke|list`、`sldataapi cert show|regen` 与 `sldataapi factory-reset [confirm <code> ERASE]` 均仅限服务器本地控制台（`ServerConsoleSender` / LocalAdmin）；RemoteAdmin 面板与远程控制通道一律拒绝。`TryCreate` / `TryCreateRoot` / `TryRevoke` / `TryList` 仍在 `IsRemoteExecution` 上下文二次拒绝，`sldataapi` / `slda` 被远程 `/control/console` 字符串硬拒绝。`root` Key 每服仅允许一把，永久锁定不可吊销或修改（`root_key_exists` / `root_key_locked`）；加载时检测到多条 `root` 记录则 fail-closed 并提示执行 `sldataapi factory-reset`。出厂重置需双步确认（6 位随机码 120 秒有效 + 大写 `ERASE`），清空全部 SLDataAPI 状态与配置文件（含 `root` Key、TLS 证书、`danger-upload-index.json`、插件暂存目录 `danger-plugin-staging/` 与 `config.yml`），保留控制、终端与危险区审计日志（含自定义 `terminal_audit_log` / `danger_audit_log` 路径）以及语音录音与回放用户数据（`VoiceRecords` / `Replays` / `voice_round_*` / `replay_round_*` 原样保留），绝不触碰 LabAPI / EXILED 插件目录中已安装的插件，随后自动重启服务器（注：`danger-upload-index.json` 会被一并删除，重置前遗留的非暂存区 `.sldpart` 需手动通过 `upload_abort` 或 `files/delete` 清理）。
- **审计隔离与受保护文件守卫（`admin` 破坏性变更）**：控制审计记录远端 IP（`control_log.json`）；全部危险区调用（含只读端点）及已鉴权 403 危险区门控拒绝（不记未鉴权 401 与 404 `danger_zone_disabled`）写入独立的 `danger-audit.log`（`danger_audit_log` / `danger_audit_max_records`，默认 100000 条，超限 10% 以上原子裁剪），绝不进入 `control_log.json`。危险区审计写入失败保持 **fail-open**（`root` 本已拥有完全控制权，危险操作继续执行），但会立即通过 `/control/logs/status` 与 WS `logs.size_warning` 触发 `write_failed` / `danger_audit_write_failed` 告警及 `write_failure` 状态对象（不暴露磁盘路径或错误文本），在下一次写入成功或 60 秒后台 0 字节可写性探测通过后清除。`/control/audit/list` 仅返回常规控制审计并含 `scope: "self" | "all"`：`duty` 与 `admin` **仅能看到自己的操作条目**（`scope: "self"`）且省略 `ip` 字段；仅 `root` 可看到全量条目（`scope: "all"`）与 `ip` 字段。`AuditFileGuard` 在所有非 `root` 文件/日志路径上强制保护全部三类审计文件、危险区上传索引以及语音录音与回放（已注册的 `control_log.json`、自定义/默认 `terminal_audit_log`、`danger_audit_log`、已注册的生效录音目录 `VoiceRecords` 及其下任意路径，以及 `control_log*` / `terminal-audit*` / `danger-audit*` / `danger-upload-index*` / `voice_round_*` / `replay_round_*` 含轮转/`.tmp`/`.bak` 变体，Windows 大小写不敏感）：`/control/files/*` 一律 403 `forbidden` 且不列出，`/control/logs` 永不列出或读取（即使 `log_directory` 指向配置目录或录音目录）；仅 `root` + 原生 TLS 的 `/control/danger/audit/*` 与 `/control/danger/files/*` 可读。落盘与回显时统一打码 `sld_live_` / `sld_duty_` / `sld_root_` / Bearer / 常见 JSON 密钥字段，大载荷折叠为长度标记。
- **`control_enabled` 默认关闭，非必要不要开**：只有真的需要外部程序控制服务器时才开启。`control_token` 已废弃，控制面走 API Key。
- **`danger_zone_enabled` 默认关闭（极高危，非必要切勿开启）**：原 `terminal_enabled` 与 `/control/terminal/*` 已移除，全部高危能力统一收敛到 `/control/danger/*`（无沙箱全文件系统、三来源全量合并审计检索/导出、以及无限制远程系统终端 `/control/danger/terminal/exec` 与 `WSS /control/danger/terminal/ws`）。危险区强制同时满足 `danger_zone_enabled: true` + **SLDataAPI 原生 TLS**（不接受明文，也不接受反向代理终止 TLS 或任何 `X-Forwarded-Proto` / `Forwarded` 头部）+ 唯一 `root` API Key，判定顺序为 `401 unauthorized` → `404 danger_zone_disabled` → `403 danger_zone_tls_required` → `403 danger_zone_root_required`。危险区文件操作受 `danger_max_whole_file_bytes`（默认 8 MiB，`413 danger_file_too_large`）、`danger_max_chunk_bytes`（默认 4 MiB，`413 danger_chunk_too_large`）与 `danger_max_body_bytes`（默认 16 MiB，仅危险区 `write`/`write_chunk`，`413 payload_too_large`；其它危险端点维持 64 KiB 上限，WS `call` 通道维持 256 KiB 上限）约束，超限在读取/解码/分配请求体前即拒绝，`write_chunk` 流式落盘避免整文件内存膨胀。**远程终端不再做宿主进程权限检测或提权命令黑名单拦截，直接以游戏服务器进程当前的操作系统权限运行**；请妥善保管 `root` Key、固定自签 TLS 指纹，并保护好 `control_log.json`、`terminal-audit.log` 与 `danger-audit.log`。
- **危险区子开关、探测端点与遗弃 `.sldpart` 自动清理**：`danger_files_enabled`、`danger_terminal_enabled`、`danger_recordings_enabled`、`danger_plugins_enabled`、`danger_replays_enabled` 默认均为 `false`，仅在 `danger_zone_enabled: true` 且通过 TLS / root 校验后判定（对应返回 `404 danger_files_disabled` / `danger_terminal_disabled` / `danger_recordings_disabled` / `danger_plugins_disabled` / `danger_replays_disabled`），建议只开启实际需要的子功能。`POST /control/danger/status` 与 `POST /control/whoami` 对任意已鉴权 Key 开放（仅返回开关状态、是否存在 root Key、调用方身份与上限，不含任何密钥或文件内容，不写审计）。分块上传使用 `upload_id` 与整文件 `sha256` 校验，目标文件仅在校验通过后才被替换；当 `danger_zone_enabled && danger_files_enabled` 时，插件将创建的 `.sldpart` 路径持久化至受 `AuditFileGuard` 保护的 `danger-upload-index.json`，启动时与每小时自动清扫超过 `danger_upload_part_max_age_hours`（默认 24 小时，钳制 1..8760）的遗弃文件并记入危险区审计（`endpoint: "system:upload_part_cleanup"`）。清扫仅允许删除绝对路径且以 `.sldpart` 结尾的文件（防止篡改索引误删其他文件）；无全盘扫描，索引丢失或出厂重置前遗留的孤儿文件需手工经 `upload_abort` / `files/delete` 删除。
- **危险区插件上传与安装策略（`/control/danger/plugins/*`，默认关闭）**：仅当 `danger_zone_enabled: true` 且 `danger_plugins_enabled: true` 时对唯一 `root` Key + SLDataAPI 原生 TLS 开放。**任意 DLL 策略**：按服主决策，允许安装任意合法 .NET 程序集 DLL，不强制要求强名称签名（`inspect` 中的 `strong_name` 仅作信息展示，永不阻断安装）；插件在重启后将以游戏服务器进程权限运行，**审查与信任所安装 DLL 的责任完全由 `root` 持有者承担**。所有安装均通过 `<configDir>/danger-plugin-staging/<upload_id>.dll`（受 `AuditFileGuard` 保护，非 `root` 不可读写/列举，过期按 `danger_upload_part_max_age_hours` 有界非递归清理，出厂重置清空）与 `danger_plugin_max_bytes` 上限受控落地；`inspect` 绝不加载或执行 DLL；禁止覆盖 SLDataAPI 自身（`403 plugin_self_overwrite_forbidden`）；每次成功安装都会在 `danger-audit.log` 写入包含完整 `sha256`、`target_path`、`replaced_sha256` 等信息的显式 `plugin_install` 记录（无文件字节）。**绝不自动重启**：新安装的 DLL 仅在服务器重启后生效，任何安装或独立重启请求若需重启均须精确提供 `confirm: "RESTART"`（否则 `400 restart_confirmation_required` 且不安装任何文件），确认后先向 `/ws/control` 广播 `server.restart_scheduled` 并记录 `plugin_restart` 审计，再于约 5 秒后在主线程调用 `Server.Restart()`。
- **日志空间监控与审计写失败告警（`/control/logs/status` 与 `logs.size_warning`）**：按 `control_audit`、`terminal_audit`、`danger_audit`、`sldataapi`、`server` 五分类仅统计文件数与字节数（绝不泄露内容，`sldataapi` 与 `server` 排除全部三类审计文件防重复计数；体积阈值 `log_warn_total_bytes` / `log_warn_file_bytes` / `log_warn_file_count`，严格大于触发 `too_large` / `file_too_large` / `too_many_files`），同时 `danger_audit` 始终携带 `write_failure` 状态并在审计写盘失败时附加 `write_failed` / `danger_audit_write_failed` 并立即推送 WS 事件，及时提醒运维清理或修复磁盘权限。
- **TLS 与端口暴露**：`tls_mode` 默认 `optional`，首次启动在配置目录生成自签证书（`sld_tls.pfx` + 随机密码 `sld_tls.pwd`），`http_port` 与 `voice_port` 同端口同时接受 TLS 与明文；`required` 时明文一律 426（`tls_required`）；`off` 为纯明文。证书是自签的，客户端应**固定 SHA-256 指纹**（启动横幅 `TLS: <mode>, SHA-256 <指纹>` 或本地 `sldataapi cert show`），不要关闭证书校验；`sldataapi cert regen` 轮换后客户端须重新确认指纹。`sld_tls.pfx` / `sld_tls.pwd` 等同私钥，不要外传或提交到仓库。端口监听在所有网卡上：**明文端口不要直接暴露公网**——对外请用 `tls_mode: required` + 指纹固定，或只对内网 / 反向代理（Nginx/Caddy，HTTPS）开放，并做 IP 白名单。
- **`FileRoot` 尽量不要设置成比必要范围更大的目录**，权限最小化。
- **语音转发/录音与危险区按玩家分轨/服务端实时混音端点**（`voice_enabled` / `voice_record_enabled` / `danger_recordings_enabled`）涉及玩家隐私，启用前请确认服务器规则中已告知玩家，并妥善控制录音文件的访问权限。自 2.6.4 起，录音从 2.6.3 的按频道分轨 WAV 归档升级为按说话人分轨的 48 kHz 原始语音 WAV（`<base>.player_<track_id>.wav`）与 `<base>.speakers.json` v2 索引并由服务端按需实时混音。所有录音产物（`voice_round_*.zip`、`<base>.player_<track_id>.wav`、`<base>.speakers.json`）与生效录音目录（`VoiceRecords`）均由 `AuditFileGuard` 对所有非 `root` 文件/日志端点强制拦截（`403 forbidden` 且不列出）；仅 `root` + SLDataAPI 原生 TLS 的危险区文件端点与录音只读/流式端点（`POST /control/danger/recordings/{list,timeline,read_chunk}` 与 `GET/HEAD /control/danger/recordings/stream`）可访问。录音 ID 严格限定为 `^voice_round_[0-9]{1,9}_[0-9]{8}_[0-9]{6}$`，音轨 ID 严格限定为 `^(p[0-9]{1,9}|n[0-9]{1,10})$`，服务端做完整目录前缀 containment 校验，绝不接受客户端文件路径（混音器同样仅按校验后的 ID 拼接安全路径，绝不盲信 JSON 中的路径字段）；`stream` 端点仅从请求头读取 API Key（绝不读取查询串）、忽略 `control_transport`、统一输出 `Cache-Control: no-store` 与 `X-Content-Type-Options: nosniff`、`mix` 模式按 64 KiB 子窗口实时混音（绝不整轨落内存或落盘）并沿用 socket 写超时。**Range 请求审计策略**：所有 `POST /control/danger/recordings/*` 调用与所有已鉴权 403 门控拒绝照常写入 `danger-audit.log`；对 `GET/HEAD /control/danger/recordings/stream`，因媒体播放器拖动播放会产生大量连续 Range 请求，仅在**无 `Range` 请求头**（含 `t_ms` 时间跳转）或**字节范围从 0 开始**时记录一条 `danger-audit.log` 条目，既保留每次回放/下载起点审计又避免日志被高频 Range 请求淹没。`factory-reset` 将录音与回放视作用户数据原样保留。未完成握手的语音转发连接占用独立 pending 池（超时仍适用），**不占已鉴权 `MaxClients` 席位**。语音口鉴权是 **API Key**，不是已废弃的 `control_token`。
- **回合移动回放（beta，`beta_round_replay` / `danger_replays_enabled`，默认关闭）**：回放记录全部玩家整局的精确移动坐标、朝向、房间、角色、昵称与 Steam/Northwood ID，属于敏感行为与取证数据，启用录制前应在服务器规则中告知玩家并通过 `beta_replay_max_rounds`（默认 5，钳制 1..50）与 `beta_replay_max_frame_bytes`（默认 32 MiB，钳制 1 MiB..512 MiB）控制保留周期与单局磁盘占用。回放目录（`Replays`，与 `VoiceRecords` 同级）与 `replay_round_*`（含 `.sldreplay.zip`、`.sldreplay.zip.sldtmp`、`.frames.jsonl.sldtmp`）由 `AuditFileGuard` 对全部非 `root` 路径强制拦截（`403 forbidden` 且不列出）；API 读取严格要求 `danger_zone_enabled: true` + `danger_replays_enabled: true` + SLDataAPI 原生 TLS + 唯一 `root` Key（`POST /control/danger/replays/{list,frames,map,read_chunk}` 与 `GET/HEAD /control/danger/replays/stream`），回放 ID 严格限定为 `^replay_round_[0-9]{1,9}_[0-9]{8}_[0-9]{6}$` 并做完整目录前缀 containment 校验；`stream` 仅从请求头提取 API Key、忽略 `control_transport`、输出 `Cache-Control: no-store` 与 `X-Content-Type-Options: nosniff` 并遵循与录音一致的 Range 审计规则；`factory-reset` 将 `Replays` 视作用户数据原样保留。
- **WebDAV 自动上传默认关闭**（`webdav_upload_enabled`）。启用后每局定稿 zip 会以 HTTPS PUT + Basic Auth 发往 `webdav_url`。**只接受 `https://`**，`http://` 会校验失败并跳过上传（不改变插件自身的 HTTP 数据/控制端口）。密码与 `Authorization` 头不会写入日志；视密码为与 API Key 同级的机密。配置无效时启动只 Warn 一次后跳过，不改变录音本身。
- **`AutoUpdateInstall` 要求入站为正式强签名且验签通过**：安装前校验下载文件公钥令牌为正式发布值 `3ec73bb20070fa9c`，并对下载临时文件调用 Windows `StrongNameSignatureVerificationEx`（`mscoree.dll`，强制验签）——**公钥令牌比对只读元数据，不能代替真验签**。验签 API 不可用、返回失败或签名无效时一律拒绝自动安装（fail-closed）。**当前 DLL 未强签名时**，只要入站通过上述正式令牌 + 真验签，允许一次性引导升级到已签名正式包（不要求当前文件验签、不要求令牌一致）。**当前已强签名时**，另要求下载令牌与当前一致，并对当前插件文件同样验签。未通过正式验签的附件不会被自动安装。签名密钥（`key.snk`）按设计不入库、由发布者本地保管：发布正式 Release 前请用 `dotnet build -c Release` 本地构建（存在 `key.snk` 时自动启用强签名），并核对产物公钥令牌与签名后再上传附件。`auto_update_check` 为 true 时，除启动外还会按 `auto_update_check_interval_hours`（默认 72）静默复查同一 GitHub Releases 通道；安装/提示规则与启动检查相同。上次检查时刻写在配置目录 `update_check_state.json`，频繁重启不会每次都打 API。无更新只打 Debug；有新版本或检查失败才 Warn。`auto_update_check: false` 则启动与周期都不跑。

## 致谢

感谢所有负责任地报告过漏洞的人。
