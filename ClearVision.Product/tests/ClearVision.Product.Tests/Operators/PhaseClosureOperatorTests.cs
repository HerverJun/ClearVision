using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public sealed class PhaseClosureOperatorTests
{
    private readonly PhaseClosureOperator _operator =
        new(Substitute.For<ILogger<PhaseClosureOperator>>());

    [Fact]
    public void OperatorType_ShouldBePhaseClosure()
    {
        _operator.OperatorType.Should().Be(OperatorType.PhaseClosure);
    }

    [Theory]
    [InlineData("CV_8U", 1, "itoh")]
    [InlineData("CV_8U", 3, "quality")]
    [InlineData("CV_16U", 1, "floodfill")]
    [InlineData("CV_16U", 3, "itoh")]
    [InlineData("CV_32F", 1, "itoh")]
    [InlineData("CV_32F", 3, "quality")]
    [InlineData("CV_64F", 1, "floodfill")]
    [InlineData("CV_64F", 3, "quality")]
    [InlineData("CV_32F", 1, "dct_ls")]
    public async Task ExecuteAsync_AcrossAllAdmittedDepthsAndChannels_ShouldSucceedAndProduceValidOutputs(
        string depthName,
        int channels,
        string method)
    {
        var op = CreateOperator();
        using var phaseMat = CreateAdmittedPhaseMat(depthName, channels, rows: 32, cols: 36);
        using var qualityMat = CreateAdmittedQualityMat(depthName, channels, rows: 32, cols: 36);

        var inputs = new Dictionary<string, object>
        {
            ["PhaseImage"] = new ImageWrapper(phaseMat.Clone()),
            ["UnwrapMethod"] = method
        };
        if (method == "quality")
        {
            inputs["QualityMap"] = new ImageWrapper(qualityMat.Clone());
        }

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData.Should().NotBeNull();
        var output = result.OutputData!;
        output["Method"].Should().Be(method);

        var quality = Convert.ToDouble(output["Quality"]);
        double.IsFinite(quality).Should().BeTrue();
        quality.Should().BeInRange(0.0, 1.0);
        output.Should().ContainKey("ResidueCount");
        Convert.ToInt32(output["ResidueCount"]).Should().BeGreaterThanOrEqualTo(0);

        using var unwrappedWrapper = output["UnwrappedPhase"].Should().BeOfType<ImageWrapper>().Subject;
        using var discontinuitiesWrapper = output["Discontinuities"].Should().BeOfType<ImageWrapper>().Subject;
        using var visWrapper = output["Image"].Should().BeOfType<ImageWrapper>().Subject;

        var unwrapped = unwrappedWrapper.GetMat();
        unwrapped.Type().Should().Be(MatType.CV_32FC1);
        unwrapped.Rows.Should().Be(32);
        unwrapped.Cols.Should().Be(36);
        Cv2.CheckRange(unwrapped, quiet: true).Should().BeTrue();

        var discontinuities = discontinuitiesWrapper.GetMat();
        discontinuities.Type().Should().Be(MatType.CV_8UC1);
        discontinuities.Rows.Should().Be(32);
        discontinuities.Cols.Should().Be(36);

        var vis = visWrapper.GetMat();
        vis.Type().Should().Be(MatType.CV_8UC3);
        vis.Rows.Should().Be(32);
        vis.Cols.Should().Be(36 * 3);
    }

    [Fact]
    public async Task ExecuteAsync_WithCaseInsensitiveKeysAndWavelengthScaling_ShouldConvertToNanometers()
    {
        var op = CreateOperator();
        using var phaseMat = CreateRampMat32F(rows: 32, cols: 32, slopeX: 0.22, slopeY: 0.16);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["phaseimage"] = new ImageWrapper(phaseMat.Clone()),
            ["unwrapmethod"] = "QUALITY|质量引导",
            ["wavelength"] = "632.8"
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Method"].Should().Be("quality");
        result.OutputData["Wavelength"].Should().Be(632.8);

        using var unwrappedWrapper = result.OutputData["UnwrappedPhase"].Should().BeOfType<ImageWrapper>().Subject;
        using var discontinuitiesWrapper = result.OutputData["Discontinuities"].Should().BeOfType<ImageWrapper>().Subject;
        using var visWrapper = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;

        var unwrapped = unwrappedWrapper.GetMat();
        var scale = 632.8 / (2.0 * Math.PI);
        var anchor = unwrapped.At<float>(0, 0);
        var mae = 0.0;
        for (var y = 0; y < unwrapped.Rows; y++)
        {
            for (var x = 0; x < unwrapped.Cols; x++)
            {
                var expectedNm = ((x * 0.22) + (y * 0.16)) * scale;
                mae += Math.Abs((unwrapped.At<float>(y, x) - anchor) - expectedNm);
            }
        }

        (mae / (unwrapped.Rows * unwrapped.Cols)).Should().BeLessThan(0.05);
    }

    [Fact]
    public async Task ExecuteAsync_WithFlatAndSubnormalPhaseImages_ShouldKeepQualityFiniteAndRenderThreePanelVisualization()
    {
        var op = CreateOperator();
        using var flatMat = new Mat(24, 24, MatType.CV_32FC1, Scalar.All(1.25));
        var flatResult = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["PhaseImage"] = new ImageWrapper(flatMat.Clone())
        });

        flatResult.IsSuccess.Should().BeTrue(flatResult.ErrorMessage);
        Convert.ToDouble(flatResult.OutputData!["Quality"]).Should().Be(1.0);
        DisposeOutputImages(flatResult.OutputData);

        using var subnormalMat = new Mat(16, 16, MatType.CV_32FC1);
        for (var y = 0; y < 16; y++)
        {
            for (var x = 0; x < 16; x++)
            {
                subnormalMat.Set(y, x, ((x + y) & 1) == 0 ? 1e-44f : 2e-44f);
            }
        }

        var subnormalResult = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["PhaseImage"] = new ImageWrapper(subnormalMat.Clone()),
            ["UnwrapMethod"] = "floodfill"
        });

        subnormalResult.IsSuccess.Should().BeTrue(subnormalResult.ErrorMessage);
        Convert.ToDouble(subnormalResult.OutputData!["Quality"]).Should().BeInRange(0.0, 1.0);
        DisposeOutputImages(subnormalResult.OutputData);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldRejectUnsupportedChannelsDepthsAndSizeMismatch()
    {
        var op = CreateOperator();

        using var badC2 = new Mat(16, 16, MatType.CV_32FC2, Scalar.All(0.5));
        var c2Result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["phaseimage"] = new ImageWrapper(badC2.Clone())
        });
        c2Result.IsSuccess.Should().BeFalse();
        c2Result.ErrorMessage.Should().Contain("IMAGE_CHANNELS_UNSUPPORTED");

        using var badC4 = new Mat(16, 16, MatType.CV_8UC4, Scalar.All(64));
        var c4Result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["PhaseImage"] = new ImageWrapper(badC4.Clone())
        });
        c4Result.IsSuccess.Should().BeFalse();
        c4Result.ErrorMessage.Should().Contain("IMAGE_CHANNELS_UNSUPPORTED");

        using var badDepth = new Mat(16, 16, MatType.CV_32SC1, Scalar.All(10));
        var depthResult = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["PhaseImage"] = new ImageWrapper(badDepth.Clone())
        });
        depthResult.IsSuccess.Should().BeFalse();
        depthResult.ErrorMessage.Should().Match(msg => msg.Contains("IMAGE_COMBINATION_UNDECLARED") || msg.Contains("IMAGE_DEPTH_UNSUPPORTED"));

        using var validPhase = CreateRampMat32F(24, 24, 0.2, 0.1);
        using var mismatchedQuality = new Mat(24, 12, MatType.CV_32FC1, Scalar.All(1.0));
        var sizeResult = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["PhaseImage"] = new ImageWrapper(validPhase.Clone()),
            ["QualityMap"] = new ImageWrapper(mismatchedQuality.Clone()),
            ["UnwrapMethod"] = "quality"
        });
        sizeResult.IsSuccess.Should().BeFalse();
        sizeResult.ErrorMessage.Should().Contain("QualityMap");
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task ExecuteAsync_WithNonFiniteFloatingPhaseOrQualityMap_ShouldFailClosed(
        bool use64F,
        bool poisonQualityMap)
    {
        var op = CreateOperator();
        var matType = use64F ? MatType.CV_64FC1 : MatType.CV_32FC1;
        using var phase = new Mat(16, 16, matType, Scalar.All(0.5));
        using var quality = new Mat(16, 16, matType, Scalar.All(1.0));

        if (poisonQualityMap)
        {
            if (use64F)
            {
                quality.Set(4, 5, double.PositiveInfinity);
            }
            else
            {
                quality.Set(4, 5, float.NaN);
            }
        }
        else
        {
            if (use64F)
            {
                phase.Set(3, 3, double.NaN);
            }
            else
            {
                phase.Set(3, 3, float.NegativeInfinity);
            }
        }

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["PhaseImage"] = new ImageWrapper(phase.Clone()),
            ["QualityMap"] = new ImageWrapper(quality.Clone()),
            ["UnwrapMethod"] = "quality"
        });

        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_ShouldRejectInvalidUnwrapMethodInvalidWavelengthAndFloatOverflow()
    {
        var op = CreateOperator();
        using var phase = CreateRampMat32F(32, 32, 0.45, 0.45);

        var badMethod = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["PhaseImage"] = new ImageWrapper(phase.Clone()),
            ["UnwrapMethod"] = "branch_cut"
        });
        badMethod.IsSuccess.Should().BeFalse();
        badMethod.ErrorMessage.Should().Contain("UnwrapMethod");

        var boolWavelength = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["PhaseImage"] = new ImageWrapper(phase.Clone()),
            ["Wavelength"] = true
        });
        boolWavelength.IsSuccess.Should().BeFalse();
        boolWavelength.ErrorMessage.Should().Contain("Wavelength");

        var commaWavelength = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["PhaseImage"] = new ImageWrapper(phase.Clone()),
            ["Wavelength"] = "632,8"
        });
        commaWavelength.IsSuccess.Should().BeFalse();

        var nanWavelength = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["PhaseImage"] = new ImageWrapper(phase.Clone()),
            ["Wavelength"] = double.NaN
        });
        nanWavelength.IsSuccess.Should().BeFalse();

        // 超大 Wavelength (1e38) 乘以多周期解缠相位 (> 25 rad) 后超出 CV_32F 表示上限，必须失败关闭
        var overflowWavelength = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["PhaseImage"] = new ImageWrapper(phase.Clone()),
            ["Wavelength"] = 1e38
        });
        overflowWavelength.IsSuccess.Should().BeFalse();
    }

    private static Operator CreateOperator() =>
        new("PhaseClosure", OperatorType.PhaseClosure, 0, 0);

    private static Mat CreateRampMat32F(int rows, int cols, double slopeX, double slopeY)
    {
        var mat = new Mat(rows, cols, MatType.CV_32FC1);
        for (var y = 0; y < rows; y++)
        {
            for (var x = 0; x < cols; x++)
            {
                var phi = (x * slopeX) + (y * slopeY);
                mat.Set(y, x, PhaseClosureCore.WrapToMinusPiToPi(phi));
            }
        }

        return mat;
    }

    private static Mat CreateAdmittedPhaseMat(string depthName, int channels, int rows, int cols)
    {
        var singleType = depthName switch
        {
            "CV_8U" => MatType.CV_8UC1,
            "CV_16U" => MatType.CV_16UC1,
            "CV_32F" => MatType.CV_32FC1,
            "CV_64F" => MatType.CV_64FC1,
            _ => throw new ArgumentOutOfRangeException(nameof(depthName))
        };

        var single = new Mat(rows, cols, singleType);
        for (var y = 0; y < rows; y++)
        {
            for (var x = 0; x < cols; x++)
            {
                var phiMod2Pi = ((x * 0.2) + (y * 0.15)) % (2.0 * Math.PI);
                switch (depthName)
                {
                    case "CV_8U":
                        single.Set(y, x, (byte)Math.Clamp(Math.Round((phiMod2Pi / (2.0 * Math.PI)) * 255.0), 0.0, 255.0));
                        break;
                    case "CV_16U":
                        single.Set(y, x, (ushort)Math.Clamp(Math.Round((phiMod2Pi / (2.0 * Math.PI)) * 65535.0), 0.0, 65535.0));
                        break;
                    case "CV_32F":
                        single.Set(y, x, (float)phiMod2Pi);
                        break;
                    case "CV_64F":
                        single.Set(y, x, phiMod2Pi);
                        break;
                }
            }
        }

        if (channels == 1)
        {
            return single;
        }

        using (single)
        {
            var merged = new Mat();
            Cv2.Merge([single, single, single], merged);
            return merged;
        }
    }

    private static Mat CreateAdmittedQualityMat(string depthName, int channels, int rows, int cols)
    {
        var singleType = depthName switch
        {
            "CV_8U" => MatType.CV_8UC1,
            "CV_16U" => MatType.CV_16UC1,
            "CV_32F" => MatType.CV_32FC1,
            "CV_64F" => MatType.CV_64FC1,
            _ => throw new ArgumentOutOfRangeException(nameof(depthName))
        };

        var single = new Mat(rows, cols, singleType);
        var cx = (cols - 1) * 0.5;
        var cy = (rows - 1) * 0.5;
        for (var y = 0; y < rows; y++)
        {
            for (var x = 0; x < cols; x++)
            {
                var weight01 = Math.Clamp(1.0 - (double.Hypot(x - cx, y - cy) / Math.Max(rows, cols)), 0.05, 1.0);
                switch (depthName)
                {
                    case "CV_8U":
                        single.Set(y, x, (byte)Math.Round(weight01 * 255.0));
                        break;
                    case "CV_16U":
                        single.Set(y, x, (ushort)Math.Round(weight01 * 65535.0));
                        break;
                    case "CV_32F":
                        single.Set(y, x, (float)weight01);
                        break;
                    case "CV_64F":
                        single.Set(y, x, weight01);
                        break;
                }
            }
        }

        if (channels == 1)
        {
            return single;
        }

        using (single)
        {
            var merged = new Mat();
            Cv2.Merge([single, single, single], merged);
            return merged;
        }
    }

    [Fact]
    public async Task ExecuteAsync_WhenCanceled_ShouldPropagateOperationCanceledExceptionCleanly()
    {
        var op = CreateOperator();
        using var phase = CreateRampMat32F(32, 32, 0.25, 0.15);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = async () => await _operator.ExecuteAsync(
            op,
            new Dictionary<string, object> { ["PhaseImage"] = new ImageWrapper(phase.Clone()) },
            cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task ExecuteAsync_WithSyntheticResiduesAndDctLs_ShouldReportResidueCountAndOutperformItoh()
    {
        var op = CreateOperator();
        const int rows = 40;
        const int cols = 40;
        using var phase = CreateRampMat32F(rows, cols, slopeX: 0.22, slopeY: 0.16);
        phase.Set(0, 14, PhaseClosureCore.WrapToMinusPiToPi((14 * 0.22) + 2.0));
        phase.Set(0, 15, PhaseClosureCore.WrapToMinusPiToPi((15 * 0.22) - 2.0));

        var itohResult = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["PhaseImage"] = new ImageWrapper(phase.Clone()),
            ["UnwrapMethod"] = "itoh"
        });
        var dctResult = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["PhaseImage"] = new ImageWrapper(phase.Clone()),
            ["UnwrapMethod"] = "dct_ls"
        });

        try
        {
            itohResult.IsSuccess.Should().BeTrue(itohResult.ErrorMessage);
            dctResult.IsSuccess.Should().BeTrue(dctResult.ErrorMessage);
            Convert.ToInt32(itohResult.OutputData!["ResidueCount"]).Should().BeGreaterThan(0);
            Convert.ToInt32(dctResult.OutputData!["ResidueCount"]).Should().Be(Convert.ToInt32(itohResult.OutputData["ResidueCount"]));
            dctResult.OutputData["Method"].Should().Be("dct_ls");

            var itohMat = ((ImageWrapper)itohResult.OutputData["UnwrappedPhase"]).GetMat();
            var dctMat = ((ImageWrapper)dctResult.OutputData["UnwrappedPhase"]).GetMat();
            Cv2.CheckRange(dctMat, quiet: true).Should().BeTrue();

            var itohMae = ComputeRampMae(itohMat, 0.22, 0.16);
            var dctMae = ComputeRampMae(dctMat, 0.22, 0.16);
            dctMae.Should().BeLessThan(itohMae * 0.25);
        }
        finally
        {
            if (itohResult.OutputData is not null)
            {
                DisposeOutputImages(itohResult.OutputData);
            }

            if (dctResult.OutputData is not null)
            {
                DisposeOutputImages(dctResult.OutputData);
            }
        }
    }

    private static double ComputeRampMae(Mat unwrapped, double slopeX, double slopeY)
    {
        var anchor = unwrapped.At<float>(0, 0);
        var sum = 0.0;
        for (var y = 0; y < unwrapped.Rows; y++)
        {
            for (var x = 0; x < unwrapped.Cols; x++)
            {
                var expected = (x * slopeX) + (y * slopeY);
                sum += Math.Abs((unwrapped.At<float>(y, x) - anchor) - expected);
            }
        }

        return sum / (unwrapped.Rows * unwrapped.Cols);
    }

    private static void DisposeOutputImages(Dictionary<string, object> outputData)
    {
        foreach (var value in outputData.Values)
        {
            if (value is ImageWrapper wrapper)
            {
                wrapper.Dispose();
            }
        }
    }
}
