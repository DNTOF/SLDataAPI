#!/usr/bin/env python3
"""Generate LZSS-compressed bilingual C metadata header from schema.json and endpoints.rs."""

from pathlib import Path
import json
import re
import struct
import sys

ROOT = Path(__file__).resolve().parent.parent
SCHEMA_PATH = ROOT / "crates" / "studio-core" / "assets" / "schema.json"
ENDPOINTS_RS_PATH = ROOT / "crates" / "studio-core" / "src" / "endpoints.rs"
OUT_HEADER_PATH = Path(__file__).resolve().parent / "src" / "metadata_gen.h"

FILE_ORDER = ["sldata", "echo", "hitinf"]
FILE_INDEX = {fid: idx for idx, fid in enumerate(FILE_ORDER)}

TYPE_ENUM = {
    "bool": 0,
    "int": 1,
    "float": 2,
    "string": 3,
    "secret": 4,
    "enum": 5,
    "list": 6,
    "string_list": 6,
}

DUTY_DISABLED = 0
DUTY_READ = 1
DUTY_READ_WRITE = 2

CJK_RE = re.compile(r"[\u4e00-\u9fff]")

SECTION_EN = {
    ("sldata", "基础与日志"): "Basics & Logging",
    ("sldata", "网络端口与加密连接"): "Network Port & TLS",
    ("sldata", "密码验证、访问白名单与反代"): "Authentication, Access & Reverse Proxy",
    ("sldata", "服务器数据与基础设置"): "Server Data & General Settings",
    ("sldata", "SLDataAPI.Module.DangerZone · 危险区：远程终端、文件管理、操作记录、插件上传（必须搭配 SLDataAPI 核心）"): (
        "SLDataAPI.Module.DangerZone - Remote Terminal, Files, Audit & Plugin Upload (Requires Core)"
    ),
    ("sldata", "SLDataAPI.Module.Replay · 回合玩家走位回放"): "SLDataAPI.Module.Replay - Round Movement Replay",
    ("sldata", "DisplayKit · 玩家屏幕显示扩展"): "DisplayKit - Player Screen HUD Extension",
    ("sldata", "SLDataAPI.Module.WebDav · 自动把录音上传到网盘（WebDAV）"): "SLDataAPI.Module.WebDav - Automatic Recording Upload",
    ("sldata", "语音相关的旧配置项（交给 EchoExpress）"): "Legacy Voice Settings (Handled by EchoExpress)",
    ("sldata", "命中统计相关的旧配置项（交给 HitINF）"): "Legacy Hitbox Stats Settings (Handled by HitINF)",
    ("echo", "EchoExpress · 基础设置"): "EchoExpress - Basic Settings",
    ("echo", "EchoExpress · 实时语音转播"): "EchoExpress - Live Voice Relay",
    ("echo", "EchoExpress · 按玩家分开录音、混音与空间提醒"): "EchoExpress - Per-Player Recording & Notices",
    ("echo", "EchoExpress · 接入 SLDataAPI（可选）"): "EchoExpress - SLDataAPI Bridge (Optional)",
    ("hitinf", "HitINF · 11 个身体部位的命中统计"): "HitINF - 11-Part Hitbox Statistics",
    ("hitinf", "HitINF · 统计保留多久、最多记多少"): "HitINF - Retention & Limits",
    ("hitinf", "HitINF · 日志与接入 SLDataAPI"): "HitINF - Logging & SLDataAPI Bridge",
}

PLACEHOLDER_EN = {
    ("sldata", "log_directory"): "Leave blank = auto-detect",
    ("sldata", "trusted_proxies"): "e.g. 127.0.0.1\n10.0.0.0/8",
    ("sldata", "file_root"): "Leave blank = disabled",
    ("sldata", "terminal_shell"): "Leave blank = auto",
    ("sldata", "webdav_url"): "https://dav.example.com/records/",
}

