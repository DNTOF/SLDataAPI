// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System.Collections.Generic;

namespace SLDataAPI;

/// <summary>
/// 插件配置。LabAPI 会在 Enable() 前自动加载：
///   %AppData%\SCP Secret Laboratory\LabAPI\configs\&lt;端口或 global&gt;\SLDataAPI\config.yml
/// 插件本身的启停由 LabAPI 的 properties.yml 管理（/control/plugins 端点可代写），这里不再提供 IsEnabled。
/// </summary>
public class Config
{
    public bool Debug { get; set; } = false;

    /// <summary>
    /// 开发者模式（默认 false）：
    ///  - 启动横幅在紧凑框之外追加完整细节（完整 TLS SHA-256 指纹、全部文件路径、各项限额，长值在框内自动换行，绝不截断）；
    ///  - 恢复控制通道逐连接 / 逐次断开的 INFO 日志（默认只输出聚合摘要）。
    /// 关闭时横幅只显示精简事实，长指纹与长路径整条省略（不是截断）。仅影响控制台日志与横幅，不改变任何接口行为。
    /// </summary>
    public bool DeveloperMode { get; set; } = false;

    /// <summary>
    /// 控制通道建立次数的聚合日志间隔（分钟，默认 5；0 = 关闭聚合摘要；钳制 1..1440）。
    /// 例如 <c>控制通道 5 分钟内建立 37 次，来自 1 个地址</c>。热重载立即生效。
    /// </summary>
    public int LogSummaryIntervalMinutes { get; set; } = 5;

    /// <summary>
    /// 相同告警（鉴权失败 / 危险区门控拒绝 / 端点未授权，按 来源 IP + 类别）的控制台限频窗口（秒，默认 60；
    /// ≤0 = 不限频；钳制 ≤86400）。窗口内重复的告警被抑制，窗口结束后的下一条附带"已抑制 N 条"。
    /// 审计文件不受影响，仍记录每一次请求。热重载立即生效。
    /// </summary>
    public int LogThrottleSeconds { get; set; } = 60;

    /// <summary>
    /// 接口输出语言：<c>zh-CN</c>（默认）或 <c>en</c>。
    /// 仅影响本插件生成的 HTTP / WebSocket 文本；游戏昵称、控制台回显、封禁 / 踢出原因等外部内容原样透传。
    /// 默认 <c>zh-CN</c> 时所有既有中文字段与文案保持不变；非法值回退 <c>zh-CN</c> 并在启动日志告警。
    /// 稳定 code 字段（role_code / team_code / phase_code / warhead_code / error.code）不随语言变化。
    /// </summary>
    public string Language { get; set; } = "zh-CN";

    /// <summary>
    /// 只读数据口（/get_sl_data、/get_hitbox_stats、/plugins/adapted 等）的共享口令。
    /// 出厂默认 <c>your_secret_token</c>、空、或未通过强度校验（长度≥8 且同时含大写/小写/数字/特殊符号）
    /// 时 Enable 会 fail-closed：不对外提供数据口；若控制面也未启用则不绑定 HTTP 端口。
    /// </summary>
    public string VerifyToken { get; set; } = "your_secret_token";
    public int HttpPort { get; set; } = 8081;
    public int PushIntervalSeconds { get; set; } = 8;

    /// <summary>
    /// 自签 TLS 模式（HTTP/WS 主端口与语音端口同端口嗅探：首字节 0x16 走 TLS，其它走明文）。
    /// <list type="bullet">
    /// <item><c>off</c>：不生成/加载证书，行为与引入 TLS 前完全一致；</item>
    /// <item><c>optional</c>（默认）：同端口同时接受 TLS 与明文；</item>
    /// <item><c>required</c>：明文 HTTP / 明文 WS（控制 + 语音）一律 426，<c>data.code = "tls_required"</c>。</item>
    /// </list>
    /// 证书 <c>sld_tls.pfx</c> 与随机口令 <c>sld_tls.pwd</c> 首次启动时生成于本配置目录（RSA-2048 / SHA-256 / 约 10 年，CN=SLDataAPI）；
    /// 客户端应按启动横幅或 <c>sldataapi cert show</c> 给出的 SHA-256 指纹固定（pin）证书。非法值按 optional 处理并告警。
    /// </summary>
    public string TlsMode { get; set; } = "optional";

