// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System;
using System.IO;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.Auth.Tests;

public class ErrorMessageSanitizerTests
{
    [Fact]
    public void SanitizeForClient_RedactsWindowsQuotedAndUnquotedAbsolutePaths()
    {
        string ioMsg = @"Could not find file 'C:\Users\ServerAdmin\AppData\Roaming\SCP Secret Laboratory\LabAPI\configs\7777\SLDataAPI\apikey.config'.";
        string clean = ErrorMessageSanitizer.SanitizeForClient(ioMsg);
        Assert.Equal("Could not find file 'apikey.config'.", clean);
        Assert.DoesNotContain(@"C:\", clean);
        Assert.DoesNotContain("ServerAdmin", clean);
        Assert.DoesNotContain("AppData", clean);

        string unquotedWithSpaces = @"Error opening C:\Program Files\SCP Secret Laboratory\SCPSL_Data\config.yml because locked";
        string cleanUnquoted = ErrorMessageSanitizer.SanitizeForClient(unquotedWithSpaces);
        Assert.Equal("Error opening config.yml because locked", cleanUnquoted);
        Assert.DoesNotContain(@"C:\", cleanUnquoted);
        Assert.DoesNotContain("Program Files", cleanUnquoted);

        string forwardWin = "Failed reading D:/Games/SCPSL/secret.json.";
        Assert.Equal("Failed reading secret.json.", ErrorMessageSanitizer.SanitizeForClient(forwardWin));

        string devicePrefix = @"Access denied to \\?\C:\SecretRoot\private\sld_tls.pwd";
        string cleanDev = ErrorMessageSanitizer.SanitizeForClient(devicePrefix);
        Assert.Equal("Access denied to sld_tls.pwd", cleanDev);
        Assert.DoesNotContain("SecretRoot", cleanDev);
    }

    [Fact]
    public void SanitizeForClient_RedactsUnixAbsolutePathsUncPathsAndFileUris()
    {
        string unixQuoted = "Access to the path '/home/ubuntu/SCP Secret Laboratory/configs/7777/SLDataAPI/sld_tls.pwd' is denied.";
        string cleanUnix = ErrorMessageSanitizer.SanitizeForClient(unixQuoted);
        Assert.Equal("Access to the path 'sld_tls.pwd' is denied.", cleanUnix);
        Assert.DoesNotContain("/home/ubuntu", cleanUnix);

        string unixUnquoted = "Failed to open /etc/shadow and /var/lib/scpsl/data.yml.";
        string cleanUnquoted = ErrorMessageSanitizer.SanitizeForClient(unixUnquoted);
        Assert.Equal("Failed to open shadow and data.yml.", cleanUnquoted);
        Assert.DoesNotContain("/etc/", cleanUnquoted);
        Assert.DoesNotContain("/var/lib", cleanUnquoted);

        string dirPath = "Directory '/srv/scpsl/secret_dir/' not found";
        Assert.Equal("Directory '<path>' not found", ErrorMessageSanitizer.SanitizeForClient(dirPath));

        string unc = @"Cannot reach \\fileserver01\private_share\keys\cert.pfx";
        string cleanUnc = ErrorMessageSanitizer.SanitizeForClient(unc);
        Assert.Equal("Cannot reach cert.pfx", cleanUnc);
        Assert.DoesNotContain("fileserver01", cleanUnc);

        string fileUri = "Assembly load error at file:///opt/scpsl/plugins/SLDataAPI.dll";
        string cleanUri = ErrorMessageSanitizer.SanitizeForClient(fileUri);
        Assert.Equal("Assembly load error at SLDataAPI.dll", cleanUri);
        Assert.DoesNotContain("/opt/scpsl", cleanUri);
    }

    [Fact]
    public void SanitizeForClient_PreservesApiRoutesUrlsAndNormalText()
    {
        string apiErr = "该端点仅支持 WebSocket GET 升级（请通过原生 TLS 连接 /control/danger/terminal/ws）";
        Assert.Equal(apiErr, ErrorMessageSanitizer.SanitizeForClient(apiErr));

        string wsRoute = "未授权访问 /ws/control 或 /get_sl_data";
        Assert.Equal(wsRoute, ErrorMessageSanitizer.SanitizeForClient(wsRoute));

        string urlMsg = "请前往 https://github.com/DNTOF/SLDataAPI/releases 或 http://example.com/a/b 手动更新";
        Assert.Equal(urlMsg, ErrorMessageSanitizer.SanitizeForClient(urlMsg));

        string wsUrlMsg = "请连接 wss://127.0.0.1:8080/ws/control 或 ws://127.0.0.1:8081/status";
        Assert.Equal(wsUrlMsg, ErrorMessageSanitizer.SanitizeForClient(wsUrlMsg));

        string enumMsg = "未知 action: foo（支持 status/list/play/next/stop）";
        Assert.Equal(enumMsg, ErrorMessageSanitizer.SanitizeForClient(enumMsg));

        string spacedChoices = "未知 action: x（支持 restart / end / start）";
        Assert.Equal(spacedChoices, ErrorMessageSanitizer.SanitizeForClient(spacedChoices));
    }

    [Fact]
    public void SanitizeException_HandlesNullAndRedactsIoExceptionPath()
    {
        Assert.Equal(Localization.InternalError, ErrorMessageSanitizer.SanitizeException(null));

        var ex = new FileNotFoundException("Could not find file '/srv/internal/secret/keys.json'.");
        string msg = ErrorMessageSanitizer.SanitizeException(ex);
        Assert.Equal("Could not find file 'keys.json'.", msg);
        Assert.DoesNotContain("/srv/internal", msg);
    }
}
