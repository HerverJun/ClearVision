// BoxNmsCore.cs
// 零原生 OpenCV P/Invoke 依赖的候选框非极大值抑制（BoxNms）纯托管双精度核心与图像契约提供器：
// 1. 参数严格解析（直接读取 Parameter.Value，CultureInfo.InvariantCulture，关闭 AllowThousands，拒绝 bool 伪造与 NaN/±Infinity）
// 2. 多格式检测框集合严格解析（DetectionList、IEnumerable<DetectionResult>、字典列表、JSON 数组/包装对象），损坏输入（null 项、非有限数值、负宽高、缺字段）严格失败关闭，零面积退化框（Width==0 || Height==0）前置隔离并计入 Diagnostics
// 3. 全程 IEEE-754 double 局部偏移一维交集与防溢出并集 IoU 计算，消除 float 大坐标 x+w 精度坍缩与大尺寸面积溢出
// 4. 按类别分组（Trim + OrdinalIgnoreCase）或跨类别（ClassAgnostic）贪心抑制，严格八级全序确定性破平局（消除不稳定快排随机性）
// 5. Image / SourceImage 双可选端口 28 变体精确图像契约（0 Unknown，无 MinMax 隐式拉伸描述）与 [-16384, 16384] 视口线段裁剪规划（防 OpenCV XY_SHIFT=16 定点回绕溢出）

using System.Collections;
using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using DetectionResult = ClearVision.Product.Core.ValueObjects.DetectionResult;

namespace ClearVision.Product.Infrastructure.Operators;

internal readonly record struct BoxNmsParameters(
    double IouThreshold,
    double ScoreThreshold,
    int MaxDetections,
    bool ShowSuppressed,
    bool ClassAgnostic);

internal readonly record struct BoxNmsInputBox(
    string Label,
    double Score,
    double X,
    double Y,
    double Width,
    double Height,
    int OriginalIndex,
    DetectionResult? SourceInstance = null)
{
    public bool TryToDetectionResult(out DetectionResult result, out string error)
    {
        if (SourceInstance is not null)
        {
            result = SourceInstance;
            error = string.Empty;
            return true;
        }

        var scoreF = (float)Score;
        var xF = (float)X;
        var yF = (float)Y;
        var wF = (float)Width;
        var hF = (float)Height;
        if (!float.IsFinite(scoreF) ||
            !float.IsFinite(xF) ||
            !float.IsFinite(yF) ||
            !float.IsFinite(wF) ||
            !float.IsFinite(hF))
        {
            result = new DetectionResult();
            error = $"Detection box at index {OriginalIndex} exceeds single-precision DetectionResult range.";
            return false;
        }

        result = new DetectionResult(Label ?? string.Empty, scoreF, xF, yF, wF, hF);
        error = string.Empty;
        return true;
    }
}

internal readonly record struct BoxNmsCandidate(
    string Label,
    string NormalizedClassKey,
    double Score,
    double X,
    double Y,
    double Width,
    double Height,
    double Area,
    int OriginalIndex,
    DetectionResult? SourceInstance = null)
{
    public bool TryToDetectionResult(out DetectionResult result, out string error)
    {
        if (SourceInstance is not null)
        {
            result = SourceInstance;
            error = string.Empty;
            return true;
        }

        var scoreF = (float)Score;
        var xF = (float)X;
        var yF = (float)Y;
        var wF = (float)Width;
        var hF = (float)Height;
        if (!float.IsFinite(scoreF) ||
            !float.IsFinite(xF) ||
            !float.IsFinite(yF) ||
            !float.IsFinite(wF) ||
            !float.IsFinite(hF))
        {
            result = new DetectionResult();
            error = $"Candidate box at index {OriginalIndex} exceeds single-precision DetectionResult range.";
            return false;
        }

        result = new DetectionResult(Label ?? string.Empty, scoreF, xF, yF, wF, hF);
        error = string.Empty;
        return true;
    }
}

internal sealed class BoxNmsCandidateComparer : IComparer<BoxNmsCandidate>
{
    public static readonly BoxNmsCandidateComparer Instance = new();

    private BoxNmsCandidateComparer()
    {
    }

    public int Compare(BoxNmsCandidate a, BoxNmsCandidate b)
    {
        var cmp = b.Score.CompareTo(a.Score);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = b.Area.CompareTo(a.Area);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = a.X.CompareTo(b.X);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = a.Y.CompareTo(b.Y);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = StringComparer.Ordinal.Compare(a.Label ?? string.Empty, b.Label ?? string.Empty);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = b.Width.CompareTo(a.Width);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = b.Height.CompareTo(a.Height);
        if (cmp != 0)
        {
            return cmp;
        }

        return a.OriginalIndex.CompareTo(b.OriginalIndex);
    }
}

internal readonly record struct BoxNmsNmsOutcome(
    int InputCount,
    int DegenerateFilteredCount,
    int BelowScoreFilteredCount,
    int CandidateCount,
    int IouSuppressedCount,
    int MaxDetectionsTrimmedCount,
    int ClassGroupCount,
    IReadOnlyList<BoxNmsCandidate> KeptCandidates,
    IReadOnlyList<BoxNmsCandidate> SuppressedCandidates)
{
    public int KeptCount => KeptCandidates.Count;
    public int SuppressedCount => SuppressedCandidates.Count;
}

internal readonly record struct BoxNmsLineSegment(int X1, int Y1, int X2, int Y2);

internal readonly record struct BoxNmsClippedBox(
    IReadOnlyList<BoxNmsLineSegment> Segments,
    int LabelX,
    int LabelY,
    string LabelText,
    bool IsSuppressed,
    int OriginalIndex);

internal sealed record BoxNmsOverlayPlan(
    int CanvasWidth,
    int CanvasHeight,
    int SafeMinX,
    int SafeMinY,
    int SafeMaxX,
    int SafeMaxY,
    IReadOnlyList<BoxNmsClippedBox> SuppressedBoxes,
    IReadOnlyList<BoxNmsClippedBox> KeptBoxes,
    int SkippedOutOfViewportCount);

internal sealed record BoxNmsExecutionResult(
    BoxNmsParameters Parameters,
    BoxNmsNmsOutcome Outcome,
    DetectionList KeptDetections,
    DetectionList SuppressedDetections,
    Dictionary<string, object> Diagnostics);

internal static class BoxNmsCore
{
    public const double DefaultIouThreshold = 0.45;
    public const double MinIouThreshold = 0.1;
    public const double MaxIouThreshold = 1.0;

    public const double DefaultScoreThreshold = 0.25;
    public const double MinScoreThreshold = 0.0;
    public const double MaxScoreThreshold = 1.0;

    public const int DefaultMaxDetections = 100;
    public const int MinMaxDetections = 1;
    public const int MaxMaxDetections = 1000;

    public const bool DefaultShowSuppressed = true;
    public const bool DefaultClassAgnostic = false;

    public const int SafeFixedPointDrawLimit = 16_384;
    public const int MaxInputDetections = 1_000_000;

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv32F = "CV_32F";