FIELD_EN = {
    # SLDataAPI (74)
    ("sldata", "debug"): (
        "Debug Logging",
        "Enable verbose console logs for troubleshooting. Keep disabled during normal operation.",
    ),
    ("sldata", "developer_mode"): (
        "Developer Mode",
        "Prints extra internal startup details for plugin development. Keep off for normal servers.",
    ),
    ("sldata", "log_summary_interval_minutes"): (
        "Console Connection Summary Interval (min)",
        "Summarizes web console connections every N minutes to reduce spam (0 disables, 1-1440). Applies immediately.",
    ),
    ("sldata", "log_throttle_seconds"): (
        "Duplicate Warning Throttle (sec)",
        "Minimum seconds before repeating the same warning (0 logs every time, max 86400). Audit logs are unaffected.",
    ),
    ("sldata", "language"): (
        "API Message Language",
        "Language for plugin API messages: zh-CN or en. Falls back to zh-CN if invalid.",
    ),
    ("sldata", "log_directory"): (
        "Server Log Directory",
        "Folder read by the web console for server logs. Leave blank to auto-detect.",
    ),
    ("sldata", "log_warn_total_bytes"): (
        "Log Category Total Size Limit (bytes)",
        "Stops reading a log category when total size exceeds this limit (default 1 GiB) to prevent lag.",
    ),
    ("sldata", "log_warn_file_bytes"): (
        "Single Log File Size Limit (bytes)",
        "Warns when a single log file exceeds this size while reading (default 100 MiB).",
    ),
    ("sldata", "log_warn_file_count"): (
        "Log Category File Count Limit",
        "Warns when a log category contains more than this many files (default 1000).",
    ),
    ("sldata", "auto_update_check"): (
        "Auto-Check for Updates",
        "Checks GitHub for newer SLDataAPI releases on startup and periodically. Recommended on.",
    ),
    ("sldata", "auto_update_install"): (
        "Auto-Download & Replace Plugin",
        "Downloads and replaces the plugin DLL automatically (takes effect next restart; old file saved as .bak). Stable releases only.",
    ),
    ("sldata", "auto_update_check_interval_hours"): (
        "Update Check Interval (hours)",
        "Minimum hours between update checks (default 72). Set 0 or negative to check only at startup.",
    ),
    ("sldata", "auto_install_modules_from_audit"): (
        "Install Modules From Audit Logs After Upgrade",
        "After upgrading from an older core, reads historical audit logs and downloads missing in-repo modules that were previously used. On by default; turn off for strictly offline/manual module placement. Restart required.",
    ),
    ("sldata", "http_port"): (
        "HTTP Interface Port",
        "Listening port for live server data and the web console (default 8081). Restart required after change.",
    ),
    ("sldata", "push_interval_seconds"): (
        "Data Push Interval (sec)",
        "Seconds between live data pushes to connected panels (default 8). Lower values use more bandwidth.",
    ),
    ("sldata", "tls_mode"): (
        "TLS Encryption Mode",
        "off = plain HTTP only; optional = HTTP and HTTPS on the same port; required = reject unencrypted requests. Restart required.",
    ),
    ("sldata", "verify_token"): (
        "Read-Only Data Token",
        "Password required for external tools calling read-only data endpoints. Must be at least 8 chars with upper, lower, digit, and symbol; default is rejected.",
    ),
    ("sldata", "control_enabled"): (
        "Enable Web Control Panel",
        "When off, all control endpoints behave as nonexistent. Enable only when using web management.",
    ),
    ("sldata", "control_token"): (
        "Legacy Control Token (Deprecated)",
        "No longer used. If set, startup logs a warning and ignores it; configure permissions in apikey.config instead.",
    ),
    ("sldata", "control_transport"): (
        "Control Transport Mode",
        "Choose either http or ws; only one control channel runs at a time. Restart required after change.",
    ),
    ("sldata", "ws_control_max_sessions_per_key"): (
        "Max Concurrent WS Sessions per Key",
        "Maximum simultaneous control WebSocket sessions per API key (default 8, max 32). Applies immediately.",
    ),
    ("sldata", "auth_ban_threshold"): (
        "Auth Failure IP Ban Threshold",
        "Temporarily bans an external IP after this many wrong passwords/keys within 5 minutes (default 40; 0 disables; localhost exempt).",
    ),
    ("sldata", "trusted_proxies"): (
        "Trusted Reverse Proxies",
        "IPs or CIDRs allowed to forward real client IPs (one per line, e.g. 10.0.0.0/8). Leave empty if not using a reverse proxy.",
    ),
    ("sldata", "apikey_copy_to_clipboard"): (
        "Copy New API Key to Clipboard",
        "Windows only. Attempts to copy newly generated API keys to the clipboard. Default off.",
    ),
    ("sldata", "control_log_enabled"): (
        "Enable Control Audit Log",
        "Records web control actions into control_log.json for accountability. Recommended on.",
    ),
    ("sldata", "control_log_max_records"): (
        "Max Control Audit Records",
        "Removes oldest records once this count is exceeded (default 500). Set 0 or negative to disable pruning.",
    ),
    ("sldata", "adapted_plugin_actions"): (
        "Allow Adapted Plugin Actions",
        "Lets third-party plugins register custom control actions. They stay disabled for all keys until explicitly authorized.",
    ),
    ("sldata", "file_root"): (
        "Allowed Web File Root",
        "Full directory path accessible via web file management. Leave blank to disable file management.",
    ),
    ("sldata", "file_root_ws"): (
        "Allow Chunked File Transfer over WS",
        "Enables listing, chunked downloads, and chunked uploads over WebSocket. Still requires file_root above.",
    ),
    ("sldata", "report_enabled"): (
        "Allow In-Game Player Reports",
        "Lets players submit reports from the Esc Server Settings panel. Default off.",
    ),
    ("sldata", "report_max_records"): (
        "Max Stored Reports",
        "Drops the oldest handled reports when exceeding this count (default 50).",
    ),
    ("sldata", "report_rate_limit"): (
        "Max Reports per Player",
        "Maximum reports a single player can send inside the rate window below (default 5).",
    ),
    ("sldata", "report_rate_window_minutes"): (
        "Report Rate Window (min)",
        "Time window paired with the report limit above (default 30 min -> 5 reports per 30 min).",
    ),
    ("sldata", "danger_zone_enabled"): (
        "Enable Danger Zone",
        "Unlocks remote terminal and unrestricted file access. High risk; requires root API key and native TLS. Keep off unless needed.",
    ),
    ("sldata", "danger_files_enabled"): (
        "Allow Arbitrary File Read/Write",
        "Allows reading and writing any file on the server, bypassing file_root. High risk.",
    ),
    ("sldata", "danger_recordings_enabled"): (
        "Allow Recording Downloads",
        "Allows downloading saved voice recordings through Danger Zone endpoints.",
    ),
    ("sldata", "danger_plugins_enabled"): (
        "Allow Plugin Upload & Management",
        "Allows uploading and replacing server plugin files through Danger Zone endpoints.",
    ),
    ("sldata", "danger_replays_enabled"): (
        "Allow Replay Downloads",
        "Allows downloading recorded round movement replays through Danger Zone endpoints.",
    ),
    ("sldata", "danger_audit_log"): (
        "Danger Zone Audit Log Path",
        "Log file recording Danger Zone activity. Leave blank for danger-audit.log in the config folder.",
    ),
    ("sldata", "danger_audit_max_records"): (
        "Max Danger Zone Audit Records",
        "Default 100000, max 10000000. Zero or negative resets to default.",
    ),
    ("sldata", "danger_max_whole_file_bytes"): (
        "Max Whole-File Read/Write Size (bytes)",
        "Default 8 MiB. Larger files must be transferred in chunks.",
    ),
    ("sldata", "danger_max_chunk_bytes"): (
        "Max File Chunk Size (bytes)",
        "Default 4 MiB per chunk during chunked read/write operations.",
    ),
    ("sldata", "danger_max_body_bytes"): (
        "Max Request Upload Body Size (bytes)",
        "Default 16 MiB cap for a single upload request.",
    ),
    ("sldata", "danger_recording_chunk_bytes"): (
        "Recording Download Chunk Size (bytes)",
        "Default 4 MiB per chunk when streaming voice recordings.",
    ),
    ("sldata", "danger_plugin_max_bytes"): (
        "Max Plugin Upload Size (bytes)",
        "Default 16 MiB limit for uploaded plugin DLL files.",
    ),
    ("sldata", "danger_upload_part_max_age_hours"): (
        "Incomplete Upload Part Max Age (hours)",
        "Removes abandoned upload fragments older than this (default 24, range 1-8760).",
    ),
    ("sldata", "danger_terminal_enabled"): (
        "Enable Remote Terminal",
        "Allows executing shell commands on the host. Requires danger_zone_enabled. High risk.",
    ),
    ("sldata", "terminal_shell"): (
        "Remote Terminal Shell",
        "Leave blank to auto-select: cmd.exe on Windows, bash or sh on Linux.",
    ),
    ("sldata", "terminal_encoding"): (
        "Remote Terminal Text Encoding",
        "Usually keep auto. Set utf-8, oem, ansi, or a code page name/number if output looks garbled.",
    ),
    ("sldata", "terminal_working_directory"): (
        "Remote Terminal Working Directory",
        "Leave blank to start in the game server's current directory.",
    ),
    ("sldata", "terminal_exec_timeout_seconds"): (
        "Single Command Timeout (sec)",
        "Kills single commands that run longer than this (default 30).",
    ),
    ("sldata", "terminal_idle_timeout_seconds"): (
        "Interactive Session Idle Timeout (sec)",
        "Closes inactive interactive terminal sessions after this delay (default 300).",
    ),
    ("sldata", "terminal_max_session_seconds"): (
        "Max Interactive Session Duration (sec)",
        "Hard limit for a single interactive terminal session (default 1800).",
    ),
    ("sldata", "terminal_max_sessions"): (
        "Max Concurrent Terminal Sessions",
        "Maximum simultaneous remote terminal sessions (default 2).",
    ),
    ("sldata", "terminal_max_output_bytes"): (
        "Max Terminal Output Buffer (bytes)",
        "Caps captured command output at this size to protect memory (default 1 MiB).",
    ),
    ("sldata", "terminal_audit_log"): (
        "Remote Terminal Audit Log Path",
        "Records executed commands. Leave blank for terminal-audit.log in the config folder.",
    ),
    ("sldata", "round_replay"): (
        "Record Round Player Movement",
        "Samples player positions every 0.2s and saves a replay archive per round. Downloading requires danger_replays_enabled.",
    ),
    ("sldata", "replay_max_rounds"): (
        "Max Retained Replays",
        "Keeps only the latest N round replays (1-50). Zero or negative resets to default.",
    ),
    ("sldata", "replay_max_frame_bytes"): (
        "Max Single Replay File Size (bytes)",
        "Stops recording a round once its replay reaches this size (default 32 MiB, range 1-512 MiB).",
    ),
    ("sldata", "webdav_upload_enabled"): (
        "Auto-Upload Recordings to WebDAV",
        "Uploads finished round recordings to the HTTPS WebDAV URL configured below.",
    ),
    ("sldata", "webdav_url"): (
        "WebDAV Upload URL",
        "Must be an https:// URL or template containing {filename} or {file}.",
    ),
    ("sldata", "webdav_username"): (
        "WebDAV Username",
        "Username when the server requires authentication. Leave blank for anonymous upload.",
    ),
    ("sldata", "webdav_password"): (
        "WebDAV Password",
        "Password for WebDAV authentication. Never written to logs.",
    ),
    ("sldata", "webdav_remote_path_prefix"): (
        "WebDAV Remote Folder Prefix",
        "Destination folder on WebDAV. Ignored if webdav_url contains a filename template.",
    ),
    ("sldata", "webdav_timeout_seconds"): (
        "Upload Request Timeout (sec)",
        "Marks a single upload attempt as failed after this duration (default 30).",
    ),
    ("sldata", "webdav_max_retries"): (
        "Max Upload Retries",
        "Default 5 retries (up to 6 total attempts including the first).",
    ),
    ("sldata", "webdav_retry_interval_seconds"): (
        "Retry Base Delay (sec)",
        "Default 15s; doubles on each failed retry up to 600s max.",
    ),
    ("sldata", "voice_enabled"): (
        "Enable Voice Relay (Legacy / EchoExpress)",
        "Voice is now handled by EchoExpress. Kept in SLDataAPI for legacy compatibility.",
    ),
    ("sldata", "voice_port"): (
        "Voice Relay Port",
        "Dedicated port for voice traffic, separate from HTTP port (default 8082).",
    ),
    ("sldata", "voice_record_enabled"): (
        "Auto-Save Round Voice Recordings",
        "Saves voice recordings per round. Requires voice relay enabled above.",
    ),
    ("sldata", "voice_record_max_rounds"): (
        "Max Voice Recording Rounds",
        "Default 10. Set 0 or negative to keep old recordings indefinitely.",
    ),
    ("sldata", "voice_record_dir"): (
        "Voice Recording Directory",
        "Leave blank to use SLDataAPI/VoiceRecords.",
    ),
    ("sldata", "voice_record_warn_total_bytes"): (
        "Voice Recording Size Warning (bytes)",
        "Warns when recordings exceed this total size (default 2 GiB).",
    ),
    ("sldata", "hitbox_stats_enabled"): (
        "Enable Hitbox Body-Part Stats (Legacy / HitINF)",
        "Hitbox stats are now handled by HitINF. Kept in SLDataAPI for legacy compatibility.",
    ),
    ("sldata", "hitbox_fine_use_hitreg_event"): (
        "Use Native Hitreg Event for Fine Parts",
        "SCP:SL 15.0 only. Uses the game's hitreg event for body-part detection; ignored on 14.x.",
    ),
    # EchoExpress (18)
    ("echo", "log_level"): (
        "Log Level",
        "Debug, Info, Warn, or Error. Info is recommended for normal servers.",
    ),
    ("echo", "debug"): (
        "Debug Logging",
        "Enables verbose troubleshooting logs (equivalent to log_level Debug). Keep off normally.",
    ),
    ("echo", "language"): (
        "API Message Language",
        "Language for API messages: zh-CN or en.",
    ),
    ("echo", "voice_enabled"): (
        "Enable Live Voice Relay",
        "Allows external tools or web panels to receive live in-game voice. Restart required.",
    ),
    ("echo", "bind_address"): (
        "Voice Service Bind Address",
        "Default 0.0.0.0 listens on all interfaces. Use 127.0.0.1 for local access only. Restart required.",
    ),
    ("echo", "voice_port"): (
        "Voice Service Port",
        "Standalone port for external voice clients (default 8082). Restart required.",
    ),
    ("echo", "allow_anonymous"): (
        "Allow Anonymous Connections",
        "Off by default so clients must provide a token. Enable only on trusted private networks.",
    ),
    ("echo", "access_token"): (
        "Voice Access Token",
        "Token required by voice clients when anonymous access is disabled.",
    ),
    ("echo", "access_tokens"): (
        "Additional Access Tokens",
        "One token per line. Any non-empty listed token is accepted for connecting clients.",
    ),
    ("echo", "max_clients"): (
        "Max Concurrent Voice Listeners",
        "Maximum simultaneous external voice clients (default 8, range 1-64).",
    ),
    ("echo", "voice_record_enabled"): (
        "Per-Player Separate Recording",
        "Records each speaker on a separate track for easier mixing. Requires live voice relay.",
    ),
    ("echo", "voice_record_max_rounds"): (
        "Max Recording Rounds",
        "Default 10. Set 0 or negative to keep old recordings indefinitely.",
    ),
    ("echo", "voice_record_dir"): (
        "Recording Directory",
        "Leave blank to use EchoExpress/VoiceRecords.",
    ),
    ("echo", "voice_record_warn_total_bytes"): (
        "Recording Folder Size Warning (bytes)",
        "Warns when recordings exceed this total size (default 2 GiB; 0 disables warning).",
    ),
    ("echo", "recording_chunk_bytes"): (
        "Recording Download Chunk Size (bytes)",
        "Default 4 MiB (range 64 KiB to 16 MiB).",
    ),
    ("echo", "notify_players_on_record"): (
        "Notify Players When Recording",
        "Announces at round start that voice is being recorded. Recommended on.",
    ),
    ("echo", "sl_data_api_bridge_enabled"): (
        "Bridge to SLDataAPI",
        "Integrates voice endpoints into SLDataAPI when installed together. Works standalone otherwise. Restart required.",
    ),
    ("echo", "allow_bridge_recording_toggle"): (
        "Allow SLDataAPI to Toggle Recording",
        "Lets SLDataAPI control endpoints turn EchoExpress recording on or off.",
    ),
    # HitINF (14)
    ("hitinf", "hitbox_stats_enabled"): (
        "Enable 11-Part Hitbox Stats",
        "Tracks hits across 11 body parts (head, chest, limbs, etc.). Applies immediately.",
    ),
    ("hitinf", "enable_fine_harmony_patch"): (
        "Enable Fine Body-Part Patch",
        "When off, only coarse zones (head/body/limbs) are tracked unless using 15.0 native hitreg events.",
    ),
    ("hitinf", "hitbox_fine_use_hitreg_event"): (
        "Use Native Hitreg Event",
        "SCP:SL 15.0 only. Uses the game's hitreg event for body-part detection; ignored on 14.x.",
    ),
    ("hitinf", "fine_event_pair_window_ms"): (
        "Hit Event Pair Window (ms)",
        "Time window to match paired events from the same shot (default 250 ms, 15.0 only).",
    ),
    ("hitinf", "fine_event_max_per_pair"): (
        "Max Pending Events per Pair",
        "Maximum events buffered waiting to pair for one hit (default 32).",
    ),
    ("hitinf", "fine_event_queue_limit"): (
        "Pending Hit Event Queue Limit",
        "Maximum total unpaired events buffered in memory (default 512).",
    ),
    ("hitinf", "max_history_rounds"): (
        "Retained History Rounds",
        "Number of recent rounds to keep stats for (default 5; 0 keeps current round only).",
    ),
    ("hitinf", "max_players"): (
        "Max Tracked Players per Round",
        "Default 200 players tracked per round.",
    ),
    ("hitinf", "max_weapons"): (
        "Max Tracked Weapons per Round",
        "Default 64 weapons tracked per round.",
    ),
    ("hitinf", "max_recent"): (
        "Max Recent Hit Records",
        "Number of latest hit events retained (default 50).",
    ),
    ("hitinf", "log_level"): (
        "Log Level",
        "Debug, Info, Warn, or Error. Info is recommended for normal servers.",
    ),
    ("hitinf", "debug"): (
        "Debug Logging",
        "Enables verbose troubleshooting logs (equivalent to log_level Debug). Keep off normally.",
    ),
    ("hitinf", "language"): (
        "API Message Language",
        "Language for API messages: zh-CN or en.",
    ),
    ("hitinf", "sl_data_api_bridge_enabled"): (
        "Bridge to SLDataAPI",
        "Integrates hitbox stats into SLDataAPI when installed together. Works standalone otherwise. Restart required.",
    ),
}

