# 危险区：语音录音、插件管理与回放协议 / Danger Zone: Recordings, Plugins & Replays

> 本文档为 SLDataAPI **2.6.4 Profundis** 危险区三项能力（**语音录音**、**插件管理**、**回合移动回放**）的应用层精确契约。
> 所有端点均属于 `/control/danger/*` 命名空间，默认全部关闭，仅限持有唯一 `root` API Key 且通过 **SLDataAPI 原生 TLS** 直连的调用方使用（忽略一切反向代理 TLS 头部）。
>
> *English*: This document is the authoritative application contract for the three Danger Zone features in SLDataAPI **2.6.4 Profundis**: **Voice Recordings**, **Plugins**, and **Round Movement Replays**. All endpoints live under `/control/danger/*`, default to disabled, and require the single `root` API key over **SLDataAPI native TLS** (all reverse-proxy TLS headers are ignored).

---

## 1. 门控与通用规则 / Gating & Common Rules

### 1.1 访问边界与判定顺序 / Access Boundary & Check Order

- **仅唯一 `root` API Key**：全部 `/control/danger/*` 端点绕过常规 `EndpointAcl`，`admin` / `duty` 即使配置 `endpoints_override` 也永不可达。
- **仅 SLDataAPI 原生 TLS**：必须直接与 SLDataAPI 同端口 TLS 握手建立加密连接；不接受明文，也不接受反向代理终止 TLS（忽略 `X-Forwarded-Proto` / `Forwarded` 等任何代理头部，无放宽开关；`trusted_proxies` 仅用于可信代理链下识别客户端真实 IP，不放宽原生 TLS 要求；`/ws/control` 单 Key 并发会话上限由 `ws_control_max_sessions_per_key` 控制，默认 8，热重载生效）。
- **总开关 + 功能子开关**：需同时启用 `danger_zone_enabled: true` 与对应功能的独立子开关（均默认 `false`）。

请求严格按以下顺序判定：

1. `tls_mode: required` 明文拒绝 → `426` `tls_required`
2. `control_enabled: false` → `404` `not_found`
3. `control_transport` 互斥校验（仅对 HTTP `POST` 与 `/ws/control` `call` 生效；字节流端点 `GET/HEAD /control/danger/recordings/stream` 与 `GET/HEAD /control/danger/replays/stream` 故意忽略 `control_transport`）→ `404` `transport_mismatch`
4. 未鉴权 / Key 无效或锁定（**仅从请求头提取** `Authorization: Bearer <key>` 或 `X-SLDataAPI-Key: <key>`，严禁从 URL 查询串读取凭据）→ `401` `unauthorized` 或 `401` `auth_locked`
5. `danger_zone_enabled: false` → `404` `danger_zone_disabled`（不写入 `danger-audit.log`）
6. 非 SLDataAPI 原生 TLS → `403` `danger_zone_tls_required`（写入 `danger-audit.log`）
7. 非 `root` API Key → `403` `danger_zone_root_required`（写入 `danger-audit.log`）
8. 对应功能分区子开关关闭 → `404` `danger_<feature>_disabled`（不写入 `danger-audit.log`）

| 路径前缀 / Path Prefix | `DangerFeature` | 配置子开关（默认 `false`） | 关闭时响应（需 1–7 均通过） | `/control/danger/status` 有效位 | 状态 / Status |
|---|---|---|---|---|---|
| `/control/danger/recordings/*` | `Recordings` | `danger_recordings_enabled` | `404` `danger_recordings_disabled` | `recordings_enabled` | 见第 2 节 / Section 2 |
| `/control/danger/plugins/*` | `Plugins` | `danger_plugins_enabled` | `404` `danger_plugins_disabled` | `plugins_enabled` | 见第 3 节 / Section 3 |
| `/control/danger/replays/*` | `Replays` | `danger_replays_enabled` | `404` `danger_replays_disabled` | `replays_enabled` | 见第 4 节 / Section 4 |

> 说明：`files/*` 与 `terminal/*` 分别由 `danger_files_enabled`（`404 danger_files_disabled`）与 `danger_terminal_enabled`（`404 danger_terminal_disabled`）控制；`audit/*` 仅受总开关 `danger_zone_enabled` 控制。
>
> `POST /control/danger/status` 与 `POST /control/whoami` 对任意有效 API Key 可调用（绕过 ACL 与危险区门控，不写审计）。`/control/danger/status` 返回：
> - 开关状态：`enabled`、`files_enabled`、`terminal_enabled`、`recordings_enabled`、`plugins_enabled`、`replays_enabled`（均已与总开关合并 `master && flag`）、`replay_recording_enabled`（反映 `round_replay` 是否开启）、`native_tls`、`root_key_exists`、`caller_is_root`
> - 上限对象 `limits`：`{ whole_file_bytes, chunk_bytes, body_bytes, recording_chunk_bytes, plugin_max_bytes, replay_chunk_bytes, replay_max_frame_bytes, replay_max_frames }`
>
> *English*: Sub-switches only take effect when `danger_zone_enabled: true`. `POST /control/danger/status` (callable by any valid key, bypassed from ACL/gate, not audited) reports effective flags (`master && flag`), `replay_recording_enabled` (reflecting `round_replay`), `native_tls`, `root_key_exists`, `caller_is_root`, and `limits: { whole_file_bytes, chunk_bytes, body_bytes, recording_chunk_bytes, plugin_max_bytes, replay_chunk_bytes, replay_max_frame_bytes, replay_max_frames }`.

### 1.2 三项功能通用错误码表 / Common Error Codes (All Three Features)

| HTTP 状态 | `code` | 适用范围 / Applies To | 含义 / Meaning |
|---|---|---|---|
| `400` | `bad_request` | 全部 / All | 请求体不是合法 JSON 对象、URL 查询串编码非法、`offset`/`length`/`upload_id` 格式非法 |
| `400` | `invalid_argument` | 全部 / All | 业务字段值非法（`file`、`track_id`、`include`/`exclude`、`t_ms`、`limit`、`from_ms`/`to_ms`/`max_frames`、`target` 等） |
| `401` | `unauthorized` / `auth_locked` | 全部 / All | 缺少或无效 API Key，或来源 IP 因连续鉴权失败被临时锁定 |
| `403` | `danger_zone_tls_required` | 全部 / All | 非 SLDataAPI 原生 TLS 连接（写入 `danger-audit.log`） |
| `403` | `danger_zone_root_required` | 全部 / All | 调用方非唯一 `root` API Key（写入 `danger-audit.log`） |
| `404` | `not_found` | 全部 / All | `control_enabled: false` 或未知路径 |
| `404` | `transport_mismatch` | HTTP `POST` / WS `call` | 传输方式与 `control_transport` 不匹配（`data.use` 指示 `ws` 或 `http`） |
| `404` | `danger_zone_disabled` | 全部 / All | `danger_zone_enabled: false` |
| `404` | `danger_recordings_disabled` | Recordings | `danger_recordings_enabled: false` |
| `404` | `danger_plugins_disabled` | Plugins | `danger_plugins_enabled: false` |
| `404` | `danger_replays_disabled` | Replays | `danger_replays_enabled: false` |
| `405` | `method_not_allowed` | `recordings/stream`、`replays/stream` | 流式端点收到非 `GET`/`HEAD` 方法（或经 HTTP `POST` / WS `call` 调用） |
| `413` | `danger_chunk_too_large` | `recordings/read_chunk`、`replays/read_chunk`、`plugins/upload_chunk` | 单块大小超过 `danger_recording_chunk_bytes` 或 `danger_max_chunk_bytes`（`data.limit_bytes`） |
| `413` | `payload_too_large` | 全部 HTTP `POST` | HTTP 请求体超过 `danger_max_body_bytes`（`plugins/upload_chunk`）或 `64 KiB`（其他端点） |
| `416` | `range_not_satisfiable` | `recordings` / `replays` `read_chunk` 与 `stream` | `offset > total_bytes` 或 HTTP `Range`/`t_ms` 非法/超出资源总长（`stream` 带 `Content-Range: bytes */<total>`） |
| `426` | `tls_required` | 全部 / All | `tls_mode: required` 下拒绝明文连接 |
| `500` | `internal_error` | 全部 / All | 服务端 IO 或内部解析异常 |

