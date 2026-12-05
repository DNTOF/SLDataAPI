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
/// 语音录音取证（v2.5.1 推出，代号 Yagami Light；v2.5.2 连续拼接音质修复，代号 Bay of Pigs Invasion；
/// v2.5.3 时间轴按频道对齐 / 字段防伪清洗，代号 Bay of Pigs Invasion / Apollo 11's Tapes；
/// 当前代号 GIS,GNSS,RS!）：每局游戏自动保存为一个压缩包
///   voice_round_&lt;局号&gt;_&lt;开始时间&gt;.zip，内含：
///   1) 按频道分轨的音轨：&lt;局名&gt;.&lt;频道&gt;.wav（48kHz / 16bit / 单声道 PCM，
///      如 .Proximity / .Radio / .Intercom / .Scp …）
///   2) 时间轴日志：&lt;局名&gt;.timeline.log（谁在什么时候说了多久，含 steamid / 角色 / 频道）
/// 设计：
///   - **频道隔离**：SCP 频道与人类频道（近距离/对讲机/Intercom）是游戏里独立的听觉流，
///     分轨保存互不混合。
///   - **连续拼接（保真）**：音频按语音包到达顺序连续写入（累计样本数定位），与转发管线一致——
///     不受"处理时刻"的网络抖动影响，杜绝音质失真（按处理时刻定位会让每帧位置错乱，产生金属噪声）。
///     同一频道多人同时说话表现为交错拼接（与 WebUI 转发听感一致），任何一方的声音都不丢失。
///   - 时间轴以「文件内采样号」精确对齐（采样号 = WAV 内字节位置 ÷ 2），可精确定位/切段；
///     静默不占文件空间（墙钟秒仅作参考）。
///   - HandlePcm / OnSpeakerGone / BeginRound / EndRound 均由主线程调用；磁盘写入在独立
///     后台线程完成（开轨控制消息与音频帧同队列串行，无共享字典竞态）。
///   - 定稿与 zip 打包在后台线程完成（快照隔离，不占主线程、不阻塞下一局）；服务器停服时
///     同步定稿打包。按 voice_record_max_rounds 清理最旧局。zip 落盘后触发 OnZipFinalized
///     （WebDAV 等旁路入队，不得在回调里做同步网络 IO）。
///   - 依赖语音管线运行（voice_enabled=true）；本类不自行订阅事件，由 Plugin 驱动。
/// </summary>
public static class VoiceRecorder
{
    private const int SampleRate = 48000;
    private const int BytesPerSample = 2;        // 16bit PCM
    private const int MaxQueuedFrames = 800;     // 有界队列（每包含取证帧与共享缓冲的预览帧，约 400 包 / ~9MB 待写上限）
    private const float BurstGapSeconds = 0.8f;  // 与语音转发一致：间隔超过视为新一轮讲话

    private static bool _enabled;
    private static int _maxRounds = 10;
    private static string _dir = "";
    private static bool _previewEnabled = true;
    private static int _previewMaxMinutes = PreviewMixWriter.DefaultMaxMinutes;

    /// <summary>当前生效的录音目录（Configure 后即可用于 AuditFileGuard 注册）。</summary>
    public static string EffectiveDir => _dir;

    private static string _currentRoundBase = "";

    /// <summary>当前正在录制或等待定稿的回合基础名（未在录制时为空字符串）。</summary>
    public static string CurrentRoundBase => Volatile.Read(ref _currentRoundBase);

    private static int _roundNumber;
    private static DateTime _roundStart;
    private static string _baseName = "";

    // ★ 录音时序：高精度单调时钟（double 秒，仅用于时间轴/讲话段判定的参考时刻）+ 累计样本定位（连续拼接）
    private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
    private static double Now => Clock.Elapsed.TotalSeconds;
    private static double _roundStartTime;
    private static long _cumulativeSamples; // 全局累计样本数（内容时长用，主线程独占）
    private static readonly Dictionary<byte, long> ChannelSamples = new(); // 每频道累计样本数（时间轴文件采样号按频道独立，与各轨 WAV 实际位置一致，主线程独占）