    // ================== 控制接口（v2.1 推出；v2.5.0 WebSocket 长连接化，代号 Yagami Light；v2.6.0 推出 API Key 双轨鉴权，代号 PEAK） ==================

    /// <summary>
    /// 是否启用控制接口（/control/*）。默认关闭。
    /// 关闭时，无论 ControlToken 是否配置，所有 /control/* 请求一律 404。
    /// </summary>
    public bool ControlEnabled { get; set; } = false;

    /// <summary>
    /// [已废弃 v2.6.0，代号 PEAK] 旧版控制接口万能 token。若仍配置会在启动时警告并忽略，鉴权改走 apikey.config。
    /// </summary>
    public string ControlToken { get; set; } = "";

    /// <summary>
    /// 控制接口的传输方式（二选一，硬互斥）：
    /// - "http"（默认）：仅 HTTP POST /control/*（WS 握手被拒，带协商信号）。
    /// - "ws"：仅 WebSocket 长连接（HTTP /control/* 返回 404，带协商信号）。
    /// 设计考量：不设双通道默认值——选了 ws 就不该留着 HTTP 刷包面，选了 http 就不开放 WS；
    /// 始终只有一条控制通路。WS 升级地址为 /control（或别名 /ws/control），
    /// call 信封里的 path 仍是 /control/*。
    /// 只读数据接口 /get_sl_data 不受影响（始终走 HTTP）。非法值启动时按 http 处理并在日志警告。
    /// </summary>
    public string ControlTransport { get; set; } = "http";

    /// <summary>
    /// 单个 API Key 在 <c>/ws/control</c>（含别名 <c>/control</c>）上允许同时保持的最大并发 WebSocket 会话数，默认 8
    /// （≤0 取默认值，钳制范围 1..32）。全局连接池为 <c>root</c> 权限 Key 预留专属名额；池满时优先淘汰最旧的低权限会话
    /// （以关闭码 1013 断开并说明原因），无可淘汰对象时拒绝新连接。热重载立即生效。
    /// </summary>
    public int WsControlMaxSessionsPerKey { get; set; } = 8;

    /// <summary>
    /// 5 分钟滑动窗口内同一非环回 IP 的鉴权拒绝自动封禁阈值（含普通鉴权失败与 <c>auth_locked</c> 锁定期间的继续请求）。
    /// 默认 40；0 或负数 = 关闭自动封禁；上限钳制 100000。触发后立即永久封禁并落盘 <c>ip-bans.json</c>
    /// （环回地址 127.0.0.0/8、::1、::ffff:127.x.x.x、localhost 与命中 <see cref="TrustedProxies"/> 的地址永不封禁），
    /// IPv4 按完整地址计数，IPv6 按 <c>/64</c> 前缀聚合计数，仅可通过本地控制台
    /// <c>sldataapi ipban unban/clear</c> 解封。热重载立即生效。
    /// </summary>
    public int AuthBanThreshold { get; set; } = 40;

    /// <summary>
    /// 可信反向代理列表（支持单个 IPv4/IPv6 或 CIDR 网段，如 <c>127.0.0.1</c>、<c>10.0.0.0/8</c>、<c>2001:db8::/32</c>；默认空列表）。
    /// 仅当 TCP 直连来源 IP 命中本列表时，才解析 <c>X-Forwarded-For</c> 并从最右侧向左取第一个不属于可信代理的地址作为客户端 IP；
    /// 未命中时一律忽略 <c>X-Forwarded-For</c> 并直接使用 TCP 来源 IP。命中本列表的可信代理本身永不被鉴权锁定或自动封禁。
    /// 注意：本配置仅用于客户端 IP 识别，不放宽危险区对 SLDataAPI 原生 TLS 的要求。热重载立即生效。
    /// </summary>
    public List<string> TrustedProxies { get; set; } = new List<string>();

