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
| `/control/danger/plugins/*` | `Plugins` | `danger_plugins_enabled` | `404` `danger_plugins_disabled` | `plugins_enabled` | 门控就绪，端点后续补充 / Gate live; endpoints added later |
| `/control/danger/replays/*` | `Replays` | `danger_replays_enabled` | `404` `danger_replays_disabled` | `replays_enabled` | 门控就绪，端点后续补充 / Gate live; endpoints added later |

> 说明：`files/*` 与 `terminal/*` 分别由 `danger_files_enabled`（`404 danger_files_disabled`）与 `danger_terminal_enabled`（`404 danger_terminal_disabled`）控制；`audit/*` 仅受总开关 `danger_zone_enabled` 控制。`/control/danger/status` 对任意有效 API Key 可调用（绕过 ACL 与危险区门控，不写审计），返回 `enabled`、`files_enabled`、`terminal_enabled`、`recordings_enabled`、`plugins_enabled`、`replays_enabled`（均已与总开关合并）、`native_tls`、`root_key_exists`、`caller_is_root` 以及 `limits: { whole_file_bytes, chunk_bytes, body_bytes, recording_chunk_bytes }`。
>
> *English*: Sub-switches only take effect when `danger_zone_enabled: true`. `POST /control/danger/status` reports effective flags (`master && flag`) plus `limits.recording_chunk_bytes`. For `/control/danger/plugins/*` and `/control/danger/replays/*`, unknown paths currently fall through to `404 not_found` only **after** passing the gate.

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

*将在后续章节补充 / Added in a later section.*

当前版本已启用子开关门控 `danger_plugins_enabled`（默认 `false`，关闭返回 `404 danger_plugins_disabled`）；开启后，尚未实现的子路径在通过门控后回落到常规 `404 not_found`。

*English*: Added in a later section. The `danger_plugins_enabled` sub-switch gate (`404 danger_plugins_disabled`) is already active; when enabled, unimplemented paths under `/control/danger/plugins/*` currently return `404 not_found` after the gate.

---

## 4. 危险区回放 / Danger-Zone Replays (`/control/danger/replays/*`)

*将在后续章节补充 / Added in a later section.*

当前版本已启用子开关门控 `danger_replays_enabled`（默认 `false`，关闭返回 `404 danger_replays_disabled`）；开启后，尚未实现的子路径在通过门控后回落到常规 `404 not_found`。

*English*: Added in a later section. The `danger_replays_enabled` sub-switch gate (`404 danger_replays_disabled`) is already active; when enabled, unimplemented paths under `/control/danger/replays/*` currently return `404 not_found` after the gate.
