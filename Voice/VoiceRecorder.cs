// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MapGeneration;
using Newtonsoft.Json;
using SLDataAPI.Services;
using VoiceChat;
using Player = LabApi.Features.Wrappers.Player;

namespace SLDataAPI.Voice;

/// <summary>
/// 语音录音取证（按玩家分轨 + 服务端按需混音，v2.6.4 Profundis）：每局游戏保存为归档包
///   voice_round_&lt;局号&gt;_&lt;开始时间&gt;.zip，同时在同目录保留散件玩家音轨与 speakers.json 索引：
///   1) 按玩家分轨的原始语音 WAV：&lt;局名&gt;.player_&lt;track_id&gt;.wav（48kHz / 16bit / 单声道 PCM，
///      track_id = p&lt;PlayerId&gt;（PlayerId &gt; 0）或 n&lt;netId&gt;），仅保存该说话人按到达顺序拼接的
///      原始解码采样（无静默填充、无降采样、无增益），跨频道共用同一音轨。
///   2) 说话人时间轴与状态快照索引：&lt;局名&gt;.speakers.json（v2，UTF-8 无 BOM，含音轨 sha256、
///      按频道/快照/静默分段、墙钟对齐 parts 与去重快照），供服务端按需确定性混音与前端播放定位。
///   3) 时间轴日志：&lt;局名&gt;.timeline.log（TSV，打包进 zip 后删除散件；文件采样号对应所属玩家音轨文件内偏移）。
/// 设计：
///   - HandlePcm / OnSpeakerGone / BeginRound / EndRound 均由主线程调用；磁盘写入在独立后台线程完成
///     （开轨控制消息与音频帧同队列串行，无共享字典竞态）。
///   - R-01：每轨采样游标与时间轴仅在帧实际入队时推进，队列满丢帧时不推进，确保索引与 WAV 文件严格对齐。
///   - 定稿与 zip 打包在后台线程完成（快照隔离，不占主线程、不阻塞下一局）；服务器停服时同步定稿打包。
///     先写 &lt;base&gt;.zip.sldtmp 再原子改名为 &lt;base&gt;.zip；zip 落盘后触发 OnZipFinalized（仅传 zip 路径给 WebDAV）。
///   - 按 voice_record_max_rounds 将整局所有文件（zip、玩家音轨、speakers.json、临时文件及遗留频道 WAV）归组清理。
///   - 依赖语音管线运行（voice_enabled=true）；本类不自行订阅事件，由 Plugin 驱动。
/// </summary>
public static class VoiceRecorder
{
    private const int SampleRate = 48000;
    private const int BytesPerSample = 2;        // 16bit PCM
    private const int MaxQueuedFrames = 800;     // 有界队列（约 800 包 / ~9MB 待写上限）
    private const float BurstGapSeconds = 0.8f;  // 与语音转发一致：间隔超过视为新一轮讲话

    private static bool _enabled;
    private static int _maxRounds = 10;
    private static string _dir = "";

    /// <summary>当前生效的录音目录（Configure 后即可用于 AuditFileGuard 注册）。</summary>
    public static string EffectiveDir => _dir;

    private static string _currentRoundBase = "";

    /// <summary>当前正在录制或等待定稿的回合基础名（未在录制时为空字符串）。</summary>
    public static string CurrentRoundBase => Volatile.Read(ref _currentRoundBase);

    private static int _roundNumber;
    private static DateTime _roundStart;
    private static string _baseName = "";

    // ★ 录音时序：高精度单调时钟（double 秒，用于时间轴/分段与墙钟对齐参考）+ 每轨累计样本定位（连续拼接）
    private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
    private static double Now => Clock.Elapsed.TotalSeconds;
    private static double _roundStartTime;
    private static long _cumulativeSamples; // 全局累计样本数（内容时长用，主线程独占）
    private static readonly Dictionary<string, long> TrackSamples = new(StringComparer.Ordinal); // 每玩家音轨累计样本数（主线程独占）

    private static BlockingCollection<object>? _queue;  // VoiceFrame / VoiceOpenTrack
    private static Thread? _writer;
    private static long _droppedFrames;
    private static double _lastDropWarn;

    private static StringBuilder? _timeline;
    private static SpeakerTimelineBuilder? _speakerTimeline;
    private static Task? _finalizeTask; // 上一局的打包任务（Disable 时同步等待）

    /// <summary>
    /// 本局 zip 已成功写入磁盘后触发（后台定稿线程，路径已知）。
    /// 用于 WebDAV 等旁路：回调必须立即返回，不得做同步网络 IO。
    /// 异常由 FinalizeRound 吞掉，不影响定稿。
    /// </summary>
    public static Action<string>? OnZipFinalized;

