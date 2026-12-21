// ShapeMatchingCore.cs
// 旋转尺度模板匹配算子纯托管核心逻辑与双端口图像契约声明（零 OpenCV 原生依赖）

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum ShapeMatchingMode
{
    GrayTemplate = 0,
    SparseGradient = 1
}

internal enum ShapeMatchingOriginMode
{
    Center = 0,
    TopLeft = 1,
    Custom = 2
}

internal readonly record struct ShapeMatchingPoint2D(double X, double Y);

internal readonly record struct ShapeMatchingTransformGeometry(
    ShapeMatchingPoint2D CenterOffset,
    ShapeMatchingPoint2D ReferenceOffset);

internal readonly record struct ShapeMatchingPose(double Angle, double Scale);

internal readonly record struct ShapeMatchingBox(
    int X,
    int Y,
    int Width,
    int Height,
    double Angle,
    double Scale,
    double Score);

internal sealed record ShapeMatchingParameters(
    string TemplatePath,
    ShapeMatchingMode MatchMode,
    double MinScore,
    int MaxMatches,
    double AngleStart,
    double AngleExtent,
    double AngleStep,
    double ScaleMin,
    double ScaleMax,
    double ScaleStep,
    int NumLevels,
    ShapeMatchingOriginMode OriginMode,
    double OriginX,
    double OriginY,
    bool IgnorePolarity,
    int MaxModelPoints)
{
    public bool IsSparseGradient => MatchMode == ShapeMatchingMode.SparseGradient;
    public string CanonicalMatchMode => IsSparseGradient ? "SparseGradient" : "GrayTemplate";
    public string CanonicalOriginMode => OriginMode switch
    {
        ShapeMatchingOriginMode.TopLeft => "TopLeft",
        ShapeMatchingOriginMode.Custom => "Custom",
        _ => "Center"
    };
}

internal static class ShapeMatchingCore
{
    public const string DefaultMatchMode = "GrayTemplate";
    public const string DefaultOriginMode = "Center";
    public const double DefaultMinScore = 0.7;
    public const double MinScoreLowerBound = 0.1;
    public const double MinScoreUpperBound = 1.0;
    public const int DefaultMaxMatches = 1;
    public const int MaxMatchesLowerBound = 1;
    public const int MaxMatchesUpperBound = 50;
    public const double DefaultAngleStart = -30.0;
    public const double AngleStartLowerBound = -180.0;
    public const double AngleStartUpperBound = 180.0;
    public const double DefaultAngleExtent = 60.0;
    public const double AngleExtentLowerBound = 0.0;
    public const double AngleExtentUpperBound = 360.0;
    public const double DefaultAngleStep = 1.0;
    public const double AngleStepLowerBound = 0.1;
    public const double AngleStepUpperBound = 10.0;
    public const double DefaultScaleMin = 1.0;
    public const double DefaultScaleMax = 1.0;
    public const double ScaleLowerBound = 0.2;
    public const double ScaleUpperBound = 3.0;
    public const double DefaultScaleStep = 0.1;
    public const double ScaleStepLowerBound = 0.01;
    public const double ScaleStepUpperBound = 1.0;
    public const int DefaultNumLevels = 3;
    public const int NumLevelsLowerBound = 1;
    public const int NumLevelsUpperBound = 6;
    public const int DefaultMaxModelPoints = 260;
    public const int MaxModelPointsLowerBound = 40;
    public const int MaxModelPointsUpperBound = 2000;
    public const int MinCoarseModelPoints = 12;
    public const int MaxSafeDrawingSpan = 8192;
    public const int MaxCanvasDimension = 32768;

