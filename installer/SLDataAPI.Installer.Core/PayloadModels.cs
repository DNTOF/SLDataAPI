// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

namespace SLDataAPI.Installer;

public sealed class VerifiedPayload
{
    public required ComponentInfo Component { get; init; }
    public required string SourceName { get; init; }
    public required byte[] Bytes { get; init; }
    public required string Sha256 { get; init; }
}

public interface IPayloadSource
{
    InstallerEdition Edition { get; }
    Task<VerifiedPayload> GetAsync(ComponentInfo component, bool prefer15, CancellationToken cancellationToken);
}
