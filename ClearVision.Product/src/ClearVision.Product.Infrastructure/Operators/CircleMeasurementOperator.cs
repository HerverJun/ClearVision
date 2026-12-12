// CircleMeasurementOperator.cs
// 圆测量算子 - 霍夫圆检测与测量
// 作者：蘅芜君

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 圆测量算子 - 霍夫圆检测与测量
/// </summary>
[OperatorMeta(
    DisplayName = "圆测量",
    Description = "霍夫变换检测圆形并测量半径与圆心坐标，适用于孔径检测和圆形定位",
    CategoryId = OperatorCategoryId.Measurement,
    IconName = "circle-measure",
    Keywords = new[] { "圆", "半径", "圆心", "霍夫", "孔", "圆检测", "Circle", "Radius", "Hough", "CaliperFitV2" },
    Version = "1.2.0"
)]
[OperatorGenerationDependency(typeof(CircleCaliperFitV2Kernel))]
[OperatorGenerationDependency(typeof(IndustrialCaliperKernel))]
[OperatorGenerationDependency(typeof(GeometryRefinementKernel))]
[OperatorGenerationDependency(typeof(MeasurementStatisticsHelper))]
[OperatorGenerationDependency(typeof(MeasurementEvidenceFactory))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true)]
[OutputPort("Image", "结果图像", PortDataType.Image)]
[OutputPort("Radius", "半径", PortDataType.Float)]
[OutputPort("Center", "圆心", PortDataType.Point)]
[OutputPort("Circle", "圆数据", PortDataType.CircleData)]
[OutputPort("CircleCount", "圆数量", PortDataType.Integer)]
[OutputPort("Circularity", "圆度", PortDataType.Float)]
[OutputPort("CircleDataList", "圆数据列表", PortDataType.Any)]
[OutputPort("CaliperFitV2Result", "卡尺圆拟合 V2 结果", PortDataType.Any)]
[OutputPort("EdgePoints", "V2 边缘点", PortDataType.PointList)]
[OutputPort("InlierPoints", "V2 内点", PortDataType.PointList)]
[OutputPort("OutlierPoints", "V2 离群点", PortDataType.PointList)]
[OutputPort("CaliperDiagnostics", "V2 诊断", PortDataType.Any)]
[OutputPort("CaliperProfileEvidence", "V2 profile evidence", PortDataType.Any)]
[OutputPort("MeasurementEvidence", "测量证据", PortDataType.Any)]
[OperatorParam("Method", "检测方法", "enum", DefaultValue = "HoughCircle", Options = new[] { "HoughCircle|霍夫圆", "FitEllipse|拟合椭圆", "CaliperFitV2|卡尺圆拟合 V2" })]
[OperatorParam("MinRadius", "最小半径", "int", DefaultValue = 10, Min = 0)]
[OperatorParam("MaxRadius", "最大半径", "int", DefaultValue = 200, Min = 0)]
[OperatorParam("Dp", "分辨率比", "double", DefaultValue = 1.0, Min = 0.5, Max = 4.0)]
[OperatorParam("MinDist", "最小圆距", "double", DefaultValue = 50.0, Min = 1.0)]
[OperatorParam("Param1", "Canny阈值", "double", DefaultValue = 100.0, Min = 0.0, Max = 255.0)]
[OperatorParam("Param2", "累加器阈值", "double", DefaultValue = 30.0, Min = 0.0, Max = 255.0)]
[OperatorParam("SearchCenterMode", "V2 搜索中心模式", "enum", DefaultValue = "ImageCenter", Options = new[] { "ImageCenter|图像中心", "Explicit|显式中心" })]
[OperatorParam("SearchCenterX", "V2 搜索中心 X", "double", DefaultValue = 0.0)]
[OperatorParam("SearchCenterY", "V2 搜索中心 Y", "double", DefaultValue = 0.0)]
[OperatorParam("NominalRadius", "V2 标称半径", "double", DefaultValue = 100.0, Min = 1.0)]
[OperatorParam("CaliperCount", "V2 卡尺数量", "int", DefaultValue = 96, Min = 3, Max = CircleCaliperFitV2Request.MaxCaliperCountLimit)]
[OperatorParam("AveragingThickness", "V2 平均厚度", "double", DefaultValue = 5.0, Min = 1.0, Max = 128.0)]
[OperatorParam("ProfileSampleCount", "V2 轮廓采样数", "int", DefaultValue = 129, Min = 16, Max = CircleCaliperFitV2Request.MaxProfileSampleCountLimit)]
[OperatorParam("GaussianSigma", "V2 高斯 Sigma", "double", DefaultValue = 1.2, Min = 0.0, Max = 12.0)]
[OperatorParam("EdgePolarity", "V2 边缘极性", "enum", DefaultValue = "Auto", Options = new[] { "Auto|自动", "DarkToLight|暗到亮", "LightToDark|亮到暗" })]
[OperatorParam("EdgeThreshold", "V2 边缘阈值", "double", DefaultValue = 0.0, Min = 0.0, Max = 255.0)]
[OperatorParam("MinEdgeStrength", "V2 最小边缘强度", "double", DefaultValue = 4.0, Min = 0.0, Max = 255.0)]
[OperatorParam("MinValidCalipers", "V2 最小有效卡尺", "int", DefaultValue = 24, Min = 3, Max = CircleCaliperFitV2Request.MaxCaliperCountLimit)]
[OperatorParam("MinCoverageRatio", "V2 最小覆盖率", "double", DefaultValue = 0.35, Min = 0.0, Max = 1.0)]
[OperatorParam("MinAngularCoverageDegrees", "V2 最小角覆盖", "double", DefaultValue = 180.0, Min = 0.0, Max = 360.0)]
[OperatorParam("OutlierMode", "V2 离群模式", "enum", DefaultValue = "Mad", Options = new[] { "None|关闭", "Mad|MAD", "Huber|Huber" })]
[OperatorParam("RefinementLoss", "V2 正交精化损失", "enum", DefaultValue = "Legacy", Options = new[] { "Legacy|兼容路径", "Huber|Huber", "Welsch|Welsch" })]
[OperatorParam("OutlierThreshold", "V2 离群阈值", "double", DefaultValue = 3.5, Min = 0.1, Max = 20.0)]
[OperatorParam("MaxOutlierIterations", "V2 最大离群迭代", "int", DefaultValue = 3, Min = 0, Max = 20)]
[OperatorParam("MaxResidualRmse", "V2 最大残差 RMSE", "double", DefaultValue = 2.0, Min = 0.01, Max = 128.0)]
[OperatorParameterRule("Dp", DisabledWhenAll = new[] { "Method!=HoughCircle" }, HiddenWhenAll = new[] { "Method!=HoughCircle" }, IgnoredWhenAll = new[] { "Method!=HoughCircle" }, ReasonCode = "CIRCLE_HOUGH_PARAMS_ONLY_IN_HOUGH_MODE")]
[OperatorParameterRule("MinDist", DisabledWhenAll = new[] { "Method!=HoughCircle" }, HiddenWhenAll = new[] { "Method!=HoughCircle" }, IgnoredWhenAll = new[] { "Method!=HoughCircle" }, ReasonCode = "CIRCLE_HOUGH_PARAMS_ONLY_IN_HOUGH_MODE")]
[OperatorParameterRule("Param1", DisabledWhenAll = new[] { "Method!=HoughCircle" }, HiddenWhenAll = new[] { "Method!=HoughCircle" }, IgnoredWhenAll = new[] { "Method!=HoughCircle" }, ReasonCode = "CIRCLE_HOUGH_PARAMS_ONLY_IN_HOUGH_MODE")]
[OperatorParameterRule("Param2", DisabledWhenAll = new[] { "Method!=HoughCircle" }, HiddenWhenAll = new[] { "Method!=HoughCircle" }, IgnoredWhenAll = new[] { "Method!=HoughCircle" }, ReasonCode = "CIRCLE_HOUGH_PARAMS_ONLY_IN_HOUGH_MODE")]
[OperatorParameterRule("SearchCenterMode", DisabledWhenAll = new[] { "Method!=CaliperFitV2" }, HiddenWhenAll = new[] { "Method!=CaliperFitV2" }, IgnoredWhenAll = new[] { "Method!=CaliperFitV2" }, ReasonCode = "CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE")]
[OperatorParameterRule("SearchCenterX", DisabledWhenAny = new[] { "Method!=CaliperFitV2", "SearchCenterMode!=Explicit" }, HiddenWhenAny = new[] { "Method!=CaliperFitV2", "SearchCenterMode!=Explicit" }, IgnoredWhenAny = new[] { "Method!=CaliperFitV2", "SearchCenterMode!=Explicit" }, ReasonCode = "CIRCLE_SEARCH_CENTER_COORDS_ONLY_IN_EXPLICIT_V2_MODE")]
[OperatorParameterRule("SearchCenterY", DisabledWhenAny = new[] { "Method!=CaliperFitV2", "SearchCenterMode!=Explicit" }, HiddenWhenAny = new[] { "Method!=CaliperFitV2", "SearchCenterMode!=Explicit" }, IgnoredWhenAny = new[] { "Method!=CaliperFitV2", "SearchCenterMode!=Explicit" }, ReasonCode = "CIRCLE_SEARCH_CENTER_COORDS_ONLY_IN_EXPLICIT_V2_MODE")]
[OperatorParameterRule("NominalRadius", DisabledWhenAll = new[] { "Method!=CaliperFitV2" }, HiddenWhenAll = new[] { "Method!=CaliperFitV2" }, IgnoredWhenAll = new[] { "Method!=CaliperFitV2" }, ReasonCode = "CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE")]
[OperatorParameterRule("CaliperCount", DisabledWhenAll = new[] { "Method!=CaliperFitV2" }, HiddenWhenAll = new[] { "Method!=CaliperFitV2" }, IgnoredWhenAll = new[] { "Method!=CaliperFitV2" }, ReasonCode = "CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE")]
[OperatorParameterRule("AveragingThickness", DisabledWhenAll = new[] { "Method!=CaliperFitV2" }, HiddenWhenAll = new[] { "Method!=CaliperFitV2" }, IgnoredWhenAll = new[] { "Method!=CaliperFitV2" }, ReasonCode = "CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE")]
[OperatorParameterRule("ProfileSampleCount", DisabledWhenAll = new[] { "Method!=CaliperFitV2" }, HiddenWhenAll = new[] { "Method!=CaliperFitV2" }, IgnoredWhenAll = new[] { "Method!=CaliperFitV2" }, ReasonCode = "CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE")]
[OperatorParameterRule("GaussianSigma", DisabledWhenAll = new[] { "Method!=CaliperFitV2" }, HiddenWhenAll = new[] { "Method!=CaliperFitV2" }, IgnoredWhenAll = new[] { "Method!=CaliperFitV2" }, ReasonCode = "CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE")]
[OperatorParameterRule("EdgePolarity", DisabledWhenAll = new[] { "Method!=CaliperFitV2" }, HiddenWhenAll = new[] { "Method!=CaliperFitV2" }, IgnoredWhenAll = new[] { "Method!=CaliperFitV2" }, ReasonCode = "CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE")]
[OperatorParameterRule("EdgeThreshold", DisabledWhenAll = new[] { "Method!=CaliperFitV2" }, HiddenWhenAll = new[] { "Method!=CaliperFitV2" }, IgnoredWhenAll = new[] { "Method!=CaliperFitV2" }, ReasonCode = "CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE")]
[OperatorParameterRule("MinEdgeStrength", DisabledWhenAll = new[] { "Method!=CaliperFitV2" }, HiddenWhenAll = new[] { "Method!=CaliperFitV2" }, IgnoredWhenAll = new[] { "Method!=CaliperFitV2" }, ReasonCode = "CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE")]
[OperatorParameterRule("MinValidCalipers", DisabledWhenAll = new[] { "Method!=CaliperFitV2" }, HiddenWhenAll = new[] { "Method!=CaliperFitV2" }, IgnoredWhenAll = new[] { "Method!=CaliperFitV2" }, ReasonCode = "CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE")]
[OperatorParameterRule("MinCoverageRatio", DisabledWhenAll = new[] { "Method!=CaliperFitV2" }, HiddenWhenAll = new[] { "Method!=CaliperFitV2" }, IgnoredWhenAll = new[] { "Method!=CaliperFitV2" }, ReasonCode = "CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE")]
[OperatorParameterRule("MinAngularCoverageDegrees", DisabledWhenAll = new[] { "Method!=CaliperFitV2" }, HiddenWhenAll = new[] { "Method!=CaliperFitV2" }, IgnoredWhenAll = new[] { "Method!=CaliperFitV2" }, ReasonCode = "CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE")]
[OperatorParameterRule("OutlierMode", DisabledWhenAll = new[] { "Method!=CaliperFitV2" }, HiddenWhenAll = new[] { "Method!=CaliperFitV2" }, IgnoredWhenAll = new[] { "Method!=CaliperFitV2" }, ReasonCode = "CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE")]
[OperatorParameterRule("RefinementLoss", DisabledWhenAll = new[] { "Method!=CaliperFitV2" }, HiddenWhenAll = new[] { "Method!=CaliperFitV2" }, IgnoredWhenAll = new[] { "Method!=CaliperFitV2" }, ReasonCode = "CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE")]
[OperatorParameterRule("OutlierThreshold", DisabledWhenAny = new[] { "Method!=CaliperFitV2", "OutlierMode==None" }, HiddenWhenAny = new[] { "Method!=CaliperFitV2", "OutlierMode==None" }, IgnoredWhenAny = new[] { "Method!=CaliperFitV2", "OutlierMode==None" }, ReasonCode = "CIRCLE_OUTLIER_THRESHOLD_ONLY_WHEN_OUTLIER_ENABLED")]
[OperatorParameterRule("MaxOutlierIterations", EnabledWhenAll = new[] { "Method==CaliperFitV2" }, EnabledWhenAny = new[] { "OutlierMode!=None", "RefinementLoss!=Legacy" }, VisibleWhenAll = new[] { "Method==CaliperFitV2" }, VisibleWhenAny = new[] { "OutlierMode!=None", "RefinementLoss!=Legacy" }, IgnoredWhenAll = new[] { "Method!=CaliperFitV2" }, ReasonCode = "CIRCLE_OUTLIER_ITERATIONS_ONLY_WHEN_ITERATIVE_V2_ENABLED")]
[OperatorParameterRule("MaxResidualRmse", DisabledWhenAll = new[] { "Method!=CaliperFitV2" }, HiddenWhenAll = new[] { "Method!=CaliperFitV2" }, IgnoredWhenAll = new[] { "Method!=CaliperFitV2" }, ReasonCode = "CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE")]
public class CircleMeasurementOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.CircleMeasurement;

    public CircleMeasurementOperator(ILogger<CircleMeasurementOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供输入图像"));
        }

        var normalizedMethod = GetStringParam(@operator, "Method", "HoughCircle").Trim();
        var isFitEllipse = normalizedMethod.Equals("FitEllipse", StringComparison.OrdinalIgnoreCase);
        var isHoughCircle = normalizedMethod.Equals("HoughCircle", StringComparison.OrdinalIgnoreCase);
        var isCaliperFitV2 = normalizedMethod.Equals("CaliperFitV2", StringComparison.OrdinalIgnoreCase);
        if (!isFitEllipse && !isHoughCircle && !isCaliperFitV2)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("[InvalidParameter] Method must be HoughCircle, FitEllipse or CaliperFitV2"));
        }

        var minRadius = 10;
        var maxRadius = 200;
        var dp = 1.0;
        var minDist = 50.0;
        var param1 = 100.0;
        var param2 = 30.0;

        if (!isCaliperFitV2)
        {
            var validation = ValidateParameters(@operator);
            if (!validation.IsValid)
            {
                var errorText = validation.Errors.Count > 0
                    ? string.Join("; ", validation.Errors)
                    : "Invalid circle measurement parameters";
                return Task.FromResult(OperatorExecutionOutput.Failure($"[InvalidParameter] {errorText}"));
            }

            _ = TryReadStrictIntParam(@operator, "MinRadius", 10, out minRadius);
            _ = TryReadStrictIntParam(@operator, "MaxRadius", 200, out maxRadius);
            if (isHoughCircle)
            {
                _ = TryReadStrictDoubleParam(@operator, "Dp", 1.0, out dp);
                _ = TryReadStrictDoubleParam(@operator, "MinDist", 50.0, out minDist);
                _ = TryReadStrictDoubleParam(@operator, "Param1", 100.0, out param1);
                _ = TryReadStrictDoubleParam(@operator, "Param2", 30.0, out param2);
            }
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("无法解码输入图像"));
        }

        // 转换为灰度图
        using var gray = new Mat();
        if (src.Channels() == 1)
        {
            src.CopyTo(gray);
        }
        else if (src.Channels() == 4)
        {
            Cv2.CvtColor(src, gray, ColorConversionCodes.BGRA2GRAY);
        }
        else
        {
            Cv2.CvtColor(src, gray, ColorConversionCodes.BGR2GRAY);
        }

        Mat? resultImage = src.Clone();
        try
        {
            var circleResults = new List<Dictionary<string, object>>();
            var circleDataList = new List<CircleData>();
            CircleCaliperFitV2Result? caliperFitV2Result = null;

            if (isFitEllipse)
            {
                if (!TryDetectByEllipse(gray, resultImage, minRadius, maxRadius, circleResults, circleDataList, out var failureReason))
                {
                    return Task.FromResult(OperatorExecutionOutput.Failure($"[NoFeature] FitEllipse: {failureReason}"));
                }
            }
            else if (isHoughCircle)
            {
                TryDetectByHough(gray, resultImage, minRadius, maxRadius, dp, minDist, param1, param2, circleResults, circleDataList, cancellationToken);
            }
            else
            {
                if (!TryBuildCaliperFitV2Request(@operator, gray.Size(), out var request, out var failureReason))
                {
                    var invalidOutput = CreateCaliperFitV2FailureOutput(
                        resultImage,
                        CircleCaliperFitV2FailureCode.InvalidInput,
                        failureReason,
                        normalizedMethod,
                        null);
                    resultImage = null;
                    return Task.FromResult(invalidOutput);
                }

                caliperFitV2Result = CircleCaliperFitV2Kernel.Fit(gray, request, cancellationToken);
                DrawCaliperFitV2Overlay(resultImage, request, caliperFitV2Result);
                if (!caliperFitV2Result.Success)
                {
                    var failureOutput = CreateCaliperFitV2FailureOutput(
                        resultImage,
                        caliperFitV2Result.FailureCode,
                        caliperFitV2Result.FailureMessage,
                        normalizedMethod,
                        caliperFitV2Result);
                    resultImage = null;
                    return Task.FromResult(failureOutput);
                }

                MapCaliperFitV2Success(caliperFitV2Result, circleResults, circleDataList);
            }

            SortCircleCandidates(circleResults, circleDataList);

            // P0: 使用ImageWrapper实现零拷贝输出
            // Sprint 1 Task 1.2: 添加 CircleData 输出端口
            var additionalData = new Dictionary<string, object>
            {
                { "Circles", circleResults },
                { "CircleCount", circleResults.Count },
                { "CircleDataList", circleDataList },
                { "Method", normalizedMethod }
            };

            if (caliperFitV2Result != null)
            {
                additionalData["CaliperFitV2Result"] = caliperFitV2Result;
                additionalData["EdgePoints"] = ToPositions(caliperFitV2Result.EdgePoints);
                additionalData["InlierPoints"] = ToPositions(caliperFitV2Result.InlierPoints);
                additionalData["OutlierPoints"] = ToPositions(caliperFitV2Result.OutlierPoints);
                additionalData["CaliperDiagnostics"] = caliperFitV2Result.Diagnostics;
                additionalData["CaliperProfileEvidence"] = caliperFitV2Result.ProfileEvidence;
            }

            if (circleResults.Count > 0)
            {
                var firstCircle = circleResults.FirstOrDefault();
                var firstCircleData = circleDataList.FirstOrDefault();
                if (firstCircle != null)
                {
                    // 使用统一的 Center 对象，不再输出 CenterX/CenterY 散落字段
                    additionalData["Center"] = firstCircle["Center"];
                    additionalData["Radius"] = firstCircle["Radius"];
                    additionalData["Circularity"] = firstCircle["Circularity"];
                    if (firstCircle.TryGetValue("ResidualRmse", out var residualRmse))
                    {
                        additionalData["ResidualRmse"] = residualRmse;
                    }

                    // Sprint 1 Task 1.2: 添加单个 CircleData 输出
                    if (firstCircleData != null)
                    {
                        additionalData["Circle"] = firstCircleData;
                    }
                }
            }

            var hasFeature = circleResults.Count > 0;
            if (caliperFitV2Result != null)
            {
                additionalData["StatusCode"] = "OK";
                additionalData["StatusMessage"] = "CaliperFitV2 success";
                additionalData["Confidence"] = caliperFitV2Result.Confidence;
                additionalData["UncertaintyPx"] = caliperFitV2Result.UncertaintyPx;
            }
            else
            {
                additionalData["StatusCode"] = hasFeature ? "OK" : "NoFeature";
                additionalData["StatusMessage"] = hasFeature ? "Success" : "No circle found";
                additionalData["Confidence"] = hasFeature ? 1.0 : 0.0;
                additionalData["UncertaintyPx"] = ResolveNonV2UncertaintyPx(hasFeature, circleResults);
            }

            if (hasFeature)
            {
                var radius = Convert.ToDouble(additionalData["Radius"]);
                var sigma = Convert.ToDouble(additionalData["UncertaintyPx"]);
                var covariance = caliperFitV2Result != null ? ExtractRefinementCovariance(caliperFitV2Result.Diagnostics) : Array.Empty<double>();
                var refinementLoss = caliperFitV2Result != null
                    ? GetStringParam(@operator, "RefinementLoss", "Legacy").Trim()
                    : string.Empty;
                var qualityFlags = BuildMeasurementQualityFlags(caliperFitV2Result, covariance, refinementLoss);

                additionalData["MeasurementEvidence"] = MeasurementEvidenceFactory.Create(
                    @operator,
                    radius,
                    "px",
                    "ImagePixel",
                    sigma,
                    covariance,
                    MeasurementEvidenceProvenance.Heuristic,
                    caliperFitV2Result != null ? $"CaliperFitV2/{refinementLoss}" : normalizedMethod,
                    qualityFlags);
            }

            var output = CreateImageOutput(resultImage, additionalData);
            resultImage = null;
            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        finally
        {
            resultImage?.Dispose();
        }
    }

    private bool TryBuildCaliperFitV2Request(
        Operator @operator,
        Size imageSize,
        out CircleCaliperFitV2Request request,
        out string failureReason)
    {
        request = new CircleCaliperFitV2Request();
        failureReason = string.Empty;

        if (!TryReadStrictIntParam(@operator, "MinRadius", 10, out var minRadius) ||
            !TryReadStrictIntParam(@operator, "MaxRadius", 200, out var maxRadius))
        {
            failureReason = "MinRadius and MaxRadius must be valid integers";
            return false;
        }

        var searchCenterMode = GetStringParam(@operator, "SearchCenterMode", "ImageCenter").Trim();
        double searchCenterX;
        double searchCenterY;
        if (searchCenterMode.Equals("ImageCenter", StringComparison.OrdinalIgnoreCase))
        {
            searchCenterX = (imageSize.Width - 1) * 0.5;
            searchCenterY = (imageSize.Height - 1) * 0.5;
        }
        else if (searchCenterMode.Equals("Explicit", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryReadStrictDoubleParam(@operator, "SearchCenterX", 0.0, out searchCenterX) ||
                !TryReadStrictDoubleParam(@operator, "SearchCenterY", 0.0, out searchCenterY))
            {
                failureReason = "SearchCenterX and SearchCenterY must be finite numbers";
                return false;
            }
        }
        else
        {
            failureReason = "SearchCenterMode must be ImageCenter or Explicit";
            return false;
        }

        if (!TryParseEnumParam(
                @operator,
                "EdgePolarity",
                CircleCaliperFitV2EdgePolarity.Auto,
                out CircleCaliperFitV2EdgePolarity edgePolarity,
                out failureReason) ||
            !TryParseEnumParam(
                @operator,
                "OutlierMode",
                CircleCaliperFitV2OutlierMode.Mad,
                out CircleCaliperFitV2OutlierMode outlierMode,
                out failureReason) ||
            !TryParseEnumParam(
                @operator,
                "RefinementLoss",
                CircleCaliperFitV2RefinementLoss.Legacy,
                out CircleCaliperFitV2RefinementLoss refinementLoss,
                out failureReason))
        {
            return false;
        }

        if (!TryReadStrictDoubleParam(@operator, "NominalRadius", 100.0, out var nominalRadius) ||
            !TryReadStrictDoubleParam(@operator, "AveragingThickness", 5.0, out var averagingThickness) ||
            !TryReadStrictDoubleParam(@operator, "GaussianSigma", 1.2, out var gaussianSigma) ||
            !TryReadStrictDoubleParam(@operator, "EdgeThreshold", 0.0, out var edgeThreshold) ||
            !TryReadStrictDoubleParam(@operator, "MinEdgeStrength", 4.0, out var minEdgeStrength) ||
            !TryReadStrictDoubleParam(@operator, "MinCoverageRatio", 0.35, out var minCoverageRatio) ||
            !TryReadStrictDoubleParam(@operator, "MinAngularCoverageDegrees", 180.0, out var minAngularCoverageDegrees) ||
            !TryReadStrictDoubleParam(@operator, "MaxResidualRmse", 2.0, out var maxResidualRmse))
        {
            failureReason = "CaliperFitV2 numeric parameters must be finite";
            return false;
        }

        var outlierThreshold = 3.5;
        if (outlierMode != CircleCaliperFitV2OutlierMode.None &&
            !TryReadStrictDoubleParam(@operator, "OutlierThreshold", 3.5, out outlierThreshold))
        {
            failureReason = "OutlierThreshold must be a finite number";
            return false;
        }

        if (!TryReadStrictIntParam(@operator, "CaliperCount", 96, out var caliperCount) ||
            !TryReadStrictIntParam(@operator, "ProfileSampleCount", 129, out var profileSampleCount) ||
            !TryReadStrictIntParam(@operator, "MinValidCalipers", 24, out var minValidCalipers) ||
            !TryReadStrictIntParam(@operator, "MaxOutlierIterations", 3, out var maxOutlierIterations))
        {
            failureReason = "CaliperFitV2 integer parameters must be valid integers";
            return false;
        }

        request = new CircleCaliperFitV2Request
        {
            SearchCenterX = searchCenterX,
            SearchCenterY = searchCenterY,
            MinRadius = minRadius,
            MaxRadius = maxRadius,
            NominalRadius = nominalRadius,
            CaliperCount = caliperCount,
            AveragingThickness = averagingThickness,
            ProfileSampleCount = profileSampleCount,
            GaussianSigma = gaussianSigma,
            EdgePolarity = edgePolarity,
            EdgeThreshold = edgeThreshold,
            MinEdgeStrength = minEdgeStrength,
            MinValidCalipers = minValidCalipers,
            MinCoverageRatio = minCoverageRatio,
            MinAngularCoverageDegrees = minAngularCoverageDegrees,
            OutlierMode = outlierMode,
            RefinementLoss = refinementLoss,
            OutlierThreshold = outlierThreshold,
            MaxOutlierIterations = maxOutlierIterations,
            MaxResidualRmse = maxResidualRmse,
            IncludeProfileEvidence = true
        };

        return true;
    }

    private bool TryParseEnumParam<TEnum>(
        Operator @operator,
        string parameterName,
        TEnum defaultValue,
        out TEnum value,
        out string failureReason)
        where TEnum : struct, Enum
    {
        var raw = GetStringParam(@operator, parameterName, defaultValue.ToString());
        if (Enum.TryParse<TEnum>(raw, ignoreCase: true, out value) && Enum.IsDefined(value))
        {
            failureReason = string.Empty;
            return true;
        }

        failureReason = $"{parameterName} must be one of: {string.Join(", ", Enum.GetNames<TEnum>())}";
        return false;
    }

    private static bool TryParseDefinedEnum<TEnum>(string raw, out TEnum value)
        where TEnum : struct, Enum
    {
        return Enum.TryParse(raw, ignoreCase: true, out value) && Enum.IsDefined(value);
    }

    internal static bool TryReadStrictIntParam(Operator @operator, string paramName, int defaultValue, out int value)
    {
        var param = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase));
        var raw = param?.Value;
        if (raw == null)
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case int i:
                value = i;
                return true;
            case long l when l >= int.MinValue && l <= int.MaxValue:
                value = (int)l;
                return true;
            case double d when double.IsFinite(d) && Math.Abs(d - Math.Round(d)) < 1e-9 && d >= int.MinValue && d <= int.MaxValue:
                value = (int)Math.Round(d);
                return true;
            case float f when float.IsFinite(f) && Math.Abs(f - Math.Round(f)) < 1e-6 && f >= int.MinValue && f <= int.MaxValue:
                value = (int)Math.Round(f);
                return true;
            case string s when int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed):
                value = parsed;
                return true;
            case JsonElement je when je.ValueKind == JsonValueKind.Number && je.TryGetInt32(out var ji):
                value = ji;
                return true;
            case JsonElement je when je.ValueKind == JsonValueKind.String &&
                                     int.TryParse(je.GetString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var jsi):
                value = jsi;
                return true;
            default:
                value = default;
                return false;
        }
    }

    internal static bool TryReadStrictDoubleParam(Operator @operator, string paramName, double defaultValue, out double value)
    {
        var param = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase));
        var raw = param?.Value;
        if (raw == null)
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case double d:
                value = d;
                return double.IsFinite(d);
            case float f:
                value = f;
                return double.IsFinite(value);
            case int i:
                value = i;
                return true;
            case long l:
                value = l;
                return true;
            case decimal dec:
                value = (double)dec;
                return double.IsFinite(value);
            case string s:
                if (double.TryParse(s.Trim(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var parsed))
                {
                    value = parsed;
                    return double.IsFinite(parsed);
                }

                value = double.NaN;
                return false;
            case JsonElement je when je.ValueKind == JsonValueKind.Number && je.TryGetDouble(out var jd):
                value = jd;
                return double.IsFinite(jd);
            case JsonElement je when je.ValueKind == JsonValueKind.String &&
                                     double.TryParse(je.GetString()?.Trim(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var jsd):
                value = jsd;
                return double.IsFinite(jsd);
            default:
                value = double.NaN;
                return false;
        }
    }

    private static void MapCaliperFitV2Success(
        CircleCaliperFitV2Result result,
        List<Dictionary<string, object>> circleResults,
        List<CircleData> circleDataList)
    {
        var center = new Position(result.CenterX!.Value, result.CenterY!.Value);
        var radius = result.Radius!.Value;
        var circularity = Math.Clamp(1.0 - (result.ResidualRmse / Math.Max(radius, 1e-6)), 0.0, 1.0);

        circleResults.Add(new Dictionary<string, object>
        {
            { "Center", center },
            { "Radius", radius },
            { "Circularity", circularity },
            { "ResidualRmse", result.ResidualRmse },
            { "ResidualMax", result.ResidualMax },
            { "CoverageRatio", result.CoverageRatio },
            { "AngularCoverageDegrees", result.AngularCoverageDegrees },
            { "ValidCaliperCount", result.ValidCaliperCount },
            { "RejectedCaliperCount", result.RejectedCaliperCount },
            { "ResolvedPolarity", result.ResolvedPolarity.ToString() },
            { "ContractVersion", result.ContractVersion }
        });
        circleDataList.Add(new CircleData((float)center.X, (float)center.Y, (float)radius));
    }

    private OperatorExecutionOutput CreateCaliperFitV2FailureOutput(
        Mat resultImage,
        CircleCaliperFitV2FailureCode failureCode,
        string failureMessage,
        string normalizedMethod,
        CircleCaliperFitV2Result? result)
    {
        var boundedMessage = string.IsNullOrWhiteSpace(failureMessage)
            ? "CaliperFitV2 failed"
            : (failureMessage.Length <= 240 ? failureMessage : failureMessage[..240]);
        var outputData = CreateImageOutput(resultImage, new Dictionary<string, object>
        {
            { "Method", normalizedMethod },
            { "CaliperFitV2Result", result ?? new CircleCaliperFitV2Result
                {
                    Success = false,
                    FailureCode = failureCode,
                    FailureMessage = boundedMessage
                }
            },
            { "EdgePoints", result != null ? ToPositions(result.EdgePoints) : Array.Empty<Position>() },
            { "InlierPoints", result != null ? ToPositions(result.InlierPoints) : Array.Empty<Position>() },
            { "OutlierPoints", result != null ? ToPositions(result.OutlierPoints) : Array.Empty<Position>() },
            { "CaliperDiagnostics", result?.Diagnostics ?? Array.Empty<CircleCaliperFitV2Diagnostic>() },
            { "CaliperProfileEvidence", result?.ProfileEvidence ?? Array.Empty<CircleCaliperFitV2ProfileEvidence>() },
            { "StatusCode", failureCode.ToString() },
            { "StatusMessage", $"CaliperFitV2: {boundedMessage}" },
            { "Confidence", 0.0 },
            { "UncertaintyPx", double.NaN }
        });

        var failure = OperatorExecutionOutput.Failure($"[{failureCode}] CaliperFitV2: {boundedMessage}");
        failure.OutputData = outputData;
        return failure;
    }

    private void DrawCaliperFitV2Overlay(Mat image, CircleCaliperFitV2Request request, CircleCaliperFitV2Result result)
    {
        try
        {
            var center = new Point((int)Math.Round(request.SearchCenterX), (int)Math.Round(request.SearchCenterY));
            Cv2.Circle(image, center, (int)Math.Round(request.MinRadius), new Scalar(255, 180, 0), 1);
            Cv2.Circle(image, center, (int)Math.Round(request.MaxRadius), new Scalar(255, 180, 0), 1);

            foreach (var point in result.EdgePoints)
            {
                var angle = point.AngleDegrees * Math.PI / 180.0;
                var dirX = Math.Cos(angle);
                var dirY = Math.Sin(angle);
                var start = new Point(
                    (int)Math.Round(request.SearchCenterX + (request.MinRadius * dirX)),
                    (int)Math.Round(request.SearchCenterY + (request.MinRadius * dirY)));
                var end = new Point(
                    (int)Math.Round(request.SearchCenterX + (request.MaxRadius * dirX)),
                    (int)Math.Round(request.SearchCenterY + (request.MaxRadius * dirY)));
                Cv2.Line(image, start, end, new Scalar(80, 80, 80), 1);
            }

            foreach (var point in result.InlierPoints)
            {
                Cv2.Circle(image, new Point((int)Math.Round(point.X), (int)Math.Round(point.Y)), 2, new Scalar(0, 255, 0), -1);
            }

            foreach (var point in result.OutlierPoints)
            {
                Cv2.Circle(image, new Point((int)Math.Round(point.X), (int)Math.Round(point.Y)), 3, new Scalar(0, 0, 255), 1);
            }

            if (result.Success && result.CenterX.HasValue && result.CenterY.HasValue && result.Radius.HasValue)
            {
                var fittedCenter = new Point((int)Math.Round(result.CenterX.Value), (int)Math.Round(result.CenterY.Value));
                Cv2.Circle(image, fittedCenter, (int)Math.Round(result.Radius.Value), new Scalar(0, 255, 255), 2);
                Cv2.Circle(image, fittedCenter, 3, new Scalar(255, 0, 255), -1);
            }

            var summary = result.Success
                ? $"CaliperFitV2 OK r={result.Radius:F2} rmse={result.ResidualRmse:F2} cov={result.CoverageRatio:F2}"
                : $"CaliperFitV2 {result.FailureCode}";
            Cv2.PutText(
                image,
                summary,
                new Point(8, 24),
                HersheyFonts.HersheySimplex,
                0.55,
                new Scalar(255, 255, 255),
                2);
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "[CircleMeasurement] CaliperFitV2 overlay drawing failed: {ErrorMessage}", ex.Message);
        }
    }

    private static List<Position> ToPositions(IReadOnlyList<CircleCaliperFitV2Point> points)
    {
        return points.Select(static point => new Position(point.X, point.Y)).ToList();
    }

    internal static double ResolveNonV2UncertaintyPx(bool hasFeature, IReadOnlyList<Dictionary<string, object>> circleResults)
    {
        if (!hasFeature || circleResults.Count == 0)
        {
            return double.NaN;
        }

        if (circleResults[0].TryGetValue("ResidualRmse", out var rmse) && rmse != null)
        {
            var value = Convert.ToDouble(rmse);
            if (double.IsFinite(value) && value >= 0.0)
            {
                return value;
            }
        }

        return 0.5;
    }

    internal static List<string> BuildMeasurementQualityFlags(
        CircleCaliperFitV2Result? caliperFitV2Result,
        IReadOnlyList<double> covariance,
        string refinementLoss)
    {
        var qualityFlags = new List<string> { "HeuristicUncertainty" };
        if (covariance.Count > 0)
        {
            qualityFlags.Add("UncalibratedCovariance");
        }

        if (caliperFitV2Result != null)
        {
            if (caliperFitV2Result.OutlierPoints.Count > 0)
            {
                qualityFlags.Add("OutliersPresent");
            }

            if (refinementLoss.Equals("Legacy", StringComparison.OrdinalIgnoreCase))
            {
                qualityFlags.Add("LegacyCompatibility");
            }
        }

        return qualityFlags;
    }

    internal static void SortCircleCandidates(
        List<Dictionary<string, object>> circleResults,
        List<CircleData> circleDataList)
    {
        if (circleResults.Count <= 1 || circleResults.Count != circleDataList.Count)
        {
            return;
        }

        var ordered = Enumerable.Range(0, circleResults.Count)
            .OrderBy(index =>
            {
                if (circleResults[index].TryGetValue("ResidualRmse", out var rmse) && rmse != null)
                {
                    var value = Convert.ToDouble(rmse);
                    return double.IsFinite(value) ? value : double.PositiveInfinity;
                }

                return double.PositiveInfinity;
            })
            .ThenByDescending(index =>
            {
                if (circleResults[index].TryGetValue("Circularity", out var circularity) && circularity != null)
                {
                    return Convert.ToDouble(circularity);
                }

                return 0.0;
            })
            .ToArray();

        var sortedResults = ordered.Select(index => circleResults[index]).ToList();
        var sortedCircles = ordered.Select(index => circleDataList[index]).ToList();
        circleResults.Clear();
        circleResults.AddRange(sortedResults);
        circleDataList.Clear();
        circleDataList.AddRange(sortedCircles);
    }

    private void TryDetectByHough(
        Mat gray,
        Mat resultImage,
        int minRadius,
        int maxRadius,
        double dp,
        double minDist,
        double param1,
        double param2,
        List<Dictionary<string, object>> circleResults,
        List<CircleData> circleDataList,
        CancellationToken cancellationToken)
    {
        using var blurred = new Mat();
        Cv2.GaussianBlur(gray, blurred, new Size(9, 9), 2);
        var circles = Cv2.HoughCircles(blurred, HoughModes.Gradient, dp, minDist, param1, param2, minRadius, maxRadius);
        if (circles == null || circles.Length == 0)
        {
            return;
        }

        foreach (var circle in circles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var refinedCenter = new Position(circle.Center.X, circle.Center.Y);
            double refinedRadius = circle.Radius;
            var residualRmse = double.NaN;
            var refinedEdgePointCount = 0;
            if (TryRefineCircleByCaliper(
                gray,
                circle.Center.X,
                circle.Center.Y,
                circle.Radius,
                minRadius,
                maxRadius,
                out var centerFromCaliper,
                out var radiusFromCaliper,
                out residualRmse,
                out refinedEdgePointCount,
                cancellationToken))
            {
                refinedCenter = centerFromCaliper;
                refinedRadius = radiusFromCaliper;
            }

            var center = new Point((int)Math.Round(refinedCenter.X), (int)Math.Round(refinedCenter.Y));
            var radius = (int)Math.Round(refinedRadius);
            if (radius > 0)
            {
                Cv2.Circle(resultImage, center, radius, new Scalar(0, 255, 0), 2);
            }
            Cv2.Circle(resultImage, center, 3, new Scalar(0, 0, 255), -1);

            var circularity = CalculateCircularity(gray, center, radius);
            circleResults.Add(new Dictionary<string, object>
            {
                { "Center", refinedCenter },
                { "Radius", refinedRadius },
                { "Circularity", circularity },
                { "ResidualRmse", residualRmse },
                { "RefinedEdgePointCount", refinedEdgePointCount }
            });

            circleDataList.Add(new CircleData((float)refinedCenter.X, (float)refinedCenter.Y, (float)refinedRadius));
        }
    }

    private static bool TryDetectByEllipse(
        Mat gray,
        Mat resultImage,
        int minRadius,
        int maxRadius,
        List<Dictionary<string, object>> circleResults,
        List<CircleData> circleDataList,
        out string failureReason)
    {
        failureReason = string.Empty;
        using var blurred = new Mat();
        Cv2.GaussianBlur(gray, blurred, new Size(5, 5), 1.5);
        var triedCandidateCount = 0;
        foreach (var thresholdType in new[] { ThresholdTypes.Binary | ThresholdTypes.Otsu, ThresholdTypes.BinaryInv | ThresholdTypes.Otsu })
        {
            using var binary = new Mat();
            Cv2.Threshold(blurred, binary, 0, 255, thresholdType);
            Cv2.FindContours(binary, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);

            var candidates = contours
                .Where(c => c.Length >= 5)
                .Select(c => new
                {
                    Contour = c,
                    Bounds = Cv2.BoundingRect(c),
                    Area = Cv2.ContourArea(c),
                    Perimeter = Cv2.ArcLength(c, true)
                })
                .Where(x => x.Area > 1.0 && x.Perimeter > 1.0)
                .Where(x => !IsFrameSizedContour(x.Bounds, gray.Size()))
                .OrderByDescending(x => x.Area)
                .Select(x => new
                {
                    x.Area,
                    x.Perimeter,
                    Ellipse = Cv2.FitEllipse(x.Contour)
                })
                .Where(x => IsValidFittedEllipse(x.Ellipse))
                .ToList();
            triedCandidateCount += candidates.Count;

            foreach (var candidate in candidates)
            {
                var radius = (candidate.Ellipse.Size.Width + candidate.Ellipse.Size.Height) * 0.25;
                if (radius < minRadius || radius > maxRadius)
                {
                    continue;
                }

                var circularity = 4.0 * Math.PI * candidate.Area / (candidate.Perimeter * candidate.Perimeter);
                circularity = Math.Clamp(circularity, 0.0, 1.0);
                Cv2.Ellipse(resultImage, candidate.Ellipse, new Scalar(0, 255, 0), 2);
                var centerPoint = new Point((int)Math.Round(candidate.Ellipse.Center.X), (int)Math.Round(candidate.Ellipse.Center.Y));
                Cv2.Circle(resultImage, centerPoint, 3, new Scalar(0, 0, 255), -1);

                circleResults.Add(new Dictionary<string, object>
                {
                    { "Center", new Position(candidate.Ellipse.Center.X, candidate.Ellipse.Center.Y) },
                    { "Radius", radius },
                    { "Circularity", circularity },
                    { "PolarityProfile", thresholdType.HasFlag(ThresholdTypes.BinaryInv) ? "dark-object" : "bright-object" }
                });
                circleDataList.Add(new CircleData((float)candidate.Ellipse.Center.X, (float)candidate.Ellipse.Center.Y, (float)radius));
            }
        }

        if (circleResults.Count == 0)
        {
            failureReason = triedCandidateCount == 0
                ? "Not enough contour points for ellipse fitting"
                : "No fitted ellipse passed radius constraints";
            return false;
        }

        return true;
    }

    internal static bool IsFrameSizedContour(Rect bounds, Size imageSize)
    {
        var touchesFrame = bounds.X <= 1 &&
            bounds.Y <= 1 &&
            bounds.Right >= imageSize.Width - 1 &&
            bounds.Bottom >= imageSize.Height - 1;
        var coversMostOfFrame = bounds.Width >= imageSize.Width * 0.9 &&
            bounds.Height >= imageSize.Height * 0.9;
        return touchesFrame && coversMostOfFrame;
    }

    internal static bool IsValidFittedEllipse(RotatedRect ellipse)
    {
        return float.IsFinite(ellipse.Center.X) &&
               float.IsFinite(ellipse.Center.Y) &&
               float.IsFinite(ellipse.Size.Width) &&
               float.IsFinite(ellipse.Size.Height) &&
               ellipse.Size.Width > 0f &&
               ellipse.Size.Height > 0f;
    }

    internal static bool TryComputeCircularityRoi(Size imageSize, Point center, int radius, out Rect roi)
    {
        roi = default;
        if (radius <= 0 || imageSize.Width <= 0 || imageSize.Height <= 0)
        {
            return false;
        }

        var left = Math.Max(0, center.X - radius);
        var top = Math.Max(0, center.Y - radius);
        var right = Math.Min(imageSize.Width, center.X + radius);
        var bottom = Math.Min(imageSize.Height, center.Y + radius);
        var width = right - left;
        var height = bottom - top;
        if (width <= 0 || height <= 0)
        {
            return false;
        }

        roi = new Rect(left, top, width, height);
        return true;
    }

    private double CalculateCircularity(Mat grayImage, Point center, int radius)
    {
        try
        {
            if (!TryComputeCircularityRoi(grayImage.Size(), center, radius, out var roi))
            {
                return 0.0;
            }

            using var roiMat = new Mat(grayImage, roi);
            using var edges = new Mat();
            Cv2.Canny(roiMat, edges, 50, 150);

            Cv2.FindContours(edges, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);

            if (contours.Length == 0)
            {
                return 0.0;
            }

            var mainContour = contours.OrderByDescending(c => Cv2.ContourArea(c)).First();
            double area = Cv2.ContourArea(mainContour);
            double perimeter = Cv2.ArcLength(mainContour, true);

            if (perimeter > 0)
            {
                double circularity = 4 * Math.PI * area / (perimeter * perimeter);
                return Math.Min(1.0, Math.Max(0.0, circularity));
            }
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "[CircleMeasurement] 圆度计算异常: {ErrorMessage}", ex.Message);
        }

        return 0.0;
    }

    private static bool TryRefineCircleByCaliper(
        Mat gray,
        double seedCenterX,
        double seedCenterY,
        double seedRadius,
        int minRadius,
        int maxRadius,
        out Position refinedCenter,
        out double refinedRadius,
        out double rmse,
        out int pointCount,
        CancellationToken cancellationToken = default)
    {
        refinedCenter = new Position(seedCenterX, seedCenterY);
        refinedRadius = seedRadius;
        rmse = double.NaN;
        pointCount = 0;

        if (seedRadius < 8)
        {
            return false;
        }

        var searchHalfWidth = Math.Clamp(seedRadius * 0.20, 6.0, 18.0);
        var averagingThickness = Math.Clamp(seedRadius / 18.0, 3.0, 7.0);
        var sampleCount = Math.Clamp((int)Math.Ceiling(searchHalfWidth * 6.0), 33, 81);
        var angularSamples = Math.Clamp((int)Math.Ceiling(seedRadius * 1.5), 36, 120);
        var expectedPosition = (sampleCount - 1) * 0.5;
        var edgePoints = new List<Point2f>(angularSamples);

        for (var i = 0; i < angularSamples; i++)
        {
            var angle = i * (2.0 * Math.PI / angularSamples);
            var dirX = Math.Cos(angle);
            var dirY = Math.Sin(angle);
            var start = new Point2d(
                seedCenterX + ((seedRadius - searchHalfWidth) * dirX),
                seedCenterY + ((seedRadius - searchHalfWidth) * dirY));
            var end = new Point2d(
                seedCenterX + ((seedRadius + searchHalfWidth) * dirX),
                seedCenterY + ((seedRadius + searchHalfWidth) * dirY));

            var profile = IndustrialCaliperKernel.SampleBandProfile(gray, start, end, averagingThickness, sampleCount, cancellationToken);
            var threshold = IndustrialCaliperKernel.EstimateEdgeThreshold(profile, minimumThreshold: 4.0);
            var edges = IndustrialCaliperKernel.DetectEdges(profile, threshold, "Both", sigma: 1.2);
            if (edges.Count == 0)
            {
                continue;
            }

            var bestEdge = edges
                .OrderBy(edge => Math.Abs(edge.Position - expectedPosition))
                .ThenByDescending(edge => edge.Strength)
                .First();

            var point = IndustrialCaliperKernel.InterpolatePosition(start, end, bestEdge.Position, sampleCount);
            edgePoints.Add(new Point2f((float)point.X, (float)point.Y));
        }

        return TryFitRefinedCircleFromCaliperPoints(
            edgePoints,
            seedCenterX,
            seedCenterY,
            seedRadius,
            minRadius,
            maxRadius,
            out refinedCenter,
            out refinedRadius,
            out rmse,
            out pointCount);
    }

    internal static bool TryFitRefinedCircleFromCaliperPoints(
        IReadOnlyList<Point2f> edgePoints,
        double seedCenterX,
        double seedCenterY,
        double seedRadius,
        int minRadius,
        int maxRadius,
        out Position refinedCenter,
        out double refinedRadius,
        out double rmse,
        out int inlierCount)
    {
        refinedCenter = new Position(seedCenterX, seedCenterY);
        refinedRadius = seedRadius;
        rmse = double.NaN;
        inlierCount = 0;

        if (edgePoints.Count < 8 || !double.IsFinite(seedRadius) || seedRadius <= 0)
        {
            return false;
        }

        var workingPoints = edgePoints.ToArray();
        var (cx, cy, radius) = FitCircleLeastSquares(workingPoints);
        if (!double.IsFinite(cx) || !double.IsFinite(cy) || !double.IsFinite(radius) || radius <= 0)
        {
            return false;
        }

        // 单轮径向残差 MAD 离群剔除（防止局部反光/缺口边缘点将 Kåsa 拟合拉飞）
        if (workingPoints.Length >= 12)
        {
            var residuals = new double[workingPoints.Length];
            for (var i = 0; i < workingPoints.Length; i++)
            {
                var dx = workingPoints[i].X - cx;
                var dy = workingPoints[i].Y - cy;
                residuals[i] = Math.Abs(Math.Sqrt((dx * dx) + (dy * dy)) - radius);
            }

            var medianRes = MeasurementStatisticsHelper.ComputeMedian(residuals);
            var absDeviations = new double[residuals.Length];
            for (var i = 0; i < residuals.Length; i++)
            {
                absDeviations[i] = Math.Abs(residuals[i] - medianRes);
            }

            var mad = MeasurementStatisticsHelper.ComputeMedian(absDeviations);
            var sigma = Math.Max(0.35, mad * MeasurementStatisticsHelper.NormalConsistencyMadScaleFactor);
            var cutoff = medianRes + Math.Max(1.5, 3.0 * sigma);

            var inliers = new List<Point2f>(workingPoints.Length);
            for (var i = 0; i < workingPoints.Length; i++)
            {
                if (residuals[i] <= cutoff)
                {
                    inliers.Add(workingPoints[i]);
                }
            }

            var minRequiredInliers = Math.Max(8, (int)Math.Ceiling(workingPoints.Length * 0.60));
            if (inliers.Count >= minRequiredInliers && inliers.Count < workingPoints.Length)
            {
                var trimmedArray = inliers.ToArray();
                var (trimmedCx, trimmedCy, trimmedRadius) = FitCircleLeastSquares(trimmedArray);
                if (double.IsFinite(trimmedCx) && double.IsFinite(trimmedCy) && double.IsFinite(trimmedRadius) && trimmedRadius > 0)
                {
                    workingPoints = trimmedArray;
                    cx = trimmedCx;
                    cy = trimmedCy;
                    radius = trimmedRadius;
                }
            }
        }

        var maxDriftPx = Math.Max(4.0, seedRadius * 0.35);
        var centerDrift = Math.Sqrt(((cx - seedCenterX) * (cx - seedCenterX)) + ((cy - seedCenterY) * (cy - seedCenterY)));
        var radiusDrift = Math.Abs(radius - seedRadius);
        if (centerDrift > maxDriftPx || radiusDrift > maxDriftPx)
        {
            return false;
        }

        if (maxRadius > minRadius && minRadius >= 0)
        {
            var lowerBound = Math.Max(1.0, minRadius * 0.80);
            var upperBound = maxRadius * 1.20;
            if (radius < lowerBound || radius > upperBound)
            {
                return false;
            }
        }

        inlierCount = workingPoints.Length;
        refinedCenter = new Position(cx, cy);
        refinedRadius = radius;
        rmse = ComputeCircleRmse(workingPoints, cx, cy, radius);
        return true;
    }

    internal static (double cx, double cy, double r) FitCircleLeastSquares(Point2f[] points)
    {
        var n = points.Length;
        if (n < 3)
        {
            return (double.NaN, double.NaN, double.NaN);
        }

        var meanX = points.Average(point => point.X);
        var meanY = points.Average(point => point.Y);
        var scale = points
            .Select(point => Math.Sqrt(Math.Pow(point.X - meanX, 2) + Math.Pow(point.Y - meanY, 2)))
            .DefaultIfEmpty(0.0)
            .Average();
        if (scale < 1e-9)
        {
            return (double.NaN, double.NaN, double.NaN);
        }

        double sumX = 0;
        double sumY = 0;
        double sumX2 = 0;
        double sumY2 = 0;
        double sumXY = 0;
        double sumX3 = 0;
        double sumY3 = 0;
        double sumX2Y = 0;
        double sumXY2 = 0;

        foreach (var point in points)
        {
            var x = (point.X - meanX) / scale;
            var y = (point.Y - meanY) / scale;
            sumX += x;
            sumY += y;
            sumX2 += x * x;
            sumY2 += y * y;
            sumXY += x * y;
            sumX3 += x * x * x;
            sumY3 += y * y * y;
            sumX2Y += x * x * y;
            sumXY2 += x * y * y;
        }

        var a = (n * sumX2) - (sumX * sumX);
        var b = (n * sumXY) - (sumX * sumY);
        var c = (n * sumY2) - (sumY * sumY);
        var d = 0.5 * ((n * sumX3) + (n * sumXY2) - (sumX * sumX2) - (sumX * sumY2));
        var e = 0.5 * ((n * sumX2Y) + (n * sumY3) - (sumY * sumX2) - (sumY * sumY2));

        var det = (a * c) - (b * b);
        if (Math.Abs(det) < 1e-10)
        {
            return (double.NaN, double.NaN, double.NaN);
        }

        var normalizedCx = ((d * c) - (b * e)) / det;
        var normalizedCy = ((a * e) - (b * d)) / det;
        var normalizedR = Math.Sqrt((sumX2 / n) - ((2 * normalizedCx * sumX) / n) + (normalizedCx * normalizedCx)
                                    + (sumY2 / n) - ((2 * normalizedCy * sumY) / n) + (normalizedCy * normalizedCy));

        var cx = (normalizedCx * scale) + meanX;
        var cy = (normalizedCy * scale) + meanY;
        var radius = normalizedR * scale;
        return (cx, cy, radius);
    }

    internal static double ComputeCircleRmse(IEnumerable<Point2f> points, double cx, double cy, double radius)
    {
        var errors = points
            .Select(point => Math.Sqrt(Math.Pow(point.X - cx, 2) + Math.Pow(point.Y - cy, 2)) - radius)
            .ToArray();
        if (errors.Length == 0)
        {
            return double.NaN;
        }

        return Math.Sqrt(errors.Select(error => error * error).Average());
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var method = GetStringParam(@operator, "Method", "HoughCircle");
        var normalizedMethod = method.Trim();

        if (!TryReadStrictIntParam(@operator, "MinRadius", 10, out var minRadius) ||
            !TryReadStrictIntParam(@operator, "MaxRadius", 200, out var maxRadius))
        {
            return ValidationResult.Invalid("最小半径与最大半径必须是有效整数");
        }

        if (minRadius < 0)
        {
            return ValidationResult.Invalid("最小半径不能为负数");
        }
        if (maxRadius <= minRadius)
        {
            return ValidationResult.Invalid("最大半径必须大于最小半径");
        }

        if (normalizedMethod.Equals("HoughCircle", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryReadStrictDoubleParam(@operator, "Dp", 1.0, out var dp) || dp < 0.5 || dp > 4.0)
            {
                return ValidationResult.Invalid("分辨率比必须在 0.5-4.0 之间");
            }
            if (!TryReadStrictDoubleParam(@operator, "MinDist", 50.0, out var minDist) || minDist < 1.0)
            {
                return ValidationResult.Invalid("最小圆距必须大于等于 1");
            }
            if (!TryReadStrictDoubleParam(@operator, "Param1", 100.0, out var param1) || param1 < 0 || param1 > 255)
            {
                return ValidationResult.Invalid("Canny阈值必须在 0-255 之间");
            }
            if (!TryReadStrictDoubleParam(@operator, "Param2", 30.0, out var param2) || param2 < 0 || param2 > 255)
            {
                return ValidationResult.Invalid("累加器阈值必须在 0-255 之间");
            }

            return ValidationResult.Valid();
        }

        if (normalizedMethod.Equals("FitEllipse", StringComparison.OrdinalIgnoreCase))
        {
            return ValidationResult.Valid();
        }

        if (!normalizedMethod.Equals("CaliperFitV2", StringComparison.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("Method must be HoughCircle, FitEllipse or CaliperFitV2");
        }

        if (minRadius < 1)
        {
            return ValidationResult.Invalid("CaliperFitV2 最小半径必须大于等于 1");
        }

        var searchCenterMode = GetStringParam(@operator, "SearchCenterMode", "ImageCenter").Trim();
        var isExplicitSearchCenter = searchCenterMode.Equals("Explicit", StringComparison.OrdinalIgnoreCase);
        if (!searchCenterMode.Equals("ImageCenter", StringComparison.OrdinalIgnoreCase) &&
            !isExplicitSearchCenter)
        {
            return ValidationResult.Invalid("SearchCenterMode must be ImageCenter or Explicit");
        }

        if (!TryParseDefinedEnum(GetStringParam(@operator, "EdgePolarity", "Auto"), out CircleCaliperFitV2EdgePolarity _) ||
            !TryParseDefinedEnum(GetStringParam(@operator, "OutlierMode", "Mad"), out CircleCaliperFitV2OutlierMode outlierMode) ||
            !TryParseDefinedEnum(GetStringParam(@operator, "RefinementLoss", "Legacy"), out CircleCaliperFitV2RefinementLoss _))
        {
            return ValidationResult.Invalid("CaliperFitV2 enum parameters are invalid");
        }

        if (!TryReadStrictDoubleParam(@operator, "NominalRadius", 100.0, out var nominalRadius) ||
            !TryReadStrictDoubleParam(@operator, "AveragingThickness", 5.0, out var averagingThickness) ||
            !TryReadStrictDoubleParam(@operator, "GaussianSigma", 1.2, out var gaussianSigma) ||
            !TryReadStrictDoubleParam(@operator, "EdgeThreshold", 0.0, out var edgeThreshold) ||
            !TryReadStrictDoubleParam(@operator, "MinEdgeStrength", 4.0, out var minEdgeStrength) ||
            !TryReadStrictDoubleParam(@operator, "MinCoverageRatio", 0.35, out var minCoverageRatio) ||
            !TryReadStrictDoubleParam(@operator, "MinAngularCoverageDegrees", 180.0, out var minAngularCoverage) ||
            !TryReadStrictDoubleParam(@operator, "MaxResidualRmse", 2.0, out var maxResidualRmse))
        {
            return ValidationResult.Invalid("CaliperFitV2 numeric parameters must be finite");
        }

        var outlierThreshold = 3.5;
        if (outlierMode != CircleCaliperFitV2OutlierMode.None &&
            !TryReadStrictDoubleParam(@operator, "OutlierThreshold", 3.5, out outlierThreshold))
        {
            return ValidationResult.Invalid("CaliperFitV2 numeric parameters must be finite");
        }

        if (isExplicitSearchCenter &&
            (!TryReadStrictDoubleParam(@operator, "SearchCenterX", 0.0, out _) ||
             !TryReadStrictDoubleParam(@operator, "SearchCenterY", 0.0, out _)))
        {
            return ValidationResult.Invalid("CaliperFitV2 numeric parameters must be finite");
        }

        if (nominalRadius < minRadius || nominalRadius > maxRadius)
        {
            return ValidationResult.Invalid("NominalRadius must be inside MinRadius and MaxRadius");
        }

        if (averagingThickness < 1.0 || averagingThickness > 128.0 ||
            gaussianSigma < 0.0 || gaussianSigma > 12.0 ||
            edgeThreshold < 0.0 || edgeThreshold > 255.0 ||
            minEdgeStrength < 0.0 || minEdgeStrength > 255.0 ||
            minCoverageRatio < 0.0 || minCoverageRatio > 1.0 ||
            minAngularCoverage < 0.0 || minAngularCoverage > 360.0 ||
            (outlierMode != CircleCaliperFitV2OutlierMode.None && (outlierThreshold <= 0.0 || outlierThreshold > 20.0)) ||
            maxResidualRmse <= 0.0 || maxResidualRmse > 128.0)
        {
            return ValidationResult.Invalid("CaliperFitV2 numeric parameters are outside supported limits");
        }

        if (!TryReadStrictIntParam(@operator, "CaliperCount", 96, out var caliperCount) ||
            !TryReadStrictIntParam(@operator, "ProfileSampleCount", 129, out var profileSampleCount) ||
            !TryReadStrictIntParam(@operator, "MinValidCalipers", 24, out var minValidCalipers) ||
            !TryReadStrictIntParam(@operator, "MaxOutlierIterations", 3, out var maxOutlierIterations))
        {
            return ValidationResult.Invalid("CaliperFitV2 bounded collection parameters are invalid");
        }

        if (caliperCount < 3 || caliperCount > CircleCaliperFitV2Request.MaxCaliperCountLimit ||
            profileSampleCount < 16 || profileSampleCount > CircleCaliperFitV2Request.MaxProfileSampleCountLimit ||
            minValidCalipers < 3 || minValidCalipers > caliperCount ||
            maxOutlierIterations < 0 || maxOutlierIterations > 20)
        {
            return ValidationResult.Invalid("CaliperFitV2 bounded collection parameters are invalid");
        }

        checked
        {
            var edgePolarity = GetStringParam(@operator, "EdgePolarity", "Auto").Trim();
            var polarityMultiplier = edgePolarity.Equals("Auto", StringComparison.OrdinalIgnoreCase) ? 2L : 1L;
            var workUnits = polarityMultiplier *
                caliperCount *
                profileSampleCount *
                (long)Math.Ceiling(Math.Max(1.0, averagingThickness));
            if (workUnits > CircleCaliperFitV2Request.MaxSamplingWorkUnits)
            {
                return ValidationResult.Invalid($"CaliperFitV2 sampling work units exceed {CircleCaliperFitV2Request.MaxSamplingWorkUnits}");
            }
        }

        return ValidationResult.Valid();
    }

    internal static double[] ExtractRefinementCovariance(IReadOnlyList<CircleCaliperFitV2Diagnostic> diagnostics)
    {
        return diagnostics
            .Where(diagnostic => diagnostic.Code.StartsWith("refinement.covariance.", StringComparison.Ordinal) && diagnostic.Value.HasValue)
            .OrderBy(diagnostic => int.TryParse(diagnostic.Code["refinement.covariance.".Length..], out var index) ? index : int.MaxValue)
            .Select(diagnostic => diagnostic.Value!.Value)
            .ToArray();
    }
}
