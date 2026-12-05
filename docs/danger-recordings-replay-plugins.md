# 危险区：语音录音、插件管理与回放协议 / Danger Zone: Recordings, Plugins & Replays

> 所有端点均属于 `/control/danger/*` 命名空间，默认全部关闭，仅限持有唯一 `root` API Key 且通过 **SLDataAPI 原生 TLS** 直连的调用方使用（忽略一切反向代理 TLS 头部）。
>
> *English*: All endpoints below live under `/control/danger/*`, default to disabled, and require the single `root` API key over **SLDataAPI native TLS** (all reverse-proxy TLS headers are ignored).

---

## 1. 危险区子开关与门控矩阵 / Sub-Switches & Gating Table

危险区门控按固定顺序判定（在既有的 `tls_mode: required` 426 与 `control_enabled: false` 404 之后；对 HTTP POST 与 `/ws/control` `call` 通道仍检查 `control_transport`，但字节流端点 `GET/HEAD /control/danger/recordings/stream` 忽略 `control_transport`）：

1. 未鉴权 → `401` `unauthorized`（或 `auth_locked`）
2. `danger_zone_enabled: false` → `404` `danger_zone_disabled`
3. 非 SLDataAPI 原生 TLS → `403` `danger_zone_tls_required`（写入 `danger-audit.log`）
4. 非 `root` API Key → `403` `danger_zone_root_required`（写入 `danger-audit.log`）
5. 对应功能分区子开关关闭 → `404` `danger_<feature>_disabled`（不写入 `danger-audit.log`）

| 路径前缀 / Path Prefix | `DangerFeature` | 配置子开关（默认 `false`） | 关闭时响应（需 1–4 均通过） | `/control/danger/status` 有效位 | 当前状态 / Status |
|---|---|---|---|---|---|
| `/control/danger/recordings/*` | `Recordings` | `danger_recordings_enabled` | `404` `danger_recordings_disabled` | `recordings_enabled` | 本节已实现 / Implemented below |
| `/control/danger/plugins/*` | `Plugins` | `danger_plugins_enabled` | `404` `danger_plugins_disabled` | `plugins_enabled` | 本节已实现 / Implemented below |
| `/control/danger/replays/*` | `Replays` | `danger_replays_enabled` | `404` `danger_replays_disabled` | `replays_enabled` | 门控就绪，端点后续补充 / Gate live; endpoints added later |

> 说明：`files/*` 与 `terminal/*` 分别由 `danger_files_enabled`（`404 danger_files_disabled`）与 `danger_terminal_enabled`（`404 danger_terminal_disabled`）控制；`audit/*` 仅受总开关 `danger_zone_enabled` 控制。`/control/danger/status` 对任意有效 API Key 可调用（绕过 ACL 与危险区门控，不写审计），返回 `enabled`、`files_enabled`、`terminal_enabled`、`recordings_enabled`、`plugins_enabled`、`replays_enabled`（均已与总开关合并）、`native_tls`、`root_key_exists`、`caller_is_root` 以及 `limits: { whole_file_bytes, chunk_bytes, body_bytes, recording_chunk_bytes, plugin_max_bytes }`。
>
> *English*: Sub-switches only take effect when `danger_zone_enabled: true`. `POST /control/danger/status` reports effective flags (`master && flag`) plus `limits.recording_chunk_bytes` and `limits.plugin_max_bytes`. For `/control/danger/replays/*`, unknown paths currently fall through to `404 not_found` only **after** passing the gate.

---

## 2. 语音录音只读与流式预览 / Voice Recordings (`/control/danger/recordings/*`)

### 2.1 相关配置 / Configuration

| 配置键 (`config.yml`) | 默认值 | 说明 / Description |
|---|---|---|
| `danger_zone_enabled` | `false` | 危险区总开关 / Master danger-zone switch |
| `danger_recordings_enabled` | `false` | 危险区录音子开关 / Recordings sub-switch |
| `danger_recording_chunk_bytes` | `4194304` | `recordings/read_chunk` 单块最大原始字节数（4 MiB；`≤0` 取默认，钳制 `65536..16777216`）。不受 `danger_max_whole_file_bytes` 整文件上限约束 / Max chunk bytes for `recordings/read_chunk` (clamped 64 KiB..16 MiB; no whole-file cap applies) |
| `voice_enabled` / `voice_record_enabled` | `false` / `false` | 需两者同时开启才会产生新录音；只读 API 仍可读取历史已定稿录音 / Both required to record new rounds; read API can still serve existing finalized rounds |
| `voice_record_dir` | `""` | 录音目录；空 = `%AppData%/SCP Secret Laboratory/SLDataAPI/VoiceRecords` |
| `voice_preview_enabled` | `true` | 是否产出 `<base>.preview.wav`（16 kHz / 16-bit / 单声道墙钟预览混音） |
| `voice_preview_max_minutes` | `90` | 单局预览最大时长（分钟，钳制 `1..600`） |

