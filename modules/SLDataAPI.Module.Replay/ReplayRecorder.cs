// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LabApi.Features.Wrappers;
using MapGeneration;
using MEC;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SLDataAPI.Modules;
using SLDataAPI.Services;
using Player = LabApi.Features.Wrappers.Player;
using Room = LabApi.Features.Wrappers.Room;
using Round = LabApi.Features.Wrappers.Round;

namespace SLDataAPI.Replay;

/// <summary>
/// 回合移动回放录制器（独立于语音录音）：
///   - 回合开始经 <c>SLDataApiModuleHost.Map</c> 捕获 <c>GetLayout()</c>、<c>ExportRooms()</c> 与 <c>ReadSeed()</c>，并建立房间网格查找表；
///   - 回合进行中经 MEC 协程每 200 ms 在主线程采集最小玩家结构体并入队有界队列（主线程零序列化与零磁盘 IO）；
///   - 独立后台写盘线程执行帧构建（5000 ms 关键帧 + 增量帧）、UTF-8 无 BOM 编码与 <c>replay_max_frame_bytes</c> 上限检查，
///     写入 <c>&lt;base&gt;.frames.jsonl.sldtmp</c>；
///   - 回合结束 / 重启 / 插件停用时在后台线程（停用时同步等待）生成 <c>map.json</c>，流式打包至
///     <c>&lt;base&gt;.sldreplay.zip.sldtmp</c> 后原子改名为 <c>&lt;base&gt;.sldreplay.zip</c>，删除散件并按
///     <c>replay_max_rounds</c> 清理旧局。
/// </summary>
public static class ReplayRecorder
{
    private const float TickIntervalSeconds = 0.2f;
    private const int MaxQueuedTicks = 256; // 有界队列（~51 秒缓冲）
    private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private static bool _enabled;
    private static int _maxRounds = ReplayFiles.DefaultMaxRounds;
    private static long _maxFrameBytes = ReplayFiles.DefaultMaxFrameBytes;
    private static string _dir = ReplayFiles.ResolveDefaultDir();

    private static int _roundNumber;
    private static string _currentRoundBase = "";
    private static RoundSession? _activeSession;
    private static CoroutineHandle _tickHandle;
    private static Task? _finalizeTask;

    /// <summary>当前生效的回放目录（Configure 后可用于 AuditFileGuard 与出厂重置保护注册）。</summary>
    public static string EffectiveDir => _dir;

    /// <summary>当前正在录制或等待定稿的回合基础名（未在录制时为空字符串）。</summary>
    public static string CurrentRoundBase => Volatile.Read(ref _currentRoundBase);

    private sealed class MapMetadataMessage
    {
        public object? LayoutObj;
        public List<Dictionary<string, object?>>? RoomsObj;
        public List<object>? GeneratorsObj;
        public int Seed;
    }

    private sealed class TickMessage
    {
        public long TMs;
        public ReplayPlayerSample[] Players = Array.Empty<ReplayPlayerSample>();
    }

    private sealed class WriterOutcome
    {
        public string FramesTempPath = "";
        public ReplayFrameBuilder? Builder;
        public JToken? LayoutToken;
        public JToken? RoomsToken;
        public JToken? GeneratorsToken;
        public int Seed;
        public long WrittenFrameCount;
        public bool Truncated;
        public long MaxObservedTMs;
    }

    private sealed class RoundSession
    {
        public string RoundDir = "";
        public string BaseName = "";
        public int RoundNumber;
        public DateTime RoundStart;
        public int MaxRounds;
        public long MaxFrameBytes;
        public bool MapCaptured;
        public volatile bool Active = true;
        public Stopwatch Clock = new Stopwatch();
        public BlockingCollection<object> Queue = new BlockingCollection<object>(MaxQueuedTicks);
        public Thread? Writer;
        public WriterOutcome Outcome = new WriterOutcome();
        public long DroppedTicks;
        public long LastDropWarnMs = -10000L;
    }

    /// <summary>配置回放录制器（由 Plugin.Enable 在 AuditFileGuard 注册前调用）。</summary>
    public static void Configure(bool enabled, int maxRounds, long maxFrameBytes)
    {
        _enabled = enabled;
        _maxRounds = ReplayFiles.ClampMaxRounds(maxRounds);
        _maxFrameBytes = ReplayFiles.ClampMaxFrameBytes(maxFrameBytes);
        _dir = ReplayFiles.ResolveDefaultDir();
        PathPermissionHardener.TryHardenDirectory(_dir);
    }