### 1.3 通用 `read_chunk` 信封与限制 / Shared `read_chunk` Envelope & Limits

`/control/danger/recordings/read_chunk` 与 `/control/danger/replays/read_chunk` 共用同一套分块读取信封、校验规则与单块上限：

- **上限与默认值**：单块最大原始字节数为 `danger_recording_chunk_bytes`（默认 `4194304` = 4 MiB，`≤0` 取默认，钳制 `65536..16777216`；不受 `danger_max_whole_file_bytes` 约束）。省略 `length` 时默认为 `min(danger_recording_chunk_bytes, 1048576)`；`length > cap` 返回 `413 danger_chunk_too_large`（`data: { code, limit_bytes }`）。
- **边界行为**：`offset < 0` 或 `length < 0` → `400 bad_request`；`offset == total_bytes` → `200`（`length: 0`, `next_offset: total_bytes`, `eof: true`, `data_base64: ""`）；`offset > total_bytes` → `416 range_not_satisfiable`（`data: { code, total_bytes }`）。
- **统一响应 `data` 字段**：
  `{ "id", "file", "offset", "length", "next_offset", "total_bytes", "eof", "data_base64", "content_type" }`（录音 `file: "track"` 额外附带 `track_id`；录音 `file: "mix"` 额外附带 `unknown_ids`）。
- **WS `call` 通道限制**：`/ws/control` 单条帧上限为 `256 KiB`，经 WS 分块读取时请将 `length` 控制在 **约 `≤ 180 KiB`**；大文件下载或拖动播放请优先使用 `stream` 端点。

*English*: Both `recordings/read_chunk` and `replays/read_chunk` share the cap `danger_recording_chunk_bytes` (default 4 MiB, clamped 64 KiB..16 MiB; omitted `length` defaults to `min(cap, 1 MiB)`; no whole-file cap) and return `{ id, file, offset, length, next_offset, total_bytes, eof, data_base64, content_type }` (plus `track_id` or `unknown_ids` for recordings). `offset == total_bytes` returns `200` with `length: 0, eof: true`; `offset > total_bytes` returns `416 range_not_satisfiable`. Over `/ws/control`, keep `length <= ~180 KiB` to stay under the 256 KiB WS frame cap.

### 1.4 通用 `stream` 端点 Range 与审计规则 / Shared `stream` Range & Audit Rules

适用于 `GET`/`HEAD /control/danger/recordings/stream` 与 `GET`/`HEAD /control/danger/replays/stream`：

- **忽略 `control_transport`**：即使服务器处于 `control_transport: ws`，两个流式端点仍直接通过原生 TLS HTTP 端口提供字节流；对其发送 HTTP `POST` 或经 `/ws/control` `call` 调用一律返回 `405 method_not_allowed`（HTTP 非 `GET`/`HEAD` 附 `Allow: GET, HEAD`）。
- **凭据仅限请求头**：只接受 `Authorization: Bearer <root_key>` 或 `X-SLDataAPI-Key: <root_key>`，严禁从 URL 查询串读取任何密钥参数。
- **HTTP Range 行为**：
  - 无 `Range` 头（且录音未使用 `t_ms`）→ `200 OK` 全量；
  - 单范围 `bytes=a-b`、`bytes=a-`、`bytes=-n` → `206 Partial Content` + `Content-Range: bytes <start>-<end>/<total>`；
  - 多范围（含逗号）或非 `bytes` 单位 → 按契约忽略并返回 `200 OK` 全量；
  - 语法非法、溢出、`start > end`、`bytes=-0`、`start >= total` 或空文件上的单范围 → `416 Range Not Satisfiable` + `Content-Range: bytes */<total>` + JSON `code: "range_not_satisfiable"`。
- **统一响应头**：`Accept-Ranges: bytes`、`Cache-Control: no-store`、`X-Content-Type-Options: nosniff`、`Content-Type`、`Content-Length`、`Content-Disposition: attachment; filename="..."`、`Connection: close`；`HEAD` 返回相同状态码与头部，不发送响应体；沿用 30 秒写超时。
- **审计规则（`danger-audit.log`）**：所有 403 门控拒绝无论是否带 `Range` 均写入审计；通过门控后，仅当**无 `Range` 请求头**（含录音 `t_ms` 跳转）或**解析后的范围从字节偏移 0 开始**时，为每次 `GET`/`HEAD` 记录一条审计，避免拖动/分片 Range 请求淹没日志。

*English*: Both `GET`/`HEAD` stream endpoints intentionally ignore `control_transport`, accept API keys from headers only, return `405` on `POST` or WS `call`, support single-range `206` (ignoring multi-range/non-bytes as `200`, returning `416 range_not_satisfiable` with `Content-Range: bytes */total` on invalid/unsatisfiable ranges), emit `Accept-Ranges: bytes`, `Cache-Control: no-store`, `X-Content-Type-Options: nosniff`, and `Content-Disposition: attachment`, and write one `danger-audit.log` row only when no `Range` header is sent (or `t_ms` on recordings) or when the range starts at byte `0` (while 403 gate denials are always audited).

### 1.5 WebSocket 事件清单 / WebSocket Events List

| 功能模块 / Feature | WS 事件名 / Event Name | 投递范围与说明 / Delivery & Notes |
|---|---|---|
| Plugins | `server.restart_scheduled` | 经 `plugins/install`（`restart: true`）或 `plugins/restart`（均需精确 `confirm: "RESTART"`）确认后，在调度主线程 `Server.Restart()` 前广播给全部已鉴权 `/ws/control` 会话（不依赖 `subscribe_events`），载荷 `{ "reason": "plugin_install" \| "manual", "in_seconds": 5, "by_key_id": "..." }` |
| Recordings | *无 / None* | 录音定稿**不推送**任何 WS 事件；客户端请轮询 `POST /control/danger/recordings/list` |
| Replays | *无 / None* | 与录音一致，回放定稿**不推送**任何 WS 事件；客户端请轮询 `POST /control/danger/replays/list` |

---

## 2. 语音录音、按玩家分轨与服务端实时混音 / Voice Recordings (`/control/danger/recordings/*`)

### 2.1 存储布局与相关配置 / Storage Layout & Configuration

自 **2.6.4** 起，录音存储布局从 2.6.3 的按频道分轨 WAV 归档升级为**按玩家分轨原始语音 WAV + `speakers.json` v2 + 服务端按需混音**：

- **玩家原始语音轨**：`<base>.player_<track_id>.wav`（48 kHz / 16-bit / 单声道 PCM WAV，44 字节头于定稿时回填）。每位说话人独立一条音轨，仅包含该说话人按到达顺序连续拼接的原始解码采样（无静默填充、无降采样、无增益），跨频道说话共用同一条音轨，频道信息记录在分段中。
  - `track_id` 规则：`PlayerId > 0` 时为 `p<PlayerId>`，否则为 `n<netId>`，严格匹配 `^(p[0-9]{1,9}|n[0-9]{1,10})$`。
