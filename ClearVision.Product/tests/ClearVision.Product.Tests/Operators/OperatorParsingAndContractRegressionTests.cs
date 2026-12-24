using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.General, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operators")]
public sealed class OperatorParsingAndContractRegressionTests
{
    private sealed class ProbeOperator : OperatorBase
    {
        public override OperatorType OperatorType => OperatorType.AffineTransform;

        public ProbeOperator() : base(NullLogger.Instance)
        {
        }

        public double ReadDoubleParam(Operator op, string name, double fallback) => GetParam(op, name, fallback);
        public double? ReadDoubleParamOrNull(Operator op, string name) => GetParamOrNull<double>(op, name);
        public bool ReadInputDouble(Dictionary<string, object>? inputs, string key, out double value) => TryGetInputValue(inputs, key, out value);

        protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
            Operator @operator,
            Dictionary<string, object>? inputs,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(OperatorExecutionOutput.Success());
        }

        public override ValidationResult ValidateParameters(Operator @operator) => ValidationResult.Valid();
    }

    [Fact]
    public void OperatorBaseAndCoreParsers_UnderGermanCulture_ShouldParseDotDecimalsAndRejectCommaDecimals()
    {
        RunInCulture("de-DE", () =>
        {
            var probe = new ProbeOperator();
            var op = new Operator("probe", OperatorType.AffineTransform, 0, 0);
            op.AddParameter(new Parameter(Guid.NewGuid(), "DotValue", "DotValue", string.Empty, "string", "1.5"));
            op.AddParameter(new Parameter(Guid.NewGuid(), "CommaValue", "CommaValue", string.Empty, "string", "1,5"));
            op.AddParameter(new Parameter(Guid.NewGuid(), "ThousandsValue", "ThousandsValue", string.Empty, "string", "1,000"));

            probe.ReadDoubleParam(op, "DotValue", -1.0).Should().Be(1.5);
            probe.ReadDoubleParam(op, "CommaValue", -1.0).Should().Be(-1.0, "comma decimals must not parse as 1.5 or 15 under de-DE");
            probe.ReadDoubleParam(op, "ThousandsValue", -1.0).Should().Be(-1.0, "AllowThousands must be disabled");
            probe.ReadDoubleParamOrNull(op, "DotValue").Should().Be(1.5);
            probe.ReadDoubleParamOrNull(op, "CommaValue").Should().BeNull();

            using var jsonComma = JsonDocument.Parse("\"1,5\"");
            using var jsonDot = JsonDocument.Parse("\"2.25\"");
            var inputs = new Dictionary<string, object>
            {
                ["commaStr"] = "1,5",
                ["dotStr"] = "1.5",
                ["jsonComma"] = jsonComma.RootElement,
                ["jsonDot"] = jsonDot.RootElement
            };

            probe.ReadInputDouble(inputs, "dotStr", out var dotVal).Should().BeTrue();
            dotVal.Should().Be(1.5);
            probe.ReadInputDouble(inputs, "commaStr", out _).Should().BeFalse();
            probe.ReadInputDouble(inputs, "jsonDot", out var jsonDotVal).Should().BeTrue();
            jsonDotVal.Should().Be(2.25);
            probe.ReadInputDouble(inputs, "jsonComma", out _).Should().BeFalse();

            // MeasurementGeometryHelper under de-DE
            MeasurementGeometryHelper.TryParsePoint("(1.5, 2.5)", out var parsedPoint).Should().BeTrue();
            parsedPoint.X.Should().Be(1.5);
            parsedPoint.Y.Should().Be(2.5);

            var pointDictValid = new Dictionary<string, object> { ["X"] = "3.25", ["Y"] = "4.75" };
            MeasurementGeometryHelper.TryParsePoint(pointDictValid, out var dictPoint).Should().BeTrue();
            dictPoint.X.Should().Be(3.25);
            dictPoint.Y.Should().Be(4.75);

            var pointDictComma = new Dictionary<string, object> { ["X"] = "1,5", ["Y"] = "2.5" };
            MeasurementGeometryHelper.TryParsePoint(pointDictComma, out _).Should().BeFalse();

            // Core parsers rejecting "1,5" (AllowThousands removed)
            var affineOp = new Operator("affine", OperatorType.AffineTransform, 0, 0);
            affineOp.AddParameter(new Parameter(Guid.NewGuid(), "Scale", "Scale", string.Empty, "string", "1,5"));
            AffineTransformCore.TryResolveSettings(affineOp, out _, out _).Should().BeFalse();

            var claheOp = new Operator("clahe", OperatorType.ClaheEnhancement, 0, 0);
            claheOp.AddParameter(new Parameter(Guid.NewGuid(), "ClipLimit", "ClipLimit", string.Empty, "string", "1,5"));
            ClaheEnhancementCore.TryReadStrictDoubleParam(claheOp, "ClipLimit", 2.0, out _).Should().BeFalse();

            var contoursOp = new Operator("contours", OperatorType.ContourDetection, 0, 0);
            contoursOp.AddParameter(new Parameter(Guid.NewGuid(), "MinArea", "MinArea", string.Empty, "string", "1,5"));
            FindContoursCore.TryReadStrictDoubleParam(contoursOp, "MinArea", 10.0, out _).Should().BeFalse();

            var defectOp = new Operator("defect", OperatorType.SurfaceDefectDetection, 0, 0);
            defectOp.AddParameter(new Parameter(Guid.NewGuid(), "Threshold", "Threshold", string.Empty, "string", "1,5"));
            SurfaceDefectDetectionCore.TryReadStrictDoubleParam(defectOp, "Threshold", 30.0, out _).Should().BeFalse();

            var colorOp = new Operator("color", OperatorType.ColorMeasurement, 0, 0);
            colorOp.AddParameter(new Parameter(Guid.NewGuid(), "RefL", "RefL", string.Empty, "string", "1,5"));
            ColorMeasurementCore.ValidateParameters(colorOp).IsValid.Should().BeFalse();
        });
    }

    [Fact]
    public async Task ExecuteAsync_WithCaseConflictingImageKeysInOrdinalDictionary_ShouldRejectWithConflictError()
    {
        var sut = new AffineTransformOperator(NullLogger<AffineTransformOperator>.Instance);
        var op = new Operator("affine", OperatorType.AffineTransform, 0, 0);
        var ordinalInputs = new Dictionary<string, object>
        {
            ["Image"] = "placeholder-a",
            ["image"] = "placeholder-b"
        };

        var result = await sut.ExecuteAsync(op, ordinalInputs);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("IMAGE_INPUT_KEY_CONFLICT");
    }

    [Fact]
    public async Task FlowExecutionService_ExecuteOperatorAsync_WithCaseConflictingOrdinalDictionary_ShouldRejectWithConflictError()
    {
        var probe = new ProbeOperator();
        var flowService = new FlowExecutionService(
            new IOperatorExecutor[] { probe },
            NullLogger<FlowExecutionService>.Instance,
            new VariableContext());
        var op = new Operator("affine", OperatorType.AffineTransform, 0, 0);
        var ordinalInputs = new Dictionary<string, object>
        {
            ["Image"] = "placeholder-a",
            ["image"] = "placeholder-b"
        };

        var result = await flowService.ExecuteOperatorAsync(op, ordinalInputs);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("IMAGE_INPUT_KEY_CONFLICT");
    }

    [Fact]
    public void GeometricToleranceCore_WithLowercaseAndConflictingOrdinalDictionaryKeys_ShouldNormalizeAndRejectConflicts()
    {
        var op = new Operator("gt", OperatorType.GeometricTolerance, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "ToleranceType", "ToleranceType", string.Empty, "string", "Parallelism"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "ToleranceLimit", "ToleranceLimit", string.Empty, "double", 5.0));

        var lowercaseInputs = new Dictionary<string, object>
        {
            ["featureprimary"] = new LineData(0, 0, 100, 0),
            ["datuma"] = new LineData(0, 10, 100, 10)
        };
        GeometricToleranceCore.TryEvaluate(op, lowercaseInputs, out var eval, out var error).Should().BeTrue(error);
        eval.Accepted.Should().BeTrue();

        var conflictInputs = new Dictionary<string, object>
        {
            ["FeaturePrimary"] = new LineData(0, 0, 100, 0),
            ["featureprimary"] = new LineData(0, 0, 100, 10),
            ["DatumA"] = new LineData(0, 10, 100, 10)
        };
        GeometricToleranceCore.TryEvaluate(op, conflictInputs, out _, out var conflictError).Should().BeFalse();
        conflictError.Should().Contain("ambiguous case-variant keys");
    }

    private static void RunInCulture(string cultureName, Action action)
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        })
        {
            CurrentCulture = CultureInfo.GetCultureInfo(cultureName),
            CurrentUICulture = CultureInfo.GetCultureInfo(cultureName)
        };

        thread.Start();
        thread.Join();
        if (captured != null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(captured).Throw();
        }
    }
}