    /// <summary>回合开始（主线程调用）：启动本局回放录制（若上一局尚未收尾则先后台定稿）。</summary>
    public static void BeginRound()
    {
        if (!_enabled)
            return;

        EndRound();

        _roundNumber++;
        DateTime roundStart = DateTime.Now;
        string baseName = ReplayFiles.FormatRoundBase(_roundNumber, roundStart);

        var session = new RoundSession
        {
            RoundDir = _dir,
            BaseName = baseName,
            RoundNumber = _roundNumber,
            RoundStart = roundStart,
            MaxRounds = _maxRounds,
            MaxFrameBytes = _maxFrameBytes,
        };

        try
        {
            TryEnqueueMapMetadata(session);

            var writer = new Thread(() => WriterLoop(session))
            {
                IsBackground = true,
                Name = "SLDataAPI-ReplayRecorder",
            };
            session.Writer = writer;
            _activeSession = session;
            Volatile.Write(ref _currentRoundBase, baseName);
            writer.Start();

            _tickHandle = Timing.RunCoroutine(TickLoop(session));
            Log.Info($"[SLDataAPI] 本局回放录制开始: {baseName}（目录: {_dir}）");
        }
        catch (Exception ex)
        {
            Log.Error($"[SLDataAPI] 回放录制初始化失败，本局回放已跳过: {ex.Message}");
            session.Active = false;
            try { session.Queue.CompleteAdding(); } catch { }
            if (_activeSession == session)
                _activeSession = null;
            Interlocked.CompareExchange(ref _currentRoundBase, "", baseName);
        }
    }

    /// <summary>
    /// 回合结束 / 重启 / 插件停用（主线程调用）：立即停止采样协程并把定稿打包交由后台线程执行，
    /// 主线程零阻塞与零磁盘 IO。<paramref name="waitFinalize"/> 为 true（插件停用）时同步等待定稿完成。
    /// </summary>
    public static void EndRound(bool waitFinalize = false)
    {
        if (_tickHandle.IsRunning)
            Timing.KillCoroutines(_tickHandle);

        RoundSession? session = _activeSession;
        if (session == null)
        {
            if (waitFinalize)
            {
                try { _finalizeTask?.Wait(15000); } catch { }
            }
            return;
        }

        _activeSession = null;
        session.Active = false;
        long durationMs = session.Clock.IsRunning ? session.Clock.ElapsedMilliseconds : 0L;
        session.Clock.Stop();

        try { session.Queue.CompleteAdding(); } catch { }

        if (waitFinalize)
        {
            FinalizeSession(session, durationMs, waitJoinMs: 15000);
        }
        else
        {
            _finalizeTask = Task.Run(() => FinalizeSession(session, durationMs, waitJoinMs: 15000));
        }
    }

    private static IEnumerator<float> TickLoop(RoundSession session)
    {
        // 等一帧让回合开始时的角色与房间状态稳定
        yield return Timing.WaitForOneFrame;

        if (!session.Active || !Round.IsRoundStarted)
            yield break;

        if (!session.MapCaptured)
            TryEnqueueMapMetadata(session);

        session.Clock.Restart();
        EnqueueTick(session, 0L);

        while (session.Active && Round.IsRoundStarted)
        {
            yield return Timing.WaitForSeconds(TickIntervalSeconds);
            if (!session.Active || !Round.IsRoundStarted)
                break;

            long tMs = session.Clock.ElapsedMilliseconds;
            EnqueueTick(session, tMs);
        }

        // 若回合异常结束未触发外部 EndRound，兜底收尾
        if (_activeSession == session)
            EndRound();
    }

    private static void TryEnqueueMapMetadata(RoundSession session)
    {
        try
        {
            var map = SLDataApiModuleHost.Map;
            object? layout = null;
            try { layout = map?.GetLayout(); } catch { }
            List<Dictionary<string, object?>>? rooms = null;
            try { rooms = map?.ExportRooms(); } catch { }
            List<object>? generators = null;
#if SCPSL15
            try { generators = ScpSl15FacilityProbe.CollectGeneratorsForExport(); } catch { }
#endif
            int seed = 0;
            try { seed = map?.ReadSeed() ?? 0; } catch { }

            if (layout != null || (rooms != null && rooms.Count > 0))
            {
                session.MapCaptured = true;
                session.Queue.TryAdd(new MapMetadataMessage
                {
                    LayoutObj = layout,
                    RoomsObj = rooms,
                    GeneratorsObj = generators,
                    Seed = seed,
                });
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"[SLDataAPI] 回放地图元数据采集异常（忽略）: {ex.Message}");
        }
    }

