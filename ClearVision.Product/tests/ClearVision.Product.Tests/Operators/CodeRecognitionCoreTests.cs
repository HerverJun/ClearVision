using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Xunit;
using ZXing;
using ZXing.Common;
using ZXing.OneD;
using ZXing.QrCode;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Detection, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality", Suites = "RecognitionRegression")]
public class CodeRecognitionCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldDeclareContractProviderAndGenerationDependencies()
    {
        var type = typeof(CodeRecognitionOperator);

        var providerAttr = type.GetCustomAttribute<OperatorImageContractProviderAttribute>();
        Assert.NotNull(providerAttr);
        Assert.Equal(typeof(CodeRecognitionImageContractProvider), providerAttr!.ProviderType);

        var depTypes = type.GetCustomAttributes<OperatorGenerationDependencyAttribute>()
            .Select(a => a.DependencyType)
            .ToArray();
        Assert.Contains(typeof(CodeRecognitionCore), depTypes);
        Assert.Contains(typeof(CodeRecognitionImageContractProvider), depTypes);
        Assert.Contains(typeof(ImageContractVariantFactory), depTypes);
        Assert.Contains(typeof(ImageInputRuntimeContractEvaluator), depTypes);
        Assert.Contains(typeof(OperatorImageDepthHelper), depTypes);
    }

    [Fact]
    public void ContractProvider_ShouldDeclare28ExactVariantsWithZeroUnknownAndNoMinMax()
    {
        var provider = new CodeRecognitionImageContractProvider();
        var contracts = provider.GetContracts(
            OperatorType.CodeRecognition,
            [CodeRecognitionCore.ImageInputPort],
            OperatorLifecycle.Stable);

        Assert.Single(contracts);
        var contract = contracts[0];
        Assert.Equal(CodeRecognitionCore.ImageInputPort, contract.InputPort);
        Assert.DoesNotContain("MinMax", contract.ImplicitConversionPolicy, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(28, contract.Variants.Count);
        Assert.DoesNotContain(contract.Variants, v => v.Admission == ImageContractAdmission.Unknown);

        var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToArray();
        var rejected = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Rejected).ToArray();
        Assert.Equal(12, allowed.Length);
        Assert.Equal(16, rejected.Length);

        foreach (var variant in allowed)
        {
            Assert.DoesNotContain("MinMax", variant.ConversionPolicy, StringComparison.OrdinalIgnoreCase);
            if (variant.Depth == CodeRecognitionCore.DepthCv8U)
            {
                Assert.Equal(ImageContractVerification.VerifiedSupport, variant.Verification);
            }
            else
            {
                Assert.Equal(ImageContractVerification.VerifiedConversion, variant.Verification);
            }

            if (variant.Depth is CodeRecognitionCore.DepthCv32F or CodeRecognitionCore.DepthCv64F)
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

        var rejectedDepths = rejected.Where(v => v.Channels != 2).ToArray();
        Assert.Equal(9, rejectedDepths.Length);
        Assert.All(rejectedDepths, v => Assert.Equal("IMAGE_DEPTH_UNSUPPORTED", v.FailureCode));
    }

    [Theory]
    [InlineData("All", CodeRecognitionTargetFormat.All)]
    [InlineData("all", CodeRecognitionTargetFormat.All)]
    [InlineData("", CodeRecognitionTargetFormat.All)]
    [InlineData("   ", CodeRecognitionTargetFormat.All)]
    [InlineData(null, CodeRecognitionTargetFormat.All)]
    [InlineData("QR", CodeRecognitionTargetFormat.QR)]
    [InlineData("qr", CodeRecognitionTargetFormat.QR)]
    [InlineData("Code128", CodeRecognitionTargetFormat.Code128)]
    [InlineData("code128", CodeRecognitionTargetFormat.Code128)]
    [InlineData("DataMatrix", CodeRecognitionTargetFormat.DataMatrix)]
    [InlineData("datamatrix", CodeRecognitionTargetFormat.DataMatrix)]
    [InlineData("EAN13", CodeRecognitionTargetFormat.EAN13)]
    [InlineData("ean13", CodeRecognitionTargetFormat.EAN13)]
    [InlineData("Code39", CodeRecognitionTargetFormat.Code39)]
    [InlineData("code39", CodeRecognitionTargetFormat.Code39)]
    public void TryResolveParameters_WithValidCodeType_ShouldSucceed(string? rawCodeType, CodeRecognitionTargetFormat expected)
    {
        var op = CreateOperator(new Dictionary<string, object?> { { "CodeType", rawCodeType } });

        var ok = CodeRecognitionCore.TryResolveParameters(op, out var parameters, out var error);

        Assert.True(ok, error);
        Assert.Equal(expected, parameters.CodeType);
        Assert.Equal(CodeRecognitionCore.DefaultMaxResults, parameters.MaxResults);
    }

    [Fact]
    public void TryResolveParameters_WithInvalidOrNonStringCodeType_ShouldFailClosed()
    {
        var invalidValues = new object[] { "PDF999", "AZTEC", 123, true, 1.5, JsonDocument.Parse("42").RootElement };
        foreach (var invalid in invalidValues)
        {
            var op = CreateOperator(new Dictionary<string, object?> { { "CodeType", invalid } });
            var ok = CodeRecognitionCore.TryResolveParameters(op, out _, out var error);
            Assert.False(ok);
            Assert.Contains("CodeType", error, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(10)]
    [InlineData(100)]
    public void TryResolveParameters_WithBoundaryMaxResults_ShouldSucceed(int maxResults)
    {
        var op = CreateOperator(new Dictionary<string, object?> { { "MaxResults", maxResults } });
        var ok = CodeRecognitionCore.TryResolveParameters(op, out var parameters, out var error);
        Assert.True(ok, error);
        Assert.Equal(maxResults, parameters.MaxResults);
    }

    [Fact]
    public void TryResolveParameters_WithInvalidMaxResults_ShouldFailClosed()
    {
        var invalidValues = new object[]
        {
            0, -5, 101, 10.5, true, "10.5", "1,000", "NaN", "Infinity", "abc",
            JsonDocument.Parse("10.5").RootElement,
            JsonDocument.Parse("true").RootElement
        };

        foreach (var invalid in invalidValues)
        {
            var op = CreateOperator(new Dictionary<string, object?> { { "MaxResults", invalid } });
            var ok = CodeRecognitionCore.TryResolveParameters(op, out _, out var error);
            Assert.False(ok);
            Assert.Contains("MaxResults", error, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void TryResolveParameters_WithDuplicateParameterNames_ShouldFailClosed()
    {
        var op = new Operator("测试", OperatorType.CodeRecognition, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "CodeType", "CodeType", string.Empty, "enum", "QR"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "codetype", "codetype", string.Empty, "enum", "All"));

        var ok = CodeRecognitionCore.TryResolveParameters(op, out _, out var error);

        Assert.False(ok);
        Assert.Contains("Duplicate", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryNormalizeInputImagePort_ShouldNormalizeCaseAndRejectAmbiguity()
    {
        var single = new Dictionary<string, object> { { "image", "stub" } };
        Assert.True(CodeRecognitionCore.TryNormalizeInputImagePort(single, out var singleError), singleError);
        Assert.True(single.ContainsKey("Image"));
        Assert.False(single.ContainsKey("image"));

        var ambiguous = new Dictionary<string, object> { { "Image", "a" }, { "image", "b" } };
        Assert.False(CodeRecognitionCore.TryNormalizeInputImagePort(ambiguous, out var ambiguousError));
        Assert.Contains("Ambiguous", ambiguousError, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(0, 100, false)]
    [InlineData(100, 0, false)]
    [InlineData(-10, 100, false)]
    [InlineData(32_769, 10, false)]
    [InlineData(10, 32_769, false)]
    [InlineData(32_768, 32_768, false)]
    [InlineData(10_000, 10_000, true)]
    [InlineData(640, 480, true)]
    public void TryValidateImageDimensions_ShouldEnforceBudgetAndPreventOverflow(int width, int height, bool expectedOk)
    {
        var ok = CodeRecognitionCore.TryValidateImageDimensions(width, height, out var pixelCount, out var error);
        Assert.Equal(expectedOk, ok);
        if (expectedOk)
        {
            Assert.Equal(width * height, pixelCount);
            Assert.True(string.IsNullOrEmpty(error));
        }
        else
        {
            Assert.Equal(0, pixelCount);
            Assert.False(string.IsNullOrEmpty(error));
        }
    }

    [Fact]
    public void TryClipPolygonSegments_ShouldClipToFullViewportBeyond16384WithoutTruncatingValidRegion()
    {
        var points = new[]
        {
            new CodeRecognitionPoint2D(-50f, 10f),
            new CodeRecognitionPoint2D(25_000f, 10f),
            new CodeRecognitionPoint2D(25_000f, 25_000f),
            new CodeRecognitionPoint2D(float.NaN, 100f)
        };

        var ok = CodeRecognitionCore.TryClipPolygonSegments(points, 20_000, 20_000, out var segments);

        Assert.True(ok);
        Assert.NotEmpty(segments);
        Assert.All(segments, s =>
        {
            Assert.InRange(s.X1, 0, 19_999);
            Assert.InRange(s.Y1, 0, 19_999);
            Assert.InRange(s.X2, 0, 19_999);
            Assert.InRange(s.Y2, 0, 19_999);
        });
        Assert.Contains(segments, s => s.X2 == 19_999 && s.Y1 == 10 && s.Y2 == 10);

        var farRightPolygon = new[]
        {
            new CodeRecognitionPoint2D(18_500f, 20f),
            new CodeRecognitionPoint2D(18_700f, 20f),
            new CodeRecognitionPoint2D(18_700f, 180f),
            new CodeRecognitionPoint2D(18_500f, 180f)
        };
        Assert.True(CodeRecognitionCore.TryClipPolygonSegments(farRightPolygon, 20_000, 240, out var farSegments));
        Assert.Equal(4, farSegments.Count);
        Assert.Contains(farSegments, s => s.X1 == 18_500 && s.X2 == 18_700 && s.Y1 == 20);
    }

    [Fact]
    public void DecodeGray8Buffer_QrNormalAndInverted_ShouldDecodeExactText()
    {
        const string payload = "CV-QR-2026-OK";
        var (normal, width, height) = RenderQrGray8(payload, 240, inverted: false);
        var (inverted, invWidth, invHeight) = RenderQrGray8(payload, 240, inverted: true);

        var parameters = new CodeRecognitionParameters(CodeRecognitionTargetFormat.QR, 10);
        var normalResults = CodeRecognitionCore.DecodeGray8Buffer(normal, width, height, parameters);
        var invertedResults = CodeRecognitionCore.DecodeGray8Buffer(inverted, invWidth, invHeight, parameters);

        Assert.Single(normalResults);
        Assert.Equal(payload, normalResults[0].Text);
        Assert.Equal(BarcodeFormat.QR_CODE.ToString(), normalResults[0].Format);

        Assert.Single(invertedResults);
        Assert.Equal(payload, invertedResults[0].Text);
        Assert.Equal(BarcodeFormat.QR_CODE.ToString(), invertedResults[0].Format);
    }

    [Fact]
    public void DecodeGray8Buffer_Code128_ShouldDecodeExactText()
    {
        const string payload = "ABC-123456";
        var (buffer, width, height) = RenderCode128Gray8(payload, 360, 120);

        var results = CodeRecognitionCore.DecodeGray8Buffer(
            buffer,
            width,
            height,
            new CodeRecognitionParameters(CodeRecognitionTargetFormat.Code128, 10));

        Assert.Single(results);
        Assert.Equal(payload, results[0].Text);
        Assert.Equal(BarcodeFormat.CODE_128.ToString(), results[0].Format);
    }

    [Fact]
    public void DecodeGray8Buffer_MultiCode_ShouldFilterByCodeTypeAndTruncateByMaxResults()
    {
        const string qrPayload = "MULTI-QR-001";
        const string barPayload = "MULTI128";

        var (qrBuf, qrW, qrH) = RenderQrGray8(qrPayload, 220, inverted: false);
        var (barBuf, barW, barH) = RenderCode128Gray8(barPayload, 320, 140);

        var canvasW = qrW + barW + 60;
        var canvasH = Math.Max(qrH, barH) + 40;
        var canvas = new byte[canvasW * canvasH];
        Array.Fill(canvas, (byte)255);

        BlitGray8(qrBuf, qrW, qrH, canvas, canvasW, 20, 20);
        BlitGray8(barBuf, barW, barH, canvas, canvasW, qrW + 40, 40);

        var allResults = CodeRecognitionCore.DecodeGray8Buffer(
            canvas, canvasW, canvasH,
            new CodeRecognitionParameters(CodeRecognitionTargetFormat.All, 10));
        Assert.Equal(2, allResults.Count);
        Assert.Contains(allResults, r => r.Text == qrPayload && r.Format == BarcodeFormat.QR_CODE.ToString());
        Assert.Contains(allResults, r => r.Text == barPayload && r.Format == BarcodeFormat.CODE_128.ToString());

        var truncated = CodeRecognitionCore.DecodeGray8Buffer(
            canvas, canvasW, canvasH,
            new CodeRecognitionParameters(CodeRecognitionTargetFormat.All, 1));
        Assert.Single(truncated);

        var qrOnly = CodeRecognitionCore.DecodeGray8Buffer(
            canvas, canvasW, canvasH,
            new CodeRecognitionParameters(CodeRecognitionTargetFormat.QR, 10));
        Assert.Single(qrOnly);
        Assert.Equal(qrPayload, qrOnly[0].Text);

        var code128Only = CodeRecognitionCore.DecodeGray8Buffer(
            canvas, canvasW, canvasH,
            new CodeRecognitionParameters(CodeRecognitionTargetFormat.Code128, 10));
        Assert.Single(code128Only);
        Assert.Equal(barPayload, code128Only[0].Text);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(500)]
    [InlineData(60_000)]
    public void TryResolveParameters_WithBoundaryTimeoutMs_ShouldSucceed(int timeoutMs)
    {
        var op = CreateOperator(new Dictionary<string, object?> { { "TimeoutMs", timeoutMs } });
        var ok = CodeRecognitionCore.TryResolveParameters(op, out var parameters, out var error);
        Assert.True(ok, error);
        Assert.Equal(timeoutMs, parameters.TimeoutMs);
    }

    [Fact]
    public void TryResolveParameters_WithInvalidTimeoutMs_ShouldFailClosed()
    {
        var invalidValues = new object[]
        {
            -1, 60_001, 12.5, true, "10.5", "1,000", "NaN", "abc",
            JsonDocument.Parse("12.5").RootElement
        };

        foreach (var invalid in invalidValues)
        {
            var op = CreateOperator(new Dictionary<string, object?> { { "TimeoutMs", invalid } });
            var ok = CodeRecognitionCore.TryResolveParameters(op, out _, out var error);
            Assert.False(ok);
            Assert.Contains("TimeoutMs", error, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void DecodeGray8Buffer_WithCanceledToken_ShouldThrowOperationCanceledExceptionImmediately()
    {
        var (buffer, width, height) = RenderQrGray8("CANCEL-CHECK", 220, inverted: false);
        var parameters = new CodeRecognitionParameters(CodeRecognitionTargetFormat.QR, 10);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            CodeRecognitionCore.DecodeGray8Buffer(buffer, width, height, parameters, cts.Token));
        Assert.Throws<OperationCanceledException>(() =>
            CodeRecognitionCore.DecodeGray8BufferWithDiagnostics(buffer, width, height, parameters, cts.Token, timeoutMs: 5000));
    }

    [Fact]
    public void DecodeGray8Buffer_WithTinyTimeoutMsOnHeavyNoiseImage_ShouldAbortPromptlyAndReportTimedOut()
    {
        const int width = 1600;
        const int height = 1600;
        var noise = new byte[width * height];
        new Random(12345).NextBytes(noise);

        var parameters = new CodeRecognitionParameters(CodeRecognitionTargetFormat.All, 10);
        var sw = Stopwatch.StartNew();
        var diagnosticResult = CodeRecognitionCore.DecodeGray8BufferWithDiagnostics(
            noise,
            width,
            height,
            parameters,
            CancellationToken.None,
            timeoutMs: 1);
        sw.Stop();

        Assert.True(diagnosticResult.TimedOut);
        Assert.True(sw.ElapsedMilliseconds < 2_000, $"Expected prompt timeout abort, elapsed={sw.ElapsedMilliseconds}ms");

        var paramTimeoutSw = Stopwatch.StartNew();
        var paramTimedOut = CodeRecognitionCore.DecodeGray8BufferWithDiagnostics(
            noise,
            width,
            height,
            new CodeRecognitionParameters(CodeRecognitionTargetFormat.All, 10, TimeoutMs: 1));
        paramTimeoutSw.Stop();

        Assert.True(paramTimedOut.TimedOut);
        Assert.True(paramTimeoutSw.ElapsedMilliseconds < 2_000, $"Expected prompt timeout abort via parameters.TimeoutMs, elapsed={paramTimeoutSw.ElapsedMilliseconds}ms");

        var (qrBuf, qrW, qrH) = RenderQrGray8("TIMEOUT-OK-2026", 220, inverted: false);
        var okResult = CodeRecognitionCore.DecodeGray8BufferWithDiagnostics(
            qrBuf,
            qrW,
            qrH,
            new CodeRecognitionParameters(CodeRecognitionTargetFormat.QR, 10, TimeoutMs: 5_000));
        Assert.False(okResult.TimedOut);
        Assert.Single(okResult.Items);
        Assert.Equal("TIMEOUT-OK-2026", okResult.Items[0].Text);
    }

    private static Operator CreateOperator(Dictionary<string, object?> parameters)
    {
        var op = new Operator("测试", OperatorType.CodeRecognition, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
        }

        return op;
    }

    private static (byte[] Buffer, int Width, int Height) RenderQrGray8(string text, int size, bool inverted)
    {
        var writer = new QRCodeWriter();
        var matrix = writer.encode(text, BarcodeFormat.QR_CODE, size, size);
        return BitMatrixToGray8(matrix, inverted);
    }

    [Fact]
    public void QuantizeFiniteValuesToGray8_WithSubnormalAndExtremeDoubleSpan_ShouldMapCleanlyWithoutNaN()
    {
        double[] subnormal = [0.0, 5e-321, 1e-320];
        Span<byte> outSub = stackalloc byte[3];
        CodeRecognitionCore.QuantizeFiniteValuesToGray8(subnormal, outSub, 0.0, 1e-320);
        Assert.Equal((byte)0, outSub[0]);
        Assert.Equal((byte)255, outSub[2]);

        double[] extreme = [-1e308, 0.0, 1e308];
        Span<byte> outExt = stackalloc byte[3];
        CodeRecognitionCore.QuantizeFiniteValuesToGray8(extreme, outExt, -1e308, 1e308);
        Assert.Equal((byte)0, outExt[0]);
        Assert.InRange(outExt[1], (byte)127, (byte)128);
        Assert.Equal((byte)255, outExt[2]);
    }

    private static (byte[] Buffer, int Width, int Height) RenderCode128Gray8(string text, int width, int height)
    {
        var writer = new Code128Writer();
        var matrix = writer.encode(text, BarcodeFormat.CODE_128, width, height);
        return BitMatrixToGray8(matrix, inverted: false);
    }

    private static (byte[] Buffer, int Width, int Height) BitMatrixToGray8(BitMatrix matrix, bool inverted)
    {
        var width = matrix.Width;
        var height = matrix.Height;
        var buffer = new byte[width * height];
        var fg = inverted ? (byte)255 : (byte)0;
        var bg = inverted ? (byte)0 : (byte)255;

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                buffer[rowOffset + x] = matrix[x, y] ? fg : bg;
            }
        }

        return (buffer, width, height);
    }

    private static void BlitGray8(byte[] src, int srcW, int srcH, byte[] dst, int dstW, int offsetX, int offsetY)
    {
        for (var y = 0; y < srcH; y++)
        {
            Array.Copy(src, y * srcW, dst, ((offsetY + y) * dstW) + offsetX, srcW);
        }
    }
}
