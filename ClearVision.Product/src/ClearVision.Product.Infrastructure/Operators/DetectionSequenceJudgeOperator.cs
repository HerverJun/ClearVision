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
    Version = "1.0.2")]
[OperatorGenerationDependency(typeof(DetectionSequenceJudgeCore))]
[OperatorGenerationDependency(typeof(DetectionOutputInspector))]
[AlgorithmInfo(
    Name = "多目标空间排序、槽位分配与标签序列判定",
    CoreApi = "DetectionOutputInspector 解析 -> 可选纯托管 Hartley 预归一化 4 点单应透视校正 -> 单行/行聚类/匈牙利槽位分配排序 -> 序列一致性校验",
    ImplementationStrategy = "对上游检测框列表执行有限性与非负尺寸校验并按 MinConfidence 过滤后，可选应用纯托管 IEEE-754 双精度 Hartley 各向同性预归一化 4 点单应透视变换将检测中心与槽位点投影到标准平面；根据 GroupingMode 执行单行确定性破平局排序、自适应 Y 容差多行聚类展平或匈牙利全局最小代价槽位容差匹配分配，再比对期望标签序列 ExpectedLabels 与期望数量，输出缺失/重复标签与完整诊断信息。",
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
    Dependencies = new string[0]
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
    DefaultValue = "",
    IsRequired = false)]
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
    DefaultValue = "",
    IsRequired = false)]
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
    DefaultValue = "",
    IsRequired = false)]
[OperatorParam(
    "PerspectiveDstPointsJson",
    "透视目标点 JSON",
    "string",
    Description = "可选的 4 点透视目标点 JSON 数组。",
    DefaultValue = "",
    IsRequired = false)]
[OperatorParameterRule(
    "SortBy",
    DisabledWhenAll = new[] { "GroupingMode==SlotAssignment" },
    HiddenWhenAll = new[] { "GroupingMode==SlotAssignment" },
    IgnoredWhenAll = new[] { "GroupingMode==SlotAssignment" },
    ReasonCode = "GROUPING_MODE_SORT")]
[OperatorParameterRule(
    "RowTolerance",
    DisabledWhenAll = new[] { "GroupingMode==SingleRow" },
    HiddenWhenAll = new[] { "GroupingMode==SingleRow" },
    IgnoredWhenAll = new[] { "GroupingMode==SingleRow" },
    ReasonCode = "GROUPING_MODE_ROW_TOLERANCE")]
[OperatorParameterRule(
    "ExpectedSlots",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    DisabledWhenAny = new[] { "GroupingMode==SingleRow", "GroupingMode==RowCluster" },
    HiddenWhenAny = new[] { "GroupingMode==SingleRow", "GroupingMode==RowCluster" },
    IgnoredWhenAny = new[] { "GroupingMode==SingleRow", "GroupingMode==RowCluster" },
    SatisfiedByInputPorts = new[] { "SlotPoints" },
    ReasonCode = "GROUPING_MODE_SLOTS")]
[OperatorParameterRule(
    "SlotTolerance",
    DisabledWhenAny = new[] { "GroupingMode==SingleRow", "GroupingMode==RowCluster" },
    HiddenWhenAny = new[] { "GroupingMode==SingleRow", "GroupingMode==RowCluster" },
    IgnoredWhenAny = new[] { "GroupingMode==SingleRow", "GroupingMode==RowCluster" },
    ReasonCode = "GROUPING_MODE_SLOTS")]
[OperatorParameterRule(
    "PerspectiveSrcPointsJson",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    SatisfiedByInputPorts = new[] { "PerspectiveSrcPoints" },
    ReasonCode = "PERSPECTIVE_SRC_POINTS")]
[OperatorParameterRule(
    "PerspectiveDstPointsJson",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    SatisfiedByInputPorts = new[] { "PerspectiveDstPoints" },
    ReasonCode = "PERSPECTIVE_DST_POINTS")]