    private static void EnqueueTick(RoundSession session, long tMs)
    {
        ReplayPlayerSample[] samples = CollectPlayersOnMainThread();
        if (!session.Queue.TryAdd(new TickMessage { TMs = tMs, Players = samples }))
        {
            long dropped = Interlocked.Increment(ref session.DroppedTicks);
            long lastWarn = Interlocked.Read(ref session.LastDropWarnMs);
            if (tMs - lastWarn >= 5000L && Interlocked.CompareExchange(ref session.LastDropWarnMs, tMs, lastWarn) == lastWarn)
            {
                Log.Warn($"[SLDataAPI] 回放写入队列已满，丢弃采样 tick（累计 {dropped}）——磁盘写入过慢，请检查目录 {session.RoundDir}");
            }
        }
    }

    private static ReplayPlayerSample[] CollectPlayersOnMainThread()
    {
        var raw = Player.List;
        if (raw == null || raw.Count == 0)
            return Array.Empty<ReplayPlayerSample>();

        var list = new List<ReplayPlayerSample>(raw.Count);
        foreach (Player? p in raw)
        {
            if (p == null)
                continue;

            try
            {
                if (p.IsHost)
                    continue;

                bool isNpc = false;
                try { isNpc = p.IsNpc || p.IsDummy; } catch { }

                if (!isNpc)
                {
                    if (!p.IsPlayer || !p.IsReady || string.IsNullOrWhiteSpace(p.UserId))
                        continue;
                }

                int playerId = p.PlayerId;
                if (playerId <= 0)
                    continue;

                string userId = "";
                try { userId = p.UserId ?? ""; } catch { }

                string nickname = "";
                try { nickname = p.Nickname ?? ""; } catch { }

                string roleCode = "";
                try { roleCode = p.Role.ToString(); } catch { }

                string teamCode = "";
                try { teamCode = p.Team.ToString(); } catch { }

                bool alive = false;
                try { alive = p.IsAlive; } catch { }

                string zoneCode = "";
                string roomCode = "";
                string? roomObjName = null;
                Room? room = null;
                double x = 0.0, zCoord = 0.0, yaw = 0.0;
                bool isVehicle = ScpSl15EntityBridge.TryGetChaosCarState(
                    p, includeDriver: false, out _, out var carPos, out var carYaw, out var carRoom, out var carZone, roleCode);

                if (isVehicle)
                {
                    x = carPos.x;
                    zCoord = carPos.z;
                    yaw = carYaw;
                    room = carRoom;
                    zoneCode = carZone.ToString();
                }
                else
                {
                    UnityEngine.Vector3 playerPos = UnityEngine.Vector3.zero;
#if SCPSL15
                    bool hasPlayerPos = false;
#endif
                    try
                    {
                        playerPos = p.Position;
                        x = playerPos.x;
                        zCoord = playerPos.z;
#if SCPSL15
                        hasPlayerPos = true;
#endif
                    }
                    catch { }

                    try { room = p.Room; } catch { }
#if SCPSL15
                    if (room == null && alive && hasPlayerPos)
                    {
                        ScpSl15FacilityProbe.TryResolveRoomAtPosition(playerPos, out room);
                    }
#endif

                    try
                    {
                        FacilityZone z = p.Zone;
                        if (z == FacilityZone.None && room != null)
                            z = room.Zone;
                        zoneCode = z.ToString();
                    }
                    catch
                    {
                        try { zoneCode = room?.Zone.ToString() ?? ""; } catch { }
                    }

                    try
                    {
                        var cam = p.Camera;
                        yaw = cam != null ? cam.eulerAngles.y : p.Rotation.eulerAngles.y;
                    }
                    catch
                    {
                        try { yaw = p.Rotation.eulerAngles.y; } catch { }
                    }
                }

                if (room != null)
                {
                    try { roomCode = room.Name.ToString(); } catch { }
                    if (string.Equals(roomCode, "Unnamed", StringComparison.OrdinalIgnoreCase))
                    {
                        try { roomObjName = room.GameObject?.name; } catch { }
                    }
                }

                string? disguiseRole = isVehicle ? null : ScpSl15EntityBridge.TryGetScp953DisguiseRole(p, roleCode);

                list.Add(new ReplayPlayerSample(
                    playerId: playerId,
                    userId: userId,
                    nickname: nickname,
                    roleCode: roleCode,
                    teamCode: teamCode,
                    zoneCode: zoneCode,
                    roomCode: roomCode,
                    x: x,
                    z: zCoord,
                    yaw: yaw,
                    alive: alive,
                    isNpc: isNpc,
                    roomObjectName: roomObjName,
                    isVehicle: isVehicle,
                    disguiseRole: disguiseRole));
            }
            catch
            {
                /* 单个玩家瞬态断开等异常跳过，绝不影响主线程或其他玩家采样 */
            }
        }

        return list.Count == 0 ? Array.Empty<ReplayPlayerSample>() : list.ToArray();
    }