    private static BlockingCollection<object>? _queue;  // VoiceFrame / VoiceOpenChannel / VoicePreviewFrame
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

    // 讲话段状态（全部主线程访问）
    private static readonly Dictionary<uint, (double StartTime, long StartSample)> OpenBursts = new();
    private static readonly Dictionary<uint, double> LastPacket = new();
    private static readonly Dictionary<uint, (string Name, string UserId, string Role, byte Channel)> BurstMeta = new();
    private static readonly Dictionary<uint, long> PreviewCursors = new(); // 每位说话人的 48 kHz 预览游标（消除抖动伪影）

    // 本局已请求开轨的频道（主线程独占；写盘线程经控制消息串行建档，无共享字典）
    private static readonly HashSet<byte> PendingChannels = new();

    // 写盘线程结束时产出的本局轨道与预览写入器；主线程 EndRound 在 Join 成功后才读取（happens-before 保证）
    private static WriterResult? _writerResult;

    private sealed class WriterResult
    {
        public readonly List<ChannelTrack> Tracks = new();
        public PreviewMixWriter? Preview;
    }

    private struct VoiceFrame
    {
        public float[] Data;
        public int Count;
        public byte Channel;
    }

    /// <summary>预览混音帧：携带显式 48 kHz 墙钟位置与共享 PCM 数组引用（所有写盘只在后台线程完成）。</summary>
    private struct VoicePreviewFrame
    {
        public long Position48k;
        public float[] Data;
        public int Count;
    }

    /// <summary>开轨控制消息：写盘线程收到后创建频道文件（与音频帧同队列串行，天然无竞态）。</summary>
    private struct VoiceOpenChannel
    {
        public byte Channel;
    }

    private sealed class ChannelTrack
    {
        public byte Channel;
        public string FilePath = "";
        public BinaryWriter? Writer;
        public long SamplesWritten;
    }