    /// <summary>
    /// 是否检查 GitHub Releases 上的新版本（启动 + 周期共用同一通道）。
    /// 默认开启，与既有启动检查一致；关闭则启动与 72h 静默复查都不跑。
    /// </summary>
    public bool AutoUpdateCheck { get; set; } = true;

    /// <summary>
    /// 检测到新版本时是否自动下载并替换插件 DLL（覆盖后下次重启游戏服务器生效，旧版备份为 .bak）。
    /// 校验：下载文件必须是合法程序集、名称一致；当前程序集未签名则拒绝自动安装；
    /// 已签名时要求新文件公钥令牌与当前一致（防篡改）。
    /// 稳定版策略：只自动接受稳定版——预发布版本（GitHub prerelease/draft 标记，
    /// 或 tag 含 beta/alpha/rc/preview/dev 等标识）不会自动下载。
    /// 关闭时仅日志提示，需手动更新。启动检查、周期检查与 15.0 兼容自愈逻辑共用本开关。
    /// </summary>
    public bool AutoUpdateInstall { get; set; } = true;

    /// <summary>
    /// 【15.0 兼容自愈专用】当 <see cref="AutoUpdateInstall"/> 开启且检测到当前构建与 SCP:SL 15.0 运行时不兼容时，
    /// 是否允许兼容自愈通道安装 GitHub 上的预发布（prerelease）兼容构建。
    /// 默认 <c>false</c>（仅安装正式版）；关闭时若仅有预发布兼容构建，仅打告警提示手动下载或显式开启本项。
    /// 常规周期/启动更新检查仍严格保持仅正式版策略，不受本项影响。
    /// </summary>
    public bool AutoUpdateCompatAllowPrerelease { get; set; } = false;

    /// <summary>
    /// 两次更新检查的最小间隔（小时）。启动与周期复查共用：距上次检查不足则跳过，
    /// 避免频繁重启打 GitHub。默认 72。0 或负数 = 仅 Enable 时检查一次（旧行为），不排周期。
    /// 仅当 <see cref="AutoUpdateCheck"/> 为 true 时生效。
    /// </summary>
    public int AutoUpdateCheckIntervalHours { get; set; } = 72;

    /// <summary>
    /// 文件管理端点（/control/files/*）的根目录（绝对路径）。
    /// 留空 = 禁用文件端点（默认）。建议指向服务器的 SCPSL_Data 目录或某个只读配置目录；
    /// 所有文件操作都会被限制在该目录内（防路径穿越）。
    /// </summary>
    public string FileRoot { get; set; } = "";

    /// <summary>
    /// 服务器日志目录（/control/logs 读取用）。留空 = 自动探测，
    /// 探测顺序：%AppData%/SCP Secret Laboratory/ServerLogs（含端口子目录）→ SCPSL_Data/Logs。
    /// </summary>
    public string LogDirectory { get; set; } = "";

    // ================== 语音转发（v2.3 推出，代号 SPY） ==================

    /// <summary>
    /// 是否启用游戏内语音转发（WebSocket 实时语音流）。默认关闭。
    /// 启用时 WebUI 可实时收听服务器内所有语音（近距离/对讲机/Intercom 等全部频道）。
    /// </summary>
    public bool VoiceEnabled { get; set; } = false;

    /// <summary>
    /// 语音转发 WebSocket 服务的监听端口（独立于 HttpPort，默认 8082）。
    /// </summary>
    public int VoicePort { get; set; } = 8082;

    // ================== 语音录音取证（v2.5.1 推出，代号 Yagami Light；v2.5.2 连续拼接音质修复，代号 Bay of Pigs Invasion；
    //    v2.5.3 时间轴按频道对齐，代号 Bay of Pigs Invasion / Apollo 11's Tapes；v2.5.3-Patch 稳定性加固，代号 FI-STM） ==================

