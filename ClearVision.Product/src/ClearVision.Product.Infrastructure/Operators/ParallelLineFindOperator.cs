// ParallelLineFindOperator.cs
// 平行线查找算子
// 在图像中检测满足约束的平行线对
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "平行线查找",
    Description = "在图像中查找最佳近似平行线对。",
    CategoryId = OperatorCategoryId.MatchingAndLocalization,
    IconName = "parallel",
    Keywords = new[] { "parallel", "dual edge", "rails" }
)]
[AlgorithmInfo(
    Name = "霍夫边缘平行线对优选",
    CoreApi = "OpenCvSharp.GaussianBlur + Canny + MorphologyEx(Close) + HoughLinesP + 几何约束成对评分",
    ImplementationStrategy = "对灰度图执行高斯平滑、Canny 边缘提取与 3x3 形态学闭运算后，利用概率霍夫变换检测候选线段并按长度与位姿剪枝（最多保留 48 条），再在角度容差、法向间距范围与投影重叠率（>= 0.25）约束下按综合代价选出最优平行线对。",
    TimeComplexity = "O(W*H + K^2)，其中 W*H 为图像像素数，K 为剪枝后保留的候选线段数（K <= 48）",
    TypicalLatency = "通常 2~10 ms（取决于图像分辨率与边缘线段密度）",
    SpaceComplexity = "O(W*H + K)（灰度/边缘缓冲与候选线段列表）",
    SuitableUseCases = new[]
    {
        "导轨、引脚两侧边、狭缝、PCB 走线等具有清晰双侧直线边缘的平行线对定位。",
        "为下游宽度测量或边缘间距缺陷检测算子提供初始 Line1 / Line2 基准边线。"
    },
    UnsuitableUseCases = new[]
    {
        "弯曲弧线边缘或梯度极弱、断裂严重导致霍夫线段长度不足的目标。",
        "同一视野中需要同时返回多组独立平行线对的场景（当前仅输出最优 1 对）。"
    },
    KnownLimitations = new[]
    {
        "内部 Canny 阈值（60/180）与 HoughLinesP 累加器阈值（80）为固定经验值，低对比图像建议前置增强处理。",
        "两条候选线段沿主方向投影重叠比例必须不低于 0.25 才会参与配对，错位过大的平行短线将被过滤。",
        "单次执行最多输出 1 对最佳平行线（PairCount 为 0 或 1）。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待检测平行线对的输入图像，支持单通道灰度图或多通道彩色图。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "在原图副本上分别以绿色和蓝色绘制最优平行线对 Line1 与 Line2 的可视化图像。")]
[OutputPort("Line1", "直线1", PortDataType.LineData, Description = "最优平行线对中的第一条线段端点数据（LineData）；未检出时为零长度默认对象。")]
[OutputPort("Line2", "直线2", PortDataType.LineData, Description = "最优平行线对中的第二条线段端点数据（LineData）；未检出时为零长度默认对象。")]
[OutputPort("Distance", "Distance", PortDataType.Float, Description = "检出平行线对之间的法向垂直间距（单位：px）；未检出时为 0。")]
[OutputPort("Angle", "Angle", PortDataType.Float, Description = "检出两条近似平行线之间的角度偏差绝对值（单位：°，范围 0~AngleTolerance）。")]
[OutputPort("PairCount", "平行线对数", PortDataType.Integer, Description = "检出的有效平行线对数量（检出最佳线对时为 1，未检出时为 0）。")]
[OperatorParam("AngleTolerance", "Angle Tolerance", "double", DefaultValue = 5.0, Min = 0.0, Max = 45.0, Description = "判定两条线段近似平行的最大允许方向夹角偏差阈值（0.0~45.0°）。")]
[OperatorParam("MinLength", "Min Length", "double", DefaultValue = 40.0, Min = 1.0, Max = 100000.0, Description = "参与概率霍夫提取与平行配对的最短线段长度阈值（单位：px，>= 1.0）。")]
[OperatorParam("MinDistance", "Min Distance", "double", DefaultValue = 2.0, Min = 0.0, Max = 100000.0, Description = "两条平行线段之间允许的最小法向垂直距离下限（单位：px，须不大于 MaxDistance）。")]
[OperatorParam("MaxDistance", "Max Distance", "double", DefaultValue = 200.0, Min = 0.0, Max = 100000.0, Description = "两条平行线段之间允许的最大法向垂直距离上限（单位：px，须不小于 MinDistance）。")]
public class ParallelLineFindOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ParallelLineFind;

    public ParallelLineFindOperator(ILogger<ParallelLineFindOperator> logger) : base(logger)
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

        var angleTolerance = GetDoubleParam(@operator, "AngleTolerance", 5.0, 0.0, 45.0);
        var minLength = GetDoubleParam(@operator, "MinLength", 40.0, 1.0, 100000.0);
        var minDistance = GetDoubleParam(@operator, "MinDistance", 2.0, 0.0, 100000.0);
        var maxDistance = GetDoubleParam(@operator, "MaxDistance", 200.0, 0.0, 100000.0);

        using var gray = new Mat();
        if (src.Channels() == 1)
        {
            src.CopyTo(gray);
        }
        else
        {
            Cv2.CvtColor(src, gray, ColorConversionCodes.BGR2GRAY);
        }

        using var blurred = new Mat();
        Cv2.GaussianBlur(gray, blurred, new Size(5, 5), 0);
        using var edge = new Mat();
        Cv2.Canny(blurred, edge, 60, 180);
        using var closed = new Mat();
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
        Cv2.MorphologyEx(edge, closed, MorphTypes.Close, kernel);

        var lines = Cv2.HoughLinesP(closed, 1, Math.PI / 180, 80, minLength, 10);
        var candidates = (lines ?? Array.Empty<LineSegmentPoint>())
            .Select(line => CreateCandidate(new LineData(line.P1.X, line.P1.Y, line.P2.X, line.P2.Y)))
            .Where(candidate => candidate.Line.Length >= minLength)
            .ToList();

        candidates = PruneCandidates(candidates, angleTolerance);

        var bestPair = default((ParallelLineCandidate line1, ParallelLineCandidate line2)?);
        var bestScore = double.MaxValue;
        var bestDistance = 0.0;
        var bestAngle = 0.0;

        for (var i = 0; i < candidates.Count; i++)
        {
            for (var j = i + 1; j < candidates.Count; j++)
            {
                var first = candidates[i];
                var second = candidates[j];

                var angleDiff = AngleDifference((float)first.Angle, (float)second.Angle);
                if (angleDiff > angleTolerance)
                {
                    continue;
                }

                var distance = Math.Abs(first.SignedOffset - second.SignedOffset);
                if (distance < minDistance || distance > maxDistance)
                {
                    continue;
                }

                var overlapRatio = ComputeOverlapRatio(first, second);
                if (overlapRatio < 0.25)
                {
                    continue;
                }

                var score = ComputePairScore(first, second, angleDiff, distance, overlapRatio, minDistance, maxDistance);
                if (score < bestScore)
                {
                    bestScore = score;
                    bestPair = (first, second);
                    bestDistance = distance;
                    bestAngle = angleDiff;
                }
            }
        }

        var resultImage = src.Clone();
        var pairCount = 0;
        var line1 = new LineData();
        var line2 = new LineData();

        if (bestPair.HasValue)
        {
            pairCount = 1;
            line1 = bestPair.Value.line1.Line;
            line2 = bestPair.Value.line2.Line;
            Cv2.Line(resultImage, new Point((int)line1.StartX, (int)line1.StartY), new Point((int)line1.EndX, (int)line1.EndY), new Scalar(0, 255, 0), 2);
            Cv2.Line(resultImage, new Point((int)line2.StartX, (int)line2.StartY), new Point((int)line2.EndX, (int)line2.EndY), new Scalar(255, 0, 0), 2);
        }

        var output = new Dictionary<string, object>
        {
            { "Line1", line1 },
            { "Line2", line2 },
            { "Distance", bestDistance },
            { "Angle", bestAngle },
            { "PairCount", pairCount }
        };

        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(resultImage, output)));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var angleTolerance = GetDoubleParam(@operator, "AngleTolerance", 5.0);
        if (angleTolerance < 0 || angleTolerance > 45)
        {
            return ValidationResult.Invalid("AngleTolerance must be in [0, 45]");
        }

        var minDistance = GetDoubleParam(@operator, "MinDistance", 2.0);
        var maxDistance = GetDoubleParam(@operator, "MaxDistance", 200.0);
        if (minDistance < 0 || maxDistance < 0 || minDistance > maxDistance)
        {
            return ValidationResult.Invalid("Invalid MinDistance/MaxDistance range");
        }

        return ValidationResult.Valid();
    }

    private static double AngleDifference(float a, float b)
    {
        var diff = Math.Abs(a - b);
        while (diff > 180)
        {
            diff -= 180;
        }

        if (diff > 90)
        {
            diff = 180 - diff;
        }

        return diff;
    }

    private static ParallelLineCandidate CreateCandidate(LineData line)
    {
        var directionX = line.EndX - line.StartX;
        var directionY = line.EndY - line.StartY;
        var length = Math.Max(1e-6f, line.Length);
        var unitX = directionX / length;
        var unitY = directionY / length;

        if (unitX < 0 || (Math.Abs(unitX) < 1e-6 && unitY < 0))
        {
            unitX = -unitX;
            unitY = -unitY;
        }

        var angle = Math.Atan2(unitY, unitX) * 180.0 / Math.PI;
        if (angle < 0)
        {
            angle += 180.0;
        }

        var normalX = -unitY;
        var normalY = unitX;
        var projectionStart = (unitX * line.StartX) + (unitY * line.StartY);
        var projectionEnd = (unitX * line.EndX) + (unitY * line.EndY);

        return new ParallelLineCandidate(
            line,
            angle,
            (normalX * line.MidX) + (normalY * line.MidY),
            Math.Min(projectionStart, projectionEnd),
            Math.Max(projectionStart, projectionEnd));
    }

    private static List<ParallelLineCandidate> PruneCandidates(IReadOnlyList<ParallelLineCandidate> candidates, double angleTolerance)
    {
        const int maxCandidates = 48;
        var kept = new List<ParallelLineCandidate>();

        foreach (var candidate in candidates.OrderByDescending(c => c.Line.Length))
        {
            var redundant = kept.Any(existing =>
                AngleDifference((float)candidate.Angle, (float)existing.Angle) <= Math.Max(1.0, angleTolerance * 0.35) &&
                Math.Abs(candidate.SignedOffset - existing.SignedOffset) <= 4.0 &&
                Math.Abs(candidate.Line.MidX - existing.Line.MidX) <= 12.0 &&
                Math.Abs(candidate.Line.MidY - existing.Line.MidY) <= 12.0);

            if (redundant)
            {
                continue;
            }

            kept.Add(candidate);
            if (kept.Count >= maxCandidates)
            {
                break;
            }
        }

        return kept;
    }

    private static double ComputeOverlapRatio(ParallelLineCandidate first, ParallelLineCandidate second)
    {
        var overlapStart = Math.Max(first.ProjectionMin, second.ProjectionMin);
        var overlapEnd = Math.Min(first.ProjectionMax, second.ProjectionMax);
        var overlap = Math.Max(0.0, overlapEnd - overlapStart);
        var shorter = Math.Max(1e-6, Math.Min(first.Line.Length, second.Line.Length));
        return overlap / shorter;
    }

    private static double ComputePairScore(
        ParallelLineCandidate first,
        ParallelLineCandidate second,
        double angleDiff,
        double distance,
        double overlapRatio,
        double minDistance,
        double maxDistance)
    {
        var preferredDistance = (minDistance + maxDistance) / 2.0;
        var lengthBonus = Math.Min(first.Line.Length, second.Line.Length) * 0.05;
        return (angleDiff * 6.0) +
               (Math.Abs(distance - preferredDistance) * 0.15) +
               ((1.0 - overlapRatio) * 30.0) -
               lengthBonus;
    }

    private sealed record ParallelLineCandidate(LineData Line, double Angle, double SignedOffset, double ProjectionMin, double ProjectionMax);
}