    internal static readonly string[] AdmittedDepths = ["CV_8U", "CV_16U", "CV_32F"];
    internal static readonly string[] RejectedDepths = ["CV_8S", "CV_16S", "CV_32S", "CV_64F"];
    internal static readonly int[] AdmittedChannels = [1, 3, 4];
    internal static readonly int[] RejectedChannels = [2];
    internal static readonly string[] DefaultInputPorts = ["Image", "Template"];

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryResolveParameters(
        Operator @operator,
        out ShapeMatchingParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = null!;
        error = string.Empty;

        if (!TryReadOptionalStringParam(@operator, "TemplatePath", string.Empty, out var templatePath))
            return Fail("TemplatePath must be a string value.", out error);

        if (!TryReadMatchMode(@operator, out var matchMode))
            return Fail("MatchMode must be GrayTemplate or SparseGradient.", out error);

        if (!TryReadStrictDoubleParam(@operator, "MinScore", DefaultMinScore, out var minScore) ||
            minScore < MinScoreLowerBound || minScore > MinScoreUpperBound)
            return Fail($"MinScore must be a finite number between {MinScoreLowerBound} and {MinScoreUpperBound}.", out error);

        if (!TryReadStrictIntParam(@operator, "MaxMatches", DefaultMaxMatches, out var maxMatches) ||
            maxMatches < MaxMatchesLowerBound || maxMatches > MaxMatchesUpperBound)
            return Fail($"MaxMatches must be an integer between {MaxMatchesLowerBound} and {MaxMatchesUpperBound}.", out error);

        if (!TryReadStrictDoubleParam(@operator, "AngleStart", DefaultAngleStart, out var angleStart) ||
            angleStart < AngleStartLowerBound || angleStart > AngleStartUpperBound)
            return Fail($"AngleStart must be a finite number between {AngleStartLowerBound} and {AngleStartUpperBound}.", out error);

        if (!TryReadStrictDoubleParam(@operator, "AngleExtent", DefaultAngleExtent, out var angleExtent) ||
            angleExtent < AngleExtentLowerBound || angleExtent > AngleExtentUpperBound)
            return Fail($"AngleExtent must be a finite number between {AngleExtentLowerBound} and {AngleExtentUpperBound}.", out error);

        if (!TryReadStrictDoubleParam(@operator, "AngleStep", DefaultAngleStep, out var angleStep) ||
            angleStep < AngleStepLowerBound || angleStep > AngleStepUpperBound)
            return Fail($"AngleStep must be a finite number between {AngleStepLowerBound} and {AngleStepUpperBound}.", out error);

        if (!TryReadStrictDoubleParam(@operator, "ScaleMin", DefaultScaleMin, out var scaleMin) ||
            scaleMin < ScaleLowerBound || scaleMin > ScaleUpperBound)
            return Fail($"ScaleMin must be a finite number between {ScaleLowerBound} and {ScaleUpperBound}.", out error);

        if (!TryReadStrictDoubleParam(@operator, "ScaleMax", DefaultScaleMax, out var scaleMax) ||
            scaleMax < ScaleLowerBound || scaleMax > ScaleUpperBound)
            return Fail($"ScaleMax must be a finite number between {ScaleLowerBound} and {ScaleUpperBound}.", out error);

        if (scaleMin > scaleMax)
            return Fail("ScaleMin must be less than or equal to ScaleMax.", out error);

        if (!TryReadStrictDoubleParam(@operator, "ScaleStep", DefaultScaleStep, out var scaleStep) ||
            scaleStep < ScaleStepLowerBound || scaleStep > ScaleStepUpperBound)
            return Fail($"ScaleStep must be a finite number between {ScaleStepLowerBound} and {ScaleStepUpperBound}.", out error);

        if (!TryReadStrictIntParam(@operator, "NumLevels", DefaultNumLevels, out var numLevels) ||
            numLevels < NumLevelsLowerBound || numLevels > NumLevelsUpperBound)
            return Fail($"NumLevels must be an integer between {NumLevelsLowerBound} and {NumLevelsUpperBound}.", out error);

        if (!TryReadOriginMode(@operator, out var originMode))
            return Fail("OriginMode must be Center, TopLeft, or Custom.", out error);

        // OriginMode != Custom 时物理隔离 OriginX / OriginY，忽略任何残留脏值。
        double originX = 0.0;
        double originY = 0.0;
        if (originMode == ShapeMatchingOriginMode.Custom)
        {
            if (!TryReadStrictDoubleParam(@operator, "OriginX", 0.0, out originX))
                return Fail("OriginX must be a finite number when OriginMode is Custom.", out error);
            if (!TryReadStrictDoubleParam(@operator, "OriginY", 0.0, out originY))
                return Fail("OriginY must be a finite number when OriginMode is Custom.", out error);
        }

        // MatchMode != SparseGradient 时物理隔离 IgnorePolarity / MaxModelPoints，忽略任何残留脏值。
        var ignorePolarity = false;
        var maxModelPoints = DefaultMaxModelPoints;
        if (matchMode == ShapeMatchingMode.SparseGradient)
        {
            if (!TryReadStrictBoolParam(@operator, "IgnorePolarity", false, out ignorePolarity))
                return Fail("IgnorePolarity must be a boolean value when MatchMode is SparseGradient.", out error);

            if (!TryReadStrictIntParam(@operator, "MaxModelPoints", DefaultMaxModelPoints, out maxModelPoints) ||
                maxModelPoints < MaxModelPointsLowerBound || maxModelPoints > MaxModelPointsUpperBound)
                return Fail($"MaxModelPoints must be an integer between {MaxModelPointsLowerBound} and {MaxModelPointsUpperBound} when MatchMode is SparseGradient.", out error);
        }

        parameters = new ShapeMatchingParameters(
            templatePath,
            matchMode,
            minScore,
            maxMatches,
            angleStart,
            angleExtent,
            angleStep,
            scaleMin,
            scaleMax,
            scaleStep,
            numLevels,
            originMode,
            originX,
            originY,
            ignorePolarity,
            maxModelPoints);
        return true;
    }

