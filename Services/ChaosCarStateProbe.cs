// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;
using SLDataAPI.Data;

namespace SLDataAPI.Services;

/// <summary>混沌装甲车驾驶者标识（不含 IP）。</summary>
public sealed class ChaosCarDriverInfo
{
    public int player_id { get; set; }
    public string userid { get; set; } = "";
    public string nickname { get; set; } = "";
}

/// <summary>混沌装甲车世界坐标。</summary>
public sealed class ChaosCarPosition
{
    public double x { get; set; }
    public double y { get; set; }
    public double z { get; set; }
}

/// <summary>
/// SCP:SL 15.0 <c>DrivableChaosCar</c> 完整状态快照（用于 <c>/control/player/data</c> 的 <c>chaos_car</c> 扩展块）。
///
/// 实测 15.0 游戏逻辑事实：
///   - <c>ChaosCarRole</c> 为单人驾驶沙盒角色，无乘客座位概念（<c>seat_mode = "driver_only"</c>）；
///   - <c>ChaosCarRole</c> 未实现 <c>IHealthbarRole</c>，游戏将其 <c>HealthStat.MaxValue</c> 置 0（<c>has_health = false</c>）；
///   - <c>ChaosCarRole</c> 未实现 <c>IFpcRole</c>，LabAPI <c>Player.Position</c> 会返回零向量；
///     真实服务端位置需优先从 <c>ChaosCarSynchronizer._frameToSend</c>（并经父级 Transform 转换到世界坐标）或载具实例 Transform 提取。
/// </summary>
public sealed class ChaosCarStateSnapshot
{
    public bool is_vehicle { get; set; } = true;
    public string seat_mode { get; set; } = "driver_only";
    public bool has_health { get; set; }
    public bool has_sync_frame { get; set; }

    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public ChaosCarDriverInfo? driver { get; set; }

    public ChaosCarPosition position { get; set; } = new ChaosCarPosition();
    public double yaw { get; set; }
    public bool is_braking { get; set; }
    public double steering_angle { get; set; }
    public bool free_flight { get; set; }
    public double scale { get; set; } = 1.0;
    public double motor_torque { get; set; } = 1600.0;
    public double brake_torque { get; set; } = 800.0;

    /// <summary>生成用于 <c>/get_sl_data</c> 的精简载具摘要。</summary>
    public ChaosCarSummary ToSummary() => new ChaosCarSummary
    {
        type = "DrivableChaosCar",
        seat_mode = seat_mode,
        has_health = has_health,
        yaw = yaw,
        is_braking = is_braking,
        free_flight = free_flight,
        scale = scale,
    };
}

/// <summary>从 <c>ChaosCarSynchronizer._frameToSend</c> 提取的原始局部姿态与控制输入。</summary>
public readonly struct ChaosCarRawFrame
{
    public bool HasValidPose { get; }
    public double LocalX { get; }
    public double LocalY { get; }
    public double LocalZ { get; }
    public double RotX { get; }
    public double RotY { get; }
    public double RotZ { get; }
    public double RotW { get; }
    public bool IsBraking { get; }
    public double SteeringAngle { get; }

    public ChaosCarRawFrame(
        bool hasValidPose,
        double localX,
        double localY,
        double localZ,
        double rotX,
        double rotY,
        double rotZ,
        double rotW,
        bool isBraking,
        double steeringAngle)
    {
        HasValidPose = hasValidPose;
        LocalX = localX;
        LocalY = localY;
        LocalZ = localZ;
        RotX = rotX;
        RotY = rotY;
        RotZ = rotZ;
        RotW = rotW;
        IsBraking = isBraking;
        SteeringAngle = steeringAngle;
    }

    /// <summary>按位精确比较两帧原始局部姿态与控制输入是否完全一致（用于识别对象池复用残留的旧同步帧）。</summary>
    public bool HasSameValues(ChaosCarRawFrame other) =>
        HasValidPose == other.HasValidPose &&
        LocalX.Equals(other.LocalX) &&
        LocalY.Equals(other.LocalY) &&
        LocalZ.Equals(other.LocalZ) &&
        RotX.Equals(other.RotX) &&
        RotY.Equals(other.RotY) &&
        RotZ.Equals(other.RotZ) &&
        RotW.Equals(other.RotW) &&
        IsBraking == other.IsBraking &&
        SteeringAngle.Equals(other.SteeringAngle);
}

