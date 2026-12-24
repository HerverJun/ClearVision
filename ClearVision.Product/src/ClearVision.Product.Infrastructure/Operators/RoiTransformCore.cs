// RoiTransformCore.cs
// 零原生 OpenCV P/Invoke 依赖的 ROI 位姿变换纯托管核心：
// 1. InvariantCulture + double.IsFinite 严格参数与多格式上游载荷解析（拒绝 bool、NaN/Infinity、小数整型与千分位歧义）
// 2. 多容器兼容：单字典/只读字典/非泛型字典、列表序列、JsonElement/JSON 文本、强类型视觉值对象及匿名对象（如 LocalDeformableMatching BoundingBox、PyramidShapeMatch OpenCvSharp.Point）
// 3. 单目标 MatchIndex > 0 越界拦截、空列表与列表越界拦截、畸形 BaseRoi（Width/Height <= 0 或 int 溢出）及半损坏角点/位姿失败关闭
// 4. 双精度四角刚性旋转缩放（支持 ImageClockwise 与定位纠偏链一致的 Y 向下顺时针正角约定，以及 OpenCvCounterClockwise 兼容 Cv2.GetRotationMatrix2D 逆时针正角约定；角度统一归一化至 [-180°, 180°)，90°/-90°/-180° 象限精确三角函数与奇数尺寸半像素无偏）与防 32 位有符号整型溢出 AABB 求解

using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

internal readonly record struct RoiTransformRect(int X, int Y, int Width, int Height)
{
    public double CenterX => X + (Width * 0.5);
    public double CenterY => Y + (Height * 0.5);

    public Dictionary<string, object> ToDictionary() =>
        new()
        {
            ["X"] = X,
            ["Y"] = Y,
            ["Width"] = Width,
            ["Height"] = Height
        };
}

internal readonly record struct RoiTransformPoint2D(double X, double Y);

internal readonly record struct RoiTransformPose(
    double CenterX,
    double CenterY,
    double AngleDeg,
    double Scale);

internal enum RoiTransformAngleConvention
{
    ImageClockwise = 0,
    OpenCvCounterClockwise = 1
}

internal readonly record struct RoiTransformResult(
    RoiTransformRect BaseRoi,
    RoiTransformPose Pose,
    double EffectiveScale,
    RoiTransformPoint2D TopLeft,
    RoiTransformPoint2D TopRight,
    RoiTransformPoint2D BottomRight,
    RoiTransformPoint2D BottomLeft,
    RoiTransformRect SearchRegion,
    RoiTransformAngleConvention AngleConvention = RoiTransformAngleConvention.ImageClockwise);

internal static class RoiTransformCore
{
    public const int DefaultMatchIndex = 0;
    public const int MinMatchIndex = 0;
    public const int MaxMatchIndex = 100;
    public const double IntegerSnapEpsilon = 1e-9;
    public const string ImageClockwiseConventionName = "ImageClockwise";
    public const string OpenCvCounterClockwiseConventionName = "OpenCvCounterClockwise";
    public const string DefaultAngleConvention = ImageClockwiseConventionName;

    private const int MaxNestedMatchResultDepth = 4;

    private static readonly string[] AngleKeys = ["Angle", "AngleDeg", "Rotation", "RotationDeg"];
    private static readonly string[] ScaleKeys = ["Scale", "ScaleFactor"];

    private enum PoseParseStatus
    {
        Success = 0,
        MissingPoseFields = 1,
        MalformedField = 2
    }

    public static ValidationResult ValidateParameters(Operator @operator)
    {
        ArgumentNullException.ThrowIfNull(@operator);

        if (!TryResolveMatchIndex(@operator, out _, out var error))
        {
            return ValidationResult.Invalid(error);
        }

        if (!TryResolveAngleConvention(@operator, out _, out error))
        {
            return ValidationResult.Invalid(error);
        }

        return ValidationResult.Valid();
    }

    public static bool TryResolveAngleConvention(
        Operator @operator,
        out RoiTransformAngleConvention angleConvention,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        angleConvention = RoiTransformAngleConvention.ImageClockwise;
        error = string.Empty;

        var param = @operator.Parameters.FirstOrDefault(
            p => p.Name.Equals("AngleConvention", StringComparison.OrdinalIgnoreCase));
        if (param is null)
        {
            return true;
        }

        var raw = param.Value;
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            return true;
        }

        if (raw is RoiTransformAngleConvention typed)
        {
            if (!Enum.IsDefined(typed))
            {
                return Fail("AngleConvention must be ImageClockwise or OpenCvCounterClockwise.", out error);
            }

            angleConvention = typed;
            return true;
        }

        var text = raw switch
        {
            string s => s.Trim(),
            JsonElement { ValueKind: JsonValueKind.String } je => je.GetString()?.Trim(),
            _ => null
        };

        if (string.Equals(text, ImageClockwiseConventionName, StringComparison.OrdinalIgnoreCase))
        {
            angleConvention = RoiTransformAngleConvention.ImageClockwise;
            return true;
        }

        if (string.Equals(text, OpenCvCounterClockwiseConventionName, StringComparison.OrdinalIgnoreCase))
        {
            angleConvention = RoiTransformAngleConvention.OpenCvCounterClockwise;
            return true;
        }