### 2.2 录音 ID、目录边界与定稿语义 / ID Rules, Containment & Finalization

- **录音 ID 格式**：必须严格匹配 `^voice_round_[0-9]{1,9}_[0-9]{8}_[0-9]{6}$`，不接受任何其他字符、前后空白、扩展名或路径分隔符；非法值一律返回 `400` `invalid_recording_id`。
- **目录限制**：客户端永远不能传入文件路径；服务端仅通过 `Path.Combine(recordDir, RecordingFiles.XxxFileName(id))` 拼接目标文件名，并做规范化完整路径前缀边界校验，确保绝对无法逃出录音目录。
- **定稿状态**：仅当 `<id>.zip` 存在时 `finalized` 为 `true`。正在录制或打包中的当前回合（来自 `VoiceRecorder.CurrentRoundBase`）以及目录内仅有散件而无 `.zip` 的回合在 `list` 中以 `finalized: false`、`sha256: null`、`preview_available: false`、`preview: null`、`files: []` 列出；对其调用 `timeline`、`read_chunk` 或 `stream` 一律返回 `409` `recording_not_finalized`。

*English*: Recording IDs must match `^voice_round_[0-9]{1,9}_[0-9]{8}_[0-9]{6}$` verbatim (otherwise `400 invalid_recording_id`). Client paths are never accepted; files are resolved strictly under the configured recording directory with full-path prefix verification. A round is `finalized: true` iff `<id>.zip` exists; active or loose-file rounds appear in `list` with `finalized: false`, `sha256: null`, and `preview_available: false`, and return `409 recording_not_finalized` on `timeline`, `read_chunk`, and `stream`.

### 2.3 `POST /control/danger/recordings/list`

支持 HTTP POST 与 `/ws/control` `call` 信封（随 `control_transport`）。按开始时间最新在前排序。

**请求体 / Request body**

```json
{ "limit": 50 }
```

- `limit`：可选整数，默认 `50`，钳制至 `1..200`（非整数返回 `400 invalid_argument`）。

**响应 `data` / Response `data`**

```json
{
  "dir_configured": true,
  "recording_enabled": true,
  "count": 1,
  "recordings": [
    {
      "id": "voice_round_3_20261205_170000",
      "round_number": 3,
      "started_at": "2026-12-05T17:00:00.0000000+08:00",
      "finalized": true,
      "duration_ms": 185420,
      "size_bytes": 4812340,
      "sha256": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
      "preview_available": true,
      "preview": {
        "format": "wav",
        "sample_rate": 16000,
        "channels": 1,
        "size_bytes": 5933484
      },
      "speakers_available": true,
      "participants": [
        {
          "player_id": 7,
          "userid": "76561198000000007-steam",
          "nickname": "Alice",
          "segments": 4,
          "speaking_ms": 12400
        }
      ],
      "files": [
        { "kind": "zip", "size_bytes": 4812340 },
        { "kind": "preview", "size_bytes": 5933484 },
        { "kind": "speakers", "size_bytes": 1842 }
      ]
    }
  ]
}
```

- `started_at`：从录音 ID 解析的带时区偏移 ISO-8601 字符串。
- `duration_ms`：取自 `<id>.speakers.json`，无 sidecar 或未定稿时为 `null`。
- `size_bytes`：已定稿为 `<id>.zip` 大小；未定稿为该局散件文件字节数之和（尚未写入文件时为 `0`）。
- `sha256`：已定稿 `.zip` 的小写十六进制 SHA-256，在内存中按 `(path, length, mtime)` 缓存并在长度或修改时间变化时自动失效；未定稿为 `null`。
- `preview_available`：`finalized && preview.wav 存在`；为 `false` 时 `preview` 为 `null`。
- `participants`：取自 `<id>.speakers.json`，无 sidecar 或未定稿时为 `[]`。
- `files`：已定稿回合中实际存在的可读产物列表（顺序 `zip` / `preview` / `speakers`）；未定稿为 `[]`。

### 2.4 `POST /control/danger/recordings/timeline`

支持 HTTP POST 与 `/ws/control` `call` 信封。

**请求体 / Request body**

```json
{ "id": "voice_round_3_20261205_170000" }
```

**响应 `data` / Response `data`**：原样返回 `<id>.speakers.json` 对象（见 2.7 节格式说明）。

**错误码**：
- `400` `invalid_recording_id`：ID 非法
- `404` `recording_not_found`：未知回合
- `409` `recording_not_finalized`：回合进行中或仍在打包
- `404` `recording_speakers_missing`：回合已定稿但缺少 `<id>.speakers.json`（旧版历史录音）

### 2.5 `POST /control/danger/recordings/read_chunk`