    public static bool TryNormalizeInputPorts(
        Dictionary<string, object>? inputs,
        out Dictionary<string, object>? normalized,
        out string error)
    {
        error = string.Empty;
        if (inputs is null)
        {
            normalized = null;
            return true;
        }

        var remapped = new Dictionary<string, object>(inputs.Count, StringComparer.Ordinal);
        foreach (var (key, value) in inputs)
        {
            if (string.Equals(key, "Image", StringComparison.OrdinalIgnoreCase))
            {
                if (remapped.ContainsKey("Image"))
                    return Fail("Duplicate input port 'Image' (case-insensitive conflict).", out error, out normalized);
                remapped["Image"] = value;
            }
            else if (string.Equals(key, "Template", StringComparison.OrdinalIgnoreCase))
            {
                if (remapped.ContainsKey("Template"))
                    return Fail("Duplicate input port 'Template' (case-insensitive conflict).", out error, out normalized);
                remapped["Template"] = value;
            }
            else
            {
                return Fail($"Unsupported input port '{key}'. Allowed input ports: Image, Template.", out error, out normalized);
            }
        }

        if (inputs.Count != remapped.Count || !inputs.Keys.All(static k => k is "Image" or "Template"))
        {
            inputs.Clear();
            foreach (var (k, v) in remapped)
            {
                inputs[k] = v;
            }
        }

        normalized = inputs;
        return true;
    }

    public static bool TryResolveTemplateSource(
        bool hasTemplatePort,
        string? templatePath,
        out bool useTemplatePort,
        out string error)
    {
        if (hasTemplatePort)
        {
            useTemplatePort = true;
            error = string.Empty;
            return true;
        }

        useTemplatePort = false;
        if (string.IsNullOrWhiteSpace(templatePath))
            return Fail("Template image is required (Template input or TemplatePath).", out error);

        error = string.Empty;
        return true;
    }