- **索引与时间轴 sidecar**：`<base>.speakers.json`（v2，UTF-8 无 BOM），包含音频参数、各音轨摘要与 `sha256`、去重状态快照、说话人分段与墙钟放置锚点 `parts`，以及参与者汇总。
- **文本时间轴**：`<base>.timeline.log`（TSV），`说话开始` 行新增音轨文件名列，`文件采样号` 指向该说话人音轨 WAV 内的采样偏移。
- **定稿归档与散件策略**：后台定稿依次回填各音轨 WAV 头、计算各音轨 `sha256`、写出 `<base>.speakers.json` 与 `<base>.timeline.log`，经 `<base>.zip.sldtmp` 打包后原子改名为 `<base>.zip`（zip 内含全部玩家音轨 WAV、`timeline.log` 与 `speakers.json`）。打包完成后仅删除散件 `timeline.log`，**散件玩家音轨 WAV 与 `speakers.json` 保留在 zip 同目录**以支持随机读取与实时混音；WebDAV 回调仍只上传 `.zip`。
- **保留策略**：`voice_record_max_rounds` 按局基础名分组，一并清理整局的全部文件（`.zip`、`.zip.sldtmp`、`.player_<track_id>.wav`、`.speakers.json`、`.timeline.log` 以及遗留 2.6.3 频道 WAV）。
- **旧版 2.6.3 归档兼容**：目录中历史遗留的 2.6.3 按频道分轨 `.zip` 仍可在 `list` 中列出（`layout: "legacy_channels"`、`mix_available: false`、`tracks: []`），且 `.zip` 可经 `read_chunk` / `stream` 正常下载；对其调用 `timeline` 返回 `404 recording_speakers_missing`，调用 `mix` 返回 `409 recording_mix_unavailable`，调用 `track` 返回 `404 recording_track_not_found`。

| 配置键 (`config.yml`) | 默认值 | 说明 / Description |
|---|---|---|
| `danger_zone_enabled` | `false` | 危险区总开关 / Master danger-zone switch |
| `danger_recordings_enabled` | `false` | 危险区录音子开关 / Recordings sub-switch |
| `danger_recording_chunk_bytes` | `4194304` | `recordings/read_chunk`（及 `replays/read_chunk`）单块最大原始字节数（4 MiB；`≤0` 取默认，钳制 `65536..16777216`）。不受 `danger_max_whole_file_bytes` 整文件上限约束 / Max chunk bytes for `read_chunk` (clamped 64 KiB..16 MiB; no whole-file cap applies) |
| `voice_enabled` / `voice_record_enabled` | `false` / `false` | 需两者同时开启才会产生新录音；只读 API 仍可读取历史已定稿录音 / Both required to record new rounds; read API can still serve existing finalized rounds |
| `voice_record_max_rounds` | `10` | 最多保留局数（`≤0` 不清理），按局基础名整组清理 / Max rounds kept (`<=0` disables cleanup), grouped by round base name |
| `voice_record_dir` | `""` | 录音目录；空 = `%AppData%/SCP Secret Laboratory/SLDataAPI/VoiceRecords` |

*English*: Starting in 2.6.4, recordings transition from 2.6.3 per-channel WAV archives to one speech-only 48 kHz / 16-bit / mono PCM WAV per speaker (`<base>.player_<track_id>.wav`, where `track_id` matches `^(p[0-9]{1,9}|n[0-9]{1,10})$`), alongside `<base>.speakers.json` (v2, UTF-8 no BOM) and `<base>.zip` (built via `<base>.zip.sldtmp` atomic rename, containing all player tracks, `timeline.log`, and `speakers.json`). Loose player tracks and `speakers.json` stay next to the zip for random-access streaming and deterministic on-the-fly server mixing, while loose `timeline.log` is removed after zipping. Legacy 2.6.3 channel-split zips remain listable and downloadable with `layout: "legacy_channels"` and `mix_available: false`.

### 2.2 录音 ID、音轨 ID、目录边界与定稿语义 / ID Rules, Containment & Finalization

- **录音 ID 格式**：必须严格匹配 `^voice_round_[0-9]{1,9}_[0-9]{8}_[0-9]{6}$`，不接受任何其他字符、前后空白、扩展名或路径分隔符；非法值一律返回 `400` `invalid_recording_id`。
- **音轨 ID 格式**：`track_id` 必须严格匹配 `^(p[0-9]{1,9}|n[0-9]{1,10})$`；缺失或格式非法返回 `400` `invalid_argument`，合法但不存在于该局则返回 `404` `recording_track_not_found`。
- **目录限制**：客户端永远不能传入文件路径；服务端仅按固定模板在配置的录音目录内拼接文件名，并做完整规范化路径前缀边界校验，确保绝对无法越出录音目录。
- **定稿状态**：仅当 `<id>.zip` 存在时 `finalized` 为 `true`。正在录制或打包中（含 `.zip.sldtmp`）的回合及目录内仅有散件而无 `.zip` 的回合在 `list` 中以 `finalized: false`、`layout: null`、`sha256: null`、`mix_available: false`、`tracks: []`、`files: { "zip": null, "speakers": null }` 列出；对其调用 `timeline`、`read_chunk` 或 `stream` 一律返回 `409` `recording_not_finalized`。

### 2.3 `<base>.speakers.json` v2 模式与放置规则 / `speakers.json` v2 Schema & Placement Rule

```json
{
  "version": 2,
  "layout": "player_tracks",
  "round_number": 3,
  "started_at": "2026-12-05T09:00:00.0000000Z",
  "timebase": "round_wall_ms",
  "duration_ms": 185420,
  "audio": {
    "sample_rate": 48000,
    "channels": 1,
    "bits_per_sample": 16,
    "format": "wav_pcm_s16le",
    "data_offset": 44
  },
  "tracks": [
    {
      "track_id": "p7",
      "player_id": 7,
      "userid": "76561198000000007-steam",
      "nickname": "Alice",
      "file": "voice_round_3_20261205_170000.player_p7.wav",
      "samples": 595200,
      "duration_ms": 12400,
      "size_bytes": 1190444,
      "sha256": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"
    }
  ],
  "snapshots": {
    "s1": {
      "player_id": 7,
      "userid": "76561198000000007-steam",
      "nickname": "Alice",
      "role_code": "Scientist",
      "role": "科学家",
      "team_code": "FoundationForces",
      "team": "基金会",
      "zone_code": "LightContainment",
      "zone": "轻收容区",
      "room_code": "LczClassDSpawn",
      "room": "LczClassDSpawn",
      "health": 100.0,
      "items": [
        { "item_code": "KeycardScientist", "item": "KeycardScientist", "serial": 101 }
      ]
    }
  },
  "segments": [
    {
      "start_ms": 1000,
      "end_ms": 3500,
      "player_id": 7,
      "nickname": "Alice",
      "userid": "76561198000000007-steam",
      "track_id": "p7",
      "channel_code": "Proximity",
      "snapshot_id": "s1",
      "sample_offset": 0,
      "sample_count": 120000,
      "byte_offset": 44,
      "byte_length": 240000,
      "parts": [
        { "start_ms": 1000, "sample_offset": 0, "sample_count": 120000 }
      ]
    }
  ],
  "participants": [
    {
      "player_id": 7,
      "userid": "76561198000000007-steam",
      "nickname": "Alice",
      "track_id": "p7",
      "segments": 4,
      "speaking_ms": 12400
    }
  ]
}
```

