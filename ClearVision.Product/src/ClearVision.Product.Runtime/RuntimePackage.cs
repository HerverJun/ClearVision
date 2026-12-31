using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Core.RuntimeAssets;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Runtime.Abstractions;

namespace ClearVision.Product.Runtime;

public sealed class RuntimePackage
{
    public required string RootPath { get; init; }

    public required RuntimePackageManifest Manifest { get; init; }

    public required OperatorFlowDto Flow { get; init; }

    /// <summary>
    /// Package-semantic flow before deployment paths are resolved. Its hash is
    /// the manifest PackageFlowHash and is stable across Station directories.
    /// </summary>
    public OperatorFlowDto? PackageFlow { get; internal set; }

    public required byte[] FlowBytes { get; init; }

    public required RuntimeProfile RuntimeProfile { get; init; }

    public required RuntimeValidationReport ValidationReport { get; init; }

    public required RuntimeParameterSchema ParameterSchema { get; init; }

    public required RuntimeSiteProfile DefaultSiteProfile { get; init; }

    public required ProjectGlobalVariableSchema GlobalVariables { get; init; }

    public StationUiProfile? StationUiProfile { get; init; }

    public RuntimeStationProfileRequirements? DeviceRequirements { get; init; }

    public IRuntimeAssetContext AssetContext { get; internal set; } = RuntimeAssetContext.Empty;

    public ExecutionSnapshot? ExecutionSnapshot { get; internal set; }

    public string PackageFilePath => Path.Combine(RootPath, "package.json");

    public string FlowFilePath => RuntimePathGuard.ResolveChildPath(RootPath, Manifest.EntryFlow);
}