/// <summary>
/// SCP:SL 15.0 <c>ChaosCarRole</c> 状态与位置安全反射探测（纯逻辑，无 Unity / LabAPI 依赖，可供单元测试直接链接）。
/// </summary>
public static class ChaosCarStateProbe
{
    public const string RoleTypeFullName = "PlayerRoles.ChaosCar.ChaosCarRole";
    public const string RoleTypeShortName = "ChaosCarRole";

    private const BindingFlags AnyInstance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    /// <summary>世界姿态解析回调（由 Unity 运行时桥接提供，负责把局部 Pose 经父 Transform 转世界坐标，或在无同步帧时回退到实例 Transform）。</summary>
    public delegate bool WorldPoseResolver(
        object roleBase,
        object? vehicleInstance,
        ChaosCarRawFrame rawFrame,
        out double worldX,
        out double worldY,
        out double worldZ,
        out double worldYaw);

    private sealed class RoleAccessors
    {
        public readonly MemberInfo? SubroutineModule;
        public readonly MemberInfo? ThirdpersonInstance;
        public readonly MemberInfo? FirstpersonInstance;
        public readonly MemberInfo? HorizontalRotation;
        public readonly MemberInfo? UniqueLifeIdentifier;

        public RoleAccessors(Type t)
        {
            SubroutineModule = FindInstanceMember(t, "SubroutineModule");
            ThirdpersonInstance = FindInstanceMember(t, "ThirdpersonInstance");
            FirstpersonInstance = FindInstanceMember(t, "FirstpersonInstance");
            HorizontalRotation = FindInstanceMember(t, "HorizontalRotation");
            UniqueLifeIdentifier = FindInstanceMember(t, "UniqueLifeIdentifier");
        }
    }

    private sealed class PooledLifeFrameState
    {
        public readonly object SyncRoot = new();
        public int LastLifeId;
        public bool HasLastFrame;
        public ChaosCarRawFrame LastFrame;
        public bool HasStaleCandidate;
        public ChaosCarRawFrame StaleCandidate;
        public bool FreshInCurrentLife;
    }

    private sealed class SyncAccessors
    {
        public readonly MemberInfo? FrameToSend;
        public readonly MemberInfo? HasCurrentFrame;
        public readonly MemberInfo? CurrentFrame;

        public SyncAccessors(Type t)
        {
            FrameToSend = FindInstanceMember(t, "_frameToSend");
            HasCurrentFrame = FindInstanceMember(t, "_hasCurrentFrame");
            CurrentFrame = FindInstanceMember(t, "_currentFrame");
        }
    }

    private sealed class QueuedFrameAccessors
    {
        public readonly MemberInfo? Frame;

        public QueuedFrameAccessors(Type t)
        {
            Frame = FindInstanceMember(t, "Frame");
        }
    }

    private sealed class FrameAccessors
    {
        public readonly MemberInfo? Pose;
        public readonly MemberInfo? IsBraking;
        public readonly MemberInfo? SteeringAngle;

        public FrameAccessors(Type t)
        {
            Pose = FindInstanceMember(t, "Pose");
            IsBraking = FindInstanceMember(t, "IsBraking");
            SteeringAngle = FindInstanceMember(t, "SteeringAngle");
        }
    }

    private sealed class PoseAccessors
    {
        public readonly MemberInfo? Position;
        public readonly MemberInfo? Rotation;

        public PoseAccessors(Type t)
        {
            Position = FindInstanceMember(t, "position") ?? FindInstanceMember(t, "Position");
            Rotation = FindInstanceMember(t, "rotation") ?? FindInstanceMember(t, "Rotation");
        }
    }

    private sealed class Vec3Accessors
    {
        public readonly MemberInfo? X;
        public readonly MemberInfo? Y;
        public readonly MemberInfo? Z;

        public Vec3Accessors(Type t)
        {
            X = FindInstanceMember(t, "x") ?? FindInstanceMember(t, "X");
            Y = FindInstanceMember(t, "y") ?? FindInstanceMember(t, "Y");
            Z = FindInstanceMember(t, "z") ?? FindInstanceMember(t, "Z");
        }
    }