    // ────────────── 后台写盘线程 ──────────────

    private static void WriterLoop(RoundSession session)
    {
        FileStream? fs = null;
        StreamWriter? sw = null;
        ReplayFrameBuilder? builder = null;
        long bytesWritten = 0L;
        long framesWritten = 0L;
        bool truncated = false;
        long maxTMs = 0L;

        try
        {
            Directory.CreateDirectory(session.RoundDir);
            PathPermissionHardener.TryHardenDirectory(session.RoundDir);
            string framesTempPath = Path.Combine(session.RoundDir, ReplayFiles.FramesTempFileName(session.BaseName));
            session.Outcome.FramesTempPath = framesTempPath;

            fs = new FileStream(framesTempPath, FileMode.Create, FileAccess.Write, FileShare.Read);
            sw = new StreamWriter(fs, Utf8NoBom, bufferSize: 16384)
            {
                NewLine = "\n",
            };

            foreach (object item in session.Queue.GetConsumingEnumerable())
            {
                if (item is MapMetadataMessage meta)
                {
                    session.Outcome.Seed = meta.Seed;
                    try { session.Outcome.LayoutToken = meta.LayoutObj != null ? JToken.FromObject(meta.LayoutObj) : null; }
                    catch { session.Outcome.LayoutToken = null; }
                    try { session.Outcome.RoomsToken = meta.RoomsObj != null ? JToken.FromObject(meta.RoomsObj) : new JArray(); }
                    catch { session.Outcome.RoomsToken = new JArray(); }
                    try { session.Outcome.GeneratorsToken = meta.GeneratorsObj != null ? JToken.FromObject(meta.GeneratorsObj) : null; }
                    catch { session.Outcome.GeneratorsToken = null; }

                    if (builder == null)
                    {
                        ReplayRoomLookup lookup = ReplayRoomLookup.FromExportedRooms(meta.RoomsObj);
                        builder = new ReplayFrameBuilder(lookup);
                    }
                    continue;
                }

                if (item is TickMessage tick)
                {
                    if (tick.TMs > maxTMs)
                        maxTMs = tick.TMs;

                    if (builder == null)
                        builder = new ReplayFrameBuilder(ReplayRoomLookup.Empty);

                    if (truncated)
                        continue;

                    IReadOnlyList<string> lines = builder.ProcessTick(tick.TMs, tick.Players);
                    for (int i = 0; i < lines.Count; i++)
                    {
                        string line = lines[i];
                        long lineBytes = Utf8NoBom.GetByteCount(line) + 1L; // + "\n"
                        if (bytesWritten + lineBytes > session.MaxFrameBytes)
                        {
                            truncated = true;
                            Log.Warn($"[SLDataAPI] 回放 {session.BaseName} 达到帧大小上限（{session.MaxFrameBytes} 字节），已停止继续写入帧并标记 truncated: true");
                            break;
                        }

                        sw.Write(line);
                        sw.Write('\n');
                        bytesWritten += lineBytes;
                        framesWritten++;
                    }
                }
            }

            sw.Flush();
        }
        catch (Exception ex)
        {
            Log.Error($"[SLDataAPI] 回放写盘线程异常（{session.BaseName}）: {ex.Message}");
        }
        finally
        {
            try { sw?.Dispose(); } catch { }
            try { fs?.Dispose(); } catch { }

            session.Outcome.Builder = builder ?? new ReplayFrameBuilder(ReplayRoomLookup.Empty);
            session.Outcome.WrittenFrameCount = framesWritten;
            session.Outcome.Truncated = truncated;
            session.Outcome.MaxObservedTMs = maxTMs;
        }
    }

    // ────────────── 后台定稿、原子打包与旧局保留 ──────────────

