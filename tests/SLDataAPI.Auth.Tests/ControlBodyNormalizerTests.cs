// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using Newtonsoft.Json.Linq;
using SLDataAPI.Auth;
using SLDataAPI.Control;
using Xunit;

namespace SLDataAPI.Auth.Tests;

/// <summary>
/// H-1 回归测试：HTTP 请求体 JSON 对象校验与规范化重序列化，以及 EndpointAcl.IsWriteOperation 对畸形/非标准 JSON 的 fail-closed 写判定。
/// </summary>
public sealed class ControlBodyNormalizerTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \r\n\t  ")]
    public void TryNormalizeJsonObjectBody_AllowsEmptyOrWhitespace(string? raw)
    {
        Assert.True(ControlRequestBodyNormalizer.TryNormalizeJsonObjectBody(raw, out string normalized, out string err));
        Assert.Equal("", normalized);
        Assert.Equal("", err);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("[1,2,3]")]
    [InlineData("\"list\"")]
    [InlineData("123")]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData("null")]
    [InlineData("{broken")]
    [InlineData("not-json")]
    [InlineData("{\"action\":\"list\"}{\"action\":\"add\"}")]
    [InlineData("{\"action\":\"list\"} trailing")]
    [InlineData("{\"action\":\"add\"}\u0000")]
    [InlineData("{\"action\":\"list\"}\u0000")]
    [InlineData("\u0000")]
    [InlineData("/* only comment */")]
    public void TryNormalizeJsonObjectBody_RejectsNonObjectInvalidTrailingAndNul(string raw)
    {
        Assert.False(ControlRequestBodyNormalizer.TryNormalizeJsonObjectBody(raw, out string normalized, out string err));
        Assert.Equal("", normalized);
        Assert.False(string.IsNullOrWhiteSpace(err));
    }

    [Fact]
    public void TryNormalizeJsonObjectBody_CanonicalizesNonStandardVariantsBeforeAcl()
    {
        // 单引号键/值、无引号键、块注释与行注释经规范化后均输出标准 Formatting.None JSON 对象，
        // 后续 EndpointAcl 与 ControlController 看到的是完全一致的标准文本。
        string[] writeVariants =
        {
            "{'action':'add','target':'1','item':'Lantern'}",
            "{'action':\"clear\",'target':'1'}",
            "{action:\"add\",target:\"1\",item:\"Lantern\"}",
            "{action:'disable',name:'TestPlugin'}",
            "{/* 块注释 */ \"action\": \"add\", \"target\": \"1\"}",
            "{\n// 行注释\n\"action\":\"clear\",\"target\":\"1\"\n}",
            "{\"action\":/* 嵌入式注释 */\"set\",\"target\":\"1\"}",
            "{\"action\":\"list\",\"action\":\"add\"}",
        };

        string[] readDefaultEndpoints =
        {
            "/control/player/inventory",
            "/control/plugins",
            "/control/plugins/slplayer",
        };

        foreach (string raw in writeVariants)
        {
            // 1. 即使直接绕过规范化进入 EndpointAcl，非标准变体（除最后一条标准重复键外）也必须 fail-closed 判定为写
            foreach (string endpoint in readDefaultEndpoints)
                Assert.True(EndpointAcl.IsWriteOperation(endpoint, raw), $"raw variant bypassed ACL on {endpoint}: {raw}");

            // 2. 经 HTTP 规范化后，输出标准无空白 JSON 对象，ACL 仍精确判定为写
            Assert.True(ControlRequestBodyNormalizer.TryNormalizeJsonObjectBody(raw, out string normalized, out string err),
                $"expected canonicalization success for {raw}, err={err}");
            Assert.StartsWith("{", normalized);
            Assert.EndsWith("}", normalized);
            Assert.DoesNotContain("\n", normalized);
            Assert.DoesNotContain("/*", normalized);

            foreach (string endpoint in readDefaultEndpoints)
                Assert.True(EndpointAcl.IsWriteOperation(endpoint, normalized), $"canonical body bypassed ACL on {endpoint}: {normalized}");
        }
    }

    [Fact]
    public void TryNormalizeJsonObjectBody_PreservesIsoTimestampStringsWithoutDateMangling()
    {
        const string raw = "{ \"ts\": \"2026-12-13T08:00:00+08:00\", \"action\": \"list\" }";
        Assert.True(ControlRequestBodyNormalizer.TryNormalizeJsonObjectBody(raw, out string normalized, out _));
        Assert.Equal("{\"ts\":\"2026-12-13T08:00:00+08:00\",\"action\":\"list\"}", normalized);
    }

    [Theory]
    [InlineData("/control/player/inventory")]
    [InlineData("/control/plugins")]
    [InlineData("/control/plugins/slplayer")]
    [InlineData("/control/admin/state")]
    [InlineData("/control/player/data")]
    [InlineData("/control/dummies")]
    [InlineData("/control/reports")]
    [InlineData("/control/round/wave")]
    public void EndpointAcl_IsWriteOperation_FailsClosedOnNonStandardOrMalformedBodies(string path)
    {
        string[] adversarialBodies =
        {
            "{'action':'add'}",
            "{\"action\":'add'}",
            "{action:\"add\"}",
            "{/* comment */\"action\":\"add\"}",
            "{\n// comment\n\"action\":\"add\"}",
            "{\"action\":\"add\"}\u0000",
            "{\"action\":\"list\"}\u0000",
            "\u0000",
            "[]",
            "[\"list\"]",
            "\"list\"",
            "123",
            "true",
            "null",
            "{\"action\":\"list\",}",
            "{\"action\":\"list\"}{\"action\":\"add\"}",
            "{\"meta\":{\"nested\":'single'}}",
            "{\"meta\":[/* comment */1]}",
            "{\"text\":\"bad\\xescape\"}",
            "not-valid-json",
        };

        foreach (string body in adversarialBodies)
        {
            Assert.True(
                EndpointAcl.IsWriteOperation(path, body, scpsl15: true),
                $"EndpointAcl failed open for path={path}, body={body}");
            Assert.True(
                EndpointAcl.IsWriteOperation(path, body, scpsl15: false),
                $"EndpointAcl (14.x) failed open for path={path}, body={body}");
        }
    }

    [Theory]
    [InlineData("/control/player/inventory")]
    [InlineData("/control/plugins")]
    [InlineData("/control/plugins/slplayer")]
    [InlineData("/control/player/data")]
    [InlineData("/control/dummies")]
    [InlineData("/control/reports")]
    [InlineData("/control/round/wave")]
    [InlineData("/control/cassie")]
    [InlineData("/control/admin/outline")]
    [InlineData("/control/admin/display")]
    public void EndpointAcl_ActionDispatchedEndpoints_FailClosedOnNonStringActionTypes(string path)
    {
        string[] nonStringActions =
        {
            "{\"action\":123}",
            "{\"action\":true}",
            "{\"action\":false}",
            "{\"action\":{}}",
            "{\"action\":[]}",
        };

        foreach (string body in nonStringActions)
        {
            Assert.True(
                EndpointAcl.IsWriteOperation(path, body, scpsl15: true),
                $"EndpointAcl failed open on non-string action for path={path}, body={body}");
            Assert.True(
                EndpointAcl.IsWriteOperation(path, body, scpsl15: false),
                $"EndpointAcl (14.x) failed open on non-string action for path={path}, body={body}");
        }
    }

    [Theory]
    [InlineData("/control/player/inventory", "", false)]
    [InlineData("/control/player/inventory", "{}", false)]
    [InlineData("/control/player/inventory", "{\"target\":\"2\"}", false)]
    [InlineData("/control/player/inventory", "{\"target\":\"2\",\"action\":null}", false)]
    [InlineData("/control/player/inventory", "{\"target\":\"2\",\"action\":\"list\"}", false)]
    [InlineData("/control/player/inventory", "{\"target\":\"2\",\"action\":\"add\"}", true)]
    [InlineData("/control/plugins", "", false)]
    [InlineData("/control/plugins", "{}", false)]
    [InlineData("/control/plugins", "{\"action\":null}", false)]
    [InlineData("/control/plugins", "{\"action\":\"enable\",\"name\":\"Foo\"}", true)]
    [InlineData("/control/plugins/slplayer", "", false)]
    [InlineData("/control/plugins/slplayer", "{}", false)]
    [InlineData("/control/plugins/slplayer", "{\"action\":\"status\"}", false)]
    [InlineData("/control/plugins/slplayer", "{\"action\":\"list\"}", false)]
    [InlineData("/control/plugins/slplayer", "{\"action\":\"reload\"}", true)]
    public void EndpointAcl_ReadDefaultEndpoints_StillClassifyValidJsonAccurately(string path, string body, bool expectedWrite)
    {
        Assert.Equal(expectedWrite, EndpointAcl.IsWriteOperation(path, body));
    }

    [Fact]
    public void TryNormalizeWsCallBody_AcceptsNullAndObject_RejectsScalarsAndArrays()
    {
        Assert.True(ControlRequestBodyNormalizer.TryNormalizeWsCallBody(null, out string empty1, out _));
        Assert.Equal("", empty1);

        Assert.True(ControlRequestBodyNormalizer.TryNormalizeWsCallBody(JValue.CreateNull(), out string empty2, out _));
        Assert.Equal("", empty2);

        Assert.True(ControlRequestBodyNormalizer.TryNormalizeWsCallBody(new JObject { ["action"] = "list" }, out string objJson, out _));
        Assert.Equal("{\"action\":\"list\"}", objJson);

        Assert.False(ControlRequestBodyNormalizer.TryNormalizeWsCallBody(new JArray(1, 2), out _, out _));
        Assert.False(ControlRequestBodyNormalizer.TryNormalizeWsCallBody(new JValue("raw"), out _, out _));
        Assert.False(ControlRequestBodyNormalizer.TryNormalizeWsCallBody(new JValue(42), out _, out _));
        Assert.False(ControlRequestBodyNormalizer.TryNormalizeWsCallBody(new JValue(true), out _, out _));
    }
}