MODULE_EN = {
    "danger": (
        "SLDataAPI/config.yml",
        "Hosts both File Management (/control/files/* with file_root sandbox & chunked I/O) and high-risk Danger Zone (remote terminal, arbitrary file access, audit queries, plugin upload). Requires SLDataAPI core.",
    ),
    "replay": (
        "SLDataAPI/config.yml",
        "Records player positions every 0.2s for post-round playback, saved as .sldreplay.zip.",
    ),
    "displaykit": (
        "(No YAML config keys)",
        "Renders custom HUD text overlays directly on player screens (announcements, hints, etc.).",
    ),
    "webdav": (
        "SLDataAPI/config.yml",
        "Automatically uploads finished round recordings to an HTTPS WebDAV server with retry backoff.",
    ),
    "map": (
        "(No YAML config keys)",
        "Map layout, export, and facility control module handling all 5 /control/map/* endpoints (layout/export/seed/status/facility) and round map hooks.",
    ),
    "slplayer": (
        "(No YAML config keys)",
        "In-repo module for SLPlayer music playback control: hosts /control/plugins/slplayer (controls SLPlayer_GUI MusicController via reflection and remote playlist fetch).",
    ),
    "reports": (
        "SLDataAPI/config.yml",
        "In-repo player reports module: hosts ReportService, ReportStorage, /control/reports (list/handle), and player join/leave report dropdown refresh hooks; uses report_* keys in SLDataAPI/config.yml.",
    ),
    "echo": (
        "LabAPI/configs/<port or global>/EchoExpress/config.yml",
        "Standalone voice relay plugin with per-player recording and mixing. Optional bridge to SLDataAPI.",
    ),
    "hitinf": (
        "LabAPI/configs/<port or global>/HitINF/config.yml",
        "Standalone 11-part hitbox statistics plugin with real-time query API. Optional bridge to SLDataAPI.",
    ),
}