    private sealed class QuatAccessors
    {
        public readonly MemberInfo? X;
        public readonly MemberInfo? Y;
        public readonly MemberInfo? Z;
        public readonly MemberInfo? W;

        public QuatAccessors(Type t)
        {
            X = FindInstanceMember(t, "x") ?? FindInstanceMember(t, "X");
            Y = FindInstanceMember(t, "y") ?? FindInstanceMember(t, "Y");
            Z = FindInstanceMember(t, "z") ?? FindInstanceMember(t, "Z");
            W = FindInstanceMember(t, "w") ?? FindInstanceMember(t, "W");
        }
    }

    private sealed class SettingsAccessors
    {
        public readonly MemberInfo? FreeFlight;
        public readonly MemberInfo? Scale;
        public readonly MemberInfo? MotorTorque;
        public readonly MemberInfo? BrakeTorque;

        public SettingsAccessors(Type t)
        {
            FreeFlight = FindInstanceMember(t, "FreeFlight");
            Scale = FindInstanceMember(t, "Scale");
            MotorTorque = FindInstanceMember(t, "MotorTorque");
            BrakeTorque = FindInstanceMember(t, "BrakeTorque");
        }
    }

    private static readonly ConcurrentDictionary<Type, RoleAccessors> RoleCache = new();
    private static readonly ConcurrentDictionary<Type, MemberInfo?> AllSubroutinesCache = new();
    private static readonly ConcurrentDictionary<Type, SyncAccessors> SyncCache = new();
    private static readonly ConcurrentDictionary<Type, QueuedFrameAccessors> QueuedFrameCache = new();
    private static readonly ConcurrentDictionary<Type, FrameAccessors> FrameCache = new();
    private static readonly ConcurrentDictionary<Type, PoseAccessors> PoseCache = new();
    private static readonly ConcurrentDictionary<Type, Vec3Accessors> Vec3Cache = new();
    private static readonly ConcurrentDictionary<Type, QuatAccessors> QuatCache = new();
    private static readonly ConcurrentDictionary<Type, SettingsAccessors> SettingsCache = new();
    private static readonly ConditionalWeakTable<object, PooledLifeFrameState> LifeStateTable = new();

    /// <summary>判断给定对象是否属于 <c>ChaosCarRole</c> 角色类型。</summary>
    public static bool IsChaosCarRole(object? roleBase)
    {
        if (roleBase == null)
            return false;

        Type? t = roleBase.GetType();
        while (t != null)
        {
            if (string.Equals(t.FullName, RoleTypeFullName, StringComparison.Ordinal) ||
                string.Equals(t.Name, RoleTypeShortName, StringComparison.Ordinal))
                return true;
            t = t.BaseType;
        }
        return false;
    }

    /// <summary>
    /// 从四元数 <c>(x, y, z, w)</c> 计算 Unity 左手系 Y 轴朝向角（度，规整到 <c>[0, 360)</c>）。
    /// 四元数长度为零（未初始化默认结构体）或含非有限数时返回 <c>false</c>。
    /// </summary>
    public static bool TryComputeYawDegrees(double qx, double qy, double qz, double qw, out double yawDegrees)
    {
        yawDegrees = 0.0;
        if (!IsFinite(qx) || !IsFinite(qy) || !IsFinite(qz) || !IsFinite(qw))
            return false;

        double lenSq = qx * qx + qy * qy + qz * qz + qw * qw;
        if (lenSq < 1e-6)
            return false;

        double invLen = 1.0 / Math.Sqrt(lenSq);
        double x = qx * invLen;
        double y = qy * invLen;
        double z = qz * invLen;
        double w = qw * invLen;

        // Unity 左手坐标系旋转前向向量 (0, 0, 1)：
        // fx = 2 * (x*z + w*y), fz = 1 - 2 * (x*x + y*y)
        double fx = 2.0 * (x * z + w * y);
        double fz = 1.0 - 2.0 * (x * x + y * y);
        double yaw = Math.Atan2(fx, fz) * (180.0 / Math.PI);
        yawDegrees = NormalizeDegrees(yaw);
        return true;
    }

    /// <summary>将角度规整至 <c>[0, 360)</c> 并四舍五入至指定小数位（360 折返为 0）。</summary>
    public static double NormalizeDegrees(double degrees, int digits = 1)
    {
        if (!IsFinite(degrees))
            return 0.0;
        double norm = degrees % 360.0;
        if (norm < 0.0)
            norm += 360.0;
        double r = Math.Round(norm, digits, MidpointRounding.AwayFromZero);
        if (r >= 360.0 || r == 0.0)
            return 0.0;
        return r;
    }