支持 HTTP POST 与 `/ws/control` `call` 信封。不受整文件上限（`danger_max_whole_file_bytes`）约束，可分块读取任意大小的录音归档与预览文件。

**请求体 / Request body**

```json
{
  "id": "voice_round_3_20261205_170000",
  "file": "zip",
  "offset": 0,
  "length": 1048576
}
```

- `file`：`"preview"` | `"zip"` | `"speakers"`
- `offset`：非负整数（省略默认为 `0`）
- `length`：可选非负整数；省略时默认为 `min(danger_recording_chunk_bytes, 1048576)`；大于 `danger_recording_chunk_bytes` 时返回 `413` `danger_chunk_too_large`（`data: { "code": "danger_chunk_too_large", "limit_bytes": ... }`）
- 说明：经 `/ws/control` `call` 通道调用时，请控制单块大小以适配 WS 单帧 256 KiB 上限（建议 `≤ ~180 KiB`）；大文件下载或在线播放请优先使用 2.6 节的 HTTP Range 流式端点。

**响应 `data` / Response `data`**

```json
{
  "id": "voice_round_3_20261205_170000",
  "file": "zip",
  "offset": 0,
  "length": 1048576,
  "next_offset": 1048576,
  "total_bytes": 4812340,
  "eof": false,
  "data_base64": "UEsDBBQAAAAI...",
  "content_type": "application/zip"
}
```

- `content_type` 映射：`preview` → `"audio/wav"`，`zip` → `"application/zip"`，`speakers` → `"application/json"`。
- `offset == total_bytes` 返回 `200`（`length: 0`, `eof: true`, `data_base64: ""`）；`offset > total_bytes` 返回 `416` `range_not_satisfiable`。

### 2.6 `GET` / `HEAD /control/danger/recordings/stream?id=<id>&file=preview|zip`

用于浏览器 / 移动客户端媒体播放器直接拖动播放 `<id>.preview.wav` 以及流式下载 `<id>.zip`。

- **忽略 `control_transport`**：即使 `control_transport: ws`，本端点仍直接通过原生 TLS HTTP 端口提供字节流服务（本端点是二进制字节流，而非控制 RPC 调用）。对 `/ws/control` `call` 或 HTTP `POST` 调用本路径返回 `405` `method_not_allowed`。
- **校验顺序**：
  1. `tls_mode: required` 明文拒绝（`426 tls_required`）
  2. `control_enabled: false` → `404 not_found`
  3. **仅从请求头提取 API Key**（`Authorization: Bearer <key>` 或 `X-SLDataAPI-Key`；**绝不从 URL 查询串读取凭据**）→ `401 unauthorized` / `auth_locked`
  4. `DangerZoneGate.EvaluateForPath`（含全部开关；403 拒绝照常记入 `danger-audit.log`）→ `404 danger_zone_disabled` / `403 danger_zone_tls_required` / `403 danger_zone_root_required` / `404 danger_recordings_disabled`
  5. HTTP 方法必须为 `GET` 或 `HEAD` → 否则 `405 method_not_allowed`（带 `Allow: GET, HEAD`）
  6. 校验 `id` 与 `file`（仅允许 `preview` / `zip`，不支持 `speakers`）及录音定稿/存在状态（同 `read_chunk`：`400` / `404` / `409`）
- **HTTP Range 行为**：
  - 支持单个字节范围：`bytes=a-b`、`bytes=a-`、`bytes=-n`。
  - **多范围（如 `bytes=0-10, 20-30`）与未知单位**：不返回 `416`，按契约忽略并返回 `200` 全量。
  - **无 `Range` 头**：返回 `200 OK` 全量流。
  - **有效单范围**：返回 `206 Partial Content`，响应头包含 `Content-Range: bytes <start>-<end>/<total>`、`Content-Length`、`Accept-Ranges: bytes`、`Content-Type`（`audio/wav` 或 `application/zip`）、`Cache-Control: no-store`、`X-Content-Type-Options: nosniff`、`Content-Disposition`（`zip` 为 `attachment; filename="<id>.zip"`，`preview` 为 `inline`）。
  - **不可满足或非法范围**（`start > end`、溢出、`start >= total`、`bytes=-0`、或 0 字节文件上的单范围）：返回 `416 Range Not Satisfiable`，携带 `Content-Range: bytes */<total>` 与 JSON 错误体 `code: "range_not_satisfiable"`。
  - **`HEAD` 请求**：返回相同状态码与响应头，不发送响应体字节。
