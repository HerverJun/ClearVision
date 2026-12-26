using System.Collections;
using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

public readonly record struct DetectionSequenceJudgePoint2D(double X, double Y)
{
    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y);
}

public sealed record DetectionSequenceJudgeHomography(double[] Coefficients, string Source)
{
    public static readonly DetectionSequenceJudgeHomography Empty = new(Array.Empty<double>(), "None");
    public bool IsValid => Coefficients.Length == 9;
}

public sealed record DetectionSequenceJudgeOptions(
    IReadOnlyList<string> ExpectedLabels,
    string SortBy,
    string Direction,
    string GroupingMode,
    int ExpectedCount,
    double MinConfidence,
    bool AllowMissing,
    bool AllowDuplicate,
    double RowTolerance,
    double SlotTolerance,
    string ExpectedSlots,
    string PerspectiveSrcPointsJson,
    string PerspectiveDstPointsJson);

public sealed record DetectionSequenceJudgeExecutionResult(
    bool IsSuccess,
    string? ErrorMessage,
    bool IsMatch,
    List<string> ActualOrder,
    int Count,
    List<string> MissingLabels,
    List<string> DuplicateLabels,
    List<DetectionResult> SortedDetections,
    List<Dictionary<string, object>> Assignment,
    List<DetectionResult> UnassignedDetections,
    double[] SlotDistances,
    List<string> ExpectedLabels,
    int ExpectedCount,
    double RequiredMinConfidence,
    int RowCount,
    bool PerspectiveApplied,
    Dictionary<string, object> Diagnostics,
    string Message)
{
    public static DetectionSequenceJudgeExecutionResult Failure(string errorMessage) =>
        new(
            IsSuccess: false,
            ErrorMessage: errorMessage,
            IsMatch: false,
            ActualOrder: new List<string>(),
            Count: 0,
            MissingLabels: new List<string>(),
            DuplicateLabels: new List<string>(),
            SortedDetections: new List<DetectionResult>(),
            Assignment: new List<Dictionary<string, object>>(),
            UnassignedDetections: new List<DetectionResult>(),
            SlotDistances: Array.Empty<double>(),
            ExpectedLabels: new List<string>(),
            ExpectedCount: 0,
            RequiredMinConfidence: 0.0,
            RowCount: 0,
            PerspectiveApplied: false,
            Diagnostics: new Dictionary<string, object>(),
            Message: errorMessage);
}

public static class DetectionSequenceJudgeCore
{
    public static readonly string[] ValidSortBy =
    {
        "CenterX",
        "CenterY",
        "TopY",
        "Confidence",
        "Area"
    };

    public static readonly string[] ValidDirection =
    {
        "Ascending",
        "Descending",
        "LeftToRight",
        "RightToLeft",
        "TopToBottom",
        "BottomToTop"
    };

    public static readonly string[] ValidGroupingModes =
    {
        "SingleRow",
        "RowCluster",
        "SlotAssignment",
        "Auto"
    };

    private const double MinCoordinateNormEpsilon = 1e-12;
    private const double MinHomographyDenominatorMargin = 1e-7;
    private const double MinQuadAreaRatio = 1e-6;
    private const double MinPointDistanceEpsilon = 1e-6;
    private const double MinJacobianDeterminantEpsilon = 1e-12;

    public static bool TryValidateAndParseParameters(
        Operator @operator,
        out DetectionSequenceJudgeOptions? options,
        out string? error,
        bool hasSlotPointsPort = false,
        bool hasPerspectiveSrcPort = false,
        bool hasPerspectiveDstPort = false)
    {
        options = null;
        error = null;

        if (@operator == null)
        {
            error = "Operator instance is required.";
            return false;
        }

        var paramMap = new Dictionary<string, Parameter>(StringComparer.OrdinalIgnoreCase);
        if (@operator.Parameters != null)
        {
            foreach (var param in @operator.Parameters)
            {
                if (param == null || string.IsNullOrWhiteSpace(param.Name))
                {
                    continue;
                }

                var key = param.Name.Trim();
                if (!paramMap.TryAdd(key, param))
                {
                    error = $"Duplicate parameter detected: '{key}'.";
                    return false;
                }
            }
        }

        if (!TryReadStringParam(paramMap, "ExpectedLabels", string.Empty, out var rawExpectedLabels, out error) ||
            !TryReadStringParam(paramMap, "Direction", "Ascending", out var rawDirection, out error) ||
            !TryReadStringParam(paramMap, "GroupingMode", "SingleRow", out var rawGroupingMode, out error))
        {
            return false;
        }

        var groupingModeTrimmed = rawGroupingMode.Trim();
        if (!ValidGroupingModes.Contains(groupingModeTrimmed, StringComparer.OrdinalIgnoreCase))
        {
            error = $"GroupingMode must be one of: {string.Join(", ", ValidGroupingModes)}";
            return false;
        }

        var groupingMode = NormalizeGroupingMode(groupingModeTrimmed);

        // Physically isolate SortBy when GroupingMode == SlotAssignment (matches OperatorParameterRule IgnoredWhenAll).
        var normalizedSortBy = "CenterX";
        if (!string.Equals(groupingMode, "SlotAssignment", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryReadStringParam(paramMap, "SortBy", "CenterX", out var rawSortBy, out error))
            {
                return false;
            }

            var sortByTrimmed = rawSortBy.Trim();
            if (!ValidSortBy.Contains(sortByTrimmed, StringComparer.OrdinalIgnoreCase))
            {
                error = $"SortBy must be one of: {string.Join(", ", ValidSortBy)}";
                return false;
            }

            normalizedSortBy = NormalizeSortField(sortByTrimmed);
        }

        var directionTrimmed = rawDirection.Trim();
        if (!ValidDirection.Contains(directionTrimmed, StringComparer.OrdinalIgnoreCase))
        {
            error = $"Direction must be one of: {string.Join(", ", ValidDirection)}";
            return false;
        }

        if (!TryReadIntParam(paramMap, "ExpectedCount", 0, 0, 256, out var expectedCount, out error) ||
            !TryReadDoubleParam(paramMap, "MinConfidence", 0.0, 0.0, 1.0, out var minConfidence, out error) ||
            !TryReadBoolParam(paramMap, "AllowMissing", false, out var allowMissing, out error) ||
            !TryReadBoolParam(paramMap, "AllowDuplicate", false, out var allowDuplicate, out error))
        {
            return false;
        }

        // Physically isolate inactive grouping-mode parameters during validation.
        var rowTolerance = 0.0;
        if (!string.Equals(groupingMode, "SingleRow", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryReadDoubleParam(paramMap, "RowTolerance", 0.0, 0.0, 5000.0, out rowTolerance, out error))
            {
                return false;
            }
        }

        var slotTolerance = 0.0;
        var expectedSlots = string.Empty;
        var slotParamsActive = groupingMode is "SlotAssignment" or "Auto";
        if (slotParamsActive)
        {
            if (!TryReadDoubleParam(paramMap, "SlotTolerance", 0.0, 0.0, 5000.0, out slotTolerance, out error))
            {
                return false;
            }

            if (!hasSlotPointsPort)
            {
                if (!TryReadStringParam(paramMap, "ExpectedSlots", string.Empty, out expectedSlots, out error))
                {
                    return false;
                }

                if (!string.IsNullOrWhiteSpace(expectedSlots) &&
                    !TryParsePointString(expectedSlots, out _))
                {
                    error = "ExpectedSlots must be a JSON array or shorthand x:y;x:y list.";
                    return false;
                }
            }
        }

        // Perspective fallback parameters carry SatisfiedByInputPorts = ["PerspectiveSrcPoints"] / ["PerspectiveDstPoints"].
        // Static validation must NOT fail when only one JSON side is configured (the counterpart may be connected via input port).
        var srcPointsJson = string.Empty;
        var dstPointsJson = string.Empty;
        List<DetectionSequenceJudgePoint2D>? staticSrcPoints = null;
        List<DetectionSequenceJudgePoint2D>? staticDstPoints = null;

        if (!hasPerspectiveSrcPort)
        {
            if (!TryReadStringParam(paramMap, "PerspectiveSrcPointsJson", string.Empty, out srcPointsJson, out error))
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(srcPointsJson))
            {
                if (!TryParsePointString(srcPointsJson, out staticSrcPoints))
                {
                    error = "PerspectiveSrcPointsJson contains invalid point data; each point must provide numeric x and y.";
                    return false;
                }

                if (staticSrcPoints.Count != 4 || !ValidateConvexQuad(staticSrcPoints, "PerspectiveSrcPointsJson", out error))
                {
                    error ??= "PerspectiveSrcPointsJson must contain exactly 4 non-degenerate convex points.";
                    return false;
                }
            }
        }

