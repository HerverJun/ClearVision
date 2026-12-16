using System.Collections;
using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Services;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "检测顺序判定",
    Description = "对检测结果排序，并与期望标签序列进行比对。",
    CategoryId = OperatorCategoryId.DefectDetection,
    Lifecycle = OperatorLifecycle.Experimental,
    LifecycleNote = "顺序、行聚类和槽位分配策略需针对现场布局及遮挡情况验证。",
    IconName = "rule",
    Keywords = new[]
    {
        "sequence",
        "order",
        "wire",
        "wiring",
        "terminal",
        "connector",
        "harness",
        "线序",
        "线序判定",
        "顺序",
        "接线",
        "端子",
        "line-sequence",
        "judge"
    },
    Tags = new[] { "experimental", "industrial-remediation", "sequence-judge" },
    Version = "1.0.1")]
[AlgorithmInfo(
    Name = "多目标空间排序、槽位分配与标签序列判定",
    CoreApi = "DetectionOutputInspector 解析 -> 可选 Cv2.GetPerspectiveTransform 透视校正 -> 单行/行聚类/槽位分配排序 -> 序列一致性校验",
    ImplementationStrategy = "对上游检测框列表按 MinConfidence 过滤后，可选应用 4 点透视变换将检测中心与槽位点投影到标准平面；根据 GroupingMode 执行单行属性排序、自适应 Y 容差多行聚类展平或最近邻槽位容差匹配分配，再比对期望标签序列 ExpectedLabels 与期望数量，输出缺失/重复标签与完整诊断信息。",
    TimeComplexity = "SingleRow/RowCluster 约为 O(N log N)；SlotAssignment 约为 O(N * S log(N * S))，其中 N 为有效检测框数，S 为槽位数",
    TypicalLatency = "< 0.5 ms（几十至上百个检测目标规模）",
    SpaceComplexity = "O(N + S)（克隆检测记录、槽位序列与分配结果列表）",
    SuitableUseCases = new[]
    {
        "线束端子颜色线序核对、连接器插针防错、按键/字符/元器件排列顺序一致性判定。",
        "存在多排布局（RowCluster）或固定物理工位坐标（SlotAssignment）及轻微相机斜视（4 点透视校正）的装配防错。"
    },
    UnsuitableUseCases = new[]
    {
        "直接对原始图像做目标识别（本算子为后处理规则算子，须前置深度学习或传统目标检测算子提供 Detections）。",
        "严重三维高低落差或非平面弯曲排布且单应性透视矩阵无法展平的空间序列。"
    },
    KnownLimitations = new[]
    {
        "当 GroupingMode 解析为 SlotAssignment 但未提供任何槽位点时，会自动回退至 SingleRow 并记录告警原因导致 IsMatch=false。",
        "标签字符串比对采用不区分大小写匹配；空标签检测框参与数量计数但不计入 ActualOrder 标签序列。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Detections", "检测结果", PortDataType.DetectionList, IsRequired = true, Description = "上游目标检测输出的候选框列表（含类别标签 Label、置信度 Confidence 与包围盒坐标）。")]
[InputPort("SlotPoints", "槽位点", PortDataType.PointList, IsRequired = false, Description = "可选物理槽位中心点坐标列表；提供后优先于 ExpectedSlots 参数用于 SlotAssignment 槽位分配。")]
[InputPort("PerspectiveSrcPoints", "透视源点", PortDataType.PointList, IsRequired = false, Description = "可选 4 个图像平面透视源角点列表，与 PerspectiveDstPoints 配对校正相机倾斜视角。")]
[InputPort("PerspectiveDstPoints", "透视目标点", PortDataType.PointList, IsRequired = false, Description = "可选 4 个标准正视平面透视目标角点列表，需与透视源点一一对应。")]
[OutputPort("IsMatch", "是否匹配", PortDataType.Boolean, Description = "检测数量、缺失/重复约束及排列顺序是否全部满足期望标签序列要求。")]
[OutputPort("ActualOrder", "实际顺序", PortDataType.Any, Description = "按分组与排序规则整理后的实际非空检测类别标签字符串列表（List<string>）。")]
[OutputPort("Count", "数量", PortDataType.Integer, Description = "经过置信度过滤并参与最终序列排序或成功分配槽位的有效检测目标数量。")]
[OutputPort("MissingLabels", "缺失标签", PortDataType.Any, Description = "在 ExpectedLabels 中声明但实际序列中缺少的类别标签列表（List<string>）。")]
[OutputPort("DuplicateLabels", "重复标签", PortDataType.Any, Description = "在实际序列中出现次数超过 1 次的类别标签去重列表（List<string>）。")]
[OutputPort("SortedDetections", "排序后检测", PortDataType.DetectionList, Description = "按最终空间顺序或槽位顺序重排后的 DetectionResult 检测对象列表。")]
[OutputPort("Assignment", "分配结果", PortDataType.Any, Description = "SlotAssignment 模式下各槽位与检测框的配对明细字典列表（含槽位索引、期望/实际标签、距离与状态）。")]
[OutputPort("UnassignedDetections", "未分配检测", PortDataType.DetectionList, Description = "SlotAssignment 模式下超出槽位距离容差或未被任何槽位选中的多余检测框列表。")]
[OutputPort("SlotDistances", "槽位距离", PortDataType.Any, Description = "SlotAssignment 模式下已成功分配检测框中心到对应槽位中心的欧氏距离列表（单位：px）。")]
[OutputPort("RowCount", "行数", PortDataType.Integer, Description = "行聚类或槽位行统计识别出的有效排布行数（单行模式固定为 1）。")]
[OutputPort("PerspectiveApplied", "已应用透视", PortDataType.Boolean, Description = "本次判定前是否成功构建并应用了 4 点单应性透视坐标变换。")]
[OutputPort("Diagnostics", "诊断信息", PortDataType.Any, Description = "汇总输入/过滤计数、实际生效分组模式、自动容差数值及失败原因列表的诊断字典。")]
[OutputPort("Message", "消息", PortDataType.String, Description = "人类可读的序列匹配成功摘要或具体的缺失、重复、数量与顺序不匹配原因说明。")]
[OperatorParam(
    "ExpectedLabels",
    "期望标签序列",
    "string",
    Description = "按顺序填写的期望标签，使用逗号分隔。",
    DefaultValue = "")]
[OperatorParam(
    "SortBy",
    "排序字段",
    "enum",
    Description = "判定前用于排序检测结果的字段。",
    DefaultValue = "CenterX",
    Options = new[]
    {
        "CenterX|中心 X",
        "CenterY|中心 Y",
        "TopY|顶部 Y",
        "Confidence|置信度",
        "Area|面积"
    })]
[OperatorParam(
    "Direction",
    "排序方向",
    "enum",
    Description = "排序后的方向。",
    DefaultValue = "Ascending",
    Options = new[]
    {
        "Ascending|升序",
        "Descending|降序",
        "LeftToRight|从左到右",
        "RightToLeft|从右到左",
        "TopToBottom|从上到下",
        "BottomToTop|从下到上"
    })]
[OperatorParam(
    "ExpectedCount",
    "期望数量",
    "int",
    Description = "期望检测数量；为 0 时从期望标签序列推导。",
    DefaultValue = 0,
    Min = 0,
    Max = 256)]
[OperatorParam(
    "MinConfidence",
    "最低置信度",
    "double",
    Description = "顺序判定前忽略低于该置信度的检测结果。",
    DefaultValue = 0.0,
    Min = 0.0,
    Max = 1.0)]
[OperatorParam(
    "AllowMissing",
    "允许缺失",
    "bool",
    Description = "期望标签缺失时是否仍判为匹配。",
    DefaultValue = false)]
[OperatorParam(
    "AllowDuplicate",
    "允许重复",
    "bool",
    Description = "标签重复时是否仍判为匹配。",
    DefaultValue = false)]
[OperatorParam(
    "GroupingMode",
    "分组模式",
    "enum",
    Description = "SingleRow 使用单行排序，RowCluster 按行分组，SlotAssignment 按槽位分配，Auto 优先使用槽位。",
    DefaultValue = "SingleRow",
    Options = new[]
    {
        "SingleRow|单行",
        "RowCluster|行聚类",
        "SlotAssignment|槽位分配",
        "Auto|自动"
    })]
[OperatorParam(
    "ExpectedSlots",
    "期望槽位",
    "string",
    Description = "期望槽位中心点，支持 JSON 数组或 x:y;x:y 简写。",
    DefaultValue = "")]
[OperatorParam(
    "RowTolerance",
    "行容差",
    "double",
    Description = "行聚类允许的最大 Y 偏差；0 表示自动。",
    DefaultValue = 0.0,
    Min = 0.0,
    Max = 5000.0)]
[OperatorParam(
    "SlotTolerance",
    "槽位容差",
    "double",
    Description = "分配到期望槽位的最大距离；0 表示自动。",
    DefaultValue = 0.0,
    Min = 0.0,
    Max = 5000.0)]
[OperatorParam(
    "PerspectiveSrcPointsJson",
    "透视源点 JSON",
    "string",
    Description = "可选的 4 点透视源点 JSON 数组。",
    DefaultValue = "")]
[OperatorParam(
    "PerspectiveDstPointsJson",
    "透视目标点 JSON",
    "string",
    Description = "可选的 4 点透视目标点 JSON 数组。",
    DefaultValue = "")]
public sealed class DetectionSequenceJudgeOperator : OperatorBase
{
    private static readonly string[] ValidSortBy =
    {
        "CenterX",
        "CenterY",
        "TopY",
        "Confidence",
        "Area"
    };

    private static readonly string[] ValidDirection =
    {
        "Ascending",
        "Descending",
        "LeftToRight",
        "RightToLeft",
        "TopToBottom",
        "BottomToTop"
    };

    private static readonly string[] ValidGroupingModes =
    {
        "SingleRow",
        "RowCluster",
        "SlotAssignment",
        "Auto"
    };

    public override OperatorType OperatorType => OperatorType.DetectionSequenceJudge;

    public DetectionSequenceJudgeOperator(ILogger<DetectionSequenceJudgeOperator> logger)
        : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (inputs == null || !inputs.TryGetValue("Detections", out var detectionValue))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Missing Detections input."));
        }

        var expectedLabels = ParseLabels(GetStringParam(@operator, "ExpectedLabels", string.Empty));
        var sortBy = NormalizeSortField(GetStringParam(@operator, "SortBy", "CenterX"));
        var direction = NormalizeDirection(GetStringParam(@operator, "Direction", "Ascending"));
        var groupingMode = NormalizeGroupingMode(GetStringParam(@operator, "GroupingMode", "SingleRow"));
        var configuredExpectedCount = GetIntParam(@operator, "ExpectedCount", 0, 0, 256);
        var minConfidence = GetDoubleParam(@operator, "MinConfidence", 0.0, 0.0, 1.0);
        var allowMissing = GetBoolParam(@operator, "AllowMissing", false);
        var allowDuplicate = GetBoolParam(@operator, "AllowDuplicate", false);
        var rowTolerance = GetDoubleParam(@operator, "RowTolerance", 0.0, 0.0, 5000.0);
        var slotTolerance = GetDoubleParam(@operator, "SlotTolerance", 0.0, 0.0, 5000.0);

        var rawDetections = DetectionOutputInspector.ExtractDetections(detectionValue);
        var filteredDetections = rawDetections
            .Where(detection => detection.Confidence >= minConfidence)
            .Select((detection, index) => SequenceDetection.Create(CloneDetection(detection), index))
            .ToList();

        if (!TryResolveSlotPoints(inputs, @operator, out var slotPoints, out var slotError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(slotError ?? "Failed to parse slot points."));
        }

        var perspective = ResolvePerspectiveContext(inputs, @operator, out var perspectiveError);
        if (!string.IsNullOrWhiteSpace(perspectiveError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(perspectiveError));
        }

        if (perspective.IsValid)
        {
            ApplyPerspective(filteredDetections, perspective);
            ApplyPerspective(slotPoints, perspective);
        }

        var resolvedGroupingMode = ResolveGroupingMode(groupingMode, slotPoints.Count, filteredDetections.Count, rowTolerance);
        var effectiveRowTolerance = ResolveRowTolerance(filteredDetections, rowTolerance);
        var effectiveSlotTolerance = ResolveSlotTolerance(filteredDetections, slotTolerance);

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
                    orderedDetections = SortSequenceDetections(filteredDetections, sortBy, direction);
                }
                else
                {
                    var slotOrder = BuildSlotOrder(slotPoints, direction, effectiveRowTolerance);
                    rowCount = CountPointRows(slotOrder, effectiveRowTolerance);
                    AssignToSlots(filteredDetections, slotOrder, expectedLabels, effectiveSlotTolerance, out assignment, out orderedDetections, out unassignedDetections);
                }
                break;
            case "RowCluster":
                var rowClusters = ClusterRows(filteredDetections, effectiveRowTolerance);
                rowCount = rowClusters.Count;
                orderedDetections = FlattenRows(rowClusters, sortBy, direction);
                break;
            default:
                orderedDetections = SortSequenceDetections(filteredDetections, sortBy, direction);
                break;
        }

        var actualOrder = orderedDetections
            .Select(detection => detection.Detection.Label)
            .Where(label => !string.IsNullOrWhiteSpace(label))
            .ToList();

        var expectedCount = configuredExpectedCount > 0
            ? configuredExpectedCount
            : expectedLabels.Count > 0
                ? expectedLabels.Count
                : slotPoints.Count;

        var missingLabels = ComputeMissingLabels(expectedLabels, actualOrder);
        var duplicateLabels = actualOrder
            .GroupBy(label => label, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToList();

        var reasons = new List<string>();
        if (rawDetections.Count == 0)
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

        if (!allowMissing && missingLabels.Count > 0)
        {
            reasons.Add($"Missing labels: {string.Join(", ", missingLabels)}.");
        }

        if (!allowDuplicate && duplicateLabels.Count > 0)
        {
            reasons.Add($"Duplicate labels: {string.Join(", ", duplicateLabels)}.");
        }

        if (expectedCount > 0 && IsCountMismatch(orderedDetections.Count, expectedCount, allowMissing, allowDuplicate))
        {
            reasons.Add($"Expected {expectedCount} detections but got {orderedDetections.Count}.");
        }

        if (expectedLabels.Count > 0 &&
            !MatchesExpectedOrder(expectedLabels, actualOrder, allowMissing, allowDuplicate))
        {
            reasons.Add($"Order mismatch. Actual: {FormatLabels(actualOrder)}.");
        }

        var isMatch = reasons.Count == 0;
        var message = isMatch
            ? $"Sequence matched: {FormatLabels(actualOrder)}."
            : string.Join(" ", reasons);
        var diagnostics = new Dictionary<string, object>
        {
            ["IsMatch"] = isMatch,
            ["ExpectedLabels"] = expectedLabels,
            ["ActualOrder"] = actualOrder,
            ["ReceivedCount"] = rawDetections.Count,
            ["FilteredCount"] = filteredDetections.Count,
            ["SortedCount"] = orderedDetections.Count,
            ["ExpectedCount"] = expectedCount,
            ["MissingLabels"] = missingLabels,
            ["DuplicateLabels"] = duplicateLabels,
            ["SortBy"] = sortBy,
            ["Direction"] = direction,
            ["GroupingModeRequested"] = groupingMode,
            ["GroupingModeResolved"] = resolvedGroupingMode,
            ["MinConfidence"] = minConfidence,
            ["AllowMissing"] = allowMissing,
            ["AllowDuplicate"] = allowDuplicate,
            ["RowTolerance"] = effectiveRowTolerance,
            ["SlotTolerance"] = effectiveSlotTolerance,
            ["SlotCount"] = slotPoints.Count,
            ["RowCount"] = rowCount,
            ["PerspectiveApplied"] = perspective.IsValid,
            ["PerspectiveSource"] = perspective.Source,
            ["Message"] = message
        };

        var result = new Dictionary<string, object>
        {
            ["IsMatch"] = isMatch,
            ["ActualOrder"] = actualOrder,
            ["Count"] = orderedDetections.Count,
            ["DetectionCount"] = orderedDetections.Count,
            ["MissingLabels"] = missingLabels,
            ["DuplicateLabels"] = duplicateLabels,
            ["SortedDetections"] = new DetectionList(orderedDetections.Select(x => x.Detection)),
            ["Assignment"] = assignment.Select(ToAssignmentDictionary).ToList(),
            ["UnassignedDetections"] = new DetectionList(unassignedDetections.Select(x => x.Detection)),
            ["SlotDistances"] = assignment.Select(x => x.Distance).ToArray(),
            ["ExpectedLabels"] = expectedLabels,
            ["ExpectedCount"] = expectedCount,
            ["RequiredMinConfidence"] = minConfidence,
            ["RowCount"] = rowCount,
            ["PerspectiveApplied"] = perspective.IsValid,
            ["Diagnostics"] = diagnostics,
            ["Message"] = message
        };

        return Task.FromResult(OperatorExecutionOutput.Success(result));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var sortBy = GetStringParam(@operator, "SortBy", "CenterX").Trim();
        if (!ValidSortBy.Contains(sortBy, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid($"SortBy must be one of: {string.Join(", ", ValidSortBy)}");
        }

        var direction = GetStringParam(@operator, "Direction", "Ascending").Trim();
        if (!ValidDirection.Contains(direction, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid($"Direction must be one of: {string.Join(", ", ValidDirection)}");
        }

        var groupingMode = GetStringParam(@operator, "GroupingMode", "SingleRow").Trim();
        if (!ValidGroupingModes.Contains(groupingMode, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid($"GroupingMode must be one of: {string.Join(", ", ValidGroupingModes)}");
        }

        var expectedCount = GetIntParam(@operator, "ExpectedCount", 0, 0, 256);
        if (expectedCount < 0)
        {
            return ValidationResult.Invalid("ExpectedCount must be greater than or equal to 0.");
        }

        var minConfidence = GetDoubleParam(@operator, "MinConfidence", 0.0, 0.0, 1.0);
        if (minConfidence < 0 || minConfidence > 1)
        {
            return ValidationResult.Invalid("MinConfidence must be between 0 and 1.");
        }

        var rowTolerance = GetDoubleParam(@operator, "RowTolerance", 0.0, 0.0, 5000.0);
        if (rowTolerance < 0)
        {
            return ValidationResult.Invalid("RowTolerance must be greater than or equal to 0.");
        }

        var slotTolerance = GetDoubleParam(@operator, "SlotTolerance", 0.0, 0.0, 5000.0);
        if (slotTolerance < 0)
        {
            return ValidationResult.Invalid("SlotTolerance must be greater than or equal to 0.");
        }

        var expectedSlots = GetStringParam(@operator, "ExpectedSlots", string.Empty);
        if (!string.IsNullOrWhiteSpace(expectedSlots) && !TryParsePointCollection(expectedSlots, out _))
        {
            return ValidationResult.Invalid("ExpectedSlots must be a JSON array or shorthand x:y;x:y list.");
        }

        var srcPointsJson = GetStringParam(@operator, "PerspectiveSrcPointsJson", string.Empty);
        var dstPointsJson = GetStringParam(@operator, "PerspectiveDstPointsJson", string.Empty);
        if ((string.IsNullOrWhiteSpace(srcPointsJson) ^ string.IsNullOrWhiteSpace(dstPointsJson)) ||
            (!string.IsNullOrWhiteSpace(srcPointsJson) && (!TryParsePointCollection(srcPointsJson, out var srcPoints) || srcPoints.Count < 4)) ||
            (!string.IsNullOrWhiteSpace(dstPointsJson) && (!TryParsePointCollection(dstPointsJson, out var dstPoints) || dstPoints.Count < 4)))
        {
            return ValidationResult.Invalid("Perspective source/destination points must be provided in pairs and contain at least 4 points.");
        }

        return ValidationResult.Valid();
    }

    private static List<SequenceDetection> SortSequenceDetections(IEnumerable<SequenceDetection> detections, string sortBy, string direction)
    {
        var normalizedSortBy = NormalizeSortBy(sortBy, direction);
        var descending = IsDescending(direction);
        var ordered = normalizedSortBy switch
        {
            "TopY" => descending
                ? detections.OrderByDescending(GetTopY).ThenBy(detection => detection.EvalX)
                : detections.OrderBy(GetTopY).ThenBy(detection => detection.EvalX),
            "CenterY" => descending
                ? detections.OrderByDescending(detection => detection.EvalY).ThenBy(detection => detection.EvalX)
                : detections.OrderBy(detection => detection.EvalY).ThenBy(detection => detection.EvalX),
            "Confidence" => descending
                ? detections.OrderByDescending(detection => detection.Detection.Confidence).ThenBy(detection => detection.EvalX)
                : detections.OrderBy(detection => detection.Detection.Confidence).ThenBy(detection => detection.EvalX),
            "Area" => descending
                ? detections.OrderByDescending(detection => detection.Detection.Area).ThenBy(detection => detection.EvalX)
                : detections.OrderBy(detection => detection.Detection.Area).ThenBy(detection => detection.EvalX),
            _ => descending
                ? detections.OrderByDescending(detection => detection.EvalX).ThenBy(detection => detection.EvalY)
                : detections.OrderBy(detection => detection.EvalX).ThenBy(detection => detection.EvalY)
        };

        return ordered.ToList();
    }

    private static double GetTopY(SequenceDetection detection)
    {
        return detection.EvalY - (detection.Detection.Height / 2.0);
    }

    private static List<List<SequenceDetection>> ClusterRows(IReadOnlyList<SequenceDetection> detections, double tolerance)
    {
        if (detections.Count == 0)
        {
            return new List<List<SequenceDetection>>();
        }

        var rows = new List<List<SequenceDetection>>();
        foreach (var detection in detections.OrderBy(x => x.EvalY).ThenBy(x => x.EvalX))
        {
            var row = rows
                .Select(group => new { Group = group, AverageY = group.Average(item => item.EvalY) })
                .OrderBy(item => Math.Abs(item.AverageY - detection.EvalY))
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

    private static List<SequenceDetection> FlattenRows(IReadOnlyList<List<SequenceDetection>> rows, string sortBy, string direction)
    {
        var sortedRows = direction.Equals("BottomToTop", StringComparison.OrdinalIgnoreCase)
            ? rows.OrderByDescending(row => row.Average(item => item.EvalY))
            : rows.OrderBy(row => row.Average(item => item.EvalY));

        var flattened = new List<SequenceDetection>();
        foreach (var row in sortedRows)
        {
            flattened.AddRange(SortSequenceDetections(row, sortBy, direction));
        }

        return flattened;
    }

    private static List<Point2f> BuildSlotOrder(IReadOnlyList<Point2f> slots, string direction, double rowTolerance)
    {
        if (slots.Count == 0)
        {
            return new List<Point2f>();
        }

        var rows = new List<List<Point2f>>();
        foreach (var slot in slots.OrderBy(point => point.Y).ThenBy(point => point.X))
        {
            var row = rows
                .Select(group => new { Group = group, AverageY = group.Average(point => point.Y) })
                .OrderBy(item => Math.Abs(item.AverageY - slot.Y))
                .FirstOrDefault(item => Math.Abs(item.AverageY - slot.Y) <= rowTolerance);

            if (row == null)
            {
                rows.Add(new List<Point2f> { slot });
            }
            else
            {
                row.Group.Add(slot);
            }
        }

        var sortedRows = direction.Equals("BottomToTop", StringComparison.OrdinalIgnoreCase)
            ? rows.OrderByDescending(row => row.Average(point => point.Y))
            : rows.OrderBy(row => row.Average(point => point.Y));
        var descendingX = direction.Equals("RightToLeft", StringComparison.OrdinalIgnoreCase) || direction.Equals("Descending", StringComparison.OrdinalIgnoreCase);

        var ordered = new List<Point2f>();
        foreach (var row in sortedRows)
        {
            ordered.AddRange(descendingX ? row.OrderByDescending(point => point.X) : row.OrderBy(point => point.X));
        }

        return ordered;
    }

    private static int CountPointRows(IReadOnlyList<Point2f> points, double rowTolerance)
    {
        if (points.Count == 0)
        {
            return 0;
        }

        var rows = new List<double>();
        foreach (var point in points.OrderBy(point => point.Y))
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
        IReadOnlyList<Point2f> slotOrder,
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

    internal static string NormalizeGroupingMode(string? groupingMode)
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

    internal static string NormalizeSortField(string? sortBy)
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

    internal static string NormalizeDirection(string? direction)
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

    internal static string NormalizeSortBy(string? sortBy, string? direction)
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
        foreach (var actualLabel in actualOrder)
        {
            if (allowDuplicate && ContainsLabel(expectedLabels, actualLabel, expectedIndex))
            {
                continue;
            }

            var matched = false;
            while (expectedIndex < expectedLabels.Count)
            {
                if (string.Equals(expectedLabels[expectedIndex], actualLabel, StringComparison.OrdinalIgnoreCase))
                {
                    matched = true;
                    expectedIndex++;
                    break;
                }

                if (!allowMissing)
                {
                    return false;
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

    private static bool ContainsLabel(IReadOnlyList<string> labels, string label, int endExclusive)
    {
        for (var i = 0; i < Math.Min(endExclusive, labels.Count); i++)
        {
            if (string.Equals(labels[i], label, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static DetectionResult CloneDetection(DetectionResult detection)
    {
        return new DetectionResult(detection.Label, detection.Confidence, detection.X, detection.Y, detection.Width, detection.Height);
    }

    private static string FormatLabels(IReadOnlyCollection<string> labels)
    {
        return labels.Count == 0 ? "<empty>" : string.Join(" -> ", labels);
    }

    private static Dictionary<string, object> ToAssignmentDictionary(AssignmentRecord assignment)
    {
        return new Dictionary<string, object>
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
    }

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

    private bool TryResolveSlotPoints(
        Dictionary<string, object>? inputs,
        Operator @operator,
        out List<Point2f> points,
        out string? error)
    {
        points = new List<Point2f>();
        error = null;

        if (inputs != null &&
            inputs.TryGetValue("SlotPoints", out var rawInput))
        {
            if (!TryParsePointCollection(rawInput, out var inputPoints))
            {
                if (IsExplicitlyEmptyPointCollection(rawInput))
                {
                    return true;
                }

                error = "SlotPoints input contains invalid point data; each point must provide numeric x and y.";
                return false;
            }

            points = inputPoints;
            return true;
        }

        var expectedSlots = GetStringParam(@operator, "ExpectedSlots", string.Empty);
        if (string.IsNullOrWhiteSpace(expectedSlots))
        {
            return true;
        }

        if (!TryParsePointCollection(expectedSlots, out var parameterPoints))
        {
            error = "ExpectedSlots must be a valid point list; each point must provide numeric x and y.";
            return false;
        }

        points = parameterPoints;
        return true;
    }

    private static bool IsExplicitlyEmptyPointCollection(object? raw)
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

    private PerspectiveContext ResolvePerspectiveContext(Dictionary<string, object>? inputs, Operator @operator, out string? error)
    {
        error = null;

        if (!TryResolvePointSet(inputs, @operator, "PerspectiveSrcPoints", "PerspectiveSrcPointsJson", out var srcPoints, out var srcProvided, out var srcError))
        {
            error = srcError;
            return PerspectiveContext.Empty;
        }

        if (!TryResolvePointSet(inputs, @operator, "PerspectiveDstPoints", "PerspectiveDstPointsJson", out var dstPoints, out var dstProvided, out var dstError))
        {
            error = dstError;
            return PerspectiveContext.Empty;
        }

        if (srcProvided ^ dstProvided)
        {
            error = "Perspective source/destination points must be provided in pairs and contain at least 4 points.";
            return PerspectiveContext.Empty;
        }

        if (!srcProvided)
        {
            return PerspectiveContext.Empty;
        }

        using var transform = Cv2.GetPerspectiveTransform(srcPoints.Take(4).ToArray(), dstPoints.Take(4).ToArray());
        var coeffs = ExtractHomographyCoefficients(transform);
        return new PerspectiveContext(coeffs, "PerspectiveTransform");
    }

    private static double[]? ExtractHomographyCoefficients(Mat transform)
    {
        if (transform == null || transform.Empty() || transform.Rows < 3 || transform.Cols < 3)
        {
            return null;
        }

        return new[]
        {
            transform.At<double>(0, 0), transform.At<double>(0, 1), transform.At<double>(0, 2),
            transform.At<double>(1, 0), transform.At<double>(1, 1), transform.At<double>(1, 2),
            transform.At<double>(2, 0), transform.At<double>(2, 1), transform.At<double>(2, 2)
        };
    }

    private static void ApplyPerspective(IEnumerable<SequenceDetection> detections, PerspectiveContext perspective)
    {
        if (perspective.Coefficients == null)
            return;

        foreach (var detection in detections)
        {
            var corrected = TransformPoint(new Point2d(detection.EvalX, detection.EvalY), perspective.Coefficients);
            detection.EvalX = corrected.X;
            detection.EvalY = corrected.Y;
        }
    }

    private static void ApplyPerspective(IList<Point2f> points, PerspectiveContext perspective)
    {
        if (perspective.Coefficients == null)
            return;

        for (var i = 0; i < points.Count; i++)
        {
            var corrected = TransformPoint(new Point2d(points[i].X, points[i].Y), perspective.Coefficients);
            points[i] = new Point2f((float)corrected.X, (float)corrected.Y);
        }
    }

    private static Point2d TransformPoint(Point2d point, double[] coeffs)
    {
        var m00 = coeffs[0];
        var m01 = coeffs[1];
        var m02 = coeffs[2];
        var m10 = coeffs[3];
        var m11 = coeffs[4];
        var m12 = coeffs[5];
        var m20 = coeffs[6];
        var m21 = coeffs[7];
        var m22 = coeffs[8];

        var denominator = (m20 * point.X) + (m21 * point.Y) + m22;
        if (Math.Abs(denominator) < 1e-9)
        {
            return point;
        }

        var x = ((m00 * point.X) + (m01 * point.Y) + m02) / denominator;
        var y = ((m10 * point.X) + (m11 * point.Y) + m12) / denominator;
        return new Point2d(x, y);
    }

    private static Mat CloneMatrix(Mat transform)
    {
        var cloned = new Mat();
        transform.CopyTo(cloned);
        return cloned;
    }

    private bool TryResolvePointSet(
        Dictionary<string, object>? inputs,
        Operator @operator,
        string inputPort,
        string jsonParamName,
        out List<Point2f> points,
        out bool provided,
        out string? error)
    {
        points = new List<Point2f>();
        provided = false;
        error = null;

        if (inputs != null && inputs.TryGetValue(inputPort, out var rawInput))
        {
            provided = true;

            if (!TryParsePointCollection(rawInput, out var parsedInput))
            {
                error = $"{inputPort} contains invalid point data; each point must provide numeric x and y.";
                return false;
            }

            if (parsedInput.Count < 4)
            {
                error = $"{inputPort} must contain at least 4 points.";
                return false;
            }

            points = parsedInput;
            return true;
        }

        var json = GetStringParam(@operator, jsonParamName, string.Empty);
        if (string.IsNullOrWhiteSpace(json))
        {
            return true;
        }

        provided = true;
        if (!TryParsePointCollection(json, out var parsedJson))
        {
            error = $"{jsonParamName} contains invalid point data; each point must provide numeric x and y.";
            return false;
        }

        if (parsedJson.Count < 4)
        {
            error = $"{jsonParamName} must contain at least 4 points.";
            return false;
        }

        points = parsedJson;
        return true;
    }

    private static bool TryParsePointCollection(object? raw, out List<Point2f> points)
    {
        points = new List<Point2f>();
        switch (raw)
        {
            case null:
                return false;
            case string text when TryParsePointString(text, out points):
                return points.Count > 0;
            case IEnumerable<Position> positions:
                points = positions.Select(position => new Point2f((float)position.X, (float)position.Y)).ToList();
                return points.Count > 0;
            case IEnumerable<Point2f> point2Fs:
                points = point2Fs.ToList();
                return points.Count > 0;
            case IEnumerable<Point> cvPoints:
                points = cvPoints.Select(point => new Point2f(point.X, point.Y)).ToList();
                return points.Count > 0;
            case IEnumerable<object> list:
                foreach (var item in list)
                {
                    if (!TryParsePoint(item, out var point))
                    {
                        return false;
                    }

                    points.Add(point);
                }

                return points.Count > 0;
            default:
                return false;
        }
    }

    private static bool TryParsePointString(string raw, out List<Point2f> points)
    {
        points = new List<Point2f>();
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
                    if (!TryParsePoint(element, out var point))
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

            if (!float.TryParse(parts[0], NumberStyles.Any, CultureInfo.InvariantCulture, out var x) ||
                !float.TryParse(parts[1], NumberStyles.Any, CultureInfo.InvariantCulture, out var y))
            {
                return false;
            }

            points.Add(new Point2f(x, y));
        }

        return points.Count > 0;
    }

    private static bool TryParsePoint(object? raw, out Point2f point)
    {
        point = default;
        switch (raw)
        {
            case null:
                return false;
            case Point2f point2F:
                point = point2F;
                return true;
            case Point cvPoint:
                point = new Point2f(cvPoint.X, cvPoint.Y);
                return true;
            case Position position:
                point = new Point2f((float)position.X, (float)position.Y);
                return true;
            case IDictionary<string, object> dict:
                if (TryGetFloat(dict, "X", out var x) && TryGetFloat(dict, "Y", out var y))
                {
                    point = new Point2f(x, y);
                    return true;
                }

                return false;
            case JsonElement element:
                return TryParsePoint(element, out point);
            default:
                return false;
        }
    }

    private static bool TryParsePoint(JsonElement element, out Point2f point)
    {
        point = default;
        if (element.ValueKind == JsonValueKind.Array && element.GetArrayLength() >= 2)
        {
            if (!TryParseElementAsFloat(element[0], out var x) || !TryParseElementAsFloat(element[1], out var y))
            {
                return false;
            }

            point = new Point2f(x, y);
            return true;
        }

        if (element.ValueKind == JsonValueKind.Object)
        {
            if (!TryGetPropertyAsFloat(element, out var x, "x", "X") ||
                !TryGetPropertyAsFloat(element, out var y, "y", "Y"))
            {
                return false;
            }

            point = new Point2f(x, y);
            return true;
        }

        return false;
    }

    private static bool TryParseElementAsFloat(JsonElement element, out float value)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Number:
                value = element.GetSingle();
                return true;
            case JsonValueKind.String:
                return float.TryParse(element.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out value);
            default:
                value = 0f;
                return false;
        }
    }

    private static bool TryGetPropertyAsFloat(JsonElement element, out float value, params string[] names)
    {
        value = 0f;
        foreach (var name in names)
        {
            if (element.TryGetProperty(name, out var propertyValue) &&
                TryParseElementAsFloat(propertyValue, out value))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryGetFloat(IDictionary<string, object> dict, string key, out float value)
    {
        value = 0f;
        var entry = dict.FirstOrDefault(pair => pair.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(entry.Key) || entry.Value == null)
        {
            return false;
        }

        return entry.Value switch
        {
            float floatValue => (value = floatValue) == floatValue,
            double doubleValue => (value = (float)doubleValue) == (float)doubleValue,
            int intValue => (value = intValue) == intValue,
            long longValue => (value = longValue) == longValue,
            _ => float.TryParse(entry.Value.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out value)
        };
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

    private sealed record AssignmentRecord(int SlotIndex, string ExpectedLabel, SequenceDetection? Detection, double SlotX, double SlotY, double Distance);

    private sealed record PerspectiveContext(double[]? Coefficients, string Source)
    {
        public static readonly PerspectiveContext Empty = new(null, "None");
        public bool IsValid => Coefficients is { Length: 9 };
    }
}
