// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SLDataAPI.Data;
using SLDataAPI.Replay;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Features.Tests;

public sealed class ChaosCarStateProbeTests
{
    private sealed class FakeNonCarRole { }

    private struct FakeVec3
    {
        public float x, y, z;
        public FakeVec3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
    }

    private struct FakeQuat
    {
        public float x, y, z, w;
        public FakeQuat(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; }
    }

    private struct FakePose
    {
        public FakeVec3 position;
        public FakeQuat rotation;
    }

    private struct FakeChaosCarFrame
    {
        public FakePose Pose { get; set; }
        public bool IsBraking { get; set; }
        public float SteeringAngle { get; set; }
    }

    private sealed class ChaosCarSynchronizer
    {
        private FakeChaosCarFrame _frameToSend;

        public void SetFrame(FakeChaosCarFrame frame) => _frameToSend = frame;
    }

    private sealed class ChaosCarSettings
    {
        public bool FreeFlight { get; set; }
        public float Scale { get; set; } = 1f;
        public float MotorTorque { get; set; } = 1600f;
        public float BrakeTorque { get; set; } = 800f;
    }

    private sealed class FakeSubroutineModule
    {
        public object[] AllSubroutines { get; set; } = Array.Empty<object>();
    }

    private sealed class ChaosCarRole
    {
        public object? ThirdpersonInstance { get; set; }
        public object? FirstpersonInstance { get; set; }
        public float HorizontalRotation { get; set; }
        public int UniqueLifeIdentifier { get; set; }
        public FakeSubroutineModule SubroutineModule { get; } = new();
    }

    [Fact]
    public void TryRead_NullOrNonCarRole_ReturnsNull()
    {
        Assert.False(ChaosCarStateProbe.IsChaosCarRole(null));
        Assert.False(ChaosCarStateProbe.IsChaosCarRole(new FakeNonCarRole()));
        Assert.Null(ChaosCarStateProbe.TryRead(null));
        Assert.Null(ChaosCarStateProbe.TryRead(new FakeNonCarRole()));
    }

    [Theory]
    [InlineData(0.0, 0.0, 0.0, 1.0, 0.0)]
    [InlineData(0.0, 0.70710678, 0.0, 0.70710678, 90.0)]
    [InlineData(0.0, 1.0, 0.0, 0.0, 180.0)]
    [InlineData(0.0, -0.70710678, 0.0, 0.70710678, 270.0)]
    public void TryComputeYawDegrees_CardinalQuaternions_ReturnsExpectedYaw(
        double qx, double qy, double qz, double qw, double expectedYaw)
    {
        Assert.True(ChaosCarStateProbe.TryComputeYawDegrees(qx, qy, qz, qw, out double yaw));
        Assert.InRange(Math.Abs(yaw - expectedYaw), 0.0, 0.2);
    }

    [Fact]
    public void TryComputeYawDegrees_ZeroOrNonFiniteQuaternion_ReturnsFalse()
    {
        Assert.False(ChaosCarStateProbe.TryComputeYawDegrees(0, 0, 0, 0, out _));
        Assert.False(ChaosCarStateProbe.TryComputeYawDegrees(double.NaN, 0, 0, 1, out _));
        Assert.False(ChaosCarStateProbe.TryComputeYawDegrees(0, double.PositiveInfinity, 0, 1, out _));
    }