- **流式写盘与超时**：从 `FileStream`（`FileShare.Read`）按 64 KiB 块直接流式写出，无整文件内存缓冲；复用现有 30 秒 socket 写超时，防止卡死客户端永久占用工作线程。
- **Range 审计策略**：媒体播放器拖动播放会产生大量连续 Range 请求，为避免审计日志刷屏，仅在**无 `Range` 头**或**解析后的范围从字节偏移 0 开始**时，为每次 `GET`/`HEAD` 记录**一条** `danger-audit.log` 条目：`endpoint: "/control/danger/recordings/stream"`，`body: {"id":"...","file":"...","range":null|"bytes=0-..."}`。所有 403 门控拒绝（`danger_zone_tls_required` / `danger_zone_root_required`）无论是否携带 Range 均照常审计。

*English*: `GET`/`HEAD /control/danger/recordings/stream?id=<id>&file=preview|zip` intentionally ignores `control_transport` (it is a binary byte stream, not a control RPC call). Auth keys are read from headers only (never the query string). Single ranges (`bytes=a-b`, `bytes=a-`, `bytes=-n`) return `206 Partial Content`; multi-range headers (containing `,`) are ignored and served as `200` full; invalid/overflow/unsatisfiable ranges return `416` with `Content-Range: bytes */total` and JSON `range_not_satisfiable`. Data is streamed in 64 KiB chunks from `FileStream` (`FileShare.Read`) with existing socket write timeouts. To prevent media-player Range spam, one danger-audit entry is recorded per GET/HEAD only when there is no `Range` header or the range starts at byte `0` (`endpoint: "/control/danger/recordings/stream"`, `body: {"id","file","range"}`).

### 2.7 `<base>.speakers.json` 与 `<base>.preview.wav` 格式说明 / Sidecar & Preview Format

- **时间基准（Timebase）**：`timebase: "round_wall_ms"`（回合内单调墙钟毫秒），与同目录的 `<base>.preview.wav` 严格对齐（`16 kHz / 16-bit / 单声道` PCM WAV，每 3 个 48 kHz 采样取均值降采样、按说话人独立游标写入、重叠音频 int16 饱和叠加、定稿补齐墙钟总时长；`.preview.wav` 位于 `.zip` 同目录且不打入 `.zip`）。
- **说话人分段（`segments`）**：同一说话人静默超过 `800 ms` 开启新段；**允许不同说话人时间段重叠**；按 `start_ms` 升序、再按 `player_id` 升序排列。每段包含：`start_ms`、`end_ms`、`player_id`、`nickname`、`userid`、`channel_code`、`snapshot_id`（可为 `null`）。所有文本字段均已剥离控制字符。
- **状态快照（`snapshots`）**：开段时与持续讲话期间每 `1000 ms` 最多在主线程惰性重评一次，若状态变化则在当前时刻切段并开启新段；完全等价的快照复用同一键（`s1`、`s2`…）。每个快照对象包含字段：
  - `player_id`、`userid`、`nickname`
  - `role_code`、`role`、`team_code`、`team`
  - `zone_code`、`zone`、`room_code`、`room`
  - `health`（规整至 1 位小数）
  - `items`：`[{ "item_code", "item", "serial" }]`（按 `serial` 升序归一化）
- **参与者汇总（`participants`）**：`[{ "player_id", "userid", "nickname", "segments", "speaking_ms" }]`。
- **预览元信息（`preview`）**：启用预览时为 `{ "file": "<base>.preview.wav", "format": "wav", "sample_rate": 16000, "channels": 1 }`；若 `voice_preview_enabled: false` 则为 `null`。

### 2.8 错误码汇总 / Error Codes

| HTTP 状态 | `code` | 含义 / Meaning |
|---|---|---|
| `400` | `invalid_recording_id` | 录音 ID 不匹配 `^voice_round_[0-9]{1,9}_[0-9]{8}_[0-9]{6}$` |
| `400` | `invalid_argument` / `bad_request` | `file`、`limit`、`offset`、`length` 或 JSON/查询串格式非法 |
| `404` | `danger_recordings_disabled` | `danger_recordings_enabled: false` |
| `404` | `recording_not_found` | 未知录音回合（无 zip、非当前回合、无散件） |
| `404` | `recording_speakers_missing` | 回合已定稿但缺少 `<id>.speakers.json`（`timeline`） |
| `404` | `recording_file_missing` | 回合已定稿但请求的目标文件不存在（`read_chunk` / `stream`） |
| `405` | `method_not_allowed` | `stream` 收到非 `GET`/`HEAD` 方法（或经 WS `call` 调用） |
| `409` | `recording_not_finalized` | 回合正在进行或尚未定稿出 `.zip` |
| `413` | `danger_chunk_too_large` | `read_chunk` 请求的 `length` 超过 `danger_recording_chunk_bytes`（`data.limit_bytes`） |
| `416` | `range_not_satisfiable` | `read_chunk` 的 `offset > total_bytes`，或 `stream` 的 `Range` 非法/不可满足（带 `Content-Range: bytes */total`） |

### 2.9 隐私与安全说明 / Privacy & Security Notes