    /// <summary>
    /// 读取 <c>ChaosCarRole</c> 的完整状态快照。
    /// 非载具角色、14.x 或读取异常时安全返回 <c>null</c>。
    /// </summary>
    public static ChaosCarStateSnapshot? TryRead(
        object? roleBase,
        ChaosCarDriverInfo? driver = null,
        WorldPoseResolver? worldPoseResolver = null)
    {
        if (!IsChaosCarRole(roleBase))
            return null;

        try
        {
            RoleAccessors roleAcc = RoleCache.GetOrAdd(roleBase!.GetType(), t => new RoleAccessors(t));

            object? syncSub = null;
            object? settingsSub = null;

            object? subModule = ReadObj(roleAcc.SubroutineModule, roleBase);
            if (subModule != null)
            {
                MemberInfo? allMember = AllSubroutinesCache.GetOrAdd(
                    subModule.GetType(), t => FindInstanceMember(t, "AllSubroutines"));
                if (ReadObj(allMember, subModule) is IEnumerable subs)
                {
                    foreach (object? sub in subs)
                    {
                        if (sub == null) continue;
                        string name = sub.GetType().Name;
                        if (syncSub == null && string.Equals(name, "ChaosCarSynchronizer", StringComparison.Ordinal))
                            syncSub = sub;
                        else if (settingsSub == null && string.Equals(name, "ChaosCarSettings", StringComparison.Ordinal))
                            settingsSub = sub;
                    }
                }
            }

            // 1. 同步帧（服务端专用服接收客户端 Cmd 后仅写入 _frameToSend；宿主/客户端亦可能填充 _currentFrame）
            // 15.0 ChaosCarSynchronizer.ResetObject() 未清零 _frameToSend，角色对象池复用到下一位驾驶者时
            // 在首条客户端 Cmd 到达前会残留上任驾驶者的终态姿态；按 UniqueLifeIdentifier 识别并屏蔽残留帧，
            // 使其回退到新实例化的 ThirdpersonInstance 初始生成点，且零修改游戏内部状态。
            ChaosCarRawFrame rawFrame = ReadRawFrame(syncSub, out bool fromCurrentFrame);
            int lifeId = ReadPositiveInt(roleAcc.UniqueLifeIdentifier, roleBase);
            rawFrame = FilterStalePooledFrame(roleBase, lifeId, rawFrame, fromCurrentFrame);

            // 2. 载具场景实例（ThirdpersonInstance 优先，主机模式下回退 FirstpersonInstance）
            object? vehicleInst = ReadObj(roleAcc.ThirdpersonInstance, roleBase)
                ?? ReadObj(roleAcc.FirstpersonInstance, roleBase);

            double wx = 0.0, wy = 0.0, wz = 0.0, wyaw = 0.0;
            bool resolvedWorld = false;
            if (worldPoseResolver != null)
            {
                try
                {
                    resolvedWorld = worldPoseResolver(roleBase, vehicleInst, rawFrame, out wx, out wy, out wz, out wyaw);
                }
                catch
                {
                    resolvedWorld = false;
                }
            }

            if (!resolvedWorld && rawFrame.HasValidPose)
            {
                wx = rawFrame.LocalX;
                wy = rawFrame.LocalY;
                wz = rawFrame.LocalZ;
                TryComputeYawDegrees(rawFrame.RotX, rawFrame.RotY, rawFrame.RotZ, rawFrame.RotW, out wyaw);
            }
            else if (!resolvedWorld)
            {
                double hRot = ReadDouble(roleAcc.HorizontalRotation, roleBase, 0.0);
                wyaw = NormalizeDegrees(hRot);
            }

            // 3. 载具设置（FreeFlight / Scale / MotorTorque / BrakeTorque）
            bool freeFlight = false;
            double scale = 1.0;
            double motorTorque = 1600.0;
            double brakeTorque = 800.0;

            if (settingsSub != null)
            {
                SettingsAccessors setAcc = SettingsCache.GetOrAdd(settingsSub.GetType(), t => new SettingsAccessors(t));
                freeFlight = ReadBool(setAcc.FreeFlight, settingsSub);
                scale = RoundFinite(ReadDouble(setAcc.Scale, settingsSub, 1.0), 2, 1.0);
                motorTorque = RoundFinite(ReadDouble(setAcc.MotorTorque, settingsSub, 1600.0), 1, 1600.0);
                brakeTorque = RoundFinite(ReadDouble(setAcc.BrakeTorque, settingsSub, 800.0), 1, 800.0);
            }

            return new ChaosCarStateSnapshot
            {
                is_vehicle = true,
                seat_mode = "driver_only",
                has_health = false,
                has_sync_frame = rawFrame.HasValidPose,
                driver = driver,
                position = new ChaosCarPosition
                {
                    x = RoundFinite(wx, 2, 0.0),
                    y = RoundFinite(wy, 2, 0.0),
                    z = RoundFinite(wz, 2, 0.0),
                },
                yaw = NormalizeDegrees(wyaw),
                is_braking = rawFrame.IsBraking,
                steering_angle = RoundFinite(rawFrame.SteeringAngle, 1, 0.0),
                free_flight = freeFlight,
                scale = scale,
                motor_torque = motorTorque,
                brake_torque = brakeTorque,
            };
        }
        catch
        {
            return null;
        }
    }

