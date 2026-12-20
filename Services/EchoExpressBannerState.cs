// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using Newtonsoft.Json.Linq;

namespace SLDataAPI.Services;

/// <summary>
/// EchoExpress 当前实际生效的语音 / 录音状态，供启动横幅展示。
/// SLDataAPI 自身残留的 voice_* / voice_record_* 键不再驱动这两项能力。
/// </summary>
public sealed class EchoExpressLiveState
{
    public bool Loaded;
    public bool VoiceEnabled;
    public int VoicePort;
    public bool RecordEnabled;
    public int RecordMaxRounds;
}

/// <summary>
/// 启动横幅语音 / 录音事实解析（纯逻辑）：只采用 EchoExpress 实况，忽略 SLDataAPI 残留配置。
/// </summary>
public static class EchoExpressBannerState
{
    public const int DefaultVoicePort = 8082;
    public const int DefaultRecordMaxRounds = 10;

    public static EchoExpressLiveState Unloaded() => new EchoExpressLiveState();

    /// <summary>
    /// 解析 EchoExpress 桥接 status JSON。成功时 <paramref name="state"/>.Loaded 为 true。
    /// </summary>
    public static bool TryParseStatusJson(string? json, out EchoExpressLiveState state)
    {
        state = Unloaded();
        if (string.IsNullOrWhiteSpace(json))
            return false;

        try
        {
            JToken tok = JToken.Parse(json);
            if (tok is not JObject root)
                return false;

            JObject? voice = root["voice"] as JObject;
            JObject? recording = root["recording"] as JObject;
            if (voice == null && recording == null)
                return false;

            bool voiceRunning = ReadBool(voice?["running"]);
            int port = ReadInt(voice?["port"], DefaultVoicePort);
            bool recordEnabled = ReadBool(recording?["enabled"]);
            int maxRounds = ReadInt(recording?["max_rounds"], DefaultRecordMaxRounds);

            state = new EchoExpressLiveState
            {
                Loaded = true,
                VoiceEnabled = voiceRunning,
                VoicePort = port > 0 ? port : DefaultVoicePort,
                RecordEnabled = recordEnabled,
                RecordMaxRounds = maxRounds,
            };
            return true;
        }
        catch
        {
            state = Unloaded();
            return false;
        }
    }

    /// <summary>由 EchoExpress 配置或运行时快照构造已加载状态。</summary>
    public static EchoExpressLiveState FromRuntime(
        bool voiceEnabled,
        int voicePort,
        bool recordEnabled,
        int recordMaxRounds)
    {
        return new EchoExpressLiveState
        {
            Loaded = true,
            VoiceEnabled = voiceEnabled,
            VoicePort = voicePort > 0 ? voicePort : DefaultVoicePort,
            RecordEnabled = recordEnabled,
            RecordMaxRounds = recordMaxRounds,
        };
    }

    private static bool ReadBool(JToken? token) =>
        token is JValue v && v.Type == JTokenType.Boolean && v.Value<bool>();

    private static int ReadInt(JToken? token, int fallback)
    {
        if (token is not JValue v)
            return fallback;
        if (v.Type == JTokenType.Integer)
        {
            try { return Convert.ToInt32(v.Value); }
            catch { return fallback; }
        }
        return fallback;
    }
}