    /// <summary>
    /// 是否自动保存每局游戏的语音录音：按说话人分轨的原始语音 WAV（48kHz/16bit/单声道，&lt;base&gt;.player_&lt;track_id&gt;.wav）
    /// + 说话人时间轴与状态快照索引（&lt;base&gt;.speakers.json）+ 时间轴日志（&lt;base&gt;.timeline.log）。
    /// 用于游戏不公平问题的取证。需要 voice_enabled=true（复用语音解码管线）。
    /// </summary>
    public bool VoiceRecordEnabled { get; set; } = false;

    /// <summary>
    /// 最多保留多少局游戏的录音（按最近时间排序，超出自动删除最旧的整局文件）。
    /// 0 或负数 = 不清理（注意磁盘占用）。
    /// </summary>
    public int VoiceRecordMaxRounds { get; set; } = 10;

    /// <summary>
    /// 录音保存目录（绝对路径）。留空 = 默认
    /// %AppData%/SCP Secret Laboratory/SLDataAPI/VoiceRecords。
    /// </summary>
    public string VoiceRecordDir { get; set; } = "";

    /// <summary>
    /// 录音目录（VoiceRecords，递归统计全部文件）总字节数告警阈值，默认 2147483648（2 GiB）；0 或负数 = 关闭告警。
    /// 达到或超过阈值时仅在状态跃迁时输出一次 WARN 日志并向已鉴权 /ws/control 客户端推送 <c>recordings.size_warning</c> 事件，
    /// 回落至阈值以下时输出一条 INFO 并推送恢复事件。热重载立即生效。
    /// </summary>
    public long VoiceRecordWarnTotalBytes { get; set; } = 2147483648L;

    // ================== 语音 zip WebDAV 自动上传（v2.6.0 PEAK，默认关闭；仅 https://） ==================

    /// <summary>
    /// 每局录音 zip 定稿后是否自动 PUT 到 WebDAV。默认关闭——不影响既有行为。
    /// 启用但 URL 无效时启动 Warn 一次后本会话跳过。
    /// </summary>
    public bool WebdavUploadEnabled { get; set; } = false;

    /// <summary>
    /// WebDAV 目标：目录 URL（自动追加文件名），或含 <c>{filename}</c> / <c>{file}</c> 的完整模板。
    /// 必须是 https:// 绝对地址（明文 http:// 会被拒绝，以免 Basic Auth 密码走明文）。
    /// 不改变插件自身的 HTTP 数据/控制端口。
    /// </summary>
    public string WebdavUrl { get; set; } = "";

    /// <summary>WebDAV Basic Auth 用户名。可空（匿名）。</summary>
    public string WebdavUsername { get; set; } = "";

    /// <summary>WebDAV Basic Auth 密码。可空。日志永不输出此值或 Authorization 头。</summary>
    public string WebdavPassword { get; set; } = "";

    /// <summary>
    /// 远程目录前缀（拼在 webdav_url 与文件名之间）。模板 URL 模式下忽略。
    /// 含 <c>..</c> 的段会被丢弃。
    /// </summary>
    public string WebdavRemotePathPrefix { get; set; } = "";

    /// <summary>单次 PUT 超时（秒），默认 30。</summary>
    public int WebdavTimeoutSeconds { get; set; } = 30;

    /// <summary>首次失败后的最多重试次数（总尝试 = 1 + 本值），默认 5。网络 / 5xx / 408 / 429 / 超时才重试。</summary>
    public int WebdavMaxRetries { get; set; } = 5;

    /// <summary>重试基础间隔（秒），按失败次数指数退避（上限 600s）。默认 15。</summary>
    public int WebdavRetryIntervalSeconds { get; set; } = 15;