CATEGORY_EN = {
    "监听与数据": "Listeners & Data",
    "控制面 ACL": "Control ACL",
    "危险区": "Danger Zone",
    "回放": "Replay",
    "模块扩展": "Module Extensions",
    "语音服务": "Voice Service",
    "命中统计": "Hitbox Stats",
}

AUTH_NOTE_EN = {
    "verify_token": "verify_token",
    "API Key + ACL": "API Key + ACL",
    "仅 root API Key + 原生 TLS": "Root API Key + native TLS only",
    "仅进程内调用": "In-process only",
    "Basic / 匿名（出站 HTTPS）": "Basic / Anonymous (outbound HTTPS)",
    "独立端口或 API Key": "Standalone port or API Key",
    "独立端口免密或网关代理": "Standalone port (no auth) or proxy",
}

ROUTE_EN = {
    "core_get_sl_data": (
        "Live Server Data API",
        "Returns real-time online count, round state, and player data for dashboards or bots.",
    ),
    "core_plugins_adapted": (
        "Adapted Plugins List",
        "Lists third-party plugins bridged into SLDataAPI and their registered endpoints.",
    ),
    "core_plugins_id": (
        "Single Adapted Plugin Data",
        "Fetches public live status or statistics for one adapted plugin by ID.",
    ),
    "core_control_ws": (
        "WebSocket Control Channel",
        "Real-time WebSocket endpoint active when control_transport is set to ws.",
    ),
    "acl_player_data": (
        "Player Base Data",
        "Reads player HP, position, nickname, and team, or updates allowed fields.",
    ),
    "acl_player_role": (
        "Set Player Role",
        "Changes a player's team or class role.",
    ),
    "acl_player_effects": (
        "Player Status Effects",
        "Adds, removes, or adjusts status effects (speed, bleeding, poison, etc.).",
    ),
    "acl_player_inventory": (
        "Player Inventory & Items",
        "Views, grants, or clears weapons, keycards, and items in player inventories.",
    ),
    "acl_player_candy": (
        "Player Candy Bag",
        "Grants or removes SCP-330 candies for a player.",
    ),
    "acl_moderation": (
        "Kick, Ban & Mute",
        "Performs routine moderation actions such as kick, temp/perm ban, and mute.",
    ),
    "acl_admin": (
        "Common Admin Commands",
        "Heal, teleport, godmode, item cleanup, and other staff commands.",
    ),
    "acl_broadcast": (
        "Global Screen Broadcast",
        "Shows broadcast text at the top of all or selected players' screens.",
    ),
    "acl_staffchat": (
        "Admin Chat Message",
        "Sends notifications into the in-game staff chat channel.",
    ),
    "acl_round_prefix": (
        "Round State & Actions (Subpaths)",
        "Start, restart, lock lobby, and other round-control sub-endpoints.",
    ),
    "acl_round_exact": (
        "Round Overview",
        "Queries current round status or sends basic round commands.",
    ),
    "acl_dummies": (
        "Dummy (NPC) Management",
        "Spawns, controls, or clears test dummy players.",
    ),
    "acl_map": (
        "Map Layout, Export & Facility Controls",
        "Provided by SLDataAPI.Module.Map (/control/map/*: layout/export/seed/status/facility); reads map layout/seed/status, write controls doors, elevators, and lights.",
    ),
    "acl_cassie": (
        "C.A.S.S.I.E. Announcement",
        "Triggers facility voice announcements with optional subtitles.",
    ),
    "acl_console": (
        "Server Console Command",
        "Executes raw server console commands directly. Disabled by default.",
    ),
    "acl_plugins_exact": (
        "Plugin List Query",
        "Lists currently loaded plugins. Disabled by default.",
    ),
    "acl_plugins_prefix": (
        "Plugin Management Subpaths",
        "Extended plugin management control routes. Disabled by default.",
    ),
    "acl_files": (
        "Restricted File Manager",
        "Hosted by SLDataAPI.Module.DangerZone; reads/writes files strictly inside the configured file_root (with chunked I/O). Disabled by default.",
    ),
    "acl_adapted": (
        "Adapted Plugin Actions",
        "Calls custom control actions registered by bridged third-party plugins. Disabled by default.",
    ),
    "acl_logs": (
        "Server Log Viewer",
        "Browses or searches server log files with pagination.",
    ),
    "acl_logs_status": (
        "Log Directory Status",
        "Shows file count, disk usage, and size warning status per log category.",
    ),
    "acl_reports": (
        "Player Reports",
        "Provided by SLDataAPI.Module.Reports (/control/reports): views pending in-game player reports and marks them handled.",
    ),
    "acl_audit_list": (
        "Control Audit Log",
        "Queries control_log.json to trace who called each endpoint and when.",
    ),
    "acl_voice_ws": (
        "Live Voice Stream Access",
        "Controls whether an API key may subscribe to live voice audio (voice:/ws).",
    ),
    "acl_voice_status": (
        "Voice Status Access",
        "Controls whether an API key may query voice listener and recording status.",
    ),
    "acl_ws_subscribe_events": (
        "Live Event Subscription",
        "Controls whether a WebSocket session may subscribe to round/kill/player events.",
    ),
    "danger_files": (
        "Arbitrary Server File Access",
        "Bypasses file_root to browse, upload, edit, or delete any file on the host.",
    ),
    "danger_terminal_exec": (
        "Remote Single Command Exec",
        "Runs a single OS command on the host and returns output. Extremely sensitive.",
    ),
    "danger_terminal_ws": (
        "Interactive Remote Terminal",
        "Opens a persistent interactive shell over WebSocket. Extremely sensitive.",
    ),
    "danger_plugins": (
        "Danger Zone Plugin Upload",
        "Uploads, replaces, or manages server plugin DLLs.",
    ),
    "danger_audit_query": (
        "Danger Zone Audit Query",
        "Searches Danger Zone operation and terminal command logs.",
    ),
    "danger_audit_export": (
        "Danger Zone Audit Export",
        "Exports Danger Zone audit log files for archival review.",
    ),
    "danger_recordings_stream": (
        "Voice Recording Stream Download",
        "Downloads saved voice recordings in chunks via Danger Zone.",
    ),
    "replay_danger_endpoints": (
        "Round Replay Endpoints",
        "Lists replays and downloads map/frame data or full .sldreplay.zip archives.",
    ),
    "ext_displaykit_internal": (
        "DisplayKit Screen HUD",
        "Renders HUD text in-process with no standalone HTTP endpoint.",
    ),
    "ext_webdav_outbound": (
        "WebDAV Auto-Upload",
        "Uploads finished round recordings outbound over HTTPS PUT.",
    ),
    "echo_ws": (
        "EchoExpress Live Voice Stream",
        "Standalone WebSocket audio stream for web panels or broadcast tools.",
    ),
    "echo_status": (
        "EchoExpress Service Status",
        "Queries listener count, recording state, and runtime settings.",
    ),
    "echo_health": (
        "EchoExpress Health Check",
        "Liveness probe endpoint for monitoring the standalone voice service.",
    ),
    "hitinf_get_stats": (
        "11-Part Hitbox Stats API",
        "Queries per-player and per-weapon hits across all 11 body parts.",
    ),
    "hitinf_plugins_view": (
        "HitINF Plugin Data View",
        "Reads live HitINF statistics through SLDataAPI's adapted plugin endpoint.",
    ),
    "hitinf_adapted_actions": (
        "HitINF Control Actions",
        "Calls HitINF actions through SLDataAPI; also requires /control/adapted/ ACL.",
    ),
}