- **时间基准与 `started_at`**：`timebase: "round_wall_ms"`（回合内单调墙钟毫秒），`started_at` 为 ISO-8601 UTC 字符串（`Z` 结尾）。
- **分段规则（`segments`）**：同一说话人静默间隔超过 `800 ms`、频道切换或状态快照变化（每 `1000 ms` 最多在主线程惰性重评一次，等价快照复用 `s1` / `s2`…）时开启新段；允许不同说话人重叠；按 `start_ms` 升序、再按 `player_id` 升序排列。
- **段内文件偏移与音频推导时长**：段内样本在所属玩家音轨 WAV 文件内严格连续：`byte_offset = 44 + sample_offset * 2`，`byte_length = sample_count * 2`。单 part 段的 `end_ms = start_ms + round(sample_count * 1000 / 48000)`（由音频采样数推导，不受包到达网络抖动影响）；多 part 段覆盖全部 part 的音频终点。
- **墙钟对齐放置锚点（`parts`）**：
  - 首 part 位于段起点；
  - 当该说话人的回放游标落后回合墙钟 **超过 `100 ms`**（短暂停顿或丢包）或超前墙钟 **超过 `1000 ms`**（网络突发积压）时，重新锚定至当前回合墙钟并开启新 part；常规网络抖动维持在同一 part 内平滑拼接；
  - 各 part 在音轨文件内严格连续且完全覆盖该段（`sum(part.sample_count) == segment.sample_count`）；
  - **混音放置规则**：第 `k` 个 part 的样本 `sample_offset + i` 放置在回合全局采样 `round(part.start_ms * 48) + i`。
- **SCP:SL 15.0 运行时说明**：当说话者为 `DrivableChaosCar` 时，`snapshots[*]` 的 `zone_code`/`room_code` 自动取自载具真实所在房间与区域；在 **仅 15.0 构建可用** 的广播台有效频道推导下，人类、伪装 SCP-953 及在广播台播放拟声录音的 SCP-939 均归入 `channel_code: "Intercom"`（14.x 保持原行为）。

### 2.4 服务端实时确定性混音与字节/时间映射 / Deterministic On-the-Fly Mix & Byte/Time Mapping

- **确定性 WAV 输出**：48 kHz / 16-bit / 单声道 PCM WAV，覆盖整个回合墙钟时长：
  - `total_samples = round(duration_ms * 48)`
  - `total_bytes = 44 + total_samples * 2`
  - 给定 `(recording, selected tracks)`，每个字节均严格确定；任意拆分的子窗口或奇数偏移 Range 拼接结果与整轨完全一致。
- **字节 ↔ 时间映射**（对于任意 `b >= 44`）：
  - 回合采样号 `sample = (b - 44) / 2`
  - 回合时间毫秒 `t_ms = (b - 44) / 96`（`48000 * 2 / 1000 = 96` 字节/毫秒）
  - 反向定位字节偏移 `b = 44 + round(t_ms * 48) * 2`
- **独奏 / 静音筛选（`include` / `exclude`）**：
  - 先应用 `include`（`track_id` 或正整数 `player_id` 列表；为空或省略表示选中全部音轨），再应用 `exclude`（同格式）；
  - 未知 ID 会被忽略，并在 `read_chunk`（`file: "mix"`）和带过滤参数的 `timeline` 响应中经 `unknown_ids` 返回；`stream` 端点静默忽略未知 ID；
  - 筛选结果为空集时返回等长合法静音 WAV。
- **无状态混音与有界内存**：仅针对请求的采样窗口，从命中的玩家音轨文件按 `FileShare.Read` `seek` 读取所需区间，在 `int32` 中逐样本叠加，再经无状态逐样本软削波（`|x| <= 24576` 严格线性，其上采用平滑 tanh 膝盖渐近趋近 `±32767`，永不整数回绕且与窗口边界无关）。`read_chunk` 与 `stream` 均按 64 KiB 子窗口流式混音，绝不在内存或磁盘物化整局混音；解析后的 `speakers.json` 索引按录音 ID 与 `(length, mtime)` 在内存中缓存。

*English*: On-the-fly mixing generates a deterministic 48 kHz / 16-bit / mono WAV of exact size `44 + round(duration_ms * 48) * 2` bytes. For byte `b >= 44`, round sample is `(b - 44) / 2` and `t_ms = (b - 44) / 96`. Selection applies `include` (empty/absent = all tracks) then `exclude` (accepting `track_id` or `player_id`; empty selection produces a valid silent WAV; unknown IDs are reported in `unknown_ids` on `read_chunk`/`timeline` and silently ignored on `stream`). Samples overlapping the requested window are summed in `int32` and passed through a stateless per-sample soft clipper (linear up to `|x| <= 24576`, smooth tanh knee bounded within `[-32767, 32767]`), streaming in 64 KiB blocks without materializing the full mix in memory or on disk.