    public static ShapeMatchingPoint2D ComputeExactRotationCenter(int width, int height)
    {
        if (width <= 0 || height <= 0)
            return new ShapeMatchingPoint2D(0.0, 0.0);

        return new ShapeMatchingPoint2D(width * 0.5, height * 0.5);
    }

    public static ShapeMatchingPoint2D ResolveReferenceOrigin(
        ShapeMatchingOriginMode mode,
        int templateWidth,
        int templateHeight,
        double customOriginX,
        double customOriginY)
    {
        return mode switch
        {
            ShapeMatchingOriginMode.TopLeft => new ShapeMatchingPoint2D(0.0, 0.0),
            ShapeMatchingOriginMode.Custom => new ShapeMatchingPoint2D(customOriginX, customOriginY),
            _ => new ShapeMatchingPoint2D(templateWidth * 0.5, templateHeight * 0.5)
        };
    }

    public static ShapeMatchingTransformGeometry ComputeTransformGeometry(
        int sourceWidth,
        int sourceHeight,
        double angleDeg,
        double scale,
        ShapeMatchingPoint2D origin)
    {
        var center = ComputeExactRotationCenter(sourceWidth, sourceHeight);
        var rad = angleDeg * (Math.PI / 180.0);
        var cosRaw = Math.Cos(rad);
        var sinRaw = Math.Sin(rad);
        var absCos = Math.Abs(cosRaw);
        var absSin = Math.Abs(sinRaw);

        var boundWidth = Math.Max(1, (int)Math.Ceiling((sourceHeight * absSin) + (sourceWidth * absCos)));
        var boundHeight = Math.Max(1, (int)Math.Ceiling((sourceHeight * absCos) + (sourceWidth * absSin)));

        // Match OpenCV getRotationMatrix2D(center, angle, 1.0) shifted to expanded bounding box center.
        var alpha = cosRaw;
        var beta = sinRaw;
        var tx = ((1.0 - alpha) * center.X) - (beta * center.Y) + (boundWidth * 0.5) - center.X;
        var ty = (beta * center.X) + ((1.0 - alpha) * center.Y) + (boundHeight * 0.5) - center.Y;

        var scaledCenter = ApplyAffine(alpha * scale, beta * scale, tx * scale, -beta * scale, alpha * scale, ty * scale, center);
        var scaledOrigin = ApplyAffine(alpha * scale, beta * scale, tx * scale, -beta * scale, alpha * scale, ty * scale, origin);
        return new ShapeMatchingTransformGeometry(scaledCenter, scaledOrigin);
    }

    public static int ResolveEffectiveTopLevel(IReadOnlyList<int> modelPointCountsByLevel, int minCoarseModelPoints = MinCoarseModelPoints)
    {
        if (modelPointCountsByLevel == null || modelPointCountsByLevel.Count == 0)
            return 0;

        var threshold = Math.Max(1, minCoarseModelPoints);
        var topLv = modelPointCountsByLevel.Count - 1;
        while (topLv > 0 && modelPointCountsByLevel[topLv] < threshold)
        {
            topLv--;
        }

        return topLv;
    }

    public static double ComputeLevelAngleStep(double baseStep, int level) =>
        Math.Clamp(baseStep * Math.Pow(2, Math.Max(0, level)), baseStep, 90.0);

    public static double ComputeLevelScaleStep(double baseStep, int level) =>
        Math.Clamp(baseStep * Math.Pow(2, Math.Max(0, level)), baseStep, 1.0);

    public static List<double> BuildAngleRange(double start, double end, double step)
    {
        var safeStep = Math.Max(AngleStepLowerBound, step);
        if (end < start)
            (start, end) = (end, start);

        var angles = new List<double>();
        for (var angle = start; angle <= end + 1e-9; angle += safeStep)
        {
            angles.Add(Math.Round(angle, 4));
        }

        if (angles.Count == 0)
            angles.Add(Math.Round(start, 4));

        return angles;
    }