    // ================== 举报功能（v2.5.4 推出，代号 GIS,GNSS,RS!：SSS UI + 平台端点） ==================

    /// <summary>
    /// 是否启用举报功能（默认关闭）：玩家在 Esc → 服务器设置 面板中
    /// 下拉选择在线玩家、填写原因、长按按钮提交举报；
    /// 平台端通过 /control/reports 端点读取未处理记录并标记已处理。
    /// </summary>
    public bool ReportEnabled { get; set; } = false;

    /// <summary>
    /// 举报记录最大条数。超出后自动删除最旧的已处理记录；
    /// 未处理记录不删除，若全部未处理则在 LocalAdmin 输出 WARN 提示。
    /// </summary>
    public int ReportMaxRecords { get; set; } = 50;

    /// <summary>限流窗口内（report_rate_window_minutes 分钟）每人最多提交举报次数。</summary>
    public int ReportRateLimit { get; set; } = 5;

    /// <summary>举报限流窗口（分钟），默认 30（半小时）。</summary>
    public int ReportRateWindowMinutes { get; set; } = 30;

    // ================== 控制操作审计日志（v2.5.5-preview 推出，代号 Everest C1） ==================
// ================== 适配插件端点发现：v2.5.5 正式引入（代号 Nexus） ==================

    /// <summary>
    /// 是否记录远程控制的主动侵入性操作（命令执行、玩家管理、回合/播报/核弹/波次控制、
    /// 门/电梯/灯光、举报处理、插件启停、封禁、文件写入等）。
    /// 写入插件配置目录 control_log.json：记录时间 + 调用方 Key id + 远端 IP（仅 root 可见）+ 端点 + 脱敏请求体 + 结果，
    /// 用于管理层问题追责。只读/自动化流程（数据查询、地图布局/导出、日志读取等）不记录。
    /// 默认开启——审计日志不暴露攻击面，默认开启才有追责意义。
    /// </summary>
    public bool ControlLogEnabled { get; set; } = true;

    /// <summary>控制日志最大条数，超出自动删除最旧条目（0/负数 = 不清理）。</summary>
    public int ControlLogMaxRecords { get; set; } = 500;

    /// <summary>
    /// 创建 API Key 后是否在 Windows 上后台尽力复制明文到剪贴板。默认关闭。
    /// 开启也不影响命令 response（始终只回一次性文件路径，不含明文）。
    /// </summary>
    public bool ApikeyCopyToClipboard { get; set; } = false;

    // ================== 扩展功能开关（默认开启；可在 config.yml 中关闭） ==================

    /// <summary>
    /// 适配插件写操作：允许第三方插件经 PluginEndpointRegistry.TryRegisterActions 注册写/动作路由，
    /// 通过控制面 POST /control/adapted/&lt;plugin_id&gt;/&lt;action&gt;（HTTP 或 WS call，随 control_transport）调用。
    /// 鉴权走 API Key；ACL 默认拒绝（/control/adapted/ 不随 admin/all_control_true 授予，需 endpoints_override 显式放开）；
    /// 每次调用都写入 control_log 审计。关闭时端点一律 404，discovery 不列出 actions。默认 true。
    /// </summary>
    public bool AdaptedPluginActions { get; set; } = true;

    /// <summary>
    /// FileRoot 的 WS 适配：开启 /control/files/stat、/control/files/read_chunk、/control/files/write_chunk
    /// （分块 + sha256 校验，突破 WS 单消息 256KB / HTTP 请求体 64KB 对 files/read|write 的限制）。
    /// 与 files/list|read|write 共用同一套鉴权、ACL（/control/files/ 默认拒绝）、路径沙箱与审计。
    /// 仍需配置 file_root。关闭时上述新端点一律 404。默认 true。
    /// </summary>
    public bool FileRootWs { get; set; } = true;

