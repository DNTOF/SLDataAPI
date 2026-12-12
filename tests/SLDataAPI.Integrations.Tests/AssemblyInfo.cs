// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using Xunit;

// PluginEndpointRegistry 与 Localization 都是进程级静态状态，禁用并行避免用例互相干扰。
[assembly: CollectionBehavior(DisableTestParallelization = true)]
