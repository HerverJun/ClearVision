using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.Calibration;
using ClearVision.Product.Infrastructure.Memory;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "鱼眼去畸变",
    Description = "使用标定数据校正鱼眼镜头畸变，并支持 LUT 加速。",
    CategoryId = OperatorCategoryId.CalibrationAndCoordinates,
    IconName = "fisheye-undistort",
    Keywords = new[] { "Fisheye", "Undistort", "Distortion", "LUT", "Kannala-Brandt" }
)]
[InputPort("Image", "Input Image", PortDataType.Image, IsRequired = true)]
[InputPort("CalibrationData", "Calibration Data", PortDataType.String, IsRequired = false)]
[OutputPort("Image", "Undistorted Image", PortDataType.Image)]
[OutputPort("UndistortedImage", "Undistorted Image", PortDataType.Image)]
[OperatorParam("UseLut", "Use LUT Acceleration", "bool", DefaultValue = true)]
[OperatorParam("LutCacheSize", "LUT Cache Size", "int", DefaultValue = 10, Min = 1, Max = 100)]
[OperatorParam("Balance", "Balance", "double", DefaultValue = 0.0, Min = 0.0, Max = 1.0)]
[OperatorParam("NewImageSizeFactor", "New Image Size Factor", "double", DefaultValue = 1.0, Min = 0.1, Max = 2.0)]
public class FisheyeUndistortOperator : OperatorBase, IDisposable
{
    private readonly RefCountedResourceCache<string, (Mat Map1, Mat Map2)> _mapCache = new(
        defaultCapacity: 10,
        disposeResource: static maps =>
        {
            maps.Map1.Dispose();
            maps.Map2.Dispose();
        },
        comparer: StringComparer.Ordinal);

    internal int RetiredCacheEntryCount => _mapCache.RetiredCount;

    public override OperatorType OperatorType => OperatorType.FisheyeUndistort;

    public FisheyeUndistortOperator(ILogger<FisheyeUndistortOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required."));
        }

        if (!TryResolveCalibrationData(@operator, inputs, out var calibrationData, out var resolveError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(resolveError));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
        }

        if (!IntrinsicsCalibrationRuntimeFactory.TryCreate(
                calibrationData!,
                CalibrationKindV2.FisheyeIntrinsics,
                new[] { DistortionModelV2.KannalaBrandt },
                out var runtime,
                out var parseError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure($"Invalid fisheye CalibrationBundleV2: {parseError}"));
        }

