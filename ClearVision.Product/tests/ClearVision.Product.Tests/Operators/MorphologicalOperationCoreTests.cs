using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class MorphologicalOperationCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldDeclareDependencies_SingleCnfRules_AndExact28VariantContract()
    {
        var operatorClrType = typeof(MorphologicalOperationOperator);

        var meta = operatorClrType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.DisplayName.Should().Be("形态学操作");
        meta.CategoryId.Should().Be(OperatorCategoryId.SegmentationAndRegion);

        var providerAttr = operatorClrType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        providerAttr.Should().NotBeNull();
        providerAttr!.ProviderType.Should().Be(typeof(MorphologicalOperationImageContractProvider));

        var dependencies = operatorClrType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain(
        [
            typeof(MorphologicalOperationCore),
            typeof(MorphologicalOperationImageContractProvider),
            typeof(MorphologyExecutionHelper),
            typeof(ImageInputRuntimeContractEvaluator)
        ]);

        var paramRules = operatorClrType
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();
        paramRules.GroupBy(rule => rule.Parameter, StringComparer.OrdinalIgnoreCase)
            .Should().OnlyContain(group => group.Count() == 1);
        paramRules.Select(rule => rule.Parameter)
            .Should().BeEquivalentTo("Operation", "KernelShape", "KernelWidth", "KernelHeight", "Iterations", "AnchorX", "AnchorY");

        var outputRules = operatorClrType
            .GetCustomAttributes<OperatorOutputRuleAttribute>(inherit: false)
            .Select(rule => rule.Output)
            .ToArray();
        outputRules.Should().Equal("Image");

        var contracts = OperatorImageContractResolver.Resolve(
            operatorClrType,
            OperatorType.MorphologicalOperation);
        contracts.Should().ContainSingle();

        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.SupportedDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F");
        contract.SupportedChannels.Should().Equal(1, 3, 4);
        contract.NonFinitePolicy.Should().Be("RejectNaNAndInfinityForFloatingVariants");
        contract.ImplicitConversionPolicy.Should().NotContainEquivalentOf("MinMax");
        contract.DynamicRangePolicy.Should().NotContainEquivalentOf("MinMax");

        contract.Variants.Should().HaveCount(28);
        contract.Variants.Should().NotContain(v =>
            v.Admission == ImageContractAdmission.Unknown ||
            v.Verification == ImageContractVerification.Unknown);
        contract.Variants.Should().OnlyContain(v => v.Mode == "Default");

        var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToArray();
        allowed.Should().HaveCount(9);
        allowed.Should().OnlyContain(v => v.Verification == ImageContractVerification.VerifiedSupport);
        allowed.Where(v => v.Depth == "CV_32F")
            .Should().HaveCount(3)
            .And.OnlyContain(v =>
                v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite &&
                v.FailureCode == MorphologicalOperationCore.FailureCodeNonFiniteInput);

        var rejected = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Rejected).ToArray();
        rejected.Should().HaveCount(19);
        rejected.Should().OnlyContain(v => v.Verification == ImageContractVerification.VerifiedRejection);
        rejected.Where(v => v.Channels == 2)
            .Should().HaveCount(7)
            .And.OnlyContain(v => v.FailureCode == MorphologicalOperationCore.FailureCodeChannelsUnsupported);
        rejected.Where(v => v.Channels != 2)
            .Should().HaveCount(12)
            .And.OnlyContain(v =>
                (v.Depth == "CV_8S" || v.Depth == "CV_16S" || v.Depth == "CV_32S" || v.Depth == "CV_64F") &&
                v.FailureCode == MorphologicalOperationCore.FailureCodeDepthUnsupported);
    }

    [Fact]
    public void TryResolveParameters_WithDefaults_ShouldReturnCanonicalDefaults()
    {
        var op = CreateOperator();

        var ok = MorphologicalOperationCore.TryResolveParameters(op, out var parameters, out var error);

        ok.Should().BeTrue(error);
        parameters.Operation.Should().Be(MorphologicalOperationKind.Close);
        parameters.CanonicalOperation.Should().Be("Close");
        parameters.KernelShape.Should().Be(MorphologicalOperationKernelShape.Rect);
        parameters.CanonicalKernelShape.Should().Be("Rect");
        parameters.KernelWidth.Should().Be(3);
        parameters.KernelHeight.Should().Be(3);
        parameters.KernelSizeLabel.Should().Be("3x3");
        parameters.Iterations.Should().Be(1);
        parameters.AnchorX.Should().Be(-1);
        parameters.AnchorY.Should().Be(-1);
        parameters.UsesDefaultCenterAnchor.Should().BeTrue();
        parameters.EffectiveAnchorX.Should().Be(1);
        parameters.EffectiveAnchorY.Should().Be(1);
    }

    [Theory]
    [InlineData("Erode", "Erode")]
    [InlineData("  erode ", "Erode")]
    [InlineData("Erode|腐蚀", "Erode")]
    [InlineData("DILATE|膨胀", "Dilate")]
    [InlineData("open | 开运算", "Open")]
    [InlineData("Close|闭运算", "Close")]
    [InlineData("gradient", "Gradient")]
    [InlineData("  tophat ", "TopHat")]
    [InlineData("TopHat|顶帽", "TopHat")]
    [InlineData("BLACKHAT|黑帽", "BlackHat")]
    public void TryResolveParameters_WithSupportedOperationForms_ShouldNormalizeToExactPascalCase(
        string rawOperation,
        string expectedCanonical)
    {
        var sut = CreateSut();
        var op = CreateOperator();
        op.AddParameter(TestHelpers.CreateParameter("Operation", rawOperation, "enum"));

        MorphologicalOperationCore.TryResolveParameters(op, out var parameters, out var error).Should().BeTrue(error);
        parameters.Operation.Should().Be(Enum.Parse<MorphologicalOperationKind>(expectedCanonical, ignoreCase: false));
        parameters.CanonicalOperation.Should().Be(expectedCanonical);
        sut.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("Rect", "Rect")]
    [InlineData(" rect | 矩形 ", "Rect")]
    [InlineData("CROSS", "Cross")]
    [InlineData("Cross|十字形", "Cross")]
    [InlineData("ellipse", "Ellipse")]
    [InlineData("Ellipse|椭圆形", "Ellipse")]
    public void TryResolveParameters_WithSupportedKernelShapes_ShouldNormalizeToExactPascalCase(
        string rawShape,
        string expectedCanonical)
    {
        var sut = CreateSut();
        var op = CreateOperator();
        op.AddParameter(TestHelpers.CreateParameter("KernelShape", rawShape, "enum"));

        MorphologicalOperationCore.TryResolveParameters(op, out var parameters, out var error).Should().BeTrue(error);
        parameters.KernelShape.Should().Be(Enum.Parse<MorphologicalOperationKernelShape>(expectedCanonical, ignoreCase: false));
        parameters.CanonicalKernelShape.Should().Be(expectedCanonical);
        sut.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Skeletonize")]
    [InlineData("Opening")]
    [InlineData("Closing")]
    [InlineData("Top_Hat")]
    [InlineData("Black_Hat")]
    [InlineData("|闭运算")]
    [InlineData("Close|")]
    [InlineData("Close|闭运算|extra")]
    public void ValidateParameters_WithInvalidOperationString_ShouldFailClosed(string invalidOp)
    {
        var sut = CreateSut();
        var op = CreateOperator();
        op.AddParameter(TestHelpers.CreateParameter("Operation", invalidOp, "enum"));

        MorphologicalOperationCore.TryResolveParameters(op, out _, out _).Should().BeFalse();
        sut.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Rectangle")]
    [InlineData("CrossShape")]
    [InlineData("Diamond")]
    [InlineData("|椭圆形")]
    [InlineData("Ellipse|")]
    [InlineData("Ellipse|椭圆形|extra")]
    public void ValidateParameters_WithInvalidKernelShapeString_ShouldFailClosed(string invalidShape)
    {
        var sut = CreateSut();
        var op = CreateOperator();
        op.AddParameter(TestHelpers.CreateParameter("KernelShape", invalidShape, "enum"));

        MorphologicalOperationCore.TryResolveParameters(op, out _, out _).Should().BeFalse();
        sut.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public void TryResolveParameters_ShouldRejectNonStringEnumPayloads_AndDuplicateCaseInsensitiveParameters()
    {
        var sut = CreateSut();

        foreach (object nonString in new object[] { 1, true, 2.5, JsonDocument.Parse("123").RootElement, JsonDocument.Parse("true").RootElement })
        {
            var opBadOperation = CreateOperator();
            opBadOperation.AddParameter(TestHelpers.CreateParameter("Operation", nonString, "enum"));
            sut.ValidateParameters(opBadOperation).IsValid.Should().BeFalse();

            var opBadShape = CreateOperator();
            opBadShape.AddParameter(TestHelpers.CreateParameter("KernelShape", nonString, "enum"));
            sut.ValidateParameters(opBadShape).IsValid.Should().BeFalse();
        }

        var opDuplicate = CreateOperator();
        opDuplicate.Parameters.Add(TestHelpers.CreateParameter("KernelWidth", 3, "int"));
        opDuplicate.Parameters.Add(TestHelpers.CreateParameter("kernelwidth", 5, "int"));

        MorphologicalOperationCore.TryResolveParameters(opDuplicate, out _, out var dupError).Should().BeFalse();
        dupError.Should().ContainEquivalentOf("duplicate");
        sut.ValidateParameters(opDuplicate).IsValid.Should().BeFalse();
    }

    [Fact]
    public void TryResolveParameters_ShouldEnforceStrictCultureInvariantIntegerBounds()
    {
        var sut = CreateSut();
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");

            var validJsonOp = CreateOperator();
            validJsonOp.AddParameter(TestHelpers.CreateParameter("operation", JsonDocument.Parse("\"open|开运算\"").RootElement, "enum"));
            validJsonOp.AddParameter(TestHelpers.CreateParameter("kernelshape", JsonDocument.Parse("\"cross|十字形\"").RootElement, "enum"));
            validJsonOp.AddParameter(TestHelpers.CreateParameter("KernelWidth", JsonDocument.Parse("\" 7 \"").RootElement, "int"));
            validJsonOp.AddParameter(TestHelpers.CreateParameter("KernelHeight", 1.0, "int"));
            validJsonOp.AddParameter(TestHelpers.CreateParameter("Iterations", JsonDocument.Parse("10").RootElement, "int"));

            MorphologicalOperationCore.TryResolveParameters(validJsonOp, out var resolved, out var validErr).Should().BeTrue(validErr);
            resolved.CanonicalOperation.Should().Be("Open");
            resolved.CanonicalKernelShape.Should().Be("Cross");
            resolved.KernelWidth.Should().Be(7);
            resolved.KernelHeight.Should().Be(1);
            resolved.Iterations.Should().Be(10);
            resolved.EffectiveAnchorX.Should().Be(3);
            resolved.EffectiveAnchorY.Should().Be(0);

            foreach (object rawNonFinite in new object[]
            {
                double.NaN, double.PositiveInfinity, double.NegativeInfinity,
                float.NaN, float.PositiveInfinity, float.NegativeInfinity,
                long.MaxValue, ulong.MaxValue, true, false
            })
            {
                MorphologicalOperationCore.TryParseStrictInt(rawNonFinite, 3, out _).Should().BeFalse();
            }

            object[] invalidWidthOrHeight =
            [
                0, -5, 52, 999, 3.5, "3.5", "3,5", "1,000", "abc", "", true, false,
                "NaN", "Infinity", "-Infinity",
                JsonDocument.Parse("3.5").RootElement,
                JsonDocument.Parse("true").RootElement
            ];

            foreach (var bad in invalidWidthOrHeight)
            {
                var opW = CreateOperator();
                opW.AddParameter(TestHelpers.CreateParameter("KernelWidth", bad, "int"));
                sut.ValidateParameters(opW).IsValid.Should().BeFalse($"KernelWidth={bad} must fail closed");

                var opH = CreateOperator();
                opH.AddParameter(TestHelpers.CreateParameter("KernelHeight", bad, "int"));
                sut.ValidateParameters(opH).IsValid.Should().BeFalse($"KernelHeight={bad} must fail closed");
            }

            object[] invalidIterations = [0, -1, 11, 99, 1.5, "1,000", "2,5", true, "NaN", "Infinity", "-Infinity"];
            foreach (var badIter in invalidIterations)
            {
                var opIter = CreateOperator();
                opIter.AddParameter(TestHelpers.CreateParameter("Iterations", badIter, "int"));
                sut.ValidateParameters(opIter).IsValid.Should().BeFalse($"Iterations={badIter} must fail closed");
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Theory]
    [InlineData(-1, -1, 5, 3, true, 2, 1)]
    [InlineData(0, 0, 5, 3, true, 0, 0)]
    [InlineData(4, 2, 5, 3, true, 4, 2)]
    [InlineData(0, 0, 1, 1, true, 0, 0)]
    [InlineData(-1, 0, 5, 3, false, 0, 0)]
    [InlineData(-1, 1, 5, 3, false, 0, 0)]
    [InlineData(0, -1, 5, 3, false, 0, 0)]
    [InlineData(1, -1, 5, 3, false, 0, 0)]
    [InlineData(-2, -2, 5, 3, false, 0, 0)]
    [InlineData(-2, 0, 5, 3, false, 0, 0)]
    [InlineData(0, -2, 5, 3, false, 0, 0)]
    [InlineData(5, 0, 5, 3, false, 0, 0)]
    [InlineData(0, 3, 5, 3, false, 0, 0)]
    [InlineData(5, 3, 5, 3, false, 0, 0)]
    [InlineData(1, 0, 1, 1, false, 0, 0)]
    public void TryResolveAnchor_AndValidateParameters_ShouldGateSingleAxisSentinelAndOutOfBoundsAnchors(
        int anchorX,
        int anchorY,
        int kernelWidth,
        int kernelHeight,
        bool expectedValid,
        int expectedEffectiveX,
        int expectedEffectiveY)
    {
        var sut = CreateSut();
        var op = CreateOperator();
        op.AddParameter(TestHelpers.CreateParameter("KernelWidth", kernelWidth, "int"));
        op.AddParameter(TestHelpers.CreateParameter("KernelHeight", kernelHeight, "int"));
        op.AddParameter(TestHelpers.CreateParameter("AnchorX", anchorX, "int"));
        op.AddParameter(TestHelpers.CreateParameter("AnchorY", anchorY, "int"));

        var ok = MorphologicalOperationCore.TryResolveParameters(op, out var resolved, out _);
        ok.Should().Be(expectedValid);
        sut.ValidateParameters(op).IsValid.Should().Be(expectedValid);

        if (expectedValid)
        {
            resolved.EffectiveAnchorX.Should().Be(expectedEffectiveX);
            resolved.EffectiveAnchorY.Should().Be(expectedEffectiveY);
        }
    }

    [Fact]
    public async Task TryNormalizeImageInputKey_AndExecuteAsync_ShouldNormalizeLowercaseKeyAndRejectDuplicateKeys()
    {
        var payload = new object();
        var inputs = new Dictionary<string, object> { ["image"] = payload };

        MorphologicalOperationCore.TryNormalizeImageInputKey(inputs, out var hasEntry, out var err).Should().BeTrue(err);
        hasEntry.Should().BeTrue();
        inputs.Should().ContainKey("Image");
        inputs.Should().NotContainKey("image");
        inputs["Image"].Should().BeSameAs(payload);

        var collidingInputs = new Dictionary<string, object>
        {
            ["Image"] = new object(),
            ["image"] = new object()
        };
        MorphologicalOperationCore.TryNormalizeImageInputKey(collidingInputs, out _, out var dupErr).Should().BeFalse();
        dupErr.Should().ContainEquivalentOf("duplicate");

        var sut = CreateSut();
        var dupExecResult = await sut.ExecuteAsync(CreateOperator(), collidingInputs);
        dupExecResult.IsSuccess.Should().BeFalse();
        dupExecResult.ErrorMessage.Should().ContainEquivalentOf("duplicate");
    }

    [Fact]
    public void TryValidateImageLayout_ShouldMatchExact28VariantAdmissionCodes()
    {
        string[] allDepths = ["CV_8U", "CV_8S", "CV_16U", "CV_16S", "CV_32S", "CV_32F", "CV_64F"];
        int[] allChannels = [1, 2, 3, 4];

        foreach (var depth in allDepths)
        {
            foreach (var ch in allChannels)
            {
                var ok = MorphologicalOperationCore.TryValidateImageLayout(depth, ch, out _, out var code, out _);
                var shouldAllow = depth is "CV_8U" or "CV_16U" or "CV_32F" && ch is 1 or 3 or 4;
                ok.Should().Be(shouldAllow, $"depth={depth}, channels={ch}");

                if (!shouldAllow)
                {
                    code.Should().Be(ch == 2
                        ? MorphologicalOperationCore.FailureCodeChannelsUnsupported
                        : MorphologicalOperationCore.FailureCodeDepthUnsupported);
                }
            }
        }
    }

    [Fact]
    public void BuildStructuringElement_ShouldGenerateExactRectCrossAndEllipseKernels()
    {
        var rect7x1 = MorphologicalOperationCore.BuildStructuringElement(MorphologicalOperationKernelShape.Rect, 7, 1);
        rect7x1.GetLength(0).Should().Be(1);
        rect7x1.GetLength(1).Should().Be(7);
        for (var c = 0; c < 7; c++)
        {
            rect7x1[0, c].Should().Be(1);
        }

        var crossTopLeft = MorphologicalOperationCore.BuildStructuringElement(
            MorphologicalOperationKernelShape.Cross, 4, 3, anchorX: 0, anchorY: 0);
        for (var r = 0; r < 3; r++)
        {
            for (var c = 0; c < 4; c++)
            {
                crossTopLeft[r, c].Should().Be((r == 0 || c == 0) ? (byte)1 : (byte)0);
            }
        }

        var ellipse5x5 = MorphologicalOperationCore.BuildStructuringElement(MorphologicalOperationKernelShape.Ellipse, 5, 5);
        ellipse5x5[0, 0].Should().Be(0);
        ellipse5x5[0, 4].Should().Be(0);
        ellipse5x5[4, 0].Should().Be(0);
        ellipse5x5[4, 4].Should().Be(0);
        ellipse5x5[0, 2].Should().Be(1);
        ellipse5x5[2, 0].Should().Be(1);
        ellipse5x5[2, 2].Should().Be(1);
        ellipse5x5[2, 4].Should().Be(1);
        ellipse5x5[4, 2].Should().Be(1);
    }

    [Fact]
    public void PureManagedMorphology_ShouldSatisfyOrderingIdempotenceAndCompoundDecompositions_Across8U16U32F()
    {
        const int width = 9;
        const int height = 9;
        var src8 = new byte[width * height];
        var src16 = new ushort[width * height];
        var src32 = new float[width * height];

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var idx = (y * width) + x;
                var val = (byte)((x * 23 + y * 17 + ((x == 4 && y == 4) ? 120 : 0)) % 251);
                src8[idx] = val;
                src16[idx] = (ushort)(val * 257);
                src32[idx] = (val - 100) * 1.25f;
            }
        }

        var erodeParams = Resolve("Erode", "Ellipse", 3, 3, 1, -1, -1);
        var dilateParams = Resolve("Dilate", "Ellipse", 3, 3, 1, -1, -1);
        var openParams = Resolve("Open", "Ellipse", 3, 3, 1, -1, -1);
        var closeParams = Resolve("Close", "Ellipse", 3, 3, 1, -1, -1);
        var gradParams = Resolve("Gradient", "Ellipse", 3, 3, 1, -1, -1);
        var topHatParams = Resolve("TopHat", "Ellipse", 3, 3, 1, -1, -1);
        var blackHatParams = Resolve("BlackHat", "Ellipse", 3, 3, 1, -1, -1);

        MorphologicalOperationCore.TryApplyByte(src8, width, height, 1, in erodeParams, out var er8, out _).Should().BeTrue();
        MorphologicalOperationCore.TryApplyByte(src8, width, height, 1, in dilateParams, out var di8, out _).Should().BeTrue();
        MorphologicalOperationCore.TryApplyByte(src8, width, height, 1, in openParams, out var op8, out _).Should().BeTrue();
        MorphologicalOperationCore.TryApplyByte(op8, width, height, 1, in openParams, out var opIdem8, out _).Should().BeTrue();
        MorphologicalOperationCore.TryApplyByte(src8, width, height, 1, in closeParams, out var cl8, out _).Should().BeTrue();
        MorphologicalOperationCore.TryApplyByte(cl8, width, height, 1, in closeParams, out var clIdem8, out _).Should().BeTrue();
        MorphologicalOperationCore.TryApplyByte(src8, width, height, 1, in gradParams, out var gr8, out _).Should().BeTrue();
        MorphologicalOperationCore.TryApplyByte(src8, width, height, 1, in topHatParams, out var th8, out _).Should().BeTrue();
        MorphologicalOperationCore.TryApplyByte(src8, width, height, 1, in blackHatParams, out var bh8, out _).Should().BeTrue();

        opIdem8.Should().Equal(op8);
        clIdem8.Should().Equal(cl8);
        for (var i = 0; i < src8.Length; i++)
        {
            er8[i].Should().BeLessThanOrEqualTo(op8[i]);
            op8[i].Should().BeLessThanOrEqualTo(src8[i]);
            src8[i].Should().BeLessThanOrEqualTo(cl8[i]);
            cl8[i].Should().BeLessThanOrEqualTo(di8[i]);
            gr8[i].Should().Be((byte)(di8[i] - er8[i]));
            th8[i].Should().Be((byte)(src8[i] - op8[i]));
            bh8[i].Should().Be((byte)(cl8[i] - src8[i]));
        }

        MorphologicalOperationCore.TryApplyUInt16(src16, width, height, 1, in erodeParams, out var er16, out _).Should().BeTrue();
        MorphologicalOperationCore.TryApplyUInt16(src16, width, height, 1, in dilateParams, out var di16, out _).Should().BeTrue();
        MorphologicalOperationCore.TryApplyUInt16(src16, width, height, 1, in gradParams, out var gr16, out _).Should().BeTrue();
        for (var i = 0; i < src16.Length; i++)
        {
            gr16[i].Should().Be((ushort)(di16[i] - er16[i]));
        }

        MorphologicalOperationCore.TryApplyFloat32(src32, width, height, 1, in openParams, out var op32, out _).Should().BeTrue();
        MorphologicalOperationCore.TryApplyFloat32(src32, width, height, 1, in topHatParams, out var th32, out _).Should().BeTrue();
        for (var i = 0; i < src32.Length; i++)
        {
            th32[i].Should().BeApproximately(src32[i] - op32[i], 1e-5f);
        }
    }

    [Fact]
    public void PureManagedMorphology_ShouldSupportAnisotropicKernel_CustomAnchorShift_AndMultiChannelIsolation()
    {
        // 7x1 各向异性水平闭运算：横向 3px 缺口被弥合，纵向缺口保持为 0
        var anisoSrc = new byte[7 * 7];
        anisoSrc[3 * 7 + 1] = 255;
        anisoSrc[3 * 7 + 5] = 255;
        anisoSrc[1 * 7 + 3] = 255;
        anisoSrc[5 * 7 + 3] = 255;

        var horizontalClose = Resolve("Close", "Rect", 7, 1, 1, -1, -1);
        MorphologicalOperationCore.TryApplyByte(anisoSrc, 7, 7, 1, in horizontalClose, out var anisoOut, out _).Should().BeTrue();
        anisoOut[3 * 7 + 3].Should().Be(255);
        anisoOut[2 * 7 + 3].Should().Be(0);

        // 自定义锚点 (0, 0) 3x3 膨胀：单脉冲点 (3, 3) 仅向左上方 [1..3, 1..3] 扩展，(4, 4) 仍为 0
        var impulse = new byte[7 * 7];
        impulse[3 * 7 + 3] = 200;
        var topLeftDilate = Resolve("Dilate", "Rect", 3, 3, 1, 0, 0);
        MorphologicalOperationCore.TryApplyByte(impulse, 7, 7, 1, in topLeftDilate, out var shifted, out _).Should().BeTrue();
        shifted[1 * 7 + 1].Should().Be(200);
        shifted[3 * 7 + 3].Should().Be(200);
        shifted[4 * 7 + 4].Should().Be(0);

        // 4 通道 BGRA 独立逐通道处理验证
        var bgra = new ushort[3 * 3 * 4];
        bgra[(1 * 3 + 1) * 4 + 0] = 1000;
        bgra[(1 * 3 + 1) * 4 + 1] = 0;
        bgra[(1 * 3 + 1) * 4 + 2] = 50000;
        bgra[(1 * 3 + 1) * 4 + 3] = 65535;
        var dilate3x3 = Resolve("Dilate", "Rect", 3, 3, 1, -1, -1);
        MorphologicalOperationCore.TryApplyUInt16(bgra, 3, 3, 4, in dilate3x3, out var bgraOut, out _).Should().BeTrue();
        bgraOut[0].Should().Be(1000);
        bgraOut[1].Should().Be(0);
        bgraOut[2].Should().Be(50000);
        bgraOut[3].Should().Be(65535);
    }

    [Fact]
    public void TryApplyFloat32_ShouldRejectNonFiniteInput_AndRejectGradientOverflowOnExtremeFiniteFloats()
    {
        var dilateParams = Resolve("Dilate", "Rect", 3, 3, 1, -1, -1);
        var gradientParams = Resolve("Gradient", "Rect", 3, 3, 1, -1, -1);
        var topHatParams = Resolve("TopHat", "Rect", 3, 3, 1, -1, -1);
        var blackHatParams = Resolve("BlackHat", "Rect", 3, 3, 1, -1, -1);

        foreach (var nonFinite in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            var badSrc = new float[9];
            badSrc[4] = nonFinite;
            MorphologicalOperationCore.TryApplyFloat32(badSrc, 3, 3, 1, in dilateParams, out _, out var inErr).Should().BeFalse();
            inErr.Should().StartWith(MorphologicalOperationCore.FailureCodeNonFiniteInput);
        }

        // [-3e38f, +3e38f] 为有限 float，纯膨胀不发生减法溢出可通过，而 Gradient / TopHat / BlackHat 相减溢出至 +Infinity 必须被后置门禁拦截
        var extremeSrc = new float[]
        {
            -3e38f, -3e38f, -3e38f,
            -3e38f,  3e38f, -3e38f,
            -3e38f, -3e38f, -3e38f
        };

        MorphologicalOperationCore.TryApplyFloat32(extremeSrc, 3, 3, 1, in dilateParams, out var dilateOut, out var dilateErr)
            .Should().BeTrue(dilateErr);
        dilateOut.Should().OnlyContain(v => v == 3e38f);

        MorphologicalOperationCore.TryApplyFloat32(extremeSrc, 3, 3, 1, in gradientParams, out _, out var gradErr).Should().BeFalse();
        gradErr.Should().StartWith(MorphologicalOperationCore.FailureCodeNonFiniteOutput);

        MorphologicalOperationCore.TryApplyFloat32(extremeSrc, 3, 3, 1, in topHatParams, out _, out var topHatErr).Should().BeFalse();
        topHatErr.Should().StartWith(MorphologicalOperationCore.FailureCodeNonFiniteOutput);

        var invertedExtreme = extremeSrc.Select(v => -v).ToArray();
        MorphologicalOperationCore.TryApplyFloat32(invertedExtreme, 3, 3, 1, in blackHatParams, out _, out var blackHatErr).Should().BeFalse();
        blackHatErr.Should().StartWith(MorphologicalOperationCore.FailureCodeNonFiniteOutput);
    }

    private static MorphologicalOperationOperator CreateSut() =>
        new(NullLogger<MorphologicalOperationOperator>.Instance);

    private static Operator CreateOperator() =>
        new("MorphologicalOperation", OperatorType.MorphologicalOperation, 0, 0);

    private static MorphologicalOperationParameters Resolve(
        string operation,
        string shape,
        int width,
        int height,
        int iterations,
        int anchorX,
        int anchorY)
    {
        var op = CreateOperator();
        op.AddParameter(TestHelpers.CreateParameter("Operation", operation, "enum"));
        op.AddParameter(TestHelpers.CreateParameter("KernelShape", shape, "enum"));
        op.AddParameter(TestHelpers.CreateParameter("KernelWidth", width, "int"));
        op.AddParameter(TestHelpers.CreateParameter("KernelHeight", height, "int"));
        op.AddParameter(TestHelpers.CreateParameter("Iterations", iterations, "int"));
        op.AddParameter(TestHelpers.CreateParameter("AnchorX", anchorX, "int"));
        op.AddParameter(TestHelpers.CreateParameter("AnchorY", anchorY, "int"));

        MorphologicalOperationCore.TryResolveParameters(op, out var resolved, out var error).Should().BeTrue(error);
        return resolved;
    }
}
