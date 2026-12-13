// AffineTransformOperator.cs
// 仿射变换算子
// 执行旋转、缩放、平移等仿射变换
// 作者：蘅芜君
using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "仿射变换",
    Description = "使用三点或旋转-缩放-平移模式执行二维仿射变换。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "affine",
    Keywords = new[] { "affine", "warp", "rotate", "scale", "translate" }
)]
[AlgorithmInfo(
    Name = "二维图像仿射几何变换",
    CoreApi = "Cv2.GetAffineTransform / Cv2.GetRotationMatrix2D / Cv2.WarpAffine",
    ImplementationStrategy = "根据模式选择三对非共线控制点求解或绕图像中心构建旋转缩放平移 2×3 仿射矩阵（校验行列式非奇异），随后以双线性插值与黑色常量边界执行 Cv2.WarpAffine 重采样并输出变换矩阵。",
    TimeComplexity = "O(W_out×H_out×C)",
    TypicalLatency = "耗时与输出图像分辨率成正比，常规 200 万像素图像 CPU 双线性重采样约数毫秒",
    SpaceComplexity = "O(W_out×H_out×C)",
    SuitableUseCases = new[] { "基于定位基准点的工件平面刚性或仿射姿态摆正（平移、旋转、缩放与剪切校正）", "多工位相机平行视角下的平面线性坐标对齐与图像配准预处理" },
    UnsuitableUseCases = new[] { "相机倾斜拍摄导致的近大远小梯形透视畸变（应使用透视变换算子）", "镜头径向/切向非线性畸变或柔性材料局部非刚性形变校正" },
    KnownLimitations = new[] { "重采样固定采用双线性插值（InterpolationFlags.Linear），图像边界外区域固定以黑色常量（Scalar.Black）填充", "ThreePoint 模式仅取前 3 个控制点求解且要求三点严格不共线（三角形二倍面积大于 1e-6）" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待执行二维仿射几何变换的源图像，支持单通道灰度或多通道彩色图像。")]
[OutputPort("Image", "输出图像", PortDataType.Image, Description = "经二维仿射重采样后的输出图像，保留输入通道数与位深，越界区域填充为黑色。")]
[OutputPort("TransformMatrix", "仿射变换矩阵", PortDataType.Any, Description = "实际应用的 2×3 浮点仿射变换矩阵，以 double[2][3] 二维锯齿数组形式输出。")]
[OperatorParam("Mode", "Mode", "enum", Description = "仿射矩阵构建方式：ThreePoint 通过三对控制点求解，RotateScaleTranslate 绕图像中心旋转缩放并平移。", DefaultValue = "RotateScaleTranslate", Options = new[] { "ThreePoint|三点映射", "RotateScaleTranslate|旋转缩放平移" })]
[OperatorParam("SrcPoints", "Source Points", "string", Description = "三点模式下的源图像控制点 JSON 数组（支持 [[x,y],...] 或对象数组，单位 px），至少需 3 个不共线点。", DefaultValue = "[[0,0],[100,0],[0,100]]")]
[OperatorParam("DstPoints", "Destination Points", "string", Description = "三点模式下的目标图像对应控制点 JSON 数组（单位 px），取前 3 个不共线点与源控制点一一对应。", DefaultValue = "[[0,0],[100,0],[0,100]]")]
[OperatorParam("Angle", "Angle", "double", Description = "旋转缩放平移模式下绕输入图像中心逆时针旋转的角度（单位 °，范围 -3600~3600）。", DefaultValue = 0.0, Min = -3600.0, Max = 3600.0)]
[OperatorParam("Scale", "Scale", "double", Description = "旋转缩放平移模式下的等比例缩放因子（必须大于 0，1.0 表示保持原尺寸比例）。", DefaultValue = 1.0, Min = 0.001, Max = 1000.0)]
[OperatorParam("TranslateX", "Translate X", "double", Description = "旋转缩放平移模式下沿水平 X 轴附加的平移量（单位 px，正值向右平移）。", DefaultValue = 0.0, Min = -100000.0, Max = 100000.0)]
[OperatorParam("TranslateY", "Translate Y", "double", Description = "旋转缩放平移模式下沿垂直 Y 轴附加的平移量（单位 px，正值向下平移）。", DefaultValue = 0.0, Min = -100000.0, Max = 100000.0)]
[OperatorParam("OutputWidth", "Output Width", "int", Description = "输出图像目标宽度（单位 px）；设为 0 时自动沿用输入图像的宽度。", DefaultValue = 0, Min = 0, Max = 10000)]
[OperatorParam("OutputHeight", "Output Height", "int", Description = "输出图像目标高度（单位 px）；设为 0 时自动沿用输入图像的高度。", DefaultValue = 0, Min = 0, Max = 10000)]
public class AffineTransformOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.AffineTransform;

    public AffineTransformOperator(ILogger<AffineTransformOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required"));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid"));
        }

        var mode = GetStringParam(@operator, "Mode", "RotateScaleTranslate");
        var width = GetIntParam(@operator, "OutputWidth", 0, 0, 10000);
        var height = GetIntParam(@operator, "OutputHeight", 0, 0, 10000);

        if (width <= 0)
        {
            width = src.Width;
        }

        if (height <= 0)
        {
            height = src.Height;
        }

        Mat affineMatrix;

        if (mode.Equals("ThreePoint", StringComparison.OrdinalIgnoreCase))
        {
            var srcPointsJson = GetStringParam(@operator, "SrcPoints", string.Empty);
            var dstPointsJson = GetStringParam(@operator, "DstPoints", string.Empty);

            if (!TryParsePointArray(srcPointsJson, out var srcPoints, out var srcError) || srcPoints.Length < 3)
            {
                return Task.FromResult(OperatorExecutionOutput.Failure($"SrcPoints must contain at least 3 points. {srcError}"));
            }

            if (!TryParsePointArray(dstPointsJson, out var dstPoints, out var dstError) || dstPoints.Length < 3)
            {
                return Task.FromResult(OperatorExecutionOutput.Failure($"DstPoints must contain at least 3 points. {dstError}"));
            }

            if (!TryEnsureNonCollinear(srcPoints.Take(3).ToArray(), "SrcPoints", out var srcDegenerateError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(srcDegenerateError));
            }

            if (!TryEnsureNonCollinear(dstPoints.Take(3).ToArray(), "DstPoints", out var dstDegenerateError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(dstDegenerateError));
            }

            affineMatrix = Cv2.GetAffineTransform(srcPoints.Take(3).ToArray(), dstPoints.Take(3).ToArray());
            if (!TryValidateAffineMatrix(affineMatrix, out var matrixError))
            {
                affineMatrix.Dispose();
                return Task.FromResult(OperatorExecutionOutput.Failure(matrixError));
            }
        }
        else
        {
            var angle = GetDoubleParam(@operator, "Angle", 0.0, -3600.0, 3600.0);
            var scale = GetDoubleParam(@operator, "Scale", 1.0, 0.001, 1000.0);
            var tx = GetDoubleParam(@operator, "TranslateX", 0.0, -100000.0, 100000.0);
            var ty = GetDoubleParam(@operator, "TranslateY", 0.0, -100000.0, 100000.0);

            var center = new Point2f(src.Width / 2f, src.Height / 2f);
            affineMatrix = Cv2.GetRotationMatrix2D(center, angle, scale);
            affineMatrix.Set(0, 2, affineMatrix.At<double>(0, 2) + tx);
            affineMatrix.Set(1, 2, affineMatrix.At<double>(1, 2) + ty);
        }

        var transformed = new Mat();
        Cv2.WarpAffine(src, transformed, affineMatrix, new Size(width, height), InterpolationFlags.Linear, BorderTypes.Constant, Scalar.Black);

        var matrixArray = new[]
        {
            new[] { affineMatrix.At<double>(0, 0), affineMatrix.At<double>(0, 1), affineMatrix.At<double>(0, 2) },
            new[] { affineMatrix.At<double>(1, 0), affineMatrix.At<double>(1, 1), affineMatrix.At<double>(1, 2) }
        };

        var output = new Dictionary<string, object>
        {
            { "TransformMatrix", matrixArray }
        };

        affineMatrix.Dispose();

        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(transformed, output)));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var mode = GetStringParam(@operator, "Mode", "RotateScaleTranslate");
        var validModes = new[] { "ThreePoint", "RotateScaleTranslate" };
        if (!validModes.Contains(mode, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("Mode must be ThreePoint or RotateScaleTranslate");
        }

        if (mode.Equals("ThreePoint", StringComparison.OrdinalIgnoreCase))
        {
            var srcPoints = GetStringParam(@operator, "SrcPoints", string.Empty);
            var dstPoints = GetStringParam(@operator, "DstPoints", string.Empty);
            if (!TryParsePointArray(srcPoints, out var src, out var srcError) || src.Length < 3)
            {
                return ValidationResult.Invalid($"SrcPoints must contain at least 3 points. {srcError}");
            }

            if (!TryParsePointArray(dstPoints, out var dst, out var dstError) || dst.Length < 3)
            {
                return ValidationResult.Invalid($"DstPoints must contain at least 3 points. {dstError}");
            }

            if (!TryEnsureNonCollinear(src.Take(3).ToArray(), "SrcPoints", out var srcDegenerateError))
            {
                return ValidationResult.Invalid(srcDegenerateError);
            }

            if (!TryEnsureNonCollinear(dst.Take(3).ToArray(), "DstPoints", out var dstDegenerateError))
            {
                return ValidationResult.Invalid(dstDegenerateError);
            }
        }

        var scale = GetDoubleParam(@operator, "Scale", 1.0);
        if (scale <= 0)
        {
            return ValidationResult.Invalid("Scale must be greater than 0");
        }

        return ValidationResult.Valid();
    }

    private static bool TryParsePointArray(string json, out Point2f[] points, out string error)
    {
        points = Array.Empty<Point2f>();
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "JSON is empty.";
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                error = "JSON root must be an array.";
                return false;
            }

            var parsed = new List<Point2f>();
            var index = 0;
            foreach (var element in doc.RootElement.EnumerateArray())
            {
                if (element.ValueKind == JsonValueKind.Array && element.GetArrayLength() >= 2)
                {
                    if (!TryParseElementAsFloat(element[0], out var x, out var xError))
                    {
                        error = $"Point[{index}].X {xError}";
                        return false;
                    }

                    if (!TryParseElementAsFloat(element[1], out var y, out var yError))
                    {
                        error = $"Point[{index}].Y {yError}";
                        return false;
                    }

                    parsed.Add(new Point2f(x, y));
                }
                else if (element.ValueKind == JsonValueKind.Object)
                {
                    if (!TryGetPropertyAsFloat(element, out var x, out var xError, "x", "X"))
                    {
                        error = $"Point[{index}].X {xError}";
                        return false;
                    }

                    if (!TryGetPropertyAsFloat(element, out var y, out var yError, "y", "Y"))
                    {
                        error = $"Point[{index}].Y {yError}";
                        return false;
                    }

                    parsed.Add(new Point2f(x, y));
                }
                else
                {
                    error = $"Point[{index}] must be an array or object.";
                    return false;
                }

                index++;
            }

            points = parsed.ToArray();
            if (points.Length == 0)
            {
                error = "Point array is empty.";
                return false;
            }

            return true;
        }
        catch (JsonException ex)
        {
            error = $"Invalid point JSON: {ex.Message}";
            return false;
        }
    }

    private static bool TryParseElementAsFloat(JsonElement element, out float value, out string error)
    {
        value = 0f;
        error = string.Empty;
        switch (element.ValueKind)
        {
            case JsonValueKind.Number:
                var parsed = element.GetSingle();
                if (!float.IsFinite(parsed))
                {
                    error = "must be finite.";
                    return false;
                }

                value = parsed;
                return true;
            case JsonValueKind.String:
                if (float.TryParse(element.GetString(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var fromString) &&
                    float.IsFinite(fromString))
                {
                    value = fromString;
                    return true;
                }

                error = "must be a valid number.";
                return false;
            default:
                error = "must be a number or numeric string.";
                return false;
        }
    }

    private static bool TryGetPropertyAsFloat(JsonElement obj, out float value, out string error, params string[] names)
    {
        value = 0f;
        error = "is required.";
        foreach (var name in names)
        {
            if (!obj.TryGetProperty(name, out var propertyValue))
            {
                continue;
            }

            return TryParseElementAsFloat(propertyValue, out value, out error);
        }

        return false;
    }

    private static bool TryEnsureNonCollinear(Point2f[] points, string label, out string error)
    {
        if (points.Length < 3)
        {
            error = $"{label} must contain at least 3 points.";
            return false;
        }

        var twiceArea =
            (points[1].X - points[0].X) * (points[2].Y - points[0].Y) -
            (points[2].X - points[0].X) * (points[1].Y - points[0].Y);
        if (Math.Abs(twiceArea) <= 1e-6)
        {
            error = $"{label} is degenerate (collinear points).";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryValidateAffineMatrix(Mat matrix, out string error)
    {
        error = string.Empty;
        if (matrix.Empty() || matrix.Rows != 2 || matrix.Cols != 3)
        {
            error = "Affine matrix is invalid.";
            return false;
        }

        var a = matrix.At<double>(0, 0);
        var b = matrix.At<double>(0, 1);
        var c = matrix.At<double>(0, 2);
        var d = matrix.At<double>(1, 0);
        var e = matrix.At<double>(1, 1);
        var f = matrix.At<double>(1, 2);
        if (!double.IsFinite(a) || !double.IsFinite(b) || !double.IsFinite(c) ||
            !double.IsFinite(d) || !double.IsFinite(e) || !double.IsFinite(f))
        {
            error = "Affine matrix contains non-finite values.";
            return false;
        }

        var det = a * e - b * d;
        if (Math.Abs(det) <= 1e-12)
        {
            error = "Affine matrix is singular or near-singular.";
            return false;
        }

        return true;
    }
}