### 2.5 `POST /control/danger/recordings/list`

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
      "started_at": "2026-12-05T09:00:00.0000000Z",
      "finalized": true,
      "layout": "player_tracks",
      "duration_ms": 185420,
      "size_bytes": 6004626,
      "sha256": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
      "mix_available": true,
      "speakers_available": true,
      "participants": [
        {
          "player_id": 7,
          "userid": "76561198000000007-steam",
          "nickname": "Alice",
          "track_id": "p7",
          "segments": 4,
          "speaking_ms": 12400
        }
      ],
      "tracks": [
        {
          "track_id": "p7",
          "player_id": 7,
          "nickname": "Alice",
          "samples": 595200,
          "duration_ms": 12400,
          "size_bytes": 1190444,
          "sha256": "fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210"
        }
      ],
      "files": {
        "zip": { "file": "voice_round_3_20261205_170000.zip", "size_bytes": 4812340 },
        "speakers": { "file": "voice_round_3_20261205_170000.speakers.json", "size_bytes": 1842 }
      }
    }
  ]
}
```

- `layout`：已定稿玩家分轨为 `"player_tracks"`，旧版 2.6.3 频道归档为 `"legacy_channels"`，进行中回合为 `null`。
- `size_bytes`：已定稿为 `.zip` + 同目录全部散件玩家音轨 WAV + `.speakers.json` 字节数之和；未定稿为该局当前散件字节数之和。
- `sha256`：已定稿 `.zip` 的小写十六进制 SHA-256（按 `(path, length, mtime)` 缓存）；未定稿为 `null`。
- `mix_available`：`finalized && layout == "player_tracks" && speakers_available`（且 `speakers.json` v2 合法可解析）。
- `files`：固定对象 `{ "zip": { "file", "size_bytes" } | null, "speakers": { "file", "size_bytes" } | null }`。

### 2.6 `POST /control/danger/recordings/timeline`

支持 HTTP POST 与 `/ws/control` `call` 信封。

**请求体 / Request body**

```json
{
  "id": "voice_round_3_20261205_170000",
  "include": ["p7"],
  "exclude": []
}
```

- `include` / `exclude`：可选字符串或整数数组；均省略时原样返回 `<id>.speakers.json` 对象；提供任一参数时按选中音轨过滤返回的 `segments` 并附加 `unknown_ids: [...]`。

**错误码**：
- `400` `invalid_recording_id` / `invalid_argument`：ID 或 `include`/`exclude` 非法
- `404` `recording_not_found`：未知回合
- `409` `recording_not_finalized`：回合进行中或仍在打包
- `404` `recording_speakers_missing`：回合已定稿但缺少 `<id>.speakers.json`（含旧版 2.6.3 归档）

### 2.7 `POST /control/danger/recordings/read_chunk`

支持 HTTP POST 与 `/ws/control` `call` 信封。通用信封与上限见第 1.3 节。

**请求体 / Request body**

```json
{
  "id": "voice_round_3_20261205_170000",
  "file": "mix",
  "include": ["p7", 12],
  "exclude": ["p999"],
  "offset": 0,
  "length": 65536
}
```

- `file`：`"mix"` | `"track"` | `"zip"` | `"speakers"`（其他值返回 `400 invalid_argument`）。
- `track_id`：`file == "track"` 时必填，必须匹配 `^(p[0-9]{1,9}|n[0-9]{1,10})$`。
- `include` / `exclude`：可选字符串或整数数组（用于 `file == "mix"`）。
- `offset` / `length`：见第 1.3 节。

**响应 `data` / Response `data`**

```json
{
  "id": "voice_round_3_20261205_170000",
  "file": "mix",
  "offset": 0,
  "length": 65536,
  "next_offset": 65536,
  "total_bytes": 17800364,
  "eof": false,
  "data_base64": "UklGR...",
  "content_type": "audio/wav",
  "unknown_ids": ["p999"]
}
```

- `content_type` 映射：`mix` / `track` → `"audio/wav"`，`zip` → `"application/zip"`，`speakers` → `"application/json"`。
- `file == "mix"` 时 `total_bytes` 为确定性 WAV 字节总数且附带 `unknown_ids`；`file == "track"` 时附带 `track_id`。

### 2.8 `GET` / `HEAD /control/danger/recordings/stream`

查询串格式：`?id=<id>&file=mix|track|zip[&track_id=<track_id>][&include=p1,p2][&exclude=7][&t_ms=<ms>]`

通用门控、Range 与审计规则见第 1.4 节。

- **查询参数**：
  - `file`：仅允许 `mix` / `track` / `zip`（其他值如 `speakers` 返回 `400 invalid_argument`）。
  - `track_id`：`file=track` 时必填，匹配 `^(p[0-9]{1,9}|n[0-9]{1,10})$`。
  - `include` / `exclude`：逗号分隔的 `track_id` 或 `player_id`（如 `include=p1,p2&exclude=7`），仅用于 `file=mix`；未知 ID 静默忽略。
  - `t_ms`：可选非负毫秒数，**仅在未携带 `Range` 请求头时生效**（且仅支持 `mix` / `track`，用于 `zip` 返回 `400 invalid_argument`）。响应 `206 Partial Content`，从字节偏移 `44 + round(t_ms * 48) * 2` 开始直至末尾（并输出 `Content-Range: bytes <start>-<total-1>/<total>`）；起点 `>= total` 返回 `416 range_not_satisfiable`。当请求已携带 `Range` 头时忽略 `t_ms` 并完全遵循 `Range`。
- **响应头映射**：
  - `Content-Type`：`mix` / `track` → `audio/wav`，`zip` → `application/zip`。
  - `Content-Disposition`：`mix` → `attachment; filename="<id>.mix.wav"`，`track` → `attachment; filename="<id>.player_<track_id>.wav"`，`zip` → `attachment; filename="<id>.zip"`。
  - `mix` 按 64 KiB 窗口实时混音写出，`track`/`zip` 按 64 KiB 块从 `FileStream(FileShare.Read)` 写出。

**示例 / Examples**

```bash
# 1. 下载全员混音 WAV（原生 TLS，仅请求头传 root Key）
curl -k --header "Authorization: Bearer <root_key>" \
  "https://<host>:8081/control/danger/recordings/stream?id=voice_round_3_20261205_170000&file=mix" \
  -o round3.mix.wav

# 2. 独奏玩家 p7 与 p12，排除玩家 12，从 15 秒处开始流式读取（返回 206，起点字节 44 + 15000*48*2 = 1440044）
curl -k -i --header "X-SLDataAPI-Key: <root_key>" \
  "https://<host>:8081/control/danger/recordings/stream?id=voice_round_3_20261205_170000&file=mix&include=p7,p12&exclude=12&t_ms=15000"

# 3. 按字节范围读取单人原始音轨
curl -k -i --header "X-SLDataAPI-Key: <root_key>" \
  --header "Range: bytes=0-65535" \
  "https://<host>:8081/control/danger/recordings/stream?id=voice_round_3_20261205_170000&file=track&track_id=p7"
