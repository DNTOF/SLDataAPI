// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

using SLDataAPI.Installer;

return await InstallerCli.RunAsync(InstallerEdition.Offline, args).ConfigureAwait(false);