- 语音录音包含玩家真实语音、昵称、Steam/Northwood ID 与局内状态快照，属于敏感个人与取证数据。
- 开启录音时，插件会在每局开局向在线玩家展示 3 秒录音告知提示；服主亦应在服务器规则中明确公示录音与保留周期（`voice_record_max_rounds`）。
- 所有非 `root` 文件/日志端点（`/control/files/*`、`/control/logs`）均由 `AuditFileGuard` 强制屏蔽录音目录与 `voice_round_*` / `replay_round_*` 文件；录音 API 严格要求 `danger_zone_enabled` + `danger_recordings_enabled` + SLDataAPI 原生 TLS + 唯一 `root` Key。
- 流式响应统一携带 `Cache-Control: no-store` 与 `X-Content-Type-Options: nosniff`，避免中间层或浏览器磁盘缓存敏感语音；每次列表、时间轴、分块与从零开始的流式访问均记录至受保护的 `danger-audit.log`。
- `sldataapi factory-reset` 将录音目录视作用户数据原样保留，如需彻底清除历史录音须由服主在服务器本机或经 `root` 显式清理。

*English*: Voice recordings contain player audio, identifiers, and gameplay snapshots. Enable only after notifying players (an in-game hint is displayed at round start) and configure retention via `voice_record_max_rounds`. All non-root endpoints are blocked by `AuditFileGuard`; recording endpoints require `root` + native TLS + `danger_recordings_enabled`, emit `Cache-Control: no-store` and `X-Content-Type-Options: nosniff`, and log access to `danger-audit.log`. `sldataapi factory-reset` keeps recordings untouched as user data.

---

## 3. 危险区插件管理 / Danger-Zone Plugins (`/control/danger/plugins/*`)

### 3.1 策略与安全边界 / Policy & Security Boundaries

- **任意 DLL 策略**：允许 `root` 安装任意合法 .NET 程序集 DLL（不强制要求强名称签名；`strong_name` 仅作信息展示，永不阻断安装），安装第三方 DLL 的风险由 `root` 持有者自行承担。
- **全链路审计**：所有调用均写入 `danger-audit.log`（`upload_chunk` 的 `data_base64` 折叠为 `<base64 N chars>`），且每次成功安装与计划重启还会额外写入带完整 `sha256` 的显式审计记录（`plugin_install` / `plugin_restart`）。
- **无自动重启**：新安装的 DLL 仅在游戏服务器重启后生效，**插件绝不会自动重启服务器**；仅当调用方显式传 `confirm: "RESTART"` 时才会在广播 WS 事件后延迟约 5 秒调用主线程 `Server.Restart()`。
- **禁止自覆盖**：程序集名称等于 `SLDataAPI`（不区分大小写）、目标文件名等于 `SLDataAPI.dll` 或目标路径指向自身插件 DLL 时一律阻断（`403 plugin_self_overwrite_forbidden`）。
- **固定暂存目录**：暂存目录固定为 `<configDir>/danger-plugin-staging/`（按需创建），暂存文件路径永远为 `<staging>/<upload_id>.dll`（客户端绝不传入文件路径）。该目录已注册至 `AuditFileGuard` 对全部非 `root` 路径受保护（`403 forbidden`）；`sldataapi factory-reset` 会清空暂存目录，但绝不触碰 LabAPI / EXILED 目录中已安装的插件。

*English*: Any valid .NET assembly DLL may be installed by `root` (no signature requirement; `strong_name` is informational only and never blocks). Installing plugins is `root`'s sole responsibility. Every install records an explicit danger-audit entry including `sha256`. Installed DLLs take effect only after a server restart, and the server **never** restarts automatically. Self-overwrite (`SLDataAPI` / `SLDataAPI.dll`) is always forbidden (`403 plugin_self_overwrite_forbidden`). Staged files always live at `<configDir>/danger-plugin-staging/<upload_id>.dll` (directory created on demand; client never supplies a path), protected from non-root endpoints via `AuditFileGuard`, and wiped by `factory-reset` without touching installed LabAPI/EXILED plugins.

### 3.2 相关配置 / Configuration

| 配置键 (`config.yml`) | 默认值 | 说明 / Description |
|---|---|---|
| `danger_zone_enabled` | `false` | 危险区总开关 / Master danger-zone switch |
| `danger_plugins_enabled` | `false` | 危险区插件管理子开关（关闭返回 `404 danger_plugins_disabled`）/ Plugins sub-switch |
| `danger_plugin_max_bytes` | `16777216` | 单个插件 DLL 上传总字节数上限（16 MiB；`≤0` 取默认，钳制 `65536..67108864`；超限 `413 plugin_too_large`）/ Max total plugin DLL upload size (clamped 64 KiB..64 MiB) |
| `danger_max_chunk_bytes` | `4194304` | 单块解码字节上限（4 MiB；超限 `413 danger_chunk_too_large`）/ Single chunk cap |
| `danger_max_body_bytes` | `16777216` | HTTP 请求体大小上限（适用于 `plugins/upload_chunk` 与 `files/write*`；超限 `413 payload_too_large`；WS `call` 通道仍为 `256 KiB`，建议单块 `≤ ~180 KiB`）/ HTTP body cap for `upload_chunk` |
| `danger_upload_part_max_age_hours` | `24` | 遗弃 `.sldpart` 与过期暂存 `.dll` 的自动清理保留小时数（`≤0` 取 `24`，钳制 `1..8760`）/ Max age in hours for auto-cleaning abandoned `.sldpart` and completed staged `.dll` files |