    /// <summary>
    /// 本局录音定稿及旧局保留清理全部完成后触发（后台定稿线程，传入录音目录路径）。
    /// 用于录音目录总大小告警扫描等旁路；异常由 FinalizeRound 吞掉，不影响定稿。
    /// </summary>
    public static Action<string>? OnRoundFinalized;

    // 讲话段与音轨元信息（全部主线程独占访问）
    private static readonly Dictionary<uint, (double StartTime, long StartSample)> OpenBursts = new();
    private static readonly Dictionary<uint, double> LastPacket = new();
    private static readonly Dictionary<uint, (string Name, string UserId, string Role, byte Channel, string TrackId)> BurstMeta = new();
    private static readonly Dictionary<string, TrackSpeakerInfo> TrackMeta = new(StringComparer.Ordinal);

    // 本局已请求开轨的 track_id（主线程独占；写盘线程经控制消息串行建档，无共享字典）
    private static readonly HashSet<string> PendingTracks = new(StringComparer.Ordinal);

    // 写盘线程结束时产出的本局轨道列表；主线程 EndRound 在 Join 成功后才读取（happens-before 保证）
    private static WriterResult? _writerResult;

    private sealed class TrackSpeakerInfo
    {
        public int PlayerId;
        public string UserId = "";
        public string Nickname = "";
    }

    private sealed class WriterResult
    {
        public readonly List<PlayerTrack> Tracks = new();
    }

    private struct VoiceFrame
    {
        public float[] Data;
        public int Count;
        public string TrackId;
    }

    /// <summary>开轨控制消息：写盘线程收到后创建玩家音轨 WAV 文件（与音频帧同队列串行，天然无竞态）。</summary>
    private struct VoiceOpenTrack
    {
        public string TrackId;
    }

    private sealed class PlayerTrack
    {
        public string TrackId = "";
        public string FilePath = "";
        public BinaryWriter? Writer;
        public long SamplesWritten;
    }

