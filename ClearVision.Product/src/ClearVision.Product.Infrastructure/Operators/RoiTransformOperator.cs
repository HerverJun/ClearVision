using System.Collections;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.ImageProcessing;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// Converts an upstream match pose (position/angle/scale) into a transformed ROI rectangle.
/// Intended to "bridge" shape matching output with downstream measurement operators (e.g. CaliperTool).
/// </summary>
[OperatorMeta(
    DisplayName = "ROI位姿变换",
    Description = "根据匹配位姿（中心、角度、尺度）变换基础 ROI，并输出矩形 SearchRegion。",
    CategoryId = OperatorCategoryId.MatchingAndLocalization,
    IconName = "roi-track",
    Keywords = new[] { "ROI", "track", "transform", "match", "pose", "SearchRegion", "ROI跟踪" },
    Version = "1.0.2"
)]
[AlgorithmInfo(
    Name = "位姿驱动 ROI 矩形变换",
    CoreApi = "BaseRoi + 指定索引匹配项 -> TryReadPose/TryNormalizeDictionary -> RoiTracker.TransformRoi",
    ImplementationStrategy = "对上游单个匹配字典或按 MatchIndex 索引的匹配列表项进行归一化解析，兼容提取中心坐标、旋转角与缩放尺度，围绕基准 ROI 几何中心执行旋转与尺度变换并平移对齐，输出轴对齐外接整数矩形 SearchRegion。",
    TimeComplexity = "O(I+C)，其中 I 为定位到 MatchIndex 的遍历步数，C 为角点或字典字段数",
    TypicalLatency = "暂无独立 Golden 基准数据；已由 ROI 跟踪器与卡尺桥接单测覆盖（< 0.1 ms）",
    SpaceComplexity = "O(C)（归一化字典与角点临时列表）",
    SuitableUseCases = new[]
    {
        "将形状匹配、模板匹配或平面匹配输出的位姿桥接转换为下游卡尺、边缘或缺陷算子的动态跟随搜索窗口。",
        "已知示教基准 ROI 在帧间发生平移、旋转与尺度变化时的快速搜索框重定位。"
    },
    UnsuitableUseCases = new[]
    {
        "在算子内部同时跟踪输出多个目标的 ROI 列表或自动按分数重新排序选优。",
        "需要保留斜矩形旋转角或透视四边形掩膜、无法用轴对齐外接矩形近似的局部裁剪。"
    },
    KnownLimitations = new[]
    {
        "输出 SearchRegion 为变换后四个角点的整数轴对齐外接矩形（AABB），发生 45° 等旋转时外接框面积会增大。",
        "算子内部不将 SearchRegion 裁剪至图像边界内，且会将非正缩放系数（Scale <= 0）自动重置为 1.0。"
    },
    Dependencies = new[] { "OpenCvSharp", "RoiTracker" }
)]
[InputPort("BaseRoi", "基准ROI", PortDataType.Rectangle, IsRequired = true, Description = "示教基准矩形区域，支持 OpenCvSharp.Rect 或包含整数 X、Y、Width、Height 的字典。")]
[InputPort("Matches", "匹配位姿", PortDataType.Any, IsRequired = true, Description = "上游匹配结果字典或匹配字典序列，需含中心点（CenterX/Y、Center、Position、Corners 等）及可选 Angle、Scale。")]
[OutputPort("SearchRegion", "跟踪搜索区域", PortDataType.Rectangle, Description = "按目标位姿变换后的轴对齐整数外接矩形字典（含 X、Y、Width、Height 四个整型字段）。")]
[OperatorParam("MatchIndex", "Match Index", "int", DefaultValue = 0, Min = 0, Max = 100, Description = "当 Matches 输入为多目标列表时选取的目标从零开始索引（0~100，默认 0 取首个目标）。")]
public class RoiTransformOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.RoiTransform;

    public RoiTransformOperator(ILogger<RoiTransformOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (inputs == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Inputs are required"));
        }

        if (!inputs.TryGetValue("BaseRoi", out var baseObj) || baseObj == null || !TryParseRect(baseObj, out var baseRoi))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("BaseRoi is required"));
        }

        if (!inputs.TryGetValue("Matches", out var matchesObj) || matchesObj == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Matches is required"));
        }

        if (!TryGetMatchDictionary(matchesObj, GetIntParam(@operator, "MatchIndex", 0, min: 0, max: 100), out var match))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Matches does not contain a usable match result"));
        }

        if (!TryReadPose(match, out var centerX, out var centerY, out var angleDeg, out var scale))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Match pose fields missing. Expected CenterX/CenterY, Center/Position, ReferenceX/ReferenceY, BoundingBox, Corners, or X/Y plus optional Angle/Scale."));
        }

        var tracked = RoiTracker.TransformRoi(
            baseRoi,
            new Point2f((float)centerX, (float)centerY),
            (float)angleDeg,
            (float)scale);

        var output = new Dictionary<string, object>
        {
            ["SearchRegion"] = new Dictionary<string, object>
            {
                ["X"] = tracked.X,
                ["Y"] = tracked.Y,
                ["Width"] = tracked.Width,
                ["Height"] = tracked.Height
            }
        };

        return Task.FromResult(OperatorExecutionOutput.Success(output));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var idx = GetIntParam(@operator, "MatchIndex", 0);
        if (idx < 0)
        {
            return ValidationResult.Invalid("MatchIndex must be >= 0");
        }

        return ValidationResult.Valid();
    }

    private static bool TryParseRect(object obj, out Rect rect)
    {
        rect = default;

        if (obj is Rect r)
        {
            rect = r;
            return true;
        }

        if (obj is IDictionary<string, object> dict)
        {
            if (TryGetInt(dict, "X", out var x) &&
                TryGetInt(dict, "Y", out var y) &&
                TryGetInt(dict, "Width", out var w) &&
                TryGetInt(dict, "Height", out var h))
            {
                rect = new Rect(x, y, w, h);
                return true;
            }
        }

        if (obj is IDictionary legacyDict)
        {
            var normalized = legacyDict.Cast<DictionaryEntry>()
                .Where(e => e.Key != null)
                .ToDictionary(e => e.Key!.ToString() ?? string.Empty, e => e.Value ?? 0, StringComparer.OrdinalIgnoreCase);
            if (TryGetInt(normalized, "X", out var x) &&
                TryGetInt(normalized, "Y", out var y) &&
                TryGetInt(normalized, "Width", out var w) &&
                TryGetInt(normalized, "Height", out var h))
            {
                rect = new Rect(x, y, w, h);
                return true;
            }
        }

        return false;
    }

    private static bool TryGetMatchDictionary(object matchesObj, int index, out IDictionary<string, object> match)
    {
        match = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        if (matchesObj is IDictionary<string, object> dict)
        {
            match = dict;
            return true;
        }

        if (matchesObj is IDictionary legacyDict)
        {
            match = legacyDict.Cast<DictionaryEntry>()
                .Where(e => e.Key != null)
                .ToDictionary(e => e.Key!.ToString() ?? string.Empty, e => e.Value ?? 0, StringComparer.OrdinalIgnoreCase);
            return true;
        }

        if (matchesObj is string)
        {
            return false;
        }

        if (matchesObj is IEnumerable enumerable)
        {
            var i = 0;
            foreach (var item in enumerable)
            {
                if (i == index)
                {
                    if (item is IDictionary<string, object> itemDict)
                    {
                        match = itemDict;
                        return true;
                    }

                    if (item is IDictionary itemLegacy)
                    {
                        match = itemLegacy.Cast<DictionaryEntry>()
                            .Where(e => e.Key != null)
                            .ToDictionary(e => e.Key!.ToString() ?? string.Empty, e => e.Value ?? 0, StringComparer.OrdinalIgnoreCase);
                        return true;
                    }

                    return false;
                }

                i++;
            }
        }

        return false;
    }

    private static bool TryReadPose(
        IDictionary<string, object> match,
        out double centerX,
        out double centerY,
        out double angleDeg,
        out double scale)
    {
        centerX = 0;
        centerY = 0;
        angleDeg = 0;
        scale = 1;

        if (TryGetMatchResult(match, out var nestedMatch) &&
            TryReadPose(nestedMatch, out centerX, out centerY, out angleDeg, out scale))
        {
            return true;
        }

        var hasCenter =
            TryGetDouble(match, "CenterX", out centerX) &&
            TryGetDouble(match, "CenterY", out centerY);

        if (!hasCenter)
        {
            hasCenter =
                TryGetPoint(match, "Center", out centerX, out centerY) ||
                TryGetPoint(match, "Position", out centerX, out centerY) ||
                (TryGetDouble(match, "ReferenceX", out centerX) && TryGetDouble(match, "ReferenceY", out centerY)) ||
                TryGetBoundingBoxCenter(match, out centerX, out centerY) ||
                TryGetCornersCenter(match, out centerX, out centerY);
        }

        if (!hasCenter)
        {
            if (!TryGetDouble(match, "X", out var x) || !TryGetDouble(match, "Y", out var y))
            {
                return false;
            }

            // If Width/Height are present, assume X/Y are top-left; otherwise treat X/Y as the point itself.
            if (TryGetDouble(match, "Width", out var w) && TryGetDouble(match, "Height", out var h))
            {
                centerX = x + (w / 2.0);
                centerY = y + (h / 2.0);
            }
            else
            {
                centerX = x;
                centerY = y;
            }
        }

        _ = TryGetDouble(match, "Angle", out angleDeg) ||
            TryGetDouble(match, "AngleDeg", out angleDeg) ||
            TryGetDouble(match, "Rotation", out angleDeg) ||
            TryGetDouble(match, "RotationDeg", out angleDeg);
        if (!TryGetDouble(match, "Scale", out scale) &&
            !TryGetDouble(match, "ScaleFactor", out scale))
        {
            scale = 1.0;
        }

        if (scale <= 0)
        {
            scale = 1.0;
        }

        return true;
    }

    private static bool TryGetMatchResult(IDictionary<string, object> match, out IDictionary<string, object> nestedMatch)
    {
        nestedMatch = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        if (!match.TryGetValue("MatchResult", out var raw) || raw == null)
        {
            return false;
        }

        return TryNormalizeDictionary(raw, out nestedMatch);
    }

    private static bool TryGetPoint(IDictionary<string, object> dict, string key, out double x, out double y)
    {
        x = 0;
        y = 0;

        if (!dict.TryGetValue(key, out var raw) || raw == null)
        {
            return false;
        }

        if (raw is ClearVision.Product.Core.ValueObjects.Position position)
        {
            x = position.X;
            y = position.Y;
            return true;
        }

        if (!TryNormalizeDictionary(raw, out var pointDict))
        {
            return false;
        }

        return TryGetDouble(pointDict, "X", out x) &&
               TryGetDouble(pointDict, "Y", out y);
    }

    private static bool TryGetBoundingBoxCenter(IDictionary<string, object> dict, out double centerX, out double centerY)
    {
        centerX = 0;
        centerY = 0;

        if (!dict.TryGetValue("BoundingBox", out var raw) || raw == null || !TryNormalizeDictionary(raw, out var bbox))
        {
            return false;
        }

        if (!TryGetDouble(bbox, "X", out var x) ||
            !TryGetDouble(bbox, "Y", out var y) ||
            !TryGetDouble(bbox, "Width", out var width) ||
            !TryGetDouble(bbox, "Height", out var height))
        {
            return false;
        }

        centerX = x + (width / 2.0);
        centerY = y + (height / 2.0);
        return true;
    }

    private static bool TryGetCornersCenter(IDictionary<string, object> dict, out double centerX, out double centerY)
    {
        centerX = 0;
        centerY = 0;

        if (!dict.TryGetValue("Corners", out var raw) || raw == null || raw is string || raw is not IEnumerable enumerable)
        {
            return false;
        }

        var points = new List<(double X, double Y)>();
        foreach (var item in enumerable)
        {
            if (item is ClearVision.Product.Core.ValueObjects.Position position)
            {
                points.Add((position.X, position.Y));
                continue;
            }

            if (!TryNormalizeDictionary(item, out var pointDict) ||
                !TryGetDouble(pointDict, "X", out var x) ||
                !TryGetDouble(pointDict, "Y", out var y))
            {
                continue;
            }

            points.Add((x, y));
        }

        if (points.Count == 0)
        {
            return false;
        }

        centerX = points.Average(point => point.X);
        centerY = points.Average(point => point.Y);
        return true;
    }

    private static bool TryNormalizeDictionary(object raw, out IDictionary<string, object> dict)
    {
        dict = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        if (raw is IDictionary<string, object> typed)
        {
            dict = typed;
            return true;
        }

        if (raw is IDictionary legacy)
        {
            dict = legacy.Cast<DictionaryEntry>()
                .Where(entry => entry.Key != null)
                .ToDictionary(
                    entry => entry.Key!.ToString() ?? string.Empty,
                    entry => entry.Value ?? 0,
                    StringComparer.OrdinalIgnoreCase);
            return true;
        }

        return false;
    }

    private static bool TryGetInt(IDictionary<string, object> dict, string key, out int value)
    {
        value = 0;
        if (!dict.TryGetValue(key, out var raw) || raw == null)
        {
            return false;
        }

        return raw switch
        {
            int i => (value = i) == i,
            long l => (value = (int)l) == (int)l,
            float f => (value = (int)Math.Round(f)) == (int)Math.Round(f),
            double d => (value = (int)Math.Round(d)) == (int)Math.Round(d),
            _ => int.TryParse(raw.ToString(), out value)
        };
    }

    private static bool TryGetDouble(IDictionary<string, object> dict, string key, out double value)
    {
        value = 0;
        if (!dict.TryGetValue(key, out var raw) || raw == null)
        {
            return false;
        }

        switch (raw)
        {
            case double d:
                value = d;
                return true;
            case float f:
                value = f;
                return true;
            case int i:
                value = i;
                return true;
            case long l:
                value = l;
                return true;
            default:
                return double.TryParse(raw.ToString(), out value);
        }
    }
}

