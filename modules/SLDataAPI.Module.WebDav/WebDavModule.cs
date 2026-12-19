// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using System.Collections.Generic;
using SLDataAPI.Modules;
using SLDataAPI.Services;

namespace SLDataAPI.Module.WebDav;

/// <summary>
/// WebDAV 自动上传仓内模块：接管 WebDavUploadService / WebDavUploader 生命周期，
/// 通过 SLDataApiModuleHost.WebDav 向 Core 及其他模块暴露文件上传队列钩子。
/// </summary>
public sealed class WebDavModule : SLDataApiModuleBase, IWebDavModule
{
    public const string ModuleId = "sldataapi.module.webdav";

    public override string Id => ModuleId;
    public override string Name => "SLDataAPI WebDAV Module";

    private volatile bool _enabled;

    public bool IsEnabled => _enabled;

    public override void Initialize(SLDataApiModuleContext context)
    {
        _enabled = context.Config.WebdavUploadEnabled;
        WebDavUploadService.Init(context.Config);
    }

    public override void OnConfigReloaded(Config before, Config after, IReadOnlyCollection<string> appliedKeys, string configDir)
    {
        _enabled = after.WebdavUploadEnabled;
        WebDavUploadService.Init(after);
    }

    public void Enqueue(string filePath)
    {
        WebDavUploadService.Enqueue(filePath);
    }

    public override void Shutdown()
    {
        _enabled = false;
        WebDavUploadService.Shutdown();
    }
}