    private static ChaosCarRawFrame ReadRawFrame(object? syncSub, out bool fromCurrentFrame)
    {
        fromCurrentFrame = false;
        if (syncSub == null)
            return default;

        SyncAccessors sAcc = SyncCache.GetOrAdd(syncSub.GetType(), t => new SyncAccessors(t));

        // 优先 _frameToSend（专用服务端每次 ServerProcessCmd 必更新）；若未收到则尝试 _currentFrame
        object? frameObj = ReadObj(sAcc.FrameToSend, syncSub);
        if (TryExtractFrame(frameObj, out ChaosCarRawFrame parsed) && parsed.HasValidPose)
            return parsed;

        if (ReadBool(sAcc.HasCurrentFrame, syncSub))
        {
            object? queuedObj = ReadObj(sAcc.CurrentFrame, syncSub);
            if (queuedObj != null)
            {
                QueuedFrameAccessors qAcc = QueuedFrameCache.GetOrAdd(
                    queuedObj.GetType(), t => new QueuedFrameAccessors(t));
                if (TryExtractFrame(ReadObj(qAcc.Frame, queuedObj), out ChaosCarRawFrame queuedParsed) &&
                    queuedParsed.HasValidPose)
                {
                    fromCurrentFrame = true;
                    return queuedParsed;
                }
            }
        }

        return parsed;
    }

    private static ChaosCarRawFrame FilterStalePooledFrame(
        object roleBase,
        int lifeId,
        ChaosCarRawFrame rawFrame,
        bool fromCurrentFrame)
    {
        if (lifeId <= 0)
            return rawFrame;

        PooledLifeFrameState state = LifeStateTable.GetOrCreateValue(roleBase);
        lock (state.SyncRoot)
        {
            if (state.LastLifeId == 0)
            {
                state.LastLifeId = lifeId;
                state.FreshInCurrentLife = true;
                if (rawFrame.HasValidPose)
                {
                    state.LastFrame = rawFrame;
                    state.HasLastFrame = true;
                }
                return rawFrame;
            }

            if (state.LastLifeId != lifeId)
            {
                state.LastLifeId = lifeId;
                state.FreshInCurrentLife = false;
                state.HasStaleCandidate = state.HasLastFrame;
                state.StaleCandidate = state.LastFrame;
            }

            if (!state.FreshInCurrentLife)
            {
                if (fromCurrentFrame)
                {
                    state.FreshInCurrentLife = true;
                    state.HasStaleCandidate = false;
                    if (rawFrame.HasValidPose)
                    {
                        state.LastFrame = rawFrame;
                        state.HasLastFrame = true;
                    }
                    return rawFrame;
                }

                if (rawFrame.HasValidPose && state.HasStaleCandidate && rawFrame.HasSameValues(state.StaleCandidate))
                    return default;

                if (rawFrame.HasValidPose)
                {
                    state.FreshInCurrentLife = true;
                    state.HasStaleCandidate = false;
                    state.LastFrame = rawFrame;
                    state.HasLastFrame = true;
                }
                return rawFrame;
            }

            if (rawFrame.HasValidPose)
            {
                state.LastFrame = rawFrame;
                state.HasLastFrame = true;
            }
            return rawFrame;
        }
    }