    /// <summary>
    /// 回合移动回放录制（独立于语音录音）。
    /// 开启后每局按 200 ms 采样玩家坐标/朝向/房间（5000 ms 关键帧 + 增量帧），回合结束在后台打包为
    /// <c>replay_round_&lt;局号&gt;_&lt;开始时间&gt;.sldreplay.zip</c> 存放于与 <c>VoiceRecords</c> 同级的 <c>Replays</c> 目录。
    /// 读取回放需额外开启 <c>danger_zone_enabled</c> + <c>danger_replays_enabled</c>（仅 root Key + 原生 TLS）。
    /// </summary>
    public bool RoundReplay { get; set; } = true;

    /// <summary>
    /// 回合移动回放最多保留局数，默认 5（≤0 取默认值，钳制范围 1..50）。
    /// 新一局定稿后按局基础名分组删除最旧的已定稿回放。
    /// </summary>
    public int ReplayMaxRounds { get; set; } = 5;

    /// <summary>
    /// 单局回放未压缩 <c>frames.jsonl</c> 最大字节数，默认 33554432（32 MiB；≤0 取默认值，钳制范围 1 MiB..512 MiB）。
    /// 达到上限后停止继续写入帧，在 <c>map.json</c> 标记 <c>truncated: true</c> 并记录一次警告日志。
    /// </summary>
    public long ReplayMaxFrameBytes { get; set; } = 33554432L;

    // ================== 危险区（默认关闭；仅限 root API Key + SLDataAPI 原生 TLS） ==================

    /// <summary>
    /// 是否启用危险区（/control/danger/*，包含无沙箱全文件系统、全量审计检索/导出、以及远程系统终端
    /// POST /control/danger/terminal/exec 与 WSS GET /control/danger/terminal/ws）。默认关闭。
    /// 开启后仅接受唯一 root API Key 且必须通过 SLDataAPI 自身原生 TLS 连接（不接受明文或反向代理终止 TLS）。
    /// 远程终端以游戏服务器进程当前的操作系统权限运行（无权限限制）；非必要请保持 false。
    /// </summary>
    public bool DangerZoneEnabled { get; set; } = false;

    /// <summary>危险区文件子开关（默认 false；仅在 danger_zone_enabled=true 时有意义）。关闭时 /control/danger/files/* 返回 404 danger_files_disabled。</summary>
    public bool DangerFilesEnabled { get; set; } = false;

    /// <summary>危险区终端子开关（默认 false；仅在 danger_zone_enabled=true 时有意义）。关闭时 /control/danger/terminal/* 返回 404 danger_terminal_disabled。</summary>
    public bool DangerTerminalEnabled { get; set; } = false;

    /// <summary>危险区录音子开关（默认 false；仅在 danger_zone_enabled=true 时有意义）。关闭时 /control/danger/recordings/* 返回 404 danger_recordings_disabled。</summary>
    public bool DangerRecordingsEnabled { get; set; } = false;

    /// <summary>危险区插件管理子开关（默认 false；仅在 danger_zone_enabled=true 时有意义）。关闭时 /control/danger/plugins/* 返回 404 danger_plugins_disabled。</summary>
    public bool DangerPluginsEnabled { get; set; } = false;

    /// <summary>危险区回放子开关（默认 false；仅在 danger_zone_enabled=true 时有意义）。关闭时 /control/danger/replays/* 返回 404 danger_replays_disabled。</summary>
    public bool DangerReplaysEnabled { get; set; } = false;

    /// <summary>
    /// 远程终端使用的 Shell 可执行文件。留空 = 按操作系统自动选择默认值
    /// （Windows 默认 <c>cmd.exe</c>，也可填 <c>powershell</c>；Linux 优先 <c>/bin/bash</c>，不存在则回退 <c>/bin/sh</c>）。
    /// </summary>
    public string TerminalShell { get; set; } = "";

