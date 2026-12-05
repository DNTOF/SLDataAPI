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

## 2. 语音录音、按玩家分轨与服务端实时混音 / Voice Recordings (`/control/danger/recordings/*`)

### 2.1 存储布局与相关配置 / Storage Layout & Configuration

自 **2.6.4** 起，录音存储布局改为**按玩家分轨 + 服务端按需混音**，移除了旧版按频道分轨 WAV（`<base>.<Channel>.wav`）与预生成 16 kHz 墙钟预览文件（`<base>.preview.wav` / `.preview.pcm`）及相关配置（`voice_preview_enabled` / `voice_preview_max_minutes`）：

- **玩家原始语音轨**：`<base>.player_<track_id>.wav`（48 kHz / 16-bit / 单声道 PCM WAV，44 字节头于定稿时回填）。每位说话人独立一条音轨，仅包含该说话人按到达顺序连续拼接的原始解码采样（无静默填充、无降采样、无增益），跨频道说话共用同一条音轨，频道信息记录在分段中。
  - `track_id` 规则：`PlayerId > 0` 时为 `p<PlayerId>`，否则为 `n<netId>`，严格匹配 `^(p[0-9]{1,9}|n[0-9]{1,10})$`。
- **索引与时间轴 sidecar**：`<base>.speakers.json`（v2，UTF-8 无 BOM），包含音频参数、各音轨摘要与 `sha256`、去重状态快照、说话人分段与墙钟放置锚点 `parts`，以及参与者汇总。
- **文本时间轴**：`<base>.timeline.log`（TSV），`说话开始` 行新增音轨文件名列，`文件采样号` 指向该说话人音轨 WAV 内的采样偏移。
- **定稿归档与散件策略**：后台定稿依次回填各音轨 WAV 头、计算各音轨 `sha256`、写出 `<base>.speakers.json` 与 `<base>.timeline.log`，经 `<base>.zip.sldtmp` 打包后原子改名为 `<base>.zip`（zip 内含全部玩家音轨 WAV、`timeline.log` 与 `speakers.json`）。打包完成后仅删除散件 `timeline.log`，**散件玩家音轨 WAV 与 `speakers.json` 保留在 zip 同目录**以支持随机读取与实时混音；WebDAV 回调仍只上传 `.zip`。
- **保留策略**：`voice_record_max_rounds` 按局基础名分组，一并清理整局的全部文件（`.zip`、`.zip.sldtmp`、`.player_<track_id>.wav`、`.speakers.json`、`.timeline.log` 以及遗留旧版频道 WAV）。
- **旧版 2.6.3 归档兼容**：目录中历史遗留的 2.6.3 频道分轨 `.zip` 仍可在 `list` 中列出（`layout: "legacy_channels"`、`mix_available: false`、`tracks: []`），且 `.zip` 可经 `read_chunk` / `stream` 正常下载；对其调用 `timeline` 返回 `404 recording_speakers_missing`，调用 `mix` 返回 `409 recording_mix_unavailable`，调用 `track` 返回 `404 recording_track_not_found`。

| 配置键 (`config.yml`) | 默认值 | 说明 / Description |
|---|---|---|
| `danger_zone_enabled` | `false` | 危险区总开关 / Master danger-zone switch |
| `danger_recordings_enabled` | `false` | 危险区录音子开关 / Recordings sub-switch |
| `danger_recording_chunk_bytes` | `4194304` | `recordings/read_chunk` 单块最大原始字节数（4 MiB；`≤0` 取默认，钳制 `65536..16777216`）。不受 `danger_max_whole_file_bytes` 整文件上限约束 / Max chunk bytes for `recordings/read_chunk` (clamped 64 KiB..16 MiB; no whole-file cap applies) |
| `voice_enabled` / `voice_record_enabled` | `false` / `false` | 需两者同时开启才会产生新录音；只读 API 仍可读取历史已定稿录音 / Both required to record new rounds; read API can still serve existing finalized rounds |
| `voice_record_max_rounds` | `10` | 最多保留局数（`≤0` 不清理），按局基础名整组清理 / Max rounds kept (`<=0` disables cleanup), grouped by round base name |
| `voice_record_dir` | `""` | 录音目录；空 = `%AppData%/SCP Secret Laboratory/SLDataAPI/VoiceRecords` |