    public static List<double> BuildScaleRange(double minScale, double maxScale, double step)
    {
        var safeStep = Math.Max(ScaleStepLowerBound, step);
        if (maxScale < minScale)
            (minScale, maxScale) = (maxScale, minScale);

        var scales = new List<double>();
        for (var scale = minScale; scale <= maxScale + 1e-9; scale += safeStep)
        {
            scales.Add(Math.Round(scale, 4));
        }

        if (scales.Count == 0)
            scales.Add(Math.Round(minScale, 4));

        return scales;
    }

    public static List<double> BuildRefinedAngles(
        IReadOnlyCollection<(double Angle, double Score)> candidates,
        double start,
        double end,
        double step)
    {
        var safeStep = Math.Max(AngleStepLowerBound, step);
        if (end < start)
            (start, end) = (end, start);

        if (candidates == null || candidates.Count == 0)
            return BuildAngleRange(start, end, safeStep);

        var selected = candidates
            .OrderByDescending(m => m.Score)
            .ThenBy(m => m.Angle)
            .Take(8)
            .ToList();

        var values = new SortedSet<double>();
        foreach (var match in selected)
        {
            var clampedSelf = Math.Clamp(match.Angle, start, end);
            values.Add(Math.Round(clampedSelf, 4));

            var localStart = Math.Max(start, match.Angle - (2.0 * safeStep));
            var localEnd = Math.Min(end, match.Angle + (2.0 * safeStep));
            for (var angle = localStart; angle <= localEnd + 1e-9; angle += safeStep)
            {
                values.Add(Math.Round(angle, 4));
            }
        }

        return values.ToList();
    }

    public static List<double> BuildRefinedScales(
        IReadOnlyCollection<(double Scale, double Score)> candidates,
        double minScale,
        double maxScale,
        double step)
    {
        var safeStep = Math.Max(ScaleStepLowerBound, step);
        if (maxScale < minScale)
            (minScale, maxScale) = (maxScale, minScale);

        if (candidates == null || candidates.Count == 0)
            return BuildScaleRange(minScale, maxScale, safeStep);

        var selected = candidates
            .OrderByDescending(m => m.Score)
            .ThenBy(m => m.Scale)
            .Take(8)
            .ToList();

        var values = new SortedSet<double>();
        foreach (var match in selected)
        {
            var clampedSelf = Math.Clamp(match.Scale, minScale, maxScale);
            values.Add(Math.Round(clampedSelf, 4));

            var localStart = Math.Max(minScale, match.Scale - (2.0 * safeStep));
            var localEnd = Math.Min(maxScale, match.Scale + (2.0 * safeStep));
            for (var scale = localStart; scale <= localEnd + 1e-9; scale += safeStep)
            {
                values.Add(Math.Round(scale, 4));
            }
        }

        return values.ToList();
    }

    public static float CalculateIoU(ShapeMatchingBox a, ShapeMatchingBox b)
    {
        var left = Math.Max((long)a.X, b.X);
        var top = Math.Max((long)a.Y, b.Y);
        var right = Math.Min((long)a.X + a.Width, (long)b.X + b.Width);
        var bottom = Math.Min((long)a.Y + a.Height, (long)b.Y + b.Height);
        if (right <= left || bottom <= top)
            return 0f;

        var interArea = (double)(right - left) * (bottom - top);
        var areaA = (double)Math.Max(0, a.Width) * Math.Max(0, a.Height);
        var areaB = (double)Math.Max(0, b.Width) * Math.Max(0, b.Height);
        var unionArea = areaA + areaB - interArea;
        return unionArea <= 0.0 ? 0f : (float)(interArea / unionArea);
    }

