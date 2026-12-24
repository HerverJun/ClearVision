using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;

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
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "位姿驱动 ROI 矩形变换",
    CoreApi = "RoiTransformCore（TryExecute / TryParseBaseRoi / TryResolveMatchPose / TryTransformRoi）",
    ImplementationStrategy = "以文化无关（InvariantCulture）与有限性门禁（double.IsFinite）严格解析 MatchIndex、AngleConvention、基准矩形 BaseRoi 及上游单目标或序列匹配位姿（兼容大小写无关字典、只读字典、JsonElement、强类型视觉值对象及匿名包围盒），将输入角度统一归一化至 [-180°, 180°)，围绕基准 ROI 双精度几何中心按显式 AngleConvention（默认 ImageClockwise 图像系顺时针为正，与 PointAlignment/PointCorrection/PositionCorrection 一致；可选 OpenCvCounterClockwise 兼容 Cv2.GetRotationMatrix2D 逆时针正角约定）执行象限精确三角旋转缩放（消除 90°/180° 浮点外扩毛刺与奇数尺寸半像素偏差）并平移至匹配中心，经 32 位整型溢出防护后输出轴对齐外接整数矩形 SearchRegion。",
    TimeComplexity = "O(I+C)，其中 I 为定位到 MatchIndex 的遍历步数，C 为角点或字典字段数",
    TypicalLatency = "< 0.05 ms（零原生图像分配的纯托管双精度标量几何运算）",
    SpaceComplexity = "O(C)（归一化字段字典）",
    SuitableUseCases = new[]
    {
        "将形状匹配、模板匹配、平面匹配或目标检测输出的位姿桥接转换为下游卡尺、边缘或缺陷算子的动态跟随搜索窗口。",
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
        "算子不接收图像输入端口，不在内部将 SearchRegion 裁剪至图像边界内（交由下游含图像算子裁剪）；有限的非正缩放系数（Scale <= 0）会自动重置为 1.0，而非有限坐标/角度/尺度、畸形 BaseRoi（Width/Height <= 0）、MatchIndex 越界或 32 位整型范围溢出均严格失败关闭。"
    },
    Dependencies = new[] { "RoiTransformCore" }
)]
[OperatorGenerationDependency(typeof(RoiTransformCore))]
[InputPort("BaseRoi", "基准ROI", PortDataType.Rectangle, IsRequired = true, Description = "示教基准矩形区域，支持 OpenCvSharp.Rect、RegionOfInterest、JsonElement 或包含正整数 Width/Height 与整数 X/Y 的字典。")]
[InputPort("Matches", "匹配位姿", PortDataType.Any, IsRequired = true, Description = "上游匹配结果对象/字典或匹配序列（支持字典、只读字典、JsonElement、Position、Point/Point2f/Point2d、DetectionResult 等），提取中心点及可选 Angle、Scale。")]
[OutputPort("SearchRegion", "跟踪搜索区域", PortDataType.Rectangle, Description = "按目标位姿变换后的轴对齐整数外接矩形字典（含 X、Y、Width、Height 四个整型字段）。")]
[OperatorParam("MatchIndex", "Match Index", "int", DefaultValue = RoiTransformCore.DefaultMatchIndex, Min = RoiTransformCore.MinMatchIndex, Max = RoiTransformCore.MaxMatchIndex, Description = "选取目标的从零开始索引（0~100，默认 0 取首个目标；单目标输入仅允许索引 0）。")]
[OperatorParam(
    "AngleConvention",
    "角度正方向约定",
    "enum",
    DefaultValue = RoiTransformCore.DefaultAngleConvention,
    Options = new[]
    {
        "ImageClockwise|图像顺时针(与定位纠偏一致)",
        "OpenCvCounterClockwise|OpenCV逆时针(GetRotationMatrix2D)"
    },
    Description = "输入匹配角度的正方向约定（均归一化至 [-180°, 180°)）：ImageClockwise 为图像坐标系 Y 轴向下顺时针为正（与 PointAlignment/PointCorrection/PositionCorrection 一致，默认）；OpenCvCounterClockwise 为 OpenCV GetRotationMatrix2D 逆时针为正（兼容模板/形状匹配角度）。")]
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
        cancellationToken.ThrowIfCancellationRequested();

        if (!RoiTransformCore.TryExecute(@operator, inputs, out var result, out var error))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(error));
        }

        var searchRegion = result.SearchRegion;
        var output = new Dictionary<string, object>
        {
            ["SearchRegion"] = new Dictionary<string, object>
            {
                ["X"] = searchRegion.X,
                ["Y"] = searchRegion.Y,
                ["Width"] = searchRegion.Width,
                ["Height"] = searchRegion.Height
            }
        };

        return Task.FromResult(OperatorExecutionOutput.Success(output));
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        RoiTransformCore.ValidateParameters(@operator);
}