    public const string FailureCodeDepthUnsupported = "IMAGE_DEPTH_UNSUPPORTED";
    public const string FailureCodeChannelsUnsupported = "IMAGE_CHANNELS_UNSUPPORTED";
    public const string FailureCodeNonFiniteInput = "IMAGE_NONFINITE_INPUT";

    public const string ShowSuppressedRuleReasonCode = "BOX_NMS_SHOW_SUPPRESSED_OPTIONAL";
    public const string ClassAgnosticRuleReasonCode = "BOX_NMS_CLASS_AGNOSTIC_OPTIONAL";

    private static readonly string[] NestedDetectionCollectionKeys =
    [
        "Detections",
        "DetectionList",
        "Objects",
        "Defects",
        "Candidates"
    ];

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryParseParameters(
        Operator @operator,
        out BoxNmsParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = default;

        if (!TryReadStrictDoubleParam(@operator, "IouThreshold", DefaultIouThreshold, out var iouThreshold) ||
            iouThreshold < MinIouThreshold ||
            iouThreshold > MaxIouThreshold)
        {
            error = $"IouThreshold must be a finite number in [{MinIouThreshold:0.0}, {MaxIouThreshold:0.0}].";
            return false;
        }

        if (!TryReadStrictDoubleParam(@operator, "ScoreThreshold", DefaultScoreThreshold, out var scoreThreshold) ||
            scoreThreshold < MinScoreThreshold ||
            scoreThreshold > MaxScoreThreshold)
        {
            error = $"ScoreThreshold must be a finite number in [{MinScoreThreshold:0.0}, {MaxScoreThreshold:0.0}].";
            return false;
        }

        if (!TryReadStrictIntParam(@operator, "MaxDetections", DefaultMaxDetections, out var maxDetections) ||
            maxDetections < MinMaxDetections ||
            maxDetections > MaxMaxDetections)
        {
            error = $"MaxDetections must be an integer in [{MinMaxDetections}, {MaxMaxDetections}].";
            return false;
        }

        if (!TryReadStrictBoolParam(@operator, "ShowSuppressed", DefaultShowSuppressed, out var showSuppressed))
        {
            error = "ShowSuppressed must be a valid boolean value.";
            return false;
        }

        if (!TryReadStrictBoolParam(@operator, "ClassAgnostic", DefaultClassAgnostic, out var classAgnostic))
        {
            error = "ClassAgnostic must be a valid boolean value.";
            return false;
        }

        parameters = new BoxNmsParameters(
            iouThreshold,
            scoreThreshold,
            maxDetections,
            showSuppressed,
            classAgnostic);
        error = string.Empty;
        return true;
    }

    public static bool TryExecute(
        Operator @operator,
        IReadOnlyDictionary<string, object>? inputs,
        out BoxNmsExecutionResult result,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        result = null!;

        if (!TryParseParameters(@operator, out var parameters, out error))
        {
            return false;
        }

        if (inputs is null ||
            !TryGetOptionalInputEntry(inputs, "Detections", out var hasDetections, out _, out var rawDetections, out error))
        {
            if (string.IsNullOrEmpty(error))
            {
                error = "Input 'Detections' is required.";
            }

            return false;
        }

        if (!hasDetections || IsNullPayload(rawDetections))
        {
            error = "Input 'Detections' is required.";
            return false;
        }

        if (!TryParseDetectionList(rawDetections, out var parsedBoxes, out var parseError))
        {
            error = $"Invalid 'Detections' input: {parseError}";
            return false;
        }

        if (!TryRunNms(parsedBoxes, in parameters, out var outcome, out error))
        {
            return false;
        }

        var keptList = new List<DetectionResult>(outcome.KeptCandidates.Count);
        for (var i = 0; i < outcome.KeptCandidates.Count; i++)
        {
            if (!outcome.KeptCandidates[i].TryToDetectionResult(out var det, out error))
            {
                return false;
            }

            keptList.Add(det);
        }

        var suppressedList = new List<DetectionResult>(outcome.SuppressedCandidates.Count);
        for (var i = 0; i < outcome.SuppressedCandidates.Count; i++)
        {
            if (!outcome.SuppressedCandidates[i].TryToDetectionResult(out var det, out error))
            {
                return false;
            }

            suppressedList.Add(det);
        }

        var keptDetections = new DetectionList(keptList);
        var suppressedDetections = new DetectionList(suppressedList);
        var diagnostics = CreateDiagnostics(in parameters, in outcome, keptDetections, suppressedDetections);

        result = new BoxNmsExecutionResult(
            parameters,
            outcome,
            keptDetections,
            suppressedDetections,
            diagnostics);
        error = string.Empty;
        return true;
    }