    public static List<int> SelectNonMaxSuppressedIndices(IReadOnlyList<ShapeMatchingBox> boxes, float iouThreshold)
    {
        if (boxes == null || boxes.Count == 0)
            return new List<int>();

        var order = Enumerable.Range(0, boxes.Count)
            .OrderByDescending(i => boxes[i].Score)
            .ThenBy(i => boxes[i].Y)
            .ThenBy(i => boxes[i].X)
            .ThenBy(i => boxes[i].Angle)
            .ThenBy(i => boxes[i].Scale)
            .ThenBy(i => i)
            .ToArray();

        var kept = new List<int>(order.Length);
        var suppressed = new bool[order.Length];

        for (var i = 0; i < order.Length; i++)
        {
            if (suppressed[i])
                continue;

            var bestIdx = order[i];
            kept.Add(bestIdx);
            var bestBox = boxes[bestIdx];

            for (var j = i + 1; j < order.Length; j++)
            {
                if (suppressed[j])
                    continue;

                if (CalculateIoU(bestBox, boxes[order[j]]) >= iouThreshold)
                    suppressed[j] = true;
            }
        }

        return kept;
    }

    public static double NormalizeAngleDifferenceDeg(double a, double b)
    {
        var diff = Math.Abs(a - b) % 360.0;
        return diff > 180.0 ? 360.0 - diff : diff;
    }

    public static bool TryComputeSafeSubCanvasRect(
        int imageWidth,
        int imageHeight,
        int x,
        int y,
        int width,
        int height,
        int padding,
        out int subX,
        out int subY,
        out int subW,
        out int subH)
    {
        subX = subY = subW = subH = 0;
        if (imageWidth <= 0 || imageHeight <= 0 || width <= 0 || height <= 0)
            return false;

        var left = Math.Max(0L, (long)x - padding);
        var top = Math.Max(0L, (long)y - padding);
        var right = Math.Min((long)imageWidth, (long)x + width + padding);
        var bottom = Math.Min((long)imageHeight, (long)y + height + padding);
        if (right <= left || bottom <= top)
            return false;

        subX = (int)left;
        subY = (int)top;
        subW = (int)(right - left);
        subH = (int)(bottom - top);
        return true;
    }

    public static bool TryReadStrictIntParam(Operator @operator, string paramName, int defaultValue, out int value) =>
        TryReadStrictIntValue(FindRaw(@operator, paramName), defaultValue, out value);

    public static bool TryReadStrictDoubleParam(Operator @operator, string paramName, double defaultValue, out double value) =>
        TryReadStrictDoubleValue(FindRaw(@operator, paramName), defaultValue, out value);

    public static bool TryReadStrictBoolParam(Operator @operator, string paramName, bool defaultValue, out bool value) =>
        TryReadStrictBoolValue(FindRaw(@operator, paramName), defaultValue, out value);