    public static void Configure(
        bool enabled,
        int maxRounds,
        string dir,
        bool previewEnabled = true,
        int previewMaxMinutes = PreviewMixWriter.DefaultMaxMinutes)
    {
        _enabled = enabled;
        _maxRounds = maxRounds;
        _dir = string.IsNullOrWhiteSpace(dir)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "SCP Secret Laboratory", "SLDataAPI", "VoiceRecords")
            : dir;
        _previewEnabled = previewEnabled;
        _previewMaxMinutes = PreviewMixWriter.NormalizeMaxMinutes(previewMaxMinutes);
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
            ChannelSamples.Clear();
            PendingChannels.Clear();
            PreviewCursors.Clear();
            // L-01n：每局闭包捕获独立 result 与本局路径参数——跨局旧写盘线程只会写自己捕获的对象，
            // 不会覆盖新局状态（跨局覆盖窗口关闭）；预览临时文件也在写盘线程打开，主线程零磁盘 IO
            var result = new WriterResult();
            _writerResult = result;
            string roundDir = _dir;
            string roundBase = _baseName;
            bool roundPreviewEnabled = _previewEnabled;
            int roundPreviewMaxMinutes = _previewMaxMinutes;
            var queue = _queue;
            _writer = new Thread(() => WriterLoop(queue, result, roundDir, roundBase, roundPreviewEnabled, roundPreviewMaxMinutes))
            {
                IsBackground = true,
                Name = "SLDataAPI-VoiceRecorder",
            };
            Volatile.Write(ref _currentRoundBase, roundBase);
            _writer.Start();
            Log.Info($"[SLDataAPI] 本局语音录音开始: {_baseName}（目录: {_dir}，频道分轨，预览={(_previewEnabled ? $"开/{_previewMaxMinutes}m" : "关")}）");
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
    /// 回合结束：关闭所有讲话段，把定稿工作（补头/预览混音/sidecar/打包 zip/清理旧局）快照后交给
    /// 后台线程执行——压缩大文件耗时，绝不能占主线程。waitFinalize=true 时（服务器停服）
    /// 同步定稿打包，防止进程退出打断。
    /// </summary>
    public static void EndRound(bool waitFinalize = false)
    {
        if (_queue == null && _timeline == null)
            return;

        List<ChannelTrack>? tracks = null;
        PreviewMixWriter? preview = null;
        string roundDir = _dir;
        string baseName = _baseName;
        int roundNumber = _roundNumber;
        DateTime roundStart = _roundStart;
        int maxRounds = _maxRounds;
        string? timelineText = null;
        string? speakersJson = null;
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

            // 让写盘线程耗尽队列（含开轨消息与预览帧）——必须 Join 成功，否则定稿会与其并发写/双重关闭。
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

            // 写盘线程已退出并产出轨道列表与预览写入器（happens-before：Join）
            tracks = _writerResult?.Tracks ?? new List<ChannelTrack>();
            preview = _writerResult?.Preview;
            foreach (var t in tracks)
                AppendTimeline("通道归档",
                    $"{SafeChannelName(t.Channel)}\t{Path.GetFileName(t.FilePath)}\t样本数={t.SamplesWritten}");
            timelineText = _timeline?.ToString();

            if (_speakerTimeline != null)
            {
                string? previewFile = preview != null ? RecordingFiles.PreviewFileName(baseName) : null;
                int previewSampleRate = preview != null ? PreviewMixWriter.PreviewSampleRate : 0;
                speakersJson = _speakerTimeline
                    .ToJObject(previewSampleRate, durationMs, roundNumber, roundStart, previewFile)
                    .ToString(Formatting.None);
            }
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
            PreviewCursors.Clear();
            PendingChannels.Clear();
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
            FinalizeRound(tracks, preview, roundDir, baseName, timelineText, speakersJson, durationMs, maxRounds);
        }
        else
        {
            var task = Task.Run(() => FinalizeRound(tracks, preview, roundDir, baseName, timelineText, speakersJson, durationMs, maxRounds));
            _finalizeTask = task;
        }
    }

    /// <summary>
    /// 后台线程：各频道轨补头/关闭 → 预览混音定稿（zip 外） → 写时间轴与 speakers.json（zip 外且 zip 内留副本） →
    /// 打包 zip → 删临时散件 → 清理旧局。失败时散件文件保留在录音目录（日志提示），下局清理兜底。
    /// </summary>
    private static void FinalizeRound(
        List<ChannelTrack>? tracks,
        PreviewMixWriter? preview,
        string roundDir,
        string baseName,
        string? timelineText,
        string? speakersJson,
        long durationMs,
        int maxRounds)
    {
        try
        {
            // 1. 各轨补头并关闭（音频已是连续拼接，无需补静默）
            foreach (var track in tracks ?? Enumerable.Empty<ChannelTrack>())
                PatchAndClose(track);

            // 2. 墙钟预览混音定稿到 <base>.preview.wav（位于 zip 同目录，不打入 zip）
            if (preview != null)
            {
                string previewWavPath = Path.Combine(roundDir, RecordingFiles.PreviewFileName(baseName));
                try
                {
                    preview.Finish(previewWavPath, durationMs);
                }
                catch (Exception pex)
                {
                    Log.Error($"[SLDataAPI] 录音预览混音定稿失败（{baseName}）: {pex.Message}");
                    try { preview.Dispose(); } catch { /* ignore */ }
                }
            }

            // 3. 时间轴与说话人 sidecar 落盘（speakers.json 为 UTF-8 无 BOM，保留在 zip 同目录并在 zip 内放副本）
            string timelinePath = Path.Combine(roundDir, RecordingFiles.TimelineFileName(baseName));
            if (timelineText != null)
                File.WriteAllText(timelinePath, timelineText, Encoding.UTF8);

            string speakersPath = Path.Combine(roundDir, RecordingFiles.SpeakersFileName(baseName));
            if (speakersJson != null)
                File.WriteAllText(speakersPath, speakersJson, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            // 4. 打包（PCM 压缩率约 40%-60%，交付各频道 + 时间轴 + speakers.json 副本；删频道 WAV 与 timeline 散件，保留 sidecar 与 preview.wav）
            var filesToZipAndDelete = new List<string>();
            foreach (var t in tracks ?? Enumerable.Empty<ChannelTrack>())
                if (t.FilePath.Length > 0 && File.Exists(t.FilePath))
                    filesToZipAndDelete.Add(t.FilePath);
            if (File.Exists(timelinePath)) filesToZipAndDelete.Add(timelinePath);

            var filesToZipAndKeep = new List<string>();
            if (File.Exists(speakersPath)) filesToZipAndKeep.Add(speakersPath);

            if (filesToZipAndDelete.Count > 0 || filesToZipAndKeep.Count > 0)
            {
                string zipPath = Path.Combine(roundDir, RecordingFiles.ZipFileName(baseName));
                // 先写 <base>.zip.sldtmp 再原子改名：录音列表/下载以 zip 存在判定定稿，绝不暴露半截 zip
                string zipTmpPath = zipPath.Substring(0, zipPath.Length - RecordingFiles.ZipSuffix.Length) + RecordingFiles.ZipTempSuffix;
                try { if (File.Exists(zipTmpPath)) File.Delete(zipTmpPath); } catch { /* 下方 Create 会报错并保留散件 */ }
                using (var zip = ZipFile.Open(zipTmpPath, ZipArchiveMode.Create))
                {
                    foreach (string f in filesToZipAndDelete)
                        zip.CreateEntryFromFile(f, Path.GetFileName(f), System.IO.Compression.CompressionLevel.Optimal);
                    foreach (string f in filesToZipAndKeep)
                        zip.CreateEntryFromFile(f, Path.GetFileName(f), System.IO.Compression.CompressionLevel.Optimal);
                }
                if (File.Exists(zipPath)) File.Delete(zipPath);
                File.Move(zipTmpPath, zipPath);
                foreach (string f in filesToZipAndDelete)
                {
                    try { File.Delete(f); } catch { /* 占用则保留 */ }
                }

                // zip 已落盘：旁路挂钩（WebDAV 等）。失败不得阻塞或打断定稿。
                try { OnZipFinalized?.Invoke(zipPath); }
                catch (Exception hookEx)
                {
                    Log.Warn($"[SLDataAPI] 录音定稿后回调失败（忽略）: {hookEx.Message}");
                }
            }

            CleanupOldRounds(roundDir, maxRounds);
            Log.Info($"[SLDataAPI] 本局录音已打包: {RecordingFiles.ZipFileName(baseName)}（{(tracks?.Count ?? 0)} 个频道）");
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
    /// 每收到一个解码后的语音包：维护讲话段并连续拼接定位（累计样本数）、更新说话人分段 sidecar 与预览游标、入队待写。
    /// pcm 数组由调用方新建（每包一个），本方法接管所有权，无需拷贝。
    /// </summary>
    public static void HandlePcm(uint netId, float[] pcm, int sampleCount,
        string nickname, string userId, string role, byte channel,
        int playerId = 0, Player? player = null)
    {
        if (_queue == null) return;

        // X-01：清洗时间轴文本字段（剥 \r\n\t 与控制字符）——玩家昵称含换行/Tab
        // 可伪造或错位 TSV 证据条目，取证文件本身不能被玩家污染
        nickname = CleanField(nickname);
        userId = CleanField(userId);
        role = CleanField(role);

        double now = Now; // 录音内部时钟（高精度）
        double wallSec = Math.Max(0.0, now - _roundStartTime);

        // 首包到达该频道：主线程只记时间轴并请求写盘线程开轨（控制消息，与帧同队列串行）
        if (PendingChannels.Add(channel))
        {
            AppendTimeline("通道开始", $"{SafeChannelName(channel)}\t{channel}");
            if (!_queue.TryAdd(new VoiceOpenChannel { Channel = channel }))
            {
                PendingChannels.Remove(channel); // 开轨消息入队失败则撤销，下一包重试
                Interlocked.Increment(ref _droppedFrames);
            }
        }

        // 本帧在「所属频道文件内」的起始采样号 = 该频道累计样本数（连续拼接：与各轨 WAV 实际位置一致，
        // 时间轴的采样号可精确跳转到对应频道文件；全局累计仅用于内容时长）
        long startSample = ChannelSamples.TryGetValue(channel, out long ch) ? ch : 0;

        // 讲话段判定：距该说话者最近一包超过阈值视为新一轮讲话（先收尾上一段，再开新段）
        bool continuing = LastPacket.TryGetValue(netId, out double lastPkt) &&
                          now - lastPkt <= BurstGapSeconds;
        if (!continuing)
        {
            CloseBurst(netId, now);
            OpenBursts[netId] = (now, startSample);
            AppendTimeline("说话开始",
                $"{nickname}\t{userId}\t{role}\t{channel}\t{netId}\t文件采样号={startSample}");
        }
        LastPacket[netId] = now;
        BurstMeta[netId] = (nickname, userId, role, channel);

        // 说话人分段与状态快照 sidecar（主线程惰性采样：仅开段与每 1000ms 调用一次 snapshotProvider）
        if (_speakerTimeline != null)
        {
            double nowMs = wallSec * 1000.0;
            double frameMs = sampleCount > 0 ? sampleCount * 1000.0 / SampleRate : 0.0;
            _speakerTimeline.OnFrame(
                netId,
                playerId,
                nickname,
                userId,
                SafeChannelName(channel),
                nowMs,
                frameMs,
                player != null ? () => BuildSpeakerSnapshot(player) : null);
        }

        // 墙钟预览混音定位（每说话人独立 48 kHz 游标：新段对齐墙钟，延续帧紧接游标，避免抖动伪影）
        long previewPos48k = 0;
        bool enqueuePreview = _previewEnabled && sampleCount > 0;
        if (enqueuePreview)
        {
            long wallPos48k = (long)Math.Round(wallSec * SampleRate, MidpointRounding.AwayFromZero);
            if (!continuing || !PreviewCursors.TryGetValue(netId, out previewPos48k))
                previewPos48k = wallPos48k;
            // 长段漂移校正：游标落后墙钟 >0.5s（丢包）或超前 >2s（积压）时重新对齐墙钟，保证预览与说话人时间轴一致
            else if (wallPos48k - previewPos48k > SampleRate / 2 || previewPos48k - wallPos48k > SampleRate * 2)
                previewPos48k = wallPos48k;
            PreviewCursors[netId] = previewPos48k + sampleCount;
        }

        if (_queue.TryAdd(new VoiceFrame { Data = pcm, Count = sampleCount, Channel = channel }))
        {
            // ★ R-01：只在实际入队的帧上推进记账——队列满丢帧时不推进，
            //   时间轴采样号与 WAV 实际位置保持严格一致（否则丢帧越多漂移越大）
            ChannelSamples[channel] = startSample + sampleCount;
            _cumulativeSamples += sampleCount;
        }
        else
        {
            Interlocked.Increment(ref _droppedFrames);
            if (now - _lastDropWarn > 5f)
            {
                _lastDropWarn = now;
                Log.Warn($"[SLDataAPI] 录音写入队列已满，丢弃音频帧（累计 {_droppedFrames}）——磁盘写入过慢，请检查录音目录 {_dir}");
            }
        }

        // 预览帧复用已归录音器所有的 pcm 数组并携带显式位置：队列满丢弃预览帧不会导致任何时间轴失步
        if (enqueuePreview)
        {
            _queue.TryAdd(new VoicePreviewFrame
            {
                Position48k = previewPos48k,
                Data = pcm,
                Count = sampleCount,
            });
        }
    }

    /// <summary>说话者静默超时被清理（VoiceService.Cleanup 调用）：收尾其讲话段与预览游标。</summary>
    public static void OnSpeakerGone(uint netId)
    {
        double now = Now;
        CloseBurst(netId, now);
        LastPacket.Remove(netId);
        PreviewCursors.Remove(netId);
        if (_speakerTimeline != null)
        {
            double nowMs = Math.Max(0.0, (now - _roundStartTime) * 1000.0);
            _speakerTimeline.OnSpeakerGone(netId, nowMs);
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
        try
        {
            var z = player.Zone;
            if (z == FacilityZone.None)
            {
                try
                {
                    var rz = player.Room?.Zone;
                    if (rz.HasValue) z = rz.Value;
                }
                catch { }
            }
            zoneCode = z.ToString();
        }
        catch
        {
            try { zoneCode = player.Room?.Zone.ToString() ?? ""; } catch { }
        }
        string zoneText = Localization.ZoneText(zoneCode);

        string roomCode = "";
        try { roomCode = player.Room?.Name.ToString() ?? ""; } catch { }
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
                // F-02：终点采样用该说话者所属频道的累计样本数（与对应 WAV 文件位置一致）
                long chEnd = ChannelSamples.TryGetValue(meta.Channel, out long ce) ? ce : burst.StartSample;
                AppendTimeline("说话结束",
                    $"{meta.Name}\t{meta.UserId}\t{meta.Role}\t{meta.Channel}\t{netId}\t" +
                    $"时长={now - burst.StartTime:F3}s 文件起点采样={burst.StartSample} 文件终点采样={chEnd}");
            }
            OpenBursts.Remove(netId);
        }
        BurstMeta.Remove(netId);
    }

    // ────────────── 频道轨（写盘线程创建，与帧处理串行） ──────────────

    /// <summary>创建频道轨道文件并加入本局轨道表（写盘线程调用）。失败时不留半开句柄。</summary>
    private static void OpenChannel(byte channel, Dictionary<byte, ChannelTrack> trackMap, string roundDir, string roundBase)
    {
        ChannelTrack? track = null;
        FileStream? stream = null;
        try
        {
            string name = SafeChannelName(channel);
            track = new ChannelTrack
            {
                Channel = channel,
                FilePath = Path.Combine(roundDir, $"{roundBase}.{name}.wav"),
            };
            stream = new FileStream(track.FilePath, FileMode.Create, FileAccess.Write, FileShare.Read);
            track.Writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: false);
            stream = null; // 所有权已移交 BinaryWriter
            WriteWavHeader(track.Writer);
            trackMap[channel] = track;
            Log.Info($"[SLDataAPI] 录音通道 {name} 已创建");
        }
        catch (Exception ex)
        {
            // 防句柄泄漏：WriteWavHeader 或文件创建失败时释放已打开的流
            try { track?.Writer?.Dispose(); } catch { }
            try { stream?.Dispose(); } catch { }
            Log.Error($"[SLDataAPI] 录音通道 {channel} 创建失败: {ex.Message}");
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
    /// 本局轨道表与预览写入器均为写盘线程独占（无共享字典）：开轨控制消息、取证帧与预览帧经同一队列串行处理。
    /// 线程退出时把轨道与预览写入器产出给主线程（EndRound 在 Join 成功后才读取）。
    /// </summary>
    private static void WriterLoop(
        BlockingCollection<object> queue,
        WriterResult result,
        string roundDir,
        string roundBase,
        bool previewEnabled,
        int previewMaxMinutes)
    {
        var trackMap = new Dictionary<byte, ChannelTrack>();
        PreviewMixWriter? preview = null;
        if (previewEnabled)
        {
            try
            {
                string previewTempPath = Path.Combine(roundDir, RecordingFiles.PreviewTempFileName(roundBase));
                preview = new PreviewMixWriter(
                    previewTempPath,
                    previewMaxMinutes,
                    onCapReached: () => Log.Warn(
                        $"[SLDataAPI] 录音预览混音已达时长上限（{previewMaxMinutes} 分钟），本局停止预览混音（原始分轨与时间轴不受影响）"));
            }
            catch (Exception ex)
            {
                Log.Error($"[SLDataAPI] 录音预览混音初始化失败，本局仅保存原始分轨: {ex.Message}");
                preview = null;
            }
        }

        try
        {
            foreach (var item in queue.GetConsumingEnumerable())
            {
                if (item is VoiceOpenChannel open)
                    OpenChannel(open.Channel, trackMap, roundDir, roundBase);
                else if (item is VoiceFrame frame)
                    WritePcm(frame, trackMap);
                else if (item is VoicePreviewFrame previewFrame)
                {
                    if (preview != null)
                    {
                        try { preview.Mix(previewFrame.Position48k, previewFrame.Data, previewFrame.Count); }
                        catch (Exception pex)
                        {
                            Log.Error($"[SLDataAPI] 录音预览混音写入失败，本局停止预览混音: {pex.Message}");
                            try { preview.Dispose(); } catch { }
                            preview = null;
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error($"[SLDataAPI] 录音写盘线程异常终止: {ex.Message}");
        }
        finally
        {
            // 产出到本局闭包捕获的 result（跨局旧线程只写自己的对象，不碰静态状态）；
            // 不在此处 Close（定稿由 FinalizeRound 统一补头/Finish 后关闭）。Join 超时跳过定稿时句柄由 GC 兜底。
            result.Tracks.AddRange(trackMap.Values);
            result.Preview = preview;
        }
    }

    /// <summary>连续拼接写入一帧（float(-1..1) → 16bit 小端）。同一频道多人同时说话表现为交错拼接，与转发听感一致。</summary>
    private static void WritePcm(VoiceFrame frame, Dictionary<byte, ChannelTrack> trackMap)
    {
        if (!trackMap.TryGetValue(frame.Channel, out var track) || track.Writer == null || frame.Count <= 0)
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

    private static void PatchAndClose(ChannelTrack track)
    {
        var w = track.Writer;
        if (w == null) return;
        try
        {
            w.Seek(4, SeekOrigin.Begin);
            w.Write((uint)(36 + track.SamplesWritten * BytesPerSample));
            w.Seek(40, SeekOrigin.Begin);
            w.Write((uint)(track.SamplesWritten * BytesPerSample));
            w.Flush();
        }
        finally
        {
            w.Close();
            track.Writer = null;
        }
    }

    // ────────────── 时间轴日志 ──────────────

    private static void AppendTimelineHeader()
    {
        _timeline!.AppendLine("# SLDataAPI 语音时间轴（v2.5.4 · GIS,GNSS,RS!）");
        _timeline.AppendLine($"# 局号: {_roundNumber}  回合开始: {_roundStart:yyyy-MM-dd HH:mm:ss.fff}  采样率: {SampleRate}Hz");
        _timeline.AppendLine("# 列: 回合内秒\t绝对时间\t事件\t昵称\tsteamid\t角色\t频道\tnetid\t详情");
        _timeline.AppendLine("# 对齐: 采样号 = 所属频道 WAV 文件内字节位置 ÷ 2（连续拼接，静默不占文件空间；按频道累计，可精确跳转/切段）");
        _timeline.AppendLine("# 分轨: 每个语音频道（Proximity/Radio/Intercom/Spectator/Scp…）独立一个 WAV，频道间不混合");
    }

    private static void AppendTimeline(string evt, string detail = "")
    {
        if (_timeline == null) return;
        string t = (Now - _roundStartTime).ToString("F3", CultureInfo.InvariantCulture);
        _timeline.Append(t).Append('\t').Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append('\t')
                 .Append(evt);
        if (detail.Length > 0)
            _timeline.Append('\t').Append(detail);
        _timeline.AppendLine();
    }

    // ────────────── 旧局清理 ──────────────

    private static void CleanupOldRounds(string roundDir, int maxRounds)
    {
        if (maxRounds <= 0) return; // 0 或负数 = 不清理
        try
        {
            string[] files = Directory.GetFiles(roundDir, "voice_round_*");
            // 按局基础名分组（zip + preview.wav + preview.pcm + speakers.json + 散件 wav/timeline），保留最新 N 局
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