    [Fact]
    public void TryRead_DedicatedServerWithSyncFrame_ExtractsPoseSettingsAndDriver()
    {
        var sync = new ChaosCarSynchronizer();
        sync.SetFrame(new FakeChaosCarFrame
        {
            Pose = new FakePose
            {
                position = new FakeVec3(12.34f, 300.5f, -45.67f),
                rotation = new FakeQuat(0f, 0.70710678f, 0f, 0.70710678f), // yaw = 90°
            },
            IsBraking = true,
            SteeringAngle = -18.46f,
        });
        var settings = new ChaosCarSettings
        {
            FreeFlight = true,
            Scale = 1.5f,
            MotorTorque = 3200f,
            BrakeTorque = 1200f,
        };
        var role = new ChaosCarRole
        {
            ThirdpersonInstance = new object(),
        };
        role.SubroutineModule.AllSubroutines = new object[] { sync, settings };

        var driver = new ChaosCarDriverInfo
        {
            player_id = 5,
            userid = "76561198000000005@steam",
            nickname = "DriverA",
        };

        ChaosCarStateSnapshot? snap = ChaosCarStateProbe.TryRead(
            role,
            driver,
            (object _, object? _, ChaosCarRawFrame raw, out double wx, out double wy, out double wz, out double wyaw) =>
            {
                // 模拟父 Transform 平移 (+100, 0, +200)
                wx = raw.LocalX + 100.0;
                wy = raw.LocalY;
                wz = raw.LocalZ + 200.0;
                ChaosCarStateProbe.TryComputeYawDegrees(raw.RotX, raw.RotY, raw.RotZ, raw.RotW, out wyaw);
                return true;
            });

        Assert.NotNull(snap);
        Assert.True(snap!.is_vehicle);
        Assert.Equal("driver_only", snap.seat_mode);
        Assert.False(snap.has_health);
        Assert.True(snap.has_sync_frame);
        Assert.Equal(112.34, snap.position.x);
        Assert.Equal(300.5, snap.position.y);
        Assert.Equal(154.33, snap.position.z);
        Assert.Equal(90.0, snap.yaw);
        Assert.True(snap.is_braking);
        Assert.Equal(-18.5, snap.steering_angle);
        Assert.True(snap.free_flight);
        Assert.Equal(1.5, snap.scale);
        Assert.Equal(3200.0, snap.motor_torque);
        Assert.Equal(1200.0, snap.brake_torque);
        Assert.NotNull(snap.driver);
        Assert.Equal(5, snap.driver!.player_id);
        Assert.Equal("DriverA", snap.driver.nickname);

        ChaosCarSummary summary = snap.ToSummary();
        Assert.Equal("DrivableChaosCar", summary.type);
        Assert.Equal("driver_only", summary.seat_mode);
        Assert.False(summary.has_health);
        Assert.Equal(90.0, summary.yaw);
        Assert.True(summary.is_braking);
        Assert.True(summary.free_flight);
        Assert.Equal(1.5, summary.scale);
    }

    [Fact]
    public void TryRead_BeforeFirstSyncFrame_UsesFallbackPoseAndMarksHasSyncFrameFalse()
    {
        var sync = new ChaosCarSynchronizer(); // 默认 _frameToSend 为全 0 四元数
        var role = new ChaosCarRole { HorizontalRotation = 225.4f };
        role.SubroutineModule.AllSubroutines = new object[] { sync, new ChaosCarSettings() };

        ChaosCarStateSnapshot? snap = ChaosCarStateProbe.TryRead(
            role,
            driver: null,
            (object _, object? _, ChaosCarRawFrame raw, out double wx, out double wy, out double wz, out double wyaw) =>
            {
                Assert.False(raw.HasValidPose);
                wx = 40.0;
                wy = 995.0;
                wz = -12.0;
                wyaw = 180.0;
                return true;
            });

        Assert.NotNull(snap);
        Assert.False(snap!.has_sync_frame);
        Assert.Equal(40.0, snap.position.x);
        Assert.Equal(995.0, snap.position.y);
        Assert.Equal(-12.0, snap.position.z);
        Assert.Equal(180.0, snap.yaw);
        Assert.Null(snap.driver);

        JObject json = JObject.Parse(JsonConvert.SerializeObject(snap));
        Assert.Null(json["driver"]);
        Assert.Equal("driver_only", json["seat_mode"]!.Value<string>());
        Assert.False(json["has_health"]!.Value<bool>());
    }