def assert_en_text(name: str, text: str, allow_empty: bool = False):
    if not allow_empty and not text.strip():
        raise RuntimeError(f"Empty English translation for {name}")
    if CJK_RE.search(text):
        raise RuntimeError(f"Unexpected CJK characters in English translation for {name}: {text!r}")


def unescape_rust_str(s: str) -> str:
    return (
        s.replace(r"\\", "\x00")
        .replace(r'\"', '"')
        .replace(r"\n", "\n")
        .replace(r"\r", "\r")
        .replace(r"\t", "\t")
        .replace("\x00", "\\")
    )


def parse_endpoints_rs(text: str):
    m_order = re.search(
        r"pub const DEFAULT_CATALOG_ORDER\s*:\s*&\[\(&str,\s*bool\)\]\s*=\s*&\[(.*?)\];",
        text,
        re.S,
    )
    if not m_order:
        raise RuntimeError("DEFAULT_CATALOG_ORDER not found in endpoints.rs")
    catalog_order = []
    for k, b in re.findall(r'\("((?:[^"\\]|\\.)*)",\s*(true|false)\)', m_order.group(1)):
        catalog_order.append((unescape_rust_str(k), b == "true"))
    if len(catalog_order) != 26:
        raise RuntimeError(f"Expected 26 ACL catalog entries, got {len(catalog_order)}")

    m_duty = re.search(
        r"pub fn default_duty_grant\(key:\s*&str\)\s*->\s*Option<EndpointGrant>\s*\{(.*?)\n    \}",
        text,
        re.S,
    )
    if not m_duty:
        raise RuntimeError("default_duty_grant not found in endpoints.rs")
    duty_body = m_duty.group(1)
    duty_map = {}
    for arm_match in re.finditer(
        r"((?:\"[^\"]+\"\s*\|?\s*)+)=>\s*(EndpointGrant::ReadWrite\s*\{[^}]+\}|EndpointGrant::Allow\((?:true|false)\))",
        duty_body,
        re.S,
    ):
        keys_blob, grant_expr = arm_match.group(1), arm_match.group(2)
        if "Allow(true)" in grant_expr:
            perm = DUTY_READ_WRITE
        elif "read: true" in grant_expr and "write: true" in grant_expr:
            perm = DUTY_READ_WRITE
        elif "read: true" in grant_expr:
            perm = DUTY_READ
        else:
            perm = DUTY_DISABLED
        for k in re.findall(r'"((?:[^"\\]|\\.)*)"', keys_blob):
            duty_map[unescape_rust_str(k)] = perm

    m_cat = re.search(
        r"pub const ENDPOINT_CATALOG\s*:\s*&\[EndpointCatalogItem\]\s*=\s*&\[(.*?)\n\];",
        text,
        re.S,
    )
    if not m_cat:
        raise RuntimeError("ENDPOINT_CATALOG not found in endpoints.rs")
    cat_body = m_cat.group(1)
    routes = []
    for blk in re.findall(r"EndpointCatalogItem\s*\{(.*?)\n    \},", cat_body, re.S):
        def get_str(field_name: str) -> str:
            fm = re.search(rf'\b{field_name}:\s*"((?:[^"\\]|\\.)*)"', blk)
            if not fm:
                raise RuntimeError(f"Missing {field_name} in EndpointCatalogItem:\n{blk}")
            return unescape_rust_str(fm.group(1))

        def get_opt_str(field_name: str) -> str:
            fm = re.search(rf'\b{field_name}:\s*Some\("((?:[^"\\]|\\.)*)"\)', blk)
            return unescape_rust_str(fm.group(1)) if fm else ""

        m_tog = re.search(
            r'\bconfig_toggle:\s*Some\(\("([^"]+)",\s*"([^"]+)"\)\)', blk
        )
        toggle_file = m_tog.group(1) if m_tog else ""
        toggle_key = m_tog.group(2) if m_tog else ""

        m_danger = re.search(r"\bdanger:\s*(true|false)", blk)
        if not m_danger:
            raise RuntimeError(f"Missing danger in EndpointCatalogItem:\n{blk}")

        rid = get_str("id")
        cat_zh = get_str("category")
        auth_zh = get_str("auth_note")
        if rid not in ROUTE_EN:
            raise RuntimeError(f"Missing English translation for route id: {rid}")
        if cat_zh not in CATEGORY_EN:
            raise RuntimeError(f"Missing English translation for category: {cat_zh}")
        if auth_zh not in AUTH_NOTE_EN:
            raise RuntimeError(f"Missing English translation for auth_note: {auth_zh}")

        label_en, desc_en = ROUTE_EN[rid]
        cat_en = CATEGORY_EN[cat_zh]
        auth_en = AUTH_NOTE_EN[auth_zh]
        assert_en_text(f"route.{rid}.label", label_en)
        assert_en_text(f"route.{rid}.desc", desc_en)
        assert_en_text(f"route.{rid}.category", cat_en)
        assert_en_text(f"route.{rid}.auth_note", auth_en)

        routes.append(
            {
                "id": rid,
                "method": get_str("method"),
                "path": get_str("path"),
                "module_id": get_str("module_id"),
                "category": cat_zh,
                "category_en": cat_en,
                "label": get_str("label"),
                "label_en": label_en,
                "desc": get_str("desc"),
                "desc_en": desc_en,
                "auth_note": auth_zh,
                "auth_note_en": auth_en,
                "acl_key": get_opt_str("acl_key"),
                "toggle_file": toggle_file,
                "toggle_key": toggle_key,
                "danger": m_danger.group(1) == "true",
            }
        )

    if len(routes) != 46:
        raise RuntimeError(f"Expected 46 routes in ENDPOINT_CATALOG, got {len(routes)}")

    acl_lookup = {}
    for r in routes:
        if r["category"] == "控制面 ACL" and r["acl_key"]:
            acl_lookup[r["acl_key"]] = r

    acls = []
    duty_counts = {DUTY_DISABLED: 0, DUTY_READ: 0, DUTY_READ_WRITE: 0}
    for key, def_enabled in catalog_order:
        if key not in acl_lookup:
            raise RuntimeError(f"No ENDPOINT_CATALOG metadata item for ACL key {key}")
        meta = acl_lookup[key]
        perm = duty_map.get(key, DUTY_DISABLED)
        duty_counts[perm] += 1
        acls.append(
            {
                "key": key,
                "default_enabled": 1 if def_enabled else 0,
                "default_duty": perm,
                "danger": 1 if meta["danger"] else 0,
                "category": meta["category"],
                "category_en": meta["category_en"],
                "label": meta["label"],
                "label_en": meta["label_en"],
                "desc": meta["desc"],
                "desc_en": meta["desc_en"],
            }
        )

    if (
        duty_counts[DUTY_READ] != 5
        or duty_counts[DUTY_READ_WRITE] != 2
        or duty_counts[DUTY_DISABLED] != 19
    ):
        raise RuntimeError(f"Unexpected duty default counts: {duty_counts}")

    return acls, routes