*English*: Recordings now store one speech-only 48 kHz / 16-bit / mono PCM WAV per speaker (`<base>.player_<track_id>.wav`, where `track_id` matches `^(p[0-9]{1,9}|n[0-9]{1,10})$`), alongside `<base>.speakers.json` (v2, UTF-8 no BOM) and `<base>.zip` (built via `<base>.zip.sldtmp` atomic rename, containing all player tracks, `timeline.log`, and `speakers.json`). Loose player tracks and `speakers.json` stay next to the zip for random-access streaming and on-the-fly mixing, while loose `timeline.log` is removed after zipping. Legacy 2.6.3 channel-split zips remain listable and downloadable with `layout: "legacy_channels"` and `mix_available: false`. Per-channel WAVs and pre-generated preview (`voice_preview_enabled` / `voice_preview_max_minutes`) have been removed.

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
        { "item_code": "KeycardScientist", "item": "科学家门禁卡", "serial": 101 }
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

支持 HTTP POST 与 `/ws/control` `call` 信封。不受整文件上限（`danger_max_whole_file_bytes`）约束。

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

- `file`：`"mix"` | `"track"` | `"zip"` | `"speakers"`（旧值 `"preview"` 已移除，传入返回 `400 invalid_argument` 并列出有效值）。
- `track_id`：`file == "track"` 时必填，必须匹配 `^(p[0-9]{1,9}|n[0-9]{1,10})$`。
- `include` / `exclude`：可选字符串或整数数组（用于 `file == "mix"`）。
- `offset`：非负整数（省略默认为 `0`）。
- `length`：可选非负整数；省略时默认为 `min(danger_recording_chunk_bytes, 1048576)`；大于 `danger_recording_chunk_bytes` 时返回 `413` `danger_chunk_too_large`（`data: { "code": "danger_chunk_too_large", "limit_bytes": ... }`）。
- 经 `/ws/control` `call` 通道调用时，请控制单块大小以适配 WS 单帧 256 KiB 上限（建议 `≤ ~180 KiB`）；大文件下载或在线播放请优先使用 2.8 节 HTTP Range 流式端点。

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
- `offset == total_bytes` 返回 `200`（`length: 0`, `eof: true`, `data_base64: ""`）；`offset > total_bytes` 返回 `416` `range_not_satisfiable`。

### 2.8 `GET` / `HEAD /control/danger/recordings/stream`

查询串格式：`?id=<id>&file=mix|track|zip[&track_id=<track_id>][&include=p1,p2][&exclude=7][&t_ms=<ms>]`

用于媒体播放器实时拖动播放服务端混音 WAV、播放/下载单人原始音轨 WAV，或流式下载整局 `.zip`。

- **忽略 `control_transport`**：即使 `control_transport: ws`，本端点仍直接通过原生 TLS HTTP 端口提供字节流服务。对 `/ws/control` `call` 或 HTTP `POST` 调用本路径返回 `405` `method_not_allowed`。
- **校验顺序**：
  1. `tls_mode: required` 明文拒绝（`426 tls_required`）
  2. `control_enabled: false` → `404 not_found`
  3. **仅从请求头提取 API Key**（`Authorization: Bearer <key>` 或 `X-SLDataAPI-Key`；**绝不从 URL 查询串读取凭据**）→ `401 unauthorized` / `auth_locked`
  4. `DangerZoneGate.EvaluateForPath`（含全部子开关；403 拒绝照常记入 `danger-audit.log`）→ `404 danger_zone_disabled` / `403 danger_zone_tls_required` / `403 danger_zone_root_required` / `404 danger_recordings_disabled`
  5. HTTP 方法必须为 `GET` 或 `HEAD` → 否则 `405 method_not_allowed`（带 `Allow: GET, HEAD`）
  6. 校验 `id`、`file`（仅允许 `mix` / `track` / `zip`，拒绝 `preview` 与 `speakers`）、`track_id`（`track` 必填）、`t_ms`（无 `Range` 头时）与录音定稿/布局/文件存在状态
- **查询参数**：
  - `include` / `exclude`：逗号分隔的 `track_id` 或 `player_id`（如 `include=p1,p2&exclude=7`），仅用于 `file=mix`；未知 ID 静默忽略。
  - `t_ms`：可选非负毫秒数，**仅在未携带 `Range` 请求头时生效**（且仅支持 `mix` / `track`，用于 `zip` 返回 `400 invalid_argument`）。响应 `206 Partial Content`，从字节偏移 `44 + round(t_ms * 48) * 2` 开始直至末尾（并输出对应 `Content-Range: bytes <start>-<total-1>/<total>`），方便简单播放器按毫秒定位；起点超出或等于总长度时返回 `416 range_not_satisfiable`（带 `Content-Range: bytes */<total>`）。当请求已携带 `Range` 头时，`t_ms` 被忽略并完全遵循 `Range`。
