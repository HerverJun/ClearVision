using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Memory;
using ClearVision.Product.Infrastructure.Operators;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
[Trait("Category", "Batch8_Wave4")]
public class ImageCropCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldDeclareContractProviderAndAllDependencies()
    {
        var type = typeof(ImageCropOperator);

        var providerAttr = type.GetCustomAttribute<OperatorImageContractProviderAttribute>();
        Assert.NotNull(providerAttr);
        Assert.Equal(typeof(ImageCropImageContractProvider), providerAttr!.ProviderType);

        var depTypes = type.GetCustomAttributes<OperatorGenerationDependencyAttribute>()
            .Select(a => a.DependencyType)
            .ToArray();
        Assert.Contains(typeof(ImageCropCore), depTypes);
        Assert.Contains(typeof(ImageCropImageContractProvider), depTypes);
        Assert.Contains(typeof(ImageContractVariantFactory), depTypes);
        Assert.Contains(typeof(ImageInputRuntimeContractEvaluator), depTypes);
        Assert.Contains(typeof(MatPool), depTypes);
    }

    [Fact]
    public void ContractProvider_ShouldDeclare28ExactVariantsWithZeroUnknownAndNoMinMax()
    {
        var provider = new ImageCropImageContractProvider();
        var contracts = provider.GetContracts(
            OperatorType.ImageCrop,
            new[] { ImageCropCore.ImageInputPort },
            OperatorLifecycle.Stable);

        Assert.Single(contracts);
        var contract = contracts[0];
        Assert.Equal(ImageCropCore.ImageInputPort, contract.InputPort);
        Assert.DoesNotContain("MinMax", contract.ImplicitConversionPolicy, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(28, contract.Variants.Count);
        Assert.DoesNotContain(contract.Variants, v => v.Admission == ImageContractAdmission.Unknown);

        var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToArray();
        var rejected = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Rejected).ToArray();
        Assert.Equal(15, allowed.Length);
        Assert.Equal(13, rejected.Length);

        foreach (var variant in allowed)
        {
            Assert.Equal(ImageContractVerification.VerifiedSupport, variant.Verification);
            Assert.DoesNotContain("MinMax", variant.ConversionPolicy, StringComparison.OrdinalIgnoreCase);
            if (variant.Depth is ImageCropCore.DepthCv32F or ImageCropCore.DepthCv64F)
            {
                Assert.Equal(ImageContractInputValuePolicy.RejectNonFinite, variant.InputValuePolicy);
                Assert.Equal("IMAGE_NONFINITE_INPUT", variant.FailureCode);
            }
            else
            {
                Assert.Equal(ImageContractInputValuePolicy.Any, variant.InputValuePolicy);
            }
        }

        var rejectedC2 = rejected.Where(v => v.Channels == 2).ToArray();
        Assert.Equal(7, rejectedC2.Length);
        Assert.All(rejectedC2, v => Assert.Equal("IMAGE_CHANNELS_UNSUPPORTED", v.FailureCode));

        var rejectedDepth = rejected.Where(v => v.Channels != 2).ToArray();
        Assert.Equal(6, rejectedDepth.Length);
        Assert.All(rejectedDepth, v =>
        {
            Assert.Contains(v.Depth, ImageCropCore.RejectedDepths);
            Assert.Equal("IMAGE_DEPTH_UNSUPPORTED", v.FailureCode);
        });
    }

    [Fact]
    public void TryResolveParameters_WithDefaultsAndBoundaryValues_ShouldSucceed()
    {
        var defaultOp = CreateOperator(new Dictionary<string, object>());
        Assert.True(ImageCropCore.TryResolveParameters(defaultOp, out var defaults, out var error), error);
        Assert.Equal(new ImageCropParameters(0, 0, 100, 100), defaults);

        var boundaryOp = CreateOperator(new Dictionary<string, object>
        {
            { "X", "0" },
            { "Y", 0L },
            { "Width", JsonDocument.Parse("1").RootElement },
            { "Height", JsonDocument.Parse("\"256\"").RootElement }
        });
        Assert.True(ImageCropCore.TryResolveParameters(boundaryOp, out var boundary, out var boundaryError), boundaryError);
        Assert.Equal(new ImageCropParameters(0, 0, 1, 256), boundary);
    }

    [Fact]
    public void TryResolveParameters_ShouldRejectNegativeOriginAndNonPositiveSize()
    {
        var negX = CreateOperator(new Dictionary<string, object> { { "X", -1 } });
        Assert.False(ImageCropCore.TryResolveParameters(negX, out _, out var errX));
        Assert.Equal("起始X不能为负数", errX);

        var negY = CreateOperator(new Dictionary<string, object> { { "Y", -5 } });
        Assert.False(ImageCropCore.TryResolveParameters(negY, out _, out var errY));
        Assert.Equal("起始Y不能为负数", errY);

        var zeroW = CreateOperator(new Dictionary<string, object> { { "Width", 0 } });
        Assert.False(ImageCropCore.TryResolveParameters(zeroW, out _, out var errW));
        Assert.Equal("裁剪宽度必须大于0", errW);

        var negH = CreateOperator(new Dictionary<string, object> { { "Height", -10 } });
        Assert.False(ImageCropCore.TryResolveParameters(negH, out _, out var errH));
        Assert.Equal("裁剪高度必须大于0", errH);
    }

    [Fact]
    public void TryResolveParameters_ShouldRejectDuplicatesAndNonStrictIntegers()
    {
        var dupOp = new Operator("ImageCrop", OperatorType.ImageCrop, 0, 0);
        dupOp.AddParameter(new Parameter(Guid.NewGuid(), "Width", "Width", string.Empty, "int", 10));
        dupOp.AddParameter(new Parameter(Guid.NewGuid(), "width", "width", string.Empty, "int", 20));
        Assert.False(ImageCropCore.TryResolveParameters(dupOp, out _, out _));

        object[] invalidValues =
        [
            true,
            10.5,
            10.5f,
            "10.5",
            "1,000",
            "NaN",
            "Infinity",
            "99999999999999999999",
            JsonDocument.Parse("12.34").RootElement
        ];

        foreach (var value in invalidValues)
        {
            var op = CreateOperator(new Dictionary<string, object> { { "Width", value } });
            Assert.False(ImageCropCore.TryResolveParameters(op, out _, out _));
        }
    }

    [Fact]
    public void TryBuildCropPlan_ShouldHandleNormalClampingAndPreventIntOverflow()
    {
        Assert.True(ImageCropCore.TryBuildCropPlan(200, 100, new ImageCropParameters(10, 20, 50, 40), out var normal, out var err));
        Assert.Equal(new ImageCropPlan(10, 20, 50, 40, 2000, WasClamped: false), normal);
        Assert.Empty(err);

        Assert.True(ImageCropCore.TryBuildCropPlan(200, 100, new ImageCropParameters(500, 300, 100, 100), out var corner, out _));
        Assert.Equal(new ImageCropPlan(199, 99, 1, 1, 1, WasClamped: true), corner);

        // Regression test for P0 int32 overflow: x=10 + width=int.MaxValue used to wrap negative and bypass clamping.
        Assert.True(ImageCropCore.TryBuildCropPlan(200, 100, new ImageCropParameters(10, 5, int.MaxValue, int.MaxValue), out var overflowSafe, out _));
        Assert.Equal(new ImageCropPlan(10, 5, 190, 95, 18050, WasClamped: true), overflowSafe);
    }

    [Fact]
    public void TryBuildCropPlan_ShouldEnforceOutputBudgetLimits()
    {
        Assert.False(ImageCropCore.TryBuildCropPlan(40_000, 10, new ImageCropParameters(0, 0, 33_000, 10), out _, out _));
        Assert.False(ImageCropCore.TryBuildCropPlan(12_000, 10_000, new ImageCropParameters(0, 0, 12_000, 10_000), out _, out _));
        Assert.False(ImageCropCore.TryBuildCropPlan(0, 10, new ImageCropParameters(0, 0, 1, 1), out _, out _));
    }

    [Fact]
    public void TryNormalizeInputImagePort_ShouldNormalizeSingleAliasAndRejectDuplicates()
    {
        var inputs = new Dictionary<string, object> { { "image", "payload" } };
        Assert.True(ImageCropCore.TryNormalizeInputImagePort(inputs, out var error));
        Assert.Empty(error);
        Assert.True(inputs.ContainsKey("Image"));
        Assert.False(inputs.ContainsKey("image"));

        var dupInputs = new Dictionary<string, object> { { "Image", "a" }, { "image", "b" } };
        Assert.False(ImageCropCore.TryNormalizeInputImagePort(dupInputs, out var dupError));
        Assert.NotEmpty(dupError);
    }

    private static Operator CreateOperator(Dictionary<string, object> parameters)
    {
        var op = new Operator("ImageCrop", OperatorType.ImageCrop, 0, 0);
        foreach (var (k, v) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), k, k, string.Empty, "string", v));
        }

        return op;
    }
}