def pack_cstr(buf: bytearray, s: str):
    buf.extend(s.encode("utf-8"))
    buf.append(0)


def value_to_default_str(ftype: str, val) -> str:
    if ftype == "bool":
        return "true" if bool(val) else "false"
    if ftype in ("list", "string_list"):
        if isinstance(val, list):
            return "\n".join(str(x) for x in val)
        return "" if val is None else str(val)
    if val is None:
        return ""
    return str(val)


def build_raw_stream(schema: dict, acls: list, routes: list):
    sections = []
    fields = []
    file_counts = {0: 0, 1: 0, 2: 0}

    for fobj in schema["files"]:
        fid = fobj["id"]
        if fid not in FILE_INDEX:
            raise RuntimeError(f"Unknown file id: {fid}")
        fidx = FILE_INDEX[fid]
        fmod = fobj.get("module") or ""
        for sobj in fobj.get("sections", []):
            sidx = len(sections)
            smod = sobj.get("module") or fmod
            stitle = sobj.get("title", "")
            skey = (fid, stitle)
            if skey not in SECTION_EN:
                raise RuntimeError(f"Missing English translation for section: {skey}")
            stitle_en = SECTION_EN[skey]
            assert_en_text(f"section.{fid}.{sidx}", stitle_en)
            sections.append(
                {
                    "file_idx": fidx,
                    "title": stitle,
                    "title_en": stitle_en,
                    "module_id": smod,
                }
            )
            for fld in sobj.get("fields", []):
                ft_str = fld["type"].lower()
                if ft_str not in TYPE_ENUM:
                    raise RuntimeError(f"Unsupported field type {ft_str} for {fld['key']}")
                fkey = (fid, fld["key"])
                if fkey not in FIELD_EN:
                    raise RuntimeError(f"Missing English translation for field: {fkey}")
                label_en, desc_en = FIELD_EN[fkey]
                ph_zh = fld.get("placeholder", "") or ""
                if ph_zh:
                    if fkey not in PLACEHOLDER_EN:
                        raise RuntimeError(f"Missing English placeholder for field: {fkey}")
                    ph_en = PLACEHOLDER_EN[fkey]
                    assert_en_text(f"field.{fid}.{fld['key']}.placeholder", ph_en)
                else:
                    ph_en = ""
                assert_en_text(f"field.{fid}.{fld['key']}.label", label_en)
                assert_en_text(f"field.{fid}.{fld['key']}.desc", desc_en)

                flags = 0
                has_min = "min" in fld and fld["min"] is not None
                has_max = "max" in fld and fld["max"] is not None
                if has_min:
                    flags |= 1 << 0
                if has_max:
                    flags |= 1 << 1
                if fld.get("restart"):
                    flags |= 1 << 2
                if fld.get("only15"):
                    flags |= 1 << 3
                if fld.get("danger"):
                    flags |= 1 << 4
                if fld.get("deprecated"):
                    flags |= 1 << 5
                if fld.get("bytes"):
                    flags |= 1 << 6

                min_val = int(fld["min"]) if has_min else 0
                max_val = int(fld["max"]) if has_max else 0
                options = [str(o) for o in fld.get("options", [])]
                if len(options) > 8:
                    raise RuntimeError(f"Too many options ({len(options)}) for {fld['key']}")

                eff_mod = fld.get("module") or smod
                fields.append(
                    {
                        "file_idx": fidx,
                        "section_idx": sidx,
                        "field_type": TYPE_ENUM[ft_str],
                        "flags": flags,
                        "min_val": min_val,
                        "max_val": max_val,
                        "key": fld["key"],
                        "default_val": value_to_default_str(ft_str, fld.get("value")),
                        "label": fld.get("label", ""),
                        "label_en": label_en,
                        "desc": fld.get("desc", ""),
                        "desc_en": desc_en,
                        "placeholder": ph_zh,
                        "placeholder_en": ph_en,
                        "module_id": eff_mod,
                        "options": options,
                    }
                )
                file_counts[fidx] += 1

    if file_counts[0] != 74 or file_counts[1] != 18 or file_counts[2] != 14:
        raise RuntimeError(f"Unexpected field counts per file: {file_counts}")
    if len(fields) != 106:
        raise RuntimeError(f"Expected 106 fields, got {len(fields)}")

    modules = []
    for mobj in schema["modules"]:
        mid = mobj["id"]
        if mid not in MODULE_EN:
            raise RuntimeError(f"Missing English translation for module: {mid}")
        cfg_en, desc_en = MODULE_EN[mid]
        assert_en_text(f"module.{mid}.config_path", cfg_en)
        assert_en_text(f"module.{mid}.desc", desc_en)
        modules.append(
            {
                "is_submodule": 1 if mobj.get("kind") == "submodule" else 0,
                "id": mid,
                "name": mobj["name"],
                "short": mobj["short"],
                "asset_prefix": mobj["asset_prefix"],
                "repo": mobj["repo"],
                "config_path": mobj.get("config_path", ""),
                "config_path_en": cfg_en,
                "desc": mobj.get("desc", ""),
                "desc_en": desc_en,
            }
        )
    if len(modules) != 9:
        raise RuntimeError(f"Expected 9 modules, got {len(modules)}")

    acl_index = {a["key"]: i for i, a in enumerate(acls)}

    buf = bytearray()
    buf.extend(
        struct.pack(
            "<HHHHH",
            len(fields),
            len(modules),
            len(acls),
            len(routes),
            len(sections),
        )
    )

    # Pass 1: ZH data (keeps ZH strings clustered for LZSS window efficiency)
    for sec in sections:
        buf.append(sec["file_idx"])
        pack_cstr(buf, sec["title"])
        pack_cstr(buf, sec["module_id"])

    for fld in fields:
        buf.extend(
            struct.pack(
                "<BBBBqqB",
                fld["file_idx"],
                fld["section_idx"],
                fld["field_type"],
                fld["flags"],
                fld["min_val"],
                fld["max_val"],
                len(fld["options"]),
            )
        )
        pack_cstr(buf, fld["key"])
        pack_cstr(buf, fld["default_val"])
        pack_cstr(buf, fld["label"])
        pack_cstr(buf, fld["desc"])
        pack_cstr(buf, fld["placeholder"])
        pack_cstr(buf, fld["module_id"])
        for opt in fld["options"]:
            pack_cstr(buf, opt)

    for mod in modules:
        buf.append(mod["is_submodule"])
        pack_cstr(buf, mod["id"])
        pack_cstr(buf, mod["name"])
        pack_cstr(buf, mod["short"])
        pack_cstr(buf, mod["asset_prefix"])
        pack_cstr(buf, mod["repo"])
        pack_cstr(buf, mod["config_path"])
        pack_cstr(buf, mod["desc"])

    for acl in acls:
        buf.extend(
            struct.pack(
                "<BBB",
                acl["default_enabled"],
                acl["default_duty"],
                acl["danger"],
            )
        )
        pack_cstr(buf, acl["key"])
        pack_cstr(buf, acl["category"])
        pack_cstr(buf, acl["label"])
        pack_cstr(buf, acl["desc"])

    for r in routes:
        aidx = acl_index.get(r["acl_key"], -1) if r["acl_key"] else -1
        tfile = FILE_INDEX.get(r["toggle_file"], -1) if r["toggle_file"] else -1
        buf.extend(struct.pack("<Bbb", 1 if r["danger"] else 0, aidx, tfile))
        pack_cstr(buf, r["id"])
        pack_cstr(buf, r["method"])
        pack_cstr(buf, r["path"])
        pack_cstr(buf, r["module_id"])
        pack_cstr(buf, r["category"])
        pack_cstr(buf, r["label"])
        pack_cstr(buf, r["desc"])
        pack_cstr(buf, r["auth_note"])
        pack_cstr(buf, r["toggle_key"])

    # Pass 2: EN strings clustered together for optimal LZSS compression
    for sec in sections:
        pack_cstr(buf, sec["title_en"])

    for fld in fields:
        pack_cstr(buf, fld["label_en"])
        pack_cstr(buf, fld["desc_en"])
        pack_cstr(buf, fld["placeholder_en"])

    for mod in modules:
        pack_cstr(buf, mod["config_path_en"])
        pack_cstr(buf, mod["desc_en"])

    for acl in acls:
        pack_cstr(buf, acl["category_en"])
        pack_cstr(buf, acl["label_en"])
        pack_cstr(buf, acl["desc_en"])

    for r in routes:
        pack_cstr(buf, r["category_en"])
        pack_cstr(buf, r["label_en"])
        pack_cstr(buf, r["desc_en"])
        pack_cstr(buf, r["auth_note_en"])

    return bytes(buf), len(fields), len(modules), len(acls), len(routes), len(sections)