- **响应头与 HTTP Range 行为**：
  - 支持单范围 `bytes=a-b`、`bytes=a-`、`bytes=-n`（含奇数起始偏移）→ `206 Partial Content`；
  - 多范围（含逗号）与非 `bytes` 单位 → 忽略并返回 `200 OK` 全量；
  - 无 `Range` 且无 `t_ms` → `200 OK` 全量；
  - 非法/溢出/不可满足范围 → `416 Range Not Satisfiable`（携带 `Content-Range: bytes */<total>` 与 JSON `code: "range_not_satisfiable"`）；
  - 统一响应头：`Accept-Ranges: bytes`、`Cache-Control: no-store`、`X-Content-Type-Options: nosniff`、`Content-Type`（`mix`/`track` 为 `audio/wav`，`zip` 为 `application/zip`）、`Content-Disposition`（`mix` 为 `attachment; filename="<id>.mix.wav"`，`track` 为 `attachment; filename="<id>.player_<track_id>.wav"`，`zip` 为 `attachment; filename="<id>.zip"`）；
  - `HEAD` 返回相同状态码与响应头，不发送响应体字节；
  - `mix` 按 64 KiB 窗口实时混音写出，`track`/`zip` 按 64 KiB 块从 `FileStream(FileShare.Read)` 写出，复用 30 秒 socket 写超时。
- **Range 审计策略**：仅在**无 `Range` 头**（含使用 `t_ms` 跳转）或**解析后的范围从字节偏移 0 开始**时，为每次 `GET`/`HEAD` 记录一条 `danger-audit.log` 条目（`endpoint: "/control/danger/recordings/stream"`）；所有 403 门控拒绝无论是否携带 Range 均照常审计。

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

### 2.9 错误码汇总 / Error Codes

| HTTP 状态 | `code` | 含义 / Meaning |
|---|---|---|
| `400` | `invalid_recording_id` | 录音 ID 不匹配 `^voice_round_[0-9]{1,9}_[0-9]{8}_[0-9]{6}$` |
| `400` | `invalid_argument` / `bad_request` | `file`（含已移除的 `preview`）、`track_id`、`include`/`exclude`、`t_ms`、`limit`、`offset`、`length` 或 JSON/查询串格式非法 |
| `404` | `danger_recordings_disabled` | `danger_recordings_enabled: false` |
| `404` | `recording_not_found` | 未知录音回合（无 zip、非当前回合、无散件） |
| `404` | `recording_speakers_missing` | 回合已定稿但缺少 `<id>.speakers.json`（`timeline`，含旧版 2.6.3 归档） |
| `404` | `recording_file_missing` | 回合已定稿但请求的 `zip` 或 `speakers` 文件不存在（`read_chunk` / `stream`） |
| `404` | `recording_track_not_found` | 回合已定稿但请求的玩家音轨 `track_id` 不存在（含旧版 2.6.3 归档） |
| `405` | `method_not_allowed` | `stream` 收到非 `GET`/`HEAD` 方法（或经 WS `call` 调用） |
| `409` | `recording_not_finalized` | 回合正在进行或尚未定稿出 `.zip` |
| `409` | `recording_mix_unavailable` | 回合已定稿但不可混音（旧版 `legacy_channels` 布局或 `speakers.json` v2 缺失/无效） |
| `413` | `danger_chunk_too_large` | `read_chunk` 请求的 `length` 超过 `danger_recording_chunk_bytes`（`data.limit_bytes`） |
| `416` | `range_not_satisfiable` | `read_chunk` 的 `offset > total_bytes`，或 `stream` 的 `Range`/`t_ms` 非法或超出总长度（带 `Content-Range: bytes */total`） |

### 2.10 隐私与安全说明 / Privacy & Security Notes

- 语音录音包含玩家真实语音、昵称、Steam/Northwood ID 与局内状态快照，属于敏感个人与取证数据。
- 开启录音时，插件会在每局开局向在线玩家展示 3 秒录音告知提示；服主亦应在服务器规则中明确公示录音与保留周期（`voice_record_max_rounds`）。
- 所有非 `root` 文件/日志端点（`/control/files/*`、`/control/logs`）均由 `AuditFileGuard` 强制屏蔽录音目录与 `voice_round_*` / `replay_round_*` 文件；录音 API 严格要求 `danger_zone_enabled` + `danger_recordings_enabled` + SLDataAPI 原生 TLS + 唯一 `root` Key。
- 流式响应统一携带 `Cache-Control: no-store` 与 `X-Content-Type-Options: nosniff`，避免中间层或浏览器磁盘缓存敏感语音；每次列表、时间轴、分块与无 Range / 从零开始的流式访问均记录至受保护的 `danger-audit.log`。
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
