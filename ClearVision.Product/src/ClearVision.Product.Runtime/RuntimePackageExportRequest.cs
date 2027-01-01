using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Runtime.Abstractions;

namespace ClearVision.Product.Runtime;

public sealed class RuntimePackageExportRequest
{
    public required ProjectDto Project { get; init; }

    public string? TargetRootDirectory { get; init; }

    public string CreatedBy { get; init; } = "ClearVision Studio";

    public ProjectAssetStorageMetadata? ProjectAssetStorageMetadata { get; init; }

    public bool RequireProjectAssetStorageMetadata { get; init; }

    public StationUiProfile? StationUiProfile { get; init; }

    public string? PackageVersion { get; init; }

    public RuntimeConfig? RuntimeConfig { get; init; }

    public StorageConfig? StorageConfig { get; init; }
}