    public static bool TryRunNms(
        IReadOnlyList<BoxNmsInputBox> boxes,
        in BoxNmsParameters parameters,
        out BoxNmsNmsOutcome outcome,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(boxes);
        outcome = default;

        if (!double.IsFinite(parameters.IouThreshold) ||
            parameters.IouThreshold < MinIouThreshold ||
            parameters.IouThreshold > MaxIouThreshold)
        {
            error = $"IouThreshold must be a finite number in [{MinIouThreshold:0.0}, {MaxIouThreshold:0.0}].";
            return false;
        }

        if (!double.IsFinite(parameters.ScoreThreshold) ||
            parameters.ScoreThreshold < MinScoreThreshold ||
            parameters.ScoreThreshold > MaxScoreThreshold)
        {
            error = $"ScoreThreshold must be a finite number in [{MinScoreThreshold:0.0}, {MaxScoreThreshold:0.0}].";
            return false;
        }

        if (parameters.MaxDetections < MinMaxDetections ||
            parameters.MaxDetections > MaxMaxDetections)
        {
            error = $"MaxDetections must be an integer in [{MinMaxDetections}, {MaxMaxDetections}].";
            return false;
        }

        if (boxes.Count > MaxInputDetections)
        {
            error = $"Detections count ({boxes.Count}) exceeds maximum supported limit ({MaxInputDetections}).";
            return false;
        }

        var inputCount = boxes.Count;
        var degenerateFilteredCount = 0;
        var belowScoreFilteredCount = 0;
        var candidateBuffer = new List<BoxNmsCandidate>(inputCount);

        for (var i = 0; i < inputCount; i++)
        {
            var box = boxes[i];
            if (!ValidateInputBoxGeometryAndScore(in box, i, out var area, out error))
            {
                return false;
            }

            // 零面积退化框（Width == 0 || Height == 0）在进入 NMS 前隔离并统计，防止因 IoU 恒为 0 而无法被真实框抑制。
            if (box.Width == 0.0 || box.Height == 0.0 || area <= 0.0)
            {
                degenerateFilteredCount++;
                continue;
            }

            if (box.Score < parameters.ScoreThreshold)
            {
                belowScoreFilteredCount++;
                continue;
            }

            var safeLabel = box.Label ?? string.Empty;
            var normalizedClassKey = NormalizeClassKey(safeLabel);
            candidateBuffer.Add(new BoxNmsCandidate(
                safeLabel,
                normalizedClassKey,
                box.Score,
                box.X,
                box.Y,
                box.Width,
                box.Height,
                area,
                box.OriginalIndex,
                box.SourceInstance));
        }

        var candidateCount = candidateBuffer.Count;
        if (candidateCount == 0)
        {
            outcome = new BoxNmsNmsOutcome(
                inputCount,
                degenerateFilteredCount,
                belowScoreFilteredCount,
                0,
                0,
                0,
                0,
                Array.Empty<BoxNmsCandidate>(),
                Array.Empty<BoxNmsCandidate>());
            error = string.Empty;
            return true;
        }

        var candidates = candidateBuffer.ToArray();
        Array.Sort(candidates, BoxNmsCandidateComparer.Instance);

        var keptCandidates = new List<BoxNmsCandidate>(Math.Min(candidateCount, parameters.MaxDetections));
        var suppressedCandidates = new List<BoxNmsCandidate>();
        var iouSuppressedCount = 0;
        int classGroupCount;

        if (parameters.ClassAgnostic)
        {
            classGroupCount = 1;
            var removed = new bool[candidateCount];
            for (var i = 0; i < candidateCount; i++)
            {
                if (removed[i])
                {
                    continue;
                }

                ref readonly var current = ref candidates[i];
                keptCandidates.Add(current);

                for (var j = i + 1; j < candidateCount; j++)
                {
                    if (removed[j])
                    {
                        continue;
                    }

                    if (ComputeIoU(in current, in candidates[j]) > parameters.IouThreshold)
                    {
                        removed[j] = true;
                        iouSuppressedCount++;
                        suppressedCandidates.Add(candidates[j]);
                    }
                }
            }
        }
        else
        {
            var groups = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < candidateCount; i++)
            {
                var key = candidates[i].NormalizedClassKey;
                if (!groups.TryGetValue(key, out var groupIndices))
                {
                    groupIndices = new List<int>();
                    groups[key] = groupIndices;
                }

                groupIndices.Add(i);
            }

            classGroupCount = groups.Count;
            var removed = new bool[candidateCount];

            foreach (var groupIndices in groups.Values)
            {
                var groupSize = groupIndices.Count;
                for (var gi = 0; gi < groupSize; gi++)
                {
                    var idxI = groupIndices[gi];
                    if (removed[idxI])
                    {
                        continue;
                    }

                    ref readonly var current = ref candidates[idxI];
                    keptCandidates.Add(current);

                    for (var gj = gi + 1; gj < groupSize; gj++)
                    {
                        var idxJ = groupIndices[gj];
                        if (removed[idxJ])
                        {
                            continue;
                        }

                        if (ComputeIoU(in current, in candidates[idxJ]) > parameters.IouThreshold)
                        {
                            removed[idxJ] = true;
                            iouSuppressedCount++;
                            suppressedCandidates.Add(candidates[idxJ]);
                        }
                    }
                }
            }

            if (classGroupCount > 1 && keptCandidates.Count > 1)
            {
                keptCandidates.Sort(BoxNmsCandidateComparer.Instance);
            }
        }

        var maxDetectionsTrimmedCount = 0;
        if (keptCandidates.Count > parameters.MaxDetections)
        {
            maxDetectionsTrimmedCount = keptCandidates.Count - parameters.MaxDetections;
            for (var i = parameters.MaxDetections; i < keptCandidates.Count; i++)
            {
                suppressedCandidates.Add(keptCandidates[i]);
            }

            keptCandidates.RemoveRange(parameters.MaxDetections, maxDetectionsTrimmedCount);
        }

        if (suppressedCandidates.Count > 1)
        {
            suppressedCandidates.Sort(BoxNmsCandidateComparer.Instance);
        }