    public static void Configure(bool enabled, int maxRounds, string dir)
    {
        _enabled = enabled;
        _maxRounds = maxRounds;
        _dir = string.IsNullOrWhiteSpace(dir)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "SCP Secret Laboratory", "SLDataAPI", "VoiceRecords")
            : dir;
        PathPermissionHardener.TryHardenDirectory(_dir);
    }

    // ────────────── 回合生命周期（主线程） ──────────────

    /// <summary>回合开始：开启新录音（若上一局未正常结束则先兜底定稿）。</summary>
    public static void BeginRound()
    {
        if (!_enabled) return;

        EndRound(); // 兜底：上一局未收到 RoundEnded

        try { Directory.CreateDirectory(_dir); }
        catch (Exception ex)
        {
            Log.Error($"[SLDataAPI] 无法创建录音目录 {_dir}: {ex.Message}，本局录音已跳过");
            return;
        }
        PathPermissionHardener.TryHardenDirectory(_dir);

        _roundNumber++;
        _roundStart = DateTime.Now;
        _roundStartTime = Now;
        _baseName = $"voice_round_{_roundNumber}_{_roundStart:yyyyMMdd_HHmmss}";

        try
        {
            _timeline = new StringBuilder();
            _speakerTimeline = new SpeakerTimelineBuilder();
            AppendTimelineHeader();
            AppendTimeline("回合开始");
            _queue = new BlockingCollection<object>(MaxQueuedFrames);
            _droppedFrames = 0;
            _cumulativeSamples = 0;
            TrackSamples.Clear();
            PendingTracks.Clear();
            TrackMeta.Clear();
            // L-01n：每局闭包捕获独立 result 与本局路径参数——跨局旧写盘线程只会写自己捕获的对象，
            // 不会覆盖新局状态（跨局覆盖窗口关闭），主线程零磁盘 IO
            var result = new WriterResult();
            _writerResult = result;
            string roundDir = _dir;
            string roundBase = _baseName;
            var queue = _queue;
            _writer = new Thread(() => WriterLoop(queue, result, roundDir, roundBase))
            {
                IsBackground = true,
                Name = "SLDataAPI-VoiceRecorder",
            };
            Volatile.Write(ref _currentRoundBase, roundBase);
            _writer.Start();
            Log.Info($"[SLDataAPI] 本局语音录音开始: {_baseName}（目录: {_dir}，按玩家分轨）");
        }
        catch (Exception ex)
        {
            Log.Error($"[SLDataAPI] 录音初始化失败，本局录音已跳过: {ex.Message}");
            Volatile.Write(ref _currentRoundBase, "");
            _queue = null;
            _writer = null;
            _writerResult = null;
            _timeline = null;
            _speakerTimeline = null;
        }
    }

    /// <summary>
    /// 回合结束：关闭所有讲话段，把定稿工作（补头/计算 sha256/写 speakers.json v2/打包 zip/清理旧局）快照后交给
    /// 后台线程执行——压缩大文件耗时，绝不能占主线程。waitFinalize=true 时（服务器停服）
    /// 同步定稿打包，防止进程退出打断。
    /// </summary>
    public static void EndRound(bool waitFinalize = false)
    {
        if (_queue == null && _timeline == null)
            return;

        List<PlayerTrack>? tracks = null;
        Dictionary<string, TrackSpeakerInfo>? trackMetaSnapshot = null;
        SpeakerTimelineBuilder? speakerTimeline = null;
        string roundDir = _dir;
        string baseName = _baseName;
        int roundNumber = _roundNumber;
        DateTime roundStart = _roundStart;
        int maxRounds = _maxRounds;
        string? timelineText = null;
        long durationMs = 0;
        long roundEndSample = 0;

        try
        {
            double endNow = Now;
            double endNowMs = Math.Max(0.0, (endNow - _roundStartTime) * 1000.0);
            durationMs = (long)Math.Round(endNowMs, MidpointRounding.AwayFromZero);

            foreach (uint netId in new List<uint>(OpenBursts.Keys))
                CloseBurst(netId, endNow);
            _speakerTimeline?.CloseAll(endNowMs);

            roundEndSample = _cumulativeSamples;
            AppendTimeline("回合结束",
                $"内容时长={roundEndSample / (double)SampleRate:F3}s 丢帧={_droppedFrames} 终点采样={roundEndSample}");

            // 让写盘线程耗尽队列（含开轨消息与音频帧）——必须 Join 成功，否则定稿会与其并发写/双重关闭。
            // waitFinalize（服务器停服）时给更长的等待窗口，尽力在进程退出前完成。
            _queue?.CompleteAdding();
            bool joined = _writer?.Join(waitFinalize ? 15000 : 3000) ?? true;
            if (!joined)
            {
                Interlocked.CompareExchange(ref _currentRoundBase, "", baseName);
                Log.Error(
                    $"[SLDataAPI] 录音写盘线程未及时退出，本局 {_baseName} 不定稿（散件文件保留在录音目录，下局清理兜底）");
                return;
            }

            // 写盘线程已退出并产出轨道列表（happens-before：Join）
            tracks = _writerResult?.Tracks ?? new List<PlayerTrack>();
            foreach (var t in tracks)
                AppendTimeline("音轨归档",
                    $"{t.TrackId}\t{Path.GetFileName(t.FilePath)}\t样本数={t.SamplesWritten}");
            timelineText = _timeline?.ToString();

            trackMetaSnapshot = new Dictionary<string, TrackSpeakerInfo>(TrackMeta.Count, StringComparer.Ordinal);
            foreach (var kv in TrackMeta)
            {
                trackMetaSnapshot[kv.Key] = new TrackSpeakerInfo
                {
                    PlayerId = kv.Value.PlayerId,
                    UserId = kv.Value.UserId,
                    Nickname = kv.Value.Nickname,
                };
            }
            speakerTimeline = _speakerTimeline;
        }
        catch (Exception ex)
        {
            Log.Error($"[SLDataAPI] 录音收尾异常（{_baseName}）: {ex.Message}");
        }
        finally
        {
            OpenBursts.Clear();
            LastPacket.Clear();
            BurstMeta.Clear();
            TrackSamples.Clear();
            PendingTracks.Clear();
            TrackMeta.Clear();
            _queue = null;
            _writer = null;
            _writerResult = null;
            _timeline = null;
            _speakerTimeline = null;
        }

        // 定稿 + 打包（快照独立，与下一局完全隔离）。
        // waitFinalize（服务器停服）时同步执行：进程退出时 Task.Run 后台线程可能被强杀，导致 zip 丢失
        if (waitFinalize)
        {
            FinalizeRound(tracks, trackMetaSnapshot, speakerTimeline, roundDir, baseName, roundNumber, roundStart, timelineText, durationMs, maxRounds);
        }
        else
        {
            var task = Task.Run(() =>
                FinalizeRound(tracks, trackMetaSnapshot, speakerTimeline, roundDir, baseName, roundNumber, roundStart, timelineText, durationMs, maxRounds));
            _finalizeTask = task;
        }
    }

    /// <summary>
    /// 后台线程：各玩家音轨补头/关闭 → 计算各轨 sha256 → 写 speakers.json v2 与 timeline.log →
    /// 经 .zip.sldtmp 原子打包 zip（含全部玩家音轨、timeline.log、speakers.json） →
    /// 仅删除散件 timeline.log（散件玩家音轨与 speakers.json 保留在 zip 同目录供流式读取与实时混音） →
    /// 触发 OnZipFinalized（仅 zip） → 清理旧局。
    /// </summary>
    private static void FinalizeRound(
        List<PlayerTrack>? tracks,
        Dictionary<string, TrackSpeakerInfo>? trackMetaSnapshot,
        SpeakerTimelineBuilder? speakerTimeline,
        string roundDir,
        string baseName,
        int roundNumber,
        DateTime roundStart,
        string? timelineText,
        long durationMs,
        int maxRounds)
    {
        try
        {
            // 1. 各玩家音轨补头并关闭（音频已是原始连续拼接，无静默填充）
            var finalizedTrackMetas = new List<SpeakerTrackMeta>();
            var existingTrackFiles = new List<string>();
            foreach (var track in tracks ?? Enumerable.Empty<PlayerTrack>())
            {
                PatchAndClose(track);
                if (track.FilePath.Length > 0 && File.Exists(track.FilePath))
                {
                    existingTrackFiles.Add(track.FilePath);
                    long sizeBytes = 0L;
                    string sha256 = "";
                    try
                    {
                        sizeBytes = new FileInfo(track.FilePath).Length;
                        sha256 = ComputeSha256Hex(track.FilePath);
                    }
                    catch (Exception hexEx)
                    {
                        Log.Warn($"[SLDataAPI] 计算录音音轨 sha256 失败（{Path.GetFileName(track.FilePath)}）: {hexEx.Message}");
                    }

                    TrackSpeakerInfo? meta = null;
                    trackMetaSnapshot?.TryGetValue(track.TrackId, out meta);
                    finalizedTrackMetas.Add(new SpeakerTrackMeta(
                        trackId: track.TrackId,
                        playerId: meta?.PlayerId ?? 0,
                        userId: meta?.UserId ?? "",
                        nickname: meta?.Nickname ?? "",
                        file: Path.GetFileName(track.FilePath),
                        samples: track.SamplesWritten,
                        sizeBytes: sizeBytes,
                        sha256: sha256));
                }
            }

            // 2. 时间轴与 speakers.json v2 落盘（speakers.json 为 UTF-8 无 BOM，保留在 zip 同目录并在 zip 内放副本）
            string timelinePath = Path.Combine(roundDir, RecordingFiles.TimelineFileName(baseName));
            if (timelineText != null)
                File.WriteAllText(timelinePath, timelineText, Encoding.UTF8);

            string speakersPath = Path.Combine(roundDir, RecordingFiles.SpeakersFileName(baseName));
            if (speakerTimeline != null)
            {
                string speakersJson = speakerTimeline
                    .ToJObject(durationMs, roundNumber, roundStart, finalizedTrackMetas, baseName)
                    .ToString(Formatting.None);
                File.WriteAllText(speakersPath, speakersJson, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }

            // 3. 打包 zip（交付全部玩家音轨 + timeline.log + speakers.json）；
            //    打包后仅删 timeline.log 散件，玩家音轨与 speakers.json 留在同目录供随机读取/实时混音
            var filesToZipAndKeep = new List<string>(existingTrackFiles);
            if (File.Exists(speakersPath)) filesToZipAndKeep.Add(speakersPath);

            var filesToZipAndDelete = new List<string>();
            if (File.Exists(timelinePath)) filesToZipAndDelete.Add(timelinePath);

            if (filesToZipAndDelete.Count > 0 || filesToZipAndKeep.Count > 0)
            {
                string zipPath = Path.Combine(roundDir, RecordingFiles.ZipFileName(baseName));
                // 先写 <base>.zip.sldtmp 再原子改名：录音列表/下载以 zip 存在判定定稿，绝不暴露半截 zip
                string zipTmpPath = zipPath.Substring(0, zipPath.Length - RecordingFiles.ZipSuffix.Length) + RecordingFiles.ZipTempSuffix;
                try { if (File.Exists(zipTmpPath)) File.Delete(zipTmpPath); } catch { /* 下方 Create 会报错并保留散件 */ }
                using (var zip = ZipFile.Open(zipTmpPath, ZipArchiveMode.Create))
                {
                    foreach (string f in filesToZipAndKeep)
                        zip.CreateEntryFromFile(f, Path.GetFileName(f), System.IO.Compression.CompressionLevel.Optimal);
                    foreach (string f in filesToZipAndDelete)
                        zip.CreateEntryFromFile(f, Path.GetFileName(f), System.IO.Compression.CompressionLevel.Optimal);
                }
                if (File.Exists(zipPath)) File.Delete(zipPath);
                File.Move(zipTmpPath, zipPath);
                foreach (string f in filesToZipAndDelete)
                {
                    try { File.Delete(f); } catch { /* 占用则保留 */ }
                }

                // zip 已落盘：旁路挂钩（WebDAV 等，仅传 zip）。失败不得阻塞或打断定稿。
                try { OnZipFinalized?.Invoke(zipPath); }
                catch (Exception hookEx)
                {
                    Log.Warn($"[SLDataAPI] 录音定稿后回调失败（忽略）: {hookEx.Message}");
                }
            }

            CleanupOldRounds(roundDir, maxRounds);
            Log.Info($"[SLDataAPI] 本局录音已打包: {RecordingFiles.ZipFileName(baseName)}（{existingTrackFiles.Count} 条玩家音轨）");
            try { OnRoundFinalized?.Invoke(roundDir); }
            catch (Exception finalizedEx)
            {
                Log.Warn($"录音定稿收尾回调失败（忽略）: {finalizedEx.Message}");
            }
        }
        catch (Exception ex)
        {
            Log.Error($"[SLDataAPI] 录音定稿失败（{baseName}）: {ex.Message} —— 散件文件保留在录音目录");
        }
        finally
        {
            Interlocked.CompareExchange(ref _currentRoundBase, "", baseName);
        }
    }

    // ────────────── 语音包入口（主线程，VoiceService.HandleIncoming 调用） ──────────────

    /// <summary>
    /// 每收到一个解码后的语音包：按 track_id 入队至该说话人音轨；
    /// 仅在实际入队成功后推进每轨样本游标、维护时间轴讲话段与 speakers.json 分段（R-01）。
    /// pcm 数组由调用方新建（每包一个），本方法接管所有权，无需拷贝。
    /// </summary>
    public static void HandlePcm(uint netId, float[] pcm, int sampleCount,
        string nickname, string userId, string role, byte channel,
        int playerId = 0, Player? player = null)
    {
        if (_queue == null || sampleCount <= 0) return;

        // X-01：清洗时间轴文本字段（剥 \r\n\t 与控制字符）——玩家昵称含换行/Tab
        // 可伪造或错位 TSV 证据条目，取证文件本身不能被玩家污染
        nickname = CleanField(nickname);
        userId = CleanField(userId);
        role = CleanField(role);

        string trackId = RecordingFiles.FormatTrackId(playerId, netId);
        string trackFileName = RecordingFiles.TrackFileName(_baseName, trackId);

        double now = Now; // 录音内部时钟（高精度）
        double wallSec = Math.Max(0.0, now - _roundStartTime);

        // 首包到达该说话人：主线程记时间轴并请求写盘线程开轨（控制消息，与帧同队列串行）
        if (PendingTracks.Add(trackId))
        {
            if (!_queue.TryAdd(new VoiceOpenTrack { TrackId = trackId }))
            {
                PendingTracks.Remove(trackId); // 开轨消息入队失败则撤销，下一包重试，本帧不推进游标
                Interlocked.Increment(ref _droppedFrames);
                WarnDropRateLimited(now);
                return;
            }
            AppendTimeline("音轨开始", $"{trackId}\t{trackFileName}");
        }

        // 本帧在「该说话人音轨文件内」的起始采样号
        long startSample = TrackSamples.TryGetValue(trackId, out long cur) ? cur : 0L;

        if (!_queue.TryAdd(new VoiceFrame { Data = pcm, Count = sampleCount, TrackId = trackId }))
        {
            // ★ R-01：队列满丢帧时不推进样本游标与分段记账，保证时间轴/speakers.json 与 WAV 实际偏移严格一致
            Interlocked.Increment(ref _droppedFrames);
            WarnDropRateLimited(now);
            return;
        }

        // 实际入队成功：推进每轨游标与全局计数
        TrackSamples[trackId] = startSample + sampleCount;
        _cumulativeSamples += sampleCount;

        if (!TrackMeta.TryGetValue(trackId, out TrackSpeakerInfo? info))
        {
            info = new TrackSpeakerInfo
            {
                PlayerId = playerId,
                UserId = userId,
                Nickname = nickname,
            };
            TrackMeta[trackId] = info;
        }
        else
        {
            if (playerId > 0) info.PlayerId = playerId;
            if (userId.Length > 0) info.UserId = userId;
            if (nickname.Length > 0) info.Nickname = nickname;
        }

        // 讲话段判定：距该说话者最近一包超过阈值视为新一轮讲话（先收尾上一段，再开新段）
        bool continuing = LastPacket.TryGetValue(netId, out double lastPkt) &&
                          now - lastPkt <= BurstGapSeconds;
        if (!continuing)
        {
            CloseBurst(netId, now);
            OpenBursts[netId] = (now, startSample);
            AppendTimeline("说话开始",
                $"{nickname}\t{userId}\t{role}\t{channel}\t{netId}\t{trackFileName}\t文件采样号={startSample}");
        }
        LastPacket[netId] = now;
        BurstMeta[netId] = (nickname, userId, role, channel, trackId);

        // 说话人分段、墙钟放置锚点 parts 与状态快照索引（主线程惰性采样：仅开段与每 1000ms 调用一次 snapshotProvider）
        if (_speakerTimeline != null)
        {
            double nowMs = wallSec * 1000.0;
            _speakerTimeline.OnFrame(
                netId,
                playerId,
                nickname,
                userId,
                SafeChannelName(channel),
                nowMs,
                startSample,
                sampleCount,
                player != null ? () => BuildSpeakerSnapshot(player) : null,
                trackId);
        }
    }

    /// <summary>说话者静默超时被清理（VoiceService.Cleanup 调用）：收尾其讲话段。</summary>
    public static void OnSpeakerGone(uint netId)
    {
        double now = Now;
        CloseBurst(netId, now);
        LastPacket.Remove(netId);
        if (_speakerTimeline != null)
        {
            double nowMs = Math.Max(0.0, (now - _roundStartTime) * 1000.0);
            _speakerTimeline.OnSpeakerGone(netId, nowMs);
        }
    }

    private static void WarnDropRateLimited(double now)
    {
        if (now - _lastDropWarn > 5f)
        {
            _lastDropWarn = now;
            Log.Warn($"[SLDataAPI] 录音写入队列已满，丢弃音频帧（累计 {_droppedFrames}）——磁盘写入过慢，请检查录音目录 {_dir}");
        }
    }

    /// <summary>主线程惰性构建说话人状态快照；每个字段独立 try/catch 容错（读取失败落空/零，绝不抛异常）。</summary>
    private static SpeakerSnapshot BuildSpeakerSnapshot(Player player)
    {
        int playerId = 0;
        try { playerId = player.PlayerId; } catch { }

        string userId = "";
        try { userId = player.UserId ?? ""; } catch { }

        string nickname = "";
        try { nickname = player.Nickname ?? ""; } catch { }

        string roleCode = "";
        string roleText = "";
        try
        {
            var r = player.Role;
            roleCode = r.ToString();
            roleText = Localization.DataRoleText(roleCode, (int)r);
        }
        catch { }

        string teamCode = "";
        string teamText = "";
        try
        {
            teamCode = player.Team.ToString();
            teamText = Localization.TeamText(teamCode);
        }
        catch { }

        string zoneCode = "";
        string roomCode = "";
        bool resolvedFromCar = false;
        try
        {
            if (ScpSl15EntityBridge.TryGetChaosCarState(
                    player, includeDriver: false, out _, out _, out _, out var carRoom, out var carZone, roleCode))
            {
                zoneCode = carZone.ToString();
                roomCode = carRoom?.Name.ToString() ?? "";
                resolvedFromCar = true;
            }
        }
        catch { /* 载具位置解析失败时回落常规玩家房间读取 */ }

        if (!resolvedFromCar)
        {
            LabApi.Features.Wrappers.Room? resolvedRoom = null;
            try { resolvedRoom = player.Room; } catch { }
#if SCPSL15
            if (resolvedRoom == null)
            {
                try
                {
                    if (player.IsAlive)
                        ScpSl15FacilityProbe.TryResolveRoomAtPosition(player.Position, out resolvedRoom);
                }
                catch { }
            }
#endif
            try
            {
                var z = player.Zone;
                if (z == FacilityZone.None && resolvedRoom != null)
                    z = resolvedRoom.Zone;
                zoneCode = z.ToString();
            }
            catch
            {
                try { zoneCode = resolvedRoom?.Zone.ToString() ?? ""; } catch { }
            }

            try { roomCode = resolvedRoom?.Name.ToString() ?? ""; } catch { }
        }
        string zoneText = Localization.ZoneText(zoneCode);
        string roomText = Localization.RoomText(roomCode);

        float health = 0f;
        try { health = player.Health; } catch { }

        var items = new List<SpeakerItem>();
        try
        {
            var rawItems = player.Items;
            if (rawItems != null)
            {
                foreach (var it in rawItems)
                {
                    if (it == null) continue;
                    try
                    {
                        string itemCode = it.Type.ToString();
                        string itemText = Localization.ItemText(itemCode);
                        int serial = it.Serial;
                        items.Add(new SpeakerItem(itemCode, itemText, serial));
                    }
                    catch { /* 单个物品读取失败忽略 */ }
                }
            }
        }
        catch { }

        return new SpeakerSnapshot(
            playerId,
            userId,
            nickname,
            roleCode,
            roleText,
            teamCode,
            teamText,
            zoneCode,
            zoneText,
            roomCode,
            roomText,
            health,
            items);
    }

    private static void CloseBurst(uint netId, double now)
    {
        if (OpenBursts.TryGetValue(netId, out var burst))
        {
            if (BurstMeta.TryGetValue(netId, out var meta))
            {
                // 终点采样用该说话人音轨的累计样本数（与对应玩家 WAV 文件位置一致）
                long trackEnd = TrackSamples.TryGetValue(meta.TrackId, out long te) ? te : burst.StartSample;
                AppendTimeline("说话结束",
                    $"{meta.Name}\t{meta.UserId}\t{meta.Role}\t{meta.Channel}\t{netId}\t" +
                    $"时长={now - burst.StartTime:F3}s 文件起点采样={burst.StartSample} 文件终点采样={trackEnd}");
            }
            OpenBursts.Remove(netId);
        }
        BurstMeta.Remove(netId);
    }

    // ────────────── 玩家音轨（写盘线程创建，与帧处理串行） ──────────────

    /// <summary>创建玩家音轨 WAV 文件并加入本局轨道表（写盘线程调用）。失败时不留半开句柄。</summary>
    private static void OpenTrack(string trackId, Dictionary<string, PlayerTrack> trackMap, string roundDir, string roundBase)
    {
        if (trackMap.ContainsKey(trackId))
            return;

        PlayerTrack? track = null;
        FileStream? stream = null;
        try
        {
            string fileName = RecordingFiles.TrackFileName(roundBase, trackId);
            track = new PlayerTrack
            {
                TrackId = trackId,
                FilePath = Path.Combine(roundDir, fileName),
            };
            stream = new FileStream(track.FilePath, FileMode.Create, FileAccess.Write, FileShare.Read);
            track.Writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: false);
            stream = null; // 所有权已移交 BinaryWriter
            WriteWavHeader(track.Writer);
            trackMap[trackId] = track;
            Log.Debug($"[SLDataAPI] 录音玩家音轨 {trackId} 已创建");
        }
        catch (Exception ex)
        {
            // 防句柄泄漏：WriteWavHeader 或文件创建失败时释放已打开的流
            try { track?.Writer?.Dispose(); } catch { }
            try { stream?.Dispose(); } catch { }
            Log.Error($"[SLDataAPI] 录音玩家音轨 {trackId} 创建失败: {ex.Message}");
        }
    }

    /// <summary>清洗时间轴文本字段：剥控制字符 / Tab / 换行（X-01，防证据污染）。</summary>
    private static string CleanField(string? s) => SpeakerTimelineBuilder.CleanField(s);

    private static string SafeChannelName(byte channel)
    {
        try
        {
            string name = ((VoiceChatChannel)channel).ToString();
            if (!string.IsNullOrEmpty(name) && name.All(c => char.IsLetterOrDigit(c)))
                return name;
        }
        catch { /* 未知频道值，走兜底 */ }
        return "Ch" + channel;
    }

    // ────────────── 后台写盘线程 ──────────────

    /// <summary>
    /// 本局轨道表为写盘线程独占（无共享字典）：开轨控制消息与取证帧经同一队列串行处理。
    /// 线程退出时把轨道列表产出给主线程（EndRound 在 Join 成功后才读取）。
    /// </summary>
    private static void WriterLoop(
        BlockingCollection<object> queue,
        WriterResult result,
        string roundDir,
        string roundBase)
    {
        var trackMap = new Dictionary<string, PlayerTrack>(StringComparer.Ordinal);

        try
        {
            foreach (var item in queue.GetConsumingEnumerable())
            {
                if (item is VoiceOpenTrack open)
                    OpenTrack(open.TrackId, trackMap, roundDir, roundBase);
                else if (item is VoiceFrame frame)
                    WritePcm(frame, trackMap);
            }
        }
        catch (Exception ex)
        {
            Log.Error($"[SLDataAPI] 录音写盘线程异常终止: {ex.Message}");
        }
        finally
        {
            // 产出到本局闭包捕获的 result（跨局旧线程只写自己的对象，不碰静态状态）；
            // 不在此处 Close（定稿由 FinalizeRound 统一补头后关闭）。Join 超时跳过定稿时句柄由 GC 兜底。
            result.Tracks.AddRange(trackMap.Values);
        }
    }

    /// <summary>按到达顺序连续拼接写入一帧（float(-1..1) → 16bit 小端，无静默填充、无降采样、无增益）。</summary>
    private static void WritePcm(VoiceFrame frame, Dictionary<string, PlayerTrack> trackMap)
    {
        if (!trackMap.TryGetValue(frame.TrackId, out var track) || track.Writer == null || frame.Count <= 0)
        {
            // L-02n：落到无轨道的帧也计入丢帧（开轨失败/队列竞态的可见性），线程安全计数
            if (frame.Count > 0)
                Interlocked.Increment(ref _droppedFrames);
            return;
        }

        int n = Math.Min(frame.Count, frame.Data.Length);
        for (int i = 0; i < n; i++)
        {
            float v = frame.Data[i] * 32767f;
            short s = (short)Math.Max(-32768, Math.Min(32767, v));
            track.Writer.Write(s);
        }
        track.SamplesWritten += n;
    }

    private static void WriteWavHeader(BinaryWriter w)
    {
        // 占位 WAV 头（RIFF/data 尺寸留空，定稿时回填）
        w.Write(Encoding.ASCII.GetBytes("RIFF"));
        w.Write(0u);
        w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        w.Write(16u);
        w.Write((ushort)1);            // PCM
        w.Write((ushort)1);            // 单声道
        w.Write(SampleRate);
        w.Write(SampleRate * BytesPerSample);
        w.Write((ushort)BytesPerSample);
        w.Write((ushort)(BytesPerSample * 8));
        w.Write(Encoding.ASCII.GetBytes("data"));
        w.Write(0u);
        w.Flush();
    }

    private static void PatchAndClose(PlayerTrack track)
    {
        var w = track.Writer;
        if (w == null) return;
        try
        {
            long dataBytesLong = track.SamplesWritten * BytesPerSample;
            uint dataBytes = dataBytesLong >= uint.MaxValue ? uint.MaxValue : (uint)dataBytesLong;
            uint riffSize = dataBytesLong >= uint.MaxValue - 36L ? uint.MaxValue : (uint)(36L + dataBytesLong);
            w.Seek(4, SeekOrigin.Begin);
            w.Write(riffSize);
            w.Seek(40, SeekOrigin.Begin);
            w.Write(dataBytes);
            w.Flush();
        }
        finally
        {
            w.Close();
            track.Writer = null;
        }
    }

    private static string ComputeSha256Hex(string filePath)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var sha = SHA256.Create();
        byte[] hash = sha.ComputeHash(fs);
        var sb = new StringBuilder(hash.Length * 2);
        for (int i = 0; i < hash.Length; i++)
            sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
        return sb.ToString();
    }

    // ────────────── 时间轴日志 ──────────────

    private static void AppendTimelineHeader()
    {
        _timeline!.AppendLine("# SLDataAPI 语音时间轴（v2.6.5-preview）");
        _timeline.AppendLine($"# 局号: {_roundNumber}  回合开始: {_roundStart:yyyy-MM-dd HH:mm:ss.fff}  采样率: {SampleRate}Hz");
        _timeline.AppendLine("# 列: 回合内秒\t绝对时间\t事件\t昵称\tsteamid\t角色\t频道\tnetid\t音轨文件\t详情");
        _timeline.AppendLine("# 对齐: 文件采样号 = 该说话人音轨 WAV 文件内采样偏移（字节偏移 = 44 + 文件采样号 × 2，连续拼接，静默不占文件空间）");
        _timeline.AppendLine("# 分轨: 每位说话人独立一个 48kHz/16bit/单声道 WAV（<局名>.player_<track_id>.wav），跨频道共用同一音轨，频道记录于分段");
    }

    private static void AppendTimeline(string evt, string detail = "")
    {
        if (_timeline == null) return;
        string t = (Now - _roundStartTime).ToString("F3", CultureInfo.InvariantCulture);
        _timeline.Append(t).Append('\t').Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append('\t')
                 .Append(LogSanitizer.SanitizeLine(evt));
        if (detail.Length > 0)
            _timeline.Append('\t').Append(LogSanitizer.SanitizeLine(detail, preserveTab: true));
        _timeline.AppendLine();
    }

    // ────────────── 旧局清理 ──────────────

    private static void CleanupOldRounds(string roundDir, int maxRounds)
    {
        if (maxRounds <= 0) return; // 0 或负数 = 不清理
        try
        {
            string[] files = Directory.GetFiles(roundDir, "voice_round_*");
            // 按局基础名分组（zip + zip.sldtmp + 玩家音轨 WAV + speakers.json + timeline + 遗留频道 WAV），保留最新 N 局
            var entries = files.Select(f => (Path: f, LastWriteUtc: File.GetLastWriteTimeUtc(f)));
            foreach (string f in RecordingFiles.SelectExpiredFiles(entries, maxRounds))
            {
                try { File.Delete(f); } catch { /* 占用则跳过，下局再清 */ }
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"[SLDataAPI] 录音旧局清理失败（忽略）: {ex.Message}");
        }
    }
}