    [Fact]
    public void ReplayFrameBuilder_DrivableChaosCar_EmitsVehicleFlagAndLeavesNormalPlayersUnchanged()
    {
        var builder = new ReplayFrameBuilder(ReplayRoomLookup.Empty);

        var lines = builder.ProcessTick(0, new[]
        {
            new ReplayPlayerSample(1, "u1@steam", "Human", "ClassD", "ClassD", "LightContainment", "LczClassDSpawn", 10.0, 20.0, 45, true),
            new ReplayPlayerSample(2, "u2@steam", "CarDriver", "DrivableChaosCar", "OtherAlive", "Surface", "SzGarage", 120.5, -35.2, 270, true, isVehicle: true),
        });

        Assert.Equal(2, lines.Count);
        var human = JObject.Parse(lines[0]);
        var car = JObject.Parse(lines[1]);

        Assert.Null(human["vehicle"]);
        Assert.Null(human["disguise_role"]);

        Assert.True(car["vehicle"]!.Value<bool>());
        Assert.Equal("DrivableChaosCar", car["role_code"]!.Value<string>());
        Assert.Equal("Surface", car["zone_code"]!.Value<string>());
        Assert.Equal("SzGarage", car["room_code"]!.Value<string>());
        Assert.Equal(120.5, car["x"]!.Value<double>());
        Assert.Equal(-35.2, car["z"]!.Value<double>());
        Assert.Equal(270, car["yaw"]!.Value<int>());

        // 退出载具切换回普通角色：立即触发关键帧且移除 vehicle 字段
        var lines2 = builder.ProcessTick(200, new[]
        {
            new ReplayPlayerSample(1, "u1@steam", "Human", "ClassD", "ClassD", "LightContainment", "LczClassDSpawn", 10.0, 20.0, 45, true),
            new ReplayPlayerSample(2, "u2@steam", "CarDriver", "ChaosRifleman", "ChaosInsurgency", "Surface", "SzGarage", 120.5, -35.2, 270, true, isVehicle: false),
        });
        Assert.Single(lines2);
        var dismounted = JObject.Parse(lines2[0]);
        Assert.True(dismounted["kf"]!.Value<bool>());
        Assert.Null(dismounted["vehicle"]);
        Assert.Equal("ChaosRifleman", dismounted["role_code"]!.Value<string>());
    }

    [Fact]
    public void TryRead_SanitizesNonFiniteFieldsHandlesThrowingResolverAndBareRole()
    {
        var sync = new ChaosCarSynchronizer();
        sync.SetFrame(new FakeChaosCarFrame
        {
            Pose = new FakePose
            {
                position = new FakeVec3(float.NaN, float.PositiveInfinity, -2.5f),
                rotation = new FakeQuat(0f, 0f, 0f, 1f),
            },
            IsBraking = false,
            SteeringAngle = float.NaN,
        });
        var settings = new ChaosCarSettings
        {
            FreeFlight = false,
            Scale = float.NaN,
            MotorTorque = float.NegativeInfinity,
            BrakeTorque = float.PositiveInfinity,
        };
        var role = new ChaosCarRole { HorizontalRotation = -90f };
        role.SubroutineModule.AllSubroutines = new object[] { sync, settings };

        // 世界坐标转换回调抛异常时回退本地坐标，所有非有限值按各自默认值安全清洗
        ChaosCarStateSnapshot? snap = ChaosCarStateProbe.TryRead(
            role,
            driver: null,
            (object _, object? _, ChaosCarRawFrame _, out double wx, out double wy, out double wz, out double wyaw) =>
            {
                wx = wy = wz = wyaw = 0;
                throw new InvalidOperationException("transform destroyed");
            });
        Assert.NotNull(snap);
        Assert.Equal(0.0, snap!.position.x);
        Assert.Equal(0.0, snap.position.y);
        Assert.Equal(-2.5, snap.position.z);
        Assert.Equal(0.0, snap.steering_angle);
        Assert.Equal(1.0, snap.scale);
        Assert.Equal(1600.0, snap.motor_torque);
        Assert.Equal(800.0, snap.brake_torque);

        // 空子例程时仍可安全输出默认结构（使用角色 HorizontalRotation 规整到 [0, 360)）
        var bareRole = new ChaosCarRole { HorizontalRotation = -45f };
        ChaosCarStateSnapshot? bareSnap = ChaosCarStateProbe.TryRead(bareRole);
        Assert.NotNull(bareSnap);
        Assert.False(bareSnap!.has_sync_frame);
        Assert.Equal(315.0, bareSnap.yaw);
        Assert.Equal(1.0, bareSnap.scale);
        Assert.Equal(1600.0, bareSnap.motor_torque);
        Assert.Equal(800.0, bareSnap.brake_torque);
    }

