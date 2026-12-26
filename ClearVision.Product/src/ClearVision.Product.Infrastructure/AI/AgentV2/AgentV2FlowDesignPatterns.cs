using System.Text.Json.Serialization;

namespace ClearVision.Product.Infrastructure.AI.AgentV2;

/// <summary>
/// ClearVision 工业视觉精选编排范式知识库（按需检索，不膨胀系统提示词）。
/// 所有算子类型名与端口名严格对齐 docs/operators/catalog.json 真实定义。
/// </summary>
public static class AgentV2FlowDesignPatterns
{
    public sealed record FlowDesignPattern(
        string Id,
        string Name,
        string Summary,
        string[] Keywords,
        string[] Operators,
        string TopologyChain,
        string[] RecommendedConnections,
        string[] KeyParametersAndTips,
        string[] SuggestedPerturbations);

    private static readonly IReadOnlyList<FlowDesignPattern> Patterns =
    [
        new(
            Id: "positioning_followup",
            Name: "定位跟随防来料偏移（动态 ROI 跟随）",
            Summary: "工件来料存在平移/旋转偏移时，先用模板/形状匹配精定位，再经 RoiTransform 或 PositionCorrection 驱动下游卡尺/测量/检测，避免固定裁剪 ROI 切偏。",
            Keywords: ["定位", "跟随", "偏移", "旋转", "ROI", "位姿", "卡尺", "测量", "positioning", "followup", "roi", "alignment", "shift", "rotate"],
            Operators: ["ImageAcquisition", "RectangleRegion", "TemplateMatching", "ShapeMatching", "RoiTransform", "CaliperTool", "ResultJudgment"],
            TopologyChain: "ImageAcquisition(现场图) + ImageAcquisition(模板图) -> TemplateMatching/ShapeMatching -> RoiTransform(BaseRoi + Matches -> SearchRegion) -> CaliperTool/测量 -> ResultJudgment",
            RecommendedConnections:
            [
                "acq_scene.Image -> match.Image",
                "acq_tpl.Image -> match.Template",
                "roi_base.Rectangle -> roi_tf.BaseRoi",
                "match.Matches -> roi_tf.Matches",
                "acq_scene.Image -> caliper.Image",
                "roi_tf.SearchRegion -> caliper.SearchRegion",
                "caliper.Width -> judge.Value"
            ],
            KeyParametersAndTips:
            [
                "双图匹配务必建立两个独立 ImageAcquisition 节点（如 acq_scene 与 acq_tpl），切勿复用同一采集节点或留空 Template 端口。",
                "若存在角度旋转，优先 ShapeMatching / GradientShapeMatch / PyramidShapeMatch，并连 Matches -> RoiTransform.Matches。",
                "如果下游算子没有 SearchRegion 输入（如 BlobAnalysis），可结合 PositionCorrection 输出补偿后坐标，或使用 ConditionalBranch 在 IsMatch=false 时直接短路报 NG。"
            ],
            SuggestedPerturbations:
            [
                "translate_rotate_scale(dx=12, dy=-10, angleDeg=3.0) 验证来料平移旋转跟随是否稳定",
                "brightness_contrast(alpha=0.85, beta=-15) 验证定位匹配在暗光下是否失锁"
            ]),

        new(
            Id: "illumination_robust_blob",
            Name: "抗光照分割、筛选与计数判定",
            Summary: "针对产线光照起伏或背景渐暗导致固定灰度阈值崩塌的场景，采用光照校正/平滑 + 自适应阈值（或 Otsu）+ 形态学去噪 + BlobAnalysis（接彩色底图）+ 数值比较/结果判定。",
            Keywords: ["光照", "阴影", "亮度", "计数", "斑点", "分割", "二值化", "缺陷", "blob", "illumination", "threshold", "lighting", "count", "shading"],
            Operators: ["ImageAcquisition", "ShadingCorrection", "Filtering", "AdaptiveThreshold", "MorphologicalOperation", "BlobAnalysis", "Comparator", "ResultJudgment"],
            TopologyChain: "ImageAcquisition -> ShadingCorrection/Filtering -> AdaptiveThreshold -> MorphologicalOperation -> BlobAnalysis(Image + SourceImage) -> Comparator -> ResultJudgment",
            RecommendedConnections:
            [
                "acq.Image -> shade.Image",
                "shade.Image -> ath.Image",
                "ath.Image -> morph.Image",
                "morph.Image -> blob.Image",
                "acq.Image -> blob.SourceImage",
                "blob.BlobCount -> cmp.ValueA",
                "cmp.Result -> judge.Value"
            ],
            KeyParametersAndTips:
            [
                "避免裸用固定 Thresholding（除非背景恒定或开启 UseOtsu=true）；局部照度不均时优先 ShadingCorrection 或 ClaheEnhancement + AdaptiveThreshold。",
                "务必把原始 ImageAcquisition.Image 额外连入 BlobAnalysis.SourceImage，确保可视化框叠加在彩色原图上。",
                "通过 Comparator(Condition=Equal/InRange) 与 ResultJudgment 收口出明确 IsOk，并可绑定为流程 FinalDecisionBinding。"
            ],
            SuggestedPerturbations:
            [
                "brightness_contrast(alpha=0.8, beta=-20) 与 brightness_contrast(alpha=1.2, beta=20)",
                "lighting_gradient(direction=diagonal, strength=-0.35) 验证局部阴影抗干扰",
                "gaussian_noise(sigma=6) 验证小噪点是否被形态学与 MinArea 过滤"
            ]),

        new(
            Id: "multi_criteria_judgment",
            Name: "多特征融合计算、公差判定与分支路由",
            Summary: "需要同时检验多项指标（如尺寸区间 + 缺陷数为 0 + 颜色 ΔE 合格）时，利用 MathOperation/UnitConvert 换算，经多路 Comparator + LogicGate 融合，再由 ResultJudgment 与 ConditionalBranch 分流。",
            Keywords: ["多条件", "融合", "公差", "逻辑", "门", "分支", "换算", "计算", "OK", "NG", "multi", "criteria", "judgment", "logic", "comparator", "branch"],
            Operators: ["MathOperation", "UnitConvert", "Comparator", "LogicGate", "ResultJudgment", "ConditionalBranch"],
            TopologyChain: "检测/测量A -> UnitConvert/MathOperation -> ComparatorA ─┐\n                                                      ├─> LogicGate(AND) -> ResultJudgment -> ConditionalBranch(True/False)\n检测/测量B ──────────────────────────> ComparatorB ─┘",
            RecommendedConnections:
            [
                "measure_a.Width -> unit.Value",
                "unit.Result -> cmp_a.ValueA",
                "defect_b.DefectCount -> cmp_b.ValueA",
                "cmp_a.Result -> gate.InputA",
                "cmp_b.Result -> gate.InputB",
                "gate.Result -> judge.Value",
                "judge.IsOk -> branch.Value"
            ],
            KeyParametersAndTips:
            [
                "不要把多个检测分支散落悬空：用 Comparator 各自转成布尔值，再用 LogicGate(Operation=AND/OR) 汇合。",
                "将最终 ResultJudgment.IsOk 显式绑定到 finalDecisionJson（{\"sourceNode\":\"judge\",\"sourcePort\":\"IsOk\"}），这样「检测」页可直接出正式 OK/NG。",
                "需要输出结构化汇总文本或给上位机发报时，接 StringFormat 或 ResultOutput。"
            ],
            SuggestedPerturbations:
            [
                "组合轻度光照漂移 + 微小模糊，确认各路 Comparator 边界留有合理工程裕量而非卡在单图精确值上"
            ]),

        new(
            Id: "ai_postprocess_filter",
            Name: "AI / 无监督检出后处理（去重、筛选与排布判定）",
            Summary: "深度学习目标检测或无监督异常检测容易产生重叠框、边缘误报或需要校验器件排列顺序；通过 BoxNms 去重、BoxFilter 按面积/类别/ROI/置信度过滤，再接 DetectionSequenceJudge 或 Comparator + ResultJudgment。",
            Keywords: ["深度学习", "AI", "目标检测", "筛选", "去重", "NMS", "顺序", "线序", "异常", "deep", "ai", "box", "nms", "filter", "sequence", "anomaly"],
            Operators: ["ImageAcquisition", "DeepLearning", "BoxNms", "BoxFilter", "DetectionSequenceJudge", "Comparator", "ResultJudgment"],
            TopologyChain: "ImageAcquisition -> DeepLearning -> BoxNms -> BoxFilter -> DetectionSequenceJudge / (Comparator -> ResultJudgment)",
            RecommendedConnections:
            [
                "acq.Image -> dl.Image",
                "dl.DetectionList -> nms.Detections",
                "acq.Image -> nms.SourceImage",
                "nms.Detections -> filter.Detections",
                "acq.Image -> filter.Image",
                "filter.Count -> cmp.ValueA",
                "cmp.Result -> judge.Value"
            ],
            KeyParametersAndTips:
            [
                "重叠候选框先经 BoxNms(IouThreshold/ScoreThreshold) 抑制，再用 BoxFilter 过滤无关类别、过小面积或 ROI 外误检。",
                "涉及插槽/线序/固定排布检验时，直接将筛选后的 Detections 接入 DetectionSequenceJudge 并配置 ExpectedLabels 与 Direction。",
                "若同时存在传统算法与深度学习两路判定，可用 DualModalVoting(DLResult + TraditionalResult -> IsOk) 投票降低单模态误杀。"
            ],
            SuggestedPerturbations:
            [
                "occlusion(wRatio=0.08, hRatio=0.08) 或 glare 验证局部反光/遮挡下的误报过滤",
                "color_shift / brightness_contrast 验证光照色温变化下置信度裕量"
            ]),

        new(
            Id: "fault_tolerant_fallback",
            Name: "质量门控与空目标安全分支兜底",
            Summary: "产线偶发无料、极端模糊、识码失败或匹配丢失时，通过 SharpnessEvaluation（清晰度评估）、Comparator / LogicGate 质量门控与 ConditionalBranch / ResultJudgment 明确收口出 NG 告警分流，避免误把模糊帧或空目标判成 OK。",
            Keywords: ["容错", "门控", "兜底", "无料", "失败", "分支", "清晰度", "模糊", "fallback", "fault", "tolerant", "branch", "sharpness", "gating"],
            Operators: ["SharpnessEvaluation", "Comparator", "LogicGate", "ConditionalBranch", "ResultJudgment", "StringFormat"],
            TopologyChain: "ImageAcquisition ─┬─> SharpnessEvaluation(IsSharp) ───────┐\n                  └─> 核心检测 -> Comparator(Result) ──┴─> LogicGate(AND) -> ResultJudgment -> ConditionalBranch(True/False 标量分流)",
            RecommendedConnections:
            [
                "acq.Image -> sharp.Image",
                "acq.Image -> detect.Image",
                "sharp.IsSharp -> gate.InputA",
                "detect_cmp.Result -> gate.InputB",
                "gate.Result -> judge.Value",
                "judge.IsOk -> branch.Value"
            ],
            KeyParametersAndTips:
            [
                "注意 ConditionalBranch 的 True/False 输出透传的是输入端口 Value 的原数据：不要把布尔值（如 sharp.IsSharp）连入 branch.Value 后再将 branch.True 接到下游算子的 Image 端口；若需拦截虚焦帧，请将 sharp.IsSharp 与检测结果经 LogicGate(AND) 融合，或用 sharp.IsSharp 经 ConditionalBranch 控制标量输出/报警分支。",
                "对定位匹配（IsMatch）、识码（CodeCount > 0）或解析状态（IsSuccess）等可能出现空目标的环节，务必接入 Comparator + LogicGate/ConditionalBranch 显式输出安全 NG，不要把 TryCatch 当作异常捕获器（TryCatch 仅为历史兼容的 Try 同步透传节点，不捕获下游算子异常）。",
                "使用 ConditionalBranch 门控后置写设备或文本格式化时，确保 True/False 端口只连接与 Value 类型兼容的下游端口。"
            ],
            SuggestedPerturbations:
            [
                "gaussian_blur(kernelSize=9) / motion_blur(length=11) 验证虚焦/拖影工况是否安全兜底",
                "occlusion(wRatio=0.25, hRatio=0.25) 验证目标残缺时是否明确判 NG 而不报错崩溃"
            ]),

        new(
            Id: "geometry_and_stats",
            Name: "多目标几何关系测量与过程统计（SPC/Cpk）",
            Summary: "涉及多个特征点/线/圆之间的几何距离角度计算、多路数值汇总或产线趋势监控（Mean/StdDev/Cpk）时，组合 PointSetTool、ArrayIndexer、GeoMeasurement、Aggregator 与 Statistics。",
            Keywords: ["几何", "点集", "数组", "索引", "聚合", "统计", "CPK", "均值", "标准差", "尺寸", "距离", "角度", "geometry", "stats", "statistics", "point", "array", "aggregator"],
            Operators: ["PointSetTool", "ArrayIndexer", "GeoMeasurement", "LineLineDistance", "PointLineDistance", "Aggregator", "Statistics", "ResultJudgment"],
            TopologyChain: "特征提取(点/线/圆/轮廓) -> PointSetTool / ArrayIndexer -> GeoMeasurement / Aggregator -> Statistics(Mean/StdDev/Cpk) -> ResultJudgment",
            RecommendedConnections:
            [
                "arc1.Points -> pset.Points1",
                "arc2.Points -> pset.Points2",
                "line1.Line -> dist.Line1",
                "line2.Line -> dist.Line2",
                "dist.Distance -> stats.Value",
                "stats.IsCapable -> judge.Value"
            ],
            KeyParametersAndTips:
            [
                "从列表输出（如检测列表/特征列表）取特定序号或极值项时，用 ArrayIndexer（支持按索引或标签筛选）。",
                "多路平行尺寸取最大/最小/平均时，用 Aggregator(Value1/Value2/Value3 -> MaxValue/MinValue/Average)。",
                "需要长期监控产线漂移与过程能力时，接 Statistics 配置 USL/LSL 输出 Mean、StdDev、Cpk 与 IsCapable。"
            ],
            SuggestedPerturbations:
            [
                "perspective(strength=0.05) 或 translate_rotate_scale 验证几何测量的像素漂移百分比是否在公差内",
                "gaussian_blur(kernelSize=3) 验证边缘亚像素定位精度退化程度"
            ]),

        new(
            Id: "device_closed_loop",
            Name: "工业相机 / PLC / TCP 安全闭环与产量计数",
            Summary: "完整产线联机流程：前置触发/PLC读 -> 视觉检测与 ResultJudgment -> ConditionalBranch 安全门禁 + VariableIncrement/CycleCounter 计数 + TypeConvert/StringFormat 格式化 -> PLC/TCP 写回。",
            Keywords: ["PLC", "TCP", "相机", "串口", "通信", "通讯", "闭环", "计数", "变量", "触发", "plc", "tcp", "camera", "modbus", "s7", "mc", "fins", "counter", "variable"],
            Operators: ["ListConfiguredDevices", "ImageAcquisition", "ResultJudgment", "ConditionalBranch", "VariableIncrement", "CycleCounter", "TypeConvert", "StringFormat", "ModbusCommunication", "SiemensS7Communication", "TcpCommunication"],
            TopologyChain: "PLC读/触发 -> ImageAcquisition(CameraId) -> 视觉算法 -> ResultJudgment -> ConditionalBranch -> [VariableIncrement(Run) + TypeConvert/StringFormat] -> PLC写 / TCP发",
            RecommendedConnections:
            [
                "judge.IsOk -> branch.Value",
                "judge.JudgmentValue -> conv.Input",
                "conv.AsInteger -> plc_write.Data",
                "judge.JudgmentResult -> fmt.Arg1",
                "fmt.Result -> tcp_send.Data"
            ],
            KeyParametersAndTips:
            [
                "务必先调用 ListConfiguredDevices 获取已授权 cameraId / profileId / address，严禁编造裸 IP 或端口。",
                "PLC/TCP 写节点上游必须经过 ResultJudgment 或 ConditionalBranch（否则触发 SAFETY_001 拦截）。",
                "沙盒已隔离支持 Run 作用域的 VariableWrite / VariableIncrement 与 CycleCounter，可直接调用 RunFlowOnImage（配 mockIoInputsJson）预演完整闭环。"
            ],
            SuggestedPerturbations:
            [
                "结合 mockIoInputsJson 注入正常/异常触发值，配合 RunRobustnessCheck 验证视觉判定波动不会误发错误 PLC 写信号"
            ])
    ];