    /// <summary>
    /// 终端子进程标准流（stdout / stderr / stdin）的编码，默认 <c>auto</c>：
    /// Windows 下取系统 OEM 代码页（中文系统为 936/GBK，cmd.exe 与 powershell.exe 重定向到管道时都按它输出），
    /// 其它平台为 UTF-8。可显式设为 <c>utf-8</c> / <c>oem</c> / <c>ansi</c> / 代码页数字（如 <c>936</c>）/ 名称（如 <c>gbk</c>）。
    /// 无法识别时回退 UTF-8 并在日志告警。适用于 <c>exec</c> 与终端 WebSocket；热重载后新开的会话生效。
    /// </summary>
    public string TerminalEncoding { get; set; } = "auto";

    /// <summary>
    /// 远程终端子进程的工作目录。留空 = 游戏服务器当前工作目录。
    /// </summary>
    public string TerminalWorkingDirectory { get; set; } = "";

    /// <summary>
    /// 单次命令执行（POST /control/danger/terminal/exec）的最大超时秒数，默认 30。
    /// 请求体传入的超时不能超过此上限；超时后强制终止整棵子进程树。
    /// </summary>
    public int TerminalExecTimeoutSeconds { get; set; } = 30;

    /// <summary>
    /// 交互式终端会话（WSS GET /control/danger/terminal/ws）的空闲超时秒数，默认 300（5 分钟）。
    /// 超过该时间无终端输入则自动终止子进程树并断开连接。
    /// </summary>
    public int TerminalIdleTimeoutSeconds { get; set; } = 300;

    /// <summary>
    /// 交互式终端单次会话的最长存活秒数，默认 1800（30 分钟）。到期强制终止子进程树并断开连接。
    /// </summary>
    public int TerminalMaxSessionSeconds { get; set; } = 1800;

    /// <summary>
    /// 同时允许运行的最大远程终端进程总数（单次 exec 与交互式 WS 会话共用），默认 2。超出返回 429 too_many_requests。
    /// </summary>
    public int TerminalMaxSessions { get; set; } = 2;

    /// <summary>
    /// 单次 exec 响应或单个交互式会话累计输出字节上限（UTF-8），默认 1048576（1 MiB）。
    /// 超出部分将被截断并标记 <c>truncated: true</c>；交互式 WS 会话在发送最终截断帧后自动终止进程树并以 <c>output_limit</c> 关闭。
    /// </summary>
    public int TerminalMaxOutputBytes { get; set; } = 1048576;

    /// <summary>
    /// 远程终端专用追加式审计日志路径（JSON Lines 格式）。
    /// 留空 = 插件配置目录下的 <c>terminal-audit.log</c>；相对路径按插件配置目录解析。
    /// </summary>
    public string TerminalAuditLog { get; set; } = "";

    /// <summary>
    /// 危险区调用专用追加式审计日志路径（JSON Lines 格式）。
    /// 留空 = 插件配置目录下的 <c>danger-audit.log</c>；相对路径按插件配置目录解析。
    /// </summary>
    public string DangerAuditLog { get; set; } = "";

    /// <summary>
    /// 危险区审计日志保留的最大记录条数，默认 100000（≤0 取默认值，最大钳制到 10000000）。
    /// 写入计数超过上限 10% 以上时原子重写并保留最新的上限条记录。
    /// </summary>
    public int DangerAuditMaxRecords { get; set; } = 100000;

    /// <summary>
    /// 危险区整文件读写（<c>/control/danger/files/read</c> 与 <c>write</c>）单次允许的最大文件字节数，
    /// 默认 8388608（8 MiB；≤0 取默认值，钳制范围 1024..268435456）。超出返回 413 <c>danger_file_too_large</c>。
    /// </summary>
    public long DangerMaxWholeFileBytes { get; set; } = 8388608L;

    /// <summary>
    /// 危险区分块读写（<c>/control/danger/files/read_chunk</c> 与 <c>write_chunk</c>）单块允许的最大原始字节数，
    /// 默认 4194304（4 MiB；≤0 取默认值，钳制范围 1024..67108864）。超出返回 413 <c>danger_chunk_too_large</c>。
    /// </summary>
    public long DangerMaxChunkBytes { get; set; } = 4194304L;