    [Fact]
    public void TryRead_PooledRoleReuseWithStaleFrameToSend_FallsBackUntilNewDriverSendsCmd()
    {
        var sync = new ChaosCarSynchronizer();
        var oldDriverFrame = new FakeChaosCarFrame
        {
            Pose = new FakePose
            {
                position = new FakeVec3(120f, 1002f, -45f),
                rotation = new FakeQuat(0f, 0.70710678f, 0f, 0.70710678f),
            },
            IsBraking = true,
            SteeringAngle = 22.5f,
        };
        sync.SetFrame(oldDriverFrame);

        var role = new ChaosCarRole
        {
            UniqueLifeIdentifier = 101,
            ThirdpersonInstance = new object(),
        };
        role.SubroutineModule.AllSubroutines = new object[] { sync, new ChaosCarSettings() };

        ChaosCarStateProbe.WorldPoseResolver spawnpointFallbackResolver =
            (object _, object? _, ChaosCarRawFrame raw, out double wx, out double wy, out double wz, out double wyaw) =>
            {
                if (raw.HasValidPose)
                {
                    wx = raw.LocalX;
                    wy = raw.LocalY;
                    wz = raw.LocalZ;
                    ChaosCarStateProbe.TryComputeYawDegrees(raw.RotX, raw.RotY, raw.RotZ, raw.RotW, out wyaw);
                    return true;
                }
                // 模拟新实例化的 ThirdpersonInstance 初始生成点
                wx = 0.0;
                wy = 995.0;
                wz = 5.0;
                wyaw = 180.0;
                return true;
            };

        // 第 1 位驾驶者（life=101）：正常读取同步帧
        ChaosCarStateSnapshot? life1 = ChaosCarStateProbe.TryRead(role, null, spawnpointFallbackResolver);
        Assert.NotNull(life1);
        Assert.True(life1!.has_sync_frame);
        Assert.Equal(120.0, life1.position.x);
        Assert.True(life1.is_braking);

        // 对象池复用到第 2 位驾驶者（life=102），但 ChaosCarSynchronizer.ResetObject() 未清零 _frameToSend：
        // 连续多 tick 均应识别为残留帧并回退到生成点，避免瞬移至上任驾驶者位置
        role.UniqueLifeIdentifier = 102;
        for (int i = 0; i < 3; i++)
        {
            ChaosCarStateSnapshot? stale = ChaosCarStateProbe.TryRead(role, null, spawnpointFallbackResolver);
            Assert.NotNull(stale);
            Assert.False(stale!.has_sync_frame);
            Assert.Equal(0.0, stale.position.x);
            Assert.Equal(995.0, stale.position.y);
            Assert.Equal(5.0, stale.position.z);
            Assert.Equal(180.0, stale.yaw);
            Assert.False(stale.is_braking);
            Assert.Equal(0.0, stale.steering_angle);
        }

        // 第 2 位驾驶者发出首条真实 Cmd：立刻恢复正常同步帧跟踪
        sync.SetFrame(new FakeChaosCarFrame
        {
            Pose = new FakePose
            {
                position = new FakeVec3(12f, 995f, 8f),
                rotation = new FakeQuat(0f, 0f, 0f, 1f),
            },
            IsBraking = false,
            SteeringAngle = -5f,
        });
        ChaosCarStateSnapshot? life2Fresh = ChaosCarStateProbe.TryRead(role, null, spawnpointFallbackResolver);
        Assert.NotNull(life2Fresh);
        Assert.True(life2Fresh!.has_sync_frame);
        Assert.Equal(12.0, life2Fresh.position.x);
        Assert.Equal(-5.0, life2Fresh.steering_angle);

        // 第 2 位驾驶者后续自行开回上任驾驶者的坐标：本生命期已收到新帧，不再误判为残留
        sync.SetFrame(oldDriverFrame);
        ChaosCarStateSnapshot? life2Revisit = ChaosCarStateProbe.TryRead(role, null, spawnpointFallbackResolver);
        Assert.NotNull(life2Revisit);
        Assert.True(life2Revisit!.has_sync_frame);
        Assert.Equal(120.0, life2Revisit.position.x);
    }
}