def lzss_compress_optimal(data: bytes) -> bytes:
    """LZSS compressor with 3-byte hash chains + lazy matching (window 4096, len 3..18)."""
    n = len(data)
    win = 4096
    max_len = 18
    head = {}
    prev = [-1] * n

    def add_pos(p: int):
        if p + 3 <= n:
            key = data[p : p + 3]
            prev[p] = head.get(key, -1)
            head[key] = p

    def find_best(p: int):
        if p + 3 > n:
            return 0, 0
        key = data[p : p + 3]
        cand = head.get(key, -1)
        limit = max(0, p - win)
        mlen = min(max_len, n - p)
        best_l = 0
        best_d = 0
        steps = 0
        while cand >= limit and steps < 512:
            if data[cand + best_l] == data[p + best_l] if best_l < mlen else True:
                l = 0
                while l < mlen and data[cand + l] == data[p + l]:
                    l += 1
                if l >= 3 and l > best_l:
                    best_l = l
                    best_d = p - cand
                    if best_l == mlen:
                        break
            cand = prev[cand]
            steps += 1
        return best_l, best_d

    out = bytearray()
    sp = 0
    while sp < n:
        flag_pos = len(out)
        out.append(0)
        flags = 0
        for b in range(8):
            if sp >= n:
                break
            bl, bd = find_best(sp)
            if 3 <= bl < max_len and sp + 1 < n:
                add_pos(sp)
                nl, _ = find_best(sp + 1)
                if nl > bl + 1:
                    out.append(data[sp])
                    sp += 1
                    continue
                d = bd - 1
                out.append(d & 0xFF)
                out.append(((d >> 4) & 0xF0) | ((bl - 3) & 0x0F))
                flags |= 1 << b
                for k in range(1, bl):
                    add_pos(sp + k)
                sp += bl
            elif bl >= 3:
                d = bd - 1
                out.append(d & 0xFF)
                out.append(((d >> 4) & 0xF0) | ((bl - 3) & 0x0F))
                flags |= 1 << b
                for k in range(bl):
                    add_pos(sp + k)
                sp += bl
            else:
                add_pos(sp)
                out.append(data[sp])
                sp += 1
        out[flag_pos] = flags
    return bytes(out)