    /// <summary>
    /// 危险区文件写入（<c>/control/danger/files/write</c> 与 <c>write_chunk</c>）HTTP 请求体最大字节数，
    /// 默认 16777216（16 MiB；≤0 取默认值，钳制范围 65536..536870912）。超出在读体前返回 413 <c>payload_too_large</c>。
    /// </summary>
    public long DangerMaxBodyBytes { get; set; } = 16777216L;

    /// <summary>
    /// 危险区录音分块读取（<c>/control/danger/recordings/read_chunk</c>）单块允许的最大原始字节数，
    /// 默认 4194304（4 MiB；≤0 取默认值，钳制范围 65536..16777216）。超出返回 413 <c>danger_chunk_too_large</c>。
    /// </summary>
    public long DangerRecordingChunkBytes { get; set; } = 4194304L;

    /// <summary>
    /// 危险区插件分块上传（<c>/control/danger/plugins/upload_chunk</c>）允许的单个插件 DLL 最大总字节数，
    /// 默认 16777216（16 MiB；≤0 取默认值，钳制范围 65536..67108864）。超出返回 413 <c>plugin_too_large</c>。
    /// </summary>
    public long DangerPluginMaxBytes { get; set; } = 16777216L;

    /// <summary>
    /// 危险区可续传分块上传遗弃的 <c>.sldpart</c> 临时文件最大保留小时数（按最后写入时间判定），
    /// 默认 24（≤0 取默认值，钳制范围 1..8760）。仅追踪并清理本插件在 <c>danger-upload-index.json</c> 中登记的 part 文件。
    /// </summary>
    public long DangerUploadPartMaxAgeHours { get; set; } = 24L;

    // ================== 日志空间使用告警（按分类分别计算） ==================

    /// <summary>单分类日志总字节数告警阈值（严格超过触发 <c>too_large</c> / <c>logs_too_large</c>），默认 1 GiB。</summary>
    public long LogWarnTotalBytes { get; set; } = 1073741824L;

    /// <summary>单分类单个日志文件字节数告警阈值（严格超过触发 <c>file_too_large</c> / <c>logs_file_too_large</c>），默认 100 MiB。</summary>
    public long LogWarnFileBytes { get; set; } = 104857600L;

    /// <summary>单分类日志文件数告警阈值（严格超过触发 <c>too_many_files</c> / <c>logs_too_many_files</c>），默认 1000。</summary>
    public int LogWarnFileCount { get; set; } = 1000;

    // ================== 命中部位统计（GET /get_hitbox_stats 与 /get_sl_data.hitbox_summary） ==================

    /// <summary>
    /// 是否启用枪械命中部位统计（默认 true）。
    /// 开启后采集每局人类受击的原生粗分区（head / body / limb）及细分区提示（head / chest / stomach / left_upper_arm / left_forearm / right_upper_arm / right_forearm / left_thigh / left_calf / right_thigh / right_calf），
    /// 并经只读数据口 <c>GET /get_hitbox_stats</c> 与 <c>/get_sl_data.hitbox_summary</c> 输出；
    /// 关闭时 Harmony 前置与受击监听均为空操作，接口返回 <c>enabled: false</c> 与空汇总。支持热重载立即生效。
    /// </summary>
    public bool HitboxStatsEnabled { get; set; } = true;

    /// <summary>
    /// 【仅 SCP:SL 15.0 / LabAPI 1.2】是否改用 LabAPI 1.2 原生 <c>PlayerEvents.HitregApplyingDamage</c>
    /// 事件作为枪械命中细分区采集路径（默认 false，保持既有的 Harmony 前置补丁路径不变）。
    /// 开启后 15.0 下无需依赖 Harmony 补丁即可按命中碰撞体与命中点采集细分区提示；14.x 下忽略此项。支持热重载立即生效。
    /// </summary>
    public bool HitboxFineUseHitregEvent { get; set; } = false;
}