### 3.3 `POST /control/danger/plugins/upload_chunk`

支持 HTTP POST 与 `/ws/control` `call` 信封。复用 `DangerFileService.WriteChunkUpload`，目标路径固定为 `<configDir>/danger-plugin-staging/<upload_id>.dll`（`overwrite: true`）。

**请求体 / Request body**

```json
{
  "upload_id": "plugin_upload_001",
  "offset": 0,
  "data_base64": "TVqQAAMAAAAEAAAA...",
  "final": false,
  "sha256": "optional-until-final-true-64-hex"
}
```

- `upload_id`：必须匹配 `[A-Za-z0-9_-]{8,64}`（否则 `400 bad_request`）。
- `offset`：非负整数，必须严格等于当前 `.sldpart` 字节数，否则 `409 danger_upload_offset_mismatch`（`data: { code, expected_offset, received_bytes }`）。
- `final`：可选布尔（默认 `false`）；为 `true` 时必须提供 64 位十六进制 `sha256`（不一致 → `422 danger_upload_checksum_mismatch` 并删除 part）。
- 总大小上限：若 `offset + decoded.Length > danger_plugin_max_bytes`，返回 `413 plugin_too_large`（`data: { "code": "plugin_too_large", "limit_bytes": 16777216 }`），**保留已有 `.sldpart`** 以便客户端调用 `upload_abort` 清理。

**响应 `data` / Response `data`**（与 `files/write_chunk` 上传模式一致）

- 非最终块：`{ "path", "upload_id", "offset", "written", "next_offset", "received_bytes", "completed": false }`
- 最终块（`final: true`）：`{ "path", "upload_id", "size", "total_bytes", "sha256", "completed": true }`

### 3.4 `POST /control/danger/plugins/upload_status` 与 `upload_abort`

- **`POST /control/danger/plugins/upload_status`**
  - 请求体：`{ "upload_id": "plugin_upload_001" }`
  - 响应 `data`：`{ "path": "<staging>/<upload_id>.dll", "upload_id": "...", "exists": false, "received_bytes": 0, "staged": true }`（`exists` / `received_bytes` 反映进行中的 `.sldpart`，`staged` 表示已完成的暂存 `.dll` 是否存在）。
- **`POST /control/danger/plugins/upload_abort`**
  - 请求体：`{ "upload_id": "plugin_upload_001" }`
  - 响应 `data`：`{ "path": "<staging>/<upload_id>.dll", "upload_id": "...", "deleted": true }`（同时删除进行中的 `.sldpart` 与已完成的暂存 `.dll`，并从上传索引移除）。

### 3.5 `POST /control/danger/plugins/inspect`

干跑检查暂存 DLL（仅用 `AssemblyName.GetAssemblyName`、字节启发式扫描与 `StrongNameVerifier` 磁盘验签，**绝不加载或执行 DLL**）。

**请求体 / Request body**

```json
{
  "upload_id": "plugin_upload_001",
  "target": "labapi"
}
```

- `target`：可选，`"labapi"` 或 `"exiled"`，用于覆盖自动框架识别（非法值返回 `400 invalid_argument`）。

**框架启发式与目标规则 / Framework Heuristic & Target Rules**

- **字节扫描（ASCII 区分大小写）**：文件字节包含 `"Exiled.API"` → `framework: "exiled"`；否则包含 `"LabApi"` → `framework: "labapi"`；否则 `framework: "unknown"`。
- **目标框架 `target`**：若请求指定 `target` 则采用覆盖值；否则若 `framework` 为 `labapi` / `exiled` 则沿用之；否则为 `null`（阻断项 `plugin_framework_unknown`）。
- **目标目录 `target_dir`**：`labapi` = `Plugin.Instance.FilePath` 所在目录（与 `SLDataAPI.dll` 同目录；不存在则阻断 `plugin_target_unavailable`）；`exiled` = 反射读取 `Exiled.API.Features.Paths.Plugins`（未加载 EXILED 时 `exiled_installed: false`，阻断 `exiled_not_installed`）。
- **目标文件名 `file_name`**：校验程序集名仅含 `[A-Za-z0-9._-]`（禁首尾 `.`、禁 `..`、最长 128 字符），生成 `<assembly_name>.dll`；不合法时 `file_name: null` 并加入阻断项 `plugin_invalid_name`。
- **强名称字段 `strong_name`**：无公钥令牌 → `"unsigned"`；有公钥令牌 → 调用 `StrongNameVerifier.VerifyFile` 得到 `"verified"` | `"invalid"` | `"unavailable"`。**仅作信息展示，永不产生阻断项**。