        outcome = new BoxNmsNmsOutcome(
            inputCount,
            degenerateFilteredCount,
            belowScoreFilteredCount,
            candidateCount,
            iouSuppressedCount,
            maxDetectionsTrimmedCount,
            classGroupCount,
            keptCandidates,
            suppressedCandidates);
        error = string.Empty;
        return true;
    }

    public static string NormalizeClassKey(string? label) =>
        string.IsNullOrWhiteSpace(label) ? string.Empty : label.Trim();

    /// <summary>
    /// 双精度局部偏移轴对齐矩形 IoU 计算：
    /// 1. 一维重叠长度通过相对偏移 |bx - ax| 在局部原点计算，彻底消除大坐标（如 1e8 ~ 1e16）下 x + w 的灾难性有效位丢失；
    /// 2. 并集面积采用 (max(areaA, areaB) - inter) + min(areaA, areaB) 计算，防止超大面积相加溢出。
    /// </summary>
    public static double ComputeIoU(in BoxNmsCandidate a, in BoxNmsCandidate b) =>
        ComputeIoU(a.X, a.Y, a.Width, a.Height, b.X, b.Y, b.Width, b.Height);

    public static double ComputeIoU(
        double ax,
        double ay,
        double aw,
        double ah,
        double bx,
        double by,
        double bw,
        double bh)
    {
        if (!double.IsFinite(ax) || !double.IsFinite(ay) || !double.IsFinite(aw) || !double.IsFinite(ah) ||
            !double.IsFinite(bx) || !double.IsFinite(by) || !double.IsFinite(bw) || !double.IsFinite(bh) ||
            aw <= 0.0 || ah <= 0.0 || bw <= 0.0 || bh <= 0.0)
        {
            return 0.0;
        }

        var interW = ComputeOverlap1D(ax, aw, bx, bw);
        if (interW <= 0.0)
        {
            return 0.0;
        }

        var interH = ComputeOverlap1D(ay, ah, by, bh);
        if (interH <= 0.0)
        {
            return 0.0;
        }

        var inter = interW * interH;
        if (inter <= 0.0 || !double.IsFinite(inter))
        {
            return 0.0;
        }

        var areaA = aw * ah;
        var areaB = bw * bh;
        if (!double.IsFinite(areaA) || !double.IsFinite(areaB))
        {
            return 0.0;
        }

        var maxArea = Math.Max(areaA, areaB);
        var minArea = Math.Min(areaA, areaB);
        var clampedInter = Math.Min(inter, minArea);
        if (maxArea <= 0.0)
        {
            return 0.0;
        }

        // 按 maxArea 归一化交并比，避免大尺寸框 (如 areaA = areaB = 1.44e308) 并集相加溢出为 +Infinity
        var rInter = clampedInter / maxArea;
        var rMin = minArea / maxArea;
        var rUnion = (1.0 - rInter) + rMin;
        if (rUnion <= 0.0 || !double.IsFinite(rUnion))
        {
            return 0.0;
        }

        return Math.Clamp(rInter / rUnion, 0.0, 1.0);
    }

    public static double ComputeOverlap1D(double aStart, double aLength, double bStart, double bLength)
    {
        if (aLength <= 0.0 || bLength <= 0.0)
        {
            return 0.0;
        }

        if (aStart <= bStart)
        {
            var offset = bStart - aStart;
            if (offset >= aLength)
            {
                return 0.0;
            }

            return Math.Max(0.0, Math.Min(aLength - offset, bLength));
        }
        else
        {
            var offset = aStart - bStart;
            if (offset >= bLength)
            {
                return 0.0;
            }

            return Math.Max(0.0, Math.Min(bLength - offset, aLength));
        }
    }

    /// <summary>
    /// 在纯托管双精度域将保留框与被抑制框裁剪至画布与 [-16384, 16384] 交集安全视口内，
    /// 输出 4 条轴对齐裁剪线段与安全文本锚点，彻底杜绝 OpenCV XY_SHIFT=16 定点回绕溢出与负坐标右移伪影。
    /// </summary>
    public static BoxNmsOverlayPlan BuildOverlayPlan(
        int canvasWidth,
        int canvasHeight,
        in BoxNmsNmsOutcome outcome,
        bool showSuppressed)
    {
        if (canvasWidth <= 0 || canvasHeight <= 0)
        {
            return new BoxNmsOverlayPlan(
                Math.Max(0, canvasWidth),
                Math.Max(0, canvasHeight),
                0,
                0,
                -1,
                -1,
                Array.Empty<BoxNmsClippedBox>(),
                Array.Empty<BoxNmsClippedBox>(),
                outcome.KeptCandidates.Count + (showSuppressed ? outcome.SuppressedCandidates.Count : 0));
        }

        var safeMinX = Math.Max(0, -SafeFixedPointDrawLimit);
        var safeMinY = Math.Max(0, -SafeFixedPointDrawLimit);
        var safeMaxX = Math.Min(canvasWidth - 1, SafeFixedPointDrawLimit);
        var safeMaxY = Math.Min(canvasHeight - 1, SafeFixedPointDrawLimit);

        var skipped = 0;
        var suppressedBoxes = showSuppressed
            ? new List<BoxNmsClippedBox>(outcome.SuppressedCandidates.Count)
            : null;

        if (showSuppressed)
        {
            for (var i = 0; i < outcome.SuppressedCandidates.Count; i++)
            {
                if (TryClipCandidateToViewport(
                        outcome.SuppressedCandidates[i],
                        safeMinX,
                        safeMinY,
                        safeMaxX,
                        safeMaxY,
                        isSuppressed: true,
                        tag: "S",
                        out var clipped))
                {
                    suppressedBoxes!.Add(clipped);
                }
                else
                {
                    skipped++;
                }
            }
        }

        var keptBoxes = new List<BoxNmsClippedBox>(outcome.KeptCandidates.Count);
        for (var i = 0; i < outcome.KeptCandidates.Count; i++)
        {
            if (TryClipCandidateToViewport(
                    outcome.KeptCandidates[i],
                    safeMinX,
                    safeMinY,
                    safeMaxX,
                    safeMaxY,
                    isSuppressed: false,
                    tag: "K",
                    out var clipped))
            {
                keptBoxes.Add(clipped);
            }
            else
            {
                skipped++;
            }
        }

        return new BoxNmsOverlayPlan(
            canvasWidth,
            canvasHeight,
            safeMinX,
            safeMinY,
            safeMaxX,
            safeMaxY,
            suppressedBoxes ?? (IReadOnlyList<BoxNmsClippedBox>)Array.Empty<BoxNmsClippedBox>(),
            keptBoxes,
            skipped);
    }

    public static bool TryClipCandidateToViewport(
        in BoxNmsCandidate candidate,
        int safeMinX,
        int safeMinY,
        int safeMaxX,
        int safeMaxY,
        bool isSuppressed,
        string tag,
        out BoxNmsClippedBox clippedBox)
    {
        clippedBox = default;
        if (safeMaxX < safeMinX || safeMaxY < safeMinY)
        {
            return false;
        }

        var x1 = candidate.X;
        var y1 = candidate.Y;
        if (!double.IsFinite(x1) || !double.IsFinite(y1) ||
            !double.IsFinite(candidate.Width) || !double.IsFinite(candidate.Height) ||
            candidate.Width <= 0.0 || candidate.Height <= 0.0)
        {
            return false;
        }

        var x2 = x1 + candidate.Width;
        var y2 = y1 + candidate.Height;
        if (!double.IsFinite(x2) || !double.IsFinite(y2))
        {
            return false;
        }

        // 完全在安全视口外则跳过绘制
        if (x2 < safeMinX || x1 > safeMaxX || y2 < safeMinY || y1 > safeMaxY)
        {
            return false;
        }

        var cx1 = ClampRoundedToInt(x1, safeMinX, safeMaxX);
        var cy1 = ClampRoundedToInt(y1, safeMinY, safeMaxY);
        var cx2 = ClampRoundedToInt(x2, safeMinX, safeMaxX);
        var cy2 = ClampRoundedToInt(y2, safeMinY, safeMaxY);
        if (cx2 <= cx1 || cy2 <= cy1)
        {
            return false;
        }

        var segments = new List<BoxNmsLineSegment>(4);

        // 上边：y = y1, x in [cx1, cx2]
        if (y1 >= safeMinY && y1 <= safeMaxY)
        {
            var ry1 = ClampRoundedToInt(y1, safeMinY, safeMaxY);
            segments.Add(new BoxNmsLineSegment(cx1, ry1, cx2, ry1));
        }

        // 右边：x = x2, y in [cy1, cy2]
        if (x2 >= safeMinX && x2 <= safeMaxX)
        {
            var rx2 = ClampRoundedToInt(x2, safeMinX, safeMaxX);
            segments.Add(new BoxNmsLineSegment(rx2, cy1, rx2, cy2));
        }

        // 下边：y = y2, x in [cx2 -> cx1]
        if (y2 >= safeMinY && y2 <= safeMaxY)
        {
            var ry2 = ClampRoundedToInt(y2, safeMinY, safeMaxY);
            segments.Add(new BoxNmsLineSegment(cx2, ry2, cx1, ry2));
        }

        // 左边：x = x1, y in [cy2 -> cy1]
        if (x1 >= safeMinX && x1 <= safeMaxX)
        {
            var rx1 = ClampRoundedToInt(x1, safeMinX, safeMaxX);
            segments.Add(new BoxNmsLineSegment(rx1, cy2, rx1, cy1));
        }

        // 超大框完全包住整个安全视口时，沿视口内边界绘制交集框，确保预览可见且绝不越出 [-16384, 16384]
        if (segments.Count == 0)
        {
            segments.Add(new BoxNmsLineSegment(cx1, cy1, cx2, cy1));
            segments.Add(new BoxNmsLineSegment(cx2, cy1, cx2, cy2));
            segments.Add(new BoxNmsLineSegment(cx2, cy2, cx1, cy2));
            segments.Add(new BoxNmsLineSegment(cx1, cy2, cx1, cy1));
        }

        var minBaselineY = Math.Min(12, safeMaxY);
        var labelX = cx1;
        var labelY = Math.Clamp(cy1 - 4, minBaselineY, safeMaxY);
        var pct = double.IsFinite(candidate.Score) ? candidate.Score * 100.0 : 0.0;
        var labelText = string.Create(CultureInfo.InvariantCulture, $"{tag}:{candidate.Label} {pct:F0}%");

        clippedBox = new BoxNmsClippedBox(
            segments,
            labelX,
            labelY,
            labelText,
            isSuppressed,
            candidate.OriginalIndex);
        return true;
    }

    public static bool IsSupportedImageLayout(
        string depthName,
        int channels,
        out string failureCode,
        out string error)
    {
        if (depthName is not (DepthCv8U or DepthCv16U or DepthCv32F))
        {
            failureCode = FailureCodeDepthUnsupported;
            error = $"{FailureCodeDepthUnsupported}: BoxNms supports CV_8U, CV_16U, and CV_32F inputs, but received '{depthName}'.";
            return false;
        }

        if (channels is not (1 or 3 or 4))
        {
            failureCode = FailureCodeChannelsUnsupported;
            error = $"{FailureCodeChannelsUnsupported}: BoxNms supports 1, 3, or 4 channels, but received {channels} channels.";
            return false;
        }

        failureCode = string.Empty;
        error = string.Empty;
        return true;
    }

    public static bool TryGetOptionalInputEntry(
        IReadOnlyDictionary<string, object>? inputs,
        string portName,
        out bool hasEntry,
        out string matchedKey,
        out object? value,
        out string error)
    {
        hasEntry = false;
        matchedKey = portName;
        value = null;
        error = string.Empty;

        if (inputs is null)
        {
            return true;
        }

        var matchCount = 0;
        foreach (var pair in inputs)
        {
            if (string.Equals(pair.Key, portName, StringComparison.OrdinalIgnoreCase))
            {
                matchCount++;
                matchedKey = pair.Key;
                value = pair.Value;
            }
        }

        if (matchCount > 1)
        {
            error = $"Ambiguous duplicate input keys for port '{portName}'.";
            return false;
        }

        hasEntry = matchCount == 1;
        return true;
    }

    public static bool TryParseDetectionList(
        object? rawPayload,
        out List<BoxNmsInputBox> boxes,
        out string error) =>
        TryParseDetectionListCore(rawPayload, depth: 0, out boxes, out error);

    private static bool TryParseDetectionListCore(
        object? rawPayload,
        int depth,
        out List<BoxNmsInputBox> boxes,
        out string error)
    {
        boxes = new List<BoxNmsInputBox>();
        if (depth > 3)
        {
            error = "Detections wrapper nesting depth exceeded limit.";
            return false;
        }

        if (IsNullPayload(rawPayload))
        {
            error = "Detections payload is null.";
            return false;
        }

        switch (rawPayload)
        {
            case DetectionList detectionList:
                if (detectionList.Detections is null)
                {
                    error = "DetectionList.Detections collection cannot be null.";
                    return false;
                }

                return TryPopulateFromTypedDetections(detectionList.Detections, boxes, out error);

            case IEnumerable<DetectionResult> typedSequence:
                return TryPopulateFromTypedDetections(typedSequence, boxes, out error);

            case string rawJson:
            {
                if (string.IsNullOrWhiteSpace(rawJson))
                {
                    error = "Detections JSON string cannot be empty.";
                    return false;
                }

                var trimmed = rawJson.Trim();
                if (trimmed[0] is not ('[' or '{'))
                {
                    error = "Detections string input must be a valid JSON array or wrapper object.";
                    return false;
                }

                try
                {
                    using var doc = JsonDocument.Parse(trimmed);
                    return TryParseJsonDetections(doc.RootElement, depth + 1, boxes, out error);
                }
                catch (JsonException ex)
                {
                    error = $"Malformed Detections JSON: {ex.Message}";
                    return false;
                }
            }

            case JsonElement jsonElement:
                return TryParseJsonDetections(jsonElement, depth + 1, boxes, out error);

            case IReadOnlyDictionary<string, object> roDict:
                if (TryFindNestedCollectionInGenericDict(roDict, out var nestedFromRo))
                {
                    return TryParseDetectionListCore(nestedFromRo, depth + 1, out boxes, out error);
                }

                error = "Dictionary payload on 'Detections' must contain a nested detections collection.";
                return false;

            case IDictionary<string, object> genericDict:
                if (TryFindNestedCollectionInGenericDict(genericDict, out var nestedFromGeneric))
                {
                    return TryParseDetectionListCore(nestedFromGeneric, depth + 1, out boxes, out error);
                }

                error = "Dictionary payload on 'Detections' must contain a nested detections collection.";
                return false;

            case IDictionary legacyDict:
                if (TryFindNestedCollectionInLegacyDict(legacyDict, out var nestedFromLegacy))
                {
                    return TryParseDetectionListCore(nestedFromLegacy, depth + 1, out boxes, out error);
                }

                error = "Dictionary payload on 'Detections' must contain a nested detections collection.";
                return false;

            case IEnumerable enumerable:
            {
                var index = 0;
                foreach (var item in enumerable)
                {
                    if (index >= MaxInputDetections)
                    {
                        error = $"Detections count exceeds maximum supported limit ({MaxInputDetections}).";
                        return false;
                    }

                    if (!TryParseDetectionItem(item, index, out var parsedBox, out error))
                    {
                        return false;
                    }

                    boxes.Add(parsedBox);
                    index++;
                }

                error = string.Empty;
                return true;
            }

            default:
                error = $"Unsupported Detections payload type '{rawPayload!.GetType().Name}'.";
                return false;
        }
    }

    private static bool TryParseJsonDetections(
        JsonElement element,
        int depth,
        List<BoxNmsInputBox> boxes,
        out string error)
    {
        if (depth > 4)
        {
            error = "Detections JSON wrapper nesting depth exceeded limit.";
            return false;
        }

        if (element.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var item in element.EnumerateArray())
            {
                if (index >= MaxInputDetections)
                {
                    error = $"Detections count exceeds maximum supported limit ({MaxInputDetections}).";
                    return false;
                }

                if (!TryParseJsonDetectionObject(item, index, out var box, out error))
                {
                    return false;
                }

                boxes.Add(box);
                index++;
            }

            error = string.Empty;
            return true;
        }

        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var key in NestedDetectionCollectionKeys)
            {
                if (TryGetJsonPropertyIgnoreCase(element, key, out var nestedProp) &&
                    nestedProp.ValueKind == JsonValueKind.Array)
                {
                    return TryParseJsonDetections(nestedProp, depth + 1, boxes, out error);
                }
            }
        }

        error = "Detections JSON payload must be a JSON array or an object containing a 'Detections' array.";
        return false;
    }

    private static bool TryPopulateFromTypedDetections(
        IEnumerable<DetectionResult> detections,
        List<BoxNmsInputBox> target,
        out string error)
    {
        var index = 0;
        foreach (var det in detections)
        {
            if (index >= MaxInputDetections)
            {
                error = $"Detections count exceeds maximum supported limit ({MaxInputDetections}).";
                return false;
            }

            if (det is null)
            {
                error = $"Detection item at index {index} cannot be null.";
                return false;
            }

            var box = new BoxNmsInputBox(
                det.Label ?? string.Empty,
                det.Confidence,
                det.X,
                det.Y,
                det.Width,
                det.Height,
                index,
                det);

            if (!ValidateInputBoxGeometryAndScore(in box, index, out _, out error))
            {
                return false;
            }

            target.Add(box);
            index++;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryParseDetectionItem(
        object? item,
        int index,
        out BoxNmsInputBox box,
        out string error)
    {
        box = default;
        if (IsNullPayload(item))
        {
            error = $"Detection item at index {index} cannot be null.";
            return false;
        }

        switch (item)
        {
            case BoxNmsInputBox existingBox:
                box = existingBox with { OriginalIndex = index };
                return ValidateInputBoxGeometryAndScore(in box, index, out _, out error);

            case DetectionResult det:
                box = new BoxNmsInputBox(
                    det.Label ?? string.Empty,
                    det.Confidence,
                    det.X,
                    det.Y,
                    det.Width,
                    det.Height,
                    index,
                    det);
                return ValidateInputBoxGeometryAndScore(in box, index, out _, out error);

            case JsonElement jsonItem:
                return TryParseJsonDetectionObject(jsonItem, index, out box, out error);

            case IReadOnlyDictionary<string, object> roDict:
                return TryParseDictionaryDetection(EnumerateGenericPairs(roDict), index, out box, out error);

            case IDictionary<string, object> dict:
                return TryParseDictionaryDetection(EnumerateGenericPairs(dict), index, out box, out error);

            case IDictionary legacyDict:
                return TryParseDictionaryDetection(EnumerateLegacyPairs(legacyDict), index, out box, out error);

            default:
                error = $"Unsupported detection item type '{item!.GetType().Name}' at index {index}.";
                return false;
        }
    }

    private static bool TryParseJsonDetectionObject(
        JsonElement item,
        int index,
        out BoxNmsInputBox box,
        out string error)
    {
        box = default;
        if (item.ValueKind != JsonValueKind.Object)
        {
            error = $"JSON detection item at index {index} must be an object.";
            return false;
        }

        var pairs = new List<KeyValuePair<string, object?>>();
        foreach (var prop in item.EnumerateObject())
        {
            pairs.Add(new KeyValuePair<string, object?>(prop.Name, prop.Value));
        }

        return TryParseDictionaryDetection(pairs, index, out box, out error);
    }

    private static bool TryParseDictionaryDetection(
        IEnumerable<KeyValuePair<string, object?>> entries,
        int index,
        out BoxNmsInputBox box,
        out string error)
    {
        box = default;
        var map = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Key))
            {
                continue;
            }

            if (!map.TryAdd(entry.Key, entry.Value))
            {
                error = $"Detection item at index {index} contains duplicate key '{entry.Key}'.";
                return false;
            }
        }

        if (!TryReadRequiredDoubleField(map, "X", "Left", index, out var x, out error) ||
            !TryReadRequiredDoubleField(map, "Y", "Top", index, out var y, out error) ||
            !TryReadRequiredDoubleField(map, "Width", null, index, out var width, out error) ||
            !TryReadRequiredDoubleField(map, "Height", null, index, out var height, out error) ||
            !TryReadRequiredDoubleField(map, "Confidence", "Score", index, out var score, out error))
        {
            return false;
        }

        if (!TryReadOptionalLabelField(map, index, out var label, out error))
        {
            return false;
        }

        box = new BoxNmsInputBox(label, score, x, y, width, height, index, SourceInstance: null);
        return ValidateInputBoxGeometryAndScore(in box, index, out _, out error);
    }

    private static bool TryReadRequiredDoubleField(
        Dictionary<string, object?> map,
        string primaryKey,
        string? aliasKey,
        int index,
        out double value,
        out string error)
    {
        value = double.NaN;
        var hasPrimary = map.TryGetValue(primaryKey, out var rawPrimary);
        var hasAlias = aliasKey is not null && map.TryGetValue(aliasKey, out var rawAlias);
        if (!hasPrimary && !hasAlias)
        {
            error = aliasKey is null
                ? $"Detection item at index {index} is missing required field '{primaryKey}'."
                : $"Detection item at index {index} is missing required field '{primaryKey}' (or '{aliasKey}').";
            return false;
        }

        var chosenKey = hasPrimary ? primaryKey : aliasKey!;
        var chosenRaw = hasPrimary ? rawPrimary : map[chosenKey];
        if (!TryConvertStrictFiniteDouble(chosenRaw, out value))
        {
            error = $"Detection item at index {index} has invalid or non-finite '{chosenKey}'.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryReadOptionalLabelField(
        Dictionary<string, object?> map,
        int index,
        out string label,
        out string error)
    {
        var hasLabel = map.TryGetValue("Label", out var rawLabel);
        if (!hasLabel && map.TryGetValue("ClassName", out var rawClass))
        {
            hasLabel = true;
            rawLabel = rawClass;
        }

        if (!hasLabel || IsNullPayload(rawLabel))
        {
            label = "object";
            error = string.Empty;
            return true;
        }

        switch (rawLabel)
        {
            case string s:
                label = s;
                error = string.Empty;
                return true;
            case int i:
                label = i.ToString(CultureInfo.InvariantCulture);
                error = string.Empty;
                return true;
            case long l:
                label = l.ToString(CultureInfo.InvariantCulture);
                error = string.Empty;
                return true;
            case short s16:
                label = s16.ToString(CultureInfo.InvariantCulture);
                error = string.Empty;
                return true;
            case ushort u16:
                label = u16.ToString(CultureInfo.InvariantCulture);
                error = string.Empty;
                return true;
            case byte u8:
                label = u8.ToString(CultureInfo.InvariantCulture);
                error = string.Empty;
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je:
                label = je.GetString() ?? string.Empty;
                error = string.Empty;
                return true;
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetInt64(out var jl):
                label = jl.ToString(CultureInfo.InvariantCulture);
                error = string.Empty;
                return true;
            default:
                label = string.Empty;
                error = $"Detection item at index {index} has invalid 'Label' type.";
                return false;
        }
    }

    private static bool ValidateInputBoxGeometryAndScore(
        in BoxNmsInputBox box,
        int index,
        out double area,
        out string error)
    {
        area = 0.0;

        if (!double.IsFinite(box.Score))
        {
            error = $"Detection item at index {index} has non-finite Confidence/Score.";
            return false;
        }

        if (!double.IsFinite(box.X) || !double.IsFinite(box.Y))
        {
            error = $"Detection item at index {index} has non-finite X or Y coordinates.";
            return false;
        }

        if (!double.IsFinite(box.Width) || !double.IsFinite(box.Height))
        {
            error = $"Detection item at index {index} has non-finite Width or Height.";
            return false;
        }

        if (box.Width < 0.0 || box.Height < 0.0)
        {
            error = $"Detection item at index {index} has negative dimensions (Width={box.Width}, Height={box.Height}).";
            return false;
        }

        if (!double.IsFinite(box.X + box.Width) || !double.IsFinite(box.Y + box.Height))
        {
            error = $"Detection item at index {index} bounding-box extent overflows double precision.";
            return false;
        }

        area = box.Width * box.Height;
        if (!double.IsFinite(area))
        {
            error = $"Detection item at index {index} area overflows double precision.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    public static bool TryReadStrictDoubleParam(
        Operator @operator,
        string paramName,
        double defaultValue,
        out double value)
    {
        var raw = FindRawParameterValue(@operator, paramName);
        if (IsNullPayload(raw))
        {
            value = defaultValue;
            return true;
        }

        return TryConvertStrictFiniteDouble(raw, out value);
    }

    public static bool TryReadStrictIntParam(
        Operator @operator,
        string paramName,
        int defaultValue,
        out int value)
    {
        var raw = FindRawParameterValue(@operator, paramName);
        if (IsNullPayload(raw))
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case bool:
                value = default;
                return false;
            case int i:
                value = i;
                return true;
            case short s16:
                value = s16;
                return true;
            case ushort u16:
                value = u16;
                return true;
            case byte u8:
                value = u8;
                return true;
            case sbyte s8:
                value = s8;
                return true;
            case long l when l is >= int.MinValue and <= int.MaxValue:
                value = (int)l;
                return true;
            case double d when TryConvertExactIntegralDouble(d, out var di):
                value = di;
                return true;
            case float f when TryConvertExactIntegralDouble(f, out var fi):
                value = fi;
                return true;
            case decimal dec when decimal.Truncate(dec) == dec && dec is >= int.MinValue and <= int.MaxValue:
                value = (int)dec;
                return true;
            case string s when !string.IsNullOrWhiteSpace(s) && TryParseStrictIntegralString(s, out var si):
                value = si;
                return true;
            case JsonElement { ValueKind: JsonValueKind.Number } je:
                if (je.TryGetInt32(out var ji))
                {
                    value = ji;
                    return true;
                }

                if (je.TryGetDouble(out var jd) && TryConvertExactIntegralDouble(jd, out var jdi))
                {
                    value = jdi;
                    return true;
                }

                value = default;
                return false;
            case JsonElement { ValueKind: JsonValueKind.String } je when
                je.GetString() is { } js &&
                !string.IsNullOrWhiteSpace(js) &&
                TryParseStrictIntegralString(js, out var jsi):
                value = jsi;
                return true;
            default:
                value = default;
                return false;
        }
    }

    public static bool TryReadStrictBoolParam(
        Operator @operator,
        string paramName,
        bool defaultValue,
        out bool value)
    {
        var raw = FindRawParameterValue(@operator, paramName);
        if (IsNullPayload(raw))
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case bool b:
                value = b;
                return true;
            case string s when !string.IsNullOrWhiteSpace(s) && bool.TryParse(s.Trim(), out var parsed):
                value = parsed;
                return true;
            case JsonElement { ValueKind: JsonValueKind.True }:
                value = true;
                return true;
            case JsonElement { ValueKind: JsonValueKind.False }:
                value = false;
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je when
                je.GetString() is { } js &&
                !string.IsNullOrWhiteSpace(js) &&
                bool.TryParse(js.Trim(), out var jParsed):
                value = jParsed;
                return true;
            default:
                value = default;
                return false;
        }
    }

    public static bool TryConvertStrictFiniteDouble(object? raw, out double value)
    {
        const NumberStyles styles = NumberStyles.Float;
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
            case short s16:
                value = s16;
                return true;
            case ushort u16:
                value = u16;
                return true;
            case byte u8:
                value = u8;
                return true;
            case sbyte s8:
                value = s8;
                return true;
            case uint u32:
                value = u32;
                return true;
            case ulong u64:
                value = u64;
                return true;
            case decimal dec:
                value = (double)dec;
                return double.IsFinite(value);
            case string s when !string.IsNullOrWhiteSpace(s) &&
                               double.TryParse(s.Trim(), styles, CultureInfo.InvariantCulture, out var parsed):
                value = parsed;
                return double.IsFinite(parsed);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd):
                value = jd;
                return double.IsFinite(jd);
            case JsonElement { ValueKind: JsonValueKind.String } je when
                je.GetString() is { } js &&
                !string.IsNullOrWhiteSpace(js) &&
                double.TryParse(js.Trim(), styles, CultureInfo.InvariantCulture, out var jsd):
                value = jsd;
                return double.IsFinite(jsd);
            default:
                value = double.NaN;
                return false;
        }
    }

    private static Dictionary<string, object> CreateDiagnostics(
        in BoxNmsParameters parameters,
        in BoxNmsNmsOutcome outcome,
        DetectionList keptDetections,
        DetectionList suppressedDetections)
    {
        return new Dictionary<string, object>
        {
            ["InputCount"] = outcome.InputCount,
            ["DegenerateFilteredCount"] = outcome.DegenerateFilteredCount,
            ["BelowScoreFilteredCount"] = outcome.BelowScoreFilteredCount,
            ["CandidateCount"] = outcome.CandidateCount,
            ["KeptCount"] = keptDetections.Count,
            ["SuppressedCount"] = suppressedDetections.Count,
            ["IouSuppressedCount"] = outcome.IouSuppressedCount,
            ["MaxDetectionsTrimmedCount"] = outcome.MaxDetectionsTrimmedCount,
            ["ClassGroupCount"] = outcome.ClassGroupCount,
            ["ClassAgnostic"] = parameters.ClassAgnostic,
            ["IouThreshold"] = parameters.IouThreshold,
            ["ScoreThreshold"] = parameters.ScoreThreshold,
            ["MaxDetections"] = parameters.MaxDetections,
            ["KeptDetections"] = keptDetections,
            ["SuppressedDetections"] = suppressedDetections
        };
    }

    private static int ClampRoundedToInt(double coordinate, int minValue, int maxValue)
    {
        if (coordinate <= minValue)
        {
            return minValue;
        }

        if (coordinate >= maxValue)
        {
            return maxValue;
        }

        var rounded = Math.Round(coordinate, MidpointRounding.AwayFromZero);
        if (rounded <= minValue)
        {
            return minValue;
        }

        if (rounded >= maxValue)
        {
            return maxValue;
        }

        return (int)rounded;
    }

    private static bool TryConvertExactIntegralDouble(double candidate, out int result)
    {
        if (double.IsFinite(candidate) &&
            candidate == Math.Truncate(candidate) &&
            candidate is >= int.MinValue and <= int.MaxValue)
        {
            result = (int)candidate;
            return true;
        }

        result = default;
        return false;
    }

    private static bool TryParseStrictIntegralString(string raw, out int result)
    {
        var trimmed = raw.Trim();
        if (int.TryParse(trimmed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out result))
        {
            return true;
        }

        if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var asDouble) &&
            TryConvertExactIntegralDouble(asDouble, out result))
        {
            return true;
        }

        result = default;
        return false;
    }

    private static bool IsNullPayload(object? raw) =>
        raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };

    private static object? FindRawParameterValue(Operator @operator, string paramName) =>
        @operator.Parameters.FirstOrDefault(p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase))?.Value;

    private static bool TryFindNestedCollectionInGenericDict<TValue>(
        IEnumerable<KeyValuePair<string, TValue>> dictionary,
        out object? nested)
    {
        foreach (var targetKey in NestedDetectionCollectionKeys)
        {
            foreach (var pair in dictionary)
            {
                if (string.Equals(pair.Key, targetKey, StringComparison.OrdinalIgnoreCase) &&
                    pair.Value is not null)
                {
                    nested = pair.Value;
                    return true;
                }
            }
        }

        nested = null;
        return false;
    }

    private static bool TryFindNestedCollectionInLegacyDict(IDictionary dictionary, out object? nested)
    {
        foreach (var targetKey in NestedDetectionCollectionKeys)
        {
            foreach (DictionaryEntry entry in dictionary)
            {
                if (entry.Key is not null &&
                    string.Equals(entry.Key.ToString(), targetKey, StringComparison.OrdinalIgnoreCase) &&
                    entry.Value is not null)
                {
                    nested = entry.Value;
                    return true;
                }
            }
        }

        nested = null;
        return false;
    }

    private static bool TryGetJsonPropertyIgnoreCase(
        JsonElement obj,
        string propertyName,
        out JsonElement value)
    {
        if (obj.TryGetProperty(propertyName, out value))
        {
            return true;
        }

        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static IEnumerable<KeyValuePair<string, object?>> EnumerateGenericPairs<TValue>(
        IEnumerable<KeyValuePair<string, TValue>> source)
    {
        foreach (var pair in source)
        {
            yield return new KeyValuePair<string, object?>(pair.Key, pair.Value);
        }
    }

    private static IEnumerable<KeyValuePair<string, object?>> EnumerateLegacyPairs(IDictionary source)
    {
        foreach (DictionaryEntry entry in source)
        {
            if (entry.Key is not null)
            {
                yield return new KeyValuePair<string, object?>(entry.Key.ToString() ?? string.Empty, entry.Value);
            }
        }
    }
}