    private static int ReadPositiveInt(MemberInfo? member, object target)
    {
        object? raw = ReadObj(member, target);
        if (raw is int i)
            return i > 0 ? i : 0;
        if (raw != null && GameEntityLogic.TryConvertFiniteDouble(raw, out double v) && v > 0.0 && v <= int.MaxValue)
            return (int)Math.Round(v);
        return 0;
    }

    private static bool TryExtractFrame(object? frameObj, out ChaosCarRawFrame result)
    {
        result = default;
        if (frameObj == null)
            return false;

        FrameAccessors fAcc = FrameCache.GetOrAdd(frameObj.GetType(), t => new FrameAccessors(t));
        bool isBraking = ReadBool(fAcc.IsBraking, frameObj);
        double steer = ReadDouble(fAcc.SteeringAngle, frameObj, 0.0);

        object? poseObj = ReadObj(fAcc.Pose, frameObj);
        if (poseObj == null)
        {
            result = new ChaosCarRawFrame(false, 0, 0, 0, 0, 0, 0, 0, isBraking, steer);
            return true;
        }

        PoseAccessors pAcc = PoseCache.GetOrAdd(poseObj.GetType(), t => new PoseAccessors(t));
        object? posObj = ReadObj(pAcc.Position, poseObj);
        object? rotObj = ReadObj(pAcc.Rotation, poseObj);

        double lx = 0, ly = 0, lz = 0;
        if (posObj != null)
        {
            Vec3Accessors vAcc = Vec3Cache.GetOrAdd(posObj.GetType(), t => new Vec3Accessors(t));
            lx = ReadDouble(vAcc.X, posObj, 0.0);
            ly = ReadDouble(vAcc.Y, posObj, 0.0);
            lz = ReadDouble(vAcc.Z, posObj, 0.0);
        }

        double qx = 0, qy = 0, qz = 0, qw = 0;
        bool validRot = false;
        if (rotObj != null)
        {
            QuatAccessors qAcc = QuatCache.GetOrAdd(rotObj.GetType(), t => new QuatAccessors(t));
            qx = ReadDouble(qAcc.X, rotObj, 0.0);
            qy = ReadDouble(qAcc.Y, rotObj, 0.0);
            qz = ReadDouble(qAcc.Z, rotObj, 0.0);
            qw = ReadDouble(qAcc.W, rotObj, 0.0);
            validRot = TryComputeYawDegrees(qx, qy, qz, qw, out _);
        }

        result = new ChaosCarRawFrame(validRot, lx, ly, lz, qx, qy, qz, qw, isBraking, steer);
        return true;
    }

    private static MemberInfo? FindInstanceMember(Type type, string name)
    {
        Type? cur = type;
        while (cur != null && cur != typeof(object))
        {
            PropertyInfo? p = cur.GetProperty(name, AnyInstance | BindingFlags.DeclaredOnly);
            if (p != null && p.GetIndexParameters().Length == 0)
                return p;
            FieldInfo? f = cur.GetField(name, AnyInstance | BindingFlags.DeclaredOnly);
            if (f != null)
                return f;
            cur = cur.BaseType;
        }
        return null;
    }

    private static object? ReadObj(MemberInfo? member, object target)
    {
        if (member == null)
            return null;
        try
        {
            return member switch
            {
                PropertyInfo p => p.GetValue(target, null),
                FieldInfo f => f.GetValue(target),
                _ => null,
            };
        }
        catch
        {
            return null;
        }
    }

    private static bool ReadBool(MemberInfo? member, object target) =>
        ReadObj(member, target) is bool b && b;

    private static double ReadDouble(MemberInfo? member, object target, double fallback)
    {
        object? raw = ReadObj(member, target);
        return GameEntityLogic.TryConvertFiniteDouble(raw, out double v) ? v : fallback;
    }

    private static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);

    private static double RoundFinite(double v, int digits, double fallback)
    {
        if (!IsFinite(v))
            return fallback;
        double r = Math.Round(v, digits, MidpointRounding.AwayFromZero);
        return r == 0.0 ? 0.0 : r;
    }
}