public sealed class DetectionSequenceJudgeOperator : OperatorBase
{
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
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryNormalizeInputsInPlace(inputs, out var normalizedInputs, out var inputKeyError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(inputKeyError));
        }

        if (normalizedInputs == null || !normalizedInputs.TryGetValue("Detections", out var detectionValue))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Missing Detections input."));
        }

        var hasSlotPointsPort = normalizedInputs.ContainsKey("SlotPoints");
        var hasPerspectiveSrcPort = normalizedInputs.ContainsKey("PerspectiveSrcPoints");
        var hasPerspectiveDstPort = normalizedInputs.ContainsKey("PerspectiveDstPoints");

        if (!DetectionSequenceJudgeCore.TryValidateAndParseParameters(
                @operator,
                out var options,
                out var paramError,
                hasSlotPointsPort: hasSlotPointsPort,
                hasPerspectiveSrcPort: hasPerspectiveSrcPort,
                hasPerspectiveDstPort: hasPerspectiveDstPort) || options == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError ?? "Invalid operator parameters."));
        }

        var rawDetections = ExtractRawDetections(detectionValue);

        if (!TryResolveSlotPoints(normalizedInputs, options, out var slotPoints, out var slotError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(slotError ?? "Failed to parse slot points."));
        }

        var perspectiveContext = ResolvePerspectiveContext(normalizedInputs, options, out var perspectiveError);
        if (!string.IsNullOrWhiteSpace(perspectiveError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(perspectiveError));
        }

        var homography = perspectiveContext.IsValid
            ? new DetectionSequenceJudgeHomography(perspectiveContext.Coefficients!, perspectiveContext.Source)
            : DetectionSequenceJudgeHomography.Empty;

        var evalResult = DetectionSequenceJudgeCore.Evaluate(options, rawDetections, slotPoints, homography);
        if (!evalResult.IsSuccess)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(evalResult.ErrorMessage ?? "Sequence judgment failed."));
        }

        var result = new Dictionary<string, object>
        {
            ["IsMatch"] = evalResult.IsMatch,
            ["ActualOrder"] = evalResult.ActualOrder,
            ["Count"] = evalResult.Count,
            ["DetectionCount"] = evalResult.Count,
            ["MissingLabels"] = evalResult.MissingLabels,
            ["DuplicateLabels"] = evalResult.DuplicateLabels,
            ["SortedDetections"] = new DetectionList(evalResult.SortedDetections),
            ["Assignment"] = evalResult.Assignment,
            ["UnassignedDetections"] = new DetectionList(evalResult.UnassignedDetections),
            ["SlotDistances"] = evalResult.SlotDistances,
            ["ExpectedLabels"] = evalResult.ExpectedLabels,
            ["ExpectedCount"] = evalResult.ExpectedCount,
            ["RequiredMinConfidence"] = evalResult.RequiredMinConfidence,
            ["RowCount"] = evalResult.RowCount,
            ["PerspectiveApplied"] = evalResult.PerspectiveApplied,
            ["Diagnostics"] = evalResult.Diagnostics,
            ["Message"] = evalResult.Message
        };

        return Task.FromResult(OperatorExecutionOutput.Success(result));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return DetectionSequenceJudgeCore.TryValidateAndParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error ?? "Invalid parameters.");
    }

    internal static string NormalizeGroupingMode(string? groupingMode) =>
        DetectionSequenceJudgeCore.NormalizeGroupingMode(groupingMode);

    internal static string NormalizeSortField(string? sortBy) =>
        DetectionSequenceJudgeCore.NormalizeSortField(sortBy);

    internal static string NormalizeDirection(string? direction) =>
        DetectionSequenceJudgeCore.NormalizeDirection(direction);

    internal static string NormalizeSortBy(string? sortBy, string? direction) =>
        DetectionSequenceJudgeCore.NormalizeSortBy(sortBy, direction);

    private static List<DetectionResult> ExtractRawDetections(object? detectionValue)
    {
        return detectionValue switch
        {
            DetectionList list => list.Detections.ToList(),
            IEnumerable<DetectionResult> enumerable => enumerable.ToList(),
            _ => DetectionOutputInspector.ExtractDetections(detectionValue)
        };
    }

    private static readonly string[] CanonicalInputPorts =
    {
        "Detections",
        "SlotPoints",
        "PerspectiveSrcPoints",
        "PerspectiveDstPoints"
    };

    private static bool TryNormalizeInputsInPlace(
        Dictionary<string, object>? inputs,
        out Dictionary<string, object>? normalized,
        out string error)
    {
        normalized = null;
        error = string.Empty;
        if (inputs == null)
        {
            return true;
        }

        foreach (var canonical in CanonicalInputPorts)
        {
            string? matchedKey = null;
            foreach (var key in inputs.Keys)
            {
                if (!string.Equals(key?.Trim(), canonical, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (matchedKey is not null)
                {
                    error = $"Duplicate input port key detected for '{canonical}': '{matchedKey}' and '{key}'.";
                    return false;
                }

                matchedKey = key;
            }

            if (matchedKey is not null && !string.Equals(matchedKey, canonical, StringComparison.Ordinal))
            {
                var val = inputs[matchedKey];
                inputs.Remove(matchedKey);
                inputs[canonical] = val;
            }
        }

        var result = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in inputs)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                continue;
            }

            var trimmed = key.Trim();
            if (!result.TryAdd(trimmed, value))
            {
                error = $"Duplicate input port key detected: '{trimmed}'.";
                return false;
            }
        }

        normalized = result;
        return true;
    }

    private static bool TryResolveSlotPoints(
        Dictionary<string, object>? inputs,
        DetectionSequenceJudgeOptions options,
        out List<DetectionSequenceJudgePoint2D> points,
        out string? error)
    {
        points = new List<DetectionSequenceJudgePoint2D>();
        error = null;

        if (inputs != null && inputs.TryGetValue("SlotPoints", out var rawInput))
        {
            if (!TryParsePointCollection(rawInput, out var inputPoints))
            {
                if (DetectionSequenceJudgeCore.IsExplicitlyEmptyPointCollection(rawInput))
                {
                    return true;
                }

                error = "SlotPoints input contains invalid point data; each point must provide numeric x and y.";
                return false;
            }

            points = inputPoints;
            return true;
        }

        if (string.IsNullOrWhiteSpace(options.ExpectedSlots))
        {
            return true;
        }

        if (!DetectionSequenceJudgeCore.TryParsePointString(options.ExpectedSlots, out var parameterPoints))
        {
            error = "ExpectedSlots must be a valid point list; each point must provide numeric x and y.";
            return false;
        }

        points = parameterPoints;
        return true;
    }

    private static PerspectiveContext ResolvePerspectiveContext(
        Dictionary<string, object>? inputs,
        DetectionSequenceJudgeOptions options,
        out string? error)
    {
        error = null;

        if (!TryResolvePointSet(inputs, options.PerspectiveSrcPointsJson, "PerspectiveSrcPoints", "PerspectiveSrcPointsJson", out var srcPoints, out var srcProvided, out var srcError))
        {
            error = srcError;
            return PerspectiveContext.Empty;
        }

        if (!TryResolvePointSet(inputs, options.PerspectiveDstPointsJson, "PerspectiveDstPoints", "PerspectiveDstPointsJson", out var dstPoints, out var dstProvided, out var dstError))
        {
            error = dstError;
            return PerspectiveContext.Empty;
        }

        if (srcProvided ^ dstProvided)
        {
            error = "Perspective source/destination points must be provided in pairs and contain 4 valid points.";
            return PerspectiveContext.Empty;
        }

        if (!srcProvided)
        {
            return PerspectiveContext.Empty;
        }

        if (!DetectionSequenceJudgeCore.TryComputeHomography(srcPoints, dstPoints, out var homography, out var homographyError))
        {
            error = homographyError ?? "Failed to compute perspective homography from provided points.";
            return PerspectiveContext.Empty;
        }

        return new PerspectiveContext(homography.Coefficients, homography.Source);
    }

    private static bool TryResolvePointSet(
        Dictionary<string, object>? inputs,
        string jsonParamValue,
        string inputPort,
        string jsonParamName,
        out List<DetectionSequenceJudgePoint2D> points,
        out bool provided,
        out string? error)
    {
        points = new List<DetectionSequenceJudgePoint2D>();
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

            if (parsedInput.Count != 4)
            {
                error = $"{inputPort} must contain exactly 4 points.";
                return false;
            }

            points = parsedInput;
            return true;
        }

        if (string.IsNullOrWhiteSpace(jsonParamValue))
        {
            return true;
        }

        provided = true;
        if (!DetectionSequenceJudgeCore.TryParsePointString(jsonParamValue, out var parsedJson))
        {
            error = $"{jsonParamName} contains invalid point data; each point must provide numeric x and y.";
            return false;
        }

        if (parsedJson.Count != 4)
        {
            error = $"{jsonParamName} must contain exactly 4 points.";
            return false;
        }

        points = parsedJson;
        return true;
    }

    private static bool TryParsePointCollection(object? raw, out List<DetectionSequenceJudgePoint2D> points)
    {
        points = new List<DetectionSequenceJudgePoint2D>();
        switch (raw)
        {
            case null:
                return false;
            case string text when DetectionSequenceJudgeCore.TryParsePointString(text, out points):
                return points.Count > 0;
            case IEnumerable<Position> positions:
                points = positions.Select(p => new DetectionSequenceJudgePoint2D(p.X, p.Y)).ToList();
                return points.Count > 0 && points.All(p => p.IsFinite);
            case IEnumerable<DetectionSequenceJudgePoint2D> corePoints:
                points = corePoints.ToList();
                return points.Count > 0 && points.All(p => p.IsFinite);
            case IEnumerable<Point2f> point2Fs:
                points = point2Fs.Select(p => new DetectionSequenceJudgePoint2D(p.X, p.Y)).ToList();
                return points.Count > 0 && points.All(p => p.IsFinite);
            case IEnumerable<Point> cvPoints:
                points = cvPoints.Select(p => new DetectionSequenceJudgePoint2D(p.X, p.Y)).ToList();
                return points.Count > 0;
            case System.Text.Json.JsonElement jsonElement when jsonElement.ValueKind == System.Text.Json.JsonValueKind.Array:
                foreach (var item in jsonElement.EnumerateArray())
                {
                    if (!DetectionSequenceJudgeCore.TryParseJsonPoint(item, out var point) || !point.IsFinite)
                    {
                        return false;
                    }

                    points.Add(point);
                }

                return points.Count > 0;
            case IEnumerable<object> list:
                foreach (var item in list)
                {
                    if (!TryParsePoint(item, out var point) || !point.IsFinite)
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

    private static bool TryParsePoint(object? raw, out DetectionSequenceJudgePoint2D point)
    {
        point = default;
        switch (raw)
        {
            case null:
                return false;
            case DetectionSequenceJudgePoint2D corePoint:
                point = corePoint;
                return corePoint.IsFinite;
            case Point2f point2F:
                point = new DetectionSequenceJudgePoint2D(point2F.X, point2F.Y);
                return point.IsFinite;
            case Point cvPoint:
                point = new DetectionSequenceJudgePoint2D(cvPoint.X, cvPoint.Y);
                return true;
            case Position position:
                point = new DetectionSequenceJudgePoint2D(position.X, position.Y);
                return point.IsFinite;
            case IDictionary<string, object> dict:
                return DetectionSequenceJudgeCore.TryParseDictionaryPoint(dict, out point);
            case System.Text.Json.JsonElement element:
                return DetectionSequenceJudgeCore.TryParseJsonPoint(element, out point);
            default:
                return false;
        }
    }

    // Retained without any OpenCvSharp.Mat fields to satisfy Stage1P0RemediationRegressionTests.
    private sealed record PerspectiveContext(double[]? Coefficients, string Source)
    {
        public static readonly PerspectiveContext Empty = new(null, "None");
        public bool IsValid => Coefficients is { Length: 9 };
    }
}
