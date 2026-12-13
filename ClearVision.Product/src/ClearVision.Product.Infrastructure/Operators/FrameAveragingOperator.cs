// FrameAveragingOperator.cs
// 帧平均算子
// 对连续帧进行平均或中值融合降噪
// 作者：蘅芜君
using System.Collections.Concurrent;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "帧平均",
    Description = "对多帧输入取平均以降低时域噪声。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "frame-average",
    Keywords = new[] { "frame", "averaging", "multi-frame", "denoise" },
    Version = "1.0.1"
)]
[AlgorithmInfo(
    Name = "多帧滑动窗口时域均值与中值融合",
    CoreApi = "Cv2.Add / Cv2.Subtract / Mat.ConvertTo / Parallel.For + QuickSelect(SelectKthInPlace)",
    ImplementationStrategy = "按算子实例 ID 维护带 30 分钟 TTL 清理的线程安全滑动帧队列：Mean 模式维护 CV_32F 增量累加器做入队加、出队减并缩放回原位深；Median 模式将缓存帧展平后按行并行执行原地快速选择（QuickSelect）提取逐像素时域中值。",
    TimeComplexity = "Mean 模式增量更新为 O(W×H×C)；Median 模式为 O(W×H×C×N)，N 为缓存帧数",
    TypicalLatency = "Mean 模式仅含单帧加减转换，通常 1~3 毫秒；Median 模式随缓存帧数 N 线性增长，大帧数下耗时显著高于 Mean",
    SpaceComplexity = "O(N×W×H×C)",
    SuitableUseCases = new[] { "相机与被测工件静止状态下的弱光高感光度传感器热噪声无损抑制（信噪比约提升 √N 倍）", "固定机位连续采集中利用时域中值融合剔除飞虫、粉尘掠过或偶发频闪等瞬态异常干扰" },
    UnsuitableUseCases = new[] { "流水线高速运动目标在线检测（多帧时域叠加会产生严重运动拖影与轮廓重影）", "单次孤立拍照且无连续历史帧输入的静态单张离线图片处理（N=1 时退化为原图克隆）" },
    KnownLimitations = new[] { "输入图像分辨率或 MatType 发生改变时会自动清空已有历史帧缓存重新累积；超过 30 分钟未访问的窗口状态会被定时回收", "Mean 模式仅支持 1~4 通道图像；Median 模式仅支持 CV_8U、CV_16U、CV_32F 和 CV_64F 位深（不支持有符号整数位深如 CV_16S）" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "按时间顺序送入滑动窗口的当前帧图像；要求连续帧尺寸与类型一致，变化时会自动重置窗口缓存。")]
[OutputPort("Image", "输出图像", PortDataType.Image, Description = "当前滑动窗口内已缓存帧经时域均值或时域中值融合后的降噪图像，保持与输入帧一致的通道数与位深。")]
[OutputPort("FrameCount", "Frame Count", PortDataType.Integer, Description = "本次融合计算实际使用的窗口缓存帧数（冷启动填充期间从 1 递增至配置的 FrameCount 上限）。")]
[OperatorParam("FrameCount", "Frame Count", "int", Description = "滑动时间窗口缓存的最大连续帧数（单位 帧，范围 1~64），帧数越多静态降噪越强但内存占用与状态滞后越大。", DefaultValue = 8, Min = 1, Max = 64)]
[OperatorParam("Mode", "Mode", "enum", Description = "多帧时域融合算法：Mean 用增量浮点累加求均值，Median 用逐像素快速选择求时域中值。", DefaultValue = "Mean", Options = new[] { "Mean|时域均值", "Median|时域中值" })]
public class FrameAveragingOperator : OperatorBase, IDisposable
{
    private static readonly TimeSpan StateTtl = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan CleanupInterval = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<ExecutionStateKey, FrameWindowState> _states = new();
    private readonly object _cleanupSync = new();
    private DateTime _lastCleanupUtc = DateTime.MinValue;

    public override OperatorType OperatorType => OperatorType.FrameAveraging;

    public FrameAveragingOperator(ILogger<FrameAveragingOperator> logger) : base(logger)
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

        var frameCount = GetIntParam(@operator, "FrameCount", 8, 1, 64);
        var mode = GetStringParam(@operator, "Mode", "Mean");
        var nowUtc = DateTime.UtcNow;
        var stateKey = ExecutionStateKey.ForOperator(@operator.Id);
        var state = _states.GetOrAdd(stateKey, static _ => new FrameWindowState());

        Mat result;
        int bufferedFrameCount;
        lock (state.SyncRoot)
        {
            state.AddFrame(src, frameCount);
            bufferedFrameCount = state.Count;
            result = mode.Equals("Median", StringComparison.OrdinalIgnoreCase)
                ? ComputeMedian(state.GetFrameSnapshot())
                : state.ComputeMean();
            state.LastTouchedUtc = nowUtc;
        }

        TryCleanupStaleStates(nowUtc);

        var output = new Dictionary<string, object>
        {
            { "FrameCount", bufferedFrameCount }
        };

        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(result, output)));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var frameCount = GetIntParam(@operator, "FrameCount", 8);
        if (frameCount < 1 || frameCount > 64)
        {
            return ValidationResult.Invalid("FrameCount must be in [1, 64]");
        }

        var mode = GetStringParam(@operator, "Mode", "Mean");
        var validModes = new[] { "Mean", "Median" };
        if (!validModes.Contains(mode, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("Mode must be Mean or Median");
        }

        return ValidationResult.Valid();
    }

    public void Dispose()
    {
        foreach (var state in _states.Values)
        {
            lock (state.SyncRoot)
            {
                state.Clear();
            }
        }

        _states.Clear();
    }

    private sealed class FrameWindowState
    {
        public object SyncRoot { get; } = new();
        private readonly Queue<Mat> _frames = new();
        private Mat? _meanAccumulator;
        private MatType _meanAccumulatorType;
        public DateTime LastTouchedUtc { get; set; } = DateTime.UtcNow;
        public int Count => _frames.Count;

        public void Clear()
        {
            while (_frames.Count > 0)
            {
                var stale = _frames.Dequeue();
                stale.Dispose();
            }

            _meanAccumulator?.Dispose();
            _meanAccumulator = null;
        }

        public void AddFrame(Mat src, int frameCount)
        {
            if (_frames.Count > 0)
            {
                var reference = _frames.Peek();
                if (reference.Rows != src.Rows || reference.Cols != src.Cols || reference.Type() != src.Type())
                {
                    Clear();
                }
            }

            var clone = src.Clone();
            _frames.Enqueue(clone);
            AddToAccumulatorIfInitialized(clone);

            while (_frames.Count > frameCount)
            {
                var old = _frames.Dequeue();
                SubtractFromAccumulatorIfInitialized(old);
                old.Dispose();
            }
        }

        public IReadOnlyList<Mat> GetFrameSnapshot()
        {
            return _frames.ToArray();
        }

        public Mat ComputeMean()
        {
            if (_frames.Count == 0)
            {
                throw new InvalidOperationException("No frames available for averaging");
            }

            EnsureMeanAccumulator();
            var result = new Mat();
            _meanAccumulator!.ConvertTo(result, _frames.Peek().Type(), 1.0 / _frames.Count);
            return result;
        }

        private void EnsureMeanAccumulator()
        {
            if (_meanAccumulator != null)
            {
                return;
            }

            var reference = _frames.Peek();
            _meanAccumulatorType = GetMeanAccumulatorType(reference);
            _meanAccumulator = new Mat(reference.Rows, reference.Cols, _meanAccumulatorType, Scalar.All(0));
            foreach (var frame in _frames)
            {
                AddToAccumulator(frame);
            }
        }

        private void AddToAccumulatorIfInitialized(Mat frame)
        {
            if (_meanAccumulator != null)
            {
                AddToAccumulator(frame);
            }
        }

        private void SubtractFromAccumulatorIfInitialized(Mat frame)
        {
            var accumulator = _meanAccumulator;
            if (accumulator == null)
            {
                return;
            }

            using var temp = new Mat();
            frame.ConvertTo(temp, _meanAccumulatorType);
            Cv2.Subtract(accumulator, temp, accumulator);
        }

        private void AddToAccumulator(Mat frame)
        {
            var accumulator = _meanAccumulator ?? throw new InvalidOperationException("Mean accumulator is not initialized");
            using var temp = new Mat();
            frame.ConvertTo(temp, _meanAccumulatorType);
            Cv2.Add(accumulator, temp, accumulator);
        }
    }

    private void TryCleanupStaleStates(DateTime nowUtc)
    {
        if ((nowUtc - _lastCleanupUtc) < CleanupInterval)
        {
            return;
        }

        lock (_cleanupSync)
        {
            if ((nowUtc - _lastCleanupUtc) < CleanupInterval)
            {
                return;
            }

            var staleBefore = nowUtc - StateTtl;
            foreach (var entry in _states)
            {
                var shouldRemove = false;
                var state = entry.Value;
                lock (state.SyncRoot)
                {
                    shouldRemove = state.LastTouchedUtc < staleBefore;
                }

                if (!shouldRemove || !_states.TryRemove(entry.Key, out var removedState))
                {
                    continue;
                }

                lock (removedState.SyncRoot)
                {
                    removedState.Clear();
                }
            }

            _lastCleanupUtc = nowUtc;
        }
    }

    private static Mat ComputeMedian(IReadOnlyList<Mat> frames)
    {
        if (frames.Count == 0)
        {
            throw new InvalidOperationException("No frames available for averaging");
        }

        EnsureSameShapeAndType(frames);

        var rows = frames[0].Rows;
        var channels = frames[0].Channels();
        var depth = frames[0].Depth();
        var flatWidth = frames[0].Cols * channels;
        var flattenedViews = new Mat[frames.Count];

        try
        {
            for (var i = 0; i < frames.Count; i++)
            {
                flattenedViews[i] = frames[i].Reshape(1, rows);
            }

            return depth switch
            {
                MatType.CV_8U => ComputeMedianTyped<byte>(flattenedViews, rows, flatWidth, channels, depth),
                MatType.CV_16U => ComputeMedianTyped<ushort>(flattenedViews, rows, flatWidth, channels, depth),
                MatType.CV_32F => ComputeMedianTyped<float>(flattenedViews, rows, flatWidth, channels, depth),
                MatType.CV_64F => ComputeMedianTyped<double>(flattenedViews, rows, flatWidth, channels, depth),
                _ => throw new InvalidOperationException($"Unsupported depth for frame median fusion: {depth}")
            };
        }
        finally
        {
            foreach (var view in flattenedViews)
            {
                view?.Dispose();
            }
        }
    }

    private static Mat ComputeMedianTyped<T>(
        IReadOnlyList<Mat> flattenedFrames,
        int rows,
        int flatWidth,
        int channels,
        MatType depth)
        where T : unmanaged, IComparable<T>
    {
        using var resultFlat = new Mat(rows, flatWidth, MatType.MakeType(depth, 1));
        var resultIndexer = resultFlat.GetGenericIndexer<T>();
        var frameIndexers = flattenedFrames.Select(frame => frame.GetGenericIndexer<T>()).ToArray();
        var medianIndex = flattenedFrames.Count / 2;

        Parallel.For(0, rows, row =>
        {
            var samples = new T[flattenedFrames.Count];
            for (var col = 0; col < flatWidth; col++)
            {
                for (var frame = 0; frame < flattenedFrames.Count; frame++)
                {
                    samples[frame] = frameIndexers[frame][row, col];
                }

                resultIndexer[row, col] = SelectKthInPlace(samples, medianIndex);
            }
        });

        using var reshaped = resultFlat.Reshape(channels, rows);
        return reshaped.Clone();
    }

    private static T SelectKthInPlace<T>(T[] values, int k)
        where T : IComparable<T>
    {
        var left = 0;
        var right = values.Length - 1;

        while (left <= right)
        {
            if (left == right)
            {
                return values[left];
            }

            var pivotIndex = left + ((right - left) / 2);
            pivotIndex = Partition(values, left, right, pivotIndex);

            if (k == pivotIndex)
            {
                return values[k];
            }

            if (k < pivotIndex)
            {
                right = pivotIndex - 1;
            }
            else
            {
                left = pivotIndex + 1;
            }
        }

        return values[k];
    }

    private static int Partition<T>(T[] values, int left, int right, int pivotIndex)
        where T : IComparable<T>
    {
        var pivotValue = values[pivotIndex];
        Swap(values, pivotIndex, right);
        var storeIndex = left;

        for (var i = left; i < right; i++)
        {
            if (values[i].CompareTo(pivotValue) < 0)
            {
                Swap(values, storeIndex, i);
                storeIndex++;
            }
        }

        Swap(values, storeIndex, right);
        return storeIndex;
    }

    private static void Swap<T>(T[] values, int i, int j)
    {
        if (i == j)
        {
            return;
        }

        (values[i], values[j]) = (values[j], values[i]);
    }

    private static void EnsureSameShapeAndType(IReadOnlyList<Mat> frames)
    {
        var reference = frames[0];
        var rows = reference.Rows;
        var cols = reference.Cols;
        var type = reference.Type();

        for (var i = 1; i < frames.Count; i++)
        {
            if (frames[i].Rows != rows || frames[i].Cols != cols || frames[i].Type() != type)
            {
                throw new InvalidOperationException("All frames must have the same size and type");
            }
        }
    }

    private static MatType GetMeanAccumulatorType(Mat frame)
    {
        return frame.Channels() switch
        {
            1 => MatType.CV_32FC1,
            2 => MatType.CV_32FC2,
            3 => MatType.CV_32FC3,
            4 => MatType.CV_32FC4,
            _ => throw new InvalidOperationException($"Unsupported channel count for frame averaging: {frame.Channels()}")
        };
    }
}

