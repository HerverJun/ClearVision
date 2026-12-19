using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "帧变化触发",
    Description = "通过连续帧 ROI 变化判断端子是否到达；未到料时短路当前检测周期，避免空帧进入深度学习。",
    CategoryId = OperatorCategoryId.FlowControl,
    IconName = "activity",
    Keywords = new[] { "触发", "到料", "帧差", "视频流", "连续采集", "软触发", "去重", "冷却", "trigger", "arrival", "frame change", "continuous", "video" },
    Version = "1.0.1"
)]
[OperatorParameterRule("ShortCircuitWhenNotTriggered", DisabledWhenAll = new[] { "Enabled==false" }, ReasonCode = FrameChangeTriggerCore.RuleReasonEnablement)]
[OperatorParameterRule("Profile", DisabledWhenAll = new[] { "Enabled==false" }, ReasonCode = FrameChangeTriggerCore.RuleReasonEnablement)]
[OperatorParameterRule("PixelThreshold", DisabledWhenAll = new[] { "Enabled==false" }, ReasonCode = FrameChangeTriggerCore.RuleReasonEnablement)]
[OperatorParameterRule("MinChangeRatio", DisabledWhenAll = new[] { "Enabled==false" }, ReasonCode = FrameChangeTriggerCore.RuleReasonEnablement)]
[OperatorParameterRule("MinChangePixels", DisabledWhenAll = new[] { "Enabled==false" }, ReasonCode = FrameChangeTriggerCore.RuleReasonEnablement)]
[OperatorParameterRule("CooldownMs", DisabledWhenAll = new[] { "Enabled==false" }, ReasonCode = FrameChangeTriggerCore.RuleReasonEnablement)]
[OperatorParameterRule("RoiX", DisabledWhenAll = new[] { "Enabled==false" }, ReasonCode = FrameChangeTriggerCore.RuleReasonEnablement)]
[OperatorParameterRule("RoiY", DisabledWhenAll = new[] { "Enabled==false" }, ReasonCode = FrameChangeTriggerCore.RuleReasonEnablement)]
[OperatorParameterRule("RoiW", DisabledWhenAll = new[] { "Enabled==false" }, ReasonCode = FrameChangeTriggerCore.RuleReasonEnablement)]
[OperatorParameterRule("RoiH", DisabledWhenAll = new[] { "Enabled==false" }, ReasonCode = FrameChangeTriggerCore.RuleReasonEnablement)]
[OperatorParameterRule("BlurSize", DisabledWhenAll = new[] { "Enabled==false" }, ReasonCode = FrameChangeTriggerCore.RuleReasonEnablement)]
[OperatorParameterRule("MorphOpenSize", DisabledWhenAll = new[] { "Enabled==false" }, ReasonCode = FrameChangeTriggerCore.RuleReasonEnablement)]
[OperatorParameterRule("NormalizeMode", DisabledWhenAll = new[] { "Enabled==false" }, ReasonCode = FrameChangeTriggerCore.RuleReasonEnablement)]
[OperatorParameterRule("ReferenceUpdateMode", DisabledWhenAll = new[] { "Enabled==false" }, ReasonCode = FrameChangeTriggerCore.RuleReasonEnablement)]
[OperatorParameterRule("ReferenceUpdateAlpha", DisabledWhenAny = new[] { "Enabled==false", "ReferenceUpdateMode!=ExponentialMovingAverage" }, ReasonCode = FrameChangeTriggerCore.RuleReasonReferenceUpdate)]
[OperatorParameterRule("AdaptivePixelThreshold", DisabledWhenAll = new[] { "Enabled==false" }, ReasonCode = FrameChangeTriggerCore.RuleReasonEnablement)]
[OperatorParameterRule("MinConsecutiveChangedFrames", DisabledWhenAll = new[] { "Enabled==false" }, ReasonCode = FrameChangeTriggerCore.RuleReasonEnablement)]
[OperatorParameterRule("TriggerOnRisingEdgeOnly", DisabledWhenAll = new[] { "Enabled==false" }, ReasonCode = FrameChangeTriggerCore.RuleReasonEnablement)]
[OperatorParameterRule("ResetAfterNoChangeFrames", DisabledWhenAny = new[] { "Enabled==false", "TriggerOnRisingEdgeOnly==false" }, ReasonCode = FrameChangeTriggerCore.RuleReasonEdgeReset)]
[OperatorOutputRule("Image", ReasonCode = FrameChangeTriggerCore.RuleReasonOutput)]
[OperatorOutputRule("Triggered", ReasonCode = FrameChangeTriggerCore.RuleReasonOutput)]
[OperatorOutputRule("ChangeScore", ReasonCode = FrameChangeTriggerCore.RuleReasonOutput)]
[OperatorOutputRule("ChangedPixels", ReasonCode = FrameChangeTriggerCore.RuleReasonOutput)]
[OperatorOutputRule("Reason", ReasonCode = FrameChangeTriggerCore.RuleReasonOutput)]
[OperatorOutputRule("BaselineReady", ReasonCode = FrameChangeTriggerCore.RuleReasonOutput)]
[OperatorOutputRule("TotalPixels", ReasonCode = FrameChangeTriggerCore.RuleReasonOutput)]
[OperatorOutputRule("CooldownRemainingMs", ReasonCode = FrameChangeTriggerCore.RuleReasonOutput)]
[OperatorOutputRule("EffectivePixelThreshold", ReasonCode = FrameChangeTriggerCore.RuleReasonOutput)]
[OperatorOutputRule("EffectiveMinChangeRatio", ReasonCode = FrameChangeTriggerCore.RuleReasonOutput)]
[OperatorImageContractProvider(typeof(FrameChangeTriggerImageContractProvider))]
[OperatorGenerationDependency(typeof(FrameChangeTriggerCore))]
[OperatorGenerationDependency(typeof(FrameChangeTriggerCoreEngine))]
[OperatorGenerationDependency(typeof(FrameChangeTriggerCoreStateStore))]
[OperatorGenerationDependency(typeof(FrameChangeTriggerImageContractProvider))]
[OperatorGenerationDependency(typeof(FrameChangeTriggerKernel))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.Product.Core/Services/ExecutionAuthorityContext.cs")]
[AlgorithmInfo(
    Name = "基于 ROI 灰度帧差、参考背景更新与单调时钟边沿冷却的视频流到料软触发",
    CoreApi = "FrameChangeTriggerCore / FrameChangeTriggerCoreEngine / FrameChangeTriggerCoreStateStore / ExecutionStateKey + OperatorExecutionOutput.ShortCircuit",
    ImplementationStrategy = "前置严格解析参数与证据档位，规范化输入图像键并执行 28 变体精确图像契约校验与 CV_32F 非有限值门禁；按 ExecutionStateKey 隔离维护带 TTL 与容量上限 LRU 淘汰的纯托管基线状态机，提取并安全线性映射 ROI 至 CV_8UC1（可选高斯模糊与亮度归一化），采用绝对灰度差分、自适应门限与纯托管形态学开运算，结合连续变化帧确认、上升沿锁定与单调时钟冷却窗口判定到料；未触发且开启跳过开关时直接发出 ShortCircuit 短路下游推理。",
    TimeComplexity = "O(W_roi * H_roi)，与检测区域像素面积呈线性关系",
    TypicalLatency = "0.5~3 ms（典型 1080p 局部或全幅 ROI）",
    SpaceComplexity = "O(W_roi * H_roi) 每活跃算子实例（缓存参考灰度 ROI 与克隆透传帧）",
    SuitableUseCases = new[] { "连续视频流采集中检测传送带端子/工件进入视野并仅在到料上升沿放行下游深度学习检测。", "存在轻微环境光照波动或机械微颤现场的抗噪到料去重触发。" },
    UnsuitableUseCases = new[] { "相机本身处于运动扫描状态导致全幅背景剧烈位移的场景。", "单帧离线静态图片批处理（首帧仅用于建立基线 BaselineReady=true / Triggered=false，默认不会触发）。" },
    KnownLimitations = new[] { "首帧进入时需建立参考基线（Triggered=false，Reason=baseline），在启用检测时首帧不会触发放行。", "空闲超过 30 分钟（StateTtl）或超出 1024 个活跃状态槽位（LRU）的实例状态会被清理，再次运行时将重新经历首帧建基线过程。" },
    Dependencies = new[] { "OpenCvSharp4" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "连续采集的当前帧输入图像（支持 CV_8U、CV_16U、有限 CV_32F 的 1/3/4 通道非空 Mat），用于 ROI 帧差分析并在放行时克隆透传。")]
[OutputPort("Image", "输出图像", PortDataType.Image, Description = "原样克隆透传的当前帧图像，供触发放行后的下游视觉或 AI 算子继续处理。")]
[OutputPort("Triggered", "是否触发", PortDataType.Boolean, Description = "本帧是否满足到料变化、边沿与冷却条件并触发放行（关闭启用检测时恒为 true）。")]
[OutputPort("ChangeScore", "变化比例", PortDataType.Float, Description = "当前检测 ROI 内超过有效灰度差阈值的变化像素占总像素比例（0.0~1.0）。")]
[OutputPort("ChangedPixels", "变化像素数", PortDataType.Integer, Description = "当前检测 ROI 内超过有效灰度差阈值的变化像素总个数。")]
[OutputPort("Reason", "判定原因", PortDataType.String, Description = "本帧触发或抑制的内部状态码说明（如 baseline、cooldown、below_threshold、change_detected、disabled 等）。")]
[OutputPort("BaselineReady", "基线已建立", PortDataType.Boolean, Description = "当前实例是否已完成参考基线帧初始化并具备帧差比对条件。")]
[OutputPort("TotalPixels", "有效像素数", PortDataType.Integer, Description = "实际生效的裁剪后检测 ROI 区域总像素数量（宽 × 高）。")]
[OutputPort("CooldownRemainingMs", "剩余冷却时间(ms)", PortDataType.Integer, Description = "前一次触发后当前仍处于重复触发抑制窗口的剩余毫秒数（未处于冷却期时为 0）。")]
[OutputPort("EffectivePixelThreshold", "有效像素差阈值", PortDataType.Integer, Description = "本帧实际生效的单像素灰度差阈值（开启自适应像素阈值时可能动态调整）。")]
[OutputPort("EffectiveMinChangeRatio", "有效最小变化比例", PortDataType.Float, Description = "本帧实际生效的最小变化像素占比门限。")]
[OperatorParam("Enabled", "启用检测", "bool", Description = "关闭后图像直接放行，不做帧差判断。", DefaultValue = true)]
[OperatorParam("ShortCircuitWhenNotTriggered", "未触发时跳过本轮", "bool", Description = "开启后，未检测到到料变化时短路当前流程，不执行后续 YOLO 和结果输出。", DefaultValue = true)]
[OperatorParam("Profile", "参数配置档", "enum", Description = "默认 line_fast_default；line_noise_guard 和 line_low_contrast 必须作为证据 profile 显式启用。", DefaultValue = "line_fast_default", Options = new[] { "line_fast_default|快速默认档(line_fast_default)", "line_noise_guard|抗噪保护档(line_noise_guard)", "line_low_contrast|低对比增强档(line_low_contrast)" })]
[OperatorParam("PixelThreshold", "像素差阈值", "int", Description = "单个像素灰度差超过该值才计入变化区域。现场反光/抖动多时可适当调高。", DefaultValue = 30, Min = 1, Max = 255)]
[OperatorParam("MinChangeRatio", "最小变化比例", "double", Description = "ROI 内变化像素占比达到该值才认为到料。误触发多时调高，漏检时调低。", DefaultValue = 0.02, Min = 0.0, Max = 1.0)]
[OperatorParam("MinChangePixels", "最小变化像素数", "int", Description = "ROI 内变化像素数量下限，用于过滤小面积噪声。", DefaultValue = 500, Min = 0)]
[OperatorParam("CooldownMs", "冷却时间(ms)", "int", Description = "触发后在该时间内抑制重复触发，防止同一端子停留期间重复判定。", DefaultValue = 1200, Min = 0, Max = 60000)]
[OperatorParam("RoiX", "检测区域X", "int", Description = "到料检测 ROI 左上角 X。", DefaultValue = 0, Min = 0)]
[OperatorParam("RoiY", "检测区域Y", "int", Description = "到料检测 ROI 左上角 Y。", DefaultValue = 0, Min = 0)]
[OperatorParam("RoiW", "检测区域宽度", "int", Description = "到料检测 ROI 宽度；0 表示从 X 到图像右边界。", DefaultValue = 0, Min = 0)]
[OperatorParam("RoiH", "检测区域高度", "int", Description = "到料检测 ROI 高度；0 表示从 Y 到图像下边界。", DefaultValue = 0, Min = 0)]
[OperatorParam("BlurSize", "降噪模糊核", "int", Description = "0 表示关闭；开启时必须为 3 到 15 的奇数。", DefaultValue = 0, Min = 0, Max = 15)]
[OperatorParam("MorphOpenSize", "开运算核", "int", Description = "0 表示关闭；开启时必须为 3 到 15 的奇数，用于去除孤立噪声。", DefaultValue = 0, Min = 0, Max = 15)]
[OperatorParam("NormalizeMode", "亮度归一化", "enum", Description = "None、MeanShift 或 PercentileClip。", DefaultValue = "None", Options = new[] { "None|不归一化", "MeanShift|均值对齐", "PercentileClip|分位数截断" })]
[OperatorParam("ReferenceUpdateMode", "参考帧更新", "enum", Description = "PreviousFrame、StableBackground 或 ExponentialMovingAverage。", DefaultValue = "PreviousFrame", Options = new[] { "PreviousFrame|上一帧差分", "StableBackground|稳定背景更新", "ExponentialMovingAverage|指数滑动平均(EMA)" })]
[OperatorParam("ReferenceUpdateAlpha", "参考更新系数", "double", Description = "仅 ExponentialMovingAverage 使用，范围 0 到 1。", DefaultValue = 0.05, Min = 0.0, Max = 1.0)]
[OperatorParam("AdaptivePixelThreshold", "自适应像素阈值", "bool", Description = "默认关闭；低对比 evidence profile 可显式启用。", DefaultValue = false)]
[OperatorParam("MinConsecutiveChangedFrames", "连续变化帧数", "int", Description = "至少连续多少帧达到变化阈值才触发，用于抑制单帧闪烁。", DefaultValue = 1, Min = 1)]
[OperatorParam("ResetAfterNoChangeFrames", "无变化复位帧数", "int", Description = "连续无变化达到该帧数后复位边沿状态；0 表示关闭。", DefaultValue = 1, Min = 0)]
[OperatorParam("TriggerOnRisingEdgeOnly", "仅上升沿触发", "bool", Description = "开启后持续变化只在进入变化状态的边沿触发一次。", DefaultValue = true)]
public sealed class FrameChangeTriggerOperator : OperatorBase, IDisposable
{
    private readonly FrameChangeTriggerCoreStateStore _stateStore = new();

    public override OperatorType OperatorType => OperatorType.FrameChangeTrigger;

    public FrameChangeTriggerOperator(ILogger<FrameChangeTriggerOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!FrameChangeTriggerCore.TryGetInputEntryCaseInsensitive(
                inputs,
                "Image",
                out var matchedImageKey,
                out var hasImageValue,
                out var rawImagePayload,
                out var imageKeyError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(imageKeyError));
        }

        if (hasImageValue && inputs != null && !inputs.ContainsKey("Image"))
        {
            inputs.Remove(matchedImageKey);
            inputs["Image"] = rawImagePayload!;
            if (!ImageInputRuntimeContractEvaluator.TryValidate(
                    GetType(),
                    OperatorType,
                    @operator,
                    inputs,
                    out var contractError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(contractError));
            }
        }

        if (!FrameChangeTriggerCore.TryResolveParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                "FrameChangeTrigger parameter invalid: " + paramError));
        }

        if (!hasImageValue || inputs == null || !TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("必须提供输入图像。"));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty() || src.Rows <= 0 || src.Cols <= 0)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("输入图像为空。"));
        }

        var depth = src.Depth();
        var channels = src.Channels();
        var depthName = ImageInputRuntimeContractEvaluator.ToDepthName(depth);
        var hasNonFiniteInput = depth == MatType.CV_32F && !Cv2.CheckRange(src, quiet: true);
        if (!FrameChangeTriggerCore.TryValidateImageLayout(
                depthName,
                channels,
                hasNonFiniteInput,
                out _,
                out var layoutError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(layoutError));
        }

        var roi = FrameChangeTriggerCoreEngine.ResolveRoiClamped(
            parameters.RoiX,
            parameters.RoiY,
            parameters.RoiW,
            parameters.RoiH,
            src.Width,
            src.Height);
        var stateKey = ExecutionStateKey.ForOperator(@operator.Id);

        if (!parameters.Enabled)
        {
            var totalPixels = Math.Max(1, roi.Width * roi.Height);
            var disabledDecision = new FrameChangeTriggerCoreDecision(
                Triggered: true,
                ChangeScore: 0.0,
                ChangedPixels: 0,
                Reason: "disabled",
                BaselineReady: false,
                TotalPixels: totalPixels,
                CooldownRemainingMs: 0,
                EffectivePixelThreshold: parameters.PixelThreshold,
                EffectiveMinChangeRatio: parameters.MinChangeRatio,
                ConsecutiveChangedFrames: 0,
                NoChangeFrames: 0);
            return Task.FromResult(OperatorExecutionOutput.Success(
                CreatePassThroughOutput(src, disabledDecision, roi, stateKey)));
        }

        var cvRoi = new OpenCvSharp.Rect(roi.X, roi.Y, roi.Width, roi.Height);
        using var grayRoi8U = BuildNormalizedGrayRoi8U(src, cvRoi, depth, parameters.BlurSize);
        var grayBuffer = ExtractGrayByteBuffer(grayRoi8U);
        var monotonicNowMs = FrameChangeTriggerCoreEngine.GetMonotonicMilliseconds();
        var nowUtc = DateTime.UtcNow;

        var decision = _stateStore.Evaluate(
            stateKey,
            grayBuffer,
            grayRoi8U.Cols,
            grayRoi8U.Rows,
            depthName,
            channels,
            parameters,
            monotonicNowMs,
            nowUtc);

        cancellationToken.ThrowIfCancellationRequested();

        var output = CreatePassThroughOutput(src, decision, roi, stateKey);

        return Task.FromResult(
            decision.Triggered || !parameters.ShortCircuitWhenNotTriggered
                ? OperatorExecutionOutput.Success(output)
                : OperatorExecutionOutput.ShortCircuit(output));
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        FrameChangeTriggerCore.ValidateParameters(@operator);

    public void Dispose()
    {
        _stateStore.Dispose();
    }

    private static Mat BuildNormalizedGrayRoi8U(Mat src, OpenCvSharp.Rect roi, MatType depth, int blurSize)
    {
        using var cropped = new Mat(src, roi);
        using var grayNative = OperatorImageDepthHelper.EnsureSingleChannelGray(cropped);

        Mat gray8U;
        if (depth == MatType.CV_8U)
        {
            gray8U = grayNative.Clone();
        }
        else if (depth == MatType.CV_16U)
        {
            gray8U = new Mat();
            grayNative.ConvertTo(gray8U, MatType.CV_8UC1, 255.0 / 65535.0, 0.0);
        }
        else if (depth == MatType.CV_32F)
        {
            gray8U = new Mat();
            grayNative.ConvertTo(gray8U, MatType.CV_8UC1, 255.0, 0.0);
        }
        else
        {
            throw new InvalidOperationException($"{FrameChangeTriggerCore.FailureCodeDepthUnsupported}: Unsupported image depth '{depth}'.");
        }

        if (blurSize > 1)
        {
            try
            {
                using var blurred = new Mat();
                Cv2.GaussianBlur(gray8U, blurred, new Size(blurSize, blurSize), 0);
                gray8U.Dispose();
                gray8U = blurred.Clone();
            }
            catch
            {
                gray8U.Dispose();
                throw;
            }
        }

        return gray8U;
    }

    private static unsafe byte[] ExtractGrayByteBuffer(Mat gray8U)
    {
        var rows = gray8U.Rows;
        var cols = gray8U.Cols;
        var total = checked(rows * cols);
        var destination = new byte[total];
        var step = (long)gray8U.Step();
        var basePtr = (byte*)gray8U.DataPointer;

        fixed (byte* dstBase = destination)
        {
            if (gray8U.IsContinuous() && step == cols)
            {
                Buffer.MemoryCopy(basePtr, dstBase, total, total);
            }
            else
            {
                for (var r = 0; r < rows; r++)
                {
                    Buffer.MemoryCopy(
                        basePtr + (r * step),
                        dstBase + ((long)r * cols),
                        cols,
                        cols);
                }
            }
        }

        return destination;
    }

    private Dictionary<string, object> CreatePassThroughOutput(
        Mat src,
        FrameChangeTriggerCoreDecision decision,
        FrameChangeTriggerRoiRect roi,
        ExecutionStateKey stateKey)
    {
        var output = CreateImageOutput(src.Clone(), new Dictionary<string, object>
        {
            ["Triggered"] = decision.Triggered,
            ["ChangeScore"] = decision.ChangeScore,
            ["ChangedPixels"] = decision.ChangedPixels,
            ["Reason"] = decision.Reason,
            ["BaselineReady"] = decision.BaselineReady,
            ["TotalPixels"] = decision.TotalPixels,
            ["CooldownRemainingMs"] = decision.CooldownRemainingMs,
            ["EffectivePixelThreshold"] = decision.EffectivePixelThreshold,
            ["EffectiveMinChangeRatio"] = decision.EffectiveMinChangeRatio,
            ["ConsecutiveChangedFrames"] = decision.ConsecutiveChangedFrames,
            ["NoChangeFrames"] = decision.NoChangeFrames,
            ["NoMaterialFrame"] = !decision.Triggered
        });

        output["RoiX"] = roi.X;
        output["RoiY"] = roi.Y;
        output["RoiW"] = roi.Width;
        output["RoiH"] = roi.Height;
        output["StateScope"] = "Project/Session/Flow/Run/Operator";
        output["StateKey"] = stateKey.ToString();
        return output;
    }
}
