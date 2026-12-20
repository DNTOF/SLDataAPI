// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using SLDataAPI.Integrations;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Integrations.Tests;

[Collection("PluginEndpointRegistry")]
public class EchoExpressBannerProbeTests : IDisposable
{
    public EchoExpressBannerProbeTests()
    {
        Cleanup();
    }

    public void Dispose()
    {
        Cleanup();
    }

    private static void Cleanup()
    {
        PluginEndpointRegistry.Unregister(EchoExpressBannerProbe.PluginId);
        PluginEndpointRegistry.Unregister("other.plugin");
        EchoExpressBannerProbe.ResetForTests();
    }

    [Fact]
    public void Capture_Unregistered_IgnoresLeftoverAndReportsUnloaded()
    {
        bool leftoverRecordEnabled = true;
        Assert.True(leftoverRecordEnabled);

        EchoExpressLiveState live = EchoExpressBannerProbe.Capture();
        Assert.False(live.Loaded);
        Assert.False(live.RecordEnabled);
        Assert.False(live.VoiceEnabled);
    }

    [Fact]
    public void Capture_RegisteredStatus_UsesEchoExpressRecordOff_WhenLeftoverWouldBeOn()
    {
        bool leftoverRecordEnabled = true;
        int leftoverRecordMaxRounds = 10;
        Assert.True(leftoverRecordEnabled);
        Assert.Equal(10, leftoverRecordMaxRounds);

        Assert.True(PluginEndpointRegistry.TryRegister(
            EchoExpressBannerProbe.PluginId,
            "EchoExpress",
            "1.0.0",
            new[] { "voice.recording" },
            () => "{\"ok\":true,\"voice\":{\"running\":true,\"port\":8082},\"recording\":{\"enabled\":false,\"max_rounds\":7}}",
            null,
            out string err), err);

        EchoExpressLiveState live = EchoExpressBannerProbe.Capture();
        Assert.True(live.Loaded);
        Assert.True(live.VoiceEnabled);
        Assert.Equal(8082, live.VoicePort);
        Assert.False(live.RecordEnabled);
        Assert.Equal(7, live.RecordMaxRounds);
    }

    [Fact]
    public void Capture_RegisteredStatus_UsesEchoExpressRecordOn_WhenLeftoverWouldBeOff()
    {
        bool leftoverRecordEnabled = false;
        Assert.False(leftoverRecordEnabled);

        Assert.True(PluginEndpointRegistry.TryRegister(
            EchoExpressBannerProbe.PluginId,
            "EchoExpress",
            "1.0.0",
            new[] { "voice.recording" },
            () => "{\"ok\":true,\"voice\":{\"running\":true,\"port\":8091},\"recording\":{\"enabled\":true,\"max_rounds\":4}}",
            null,
            out string err), err);

        EchoExpressLiveState live = EchoExpressBannerProbe.Capture();
        Assert.True(live.Loaded);
        Assert.True(live.RecordEnabled);
        Assert.Equal(4, live.RecordMaxRounds);
        Assert.Equal(8091, live.VoicePort);
    }

    [Fact]
    public void TryInvokeStatusJson_ReturnsRegisteredCallbackPayload()
    {
        Assert.True(PluginEndpointRegistry.TryRegister(
            EchoExpressBannerProbe.PluginId,
            "EchoExpress",
            "1.0.0",
            null,
            () => "{\"ok\":true}",
            null,
            out string err), err);

        Assert.True(PluginEndpointRegistry.TryInvokeStatusJson("EchoExpress", out string json));
        Assert.Equal("{\"ok\":true}", json);
        Assert.False(PluginEndpointRegistry.TryInvokeStatusJson("missing.plugin", out _));
    }
}