    public static bool TryReadStrictIntValue(object? raw, int defaultValue, out int value)
    {
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case int i:
                value = i;
                return true;
            case long l when l is >= int.MinValue and <= int.MaxValue:
                value = (int)l;
                return true;
            case short s:
                value = s;
                return true;
            case ushort us:
                value = us;
                return true;
            case byte b:
                value = b;
                return true;
            case sbyte sb:
                value = sb;
                return true;
            case uint ui when ui <= int.MaxValue:
                value = (int)ui;
                return true;
            case ulong ul when ul <= int.MaxValue:
                value = (int)ul;
                return true;
            case double d when double.IsFinite(d) && d is >= int.MinValue and <= int.MaxValue && d == Math.Truncate(d):
                value = (int)d;
                return true;
            case float f when float.IsFinite(f) && f is >= int.MinValue and <= int.MaxValue && f == MathF.Truncate(f):
                value = (int)f;
                return true;
            case decimal dec when dec is >= int.MinValue and <= int.MaxValue && dec == decimal.Truncate(dec):
                value = (int)dec;
                return true;
            case string text when int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed):
                value = parsed;
                return true;
            case JsonElement { ValueKind: JsonValueKind.Number } je:
                if (je.TryGetInt32(out var ji))
                {
                    value = ji;
                    return true;
                }
                if (je.TryGetDouble(out var jd) && double.IsFinite(jd) && jd is >= int.MinValue and <= int.MaxValue && jd == Math.Truncate(jd))
                {
                    value = (int)jd;
                    return true;
                }
                value = default;
                return false;
            case JsonElement { ValueKind: JsonValueKind.String } je when
                int.TryParse(je.GetString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var jsi):
                value = jsi;
                return true;
            default:
                value = default;
                return false;
        }
    }

    public static bool TryReadStrictDoubleValue(object? raw, double defaultValue, out double value)
    {
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case bool:
                value = double.NaN;
                return false;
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
            case short s:
                value = s;
                return true;
            case ushort us:
                value = us;
                return true;
            case byte b:
                value = b;
                return true;
            case sbyte sb:
                value = sb;
                return true;
            case uint ui:
                value = ui;
                return true;
            case ulong ul:
                value = ul;
                return true;
            case decimal dec:
                value = (double)dec;
                return double.IsFinite(value);
            case string text when double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed):
                value = parsed;
                return double.IsFinite(parsed);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd):
                value = jd;
                return double.IsFinite(jd);
            case JsonElement { ValueKind: JsonValueKind.String } je when
                double.TryParse(je.GetString()?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var jsd):
                value = jsd;
                return double.IsFinite(jsd);
            default:
                value = double.NaN;
                return false;
        }
    }

    public static bool TryReadStrictBoolValue(object? raw, bool defaultValue, out bool value)
    {
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case bool b:
                value = b;
                return true;
            case string text when bool.TryParse(text.Trim(), out var parsed):
                value = parsed;
                return true;
            case JsonElement { ValueKind: JsonValueKind.True or JsonValueKind.False } je:
                value = je.GetBoolean();
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je when bool.TryParse(je.GetString()?.Trim(), out var jsb):
                value = jsb;
                return true;
            default:
                value = default;
                return false;
        }
    }

    private static bool TryReadOptionalStringParam(Operator @operator, string paramName, string defaultValue, out string value)
    {
        var raw = FindRaw(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            value = defaultValue;
            return true;
        }

        if (raw is string text)
        {
            value = text.Trim();
            return true;
        }

        if (raw is JsonElement { ValueKind: JsonValueKind.String } je)
        {
            value = (je.GetString() ?? string.Empty).Trim();
            return true;
        }

        value = string.Empty;
        return false;
    }

    private static bool TryReadMatchMode(Operator @operator, out ShapeMatchingMode mode)
    {
        var raw = FindRaw(@operator, "MatchMode");
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            mode = ShapeMatchingMode.GrayTemplate;
            return true;
        }

        var text = raw switch
        {
            string s => s.Trim(),
            JsonElement { ValueKind: JsonValueKind.String } je => (je.GetString() ?? string.Empty).Trim(),
            _ => null
        };

        if (string.Equals(text, "GrayTemplate", StringComparison.OrdinalIgnoreCase))
        {
            mode = ShapeMatchingMode.GrayTemplate;
            return true;
        }

        if (string.Equals(text, "SparseGradient", StringComparison.OrdinalIgnoreCase))
        {
            mode = ShapeMatchingMode.SparseGradient;
            return true;
        }

        mode = default;
        return false;
    }

    private static bool TryReadOriginMode(Operator @operator, out ShapeMatchingOriginMode mode)
    {
        var raw = FindRaw(@operator, "OriginMode");
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            mode = ShapeMatchingOriginMode.Center;
            return true;
        }

        var text = raw switch
        {
            string s => s.Trim(),
            JsonElement { ValueKind: JsonValueKind.String } je => (je.GetString() ?? string.Empty).Trim(),
            _ => null
        };

        if (string.Equals(text, "Center", StringComparison.OrdinalIgnoreCase))
        {
            mode = ShapeMatchingOriginMode.Center;
            return true;
        }

        if (string.Equals(text, "TopLeft", StringComparison.OrdinalIgnoreCase))
        {
            mode = ShapeMatchingOriginMode.TopLeft;
            return true;
        }

        if (string.Equals(text, "Custom", StringComparison.OrdinalIgnoreCase))
        {
            mode = ShapeMatchingOriginMode.Custom;
            return true;
        }

        mode = default;
        return false;
    }

    private static ShapeMatchingPoint2D ApplyAffine(
        double m00,
        double m01,
        double m02,
        double m10,
        double m11,
        double m12,
        ShapeMatchingPoint2D pt) =>
        new((m00 * pt.X) + (m01 * pt.Y) + m02, (m10 * pt.X) + (m11 * pt.Y) + m12);

    private static object? FindRaw(Operator op, string name) =>
        op.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.GetValue();

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }

    private static bool Fail(string message, out string error, out Dictionary<string, object>? normalized)
    {
        error = message;
        normalized = null;
        return false;
    }
}

