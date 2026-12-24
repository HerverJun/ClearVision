// DebugOptions.cs
// 输出数据快照
// 作者：蘅芜君

namespace ClearVision.Product.Core.Services;

/// <summary>
/// 调试选项 - 用于流水线调试模式
/// </summary>
public class DebugOptions
{
    private static readonly HashSet<string> SupportedImageFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png",
        ".bmp",
        ".jpg",
        ".jpeg",
        ".webp",
        ".tif",
        ".tiff"
    };

    /// <summary>
    /// 设置了断点的算子ID列表
    /// </summary>
    public HashSet<Guid> Breakpoints { get; set; } = new();

    /// <summary>
    /// 是否仅执行到下一个断点
    /// </summary>
    public bool StepMode { get; set; } = false;

    /// <summary>
    /// 保存中间结果的图像格式
    /// </summary>
    public string ImageFormat { get; set; } = ".png";

    /// <summary>
    /// 是否启用中间结果缓存
    /// </summary>
    public bool EnableIntermediateCache { get; set; } = true;

    /// <summary>
    /// 调试会话ID
    /// </summary>
    public Guid DebugSessionId { get; set; } = Guid.NewGuid();

    /// <summary>
    /// 【Phase 3】执行到指定算子后停止（用于预览中间节点）
    /// 如果设置，流程执行到此算子后返回，不执行后续算子
    /// </summary>
    public Guid? BreakAtOperatorId { get; set; }

    /// <summary>
    /// 可选：按算子 ID 注入独立初始输入（用于多输入源调试/沙盒试跑，如多个 ImageAcquisition 节点或多图端口）。
    /// 优先级高于全局 inputData；未指定的键仍按原有规则回退全局 inputData。
    /// </summary>
    public Dictionary<Guid, Dictionary<string, object>>? OperatorInitialInputs { get; set; }

    /// <summary>
    /// 归一化快照图像扩展名；非法或未支持的格式安全回退为 <c>.png</c>。
    /// </summary>
    public static string NormalizeImageFormat(string? imageFormat)
    {
        if (string.IsNullOrWhiteSpace(imageFormat))
        {
            return ".png";
        }

        var trimmed = imageFormat.Trim();
        var candidate = trimmed.StartsWith('.')
            ? trimmed.ToLowerInvariant()
            : $".{trimmed.ToLowerInvariant()}";

        return SupportedImageFormats.Contains(candidate)
            ? candidate
            : ".png";
    }
}

/// <summary>
/// 调试执行结果
/// </summary>
public class FlowDebugExecutionResult : FlowExecutionResult
{
    /// <summary>
    /// 调试会话ID
    /// </summary>
    public Guid DebugSessionId { get; set; }

    /// <summary>
    /// 是否命中断点
    /// </summary>
    public bool BreakpointHit { get; set; }

    /// <summary>
    /// 当前暂停的算子ID
    /// </summary>
    public Guid? PausedOperatorId { get; set; }

    /// <summary>
    /// 中间结果缓存 - Key: 算子ID, Value: 算子输出数据
    /// </summary>
    public Dictionary<Guid, Dictionary<string, object>> IntermediateResults { get; set; } = new();

    /// <summary>
    /// 每个算子的执行详情
    /// </summary>
    public List<OperatorDebugResult> DebugOperatorResults { get; set; } = new();
}

/// <summary>
/// 算子调试结果
/// </summary>
public class OperatorDebugResult : OperatorExecutionResult
{
    /// <summary>
    /// 算子在执行顺序中的索引
    /// </summary>
    public int ExecutionOrder { get; set; }

    /// <summary>
    /// 执行开始时间
    /// </summary>
    public DateTime? StartTime { get; set; }

    /// <summary>
    /// 执行结束时间
    /// </summary>
    public DateTime? EndTime { get; set; }

    /// <summary>
    /// 是否命中断点
    /// </summary>
    public bool IsBreakpoint { get; set; }

    /// <summary>
    /// 输入数据快照
    /// </summary>
    public Dictionary<string, object>? InputSnapshot { get; set; }

    /// <summary>
    /// 输出数据快照
    /// </summary>
    public Dictionary<string, object>? OutputSnapshot { get; set; }
}