    private static void FinalizeSession(RoundSession session, long durationMs, int waitJoinMs)
    {
        try
        {
            bool joined = session.Writer?.Join(waitJoinMs) ?? true;
            if (!joined)
            {
                Log.Error($"[SLDataAPI] 回放写盘线程未及时退出，本局 {session.BaseName} 跳过定稿（临时文件保留在目录）");
                return;
            }

            Directory.CreateDirectory(session.RoundDir);
            PathPermissionHardener.TryHardenDirectory(session.RoundDir);

            WriterOutcome outcome = session.Outcome;
            ReplayFrameBuilder builder = outcome.Builder ?? new ReplayFrameBuilder(ReplayRoomLookup.Empty);
            long droppedTicks = Interlocked.Read(ref session.DroppedTicks);
            long effectiveDuration = Math.Max(durationMs, outcome.MaxObservedTMs);

            JObject mapObj = builder.BuildMapJson(
                roundNumber: session.RoundNumber,
                roundStart: session.RoundStart,
                durationMs: effectiveDuration,
                seed: outcome.Seed,
                writtenFrameCount: outcome.WrittenFrameCount,
                droppedTicks: droppedTicks,
                truncated: outcome.Truncated,
                layout: outcome.LayoutToken,
                rooms: outcome.RoomsToken,
                generators: outcome.GeneratorsToken);

            byte[] mapBytes = Utf8NoBom.GetBytes(mapObj.ToString(Formatting.None));

            string zipPath = Path.Combine(session.RoundDir, ReplayFiles.ZipFileName(session.BaseName));
            string zipTmpPath = Path.Combine(session.RoundDir, ReplayFiles.ZipTempFileName(session.BaseName));

            try { if (File.Exists(zipTmpPath)) File.Delete(zipTmpPath); } catch { }

            using (var zip = ZipFile.Open(zipTmpPath, ZipArchiveMode.Create))
            {
                ZipArchiveEntry mapEntry = zip.CreateEntry(ReplayFiles.MapEntryName, CompressionLevel.Optimal);
                using (Stream mapOut = mapEntry.Open())
                    mapOut.Write(mapBytes, 0, mapBytes.Length);

                ZipArchiveEntry framesEntry = zip.CreateEntry(ReplayFiles.FramesEntryName, CompressionLevel.Optimal);
                using (Stream framesOut = framesEntry.Open())
                {
                    if (!string.IsNullOrEmpty(outcome.FramesTempPath) && File.Exists(outcome.FramesTempPath))
                    {
                        using var framesIn = new FileStream(outcome.FramesTempPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                        framesIn.CopyTo(framesOut, 65536);
                    }
                }
            }

            if (File.Exists(zipPath))
                File.Delete(zipPath);
            File.Move(zipTmpPath, zipPath);

            if (!string.IsNullOrEmpty(outcome.FramesTempPath) && File.Exists(outcome.FramesTempPath))
            {
                try { File.Delete(outcome.FramesTempPath); } catch { /* 占用则保留，待后续清理 */ }
            }

            Interlocked.CompareExchange(ref _currentRoundBase, "", session.BaseName);
            CleanupOldRounds(session.RoundDir, session.MaxRounds, CurrentRoundBase);

            Log.Info(
                $"[SLDataAPI] 本局回放已打包: {ReplayFiles.ZipFileName(session.BaseName)}" +
                $"（{outcome.WrittenFrameCount} 帧，{builder.SeenPlayerCount} 名玩家{(outcome.Truncated ? "，已截断" : "")}）");
        }
        catch (Exception ex)
        {
            Log.Error($"[SLDataAPI] 回放定稿失败（{session.BaseName}）: {ex.Message} —— 临时文件保留在回放目录");
        }
        finally
        {
            Interlocked.CompareExchange(ref _currentRoundBase, "", session.BaseName);
            try { session.Queue.Dispose(); } catch { }
        }
    }

    private static void CleanupOldRounds(string roundDir, int maxRounds, string? activeRoundBase)
    {
        int clamped = ReplayFiles.ClampMaxRounds(maxRounds);
        try
        {
            string[] files = Directory.GetFiles(roundDir, ReplayFiles.ReplayRoundPrefix + "*");
            var entries = files.Select(f => (Path: f, LastWriteUtc: File.GetLastWriteTimeUtc(f)));
            foreach (string f in ReplayFiles.SelectExpiredFiles(entries, clamped, activeRoundBase))
            {
                try { File.Delete(f); } catch { /* 占用则跳过，下局再清 */ }
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"[SLDataAPI] 回放旧局清理失败（忽略）: {ex.Message}");
        }
    }
}