    public static object Query(string? scenario)
    {
        if (string.IsNullOrWhiteSpace(scenario) ||
            string.Equals(scenario.Trim(), "all", StringComparison.OrdinalIgnoreCase))
        {
            return new
            {
                mode = "index",
                count = Patterns.Count,
                patterns = Patterns.Select(p => new
                {
                    id = p.Id,
                    name = p.Name,
                    summary = p.Summary,
                    operators = p.Operators,
                    topologyChain = p.TopologyChain
                }).ToArray(),
                usageHint = "传入具体范式 id（如 'illumination_robust_blob'）或业务关键词（如 '定位 偏移'、'多条件 判定'）可获取详细连线骨架、防坑要点与推荐扰动方案。"
            };
        }

        var raw = scenario.Trim();
        var exact = Patterns.FirstOrDefault(p => string.Equals(p.Id, raw, StringComparison.OrdinalIgnoreCase));
        if (exact != null)
        {
            return new
            {
                mode = "detail",
                matchedCount = 1,
                patterns = new[] { exact }
            };
        }

        var terms = raw.Split([' ', ',', '，', ';', '；', '/', '+'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var scored = Patterns
            .Select(p => (Pattern: p, Score: ScorePattern(p, terms)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .Take(3)
            .Select(x => x.Pattern)
            .ToArray();

        if (scored.Length == 0)
        {
            return new
            {
                mode = "fallback_index",
                matchedCount = 0,
                message = $"未直接匹配到关键词 '{raw}' 对应的范式，以下列出全部 7 套工业编排范式供参考：",
                patterns = Patterns.Select(p => new
                {
                    id = p.Id,
                    name = p.Name,
                    summary = p.Summary,
                    operators = p.Operators
                }).ToArray()
            };
        }

        return new
        {
            mode = "detail",
            matchedCount = scored.Length,
            patterns = scored
        };
    }

    private static int ScorePattern(FlowDesignPattern pattern, string[] terms)
    {
        var score = 0;
        foreach (var term in terms)
        {
            if (pattern.Id.Contains(term, StringComparison.OrdinalIgnoreCase)) score += 10;
            if (pattern.Name.Contains(term, StringComparison.OrdinalIgnoreCase)) score += 8;
            if (pattern.Keywords.Any(k => k.Contains(term, StringComparison.OrdinalIgnoreCase) || term.Contains(k, StringComparison.OrdinalIgnoreCase))) score += 6;
            if (pattern.Operators.Any(op => op.Contains(term, StringComparison.OrdinalIgnoreCase))) score += 5;
            if (pattern.Summary.Contains(term, StringComparison.OrdinalIgnoreCase)) score += 3;
        }
        return score;
    }
}