def lzss_decompress_py(src: bytes, expected_len: int) -> bytes:
    out = bytearray()
    sp = 0
    n = len(src)
    while sp < n:
        flags = src[sp]
        sp += 1
        for b in range(8):
            if sp >= n:
                break
            if flags & (1 << b):
                lo = src[sp]
                hi = src[sp + 1]
                sp += 2
                dist = (((hi & 0xF0) << 4) | lo) + 1
                length = (hi & 0x0F) + 3
                for _ in range(length):
                    out.append(out[-dist])
            else:
                out.append(src[sp])
                sp += 1
    if len(out) != expected_len:
        raise RuntimeError(f"Decompressed size mismatch: {len(out)} != {expected_len}")
    return bytes(out)


def write_header(raw_len: int, comp: bytes):
    lines = [
        "/* Auto-generated by win32-gui/gen_metadata.py. Do not edit manually. */",
        "#ifndef SLDA_METADATA_GEN_H",
        "#define SLDA_METADATA_GEN_H",
        "",
        "#include <stdint.h>",
        "",
        f"#define METADATA_RAW_SIZE {raw_len}u",
        f"#define METADATA_COMPRESSED_SIZE {len(comp)}u",
        "",
        "static const uint8_t METADATA_COMPRESSED[METADATA_COMPRESSED_SIZE] = {",
    ]
    for i in range(0, len(comp), 16):
        chunk = ", ".join(f"0x{b:02X}" for b in comp[i : i + 16])
        lines.append(f"    {chunk},")
    lines.append("};")
    lines.append("")
    lines.append("#endif /* SLDA_METADATA_GEN_H */")
    lines.append("")
    OUT_HEADER_PATH.parent.mkdir(parents=True, exist_ok=True)
    OUT_HEADER_PATH.write_text("\n".join(lines), encoding="utf-8")


def main():
    schema = json.loads(SCHEMA_PATH.read_text(encoding="utf-8"))
    endpoints_rs = ENDPOINTS_RS_PATH.read_text(encoding="utf-8")
    acls, routes = parse_endpoints_rs(endpoints_rs)
    raw, nf, nm, na, nr, ns = build_raw_stream(schema, acls, routes)
    comp = lzss_compress_optimal(raw)
    check = lzss_decompress_py(comp, len(raw))
    if check != raw:
        raise RuntimeError("LZSS round-trip verification failed!")
    write_header(len(raw), comp)
    ratio = len(comp) * 100.0 / len(raw)
    print(
        f"Generated {OUT_HEADER_PATH.relative_to(ROOT)}: "
        f"{nf} fields (74+18+14), {nm} modules, {na} ACLs, {nr} routes, {ns} sections (zh-CN/en) | "
        f"raw={len(raw)} B, lzss={len(comp)} B ({ratio:.1f}%)"
    )


if __name__ == "__main__":
    sys.exit(main())