        return Fail("AngleConvention must be ImageClockwise or OpenCvCounterClockwise.", out error);
    }

    public static bool TryResolveMatchIndex(Operator @operator, out int matchIndex, out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        matchIndex = DefaultMatchIndex;
        error = string.Empty;

        var param = @operator.Parameters.FirstOrDefault(
            p => p.Name.Equals("MatchIndex", StringComparison.OrdinalIgnoreCase));
        if (param is null)
        {
            return true;
        }

        // 若参数显式置空（ValueJson == null），按缺省值 0 处理；否则直接对原始 Value 严格解析
        var raw = param.Value;
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            return true;
        }

        if (!TryParseStrictInt(raw, out matchIndex))
        {
            return Fail("MatchIndex must be an integer between 0 and 100.", out error);
        }

        if (matchIndex < MinMatchIndex || matchIndex > MaxMatchIndex)
        {
            return Fail($"MatchIndex must be between {MinMatchIndex} and {MaxMatchIndex} (got {matchIndex}).", out error);
        }

        return true;
    }

    public static bool TryExecute(
        Operator @operator,
        IReadOnlyDictionary<string, object>? inputs,
        out RoiTransformResult result,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        result = default;

        if (!TryResolveMatchIndex(@operator, out var matchIndex, out error) ||
            !TryResolveAngleConvention(@operator, out var angleConvention, out error))
        {
            return false;
        }

        if (inputs is null)
        {
            return Fail("Inputs are required", out error);
        }

        if (!TryGetInputEntry(inputs, "BaseRoi", out var baseObj) || baseObj is null)
        {
            return Fail("BaseRoi is required", out error);
        }

        if (!TryParseBaseRoi(baseObj, out var baseRoi, out error))
        {
            return false;
        }

        if (!TryGetInputEntry(inputs, "Matches", out var matchesObj) || matchesObj is null)
        {
            return Fail("Matches is required", out error);
        }

        if (!TryResolveMatchPose(matchesObj, matchIndex, out var pose, out error))
        {
            return false;
        }

        return TryTransformRoi(baseRoi, pose, angleConvention, out result, out error);
    }

    public static bool TryParseBaseRoi(object? raw, out RoiTransformRect baseRoi, out string error)
    {
        baseRoi = default;
        error = string.Empty;

        if (raw is null)
        {
            return Fail("BaseRoi is required", out error);
        }

        int x;
        int y;
        int width;
        int height;

        switch (raw)
        {
            case RoiTransformRect typedRect:
                x = typedRect.X;
                y = typedRect.Y;
                width = typedRect.Width;
                height = typedRect.Height;
                break;

            case Rect cvRect:
                x = cvRect.X;
                y = cvRect.Y;
                width = cvRect.Width;
                height = cvRect.Height;
                break;

            case Rect2f cvRect2f:
                if (!TryConvertExactIntegralDouble(cvRect2f.X, out x) ||
                    !TryConvertExactIntegralDouble(cvRect2f.Y, out y) ||
                    !TryConvertExactIntegralDouble(cvRect2f.Width, out width) ||
                    !TryConvertExactIntegralDouble(cvRect2f.Height, out height))
                {
                    return Fail("BaseRoi coordinates and dimensions must be finite exact integers.", out error);
                }

                break;

            case Rect2d cvRect2d:
                if (!TryConvertExactIntegralDouble(cvRect2d.X, out x) ||
                    !TryConvertExactIntegralDouble(cvRect2d.Y, out y) ||
                    !TryConvertExactIntegralDouble(cvRect2d.Width, out width) ||
                    !TryConvertExactIntegralDouble(cvRect2d.Height, out height))
                {
                    return Fail("BaseRoi coordinates and dimensions must be finite exact integers.", out error);
                }

                break;

            case RegionOfInterest roiVo:
                if (!TryConvertExactIntegralDouble(roiVo.X, out x) ||
                    !TryConvertExactIntegralDouble(roiVo.Y, out y) ||
                    !TryConvertExactIntegralDouble(roiVo.Width, out width) ||
                    !TryConvertExactIntegralDouble(roiVo.Height, out height))
                {
                    return Fail("BaseRoi coordinates and dimensions must be finite exact integers.", out error);
                }

                break;

            case string jsonText:
                if (!TryParseJsonRoot(jsonText, out var parsedJson) ||
                    parsedJson.ValueKind != JsonValueKind.Object)
                {
                    return Fail("BaseRoi is invalid: expected Rect or object with integer X, Y, Width, Height.", out error);
                }

                return TryParseBaseRoi(parsedJson, out baseRoi, out error);

            default:
                if (!TryNormalizeObjectFields(raw, out var fields))
                {
                    return Fail("BaseRoi is invalid: expected Rect or object with integer X, Y, Width, Height.", out error);
                }

                if (!fields.TryGetValue("X", out var rawX) || !TryParseStrictInt(rawX, out x) ||
                    !fields.TryGetValue("Y", out var rawY) || !TryParseStrictInt(rawY, out y) ||
                    !fields.TryGetValue("Width", out var rawW) || !TryParseStrictInt(rawW, out width) ||
                    !fields.TryGetValue("Height", out var rawH) || !TryParseStrictInt(rawH, out height))
                {
                    return Fail("BaseRoi requires finite integer X, Y, Width, and Height fields.", out error);
                }

                break;
        }

        return TryValidateBaseRoiDimensions(x, y, width, height, out baseRoi, out error);
    }

    public static bool TryResolveMatchPose(
        object? matchesObj,
        int matchIndex,
        out RoiTransformPose pose,
        out string error)
    {
        pose = default;
        error = string.Empty;

        if (matchIndex < MinMatchIndex || matchIndex > MaxMatchIndex)
        {
            return Fail($"MatchIndex must be between {MinMatchIndex} and {MaxMatchIndex} (got {matchIndex}).", out error);
        }

        if (matchesObj is null)
        {
            return Fail("Matches is required", out error);
        }

        if (matchesObj is string text)
        {
            if (!TryParseJsonRoot(text, out var jsonRoot) ||
                jsonRoot.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
            {
                return Fail("Matches does not contain a usable match result", out error);
            }

            return TryResolveMatchPose(jsonRoot, matchIndex, out pose, out error);
        }

        if (matchesObj is DetectionList detectionList)
        {
            return TryResolvePoseFromSequence(detectionList.Detections, matchIndex, out pose, out error);
        }

        if (matchesObj is JsonElement jsonElement)
        {
            return jsonElement.ValueKind switch
            {
                JsonValueKind.Object => TryResolveSingleMatchItem(jsonElement, matchIndex, out pose, out error),
                JsonValueKind.Array => TryResolveJsonArrayMatch(jsonElement, matchIndex, out pose, out error),
                _ => Fail("Matches does not contain a usable match result", out error)
            };
        }

        // 优先识别字典容器（含只读字典与非泛型字典），防止 IReadOnlyDictionary 被当作 IEnumerable<KeyValuePair> 遍历
        if (IsDictionaryLike(matchesObj) || IsSingleMatchObject(matchesObj))
        {
            return TryResolveSingleMatchItem(matchesObj, matchIndex, out pose, out error);
        }

        if (matchesObj is IEnumerable enumerable)
        {
            return TryResolvePoseFromSequence(enumerable, matchIndex, out pose, out error);
        }

        return Fail("Matches does not contain a usable match result", out error);
    }

    public static bool TryTransformRoi(
        RoiTransformRect baseRoi,
        RoiTransformPose pose,
        out RoiTransformResult result,
        out string error) =>
        TryTransformRoi(baseRoi, pose, RoiTransformAngleConvention.ImageClockwise, out result, out error);

    public static bool TryTransformRoi(
        RoiTransformRect baseRoi,
        RoiTransformPose pose,
        RoiTransformAngleConvention angleConvention,
        out RoiTransformResult result,
        out string error)
    {
        result = default;
        error = string.Empty;

        if (!Enum.IsDefined(angleConvention))
        {
            return Fail("AngleConvention must be ImageClockwise or OpenCvCounterClockwise.", out error);
        }

        if (!TryValidateBaseRoiDimensions(baseRoi.X, baseRoi.Y, baseRoi.Width, baseRoi.Height, out _, out error))
        {
            return false;
        }

        if (!double.IsFinite(pose.CenterX) ||
            !double.IsFinite(pose.CenterY) ||
            !double.IsFinite(pose.AngleDeg) ||
            !double.IsFinite(pose.Scale))
        {
            return Fail("Match pose contains non-finite Center, Angle, or Scale values.", out error);
        }

        // 保持既有公开契约：有限的非正缩放系数（Scale <= 0）自动重置为 1.0
        var effectiveScale = pose.Scale <= 0.0 ? 1.0 : pose.Scale;
        var normalizedAngleDeg = NormalizeAngleDegrees(pose.AngleDeg);
        var normalizedPose = pose with { AngleDeg = normalizedAngleDeg };

        var halfW = baseRoi.Width * 0.5;
        var halfH = baseRoi.Height * 0.5;
        ComputeExactDegreeCosSin(normalizedAngleDeg, out var cos, out var sin);

        var topLeft = TransformLocalCorner(pose.CenterX, pose.CenterY, -halfW, -halfH, cos, sin, effectiveScale, angleConvention);
        var topRight = TransformLocalCorner(pose.CenterX, pose.CenterY, +halfW, -halfH, cos, sin, effectiveScale, angleConvention);
        var bottomRight = TransformLocalCorner(pose.CenterX, pose.CenterY, +halfW, +halfH, cos, sin, effectiveScale, angleConvention);
        var bottomLeft = TransformLocalCorner(pose.CenterX, pose.CenterY, -halfW, +halfH, cos, sin, effectiveScale, angleConvention);

        var extentX = effectiveScale * ((halfW * Math.Abs(cos)) + (halfH * Math.Abs(sin)));
        var extentY = effectiveScale * ((halfW * Math.Abs(sin)) + (halfH * Math.Abs(cos)));

        if (!double.IsFinite(extentX) || !double.IsFinite(extentY) ||
            !double.IsFinite(topLeft.X) || !double.IsFinite(topLeft.Y) ||
            !double.IsFinite(topRight.X) || !double.IsFinite(topRight.Y) ||
            !double.IsFinite(bottomRight.X) || !double.IsFinite(bottomRight.Y) ||
            !double.IsFinite(bottomLeft.X) || !double.IsFinite(bottomLeft.Y))
        {
            return Fail("Transformed SearchRegion coordinates overflowed floating-point bounds.", out error);
        }

        var minX = SnapNearInteger(pose.CenterX - extentX);
        var maxX = SnapNearInteger(pose.CenterX + extentX);
        var minY = SnapNearInteger(pose.CenterY - extentY);
        var maxY = SnapNearInteger(pose.CenterY + extentY);

        var left = Math.Floor(minX);
        var top = Math.Floor(minY);
        var right = Math.Ceiling(maxX);
        var bottom = Math.Ceiling(maxY);

        if (!double.IsFinite(left) || !double.IsFinite(top) ||
            !double.IsFinite(right) || !double.IsFinite(bottom) ||
            left < int.MinValue || left > int.MaxValue ||
            top < int.MinValue || top > int.MaxValue ||
            right < int.MinValue || right > int.MaxValue ||
            bottom < int.MinValue || bottom > int.MaxValue)
        {
            return Fail("Transformed SearchRegion coordinates exceed 32-bit integer bounds.", out error);
        }

        var xLong = (long)left;
        var yLong = (long)top;
        var widthLong = Math.Max(1L, (long)right - xLong);
        var heightLong = Math.Max(1L, (long)bottom - yLong);

        if (widthLong > int.MaxValue ||
            heightLong > int.MaxValue ||
            xLong + widthLong > int.MaxValue ||
            yLong + heightLong > int.MaxValue)
        {
            return Fail("Transformed SearchRegion dimensions exceed 32-bit integer bounds.", out error);
        }

        var searchRegion = new RoiTransformRect((int)xLong, (int)yLong, (int)widthLong, (int)heightLong);
        result = new RoiTransformResult(
            baseRoi,
            normalizedPose,
            effectiveScale,
            topLeft,
            topRight,
            bottomRight,
            bottomLeft,
            searchRegion,
            angleConvention);
        return true;
    }

    public static bool TryClampToImageBounds(
        RoiTransformRect roi,
        int imageWidth,
        int imageHeight,
        out RoiTransformRect clampedRoi,
        out string error)
    {
        clampedRoi = default;
        error = string.Empty;

        if (imageWidth <= 0 || imageHeight <= 0)
        {
            return Fail("Image bounds Width and Height must be positive integers (> 0).", out error);
        }

        if (roi.Width <= 0 || roi.Height <= 0)
        {
            return Fail("SearchRegion Width and Height must be positive integers (> 0).", out error);
        }

        var left = Math.Max(0L, roi.X);
        var top = Math.Max(0L, roi.Y);
        var right = Math.Min((long)imageWidth, (long)roi.X + roi.Width);
        var bottom = Math.Min((long)imageHeight, (long)roi.Y + roi.Height);

        if (right <= left || bottom <= top)
        {
            return Fail("Transformed SearchRegion lies completely outside image bounds.", out error);
        }

        clampedRoi = new RoiTransformRect((int)left, (int)top, (int)(right - left), (int)(bottom - top));
        return true;
    }

    internal static bool TryParseStrictInt(object? raw, out int value)
    {
        value = 0;
        if (raw is null or bool)
        {
            return false;
        }

        switch (raw)
        {
            case int i:
                value = i;
                return true;
            case short s:
                value = s;
                return true;
            case sbyte sb:
                value = sb;
                return true;
            case byte b:
                value = b;
                return true;
            case ushort us:
                value = us;
                return true;
            case uint u when u <= int.MaxValue:
                value = (int)u;
                return true;
            case uint:
                return false;
            case long l when l >= int.MinValue && l <= int.MaxValue:
                value = (int)l;
                return true;
            case long:
                return false;
            case ulong ul when ul <= int.MaxValue:
                value = (int)ul;
                return true;
            case ulong:
                return false;
            case float f:
                return TryConvertExactIntegralDouble(f, out value);
            case double d:
                return TryConvertExactIntegralDouble(d, out value);
            case decimal m when m == decimal.Truncate(m) && m >= int.MinValue && m <= int.MaxValue:
                value = (int)m;
                return true;
            case decimal:
                return false;
            case JsonElement je:
                return je.ValueKind switch
                {
                    JsonValueKind.Number => je.TryGetInt32(out value) ||
                                            (je.TryGetDouble(out var jd) && TryConvertExactIntegralDouble(jd, out value)),
                    JsonValueKind.String => TryParseStrictIntString(je.GetString(), out value),
                    _ => false
                };
            case string str:
                return TryParseStrictIntString(str, out value);
            default:
                return false;
        }
    }

    internal static bool TryParseStrictDouble(object? raw, out double value)
    {
        value = double.NaN;
        if (raw is null or bool)
        {
            return false;
        }

        switch (raw)
        {
            case double d when double.IsFinite(d):
                value = d;
                return true;
            case float f when float.IsFinite(f):
                value = f;
                return true;
            case int i:
                value = i;
                return true;
            case long l:
                value = l;
                return true;
            case short s:
                value = s;
                return true;
            case sbyte sb:
                value = sb;
                return true;
            case byte b:
                value = b;
                return true;
            case ushort us:
                value = us;
                return true;
            case uint u:
                value = u;
                return true;
            case ulong ul:
                value = ul;
                return true;
            case decimal m:
                value = (double)m;
                return double.IsFinite(value);
            case JsonElement je:
                if (je.ValueKind == JsonValueKind.Number)
                {
                    return je.TryGetDouble(out value) && double.IsFinite(value);
                }

                if (je.ValueKind == JsonValueKind.String)
                {
                    return TryParseStrictDoubleString(je.GetString(), out value);
                }

                return false;
            case string str:
                return TryParseStrictDoubleString(str, out value);
            default:
                return false;
        }
    }

    private static bool TryParseStrictIntString(string? text, out int value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
        {
            return true;
        }

        if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var asDouble))
        {
            return TryConvertExactIntegralDouble(asDouble, out value);
        }

        return false;
    }

    private static bool TryParseStrictDoubleString(string? text, out double value)
    {
        value = double.NaN;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        return double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
               double.IsFinite(value);
    }

    private static bool TryConvertExactIntegralDouble(double d, out int value)
    {
        value = 0;
        if (!double.IsFinite(d) || d < int.MinValue || d > int.MaxValue || d != Math.Truncate(d))
        {
            return false;
        }

        value = (int)d;
        return true;
    }

    private static bool TryValidateBaseRoiDimensions(
        int x,
        int y,
        int width,
        int height,
        out RoiTransformRect rect,
        out string error)
    {
        rect = default;
        error = string.Empty;

        if (width <= 0 || height <= 0)
        {
            return Fail($"BaseRoi Width and Height must be greater than 0 (got {width}x{height}).", out error);
        }

        if ((long)x + width > int.MaxValue || (long)y + height > int.MaxValue)
        {
            return Fail("BaseRoi right/bottom edges exceed 32-bit integer bounds.", out error);
        }

        rect = new RoiTransformRect(x, y, width, height);
        return true;
    }

    private static bool TryResolveSingleMatchItem(
        object item,
        int matchIndex,
        out RoiTransformPose pose,
        out string error)
    {
        pose = default;
        if (matchIndex != 0)
        {
            return Fail($"Matches contains a single match result; MatchIndex {matchIndex} is out of range (expected 0).", out error);
        }

        return TryExtractPoseFromItem(item, depth: 0, out pose, out error);
    }

    private static bool TryResolveJsonArrayMatch(
        JsonElement array,
        int matchIndex,
        out RoiTransformPose pose,
        out string error)
    {
        pose = default;
        var count = array.GetArrayLength();
        if (count == 0)
        {
            return Fail("Matches does not contain a usable match result", out error);
        }

        if (matchIndex < 0 || matchIndex >= count)
        {
            return Fail($"Matches does not contain a usable match result at MatchIndex {matchIndex} (count={count}).", out error);
        }

        var selected = array[matchIndex];
        if (selected.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return Fail($"Matches[{matchIndex}] is null.", out error);
        }

        return TryExtractPoseFromItem(selected, depth: 0, out pose, out error);
    }

    private static bool TryResolvePoseFromSequence(
        IEnumerable sequence,
        int matchIndex,
        out RoiTransformPose pose,
        out string error)
    {
        pose = default;
        var index = 0;
        foreach (var item in sequence)
        {
            if (index == matchIndex)
            {
                if (item is null)
                {
                    return Fail($"Matches[{matchIndex}] is null.", out error);
                }

                return TryExtractPoseFromItem(item, depth: 0, out pose, out error);
            }

            index++;
        }

        return index == 0
            ? Fail("Matches does not contain a usable match result", out error)
            : Fail($"Matches does not contain a usable match result at MatchIndex {matchIndex} (count={index}).", out error);
    }

    private static bool TryExtractPoseFromItem(
        object item,
        int depth,
        out RoiTransformPose pose,
        out string error)
    {
        pose = default;
        error = string.Empty;

        switch (item)
        {
            case RoiTransformPose directPose:
                if (!double.IsFinite(directPose.CenterX) ||
                    !double.IsFinite(directPose.CenterY) ||
                    !double.IsFinite(directPose.AngleDeg) ||
                    !double.IsFinite(directPose.Scale))
                {
                    return Fail("Match pose contains non-finite values.", out error);
                }

                pose = directPose with
                {
                    AngleDeg = NormalizeAngleDegrees(directPose.AngleDeg),
                    Scale = directPose.Scale <= 0.0 ? 1.0 : directPose.Scale
                };
                return true;

            case Position position:
                if (!double.IsFinite(position.X) || !double.IsFinite(position.Y))
                {
                    return Fail("Match Position contains non-finite coordinates.", out error);
                }

                pose = new RoiTransformPose(position.X, position.Y, 0.0, 1.0);
                return true;

            case Point cvPoint:
                pose = new RoiTransformPose(cvPoint.X, cvPoint.Y, 0.0, 1.0);
                return true;

            case Point2f cvPoint2f:
                if (!float.IsFinite(cvPoint2f.X) || !float.IsFinite(cvPoint2f.Y))
                {
                    return Fail("Match Point2f contains non-finite coordinates.", out error);
                }

                pose = new RoiTransformPose(cvPoint2f.X, cvPoint2f.Y, 0.0, 1.0);
                return true;

            case Point2d cvPoint2d:
                if (!double.IsFinite(cvPoint2d.X) || !double.IsFinite(cvPoint2d.Y))
                {
                    return Fail("Match Point2d contains non-finite coordinates.", out error);
                }

                pose = new RoiTransformPose(cvPoint2d.X, cvPoint2d.Y, 0.0, 1.0);
                return true;

            case RotatedRect rotatedRect:
                if (!float.IsFinite(rotatedRect.Center.X) ||
                    !float.IsFinite(rotatedRect.Center.Y) ||
                    !float.IsFinite(rotatedRect.Angle))
                {
                    return Fail("Match RotatedRect contains non-finite Center or Angle.", out error);
                }

                pose = new RoiTransformPose(rotatedRect.Center.X, rotatedRect.Center.Y, NormalizeAngleDegrees(rotatedRect.Angle), 1.0);
                return true;

            case DetectionResult detection:
                if (!float.IsFinite(detection.X) ||
                    !float.IsFinite(detection.Y) ||
                    !float.IsFinite(detection.Width) ||
                    !float.IsFinite(detection.Height) ||
                    detection.Width <= 0f ||
                    detection.Height <= 0f)
                {
                    return Fail("DetectionResult contains non-finite coordinates or non-positive Width/Height.", out error);
                }

                pose = new RoiTransformPose(
                    detection.X + (detection.Width * 0.5),
                    detection.Y + (detection.Height * 0.5),
                    0.0,
                    1.0);
                return true;

            case Rect rect:
                if (rect.Width <= 0 || rect.Height <= 0)
                {
                    return Fail("Match rectangle Width and Height must be greater than 0.", out error);
                }

                pose = new RoiTransformPose(rect.X + (rect.Width * 0.5), rect.Y + (rect.Height * 0.5), 0.0, 1.0);
                return true;

            case Rect2f rect2f:
                if (!float.IsFinite(rect2f.X) || !float.IsFinite(rect2f.Y) ||
                    !float.IsFinite(rect2f.Width) || !float.IsFinite(rect2f.Height) ||
                    rect2f.Width <= 0f || rect2f.Height <= 0f)
                {
                    return Fail("Match Rect2f contains non-finite coordinates or non-positive Width/Height.", out error);
                }

                pose = new RoiTransformPose(rect2f.X + (rect2f.Width * 0.5), rect2f.Y + (rect2f.Height * 0.5), 0.0, 1.0);
                return true;

            case Rect2d rect2d:
                if (!double.IsFinite(rect2d.X) || !double.IsFinite(rect2d.Y) ||
                    !double.IsFinite(rect2d.Width) || !double.IsFinite(rect2d.Height) ||
                    rect2d.Width <= 0.0 || rect2d.Height <= 0.0)
                {
                    return Fail("Match Rect2d contains non-finite coordinates or non-positive Width/Height.", out error);
                }

                pose = new RoiTransformPose(rect2d.X + (rect2d.Width * 0.5), rect2d.Y + (rect2d.Height * 0.5), 0.0, 1.0);
                return true;

            case RegionOfInterest roiVo:
                if (!double.IsFinite(roiVo.X) || !double.IsFinite(roiVo.Y) ||
                    !double.IsFinite(roiVo.Width) || !double.IsFinite(roiVo.Height) ||
                    roiVo.Width <= 0.0 || roiVo.Height <= 0.0)
                {
                    return Fail("Match RegionOfInterest contains non-finite coordinates or non-positive Width/Height.", out error);
                }

                pose = new RoiTransformPose(roiVo.X + (roiVo.Width * 0.5), roiVo.Y + (roiVo.Height * 0.5), 0.0, 1.0);
                return true;

            case CircleData circle:
                if (!float.IsFinite(circle.CenterX) || !float.IsFinite(circle.CenterY) ||
                    !float.IsFinite(circle.Radius) || circle.Radius <= 0f)
                {
                    return Fail("Match CircleData contains non-finite Center or non-positive Radius.", out error);
                }

                pose = new RoiTransformPose(circle.CenterX, circle.CenterY, 0.0, 1.0);
                return true;
        }

        // GradientShapeMatcher 的 readonly struct ShapeMatchResult.Empty 具有 IsValid == false 且坐标为 (-1, -1)
        if (item.GetType().IsValueType &&
            item.GetType().Name.Equals("ShapeMatchResult", StringComparison.Ordinal) &&
            TryReadBooleanMember(item, "IsValid", out var isValidStruct) &&
            !isValidStruct)
        {
            return Fail("Matches contains an invalid/empty ShapeMatchResult.", out error);
        }

        if (!TryNormalizeObjectFields(item, out var fields))
        {
            return Fail("Matches does not contain a usable match result", out error);
        }

        var status = TryReadPoseFromFields(fields, depth, new HashSet<object>(ReferenceEqualityComparer.Instance) { item }, out pose, out error);
        if (status == PoseParseStatus.Success)
        {
            return true;
        }

        if (status == PoseParseStatus.MissingPoseFields)
        {
            error = "Match pose fields missing. Expected CenterX/CenterY, Center/Position, ReferenceX/ReferenceY, BoundingBox, Corners, or X/Y plus optional Angle/Scale.";
        }

        return false;
    }

    private static PoseParseStatus TryReadPoseFromFields(
        Dictionary<string, object?> fields,
        int depth,
        HashSet<object> visited,
        out RoiTransformPose pose,
        out string error)
    {
        pose = default;
        error = string.Empty;

        if (depth <= MaxNestedMatchResultDepth &&
            TryGetNonNullField(fields, "MatchResult", out var nestedRaw))
        {
            if (!nestedRaw.GetType().IsValueType && !visited.Add(nestedRaw))
            {
                error = "Cyclic MatchResult reference detected in Matches payload.";
                return PoseParseStatus.MalformedField;
            }

            if (!TryNormalizeObjectFields(nestedRaw, out var nestedFields))
            {
                error = "Nested MatchResult field is not a valid match object.";
                return PoseParseStatus.MalformedField;
            }

            var nestedStatus = TryReadPoseFromFields(nestedFields, depth + 1, visited, out pose, out error);
            if (nestedStatus is PoseParseStatus.Success or PoseParseStatus.MalformedField)
            {
                return nestedStatus;
            }
        }

        double centerX = 0.0;
        double centerY = 0.0;
        var hasCenter = false;

        // Tier 1: CenterX / CenterY
        var hasCenterX = TryGetNonNullField(fields, "CenterX", out var rawCenterX);
        var hasCenterY = TryGetNonNullField(fields, "CenterY", out var rawCenterY);
        if (hasCenterX || hasCenterY)
        {
            if (!hasCenterX || !hasCenterY ||
                !TryParseStrictDouble(rawCenterX, out centerX) ||
                !TryParseStrictDouble(rawCenterY, out centerY))
            {
                error = "Match pose CenterX/CenterY must both be present and finite numbers.";
                return PoseParseStatus.MalformedField;
            }

            hasCenter = true;
        }

        // Tier 2: Center
        if (!hasCenter && TryGetNonNullField(fields, "Center", out var rawCenter))
        {
            if (!TryParsePoint2D(rawCenter, out var centerPt))
            {
                error = "Match pose Center must be a valid 2D point with finite coordinates.";
                return PoseParseStatus.MalformedField;
            }

            centerX = centerPt.X;
            centerY = centerPt.Y;
            hasCenter = true;
        }

        // Tier 3: Position
        if (!hasCenter && TryGetNonNullField(fields, "Position", out var rawPosition))
        {
            if (!TryParsePoint2D(rawPosition, out var posPt))
            {
                error = "Match pose Position must be a valid 2D point with finite coordinates.";
                return PoseParseStatus.MalformedField;
            }

            centerX = posPt.X;
            centerY = posPt.Y;
            hasCenter = true;
        }

        // Tier 4: ReferenceX / ReferenceY
        if (!hasCenter)
        {
            var hasRefX = TryGetNonNullField(fields, "ReferenceX", out var rawRefX);
            var hasRefY = TryGetNonNullField(fields, "ReferenceY", out var rawRefY);
            if (hasRefX || hasRefY)
            {
                if (!hasRefX || !hasRefY ||
                    !TryParseStrictDouble(rawRefX, out centerX) ||
                    !TryParseStrictDouble(rawRefY, out centerY))
                {
                    error = "Match pose ReferenceX/ReferenceY must both be present and finite numbers.";
                    return PoseParseStatus.MalformedField;
                }

                hasCenter = true;
            }
        }

        // Tier 5: BoundingBox
        if (!hasCenter && TryGetNonNullField(fields, "BoundingBox", out var rawBbox))
        {
            if (!TryParseBoxCenter(rawBbox, out centerX, out centerY, out error))
            {
                return PoseParseStatus.MalformedField;
            }

            hasCenter = true;
        }

        // Tier 6: Corners（若非空则要求每个角点均为有限合法点，禁止静默跳过坏点导致质心漂移；若为空集合则允许继续回退 X/Y）
        if (!hasCenter && TryGetNonNullField(fields, "Corners", out var rawCorners))
        {
            var cornersStatus = TryParseCornersCenter(rawCorners, out centerX, out centerY, out error);
            if (cornersStatus == PoseParseStatus.MalformedField)
            {
                return PoseParseStatus.MalformedField;
            }

            if (cornersStatus == PoseParseStatus.Success)
            {
                hasCenter = true;
            }
        }

        // Tier 7: X / Y (+ optional Width / Height)
        if (!hasCenter)
        {
            var hasX = TryGetNonNullField(fields, "X", out var rawX);
            var hasY = TryGetNonNullField(fields, "Y", out var rawY);
            if (!hasX && !hasY)
            {
                return PoseParseStatus.MissingPoseFields;
            }

            if (!hasX || !hasY ||
                !TryParseStrictDouble(rawX, out var x) ||
                !TryParseStrictDouble(rawY, out var y))
            {
                error = "Match pose X/Y must both be present and finite numbers.";
                return PoseParseStatus.MalformedField;
            }

            var hasW = TryGetNonNullField(fields, "Width", out var rawW);
            var hasH = TryGetNonNullField(fields, "Height", out var rawH);
            if (hasW || hasH)
            {
                if (!hasW || !hasH ||
                    !TryParseStrictDouble(rawW, out var w) ||
                    !TryParseStrictDouble(rawH, out var h) ||
                    w <= 0.0 || h <= 0.0)
                {
                    error = "Match pose Width/Height must both be positive finite numbers.";
                    return PoseParseStatus.MalformedField;
                }

                centerX = x + (w * 0.5);
                centerY = y + (h * 0.5);
            }
            else
            {
                centerX = x;
                centerY = y;
            }
        }

        if (!double.IsFinite(centerX) || !double.IsFinite(centerY))
        {
            error = "Match pose center overflowed floating-point bounds.";
            return PoseParseStatus.MalformedField;
        }

        var angleDeg = 0.0;
        foreach (var angleKey in AngleKeys)
        {
            if (TryGetNonNullField(fields, angleKey, out var rawAngle))
            {
                if (!TryParseStrictDouble(rawAngle, out angleDeg))
                {
                    error = $"Match pose {angleKey} must be a finite number.";
                    return PoseParseStatus.MalformedField;
                }

                break;
            }
        }

        var scale = 1.0;
        foreach (var scaleKey in ScaleKeys)
        {
            if (TryGetNonNullField(fields, scaleKey, out var rawScale))
            {
                if (!TryParseStrictDouble(rawScale, out scale))
                {
                    error = $"Match pose {scaleKey} must be a finite number.";
                    return PoseParseStatus.MalformedField;
                }

                break;
            }
        }

        if (scale <= 0.0)
        {
            scale = 1.0;
        }

        pose = new RoiTransformPose(centerX, centerY, NormalizeAngleDegrees(angleDeg), scale);
        return PoseParseStatus.Success;
    }

    private static bool TryParsePoint2D(object? raw, out RoiTransformPoint2D point)
    {
        point = default;
        if (raw is null)
        {
            return false;
        }

        switch (raw)
        {
            case RoiTransformPoint2D p when double.IsFinite(p.X) && double.IsFinite(p.Y):
                point = p;
                return true;
            case Position pos when double.IsFinite(pos.X) && double.IsFinite(pos.Y):
                point = new RoiTransformPoint2D(pos.X, pos.Y);
                return true;
            case Position:
                return false;
            case Point cvPt:
                point = new RoiTransformPoint2D(cvPt.X, cvPt.Y);
                return true;
            case Point2f cvPt2f when float.IsFinite(cvPt2f.X) && float.IsFinite(cvPt2f.Y):
                point = new RoiTransformPoint2D(cvPt2f.X, cvPt2f.Y);
                return true;
            case Point2f:
                return false;
            case Point2d cvPt2d when double.IsFinite(cvPt2d.X) && double.IsFinite(cvPt2d.Y):
                point = new RoiTransformPoint2D(cvPt2d.X, cvPt2d.Y);
                return true;
            case Point2d:
                return false;
            case (double tx, double ty) when double.IsFinite(tx) && double.IsFinite(ty):
                point = new RoiTransformPoint2D(tx, ty);
                return true;
            case (float fx, float fy) when float.IsFinite(fx) && float.IsFinite(fy):
                point = new RoiTransformPoint2D(fx, fy);
                return true;
            case (int ix, int iy):
                point = new RoiTransformPoint2D(ix, iy);
                return true;
            case JsonElement { ValueKind: JsonValueKind.Array } jeArr when jeArr.GetArrayLength() == 2:
                if (TryParseStrictDouble(jeArr[0], out var jax) && TryParseStrictDouble(jeArr[1], out var jay))
                {
                    point = new RoiTransformPoint2D(jax, jay);
                    return true;
                }

                return false;
        }

        if (TryNormalizeObjectFields(raw, out var pointFields))
        {
            if (TryGetNonNullField(pointFields, "X", out var rx) &&
                TryGetNonNullField(pointFields, "Y", out var ry) &&
                TryParseStrictDouble(rx, out var px) &&
                TryParseStrictDouble(ry, out var py))
            {
                point = new RoiTransformPoint2D(px, py);
                return true;
            }

            return false;
        }

        if (raw is IEnumerable seq and not string)
        {
            var items = seq.Cast<object?>().Take(3).ToArray();
            if (items.Length == 2 &&
                TryParseStrictDouble(items[0], out var sx) &&
                TryParseStrictDouble(items[1], out var sy))
            {
                point = new RoiTransformPoint2D(sx, sy);
                return true;
            }
        }

        return false;
    }

    private static bool TryParseBoxCenter(
        object rawBbox,
        out double centerX,
        out double centerY,
        out string error)
    {
        centerX = 0.0;
        centerY = 0.0;
        error = string.Empty;

        double x;
        double y;
        double width;
        double height;

        switch (rawBbox)
        {
            case Rect r:
                x = r.X;
                y = r.Y;
                width = r.Width;
                height = r.Height;
                break;
            case Rect2f r2f:
                x = r2f.X;
                y = r2f.Y;
                width = r2f.Width;
                height = r2f.Height;
                break;
            case Rect2d r2d:
                x = r2d.X;
                y = r2d.Y;
                width = r2d.Width;
                height = r2d.Height;
                break;
            case RegionOfInterest roi:
                x = roi.X;
                y = roi.Y;
                width = roi.Width;
                height = roi.Height;
                break;
            default:
                if (!TryNormalizeObjectFields(rawBbox, out var bboxFields) ||
                    !TryGetNonNullField(bboxFields, "X", out var rx) || !TryParseStrictDouble(rx, out x) ||
                    !TryGetNonNullField(bboxFields, "Y", out var ry) || !TryParseStrictDouble(ry, out y) ||
                    !TryGetNonNullField(bboxFields, "Width", out var rw) || !TryParseStrictDouble(rw, out width) ||
                    !TryGetNonNullField(bboxFields, "Height", out var rh) || !TryParseStrictDouble(rh, out height))
                {
                    return Fail("Match pose BoundingBox requires finite numeric X, Y, Width, and Height.", out error);
                }

                break;
        }

        if (!double.IsFinite(x) || !double.IsFinite(y) ||
            !double.IsFinite(width) || !double.IsFinite(height) ||
            width <= 0.0 || height <= 0.0)
        {
            return Fail("Match pose BoundingBox must have finite coordinates and positive Width/Height.", out error);
        }

        centerX = x + (width * 0.5);
        centerY = y + (height * 0.5);
        return double.IsFinite(centerX) && double.IsFinite(centerY) ||
               Fail("Match pose BoundingBox center overflowed floating-point bounds.", out error);
    }

    private static PoseParseStatus TryParseCornersCenter(
        object rawCorners,
        out double centerX,
        out double centerY,
        out string error)
    {
        centerX = 0.0;
        centerY = 0.0;
        error = string.Empty;

        if (rawCorners is string)
        {
            error = "Match pose Corners must be a point sequence, not a string.";
            return PoseParseStatus.MalformedField;
        }

        var sumX = 0.0;
        var sumY = 0.0;
        var count = 0;

        if (rawCorners is JsonElement je)
        {
            if (je.ValueKind != JsonValueKind.Array)
            {
                error = "Match pose Corners JsonElement must be an array of 2D points.";
                return PoseParseStatus.MalformedField;
            }

            foreach (var elem in je.EnumerateArray())
            {
                if (!TryParsePoint2D(elem, out var pt))
                {
                    error = $"Match pose Corners[{count}] is invalid or contains non-finite coordinates.";
                    return PoseParseStatus.MalformedField;
                }

                sumX += pt.X;
                sumY += pt.Y;
                count++;
            }
        }
        else if (rawCorners is IEnumerable enumerable and not IDictionary)
        {
            foreach (var elem in enumerable)
            {
                if (!TryParsePoint2D(elem, out var pt))
                {
                    error = $"Match pose Corners[{count}] is invalid or contains non-finite coordinates.";
                    return PoseParseStatus.MalformedField;
                }

                sumX += pt.X;
                sumY += pt.Y;
                count++;
            }
        }
        else
        {
            error = "Match pose Corners must be a sequence of 2D points.";
            return PoseParseStatus.MalformedField;
        }

        if (count == 0)
        {
            return PoseParseStatus.MissingPoseFields;
        }

        centerX = sumX / count;
        centerY = sumY / count;
        if (!double.IsFinite(centerX) || !double.IsFinite(centerY))
        {
            error = "Match pose Corners centroid overflowed floating-point bounds.";
            return PoseParseStatus.MalformedField;
        }

        return PoseParseStatus.Success;
    }

    public static double NormalizeAngleDegrees(double angleDeg)
    {
        if (!double.IsFinite(angleDeg))
        {
            return double.NaN;
        }

        var normalized = angleDeg % 360.0;
        if (normalized >= 180.0)
        {
            normalized -= 360.0;
        }
        else if (normalized < -180.0)
        {
            normalized += 360.0;
        }

        // 后置 IEEE-754 严格边界复核：统一归一化至半开区间 [-180.0, 180.0)，+180.0 -> -180.0，-0.0 -> +0.0
        if (normalized >= 180.0 || normalized < -180.0)
        {
            normalized = -180.0;
        }
        else if (normalized == 0.0)
        {
            normalized = 0.0;
        }

        return normalized;
    }

    private static void ComputeExactDegreeCosSin(double angleDeg, out double cos, out double sin)
    {
        var norm = NormalizeAngleDegrees(angleDeg);

        if (norm == 0.0)
        {
            cos = 1.0;
            sin = 0.0;
            return;
        }

        if (norm == 90.0)
        {
            cos = 0.0;
            sin = 1.0;
            return;
        }

        if (norm == -90.0)
        {
            cos = 0.0;
            sin = -1.0;
            return;
        }

        if (norm == -180.0)
        {
            cos = -1.0;
            sin = 0.0;
            return;
        }

        var (rawSin, rawCos) = double.SinCosPi(norm / 180.0);
        cos = rawCos == 0.0 ? 0.0 : rawCos;
        sin = rawSin == 0.0 ? 0.0 : rawSin;
    }

    private static RoiTransformPoint2D TransformLocalCorner(
        double centerX,
        double centerY,
        double localX,
        double localY,
        double cos,
        double sin,
        double scale,
        RoiTransformAngleConvention angleConvention)
    {
        // ImageClockwise（图像系 Y 向下顺时针为正，与 PointAlignment / PointCorrection / PositionCorrection 一致）：
        //   x' = cx + scale * (dx * cos - dy * sin)
        //   y' = cy + scale * (dx * sin + dy * cos)
        // OpenCvCounterClockwise（与 OpenCV Cv2.GetRotationMatrix2D 逆时针正角约定一致）：
        //   x' = cx + scale * (dx * cos + dy * sin)
        //   y' = cy + scale * (-dx * sin + dy * cos)
        var effectiveSin = angleConvention == RoiTransformAngleConvention.ImageClockwise ? sin : -sin;
        var tx = centerX + (scale * ((localX * cos) - (localY * effectiveSin)));
        var ty = centerY + (scale * ((localX * effectiveSin) + (localY * cos)));
        return new RoiTransformPoint2D(tx, ty);
    }

    private static double SnapNearInteger(double value)
    {
        var rounded = Math.Round(value);
        return Math.Abs(value - rounded) <= IntegerSnapEpsilon ? rounded : value;
    }

    private static bool TryGetInputEntry(
        IReadOnlyDictionary<string, object> inputs,
        string key,
        out object? value)
    {
        if (inputs.TryGetValue(key, out value))
        {
            return true;
        }

        foreach (var kvp in inputs)
        {
            if (kvp.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                value = kvp.Value;
                return true;
            }
        }

        value = null;
        return false;
    }

    private static bool TryGetNonNullField(
        Dictionary<string, object?> fields,
        string key,
        out object value)
    {
        if (fields.TryGetValue(key, out var raw) &&
            raw is not null and not JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            value = raw;
            return true;
        }

        value = null!;
        return false;
    }

    private static bool IsDictionaryLike(object obj)
    {
        if (obj is IDictionary or IDictionary<string, object> or IReadOnlyDictionary<string, object>)
        {
            return true;
        }

        foreach (var iface in obj.GetType().GetInterfaces())
        {
            if (iface.IsGenericType)
            {
                var genericDef = iface.GetGenericTypeDefinition();
                if ((genericDef == typeof(IDictionary<,>) || genericDef == typeof(IReadOnlyDictionary<,>)) &&
                    iface.GetGenericArguments()[0] == typeof(string))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsSingleMatchObject(object obj)
    {
        if (obj is string or JsonElement or IEnumerable)
        {
            return false;
        }

        var type = obj.GetType();
        return !type.IsPrimitive && !type.IsEnum && obj is not decimal;
    }

    private static bool TryNormalizeObjectFields(object? raw, out Dictionary<string, object?> normalized)
    {
        normalized = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (raw is null or string)
        {
            return false;
        }

        if (raw is JsonElement je)
        {
            if (je.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            foreach (var prop in je.EnumerateObject())
            {
                normalized[prop.Name] = prop.Value;
            }

            return true;
        }

        if (raw is IDictionary<string, object> typedDict)
        {
            foreach (var kvp in typedDict)
            {
                if (kvp.Key is not null)
                {
                    normalized[kvp.Key] = kvp.Value;
                }
            }

            return true;
        }

        if (raw is IReadOnlyDictionary<string, object> roDict)
        {
            foreach (var kvp in roDict)
            {
                if (kvp.Key is not null)
                {
                    normalized[kvp.Key] = kvp.Value;
                }
            }

            return true;
        }

        if (raw is IDictionary legacyDict)
        {
            foreach (DictionaryEntry entry in legacyDict)
            {
                if (entry.Key?.ToString() is { Length: > 0 } key)
                {
                    normalized[key] = entry.Value;
                }
            }

            return true;
        }

        // 支持自定义泛型只读字典（如 IReadOnlyDictionary<string, double/int/object?>）
        foreach (var iface in raw.GetType().GetInterfaces())
        {
            if (iface.IsGenericType &&
                (iface.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>) ||
                 iface.GetGenericTypeDefinition() == typeof(IDictionary<,>)) &&
                iface.GetGenericArguments()[0] == typeof(string) &&
                raw is IEnumerable kvpEnumerable)
            {
                foreach (var kvpObj in kvpEnumerable)
                {
                    if (kvpObj is null)
                    {
                        continue;
                    }

                    var kvpType = kvpObj.GetType();
                    var keyProp = kvpType.GetProperty("Key");
                    var valProp = kvpType.GetProperty("Value");
                    if (keyProp?.GetValue(kvpObj) is string keyStr)
                    {
                        normalized[keyStr] = valProp?.GetValue(kvpObj);
                    }
                }

                return true;
            }
        }

        if (raw is IEnumerable)
        {
            return false;
        }

        var objType = raw.GetType();
        if (objType.IsPrimitive || objType.IsEnum || raw is decimal)
        {
            return false;
        }

        var foundMember = false;
        foreach (var prop in objType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!prop.CanRead || prop.GetIndexParameters().Length > 0)
            {
                continue;
            }

            normalized[prop.Name] = prop.GetValue(raw);
            foundMember = true;
        }

        foreach (var field in objType.GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            normalized[field.Name] = field.GetValue(raw);
            foundMember = true;
        }

        return foundMember;
    }

    private static bool TryReadBooleanMember(object instance, string memberName, out bool value)
    {
        value = false;
        var type = instance.GetType();
        var prop = type.GetProperty(memberName, BindingFlags.Public | BindingFlags.Instance);
        if (prop is { CanRead: true } && prop.PropertyType == typeof(bool) && prop.GetValue(instance) is bool b1)
        {
            value = b1;
            return true;
        }

        var field = type.GetField(memberName, BindingFlags.Public | BindingFlags.Instance);
        if (field is not null && field.FieldType == typeof(bool) && field.GetValue(instance) is bool b2)
        {
            value = b2;
            return true;
        }

        return false;
    }

    private static bool TryParseJsonRoot(string text, out JsonElement root)
    {
        root = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (trimmed[0] is not ('{' or '['))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            root = doc.RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }
}
