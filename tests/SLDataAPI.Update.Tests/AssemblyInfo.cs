// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using Xunit;

// 强名称测试会设置静态 StrongNameVerifier.VerifyOverride，禁用并行执行避免互相干扰。
[assembly: CollectionBehavior(DisableTestParallelization = true)]