public sealed class BoxNmsImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllowedDepths =
        [BoxNmsCore.DepthCv8U, BoxNmsCore.DepthCv16U, BoxNmsCore.DepthCv32F];

    private static readonly string[] RejectedDepths =
        ["CV_8S", "CV_16S", "CV_32S", "CV_64F"];

    private static readonly string[] FallbackImagePorts =
        ["Image", "SourceImage"];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var ports = imageInputPorts is { Count: > 0 } ? imageInputPorts : FallbackImagePorts;
        var variants = BuildStandardVisualizationVariants();

        return ports.Select(port => new ImageInputContract(
            port,
            AllowedDepths,
            [1, 3, 4],
            [BoxNmsCore.DepthCv8U],
            "Exact support is declared for optional CV_8U, CV_16U, and CV_32F grayscale (C1), BGR (C3), and BGRA (C4) visualization background images.",
            "CV_8UC3 clones directly; CV_8U C1/C4 convert via GRAY2BGR/BGRA2BGR; CV_16U and CV_32F convert to single-channel grayscale and apply per-frame affine intensity range scaling to [0, 255] before GRAY2BGR canvas conversion via OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas.",
            "Optional visualization Image output is always CV_8UC3; NMS suppression runs purely on double-precision bounding-box coordinates independent of image depth.",
            "Bounding-box IoU and area ordering execute in IEEE-754 double precision; optional visualization canvas maps source intensity domain affinely to 8-bit BGR (constant frames map to 0).",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            BoxNmsCore.FailureCodeDepthUnsupported,
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }

    private static IReadOnlyList<ImageContractVariant> BuildStandardVisualizationVariants()
    {
        var variants = new List<ImageContractVariant>(28);

        foreach (var depth in AllowedDepths)
        {
            foreach (var ch in new[] { 1, 3, 4 })
            {
                var isDirectBgr8 = depth == BoxNmsCore.DepthCv8U && ch == 3;
                variants.Add(new ImageContractVariant(
                    "Default",
                    depth,
                    ch,
                    "Verified optional CV_8U, CV_16U, and CV_32F 1/3/4-channel visualization background input for BoxNms overlay rendering.",
                    ImageContractAdmission.Allowed,
                    isDirectBgr8
                        ? ImageContractVerification.VerifiedSupport
                        : ImageContractVerification.VerifiedConversion,
                    isDirectBgr8
                        ? "CV_8UC3 background image is cloned directly as the 8-bit BGR overlay canvas."
                        : "CV_8U C1/C4 convert via GRAY2BGR/BGRA2BGR; CV_16U and CV_32F convert to single-channel grayscale and apply per-frame affine intensity range scaling to [0, 255] before GRAY2BGR conversion.",
                    "Optional visualization Image output is always CV_8UC3 with viewport-clipped detection boxes.",
                    "NMS suppression uses IEEE-754 double-precision box coordinates; visualization canvas maps source intensity range affinely to 8-bit BGR.",
                    depth == BoxNmsCore.DepthCv32F
                        ? ImageContractInputValuePolicy.RejectNonFinite
                        : ImageContractInputValuePolicy.Any,
                    depth == BoxNmsCore.DepthCv32F
                        ? BoxNmsCore.FailureCodeNonFiniteInput
                        : BoxNmsCore.FailureCodeDepthUnsupported,
                    "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }

            variants.Add(CreateRejected(
                depth,
                2,
                "Unsupported 2-channel image layout; BoxNms visualization requires 1-channel grayscale, 3-channel BGR, or 4-channel BGRA.",
                BoxNmsCore.FailureCodeChannelsUnsupported));
        }

        foreach (var depth in RejectedDepths)
        {
            foreach (var ch in new[] { 1, 2, 3, 4 })
            {
                variants.Add(CreateRejected(
                    depth,
                    ch,
                    "Signed integer and 64-bit floating-point bit depths are outside the verified visualization canvas contract for BoxNms.",
                    BoxNmsCore.FailureCodeDepthUnsupported));
            }
        }

        return variants;
    }

    private static ImageContractVariant CreateRejected(
        string depth,
        int channels,
        string condition,
        string failureCode) =>
        new(
            "Default",
            depth,
            channels,
            condition,
            ImageContractAdmission.Rejected,
            ImageContractVerification.VerifiedRejection,
            "None",
            "No output; rejected before NMS overlay rendering.",
            "Not applicable.",
            ImageContractInputValuePolicy.Any,
            failureCode,
            "E2_OPERATOR_AND_PACKAGE_TESTS");
}