**响应 `data` / Response `data`**

```json
{
  "upload_id": "plugin_upload_001",
  "file_name": "ExamplePlugin.dll",
  "size_bytes": 49152,
  "sha256": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
  "assembly_name": "ExamplePlugin",
  "version": "1.2.0.0",
  "public_key_token": null,
  "strong_name": "unsigned",
  "framework": "labapi",
  "target": "labapi",
  "target_dir": "C:\\...\\LabAPI\\plugins\\7777",
  "target_path": "C:\\...\\LabAPI\\plugins\\7777\\ExamplePlugin.dll",
  "exists": false,
  "overwrite_required": false,
  "existing_sha256": null,
  "exiled_installed": false,
  "self_overwrite": false,
  "installable": true,
  "blockers": [],
  "restart_needed": true
}
```

### 3.6 `POST /control/danger/plugins/install`

**请求体 / Request body**

```json
{
  "upload_id": "plugin_upload_001",
  "target": "labapi",
  "overwrite": false,
  "expected_sha256": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
  "restart": false,
  "confirm": "RESTART"
}
```

**执行顺序 / Validation & Install Order**

1. 重新执行 `inspect`（未暂存 → `404 plugin_not_staged`；非法程序集 → `422 plugin_invalid_assembly`）；若存在任何阻断项则中止并返回对应状态码与 `data: { "code": "...", "inspect": { ... } }`：
   - `plugin_self_overwrite_forbidden` → `403`
   - `exiled_not_installed` → `409`
   - `plugin_framework_unknown` / `plugin_invalid_name` → `422`
   - `plugin_target_unavailable` → `503`
2. 若提供了 `expected_sha256` 且与暂存 DLL 的 `sha256` 不一致 → `409 plugin_sha256_mismatch`（`data: { code, expected, actual }`）。
3. 若目标文件已存在且 `overwrite != true` → `409 conflict`（`data: { "code": "conflict", "inspect": { ... } }`）。
4. 若 `restart == true` 但 `confirm` 未与 `"RESTART"` 逐字符精确匹配 → `400 restart_confirmation_required`，**不安装任何文件**（暂存文件保持原样）。
5. 将暂存 DLL 复制至 `<target_path>.sldtmp`，再用 `File.Replace`（已存在时）或 `File.Move`（新建时）原子落位，成功后删除暂存 DLL。
6. 写入显式危险区审计行 `endpoint: "plugin_install"`（详见 3.8 节）；若已确认重启，先向 `/ws/control` 广播 `server.restart_scheduled`、打 Warn 日志、写入显式审计行 `endpoint: "plugin_restart"`，再调度主线程约 5 秒后调用 `Server.Restart()`，确保 HTTP/WS 响应先送达客户端。

**响应 `data` / Response `data`**

```json
{
  "installed": true,
  "name": "ExamplePlugin",
  "version": "1.2.0.0",
  "framework": "labapi",
  "target": "labapi",
  "target_path": "C:\\...\\LabAPI\\plugins\\7777\\ExamplePlugin.dll",
  "sha256": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
  "size_bytes": 49152,
  "replaced": false,
  "replaced_sha256": null,
  "restart_needed": true,
  "restart_scheduled": false,
  "restart_in_seconds": null,
  "note": "插件 DLL 已写入目标目录，重启游戏服务器后生效（服务器不会自动重启，可手动重启或调用 /control/danger/plugins/restart）"
}
```

### 3.7 `POST /control/danger/plugins/restart` 与 WS 事件 `server.restart_scheduled`

用于安装完成后由管理端稍后手动触发重启。

- **请求体**：`{ "confirm": "RESTART" }`（必须逐字符精确等于 `"RESTART"`，否则 `400 restart_confirmation_required`）。
- **响应 `data`**：`{ "restart_scheduled": true, "restart_in_seconds": 5 }`。
- **WS 事件 `server.restart_scheduled`**（在调度 `Server.Restart()` 前广播给全部已鉴权 `/ws/control` 会话，不依赖 `subscribe_events`）：

```json
{
  "type": "event",
  "event": "server.restart_scheduled",
  "utc": "2026-12-05T09:30:00.0000000Z",
  "data": {
    "reason": "plugin_install",
    "in_seconds": 5,
    "by_key_id": "root"
  },
  "lang": "zh-CN"
}
```

