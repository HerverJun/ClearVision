using System.Reflection;
using System.Xml.Linq;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Desktop.Observation;
using ClearVision.Product.Desktop.PreviewArtifacts;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using OpenCvSharp;

namespace ClearVision.Product.Desktop.Tests.Architecture;

[TestClassification(TestDomain.Desktop, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "desktop")]
public sealed class Studio2ArchitectureGuardTests
{
    private static readonly string Root = ResolveRepoRoot();

    [Fact]
    public void NonDesktopProjects_ShouldNotReferenceDesktopOrWebView2()
    {
        var guardedProjects = new[]
        {
            "ClearVision.Product/src/ClearVision.Product.Core/ClearVision.Product.Core.csproj",
            "ClearVision.Product/src/ClearVision.Product.Application/ClearVision.Product.Application.csproj",
            "ClearVision.Product/src/ClearVision.Product.Infrastructure/ClearVision.Product.Infrastructure.csproj",
            "ClearVision.Product/src/ClearVision.Product.Runtime/ClearVision.Product.Runtime.csproj",
            "ClearVision.Product/src/ClearVision.Product.Runtime.Abstractions/ClearVision.Product.Runtime.Abstractions.csproj",
            "ClearVision.Product/src/ClearVision.Product.Station/ClearVision.Product.Station.csproj"
        };

        foreach (var relativePath in guardedProjects)
        {
            var document = XDocument.Load(Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
            var references = document.Descendants()
                .Where(element => element.Name.LocalName is "ProjectReference" or "PackageReference")
                .Select(element => element.Attribute("Include")?.Value ?? string.Empty)
                .ToList();

            references.Should().NotContain(
                value => value.Contains("ClearVision.Product.Desktop", StringComparison.OrdinalIgnoreCase),
                $"{relativePath} must not depend on Desktop");
            references.Should().NotContain(
                value => value.Contains("Microsoft.Web.WebView2", StringComparison.OrdinalIgnoreCase),
                $"{relativePath} must not depend on WebView2");
        }
    }

    [Fact]
    public void PreviewArtifactStore_ShouldNotStoreLiveOpenCvResources()
    {
        var typesToInspect = new[] { typeof(PreviewArtifactStore) }
            .Concat(typeof(PreviewArtifactStore).GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic));

        foreach (var type in typesToInspect)
        {
            foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            {
                ContainsForbiddenType(field.FieldType, typeof(Mat)).Should().BeFalse(
                    $"{type.FullName}.{field.Name} must not hold live OpenCvSharp.Mat instances");
                ContainsForbiddenType(field.FieldType, typeof(ImageWrapper)).Should().BeFalse(
                    $"{type.FullName}.{field.Name} must not hold live ImageWrapper instances");
            }
        }
    }

    [Fact]
    public void ExecutionObservationProjector_ShouldNotUseGenericReflection()
    {
        var projectorPath = Path.Combine(
            Root,
            "ClearVision.Product/src/ClearVision.Product.Desktop/Observation/ExecutionObservationProjector.cs"
                .Replace('/', Path.DirectorySeparatorChar));

        var source = File.ReadAllText(projectorPath);
        source.Should().NotContain("System.Reflection", "observation projection must use explicit adapters rather than arbitrary reflection");
        source.Should().NotContain("GetProperties(", "observation projection must not enumerate arbitrary public getters");
    }

    [Fact]
    public void InspectionHistoryItem_ShouldNotCarryRawImageBytes()
    {
        var properties = typeof(InspectionHistoryItem).GetProperties(BindingFlags.Instance | BindingFlags.Public);
        properties.Should().NotContain(
            property => property.PropertyType == typeof(byte[]),
            "history list/detail DTOs must not carry raw image byte arrays");
    }

    [Fact]
    public void ProjectAssetsDto_ShouldShareProjectRevisionAuthority()
    {
        foreach (var assetType in new[] { typeof(ProjectCalibrationAssetDto), typeof(ProjectSpatialAssetDto) })
        {
            var propertyNames = assetType
                .GetProperties(BindingFlags.Instance | BindingFlags.Public)
                .Select(property => property.Name)
                .ToArray();

            propertyNames.Should().Contain("ProjectRevision", assetType.Name);
            propertyNames.Should().NotContain("AssetRevision", assetType.Name);
        }

        typeof(ProjectAssetsDto)
            .GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Select(property => property.Name)
            .Should().NotContain("AssetRevision");
    }

    private static bool ContainsForbiddenType(Type candidate, Type forbidden)
    {
        if (candidate == forbidden || forbidden.IsAssignableFrom(candidate))
        {
            return true;
        }

        if (candidate.HasElementType && candidate.GetElementType() is { } elementType)
        {
            return ContainsForbiddenType(elementType, forbidden);
        }

        if (candidate.IsGenericType)
        {
            return candidate.GetGenericArguments().Any(argument => ContainsForbiddenType(argument, forbidden));
        }

        return false;
    }

    private static string ResolveRepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current != null)
        {
            if (Directory.Exists(Path.Combine(current.FullName, ".git")) &&
                Directory.Exists(Path.Combine(current.FullName, "ClearVision.Product")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Unable to resolve repository root.");
    }
}