        if (!hasPerspectiveDstPort)
        {
            if (!TryReadStringParam(paramMap, "PerspectiveDstPointsJson", string.Empty, out dstPointsJson, out error))
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(dstPointsJson))
            {
                if (!TryParsePointString(dstPointsJson, out staticDstPoints))
                {
                    error = "PerspectiveDstPointsJson contains invalid point data; each point must provide numeric x and y.";
                    return false;
                }

                if (staticDstPoints.Count != 4 || !ValidateConvexQuad(staticDstPoints, "PerspectiveDstPointsJson", out error))
                {
                    error ??= "PerspectiveDstPointsJson must contain exactly 4 non-degenerate convex points.";
                    return false;
                }
            }
        }

        if (staticSrcPoints is not null && staticDstPoints is not null)
        {
            if (!TryComputeHomography(staticSrcPoints, staticDstPoints, out _, out var homographyError))
            {
                error = homographyError ?? "Perspective source/destination points must be provided in pairs and contain 4 non-degenerate convex points.";
                return false;
            }
        }

        options = new DetectionSequenceJudgeOptions(
            ExpectedLabels: ParseLabels(rawExpectedLabels),
            SortBy: normalizedSortBy,
            Direction: NormalizeDirection(directionTrimmed),
            GroupingMode: groupingMode,
            ExpectedCount: expectedCount,
            MinConfidence: minConfidence,
            AllowMissing: allowMissing,
            AllowDuplicate: allowDuplicate,
            RowTolerance: rowTolerance,
            SlotTolerance: slotTolerance,
            ExpectedSlots: slotParamsActive && !hasSlotPointsPort ? expectedSlots : string.Empty,
            PerspectiveSrcPointsJson: hasPerspectiveSrcPort ? string.Empty : srcPointsJson,
            PerspectiveDstPointsJson: hasPerspectiveDstPort ? string.Empty : dstPointsJson);

        return true;
    }

    public static DetectionSequenceJudgeExecutionResult Evaluate(
        DetectionSequenceJudgeOptions options,
        IReadOnlyList<DetectionResult> rawDetections,
        IReadOnlyList<DetectionSequenceJudgePoint2D> resolvedSlotPoints,
        DetectionSequenceJudgeHomography perspective)
    {
        // Validate detection geometry and confidence are finite and non-negative dimensions.
        var validatedDetections = new List<DetectionResult>(rawDetections.Count);
        for (var i = 0; i < rawDetections.Count; i++)
        {
            var d = rawDetections[i];
            if (d == null)
            {
                return DetectionSequenceJudgeExecutionResult.Failure($"Detection at index {i} is null.");
            }

            if (!double.IsFinite(d.X) || !double.IsFinite(d.Y) ||
                !double.IsFinite(d.Width) || !double.IsFinite(d.Height) ||
                !double.IsFinite(d.Confidence))
            {
                return DetectionSequenceJudgeExecutionResult.Failure($"Detection at index {i} contains non-finite coordinates or confidence.");
            }

            if (d.Width < 0f || d.Height < 0f)
            {
                return DetectionSequenceJudgeExecutionResult.Failure($"Detection at index {i} has negative width or height.");
            }

            validatedDetections.Add(CloneDetection(d));
        }

        var filteredDetections = validatedDetections
            .Where(detection => detection.Confidence >= options.MinConfidence)
            .Select((detection, index) => SequenceDetection.Create(detection, index))
            .ToList();

        var slotPoints = new List<DetectionSequenceJudgePoint2D>(resolvedSlotPoints.Count);
        for (var i = 0; i < resolvedSlotPoints.Count; i++)
        {
            var p = resolvedSlotPoints[i];
            if (!p.IsFinite)
            {
                return DetectionSequenceJudgeExecutionResult.Failure($"Slot point at index {i} contains non-finite coordinates.");
            }

            slotPoints.Add(p);
        }

        if (perspective.IsValid)
        {
            if (!TryApplyHomography(filteredDetections, perspective, out var detPerspectiveError))
            {
                return DetectionSequenceJudgeExecutionResult.Failure(detPerspectiveError!);
            }

            if (!TryApplyHomography(slotPoints, perspective, out var slotPerspectiveError))
            {
                return DetectionSequenceJudgeExecutionResult.Failure(slotPerspectiveError!);
            }
        }

        var resolvedGroupingMode = ResolveGroupingMode(
            options.GroupingMode,
            slotPoints.Count,
            filteredDetections.Count,
            options.RowTolerance);
        var effectiveRowTolerance = ResolveRowTolerance(filteredDetections, options.RowTolerance);
        var effectiveSlotTolerance = ResolveSlotTolerance(filteredDetections, options.SlotTolerance);

        var orderedDetections = new List<SequenceDetection>();
        var assignment = new List<AssignmentRecord>();
        var unassignedDetections = new List<SequenceDetection>();
        var rowCount = 1;
        string? groupingWarning = null;

        switch (resolvedGroupingMode)
        {
            case "SlotAssignment":
                if (slotPoints.Count == 0)
                {
                    groupingWarning = "GroupingMode resolved to SlotAssignment but no slot points were provided. Falling back to SingleRow.";
                    orderedDetections = SortSequenceDetections(filteredDetections, options.SortBy, options.Direction);
                }
                else
                {
                    var slotOrder = BuildSlotOrder(slotPoints, options.Direction, effectiveRowTolerance);
                    rowCount = CountPointRows(slotOrder, effectiveRowTolerance);
                    AssignToSlots(
                        filteredDetections,
                        slotOrder,
                        options.ExpectedLabels,
                        effectiveSlotTolerance,
                        out assignment,
                        out orderedDetections,
                        out unassignedDetections);
                }
                break;

            case "RowCluster":
                var rowClusters = ClusterRows(filteredDetections, effectiveRowTolerance);
                rowCount = rowClusters.Count;
                orderedDetections = FlattenRows(rowClusters, options.SortBy, options.Direction);
                break;

            default:
                orderedDetections = SortSequenceDetections(filteredDetections, options.SortBy, options.Direction);
                break;
        }

        var actualOrder = orderedDetections
            .Select(detection => detection.Detection.Label)
            .Where(label => !string.IsNullOrWhiteSpace(label))
            .ToList();

        var expectedCount = options.ExpectedCount > 0
            ? options.ExpectedCount
            : options.ExpectedLabels.Count > 0
                ? options.ExpectedLabels.Count
                : slotPoints.Count;

        var missingLabels = ComputeMissingLabels(options.ExpectedLabels, actualOrder);
        var duplicateLabels = actualOrder
            .GroupBy(label => label, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToList();

        var reasons = new List<string>();
        if (validatedDetections.Count == 0)
        {
            reasons.Add("No detections received.");
        }
        else if (filteredDetections.Count == 0)
        {
            reasons.Add("All detections were filtered by MinConfidence.");
        }

        if (!string.IsNullOrWhiteSpace(groupingWarning))
        {
            reasons.Add(groupingWarning);
        }

        if (!options.AllowMissing && missingLabels.Count > 0)
        {
            reasons.Add($"Missing labels: {string.Join(", ", missingLabels)}.");
        }

        if (!options.AllowDuplicate && duplicateLabels.Count > 0)
        {
            reasons.Add($"Duplicate labels: {string.Join(", ", duplicateLabels)}.");
        }

        if (expectedCount > 0 && IsCountMismatch(orderedDetections.Count, expectedCount, options.AllowMissing, options.AllowDuplicate))
        {
            reasons.Add($"Expected {expectedCount} detections but got {orderedDetections.Count}.");
        }

        if (options.ExpectedLabels.Count > 0)
        {
            if (resolvedGroupingMode == "SlotAssignment" && assignment.Count > 0)
            {
                var slotMismatchMessages = new List<string>();
                foreach (var record in assignment)
                {
                    if (record.Detection == null)
                    {
                        continue;
                    }

                    if (string.IsNullOrEmpty(record.ExpectedLabel))
                    {
                        slotMismatchMessages.Add($"slot {record.SlotIndex} unexpected label '{record.Detection.Detection.Label}'");
                        continue;
                    }

                    if (!string.Equals(record.Detection.Detection.Label, record.ExpectedLabel, StringComparison.OrdinalIgnoreCase))
                    {
                        slotMismatchMessages.Add($"slot {record.SlotIndex} expected '{record.ExpectedLabel}' got '{record.Detection.Detection.Label}'");
                    }
                }

                if (slotMismatchMessages.Count > 0)
                {
                    reasons.Add($"Slot label mismatch: {string.Join("; ", slotMismatchMessages)}.");
                }
            }
            else if (!MatchesExpectedOrder(options.ExpectedLabels, actualOrder, options.AllowMissing, options.AllowDuplicate))
            {
                reasons.Add($"Order mismatch. Actual: {FormatLabels(actualOrder)}.");
            }
        }

        var isMatch = reasons.Count == 0;
        var message = isMatch
            ? $"Sequence matched: {FormatLabels(actualOrder)}."
            : string.Join(" ", reasons);

        var expectedLabelsList = options.ExpectedLabels.ToList();
        var diagnostics = new Dictionary<string, object>
        {
            ["IsMatch"] = isMatch,
            ["ExpectedLabels"] = expectedLabelsList,
            ["ActualOrder"] = actualOrder,
            ["ReceivedCount"] = validatedDetections.Count,
            ["FilteredCount"] = filteredDetections.Count,
            ["SortedCount"] = orderedDetections.Count,
            ["ExpectedCount"] = expectedCount,
            ["MissingLabels"] = missingLabels,
            ["DuplicateLabels"] = duplicateLabels,
            ["SortBy"] = options.SortBy,
            ["Direction"] = options.Direction,
            ["GroupingModeRequested"] = options.GroupingMode,
            ["GroupingModeResolved"] = resolvedGroupingMode,
            ["MinConfidence"] = options.MinConfidence,
            ["AllowMissing"] = options.AllowMissing,
            ["AllowDuplicate"] = options.AllowDuplicate,
            ["RowTolerance"] = effectiveRowTolerance,
            ["SlotTolerance"] = effectiveSlotTolerance,
            ["SlotCount"] = slotPoints.Count,
            ["RowCount"] = rowCount,
            ["PerspectiveApplied"] = perspective.IsValid,
            ["PerspectiveSource"] = perspective.Source,
            ["Message"] = message
        };

        return new DetectionSequenceJudgeExecutionResult(
            IsSuccess: true,
            ErrorMessage: null,
            IsMatch: isMatch,
            ActualOrder: actualOrder,
            Count: orderedDetections.Count,
            MissingLabels: missingLabels,
            DuplicateLabels: duplicateLabels,
            SortedDetections: orderedDetections.Select(x => x.Detection).ToList(),
            Assignment: assignment.Select(ToAssignmentDictionary).ToList(),
            UnassignedDetections: unassignedDetections.Select(x => x.Detection).ToList(),
            SlotDistances: assignment.Select(x => x.Distance).ToArray(),
            ExpectedLabels: expectedLabelsList,
            ExpectedCount: expectedCount,
            RequiredMinConfidence: options.MinConfidence,
            RowCount: rowCount,
            PerspectiveApplied: perspective.IsValid,
            Diagnostics: diagnostics,
            Message: message);
    }

    /// <summary>
    /// Computes a pure-managed IEEE-754 double-precision 3x3 homography using
    /// Hartley isotropic pre-normalization and Gaussian elimination with partial pivoting.
    /// Rejects non-4-point inputs, non-finite coordinates, duplicate points, collinear triples,
    /// concave/self-intersecting quads, and singular or orientation-reversing projective mappings.
    /// </summary>
    public static bool TryComputeHomography(
        IReadOnlyList<DetectionSequenceJudgePoint2D> srcPoints,
        IReadOnlyList<DetectionSequenceJudgePoint2D> dstPoints,
        out DetectionSequenceJudgeHomography homography,
        out string? error)
    {
        homography = DetectionSequenceJudgeHomography.Empty;
        error = null;

        if (srcPoints.Count != 4 || dstPoints.Count != 4)
        {
            error = "Perspective source/destination points must contain exactly 4 points each.";
            return false;
        }

        if (!ValidateConvexQuad(srcPoints, "PerspectiveSrcPoints", out error) ||
            !ValidateConvexQuad(dstPoints, "PerspectiveDstPoints", out error))
        {
            return false;
        }

        if (!TryBuildHartleyNormalization(srcPoints, out var srcNorm, out var srcT, out var srcInvT) ||
            !TryBuildHartleyNormalization(dstPoints, out var dstNorm, out var dstT, out var dstInvT))
        {
            error = "Perspective points are degenerate and cannot be normalized.";
            return false;
        }

        // Build 8x8 linear system A * h = b in normalized coordinates with h[8] = 1.
        var a = new double[8, 8];
        var b = new double[8];
        for (var i = 0; i < 4; i++)
        {
            var sx = srcNorm[i].X;
            var sy = srcNorm[i].Y;
            var dx = dstNorm[i].X;
            var dy = dstNorm[i].Y;

            var r0 = i * 2;
            a[r0, 0] = sx;
            a[r0, 1] = sy;
            a[r0, 2] = 1.0;
            a[r0, 6] = -dx * sx;
            a[r0, 7] = -dx * sy;
            b[r0] = dx;

            var r1 = r0 + 1;
            a[r1, 3] = sx;
            a[r1, 4] = sy;
            a[r1, 5] = 1.0;
            a[r1, 6] = -dy * sx;
            a[r1, 7] = -dy * sy;
            b[r1] = dy;
        }

        if (!TrySolveLinearSystem8x8(a, b, out var hVec))
        {
            error = "Perspective homography system is singular or ill-conditioned.";
            return false;
        }

        var hNorm = new[]
        {
            hVec[0], hVec[1], hVec[2],
            hVec[3], hVec[4], hVec[5],
            hVec[6], hVec[7], 1.0
        };

        // Denormalize: H = inv(T_dst) * H_norm * T_src
        var temp = Multiply3x3(hNorm, srcT);
        var h = Multiply3x3(dstInvT, temp);

        for (var i = 0; i < 9; i++)
        {
            if (!double.IsFinite(h[i]))
            {
                error = "Computed perspective homography contains non-finite coefficients.";
                return false;
            }
        }

        // Scale H by Frobenius norm so coefficients are O(1).
        var norm = 0.0;
        for (var i = 0; i < 9; i++)
        {
            norm += h[i] * h[i];
        }

        norm = Math.Sqrt(norm);
        if (norm <= MinCoordinateNormEpsilon || !double.IsFinite(norm))
        {
            error = "Computed perspective homography is degenerate.";
            return false;
        }

        for (var i = 0; i < 9; i++)
        {
            h[i] /= norm;
        }

        // Ensure homogeneous denominator w is strictly positive at all 4 source corners.
        // Flip sign globally if all 4 are strictly negative.
        var wValues = new double[4];
        var anyPos = false;
        var anyNeg = false;
        for (var i = 0; i < 4; i++)
        {
            var w = (h[6] * srcPoints[i].X) + (h[7] * srcPoints[i].Y) + h[8];
            wValues[i] = w;
            if (!double.IsFinite(w) || Math.Abs(w) <= MinHomographyDenominatorMargin)
            {
                error = "Perspective homography places a source corner on or near the vanishing line.";
                return false;
            }

            if (w > 0) anyPos = true;
            if (w < 0) anyNeg = true;
        }

        if (anyPos && anyNeg)
        {
            error = "Perspective homography crosses the vanishing line across the source quadrilateral.";
            return false;
        }

        if (anyNeg)
        {
            for (var i = 0; i < 9; i++)
            {
                h[i] = -h[i];
            }

            for (var i = 0; i < 4; i++)
            {
                wValues[i] = -wValues[i];
            }
        }

        // Validate 2x2 Schur complement projective Jacobian non-singularity & orientation consistency
        // in scale-free Hartley normalized space so large pixel offsets (e.g. [10000, 10000]) do not
        // shrink raw det(H) below threshold after Frobenius normalization.
        var detHNorm = Determinant3x3(hNorm);
        if (!double.IsFinite(detHNorm) || Math.Abs(detHNorm) <= MinJacobianDeterminantEpsilon)
        {
            error = "Perspective homography is singular (near-zero determinant).";
            return false;
        }

        // Normalize hNorm sign so w_norm > 0 at source centroid (0,0) -> hNorm[8] = 1 > 0.
        var srcSign = Math.Sign(CrossProduct(srcPoints[0], srcPoints[1], srcPoints[2]));
        var dstSign = Math.Sign(CrossProduct(dstPoints[0], dstPoints[1], dstPoints[2]));
        if (srcSign == 0 || dstSign == 0)
        {
            error = "Perspective quadrilateral is degenerate.";
            return false;
        }

        // Since T_src and T_dst have positive scale determinants, same winding requires det(H_norm) > 0.
        if (srcSign != dstSign || detHNorm <= 0.0)
        {
            error = "Perspective homography reverses orientation (source and destination vertex ordering must match).";
            return false;
        }

        // Sanity-check reprojection residual of the 4 corners.
        for (var i = 0; i < 4; i++)
        {
            var projX = ((h[0] * srcPoints[i].X) + (h[1] * srcPoints[i].Y) + h[2]) / wValues[i];
            var projY = ((h[3] * srcPoints[i].X) + (h[4] * srcPoints[i].Y) + h[5]) / wValues[i];
            if (!double.IsFinite(projX) || !double.IsFinite(projY))
            {
                error = "Perspective homography produced non-finite reprojected corners.";
                return false;
            }
        }

        homography = new DetectionSequenceJudgeHomography(h, "PerspectiveTransform");
        return true;
    }

    public static bool TryTransformPoint(
        DetectionSequenceJudgePoint2D point,
        DetectionSequenceJudgeHomography homography,
        out DetectionSequenceJudgePoint2D transformed,
        out string? error)
    {
        transformed = point;
        error = null;

        if (!homography.IsValid)
        {
            return true;
        }

        var h = homography.Coefficients;
        var w = (h[6] * point.X) + (h[7] * point.Y) + h[8];
        if (!double.IsFinite(w) || w <= MinHomographyDenominatorMargin)
        {
            error = $"Perspective transform denominator w={w:G4} is non-positive or too close to the vanishing line.";
            return false;
        }

        var x = ((h[0] * point.X) + (h[1] * point.Y) + h[2]) / w;
        var y = ((h[3] * point.X) + (h[4] * point.Y) + h[5]) / w;
        if (!double.IsFinite(x) || !double.IsFinite(y))
        {
            error = "Perspective transform produced non-finite coordinates.";
            return false;
        }

        transformed = new DetectionSequenceJudgePoint2D(x, y);
        return true;
    }

    private static bool TryApplyHomography(
        List<SequenceDetection> detections,
        DetectionSequenceJudgeHomography homography,
        out string? error)
    {
        error = null;
        foreach (var detection in detections)
        {
            if (!TryTransformPoint(new DetectionSequenceJudgePoint2D(detection.EvalX, detection.EvalY), homography, out var corrected, out error))
            {
                return false;
            }

            detection.EvalX = corrected.X;
            detection.EvalY = corrected.Y;
        }

        return true;
    }

    private static bool TryApplyHomography(
        List<DetectionSequenceJudgePoint2D> points,
        DetectionSequenceJudgeHomography homography,
        out string? error)
    {
        error = null;
        for (var i = 0; i < points.Count; i++)
        {
            if (!TryTransformPoint(points[i], homography, out var corrected, out error))
            {
                return false;
            }

            points[i] = corrected;
        }

        return true;
    }

    private static bool ValidateConvexQuad(
        IReadOnlyList<DetectionSequenceJudgePoint2D> pts,
        string name,
        out string? error)
    {
        error = null;

        for (var i = 0; i < 4; i++)
        {
            if (!pts[i].IsFinite)
            {
                error = $"{name} contains non-finite coordinates at index {i}.";
                return false;
            }
        }

        // Check pairwise non-coincidence and compute bounding scale.
        var maxSpan = 0.0;
        for (var i = 0; i < 4; i++)
        {
            for (var j = i + 1; j < 4; j++)
            {
                var dist = ComputeDistance(pts[i].X, pts[i].Y, pts[j].X, pts[j].Y);
                if (dist <= MinPointDistanceEpsilon)
                {
                    error = $"{name} contains coincident or nearly coincident points at indices {i} and {j}.";
                    return false;
                }

                if (dist > maxSpan)
                {
                    maxSpan = dist;
                }
            }
        }

        var minAreaThreshold = maxSpan * maxSpan * MinQuadAreaRatio;
        var sign = 0;
        for (var i = 0; i < 4; i++)
        {
            var a = pts[i];
            var b = pts[(i + 1) % 4];
            var c = pts[(i + 2) % 4];
            var cross = CrossProduct(a, b, c);
            if (!double.IsFinite(cross) || Math.Abs(cross) <= minAreaThreshold)
            {
                error = $"{name} contains collinear or nearly collinear points.";
                return false;
            }

            var currentSign = cross > 0 ? 1 : -1;
            if (sign == 0)
            {
                sign = currentSign;
            }
            else if (sign != currentSign)
            {
                error = $"{name} must form a strictly convex, non-self-intersecting quadrilateral.";
                return false;
            }
        }

        return true;
    }

    private static double CrossProduct(
        DetectionSequenceJudgePoint2D a,
        DetectionSequenceJudgePoint2D b,
        DetectionSequenceJudgePoint2D c)
    {
        return ((b.X - a.X) * (c.Y - a.Y)) - ((b.Y - a.Y) * (c.X - a.X));
    }

    private static bool TryBuildHartleyNormalization(
        IReadOnlyList<DetectionSequenceJudgePoint2D> pts,
        out DetectionSequenceJudgePoint2D[] normalized,
        out double[] t,
        out double[] invT)
    {
        normalized = new DetectionSequenceJudgePoint2D[pts.Count];
        t = Array.Empty<double>();
        invT = Array.Empty<double>();

        var mx = 0.0;
        var my = 0.0;
        for (var i = 0; i < pts.Count; i++)
        {
            mx += pts[i].X;
            my += pts[i].Y;
        }

        mx /= pts.Count;
        my /= pts.Count;

        var meanDist = 0.0;
        for (var i = 0; i < pts.Count; i++)
        {
            meanDist += ComputeDistance(pts[i].X, pts[i].Y, mx, my);
        }

        meanDist /= pts.Count;
        if (meanDist <= MinCoordinateNormEpsilon || !double.IsFinite(meanDist))
        {
            return false;
        }

        var scale = Math.Sqrt(2.0) / meanDist;
        var invScale = 1.0 / scale;

        for (var i = 0; i < pts.Count; i++)
        {
            normalized[i] = new DetectionSequenceJudgePoint2D(
                (pts[i].X - mx) * scale,
                (pts[i].Y - my) * scale);
        }

        t = new[]
        {
            scale, 0.0, -scale * mx,
            0.0, scale, -scale * my,
            0.0, 0.0, 1.0
        };

        invT = new[]
        {
            invScale, 0.0, mx,
            0.0, invScale, my,
            0.0, 0.0, 1.0
        };

        return true;
    }

    private static bool TrySolveLinearSystem8x8(double[,] a, double[] b, out double[] x)
    {
        const int n = 8;
        x = new double[n];

        var mat = new double[n, n + 1];
        for (var r = 0; r < n; r++)
        {
            for (var c = 0; c < n; c++)
            {
                mat[r, c] = a[r, c];
            }

            mat[r, n] = b[r];
        }

        for (var col = 0; col < n; col++)
        {
            var pivotRow = col;
            var maxAbs = Math.Abs(mat[col, col]);
            for (var r = col + 1; r < n; r++)
            {
                var v = Math.Abs(mat[r, col]);
                if (v > maxAbs)
                {
                    maxAbs = v;
                    pivotRow = r;
                }
            }

            if (maxAbs <= MinCoordinateNormEpsilon || !double.IsFinite(maxAbs))
            {
                return false;
            }

            if (pivotRow != col)
            {
                for (var c = col; c <= n; c++)
                {
                    (mat[col, c], mat[pivotRow, c]) = (mat[pivotRow, c], mat[col, c]);
                }
            }

            var pivot = mat[col, col];
            for (var r = col + 1; r < n; r++)
            {
                var factor = mat[r, col] / pivot;
                mat[r, col] = 0.0;
                for (var c = col + 1; c <= n; c++)
                {
                    mat[r, c] -= factor * mat[col, c];
                }
            }
        }

        for (var r = n - 1; r >= 0; r--)
        {
            var sum = mat[r, n];
            for (var c = r + 1; c < n; c++)
            {
                sum -= mat[r, c] * x[c];
            }

            var val = sum / mat[r, r];
            if (!double.IsFinite(val))
            {
                return false;
            }

            x[r] = val;
        }

        return true;
    }

    private static double[] Multiply3x3(double[] a, double[] b)
    {
        var r = new double[9];
        for (var row = 0; row < 3; row++)
        {
            for (var col = 0; col < 3; col++)
            {
                r[(row * 3) + col] =
                    (a[(row * 3) + 0] * b[col]) +
                    (a[(row * 3) + 1] * b[3 + col]) +
                    (a[(row * 3) + 2] * b[6 + col]);
            }
        }

        return r;
    }

    private static double Determinant3x3(double[] m)
    {
        return (m[0] * ((m[4] * m[8]) - (m[5] * m[7])))
               - (m[1] * ((m[3] * m[8]) - (m[5] * m[6])))
               + (m[2] * ((m[3] * m[7]) - (m[4] * m[6])));
    }

    public static bool TryParsePointString(string raw, out List<DetectionSequenceJudgePoint2D> points)
    {
        points = new List<DetectionSequenceJudgePoint2D>();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        if (trimmed.StartsWith("[", StringComparison.Ordinal))
        {
            try
            {
                using var document = JsonDocument.Parse(trimmed);
                if (document.RootElement.ValueKind != JsonValueKind.Array)
                {
                    return false;
                }

                foreach (var element in document.RootElement.EnumerateArray())
                {
                    if (!TryParseJsonPoint(element, out var point))
                    {
                        return false;
                    }

                    points.Add(point);
                }

                return points.Count > 0;
            }
            catch
            {
                return false;
            }
        }

        foreach (var pair in trimmed.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = pair.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length != 2)
            {
                return false;
            }

            if (!TryParseStrictDouble(parts[0], out var x) ||
                !TryParseStrictDouble(parts[1], out var y))
            {
                return false;
            }

            points.Add(new DetectionSequenceJudgePoint2D(x, y));
        }

        return points.Count > 0;
    }

    public static bool TryParseJsonPoint(JsonElement element, out DetectionSequenceJudgePoint2D point)
    {
        point = default;
        if (element.ValueKind == JsonValueKind.Array && element.GetArrayLength() >= 2)
        {
            if (!TryParseElementAsStrictDouble(element[0], out var x) ||
                !TryParseElementAsStrictDouble(element[1], out var y))
            {
                return false;
            }

            point = new DetectionSequenceJudgePoint2D(x, y);
            return true;
        }

        if (element.ValueKind == JsonValueKind.Object)
        {
            if (!TryGetPropertyAsStrictDouble(element, out var x, "x", "X") ||
                !TryGetPropertyAsStrictDouble(element, out var y, "y", "Y"))
            {
                return false;
            }

            point = new DetectionSequenceJudgePoint2D(x, y);
            return true;
        }

        return false;
    }

    public static bool TryParseDictionaryPoint(IDictionary<string, object> dict, out DetectionSequenceJudgePoint2D point)
    {
        point = default;
        if (TryGetStrictDouble(dict, "X", out var x) && TryGetStrictDouble(dict, "Y", out var y))
        {
            point = new DetectionSequenceJudgePoint2D(x, y);
            return true;
        }

        return false;
    }

    public static bool IsExplicitlyEmptyPointCollection(object? raw)
    {
        if (raw == null)
        {
            return true;
        }

        if (raw is string text)
        {
            return text.Trim().Equals("[]", StringComparison.Ordinal);
        }

        if (raw is JsonElement element &&
            element.ValueKind == JsonValueKind.Array &&
            element.GetArrayLength() == 0)
        {
            return true;
        }

        if (raw is IEnumerable enumerable &&
            raw is not string &&
            raw is not IDictionary)
        {
            foreach (var _ in enumerable)
            {
                return false;
            }

            return true;
        }

        return false;
    }

    public static bool TryParseStrictDouble(string? text, out double value)
    {
        value = 0.0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        if (!double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
        {
            return false;
        }

        return double.IsFinite(value);
    }

    public static bool TryParseStrictInt(string? text, out int value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        return int.TryParse(text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    public static bool TryParseStrictBool(string? text, out bool value)
    {
        value = false;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        return bool.TryParse(text.Trim(), out value);
    }

    private static bool TryReadStringParam(
        Dictionary<string, Parameter> paramMap,
        string name,
        string defaultValue,
        out string value,
        out string? error)
    {
        value = defaultValue;
        error = null;
        if (!paramMap.TryGetValue(name, out var param) || param.Value == null)
        {
            return true;
        }

        value = param.Value switch
        {
            string s => s,
            JsonElement je when je.ValueKind == JsonValueKind.String => je.GetString() ?? string.Empty,
            JsonElement je when je.ValueKind == JsonValueKind.Null => string.Empty,
            _ => Convert.ToString(param.Value, CultureInfo.InvariantCulture) ?? string.Empty
        };

        return true;
    }

    private static bool TryReadIntParam(
        Dictionary<string, Parameter> paramMap,
        string name,
        int defaultValue,
        int min,
        int max,
        out int value,
        out string? error)
    {
        value = defaultValue;
        error = null;
        if (!paramMap.TryGetValue(name, out var param) || param.Value == null)
        {
            return true;
        }

        var raw = param.Value;
        var parsed = false;
        switch (raw)
        {
            case bool:
                error = $"{name} must be an integer, not a boolean.";
                return false;
            case int i:
                value = i;
                parsed = true;
                break;
            case long l when l >= int.MinValue && l <= int.MaxValue:
                value = (int)l;
                parsed = true;
                break;
            case short s:
                value = s;
                parsed = true;
                break;
            case byte b:
                value = b;
                parsed = true;
                break;
            case float or double or decimal:
                error = $"{name} must be an integer without fractional part.";
                return false;
            case string str:
                parsed = TryParseStrictInt(str, out value);
                break;
            case JsonElement je when je.ValueKind == JsonValueKind.Number:
                parsed = je.TryGetInt32(out value);
                break;
            case JsonElement je when je.ValueKind == JsonValueKind.String:
                parsed = TryParseStrictInt(je.GetString(), out value);
                break;
        }

        if (!parsed)
        {
            error = $"{name} must be a valid integer.";
            return false;
        }

        if (value < min || value > max)
        {
            error = $"{name} must be between {min} and {max}.";
            return false;
        }

        return true;
    }

    private static bool TryReadDoubleParam(
        Dictionary<string, Parameter> paramMap,
        string name,
        double defaultValue,
        double min,
        double max,
        out double value,
        out string? error)
    {
        value = defaultValue;
        error = null;
        if (!paramMap.TryGetValue(name, out var param) || param.Value == null)
        {
            return true;
        }

        var raw = param.Value;
        var parsed = false;
        switch (raw)
        {
            case bool:
                error = $"{name} must be a finite number, not a boolean.";
                return false;
            case double d:
                value = d;
                parsed = double.IsFinite(d);
                break;
            case float f:
                value = f;
                parsed = double.IsFinite(value);
                break;
            case decimal m:
                value = (double)m;
                parsed = double.IsFinite(value);
                break;
            case int i:
                value = i;
                parsed = true;
                break;
            case long l:
                value = l;
                parsed = true;
                break;
            case short s:
                value = s;
                parsed = true;
                break;
            case byte b:
                value = b;
                parsed = true;
                break;
            case string str:
                parsed = TryParseStrictDouble(str, out value);
                break;
            case JsonElement je when je.ValueKind == JsonValueKind.Number:
                parsed = je.TryGetDouble(out value) && double.IsFinite(value);
                break;
            case JsonElement je when je.ValueKind == JsonValueKind.String:
                parsed = TryParseStrictDouble(je.GetString(), out value);
                break;
        }

        if (!parsed)
        {
            error = $"{name} must be a valid finite number.";
            return false;
        }

        if (value < min || value > max)
        {
            error = $"{name} must be between {min.ToString(CultureInfo.InvariantCulture)} and {max.ToString(CultureInfo.InvariantCulture)}.";
            return false;
        }

        return true;
    }

    private static bool TryReadBoolParam(
        Dictionary<string, Parameter> paramMap,
        string name,
        bool defaultValue,
        out bool value,
        out string? error)
    {
        value = defaultValue;
        error = null;
        if (!paramMap.TryGetValue(name, out var param) || param.Value == null)
        {
            return true;
        }

        var raw = param.Value;
        var parsed = false;
        switch (raw)
        {
            case bool b:
                value = b;
                parsed = true;
                break;
            case string str:
                parsed = TryParseStrictBool(str, out value);
                break;
            case JsonElement je when je.ValueKind == JsonValueKind.True:
                value = true;
                parsed = true;
                break;
            case JsonElement je when je.ValueKind == JsonValueKind.False:
                value = false;
                parsed = true;
                break;
            case JsonElement je when je.ValueKind == JsonValueKind.String:
                parsed = TryParseStrictBool(je.GetString(), out value);
                break;
        }

        if (!parsed)
        {
            error = $"{name} must be a valid boolean (true/false).";
            return false;
        }

        return true;
    }

    private static bool TryParseElementAsStrictDouble(JsonElement element, out double value)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Number:
                return element.TryGetDouble(out value) && double.IsFinite(value);
            case JsonValueKind.String:
                return TryParseStrictDouble(element.GetString(), out value);
            default:
                value = 0.0;
                return false;
        }
    }

    private static bool TryGetPropertyAsStrictDouble(JsonElement element, out double value, params string[] names)
    {
        value = 0.0;
        foreach (var name in names)
        {
            if (element.TryGetProperty(name, out var propertyValue) &&
                TryParseElementAsStrictDouble(propertyValue, out value))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryGetStrictDouble(IDictionary<string, object> dict, string key, out double value)
    {
        value = 0.0;
        var entry = dict.FirstOrDefault(pair => pair.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(entry.Key) || entry.Value == null)
        {
            return false;
        }

        return entry.Value switch
        {
            bool => false,
            float f => double.IsFinite(value = f),
            double d => double.IsFinite(value = d),
            decimal m => double.IsFinite(value = (double)m),
            int i => (value = i) == i,
            long l => (value = l) == l,
            short s => (value = s) == s,
            byte b => (value = b) == b,
            JsonElement je => TryParseElementAsStrictDouble(je, out value),
            string str => TryParseStrictDouble(str, out value),
            _ => false
        };
    }

    private static List<SequenceDetection> SortSequenceDetections(
        IEnumerable<SequenceDetection> detections,
        string sortBy,
        string direction)
    {
        var normalizedSortBy = NormalizeSortBy(sortBy, direction);
        var descending = IsDescending(direction);
        var ordered = normalizedSortBy switch
        {
            "TopY" => descending
                ? detections.OrderByDescending(GetTopY).ThenBy(d => d.EvalX)
                : detections.OrderBy(GetTopY).ThenBy(d => d.EvalX),
            "CenterY" => descending
                ? detections.OrderByDescending(d => d.EvalY).ThenBy(d => d.EvalX)
                : detections.OrderBy(d => d.EvalY).ThenBy(d => d.EvalX),
            "Confidence" => descending
                ? detections.OrderByDescending(d => d.Detection.Confidence).ThenBy(d => d.EvalX)
                : detections.OrderBy(d => d.Detection.Confidence).ThenBy(d => d.EvalX),
            "Area" => descending
                ? detections.OrderByDescending(d => d.Detection.Area).ThenBy(d => d.EvalX)
                : detections.OrderBy(d => d.Detection.Area).ThenBy(d => d.EvalX),
            _ => descending
                ? detections.OrderByDescending(d => d.EvalX).ThenBy(d => d.EvalY)
                : detections.OrderBy(d => d.EvalX).ThenBy(d => d.EvalY)
        };

        return ordered
            .ThenBy(d => d.EvalX)
            .ThenBy(d => d.EvalY)
            .ThenBy(d => d.Detection.Width)
            .ThenBy(d => d.Detection.Height)
            .ThenBy(d => d.Detection.Label ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(d => d.OriginalIndex)
            .ToList();
    }

    private static double GetTopY(SequenceDetection detection) =>
        detection.EvalY - (detection.Detection.Height / 2.0);

    private static List<List<SequenceDetection>> ClusterRows(
        IReadOnlyList<SequenceDetection> detections,
        double tolerance)
    {
        if (detections.Count == 0)
        {
            return new List<List<SequenceDetection>>();
        }

        var rows = new List<List<SequenceDetection>>();
        var sorted = detections
            .OrderBy(x => x.EvalY)
            .ThenBy(x => x.EvalX)
            .ThenBy(x => x.Detection.Label ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(x => x.OriginalIndex);

        foreach (var detection in sorted)
        {
            var row = rows
                .Select((group, idx) => new { Group = group, Index = idx, AverageY = group.Average(item => item.EvalY) })
                .OrderBy(item => Math.Abs(item.AverageY - detection.EvalY))
                .ThenBy(item => item.Index)
                .FirstOrDefault(item => Math.Abs(item.AverageY - detection.EvalY) <= tolerance);

            if (row == null)
            {
                rows.Add(new List<SequenceDetection> { detection });
            }
            else
            {
                row.Group.Add(detection);
            }
        }

        return rows;
    }

    private static List<SequenceDetection> FlattenRows(
        IReadOnlyList<List<SequenceDetection>> rows,
        string sortBy,
        string direction)
    {
        var sortedRows = direction.Equals("BottomToTop", StringComparison.OrdinalIgnoreCase)
            ? rows.OrderByDescending(row => row.Average(item => item.EvalY)).ThenBy(row => row.Min(item => item.EvalX))
            : rows.OrderBy(row => row.Average(item => item.EvalY)).ThenBy(row => row.Min(item => item.EvalX));

        var flattened = new List<SequenceDetection>();
        foreach (var row in sortedRows)
        {
            flattened.AddRange(SortSequenceDetections(row, sortBy, direction));
        }

        return flattened;
    }

    private static List<DetectionSequenceJudgePoint2D> BuildSlotOrder(
        IReadOnlyList<DetectionSequenceJudgePoint2D> slots,
        string direction,
        double rowTolerance)
    {
        if (slots.Count == 0)
        {
            return new List<DetectionSequenceJudgePoint2D>();
        }

        var rows = new List<List<DetectionSequenceJudgePoint2D>>();
        var indexedSlots = slots
            .Select((point, index) => new { Point = point, Index = index })
            .OrderBy(item => item.Point.Y)
            .ThenBy(item => item.Point.X)
            .ThenBy(item => item.Index);

        foreach (var item in indexedSlots)
        {
            var slot = item.Point;
            var row = rows
                .Select((group, idx) => new { Group = group, Index = idx, AverageY = group.Average(point => point.Y) })
                .OrderBy(r => Math.Abs(r.AverageY - slot.Y))
                .ThenBy(r => r.Index)
                .FirstOrDefault(r => Math.Abs(r.AverageY - slot.Y) <= rowTolerance);

            if (row == null)
            {
                rows.Add(new List<DetectionSequenceJudgePoint2D> { slot });
            }
            else
            {
                row.Group.Add(slot);
            }
        }

        var sortedRows = direction.Equals("BottomToTop", StringComparison.OrdinalIgnoreCase)
            ? rows.OrderByDescending(row => row.Average(point => point.Y)).ThenBy(row => row.Min(point => point.X))
            : rows.OrderBy(row => row.Average(point => point.Y)).ThenBy(row => row.Min(point => point.X));
        var descendingX = direction.Equals("RightToLeft", StringComparison.OrdinalIgnoreCase) ||
                          direction.Equals("Descending", StringComparison.OrdinalIgnoreCase);

        var ordered = new List<DetectionSequenceJudgePoint2D>();
        foreach (var row in sortedRows)
        {
            ordered.AddRange(descendingX
                ? row.OrderByDescending(point => point.X).ThenBy(point => point.Y)
                : row.OrderBy(point => point.X).ThenBy(point => point.Y));
        }

        return ordered;
    }

    private static int CountPointRows(IReadOnlyList<DetectionSequenceJudgePoint2D> points, double rowTolerance)
    {
        if (points.Count == 0)
        {
            return 0;
        }

        var rows = new List<double>();
        foreach (var point in points.OrderBy(point => point.Y).ThenBy(point => point.X))
        {
            var matched = false;
            for (var i = 0; i < rows.Count; i++)
            {
                if (Math.Abs(rows[i] - point.Y) <= rowTolerance)
                {
                    rows[i] = (rows[i] + point.Y) / 2.0;
                    matched = true;
                    break;
                }
            }

            if (!matched)
            {
                rows.Add(point.Y);
            }
        }

        return rows.Count;
    }

    private static void AssignToSlots(
        IReadOnlyList<SequenceDetection> detections,
        IReadOnlyList<DetectionSequenceJudgePoint2D> slotOrder,
        IReadOnlyList<string> expectedLabels,
        double slotTolerance,
        out List<AssignmentRecord> assignment,
        out List<SequenceDetection> orderedDetections,
        out List<SequenceDetection> unassignedDetections)
    {
        assignment = new List<AssignmentRecord>(slotOrder.Count);
        orderedDetections = new List<SequenceDetection>();
        if (slotOrder.Count == 0)
        {
            unassignedDetections = detections.ToList();
            return;
        }

        if (detections.Count == 0)
        {
            for (var slotIndex = 0; slotIndex < slotOrder.Count; slotIndex++)
            {
                var slot = slotOrder[slotIndex];
                assignment.Add(new AssignmentRecord(slotIndex, expectedLabels.ElementAtOrDefault(slotIndex) ?? string.Empty, null, slot.X, slot.Y, -1));
            }

            unassignedDetections = new List<SequenceDetection>();
            return;
        }

        const double unassignedPenalty = 1_000_000_000.0;
        const double impossiblePenalty = 1_000_000_000_000.0;
        const double confidenceTieBreakerScale = 1e-6;

        var slotCount = slotOrder.Count;
        var detectionCount = detections.Count;
        var columnCount = detectionCount + slotCount;
        var costMatrix = new double[slotCount][];

        for (var slotIndex = 0; slotIndex < slotCount; slotIndex++)
        {
            var slot = slotOrder[slotIndex];
            var row = new double[columnCount];

            for (var detectionIndex = 0; detectionIndex < detectionCount; detectionIndex++)
            {
                var detection = detections[detectionIndex];
                var distance = ComputeDistance(detection.EvalX, detection.EvalY, slot.X, slot.Y);
                if (distance > slotTolerance)
                {
                    row[detectionIndex] = impossiblePenalty;
                    continue;
                }

                var confidence = Math.Clamp((double)detection.Detection.Confidence, 0.0, 1.0);
                row[detectionIndex] = distance + ((1.0 - confidence) * confidenceTieBreakerScale);
            }

            for (var dummyIndex = 0; dummyIndex < slotCount; dummyIndex++)
            {
                var columnIndex = detectionCount + dummyIndex;
                row[columnIndex] = dummyIndex == slotIndex ? unassignedPenalty : impossiblePenalty;
            }

            costMatrix[slotIndex] = row;
        }

        var matchedColumns = SolveHungarian(costMatrix);
        var assignedDetectionIndexes = new HashSet<int>();

        for (var slotIndex = 0; slotIndex < slotCount; slotIndex++)
        {
            var slot = slotOrder[slotIndex];
            var column = matchedColumns[slotIndex];
            var expectedLabel = expectedLabels.ElementAtOrDefault(slotIndex) ?? string.Empty;

            if (column < 0 || column >= detectionCount)
            {
                assignment.Add(new AssignmentRecord(slotIndex, expectedLabel, null, slot.X, slot.Y, -1));
                continue;
            }

            var matchedDetection = detections[column];
            var distance = ComputeDistance(matchedDetection.EvalX, matchedDetection.EvalY, slot.X, slot.Y);
            if (distance > slotTolerance)
            {
                assignment.Add(new AssignmentRecord(slotIndex, expectedLabel, null, slot.X, slot.Y, -1));
                continue;
            }

            assignedDetectionIndexes.Add(column);
            orderedDetections.Add(matchedDetection);
            assignment.Add(new AssignmentRecord(slotIndex, expectedLabel, matchedDetection, slot.X, slot.Y, distance));
        }

        unassignedDetections = detections
            .Where((_, index) => !assignedDetectionIndexes.Contains(index))
            .ToList();
    }

    private static string ResolveGroupingMode(string groupingMode, int slotCount, int detectionCount, double rowTolerance)
    {
        return NormalizeGroupingMode(groupingMode) switch
        {
            "Auto" when slotCount > 0 => "SlotAssignment",
            "Auto" when detectionCount > 1 && rowTolerance > 0 => "RowCluster",
            "Auto" => "SingleRow",
            var resolved => resolved
        };
    }

    public static string NormalizeGroupingMode(string? groupingMode)
    {
        if (string.IsNullOrWhiteSpace(groupingMode))
        {
            return "SingleRow";
        }

        return groupingMode.Trim() switch
        {
            var value when value.Equals("RowCluster", StringComparison.OrdinalIgnoreCase) => "RowCluster",
            var value when value.Equals("SlotAssignment", StringComparison.OrdinalIgnoreCase) => "SlotAssignment",
            var value when value.Equals("Auto", StringComparison.OrdinalIgnoreCase) => "Auto",
            _ => "SingleRow"
        };
    }

    public static string NormalizeSortField(string? sortBy)
    {
        if (string.IsNullOrWhiteSpace(sortBy))
        {
            return "CenterX";
        }

        return sortBy.Trim() switch
        {
            var value when value.Equals("TopY", StringComparison.OrdinalIgnoreCase) => "TopY",
            var value when value.Equals("CenterY", StringComparison.OrdinalIgnoreCase) => "CenterY",
            var value when value.Equals("Confidence", StringComparison.OrdinalIgnoreCase) => "Confidence",
            var value when value.Equals("Area", StringComparison.OrdinalIgnoreCase) => "Area",
            var value when value.Equals("CenterX", StringComparison.OrdinalIgnoreCase) => "CenterX",
            _ => "CenterX"
        };
    }

    public static string NormalizeDirection(string? direction)
    {
        if (string.IsNullOrWhiteSpace(direction))
        {
            return "Ascending";
        }

        return direction.Trim() switch
        {
            var value when value.Equals("Descending", StringComparison.OrdinalIgnoreCase) => "Descending",
            var value when value.Equals("LeftToRight", StringComparison.OrdinalIgnoreCase) => "LeftToRight",
            var value when value.Equals("RightToLeft", StringComparison.OrdinalIgnoreCase) => "RightToLeft",
            var value when value.Equals("TopToBottom", StringComparison.OrdinalIgnoreCase) => "TopToBottom",
            var value when value.Equals("BottomToTop", StringComparison.OrdinalIgnoreCase) => "BottomToTop",
            _ => "Ascending"
        };
    }

    public static string NormalizeSortBy(string? sortBy, string? direction)
    {
        var canonicalSortBy = NormalizeSortField(sortBy);
        var canonicalDirection = NormalizeDirection(direction);
        if (canonicalDirection is "TopToBottom" or "BottomToTop")
        {
            return canonicalSortBy == "TopY"
                ? "TopY"
                : "CenterY";
        }

        return canonicalSortBy;
    }

    private static bool IsDescending(string direction)
    {
        return NormalizeDirection(direction) is "Descending" or "RightToLeft" or "BottomToTop";
    }

    private static double ResolveRowTolerance(IReadOnlyList<SequenceDetection> detections, double configuredTolerance)
    {
        if (configuredTolerance > 0)
        {
            return configuredTolerance;
        }

        if (detections.Count == 0)
        {
            return 8.0;
        }

        var medianHeight = detections.Select(d => d.Detection.Height).OrderBy(x => x).ElementAt(detections.Count / 2);
        return Math.Max(6.0, medianHeight * 0.75);
    }

    private static double ResolveSlotTolerance(IReadOnlyList<SequenceDetection> detections, double configuredTolerance)
    {
        if (configuredTolerance > 0)
        {
            return configuredTolerance;
        }

        if (detections.Count == 0)
        {
            return 20.0;
        }

        var medianSize = detections.Select(d => Math.Max(d.Detection.Width, d.Detection.Height)).OrderBy(x => x).ElementAt(detections.Count / 2);
        return Math.Max(12.0, medianSize * 1.5);
    }

    private static List<string> ParseLabels(string rawLabels)
    {
        return rawLabels
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(label => !string.IsNullOrWhiteSpace(label))
            .ToList();
    }

    private static List<string> ComputeMissingLabels(IReadOnlyList<string> expectedLabels, IReadOnlyList<string> actualOrder)
    {
        var counts = actualOrder
            .GroupBy(label => label, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);

        var missing = new List<string>();
        foreach (var label in expectedLabels)
        {
            if (!counts.TryGetValue(label, out var count) || count == 0)
            {
                missing.Add(label);
                continue;
            }

            counts[label] = count - 1;
        }

        return missing;
    }

    private static bool IsCountMismatch(int actualCount, int expectedCount, bool allowMissing, bool allowDuplicate)
    {
        return (actualCount < expectedCount && !allowMissing) ||
               (actualCount > expectedCount && !allowDuplicate);
    }

    private static bool MatchesExpectedOrder(
        IReadOnlyList<string> expectedLabels,
        IReadOnlyList<string> actualOrder,
        bool allowMissing,
        bool allowDuplicate)
    {
        if (!allowMissing && !allowDuplicate)
        {
            return expectedLabels.SequenceEqual(actualOrder, StringComparer.OrdinalIgnoreCase);
        }

        var expectedIndex = 0;
        string? lastMatchedLabel = null;
        foreach (var actualLabel in actualOrder)
        {
            // First try to advance on the current expected label (so repeated expected patterns like A -> B -> A match properly).
            if (expectedIndex < expectedLabels.Count &&
                string.Equals(expectedLabels[expectedIndex], actualLabel, StringComparison.OrdinalIgnoreCase))
            {
                lastMatchedLabel = expectedLabels[expectedIndex];
                expectedIndex++;
                continue;
            }

            // When duplicates are allowed, tolerate consecutive repetitions of the immediately preceding matched label.
            if (allowDuplicate &&
                lastMatchedLabel != null &&
                string.Equals(lastMatchedLabel, actualLabel, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!allowMissing)
            {
                return false;
            }

            var matched = false;
            while (expectedIndex < expectedLabels.Count)
            {
                if (string.Equals(expectedLabels[expectedIndex], actualLabel, StringComparison.OrdinalIgnoreCase))
                {
                    matched = true;
                    lastMatchedLabel = expectedLabels[expectedIndex];
                    expectedIndex++;
                    break;
                }

                expectedIndex++;
            }

            if (!matched)
            {
                return false;
            }
        }

        return allowMissing || expectedIndex >= expectedLabels.Count;
    }

    private static DetectionResult CloneDetection(DetectionResult detection) =>
        new(detection.Label, detection.Confidence, detection.X, detection.Y, detection.Width, detection.Height);

    private static string FormatLabels(IReadOnlyCollection<string> labels) =>
        labels.Count == 0 ? "<empty>" : string.Join(" -> ", labels);

    private static Dictionary<string, object> ToAssignmentDictionary(AssignmentRecord assignment) =>
        new()
        {
            ["SlotIndex"] = assignment.SlotIndex,
            ["ExpectedLabel"] = assignment.ExpectedLabel,
            ["ActualLabel"] = assignment.Detection?.Detection.Label ?? string.Empty,
            ["Assigned"] = assignment.Detection != null,
            ["SlotX"] = assignment.SlotX,
            ["SlotY"] = assignment.SlotY,
            ["Distance"] = assignment.Distance,
            ["DetectionCenterX"] = assignment.Detection?.EvalX ?? 0.0,
            ["DetectionCenterY"] = assignment.Detection?.EvalY ?? 0.0
        };

    private static double ComputeDistance(double x1, double y1, double x2, double y2)
    {
        var dx = x1 - x2;
        var dy = y1 - y2;
        return Math.Sqrt((dx * dx) + (dy * dy));
    }

    private static int[] SolveHungarian(IReadOnlyList<double[]> costMatrix)
    {
        var rowCount = costMatrix.Count;
        if (rowCount == 0)
        {
            return Array.Empty<int>();
        }

        var columnCount = costMatrix[0].Length;
        if (columnCount == 0 || rowCount > columnCount)
        {
            throw new InvalidOperationException("Hungarian matching requires a non-empty cost matrix with columns >= rows.");
        }

        var u = new double[rowCount + 1];
        var v = new double[columnCount + 1];
        var p = new int[columnCount + 1];
        var way = new int[columnCount + 1];

        for (var row = 1; row <= rowCount; row++)
        {
            p[0] = row;
            var minv = Enumerable.Repeat(double.PositiveInfinity, columnCount + 1).ToArray();
            var used = new bool[columnCount + 1];
            var column0 = 0;

            do
            {
                used[column0] = true;
                var row0 = p[column0];
                var delta = double.PositiveInfinity;
                var column1 = 0;

                for (var column = 1; column <= columnCount; column++)
                {
                    if (used[column])
                    {
                        continue;
                    }

                    var current = costMatrix[row0 - 1][column - 1] - u[row0] - v[column];
                    if (current < minv[column])
                    {
                        minv[column] = current;
                        way[column] = column0;
                    }

                    if (minv[column] < delta)
                    {
                        delta = minv[column];
                        column1 = column;
                    }
                }

                for (var column = 0; column <= columnCount; column++)
                {
                    if (used[column])
                    {
                        u[p[column]] += delta;
                        v[column] -= delta;
                    }
                    else
                    {
                        minv[column] -= delta;
                    }
                }

                column0 = column1;
            }
            while (p[column0] != 0);

            do
            {
                var column1 = way[column0];
                p[column0] = p[column1];
                column0 = column1;
            }
            while (column0 != 0);
        }

        var assignment = Enumerable.Repeat(-1, rowCount).ToArray();
        for (var column = 1; column <= columnCount; column++)
        {
            if (p[column] > 0)
            {
                assignment[p[column] - 1] = column - 1;
            }
        }

        return assignment;
    }

    private sealed class SequenceDetection
    {
        public required DetectionResult Detection { get; init; }
        public required int OriginalIndex { get; init; }
        public double EvalX { get; set; }
        public double EvalY { get; set; }

        public static SequenceDetection Create(DetectionResult detection, int index)
        {
            return new SequenceDetection
            {
                Detection = detection,
                OriginalIndex = index,
                EvalX = detection.CenterX,
                EvalY = detection.CenterY
            };
        }
    }

    private sealed record AssignmentRecord(
        int SlotIndex,
        string ExpectedLabel,
        SequenceDetection? Detection,
        double SlotX,
        double SlotY,
        double Distance);
}