- `reason`：随安装触发为 `"plugin_install"`，独立调用 `/control/danger/plugins/restart` 为 `"manual"`。

### 3.8 显式审计与过期暂存清理 / Explicit Audit & Staged Cleanup

- **常规危险区审计行**：每次调用 `/control/danger/plugins/*` 均记录一行通用 `danger-audit.log` 条目（`upload_chunk` 的 `data_base64` 折叠为 `<base64 N chars>`）。
- **显式 `plugin_install` 审计行**：每次安装成功后额外写入 `endpoint: "plugin_install"`，其 `body` 为紧凑 JSON（不含任何文件字节）：
  `{"name","version","framework","target_path","sha256","size_bytes","overwrite","replaced","replaced_sha256","restart_requested","upload_id"}`。
- **显式 `plugin_restart` 审计行**：每次经 `install`（`restart: true`）或 `restart` 端点成功排程重启时额外写入 `endpoint: "plugin_restart"`，`body` 为 `{"reason","in_seconds","by_key_id",...}`。
- **过期暂存自动清理**：当 `danger_zone_enabled && (danger_files_enabled || danger_plugins_enabled)` 时，`DangerUploadCleanupService` 在启动与每小时清扫期间，除清扫索引 `.sldpart` 外，还会对 `<configDir>/danger-plugin-staging/` 做**有界非递归**清扫——仅删除直接位于该目录下的过期 `*.dll` 与 `*.sldpart`（超过 `danger_upload_part_max_age_hours`），每删除一个文件写入一条 `key_id: "system"`、`endpoint: "system:upload_part_cleanup"` 的审计记录。

### 3.9 插件端点错误码汇总 / Plugin Error Codes

| HTTP 状态 | `code` | 含义 / Meaning |
|---|---|---|
| `400` | `bad_request` / `invalid_argument` | JSON 非法、`upload_id`/`offset`/`target`/`overwrite`/`restart` 非法、`final=true` 缺 `sha256` |
| `400` | `restart_confirmation_required` | 请求重启时 `confirm` 不等于精确大写 `"RESTART"`（`install` 不会写入任何文件） |
| `403` | `plugin_self_overwrite_forbidden` | 程序集名等于 `SLDataAPI`、目标文件名等于 `SLDataAPI.dll` 或指向插件自身路径（`data.inspect`） |
| `404` | `danger_plugins_disabled` | `danger_plugins_enabled: false` |
| `404` | `plugin_not_staged` | 找不到对应的已完成暂存 `.dll`（`upload_id` 未完成或不存在） |
| `409` | `danger_upload_offset_mismatch` | `upload_chunk` 偏移不等于当前 `.sldpart` 长度（`data.expected_offset`） |
| `409` | `exiled_not_installed` | 目标为 `exiled` 但服务器未加载 EXILED（`data.inspect`） |
| `409` | `plugin_sha256_mismatch` | 暂存 DLL 的 `sha256` 与 `expected_sha256` 不一致（`data.expected` / `data.actual`） |
| `409` | `conflict` | 目标 DLL 已存在且 `overwrite != true`（`data.inspect`） |
| `413` | `danger_chunk_too_large` | 单块超过 `danger_max_chunk_bytes`（`data.limit_bytes`） |
| `413` | `plugin_too_large` | `offset + decoded.Length` 超过 `danger_plugin_max_bytes`（`data.limit_bytes`，保留 part 供 `upload_abort`） |
| `413` | `payload_too_large` | HTTP 请求体超过 `danger_max_body_bytes`（`upload_chunk`）或 `64 KiB`（其他端点） |
| `422` | `danger_upload_checksum_mismatch` | `upload_chunk` 最终块整文件 `sha256` 校验失败（part 已丢弃） |
| `422` | `plugin_invalid_assembly` | `AssemblyName.GetAssemblyName` 失败，非合法 .NET 程序集 |
| `422` | `plugin_framework_unknown` | 无法自动识别框架且未显式传入 `target`（`data.inspect`） |
| `422` | `plugin_invalid_name` | 程序集名称不满足 `[A-Za-z0-9._-]` 安全规则（`data.inspect`） |
| `503` | `plugin_target_unavailable` | 目标插件目录（如 LabAPI 插件目录）不可用（`data.inspect`） |

---

## 4. 危险区回放 / Danger-Zone Replays (`/control/danger/replays/*`)

*将在后续章节补充 / Added in a later section.*

当前版本已启用子开关门控 `danger_replays_enabled`（默认 `false`，关闭返回 `404 danger_replays_disabled`）；开启后，尚未实现的子路径在通过门控后回落到常规 `404 not_found`。

*English*: Added in a later section. The `danger_replays_enabled` sub-switch gate (`404 danger_replays_disabled`) is already active; when enabled, unimplemented paths under `/control/danger/replays/*` currently return `404 not_found` after the gate.