        using (runtime)
        {
            if (!IntrinsicsCalibrationRuntimeFactory.TryRequireExactImageSize(runtime, src.Size(), out var sizeError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(sizeError));
            }

            var useLut = GetBoolParam(@operator, "UseLut", true);
            var lutCacheSize = GetIntParam(@operator, "LutCacheSize", 10, 1, 100);
            var balance = GetDoubleParam(@operator, "Balance", 0.0, 0.0, 1.0);
            var newImageSizeFactor = GetDoubleParam(@operator, "NewImageSizeFactor", 1.0, 0.1, 2.0);
            var outputSize = new Size(
                Math.Max(1, (int)Math.Round(src.Width * newImageSizeFactor)),
                Math.Max(1, (int)Math.Round(src.Height * newImageSizeFactor)));

            var cacheKey = IntrinsicsCalibrationRuntimeFactory.BuildCacheKey(
                runtime,
                profile: "undistort-fisheye",
                outputSize: outputSize,
                balance: balance,
                sizeFactor: newImageSizeFactor);

            var dst = new Mat();
            try
            {
                if (useLut)
                {
                    using var lease = _mapCache.GetOrAdd(
                        cacheKey,
                        _ => CreateFisheyeMaps(runtime, outputSize, balance),
                        capacityOverride: lutCacheSize);
                    Cv2.Remap(src, dst, lease.Resource.Map1, lease.Resource.Map2, InterpolationFlags.Linear, BorderTypes.Constant, Scalar.Black);
                }
                else
                {
                    var (map1, map2) = CreateFisheyeMaps(runtime, outputSize, balance);
                    try
                    {
                        Cv2.Remap(src, dst, map1, map2, InterpolationFlags.Linear, BorderTypes.Constant, Scalar.Black);
                    }
                    finally
                    {
                        map1.Dispose();
                        map2.Dispose();
                    }
                }
            }
            catch
            {
                dst.Dispose();
                throw;
            }

            var diagnostics = runtime.Bundle.Quality.Diagnostics?.Count > 0
                ? string.Join("; ", runtime.Bundle.Quality.Diagnostics)
                : "No diagnostics";
            var runtimeMonitoring = IntrinsicsCalibrationRuntimeFactory.BuildRuntimeMonitoringOutput(runtime);
            var gateStatus = runtime.RuntimeQualityAssessment.Status;

            if (!string.Equals(gateStatus, "pass", StringComparison.Ordinal))
            {
                Logger.LogWarning(
                    "Fisheye undistort runtime quality gate status={Status}. Mean={MeanError:F4}px, Max={MaxError:F4}px. {Summary}",
                    gateStatus,
                    runtime.RuntimeQualityAssessment.BaselineMeanError,
                    runtime.RuntimeQualityAssessment.BaselineMaxError,
                    runtime.RuntimeQualityAssessment.Summary);
            }

            var output = runtimeMonitoring;
            output["Applied"] = true;
            output["Accepted"] = runtime.Bundle.Quality.Accepted;
            output["CalibrationKind"] = runtime.Bundle.CalibrationKind.ToString();
            output["DistortionModel"] = runtime.Bundle.Distortion?.Model.ToString() ?? DistortionModelV2.None.ToString();
            output["UseLutAcceleration"] = useLut;
            output["OriginalSize"] = new { Width = src.Width, Height = src.Height };
            output["OutputSize"] = new { Width = outputSize.Width, Height = outputSize.Height };
            output["Balance"] = balance;
            output["Diagnostics"] = diagnostics;
            output["Message"] = "Fisheye undistortion applied using CalibrationBundleV2.";

            var resultData = CreateImageOutput(dst, output);
            if (resultData.TryGetValue("Image", out var imgObj) && imgObj is ImageWrapper primaryWrapper)
            {
                resultData["UndistortedImage"] = primaryWrapper.CreateSharedView();
            }

            return Task.FromResult(OperatorExecutionOutput.Success(resultData));
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var balance = GetDoubleParam(@operator, "Balance", 0.0);
        if (balance < 0.0 || balance > 1.0)
        {
            return ValidationResult.Invalid("Balance must be between 0.0 and 1.0.");
        }

        var newImageSizeFactor = GetDoubleParam(@operator, "NewImageSizeFactor", 1.0);
        if (newImageSizeFactor < 0.1 || newImageSizeFactor > 2.0)
        {
            return ValidationResult.Invalid("NewImageSizeFactor must be between 0.1 and 2.0.");
        }

        var lutCacheSize = GetIntParam(@operator, "LutCacheSize", 10);
        if (lutCacheSize < 1 || lutCacheSize > 100)
        {
            return ValidationResult.Invalid("LutCacheSize must be between 1 and 100.");
        }

        return ValidationResult.Valid();
    }

    private bool TryResolveCalibrationData(
        Operator @operator,
        Dictionary<string, object>? inputs,
        out string? calibrationData,
        out string error)
    {
        calibrationData = null;
        error = "Calibration data is required.";

        if (inputs != null &&
            inputs.TryGetValue("CalibrationData", out var calibrationObj) &&
            calibrationObj is string calibrationText &&
            !string.IsNullOrWhiteSpace(calibrationText))
        {
            calibrationData = calibrationText;
            error = string.Empty;
            return true;
        }

        var inlineParameterData = GetStringParam(@operator, "CalibrationData", "");
        if (string.IsNullOrWhiteSpace(inlineParameterData))
        {
            return false;
        }

        calibrationData = inlineParameterData;
        error = string.Empty;
        return true;
    }

    private static (Mat map1, Mat map2) CreateFisheyeMaps(
        IntrinsicsCalibrationRuntime runtime,
        Size outputSize,
        double balance)
    {
        using var rotation = Mat.Eye(3, 3, MatType.CV_64FC1);
        using var newCameraMatrix = new Mat();
        Cv2.FishEye.EstimateNewCameraMatrixForUndistortRectify(
            runtime.CameraMatrix,
            runtime.DistCoeffs,
            runtime.CalibrationImageSize,
            rotation,
            newCameraMatrix,
            balance,
            outputSize,
            1.0);

        var map1 = new Mat();
        var map2 = new Mat();
        Cv2.FishEye.InitUndistortRectifyMap(
            runtime.CameraMatrix,
            runtime.DistCoeffs,
            rotation,
            newCameraMatrix,
            outputSize,
            MatType.CV_32FC1,
            map1,
            map2);

        return (map1, map2);
    }

    public void Dispose()
    {
        _mapCache.Dispose();
        GC.SuppressFinalize(this);
    }
}
