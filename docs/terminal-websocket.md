# 危险区终端 WebSocket 协议 / Danger-zone terminal WebSocket protocol

> 端点 / Endpoint：`WSS GET /control/danger/terminal/ws`（SLDataAPI 同端口原生 TLS，root Key，`danger_zone_enabled: true` 且 `danger_terminal_enabled: true`）。

## 握手 / Handshake

鉴权头与其他控制端点一致（`Authorization: Bearer <key>` 或 `X-SLDataAPI-Key`）。检查顺序与失败状态码：

| 顺序 | 条件 | 响应 |
|------|------|------|
| 1 | `control_enabled: false` | `404` |
| 2 | 未鉴权 | `401 unauthorized` |
| 3 | `danger_zone_enabled: false` | `404 danger_zone_disabled` |
| 4 | 非原生 TLS（忽略代理头） | `403 danger_zone_tls_required` |
| 5 | 不是 root Key | `403 danger_zone_root_required` |
| 6 | `danger_terminal_enabled: false` | `404 danger_terminal_disabled` |
| 7 | 缺少 WebSocket 升级头 / `Sec-WebSocket-Key` | `400` |
| 8 | 并发终端数达上限（`terminal_max_sessions`，exec 与 WS 共用） | `429 too_many_requests` |
| 9 | 子进程派生失败 | `500` |
| — | 成功 | `101 Switching Protocols` |

*English*: the order above is fixed; every failure is returned as a plain HTTP JSON response before the upgrade.

## 服务器 → 客户端帧 / Server → client frames

所有帧都是单个 WebSocket 文本帧里的 JSON 对象，带 `type` 与 `lang`（`zh-CN` / `en`）。

- `hello`（升级成功后第一帧）：`{"type":"hello","server":"SLDataAPI","version","session_id","shell","pty":false,"idle_timeout_seconds","max_session_seconds","max_output_bytes","tls","cert_fingerprint","lang"}`
- `output`：`{"type":"output","stream":"stdout"|"stderr","data":"...","truncated":false,"lang"}`
  - `stream` 区分子进程的标准输出与标准错误；**不会回显 stdin**（输入不会作为 `output` 返回，除非 Shell 自己回显）。
  - 没有 PTY（`pty:false`）：子进程使用重定向管道，需要 TTY 的交互式程序（`vim`、`top`、部分密码提示）可能无法正常工作；输出按块推送，块边界不保证按行对齐。
  - 累计输出达到 `max_output_bytes` 时，发送带 `truncated:true` 的最后一块，随后终止整棵子进程树并以 `output_limit` 结束会话。
- `exit`（会话结束，恰好一次，随后是 Close 帧）：`{"type":"exit","session_id","exit_code":int|null,"reason","timed_out":bool,"truncated":bool,"duration_ms","message","lang"}`
  - `reason`：`process_exited`、`client_closed`、`server_shutdown`、`key_invalidated`、`idle_timeout`、`max_session_timeout`、`output_limit`。
  - `exit_code` 仅在子进程自行退出时有值，被服务器终止（超时、输出触顶、客户端关闭）时可能为 `null`。
  - `timed_out` 在 `idle_timeout` / `max_session_timeout` 时为 `true`。
- `error`（不关闭会话的错误）：`{"type":"error","message","code","lang"}`，`code` 如 `bad_request`、`invalid_argument`、`operation_failed`。
- `pong`：对 `ping` 的应答 `{"type":"pong","lang"}`。

## 客户端 → 服务器帧 / Client → server frames

仅支持文本帧（二进制帧 → 关闭码 1003）。

- `{"type":"input","data":"ls\n"}` 或 `{"type":"input","line":"ls"}`（`line` 会自动追加 `\n`）；`type` 也可写作 `stdin`。输入会刷新空闲计时器。
- `{"type":"eof"}`：关闭子进程标准输入。
- `{"type":"close"}`（别名 `kill`）：终止会话，`reason: client_closed`。
- `{"type":"ping"}`：心跳，服务器回 `pong`。
- 未知 `type` → `error` 帧（`invalid_argument`），连接保持。

## 关闭码 / Close codes

服务器在 `exit` 帧之后发送 Close 帧；close reason 文本等于 `exit.reason`。

| WebSocket Close | `exit.reason` | 含义 / Meaning |
|-----------------|---------------|----------------|
| `1000` | `process_exited` | Shell 子进程自行退出 |
| `1000` | `client_closed` | 客户端发送 `close` / `kill` |
| `1001` | `server_shutdown` | 插件停用，会话被服务器关闭 |
| `1008` | `key_invalidated` | 对应 API Key 被吊销、过期、删除或权限变更，会话被立即强制断开 |
| `4001` | `idle_timeout` | 空闲超时（`terminal_idle_timeout_seconds` 内没有客户端输入） |
| `4002` | `max_session_timeout` | 达到最长会话时长（`terminal_max_session_seconds`，从打开时起算） |
| `4003` | `output_limit` | 累计输出达到 `terminal_max_output_bytes` |
| `1002` / `1003` / `1008` / `1009` | — | 协议错误：保留位 / 非文本帧 / 消息组装超时 / 消息过大（服务器发起，随后终止子进程） |

*English*: idle timeout (`4001`), max session lifetime (`4002`) and output cap (`4003`) use distinct application close codes so clients can tell them apart without parsing text; normal endings use `1000`, plugin shutdown uses `1001`.

## 计时与上限 / Timers and limits

- 空闲计时：每次客户端 `input` 重置；超过 `terminal_idle_timeout_seconds`（默认 300）→ `idle_timeout`。
- 最长会话：从升级成功起算，`terminal_max_session_seconds`（默认 1800）→ `max_session_timeout`，不会因输入而延长。
- 并发：`terminal_max_sessions`（默认 2）由 exec 与 WS 共用，超限在握手阶段返回 `429`。
- 审计：会话打开/关闭与每行输入写入终端审计日志（`terminal_audit_log`），握手与门控拒绝写入危险区审计（`danger_audit_log`）；命令与输入经脱敏器处理。

## 示例 / Example

```text
C → GET /control/danger/terminal/ws  (Upgrade: websocket, Authorization: Bearer sld_root_…)
S → 101
S → {"type":"hello","session_id":"3f2a…","shell":"/bin/bash","pty":false,"idle_timeout_seconds":300,"max_session_seconds":1800,"max_output_bytes":1048576,"tls":true,...}
C → {"type":"input","line":"echo hi; echo oops 1>&2"}
S → {"type":"output","stream":"stdout","data":"hi\n","truncated":false}
S → {"type":"output","stream":"stderr","data":"oops\n","truncated":false}
C → {"type":"input","line":"exit 3"}
S → {"type":"exit","exit_code":3,"reason":"process_exited","timed_out":false,"truncated":false,"duration_ms":412,...}
S → Close 1000 "process_exited"
```

## 输出编码 / Stream encoding

- WS 与 `exec` 的 stdout/stderr 均按配置 `terminal_encoding` 解码后以 UTF-8 JSON 下发，`input` 帧文本按同一编码写入子进程 stdin。默认 `auto`：Windows 使用系统 OEM 代码页（简中 936/GBK，修复 `cmd`/`powershell` 中文乱码），其他系统为 UTF-8。可填 `oem` / `ansi` / `utf-8` / 代码页数字或名称；非法值回退 UTF-8 并告警；热重载后新会话生效。
- Output is decoded with `terminal_encoding` (default `auto`: OEM code page on Windows, UTF-8 elsewhere) and always delivered as UTF-8 JSON; `input` text is encoded the same way.