```

### 2.9 录音专属错误码 / Recording-Specific Error Codes

（通用门控与公共错误码见第 1.2 节。）

| HTTP 状态 | `code` | 含义 / Meaning |
|---|---|---|
| `400` | `invalid_recording_id` | 录音 ID 不匹配 `^voice_round_[0-9]{1,9}_[0-9]{8}_[0-9]{6}$` |
| `404` | `recording_not_found` | 未知录音回合（无 zip、非当前回合、无散件） |
| `404` | `recording_speakers_missing` | 回合已定稿但缺少 `<id>.speakers.json`（`timeline`，含旧版 2.6.3 归档） |
| `404` | `recording_file_missing` | 回合已定稿但请求的 `zip` 或 `speakers` 文件不存在（`read_chunk` / `stream`） |
| `404` | `recording_track_not_found` | 回合已定稿但请求的玩家音轨 `track_id` 不存在（含旧版 2.6.3 归档） |
| `409` | `recording_not_finalized` | 回合正在进行或尚未定稿出 `.zip` |
| `409` | `recording_mix_unavailable` | 回合已定稿但不可混音（旧版 `legacy_channels` 布局或 `speakers.json` v2 缺失/无效） |

### 2.10 隐私与安全说明 / Privacy & Security Notes

- 语音录音包含玩家真实语音、昵称、Steam/Northwood ID 与局内状态快照，属于敏感个人与取证数据。
- 开启录音时，插件会在每局开局向在线玩家展示 3 秒录音告知提示；服主亦应在服务器规则中明确公示录音与保留周期（`voice_record_max_rounds`）。
- 所有非 `root` 文件/日志端点（`/control/files/*`、`/control/logs`）均由 `AuditFileGuard` 强制屏蔽录音目录（`VoiceRecords`）、回放目录（`Replays`）与 `voice_round_*` / `replay_round_*` 文件；录音 API 严格要求 `danger_zone_enabled` + `danger_recordings_enabled` + SLDataAPI 原生 TLS + 唯一 `root` Key。
- `sldataapi factory-reset` 将录音目录（含散件音轨、`speakers.json` 与 `.zip`）视作用户数据原样保留，如需彻底清除历史录音须由服主在服务器本机或经 `root` 显式清理。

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

**响应 `data` / Response `data`**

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

### 3.9 插件专属错误码 / Plugin-Specific Error Codes

（通用门控与公共错误码见第 1.2 节。）

| HTTP 状态 | `code` | 含义 / Meaning |
|---|---|---|
| `400` | `restart_confirmation_required` | 请求重启时 `confirm` 不等于精确大写 `"RESTART"`（`install` 不会写入任何文件） |
| `403` | `plugin_self_overwrite_forbidden` | 程序集名等于 `SLDataAPI`、目标文件名等于 `SLDataAPI.dll` 或指向插件自身路径（`data.inspect`） |
| `404` | `plugin_not_staged` | 找不到对应的已完成暂存 `.dll`（`upload_id` 未完成或不存在） |
| `409` | `danger_upload_offset_mismatch` | `upload_chunk` 偏移不等于当前 `.sldpart` 长度（`data.expected_offset`） |
| `409` | `exiled_not_installed` | 目标为 `exiled` 但服务器未加载 EXILED（`data.inspect`） |
| `409` | `plugin_sha256_mismatch` | 暂存 DLL 的 `sha256` 与 `expected_sha256` 不一致（`data.expected` / `data.actual`） |
| `409` | `conflict` | 目标 DLL 已存在且 `overwrite != true`（`data.inspect`） |
| `413` | `plugin_too_large` | `offset + decoded.Length` 超过 `danger_plugin_max_bytes`（`data.limit_bytes`，保留 part 供 `upload_abort`） |
| `422` | `danger_upload_checksum_mismatch` | `upload_chunk` 最终块整文件 `sha256` 校验失败（part 已丢弃） |
| `422` | `plugin_invalid_assembly` | `AssemblyName.GetAssemblyName` 失败，非合法 .NET 程序集 |
| `422` | `plugin_framework_unknown` | 无法自动识别框架且未显式传入 `target`（`data.inspect`） |
| `422` | `plugin_invalid_name` | 程序集名称不满足 `[A-Za-z0-9._-]` 安全规则（`data.inspect`） |
| `503` | `plugin_target_unavailable` | 目标插件目录（如 LabAPI 插件目录）不可用（`data.inspect`） |

---

## 4. 危险区回合移动回放 / Danger-Zone Round Movement Replays (`/control/danger/replays/*`)

> 录制与读取解耦：录制仅受 `round_replay` 控制（独立于语音录音）；通过 API 读取回放须同时满足 `root` Key + SLDataAPI 原生 TLS + `danger_zone_enabled: true` + `danger_replays_enabled: true`。
>
> *English*: Recording and reading are decoupled. Recording is controlled solely by `round_replay` (independent of voice recording); reading replays requires `root` + SLDataAPI native TLS + `danger_zone_enabled: true` + `danger_replays_enabled: true`.

### 4.1 配置、文件布局与定稿语义 / Configuration, File Layout & Finalization

| 配置键 (`config.yml`) | 默认值 | 说明 / Description |
|---|---|---|
| `round_replay` | `true` | 是否录制每局玩家移动回放（独立于语音录音）/ Record per-round movement replays (independent of voice recording) |
| `replay_max_rounds` | `5` | 最多保留的已定稿回放局数（`≤0` 取默认 `5`，钳制 `1..50`）；新一局定稿后按局基础名整组清理最旧局（不触碰正在录制的当前局）/ Max finalized replays retained (`<=0` -> 5, clamped `1..50`), grouped by round base name |
| `replay_max_frame_bytes` | `33554432` | 单局未压缩 `frames.jsonl` 最大字节数（32 MiB；`≤0` 取默认，钳制 `1 MiB..512 MiB` = `1048576..536870912`）；达到上限停止写帧，在 `map.json` 置 `truncated: true` 并记一次 Warn / Max uncompressed `frames.jsonl` bytes per round (clamped 1 MiB..512 MiB) |
| `danger_zone_enabled` | `false` | 危险区总开关（仅影响 API 读取）/ Master danger-zone switch (API read only) |
| `danger_replays_enabled` | `false` | 危险区回放只读/流式子开关（关闭返回 `404 danger_replays_disabled`）/ Replays API sub-switch |
| `danger_recording_chunk_bytes` | `4194304` | 与录音共用的 `replays/read_chunk` 单块原始字节上限（4 MiB，钳制 `65536..16777216`）/ Shared single-chunk cap for `replays/read_chunk` |

- **存储目录**：`%AppData%/SCP Secret Laboratory/SLDataAPI/Replays`（与默认 `VoiceRecords` 同级），启动日志摘要打印生效路径，并在 `AuditFileGuard` 中注册为受保护目录（非 `root` 端点一律 `403 forbidden` 且从列表隐藏），`sldataapi factory-reset` 视作用户数据原样保留。
- **文件命名与原子定稿**：
  - 回合基础名（回放 ID）：`replay_round_<round_number>_<yyyyMMdd_HHmmss>`（本地时间，严格匹配 `^replay_round_[0-9]{1,9}_[0-9]{8}_[0-9]{6}$`，非法返回 `400 invalid_replay_id`；服务端仅由合法 ID 在 `Replays` 目录内拼接路径并做目录前缀 containment 校验）。
  - 回合进行中：后台写盘线程流式写入 `<base>.frames.jsonl.sldtmp`（UTF-8 无 BOM，行尾 `\n`）。
  - 回合结束 / 回合重启 / 插件停用：后台线程（停用时同步等待，常规回合结束永不阻塞主线程 IO）构建 `map.json`，流式将 `map.json` 与 `frames.jsonl` 打包写入 `<base>.sldreplay.zip.sldtmp`，原子改名为 `<base>.sldreplay.zip`，随后删除散件 `<base>.frames.jsonl.sldtmp` 并执行保留清理。
  - **定稿判定**：仅当 `<id>.sldreplay.zip` 存在时 `finalized` 为 `true`；进行中或仅有临时文件的回合在 `list` 中以 `finalized: false` 列出，调用 `frames` / `map` / `read_chunk` / `stream` 一律返回 `409 replay_not_finalized`。

*English*: Replays live in `%AppData%/SCP Secret Laboratory/SLDataAPI/Replays` (next to `VoiceRecords`), protected from non-root paths via `AuditFileGuard` and kept untouched by `factory-reset`. During a round, frames stream to `<base>.frames.jsonl.sldtmp` (UTF-8 no BOM, `\n`). On round end, restart, or disable, finalization runs off the main thread: `map.json` and `frames.jsonl` are zipped into `<base>.sldreplay.zip.sldtmp`, atomically renamed to `<base>.sldreplay.zip`, loose temp files are removed, and retention deletes the oldest groups beyond `replay_max_rounds`. Replay IDs must strictly match `^replay_round_[0-9]{1,9}_[0-9]{8}_[0-9]{6}$`; only presence of `<id>.sldreplay.zip` marks `finalized: true` (in-progress rounds return `409 replay_not_finalized`).

### 4.2 坐标系与房间网格说明 / Coordinate Space & Room Grid

- **`coord_space: "unity_world_xz"`，`units: "meters"`**：帧中的 `x` 与 `z` 为 Unity 世界水平坐标（单位：米），四舍五入至 `0.01 m`（消除 `-0.0`）。
- **`yaw`**：玩家水平观察朝向角度，规整到 `0..359` 整数度（四舍五入至 `1°`，`360°` 折返为 `0°`）。
- **`gx` / `gz`**：回合开始在主线程由 `MapLayoutService.ExportRooms()` 建立房间查找表 `(zone, room_name) -> (gx, gz)`：
  - 若同区域存在多个同名走廊/房间，按玩家 `(x, z)` 选择欧氏距离最近的房间；`Unnamed` 房间使用其游戏对象名匹配；
  - 玩家不在任何房间内，或位于无网格的**地表（`Surface`）**时，`gx` 与 `gz` 均为 `null`。
- **`zone_code` / `room_code` / `role_code` / `team_code`**：复用与 `speakers.json` 相同的稳定枚举代码（不随 `language` 变化）；缺失或房间/区域为 `None` 时回退 `"unknown"`。

*English*: Frame coordinates use Unity world horizontal XZ in meters (`coord_space: "unity_world_xz"`, `units: "meters"`), rounded to `0.01 m`; `yaw` is horizontal look rotation in integer degrees `0..359`. `gx`/`gz` are room grid coordinates from the round-start room lookup built via `MapLayoutService.ExportRooms()` (nearest room by `(x, z)` when multiple hallways share a name); players outside any room or on `Surface` without grid coordinates have `gx: null, gz: null`. `zone_code` / `room_code` / `role_code` / `team_code` use the same stable enum codes as `speakers.json` with `"unknown"` fallback.

### 4.3 `map.json` 结构 / `map.json` Schema

压缩包内固定条目名：`map.json`（UTF-8 无 BOM）。

```json
{
  "version": 1,
  "coord_space": "unity_world_xz",
  "units": "meters",
  "tick_ms": 200,
  "keyframe_ms": 5000,
  "round_number": 3,
  "started_at": "2026-12-05T09:00:00.0000000Z",
  "duration_ms": 185400,
  "seed": 123456789,
  "frame_count": 4210,
  "player_count": 12,
  "dropped_ticks": 0,
  "truncated": false,
  "players": [
    { "player_id": 7, "userid": "76561198000000007-steam", "nickname": "Alice" }
  ],
  "layout": {
    "seed": 123456789,
    "ready": true,
    "count": 48,
    "bounds": { "min_x": -120.0, "max_x": 120.0, "min_z": -120.0, "max_z": 120.0 },
    "rooms": [ ]
  },
  "rooms": [
    { "name": "LczClassDSpawn", "zone": "LightContainment", "shape": "Endroom", "gx": 2, "gz": -3, "rot_y": 90.0, "x": 10.0, "z": -20.0, "y": 0.0 }
  ]
}
```

- `layout`：回合开始由 `MapLayoutService.GetLayout()` 捕获的 2D 布局对象（若不可用为 `null`）。在 SCP:SL 15.0 下，非网格地表房间（`SzExterior` / `SzGateA` / `SzGateB` / `SzCassie` / `SzGarage`）直接采用 `WorldspaceBounds` 真实边界矩形；**仅 15.0 构建可用** `has_grid`、`not_aligned_with_grid` 与多楼层房间 `sublevels`。
- `rooms`：回合开始由 `MapLayoutService.ExportRooms()` 捕获的房间明细数组（14.x 固定为 9 字段；**仅 15.0 构建可用** 额外附带 `has_grid`、`not_aligned_with_grid` 及多层房间的 `sublevels`）。
- `generators`（**仅 15.0 构建可用**，14.x 省略）：回合开始捕获的发电机明细数组（区分 `Scp079Generator` 与地表 `EmergencyGenerator`，含 `type`/`is_emergency`/`room`/`zone`/`x`/`y`/`z` 与应急发电机 `emergency` 字段）。
- `dropped_ticks`：后台写盘队列（有界 256 tick）满载时丢弃的采样 tick 数（附限频警告日志）。
- `truncated`：当 `frames.jsonl` 未压缩字节数达到 `replay_max_frame_bytes` 停止写帧时为 `true`。

### 4.4 `frames.jsonl` 帧格式与关键帧 / 增量规则 / Frame Schema & Keyframe/Delta Rules

压缩包内固定条目名：`frames.jsonl`（UTF-8 无 BOM，每行一个紧凑 JSON 对象，`\n` 分隔）。

- **主线程采样**：回合进行中每 `200 ms` 通过 MEC 协程在主线程读取轻量玩家快照并投递至有界后台队列，全部 JSON 序列化、查找表与写盘均在后台线程完成。跳过主机（`IsHost`）及未就绪/未认证玩家；若假人/NPC 作为普通玩家暴露在 `Player.List`，附带 `"npc": true`（普通玩家省略 `npc` 字段）。
- **周期关键帧**：首 tick（`t_ms = 0`）及此后每 `5000 ms`，为全部在线玩家输出带 `"kf": true` 的完整帧，附加 `role_code`、`team_code`、`userid`、`nickname`、`alive`。
- **增量帧（关键帧之间）**：相对该玩家**上次已输出帧**仅在满足以下任一条件时输出：
  - 水平位移 `>= 0.05 m`（`sqrt(dx^2 + dz^2) >= 0.05`）；
  - 水平朝向变化 `>= 5°`（跨 `0°/360°` 最短角）；
  - `room_code`、`zone_code`、`gx` 或 `gz` 变化。
- **单人强制关键帧与离场事件**：
  - 玩家新加入 / 重连，或 `role_code` / `team_code` / `alive` / `userid` / `nickname` / `npc`（以及 15.0 运行时的 `vehicle` / `disguise_role`）发生变化时，立即**仅对该玩家**输出 `"kf": true`（不重置全局 5000 ms 周期）；
  - 已跟踪玩家离场时输出 `{"t_ms":...,"player_id":...,"event":"leave"}` 并移出活跃表。
- **SCP:SL 15.0 实体扩展字段（15.0 运行时可用，普通玩家与 14.x 省略）**：
  - `vehicle: true`：当玩家角色为 `DrivableChaosCar` 时输出，且该帧 `x`/`z`/`yaw`/`room_code`/`zone_code` 均采用载具真实世界姿态；
  - `disguise_role: "<RoleTypeId>"`：当玩家角色为 `Scp953` 且处于伪装状态时于关键帧输出当前伪装目标角色名，伪装切换或显形时立即触发单人关键帧。
- **确定性**：同 tick 内输出严格按 `player_id` 升序排列。

```json
{"t_ms":0,"player_id":7,"zone_code":"LightContainment","room_code":"LczClassDSpawn","gx":2,"gz":-3,"x":10.13,"z":-20.0,"yaw":90,"kf":true,"role_code":"ClassD","team_code":"ClassD","userid":"76561198000000007-steam","nickname":"Alice","alive":true}
{"t_ms":200,"player_id":7,"zone_code":"LightContainment","room_code":"LczClassDSpawn","gx":2,"gz":-3,"x":11.45,"z":-20.0,"yaw":90}
{"t_ms":400,"player_id":12,"zone_code":"Surface","room_code":"Outside","gx":null,"gz":null,"x":5.2,"z":12.8,"yaw":180,"npc":true,"kf":true,"role_code":"Tutorial","team_code":"OtherAlive","userid":"","nickname":"Dummy","alive":true}
{"t_ms":4200,"player_id":7,"event":"leave"}
```

### 4.5 `POST /control/danger/replays/list`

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
  "count": 2,
  "items": [
    {
      "id": "replay_round_4_20261205_180000",
      "round_number": 4,
      "started_at": "2026-12-05T10:00:00.0000000Z",
      "finalized": false,
      "size_bytes": 16384
    },
    {
      "id": "replay_round_3_20261205_170000",
      "round_number": 3,
      "started_at": "2026-12-05T09:00:00.0000000Z",
      "finalized": true,
      "duration_ms": 185400,
      "size_bytes": 128450,
      "sha256": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
      "frame_count": 4210,
      "player_count": 12,
      "truncated": false
    }
  ]
}
```

- **进行中回合（`finalized: false`）**：仅包含 `id`、`round_number`、`started_at`、`finalized`、`size_bytes` 五个字段（`size_bytes` 为当前散件临时文件字节总和）。
- **已定稿回合（`finalized: true`）**：`size_bytes` 与 `sha256` 对应 `<id>.sldreplay.zip`，`sha256` 与 `map.json` 摘要均按 `(path, length, mtime)` 缓存。

### 4.6 `POST /control/danger/replays/frames`

支持 HTTP POST 与 `/ws/control` `call` 信封。流式读取 zip 内的 `frames.jsonl`（绝不整文件载入内存）。

**请求体 / Request body**

```json
{
  "id": "replay_round_3_20261205_170000",
  "from_ms": 15000,
  "to_ms": 30000,
  "max_frames": 5000
}
```

- `id`：必填，合法回放 ID。
- `from_ms`：可选非负整数（默认 `0`）。
- `to_ms`：可选非负整数（默认 `null` 表示直到结尾；若提供则必须 `to_ms >= from_ms`，否则 `400 invalid_argument`）。
- `max_frames`：可选正整数，默认 `5000`，上限 `20000`（超过 `20000` 钳制为 `20000`；`<= 0` 或非整数返回 `400 invalid_argument`）。

**自包含种子关键帧与定位开销 / Self-Contained Seed Keyframes & Seek Cost**

- 当 `from_ms > 0` 时，服务端从 `frames.jsonl` 起始处线性流式扫描（**定位开销为 `O(N)` 扫描前缀行**，仅在内存中保留每位活跃玩家最新一条关键帧），跳过在 `from_ms` 之前已 `leave` 的玩家，并在窗口帧之前先按 `player_id` 升序输出每位活跃玩家截至 `from_ms` 的最新关键帧，附加 `"seed": true`。若某玩家在 `t_ms == from_ms` 恰好有一条关键帧，则直接使用该帧作为其 `seed: true` 帧而不重复输出。
- 当窗口内帧数超出 `max_frames` 时，`truncated_window` 置为 `true`，`next_from_ms` 为下一条未输出帧的 `t_ms`（供客户端分页续读）；读至窗口或文件末尾时 `truncated_window: false`、`next_from_ms: null`。

**响应 `data` / Response `data`**

```json
{
  "id": "replay_round_3_20261205_170000",
  "header": {
    "version": 1,
    "coord_space": "unity_world_xz",
    "units": "meters",
    "tick_ms": 200,
    "keyframe_ms": 5000
  },
  "from_ms": 15000,
  "to_ms": 30000,
  "frames": [
    {
      "t_ms": 15000,
      "player_id": 7,
      "zone_code": "LightContainment",
      "room_code": "LczClassDSpawn",
      "gx": 2,
      "gz": -3,
      "x": 14.5,
      "z": -18.2,
      "yaw": 95,
      "kf": true,
      "role_code": "ClassD",
      "team_code": "ClassD",
      "userid": "76561198000000007-steam",
      "nickname": "Alice",
      "alive": true,
      "seed": true
    },
    {
      "t_ms": 15200,
      "player_id": 7,
      "zone_code": "LightContainment",
      "room_code": "LczClassDSpawn",
      "gx": 2,
      "gz": -3,
      "x": 15.1,
      "z": -18.2,
      "yaw": 95
    }
  ],
  "next_from_ms": null,
  "truncated_window": false
}
```

### 4.7 `POST /control/danger/replays/map`

支持 HTTP POST 与 `/ws/control` `call` 信封。

- **请求体**：`{ "id": "replay_round_3_20261205_170000" }`
- **响应 `data`**：原样返回压缩包内 `map.json` JSON 对象（结构见 4.3 节）。

### 4.8 `POST /control/danger/replays/read_chunk`

支持 HTTP POST 与 `/ws/control` `call` 信封。通用信封与上限见第 1.3 节。

**请求体 / Request body**

```json
{
  "id": "replay_round_3_20261205_170000",
  "file": "frames",
  "offset": 0,
  "length": 65536
}
```

- `file`：`"zip"` | `"map"` | `"frames"`（其他值返回 `400 invalid_argument`）。
- `content_type` 映射：`zip` → `"application/zip"`，`map` → `"application/json"`，`frames` → `"application/x-ndjson"`。
- **实现说明（性能开销）**：`zip` 直接使用 `FileStream.Seek` 随机定位；`map` 与 `frames` 读取的是 zip 内**未压缩条目**（`total_bytes` = 未压缩条目字节长度），通过流式解压并丢弃前 `offset` 字节实现定位（开销 `O(offset)`，适合顺序分块拉取；随机拖动查询请优先使用 `POST /control/danger/replays/frames`）。

### 4.9 `GET` / `HEAD /control/danger/replays/stream`

查询串格式：`?id=<id>&file=zip|map|frames`

通用门控、Range 与审计规则见第 1.4 节。

- **`file` 映射**：
  - `zip`：`Content-Type: application/zip`，`Content-Disposition: attachment; filename="<id>.sldreplay.zip"`（直接文件 `Seek` 支持任意单范围 `Range`）；
  - `map`：`Content-Type: application/json`，`Content-Disposition: attachment; filename="<id>.map.json"`（支持 `200` 全量或经条目流式跳过实现单范围 `206`）；
  - `frames`：`Content-Type: application/x-ndjson`，`Content-Disposition: attachment; filename="<id>.frames.jsonl"`（支持 `200` 全量或经条目流式跳过实现单范围 `206`）。

**示例 / Examples**

```bash
# 1. 列出回放（原生 TLS + root Key）
curl -k -X POST --header "Authorization: Bearer <root_key>" \
  -H "Content-Type: application/json" -d '{"limit":20}' \
  "https://<host>:8081/control/danger/replays/list"

# 2. 按时间窗查询帧（含 seed:true 关键帧）
curl -k -X POST --header "X-SLDataAPI-Key: <root_key>" \
  -H "Content-Type: application/json" \
  -d '{"id":"replay_round_3_20261205_170000","from_ms":15000,"to_ms":30000,"max_frames":5000}' \
  "https://<host>:8081/control/danger/replays/frames"

# 3. 流式下载整局回放 zip（支持 Range 断点续传）
curl -k --header "Authorization: Bearer <root_key>" \
  "https://<host>:8081/control/danger/replays/stream?id=replay_round_3_20261205_170000&file=zip" \
  -o round3.sldreplay.zip

# 4. 流式下载解压后的 frames.jsonl（前 64 KiB）
curl -k -i --header "X-SLDataAPI-Key: <root_key>" \
  --header "Range: bytes=0-65535" \
  "https://<host>:8081/control/danger/replays/stream?id=replay_round_3_20261205_170000&file=frames"
```

### 4.10 回放专属错误码、WS 事件与隐私说明 / Replay Error Codes, WS Events & Privacy Notes

（通用门控与公共错误码见第 1.2 节。）

| HTTP 状态 | `code` | 含义 / Meaning |
|---|---|---|
| `400` | `invalid_replay_id` | 回放 ID 不匹配 `^replay_round_[0-9]{1,9}_[0-9]{8}_[0-9]{6}$` |
| `404` | `replay_not_found` | 未知回放回合（无 `.sldreplay.zip`、非当前回合、无临时文件） |
| `404` | `replay_file_missing` | 回放已定稿但目标 zip 或 zip 内 `map.json` / `frames.jsonl` 条目缺失 |
| `409` | `replay_not_finalized` | 回合正在进行或仍在后台打包，尚未产出 `.sldreplay.zip` |

- **WS 事件**：与语音录音一致，回放定稿**不发射**任何 WebSocket 事件。
- **隐私与文件保护**：回放记录全部玩家整局的精确移动轨迹、视角朝向、房间位置、角色、昵称与 Steam/Northwood ID，属于敏感行为数据。`AuditFileGuard` 对全部非 `root` 路径屏蔽 `Replays` 目录与 `replay_round_*` 文件（`403 forbidden` 且不列出）；读取仅限 `root` + SLDataAPI 原生 TLS + `danger_zone_enabled` + `danger_replays_enabled`，且每次访问均写入 `danger-audit.log`；`sldataapi factory-reset` 将 `Replays` 目录原样保留为用户数据。

*English*: Replays record per-player positions, look angles, rooms, roles, nicknames, and user IDs across the whole round. Like recordings, replays emit **no** WebSocket events on finalize. `AuditFileGuard` blocks all non-root access to the `Replays` directory and `replay_round_*` files (`403 forbidden`), API reads require `root` + native TLS + `danger_zone_enabled` + `danger_replays_enabled` with `danger-audit.log` auditing, and `sldataapi factory-reset` keeps `Replays` untouched as user data.