public sealed class ShapeMatchingImageContractProvider : IOperatorImageContractProvider
{
    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        const string evidence = "E2_OPERATOR_AND_PACKAGE_TESTS";
        var ports = imageInputPorts is { Count: > 0 } ? imageInputPorts : ShapeMatchingCore.DefaultInputPorts;
        var variants = new List<ImageContractVariant>(28);

        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Default",
            ShapeMatchingCore.AdmittedDepths,
            ShapeMatchingCore.AdmittedChannels,
            "CV_8U, CV_16U, and CV_32F inputs with 1, 3, or 4 channels are converted to single-channel 8-bit grayscale for rotation-scale matching.",
            static (depth, channels) => depth == "CV_8U" && channels == 1
                ? ImageContractVerification.VerifiedSupport
                : ImageContractVerification.VerifiedConversion,
            "Multi-channel inputs convert via BGR2GRAY/BGRA2GRAY; non-8U inputs perform per-image affine range scaling to CV_8UC1 before pyramid construction.",
            "Output Image is always a CV_8UC3 visualization canvas; Matches contains pixel-space coordinates, angles, scales, and scores.",
            "8-bit 0..255 matching working domain; CV_32F inputs reject NaN and Infinity fail-closed.",
            evidence,
            failureCode: "IMAGE_NONFINITE_INPUT",
            inputValuePolicy: static depth => depth == "CV_32F"
                ? ImageContractInputValuePolicy.RejectNonFinite
                : ImageContractInputValuePolicy.Any));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            ShapeMatchingCore.AdmittedDepths,
            ShapeMatchingCore.RejectedChannels,
            "Two-channel image layouts are not supported by ShapeMatching (supported: 1, 3, 4 channels).",
            "IMAGE_CHANNELS_UNSUPPORTED",
            evidence));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            ShapeMatchingCore.RejectedDepths,
            new[] { 1, 2, 3, 4 },
            "Bit depths CV_8S, CV_16S, CV_32S, and CV_64F are not supported by ShapeMatching.",
            "IMAGE_DEPTH_UNSUPPORTED",
            evidence));

        return ports.Select(port => new ImageInputContract(
            port,
            ShapeMatchingCore.AdmittedDepths,
            ShapeMatchingCore.AdmittedChannels,
            new[] { "CV_8U" },
            "Verified support for CV_8U, CV_16U, and CV_32F grayscale, BGR, and BGRA inputs (12 allowed, 16 rejected, 0 unknown).",
            "Multi-channel inputs convert to gray and non-8U inputs perform affine range scaling to CV_8UC1 before matching.",
            "Visualization Image output is always CV_8UC3.",
            "8-bit 0..255 rotation-scale matching domain; CV_32F inputs reject non-finite values fail-closed.",
            variants,
            "RejectNonFiniteForFloat32",
            "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
