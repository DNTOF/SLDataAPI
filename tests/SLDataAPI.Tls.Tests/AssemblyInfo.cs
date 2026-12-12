// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using Xunit;

// TlsCertificateService 是进程级静态状态（当前证书/模式/目录），禁用并行避免用例互相覆盖。
[assembly: CollectionBehavior(DisableTestParallelization = true)]
