// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Text;
using SLDataAPI.Services;
using Xunit;

namespace SLDataAPI.WebDav.Tests;

public sealed class WebDavBoundaryAndConcurrencyTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("https:///only-path")]
    [InlineData("https://")]
    [InlineData("http://dav.example.com/rec/")]
    [InlineData("file:///tmp/rec/")]
    [InlineData("javascript:alert(1)")]
    public void TryValidate_RejectsInvalidHostlessAndNonHttpsUrls(string? url)
    {
        var opt = new WebDavUploadOptions { Url = url ?? "", TimeoutSeconds = 10, MaxRetries = 1, RetryIntervalSeconds = 0 };
        Assert.False(WebDavUploader.TryValidate(opt, out string err));
        Assert.False(string.IsNullOrEmpty(err));
    }

    [Fact]
    public void TryValidate_RejectsNullOptionsAndInvalidNumericBounds()
    {
        Assert.False(WebDavUploader.TryValidate(null, out _));
        Assert.False(WebDavUploader.TryValidate(new WebDavUploadOptions { Url = "https://dav.example.com/", TimeoutSeconds = 0 }, out _));
        Assert.False(WebDavUploader.TryValidate(new WebDavUploadOptions { Url = "https://dav.example.com/", TimeoutSeconds = -5 }, out _));
        Assert.False(WebDavUploader.TryValidate(new WebDavUploadOptions { Url = "https://dav.example.com/", TimeoutSeconds = 10, MaxRetries = -1 }, out _));
        Assert.False(WebDavUploader.TryValidate(new WebDavUploadOptions { Url = "https://dav.example.com/", TimeoutSeconds = 10, RetryIntervalSeconds = -1 }, out _));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("/path/to/..")]
    [InlineData(@"C:\dir\..")]
    [InlineData("voice.zip\0.txt")]
    [InlineData("/only/trailing/slash/")]
    public void BuildRemoteUrl_RejectsEmptyDotDotAndNullByteFilenames(string badFileName)
    {
        Assert.Throws<ArgumentException>(() =>
            WebDavUploader.BuildRemoteUrl("https://dav.example.com/rec/", "sub", badFileName));
    }

    [Fact]
    public void BuildRemoteUrl_ExtractsWindowsBackslashFilenameOnAnyPlatform_AndStripsTraversalPrefix()
    {
        // Linux 上 Path.GetFileName 不识别 '\'；BuildRemoteUrl 必须跨平台剥离目录并防穿越
        string fromWinPath = WebDavUploader.BuildRemoteUrl(
            "https://dav.example.com/rec/",
            @"..\..\/  .. /server-1/\./sub",
            @"..\..\secret\voice_round_9.zip");
        Assert.Equal("https://dav.example.com/rec/server-1/sub/voice_round_9.zip", fromWinPath);
        Assert.DoesNotContain("..", fromWinPath);
        Assert.DoesNotContain("%5C", fromWinPath, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildRemoteUrl_PreservesQueryStringAndReplacesAllPlaceholders()
    {
        string withQuery = WebDavUploader.BuildRemoteUrl(
            "https://dav.example.com/rec/?sig=abc",
            "2026",
            "round 1.zip");
        Assert.Equal("https://dav.example.com/rec/2026/round%201.zip?sig=abc", withQuery);

        string multiPlaceholder = WebDavUploader.BuildRemoteUrl(
            "https://dav.example.com/{filename}/meta?name={file}&dup={FILENAME}",
            "ignored",
            "a.zip");
        Assert.Equal("https://dav.example.com/a.zip/meta?name=a.zip&dup=a.zip", multiPlaceholder);
    }

    [Fact]
    public void Enqueue_EmptyCredentials_OmitsAuthorizationHeaderAndSendsOverwriteT()
    {
        var handler = new RecordingHandler
        {
            OnSend = (_, __) => new HttpResponseMessage(HttpStatusCode.OK),
        };
        var opt = new WebDavUploadOptions
        {
            Enabled = true,
            Url = "https://dav.example.com/rec/",
            Username = "",
            Password = "",
            TimeoutSeconds = 10,
            MaxRetries = 0,
            RetryIntervalSeconds = 0,
        };
        using var uploader = new WebDavUploader(opt, handler);
        using var zip = CreateTempZip();

        uploader.Enqueue(zip.Path);
        Assert.True(uploader.WaitUntilIdle(TimeSpan.FromSeconds(5)));

        Assert.Equal(1, handler.CallCount);
        Assert.True(handler.Requests.TryPeek(out var req));
        Assert.Equal(HttpMethod.Put, req.Method);
        Assert.False(req.HasAuthorization);
        Assert.Equal("T", req.Overwrite);
        Assert.Equal("application/zip", req.ContentType);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, false)]
    [InlineData(HttpStatusCode.Unauthorized, false)]
    [InlineData(HttpStatusCode.Forbidden, false)]
    [InlineData(HttpStatusCode.NotFound, false)]
    [InlineData(HttpStatusCode.MethodNotAllowed, false)]
    [InlineData(HttpStatusCode.Conflict, false)]
    [InlineData(HttpStatusCode.PreconditionFailed, false)]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, false)]
    [InlineData(HttpStatusCode.UnsupportedMediaType, false)]
    [InlineData(HttpStatusCode.RequestTimeout, true)]
    [InlineData((HttpStatusCode)429, true)]
    [InlineData(HttpStatusCode.InternalServerError, true)]
    [InlineData(HttpStatusCode.BadGateway, true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, true)]
    [InlineData(HttpStatusCode.GatewayTimeout, true)]
    public void StatusCodes_RetryabilityMatrix_MatchesPolicy(HttpStatusCode code, bool expectedRetryable)
    {
        Assert.Equal(expectedRetryable, WebDavUploader.IsRetryableStatus(code));
    }

    [Fact]
    public void Enqueue_TimeoutAndIoException_RetriesUntilSuccess()
    {
        var handler = new RecordingHandler
        {
            OnSend = (_, n) =>
            {
                if (n == 1) throw new TaskCanceledException("simulated timeout");
                if (n == 2) throw new IOException("transient read error");
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            },
        };
        var opt = new WebDavUploadOptions
        {
            Enabled = true,
            Url = "https://dav.example.com/rec/",
            TimeoutSeconds = 10,
            MaxRetries = 3,
            RetryIntervalSeconds = 0,
        };
        using var uploader = new WebDavUploader(opt, handler);
        using var zip = CreateTempZip();

        uploader.Enqueue(zip.Path);
        Assert.True(uploader.WaitUntilIdle(TimeSpan.FromSeconds(5)));
        Assert.Equal(3, handler.CallCount);
    }

    [Fact]
    public void Safe_RedactsRawPasswordUrlEncodedPasswordAndBase64BasicToken()
    {
        const string user = "dav-user";
        const string pass = "p@ss/w:rd+123=";
        string b64Token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{pass}"));
        string escapedPass = Uri.EscapeDataString(pass);

        var opt = new WebDavUploadOptions
        {
            Enabled = true,
            Url = "https://dav.example.com/rec/",
            Username = user,
            Password = pass,
            TimeoutSeconds = 10,
        };
        using var uploader = new WebDavUploader(opt, new RecordingHandler());

        string raw = $"fail user={user} raw={pass} enc={escapedPass} token={b64Token} hdr=Basic {b64Token}";
        string safe = uploader.Safe(raw);

        Assert.DoesNotContain(user, safe);
        Assert.DoesNotContain(pass, safe);
        Assert.DoesNotContain(escapedPass, safe);
        Assert.DoesNotContain(b64Token, safe);
    }

    [Fact]
    public void Enqueue_QueueOverflow_DropsExcessAndLogsWarning()
    {
        using var releaseFirst = new ManualResetEventSlim(false);
        using var firstStarted = new ManualResetEventSlim(false);
        var logs = new ConcurrentQueue<string>();

        var handler = new RecordingHandler
        {
            OnSend = (_, n) =>
            {
                if (n == 1)
                {
                    firstStarted.Set();
                    releaseFirst.Wait(TimeSpan.FromSeconds(5));
                }
                return new HttpResponseMessage(HttpStatusCode.Created);
            },
        };

        var opt = new WebDavUploadOptions
        {
            Enabled = true,
            Url = "https://dav.example.com/rec/",
            TimeoutSeconds = 10,
            MaxRetries = 0,
            RetryIntervalSeconds = 0,
        };
        using var uploader = new WebDavUploader(opt, handler, (lvl, msg) => logs.Enqueue(lvl + ":" + msg));
        using var zip = CreateTempZip();

        // 触发第 1 个任务进入阻塞状态，随后塞满 16 个排队槽并额外再塞 4 个触发丢弃
        uploader.Enqueue(zip.Path);
        Assert.True(firstStarted.Wait(TimeSpan.FromSeconds(5)));

        for (int i = 0; i < WebDavUploader.MaxQueuedJobs + 4; i++)
            uploader.Enqueue(zip.Path);

        releaseFirst.Set();
        Assert.True(uploader.WaitUntilIdle(TimeSpan.FromSeconds(10)));

        Assert.Equal(1 + WebDavUploader.MaxQueuedJobs, handler.CallCount);
        Assert.Contains(logs, l => l.StartsWith("warn:") && l.Contains("队列已满"));
    }

    [Fact]
    public async Task ConcurrentEnqueueWaitAndDispose_NeverThrowsObjectDisposedException()
    {
        var handler = new RecordingHandler
        {
            OnSend = (_, __) => new HttpResponseMessage(HttpStatusCode.Created),
        };
        var opt = new WebDavUploadOptions
        {
            Enabled = true,
            Url = "https://dav.example.com/rec/",
            TimeoutSeconds = 10,
            MaxRetries = 0,
            RetryIntervalSeconds = 0,
        };
        using var zip = CreateTempZip();

        for (int round = 0; round < 5; round++)
        {
            var uploader = new WebDavUploader(opt, handler);
            var errors = new ConcurrentQueue<Exception>();
            using var go = new ManualResetEventSlim(false);

            var tEnqueue = Task.Run(() =>
            {
                go.Wait();
                try
                {
                    for (int i = 0; i < 40; i++)
                        uploader.Enqueue(zip.Path);
                }
                catch (Exception ex) { errors.Enqueue(ex); }
            });

            var tWait = Task.Run(() =>
            {
                go.Wait();
                try
                {
                    for (int i = 0; i < 20; i++)
                        uploader.WaitUntilIdle(TimeSpan.FromMilliseconds(10));
                }
                catch (Exception ex) { errors.Enqueue(ex); }
            });

            var tDispose1 = Task.Run(() =>
            {
                go.Wait();
                Thread.Sleep(5);
                try { uploader.Dispose(); }
                catch (Exception ex) { errors.Enqueue(ex); }
            });

            var tDispose2 = Task.Run(() =>
            {
                go.Wait();
                Thread.Sleep(5);
                try { uploader.Dispose(); }
                catch (Exception ex) { errors.Enqueue(ex); }
            });

            go.Set();
            await Task.WhenAll(tEnqueue, tWait, tDispose1, tDispose2).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Empty(errors);
        }
    }

    [Fact]
    public void Dispose_DuringSlowRetryableFailure_DoesNotThrowOrLeakBackgroundCrash()
    {
        var started = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        var handler = new RecordingHandler
        {
            OnSend = (_, _) =>
            {
                started.Set();
                release.Wait(TimeSpan.FromSeconds(5));
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            },
        };
        var opt = new WebDavUploadOptions
        {
            Enabled = true,
            Url = "https://dav.example.com/rec/",
            TimeoutSeconds = 10,
            MaxRetries = 3,
            RetryIntervalSeconds = 1,
        };

        using var zip = CreateTempZip();
        var uploader = new WebDavUploader(opt, handler);
        uploader.Enqueue(zip.Path);
        Assert.True(started.Wait(TimeSpan.FromSeconds(5)));

        // Dispose cancels and rejoins cleanly even when worker completes a retryable response mid-teardown.
        Task.Run(() =>
        {
            Thread.Sleep(50);
            release.Set();
        });

        uploader.Dispose();
        uploader.Enqueue(zip.Path);
        Assert.True(uploader.WaitUntilIdle(TimeSpan.FromMilliseconds(100)));
    }

    [Fact]
    public void DefaultHandler_DisablesAutoRedirectAndCookies_AndTryValidateRejectsUserInfo()
    {
        using HttpClientHandler handler = WebDavUploader.CreateDefaultHandler();
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);

        var withUserInfo = new WebDavUploadOptions
        {
            Enabled = true,
            Url = "https://alice:secret@dav.example.com/rec/",
            TimeoutSeconds = 10,
        };
        Assert.False(WebDavUploader.TryValidate(withUserInfo, out string err));
        Assert.Contains("userinfo", err, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RedirectResponse_IsRejectedWithoutRetryAndDoesNotLeakFollowup()
    {
        var logs = new ConcurrentQueue<string>();
        var handler = new RecordingHandler
        {
            OnSend = (_, _) =>
            {
                var r = new HttpResponseMessage(HttpStatusCode.Redirect);
                r.Headers.Location = new Uri("http://169.254.169.254/latest/meta-data/");
                return r;
            },
        };
        var opt = new WebDavUploadOptions
        {
            Enabled = true,
            Url = "https://dav.example.com/rec/",
            Username = "u",
            Password = "p",
            TimeoutSeconds = 10,
            MaxRetries = 3,
            RetryIntervalSeconds = 0,
        };

        using var uploader = new WebDavUploader(opt, handler, (lvl, msg) => logs.Enqueue(lvl + ":" + msg));
        using var zip = CreateTempZip();
        uploader.Enqueue(zip.Path);
        Assert.True(uploader.WaitUntilIdle(TimeSpan.FromSeconds(5)));

        Assert.Equal(1, handler.CallCount);
        Assert.Contains(logs, l => l.Contains("重定向"));
    }

    [Fact]
    public void Enqueue_SymlinkLocalFile_IsRejectedWithoutUploading()
    {
        if (OperatingSystem.IsWindows())
            return;

        var logs = new ConcurrentQueue<string>();
        var handler = new RecordingHandler
        {
            OnSend = (_, _) => new HttpResponseMessage(HttpStatusCode.Created),
        };
        var opt = new WebDavUploadOptions
        {
            Enabled = true,
            Url = "https://dav.example.com/rec/",
            TimeoutSeconds = 10,
            MaxRetries = 0,
            RetryIntervalSeconds = 0,
        };

        using var zip = CreateTempZip();
        string linkPath = Path.Combine(Path.GetTempPath(), "webdav_sym_" + Guid.NewGuid().ToString("N") + ".zip");
        File.CreateSymbolicLink(linkPath, zip.Path);
        try
        {
            using var uploader = new WebDavUploader(opt, handler, (lvl, msg) => logs.Enqueue(lvl + ":" + msg));
            uploader.Enqueue(linkPath);
            Assert.True(uploader.WaitUntilIdle(TimeSpan.FromSeconds(5)));

            Assert.Equal(0, handler.CallCount);
            Assert.Contains(logs, l => l.Contains("符号链接"));
        }
        finally
        {
            try { File.Delete(linkPath); } catch { }
        }
    }

    private static TempZipFile CreateTempZip()
    {
        string path = Path.Combine(Path.GetTempPath(), "webdav_bound_" + Guid.NewGuid().ToString("N") + ".zip");
        File.WriteAllBytes(path, new byte[] { 0x50, 0x4B, 0x05, 0x06, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
        return new TempZipFile(path);
    }

    private sealed class TempZipFile : IDisposable
    {
        public string Path { get; }
        public TempZipFile(string path) => Path = path;
        public void Dispose()
        {
            try { if (File.Exists(Path)) File.Delete(Path); } catch { }
        }
    }
}
