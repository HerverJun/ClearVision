// PhaseClosureCore.cs
// 零原生 OpenCV P/Invoke 依赖的二维相位解缠绕（PhaseClosure）纯托管核心：
// 1. UnwrapMethod（itoh / quality / floodfill）与 Wavelength（CultureInfo.InvariantCulture，关闭 AllowThousands，拒绝 bool 与 NaN/±Infinity）严格解析
// 2. PhaseImage / QualityMap 输入键规范化、位深（CV_8U/16U/32F/64F）× 通道（1/3）二次兜底校验、尺寸一致性与非有限像素前置拦截
// 3. 包裹相位折叠 (-π, π]、Itoh 行列积分、确定性破平局优先队列质量引导解缠、四邻域 FIFO 洪泛解缠（含未访问孤岛补填）与 0.9π 跳变不连续检测
// 4. 基于 double.Hypot 与幅值归一化防溢出的平滑质量评分（常值零梯度场稳定返回 1.0，杜绝 0/0=NaN）、波长物理位移量换算及次正规极差安全伪彩量化

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum PhaseClosureUnwrapMethod
{
    Itoh = 0,
    Quality = 1,
    FloodFill = 2
}

internal readonly record struct PhaseClosureSettings(
    PhaseClosureUnwrapMethod Method,
    string CanonicalMethod,
    double Wavelength);

internal readonly record struct PhaseClosureQueuePriority(
    double Quality,
    int TieBreakerIndex) : IComparable<PhaseClosureQueuePriority>
{
    public int CompareTo(PhaseClosureQueuePriority other)
    {
        // 质量权重从高到低出队（PriorityQueue 为最小堆，返回负数表示当前元素优先出队）
        var qualityOrder = other.Quality.CompareTo(Quality);
        if (qualityOrder != 0)
        {
            return qualityOrder;
        }

        // 质量相等时严格按确定性线性像素索引升序破平局
        return TieBreakerIndex.CompareTo(other.TieBreakerIndex);
    }
}

internal readonly record struct PhaseClosureExecutionResult(
    float[] WrappedPhase,
    float[] UnwrappedPhase,
    byte[] Discontinuities,
    double Quality,
    double Wavelength,
    string CanonicalMethod,
    int Width,
    int Height);

internal static class PhaseClosureCore
{
    public const int DepthCv8U = 0;
    public const int DepthCv8S = 1;
    public const int DepthCv16U = 2;
    public const int DepthCv16S = 3;
    public const int DepthCv32S = 4;
    public const int DepthCv32F = 5;
    public const int DepthCv64F = 6;

    public const double TwoPi = 2.0 * Math.PI;
    public const double DiscontinuityThresholdRadians = Math.PI * 0.9;
    public const string DefaultUnwrapMethod = "itoh";
    public const double DefaultWavelength = 0.0;

    public const double Bt601BlueWeight = 0.114;
    public const double Bt601GreenWeight = 0.587;
    public const double Bt601RedWeight = 0.299;

    // 三联拼接可视化宽度为 Width * 3，限制单幅宽度避免 int 乘法溢出
    public const int MaxSupportedPanelWidth = int.MaxValue / 3;

    private static readonly string[] CanonicalPortNames =
    [
        "PhaseImage",
        "QualityMap",
        "Wavelength",
        "UnwrapMethod"
    ];

    public static bool TryNormalizeInputPortKeys(
        Dictionary<string, object>? inputs,
        out string error)
    {
        error = string.Empty;
        if (inputs is null || inputs.Count == 0)
        {
            return true;
        }

        foreach (var canonical in CanonicalPortNames)
        {
            string? matchedKey = null;
            object? matchedValue = null;
            var matchCount = 0;

            foreach (var kvp in inputs)
            {
                if (string.Equals(kvp.Key, canonical, StringComparison.OrdinalIgnoreCase))
                {
                    matchCount++;
                    if (matchCount > 1)
                    {
                        error = $"Ambiguous duplicate input keys for '{canonical}'.";
                        return false;
                    }

                    matchedKey = kvp.Key;
                    matchedValue = kvp.Value;
                }
            }

            if (matchCount == 1 &&
                matchedKey is not null &&
                !string.Equals(matchedKey, canonical, StringComparison.Ordinal))
            {
                // 先 Remove 再写入标准键名，兼容 Ordinal 与 OrdinalIgnoreCase 两种字典比较器
                inputs.Remove(matchedKey);
                inputs[canonical] = matchedValue!;
            }
        }

        return true;
    }

    public static bool TryLookupCaseInsensitiveInput(
        IReadOnlyDictionary<string, object>? inputs,
        string canonicalKey,
        out bool hasNonNullValue,
        out object? value,
        out string error)
    {
        hasNonNullValue = false;
        value = null;
        error = string.Empty;

        if (inputs is null)
        {
            return true;
        }

        var matchCount = 0;
        foreach (var kvp in inputs)
        {
            if (string.Equals(kvp.Key, canonicalKey, StringComparison.OrdinalIgnoreCase))
            {
                matchCount++;
                if (matchCount > 1)
                {
                    error = $"Ambiguous duplicate input keys for '{canonicalKey}'.";
                    return false;
                }

                value = kvp.Value;
            }
        }

        hasNonNullValue = matchCount == 1 && !IsNullOrJsonNull(value);
        if (!hasNonNullValue)
        {
            value = null;
        }

        return true;
    }

    public static bool TryResolveSettings(
        Operator? @operator,
        IReadOnlyDictionary<string, object>? inputs,
        out PhaseClosureSettings settings,
        out string error)
    {
        settings = new PhaseClosureSettings(
            PhaseClosureUnwrapMethod.Itoh,
            DefaultUnwrapMethod,
            DefaultWavelength);

        if (!TryResolveRawSettingValue(@operator, inputs, "UnwrapMethod", out var hasMethod, out var rawMethod, out error))
        {
            return false;
        }

        var method = PhaseClosureUnwrapMethod.Itoh;
        var canonicalMethod = DefaultUnwrapMethod;
        if (hasMethod && !TryParseUnwrapMethod(rawMethod, out method, out canonicalMethod, out error))
        {
            return false;
        }

        if (!TryResolveRawSettingValue(@operator, inputs, "Wavelength", out var hasWavelength, out var rawWavelength, out error))
        {
            return false;
        }

        var wavelength = DefaultWavelength;
        if (hasWavelength && !TryParseWavelength(rawWavelength, out wavelength, out error))
        {
            return false;
        }

        settings = new PhaseClosureSettings(method, canonicalMethod, wavelength);
        error = string.Empty;
        return true;
    }

    public static ValidationResult ValidateParameters(Operator @operator)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        return TryResolveSettings(@operator, inputs: null, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    public static bool TryParseUnwrapMethod(
        object? rawValue,
        out PhaseClosureUnwrapMethod method,
        out string canonicalMethod,
        out string error)
    {
        method = PhaseClosureUnwrapMethod.Itoh;
        canonicalMethod = DefaultUnwrapMethod;
        error = string.Empty;

        if (IsNullOrJsonNull(rawValue))
        {
            return true;
        }

        string? text = rawValue switch
        {
            string s => s,
            JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
            _ => null
        };

        if (text is null)
        {
            error = "UnwrapMethod must be a string ('itoh', 'quality', or 'floodfill').";
            return false;
        }

        var trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            error = "UnwrapMethod cannot be empty; expected 'itoh', 'quality', or 'floodfill'.";
            return false;
        }

        var pipeIndex = trimmed.IndexOf('|');
        var token = pipeIndex >= 0 ? trimmed[..pipeIndex].Trim() : trimmed;
        if (token.Length == 0)
        {
            error = $"Unsupported UnwrapMethod '{text}'; expected 'itoh', 'quality', or 'floodfill'.";
            return false;
        }

        if (token.Equals("itoh", StringComparison.OrdinalIgnoreCase))
        {
            method = PhaseClosureUnwrapMethod.Itoh;
            canonicalMethod = "itoh";
            return true;
        }

        if (token.Equals("quality", StringComparison.OrdinalIgnoreCase))
        {
            method = PhaseClosureUnwrapMethod.Quality;
            canonicalMethod = "quality";
            return true;
        }

        if (token.Equals("floodfill", StringComparison.OrdinalIgnoreCase))
        {
            method = PhaseClosureUnwrapMethod.FloodFill;
            canonicalMethod = "floodfill";
            return true;
        }

        error = $"Unsupported UnwrapMethod '{text}'; expected 'itoh', 'quality', or 'floodfill'.";
        return false;
    }

    public static bool TryParseWavelength(
        object? rawValue,
        out double wavelength,
        out string error)
    {
        wavelength = DefaultWavelength;
        error = string.Empty;

        if (IsNullOrJsonNull(rawValue))
        {
            return true;
        }

        if (rawValue is bool or JsonElement { ValueKind: JsonValueKind.True or JsonValueKind.False })
        {
            error = "Wavelength must be a finite floating-point number, not a boolean.";
            return false;
        }

        double parsed;
        switch (rawValue)
        {
            case double d:
                parsed = d;
                break;
            case float f:
                parsed = f;
                break;
            case decimal m:
                parsed = (double)m;
                break;
            case byte b:
                parsed = b;
                break;
            case sbyte sb:
                parsed = sb;
                break;
            case short s16:
                parsed = s16;
                break;
            case ushort u16:
                parsed = u16;
                break;
            case int i32:
                parsed = i32;
                break;
            case uint u32:
                parsed = u32;
                break;
            case long i64:
                parsed = i64;
                break;
            case ulong u64:
                parsed = u64;
                break;
            case JsonElement { ValueKind: JsonValueKind.Number } numElem:
                if (!numElem.TryGetDouble(out parsed))
                {
                    error = "Wavelength JSON number is out of IEEE-754 double range.";
                    return false;
                }
                break;
            case JsonElement { ValueKind: JsonValueKind.String } strElem:
                if (!TryParseInvariantFiniteDoubleString(strElem.GetString(), out parsed, out error))
                {
                    return false;
                }
                break;
            case string text:
                if (!TryParseInvariantFiniteDoubleString(text, out parsed, out error))
                {
                    return false;
                }
                break;
            default:
                error = $"Wavelength value of type '{rawValue?.GetType().Name}' cannot be parsed as a finite number.";
                return false;
        }

        if (!double.IsFinite(parsed))
        {
            error = "Wavelength must be a finite number (NaN and Infinity are rejected).";
            return false;
        }

        wavelength = parsed == 0.0 ? 0.0 : parsed;
        return true;
    }

    public static bool TryValidateImageLayout(
        int width,
        int height,
        int depth,
        int channels,
        string portName,
        out string error)
    {
        var label = string.IsNullOrWhiteSpace(portName) ? "PhaseImage" : portName;
        if (width <= 0 || height <= 0)
        {
            error = $"{label} is empty.";
            return false;
        }

        if (width > MaxSupportedPanelWidth || (long)width * height > int.MaxValue)
        {
            error = $"{label} dimensions ({width}x{height}) exceed maximum supported buffer limits.";
            return false;
        }

        if (depth is not (DepthCv8U or DepthCv16U or DepthCv32F or DepthCv64F))
        {
            error = $"IMAGE_DEPTH_UNSUPPORTED: InputPort={label}; Depth={ToDepthName(depth)}; Supported=CV_8U,CV_16U,CV_32F,CV_64F.";
            return false;
        }

        if (channels is not (1 or 3))
        {
            error = $"IMAGE_CHANNELS_UNSUPPORTED: InputPort={label}; Channels={channels}; Supported=1,3.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    public static bool TryValidateQualityMapDimensions(
        int phaseWidth,
        int phaseHeight,
        int qualityWidth,
        int qualityHeight,
        out string error)
    {
        if (phaseWidth <= 0 || phaseHeight <= 0)
        {
            error = "PhaseImage is empty.";
            return false;
        }

        if (qualityWidth <= 0 ||
            qualityHeight <= 0 ||
            qualityWidth != phaseWidth ||
            qualityHeight != phaseHeight)
        {
            error = "QualityMap must match PhaseImage dimensions.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    public static double ComputeBt601Grayscale(double b, double g, double r)
    {
        if (!double.IsFinite(b) || !double.IsFinite(g) || !double.IsFinite(r))
        {
            return double.NaN;
        }

        if (b == g && g == r)
        {
            return g == 0.0 ? 0.0 : g;
        }

        return (Bt601BlueWeight * b) + (Bt601GreenWeight * g) + (Bt601RedWeight * r);
    }

    public static double WrapToMinusPiToPiDouble(double radians)
    {
        if (!double.IsFinite(radians))
        {
            return double.NaN;
        }

        var wrapped = Math.Atan2(Math.Sin(radians), Math.Cos(radians));
        if (wrapped <= -Math.PI)
        {
            return Math.PI;
        }

        return wrapped == 0.0 ? 0.0 : wrapped;
    }

    public static float WrapToMinusPiToPi(double radians)
    {
        var wrappedDouble = WrapToMinusPiToPiDouble(radians);
        if (!double.IsFinite(wrappedDouble))
        {
            return float.NaN;
        }

        var wrapped = (float)wrappedDouble;
        if (wrapped <= -(float)Math.PI)
        {
            return (float)Math.PI;
        }

        return wrapped == 0f ? 0f : wrapped;
    }

    public static double WrappedDifferenceDouble(double current, double reference) =>
        WrapToMinusPiToPiDouble(current - reference);

    public static float WrappedDifference(float current, float reference) =>
        WrapToMinusPiToPi((double)current - reference);

    public static bool TryPrepareWrappedPhaseFromBytes(
        ReadOnlySpan<byte> source,
        int width,
        int height,
        int channels,
        out float[] wrappedPhase,
        out string error)
    {
        wrappedPhase = Array.Empty<float>();
        if (!TryValidateImageLayout(width, height, DepthCv8U, channels, "PhaseImage", out error))
        {
            return false;
        }

        var pixelCount = width * height;
        var expectedLength = (long)pixelCount * channels;
        if (source.Length != expectedLength)
        {
            error = $"PhaseImage buffer length {source.Length} does not match {width}x{height}x{channels}.";
            return false;
        }

        const double scale = TwoPi / 255.0;
        var wrapped = new float[pixelCount];
        if (channels == 1)
        {
            for (var i = 0; i < pixelCount; i++)
            {
                wrapped[i] = WrapToMinusPiToPi(source[i] * scale);
            }
        }
        else
        {
            for (var i = 0; i < pixelCount; i++)
            {
                var offset = i * 3;
                var grayByte = Math.Clamp(
                    Math.Round(ComputeBt601Grayscale(source[offset], source[offset + 1], source[offset + 2])),
                    0.0,
                    255.0);
                wrapped[i] = WrapToMinusPiToPi(grayByte * scale);
            }
        }

        wrappedPhase = wrapped;
        return true;
    }

    public static bool TryPrepareWrappedPhaseFromUInt16(
        ReadOnlySpan<ushort> source,
        int width,
        int height,
        int channels,
        out float[] wrappedPhase,
        out string error)
    {
        wrappedPhase = Array.Empty<float>();
        if (!TryValidateImageLayout(width, height, DepthCv16U, channels, "PhaseImage", out error))
        {
            return false;
        }

        var pixelCount = width * height;
        var expectedLength = (long)pixelCount * channels;
        if (source.Length != expectedLength)
        {
            error = $"PhaseImage buffer length {source.Length} does not match {width}x{height}x{channels}.";
            return false;
        }

        const double scale = TwoPi / 65535.0;
        var wrapped = new float[pixelCount];
        if (channels == 1)
        {
            for (var i = 0; i < pixelCount; i++)
            {
                wrapped[i] = WrapToMinusPiToPi(source[i] * scale);
            }
        }
        else
        {
            for (var i = 0; i < pixelCount; i++)
            {
                var offset = i * 3;
                var grayU16 = Math.Clamp(
                    Math.Round(ComputeBt601Grayscale(source[offset], source[offset + 1], source[offset + 2])),
                    0.0,
                    65535.0);
                wrapped[i] = WrapToMinusPiToPi(grayU16 * scale);
            }
        }

        wrappedPhase = wrapped;
        return true;
    }

    public static bool TryPrepareWrappedPhaseFromSingle(
        ReadOnlySpan<float> source,
        int width,
        int height,
        int channels,
        out float[] wrappedPhase,
        out string error)
    {
        wrappedPhase = Array.Empty<float>();
        if (!TryValidateImageLayout(width, height, DepthCv32F, channels, "PhaseImage", out error))
        {
            return false;
        }

        var pixelCount = width * height;
        var expectedLength = (long)pixelCount * channels;
        if (source.Length != expectedLength)
        {
            error = $"PhaseImage buffer length {source.Length} does not match {width}x{height}x{channels}.";
            return false;
        }

        var wrapped = new float[pixelCount];
        if (channels == 1)
        {
            for (var i = 0; i < pixelCount; i++)
            {
                var v = source[i];
                if (!float.IsFinite(v))
                {
                    error = "PhaseImage contains non-finite floating-point values (NaN or Infinity).";
                    return false;
                }

                wrapped[i] = WrapToMinusPiToPi(v);
            }
        }
        else
        {
            for (var i = 0; i < pixelCount; i++)
            {
                var offset = i * 3;
                var b = source[offset];
                var g = source[offset + 1];
                var r = source[offset + 2];
                if (!float.IsFinite(b) || !float.IsFinite(g) || !float.IsFinite(r))
                {
                    error = "PhaseImage contains non-finite floating-point values (NaN or Infinity).";
                    return false;
                }

                var gray = ComputeBt601Grayscale(b, g, r);
                if (!double.IsFinite(gray))
                {
                    error = "PhaseImage grayscale conversion produced non-finite floating-point values.";
                    return false;
                }

                wrapped[i] = WrapToMinusPiToPi(gray);
            }
        }

        wrappedPhase = wrapped;
        return true;
    }

    public static bool TryPrepareWrappedPhaseFromDouble(
        ReadOnlySpan<double> source,
        int width,
        int height,
        int channels,
        out float[] wrappedPhase,
        out string error)
    {
        wrappedPhase = Array.Empty<float>();
        if (!TryValidateImageLayout(width, height, DepthCv64F, channels, "PhaseImage", out error))
        {
            return false;
        }

        var pixelCount = width * height;
        var expectedLength = (long)pixelCount * channels;
        if (source.Length != expectedLength)
        {
            error = $"PhaseImage buffer length {source.Length} does not match {width}x{height}x{channels}.";
            return false;
        }

        var wrapped = new float[pixelCount];
        if (channels == 1)
        {
            for (var i = 0; i < pixelCount; i++)
            {
                var v = source[i];
                if (!double.IsFinite(v))
                {
                    error = "PhaseImage contains non-finite floating-point values (NaN or Infinity).";
                    return false;
                }

                wrapped[i] = WrapToMinusPiToPi(v);
            }
        }
        else
        {
            for (var i = 0; i < pixelCount; i++)
            {
                var offset = i * 3;
                var b = source[offset];
                var g = source[offset + 1];
                var r = source[offset + 2];
                if (!double.IsFinite(b) || !double.IsFinite(g) || !double.IsFinite(r))
                {
                    error = "PhaseImage contains non-finite floating-point values (NaN or Infinity).";
                    return false;
                }

                var gray = ComputeBt601Grayscale(b, g, r);
                if (!double.IsFinite(gray))
                {
                    error = "PhaseImage grayscale conversion produced non-finite floating-point values.";
                    return false;
                }

                wrapped[i] = WrapToMinusPiToPi(gray);
            }
        }

        wrappedPhase = wrapped;
        return true;
    }

    public static bool TryPrepareWrappedPhaseFromGrayscaleDoubles(
        ReadOnlySpan<double> grayValues,
        int width,
        int height,
        int sourceDepth,
        out float[] wrappedPhase,
        out string error)
    {
        wrappedPhase = Array.Empty<float>();
        if (!TryValidateImageLayout(width, height, sourceDepth, channels: 1, "PhaseImage", out error))
        {
            return false;
        }

        var pixelCount = width * height;
        if (grayValues.Length != pixelCount)
        {
            error = $"PhaseImage grayscale buffer length {grayValues.Length} does not match {width}x{height}.";
            return false;
        }

        var scale = sourceDepth switch
        {
            DepthCv8U => TwoPi / 255.0,
            DepthCv16U => TwoPi / 65535.0,
            _ => 1.0
        };

        var wrapped = new float[pixelCount];
        for (var i = 0; i < pixelCount; i++)
        {
            var raw = grayValues[i];
            if (!double.IsFinite(raw))
            {
                error = "PhaseImage contains non-finite floating-point values (NaN or Infinity).";
                return false;
            }

            var scaled = raw * scale;
            if (!double.IsFinite(scaled))
            {
                error = "PhaseImage scaling produced non-finite floating-point values.";
                return false;
            }

            var folded = WrapToMinusPiToPi(scaled);
            if (!float.IsFinite(folded))
            {
                error = "PhaseImage wrapping produced non-finite floating-point values.";
                return false;
            }

            wrapped[i] = folded;
        }

        wrappedPhase = wrapped;
        return true;
    }

    public static bool TryPrepareQualityWeightsFromGrayscaleDoubles(
        ReadOnlySpan<double> grayValues,
        int phaseWidth,
        int phaseHeight,
        int qualityWidth,
        int qualityHeight,
        out double[] qualityWeights,
        out string error)
    {
        qualityWeights = Array.Empty<double>();
        if (!TryValidateQualityMapDimensions(phaseWidth, phaseHeight, qualityWidth, qualityHeight, out error))
        {
            return false;
        }

        var pixelCount = phaseWidth * phaseHeight;
        if (grayValues.Length != pixelCount)
        {
            error = $"QualityMap buffer length {grayValues.Length} does not match {qualityWidth}x{qualityHeight}.";
            return false;
        }

        var weights = new double[pixelCount];
        for (var i = 0; i < pixelCount; i++)
        {
            var v = grayValues[i];
            if (!double.IsFinite(v))
            {
                error = "QualityMap contains non-finite floating-point values (NaN or Infinity).";
                return false;
            }

            weights[i] = v == 0.0 ? 0.0 : v;
        }

        qualityWeights = weights;
        return true;
    }

    public static double[] BuildGradientQualityMap(
        ReadOnlySpan<float> wrappedPhase,
        int width,
        int height,
        CancellationToken cancellationToken = default)
    {
        ValidateSpanDimensions(wrappedPhase.Length, width, height);
        var total = width * height;
        var quality = new double[total];

        for (var y = 0; y < height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ym1 = Reflect101(y - 1, height);
            var yp1 = Reflect101(y + 1, height);
            var rowM1 = ym1 * width;
            var row0 = y * width;
            var rowP1 = yp1 * width;

            for (var x = 0; x < width; x++)
            {
                var xm1 = Reflect101(x - 1, width);
                var xp1 = Reflect101(x + 1, width);

                var p00 = (double)wrappedPhase[rowM1 + xm1];
                var p01 = (double)wrappedPhase[rowM1 + x];
                var p02 = (double)wrappedPhase[rowM1 + xp1];
                var p10 = (double)wrappedPhase[row0 + xm1];
                var p12 = (double)wrappedPhase[row0 + xp1];
                var p20 = (double)wrappedPhase[rowP1 + xm1];
                var p21 = (double)wrappedPhase[rowP1 + x];
                var p22 = (double)wrappedPhase[rowP1 + xp1];

                var gx = (p02 - p00) + (2.0 * (p12 - p10)) + (p22 - p20);
                var gy = (p20 - p00) + (2.0 * (p21 - p01)) + (p22 - p02);
                var mag = double.Hypot(gx, gy);

                quality[row0 + x] = double.IsFinite(mag) ? 1.0 / (1.0 + mag) : 0.0;
            }
        }

        return quality;
    }

    public static double[] ItohUnwrapRadians(
        ReadOnlySpan<float> wrappedPhase,
        int width,
        int height,
        CancellationToken cancellationToken = default)
    {
        ValidateSpanDimensions(wrappedPhase.Length, width, height);
        var unwrapped = new double[width * height];

        for (var y = 0; y < height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rowOffset = y * width;
            var running = (double)wrappedPhase[rowOffset];
            unwrapped[rowOffset] = running;

            for (var x = 1; x < width; x++)
            {
                var currentWrapped = (double)wrappedPhase[rowOffset + x];
                var previousWrapped = (double)wrappedPhase[rowOffset + x - 1];
                running += WrappedDifferenceDouble(currentWrapped, previousWrapped);
                unwrapped[rowOffset + x] = running;
            }
        }

        for (var x = 0; x < width; x++)
        {
            if ((x & 63) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var prevRowUnwrapped = unwrapped[x];
            var running = prevRowUnwrapped;
            for (var y = 1; y < height; y++)
            {
                var idx = (y * width) + x;
                var currentRowUnwrapped = unwrapped[idx];
                running += WrappedDifferenceDouble(currentRowUnwrapped, prevRowUnwrapped);
                prevRowUnwrapped = currentRowUnwrapped;
                unwrapped[idx] = running;
            }
        }

        return unwrapped;
    }

    public static double[] QualityGuidedUnwrapRadians(
        ReadOnlySpan<float> wrappedPhase,
        int width,
        int height,
        ReadOnlySpan<double> externalQualityWeights = default,
        ReadOnlySpan<bool> preVisitedBarrier = default,
        CancellationToken cancellationToken = default)
    {
        ValidateSpanDimensions(wrappedPhase.Length, width, height);
        var total = width * height;

        double[]? generatedQuality = null;
        ReadOnlySpan<double> qualityWeights;
        if (!externalQualityWeights.IsEmpty)
        {
            if (externalQualityWeights.Length != total)
            {
                throw new ArgumentException("External quality weights length must equal width * height.", nameof(externalQualityWeights));
            }

            for (var i = 0; i < total; i++)
            {
                if (!double.IsFinite(externalQualityWeights[i]))
                {
                    throw new ArgumentException("External quality weights must contain only finite values.", nameof(externalQualityWeights));
                }
            }

            qualityWeights = externalQualityWeights;
        }
        else
        {
            generatedQuality = BuildGradientQualityMap(wrappedPhase, width, height, cancellationToken);
            qualityWeights = generatedQuality;
        }

        var unwrapped = new double[total];
        Array.Fill(unwrapped, double.NaN);
        var visited = InitializeVisitedMask(wrappedPhase, unwrapped, preVisitedBarrier, total);

        var seedIndex = FindHighestQualityUnvisitedSeed(qualityWeights, visited);
        if (seedIndex >= 0)
        {
            var queue = new PriorityQueue<int, PhaseClosureQueuePriority>();
            var seedQuality = NormalizeZero(qualityWeights[seedIndex]);
            unwrapped[seedIndex] = wrappedPhase[seedIndex];
            visited[seedIndex] = true;
            queue.Enqueue(seedIndex, new PhaseClosureQueuePriority(seedQuality, seedIndex));

            ProcessQualityPriorityQueue(
                wrappedPhase,
                qualityWeights,
                width,
                height,
                unwrapped,
                visited,
                queue,
                cancellationToken);
        }

        FillRemainingIslands(
            wrappedPhase,
            qualityWeights,
            width,
            height,
            unwrapped,
            visited,
            useQualityPriority: true,
            cancellationToken);

        return unwrapped;
    }

    public static double[] FloodFillUnwrapRadians(
        ReadOnlySpan<float> wrappedPhase,
        int width,
        int height,
        ReadOnlySpan<bool> preVisitedBarrier = default,
        CancellationToken cancellationToken = default)
    {
        ValidateSpanDimensions(wrappedPhase.Length, width, height);
        var total = width * height;

        var unwrapped = new double[total];
        Array.Fill(unwrapped, double.NaN);
        var visited = InitializeVisitedMask(wrappedPhase, unwrapped, preVisitedBarrier, total);

        if (!visited[0])
        {
            var fifo = new Queue<int>();
            unwrapped[0] = wrappedPhase[0];
            visited[0] = true;
            fifo.Enqueue(0);

            ProcessFloodFillQueue(
                wrappedPhase,
                width,
                height,
                unwrapped,
                visited,
                fifo,
                cancellationToken);
        }

        FillRemainingIslands(
            wrappedPhase,
            ReadOnlySpan<double>.Empty,
            width,
            height,
            unwrapped,
            visited,
            useQualityPriority: false,
            cancellationToken);

        return unwrapped;
    }

    internal static void FillRemainingIslands(
        ReadOnlySpan<float> wrappedPhase,
        ReadOnlySpan<double> qualityWeights,
        int width,
        int height,
        double[] unwrappedRadians,
        bool[] visited,
        bool useQualityPriority,
        CancellationToken cancellationToken = default)
    {
        var total = width * height;
        for (var idx = 0; idx < total; idx++)
        {
            if (visited[idx])
            {
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (useQualityPriority && qualityWeights.Length == total)
            {
                var seedIdx = idx;
                var bestQuality = NormalizeZero(qualityWeights[idx]);
                for (var candidate = idx + 1; candidate < total; candidate++)
                {
                    if (visited[candidate])
                    {
                        continue;
                    }

                    var q = NormalizeZero(qualityWeights[candidate]);
                    if (q > bestQuality)
                    {
                        bestQuality = q;
                        seedIdx = candidate;
                    }
                }

                unwrappedRadians[seedIdx] = wrappedPhase[seedIdx];
                visited[seedIdx] = true;
                var queue = new PriorityQueue<int, PhaseClosureQueuePriority>();
                queue.Enqueue(seedIdx, new PhaseClosureQueuePriority(bestQuality, seedIdx));
                ProcessQualityPriorityQueue(
                    wrappedPhase,
                    qualityWeights,
                    width,
                    height,
                    unwrappedRadians,
                    visited,
                    queue,
                    cancellationToken);

                // 若选中的最高质量种子位于后续孤岛（seedIdx > idx），回退一步重查当前 idx
                if (seedIdx > idx)
                {
                    idx--;
                }
            }
            else
            {
                unwrappedRadians[idx] = wrappedPhase[idx];
                visited[idx] = true;
                var fifo = new Queue<int>();
                fifo.Enqueue(idx);
                ProcessFloodFillQueue(
                    wrappedPhase,
                    width,
                    height,
                    unwrappedRadians,
                    visited,
                    fifo,
                    cancellationToken);
            }
        }
    }

    public static byte[] DetectDiscontinuities(
        ReadOnlySpan<float> wrappedPhase,
        int width,
        int height,
        CancellationToken cancellationToken = default)
    {
        ValidateSpanDimensions(wrappedPhase.Length, width, height);
        var discontinuities = new byte[width * height];

        for (var y = 0; y < height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rowOffset = y * width;

            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                var current = (double)wrappedPhase[idx];

                var hasJump = false;
                if (x > 0)
                {
                    var left = (double)wrappedPhase[idx - 1];
                    if (Math.Abs(WrappedDifferenceDouble(current, left)) > DiscontinuityThresholdRadians)
                    {
                        hasJump = true;
                    }
                }

                if (!hasJump && y > 0)
                {
                    var top = (double)wrappedPhase[idx - width];
                    if (Math.Abs(WrappedDifferenceDouble(current, top)) > DiscontinuityThresholdRadians)
                    {
                        hasJump = true;
                    }
                }

                if (hasJump)
                {
                    discontinuities[idx] = 255;
                }
            }
        }

        return discontinuities;
    }

    public static double ComputeQualityScore(
        ReadOnlySpan<float> unwrappedPhase,
        int width,
        int height,
        CancellationToken cancellationToken = default)
    {
        ValidateSpanDimensions(unwrappedPhase.Length, width, height);
        var buffer = new double[unwrappedPhase.Length];
        for (var i = 0; i < unwrappedPhase.Length; i++)
        {
            buffer[i] = unwrappedPhase[i];
        }

        return ComputeQualityScore((ReadOnlySpan<double>)buffer, width, height, cancellationToken);
    }

    public static double ComputeQualityScore(
        ReadOnlySpan<double> unwrappedRadians,
        int width,
        int height,
        CancellationToken cancellationToken = default)
    {
        ValidateSpanDimensions(unwrappedRadians.Length, width, height);
        var total = width * height;
        if (total <= 1)
        {
            return total == 1 && double.IsFinite(unwrappedRadians[0]) ? 1.0 : 0.0;
        }

        var magnitudes = new double[total];
        var maxMag = 0.0;

        for (var y = 0; y < height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ym1 = Reflect101(y - 1, height);
            var yp1 = Reflect101(y + 1, height);
            var rowM1 = ym1 * width;
            var row0 = y * width;
            var rowP1 = yp1 * width;

            for (var x = 0; x < width; x++)
            {
                var xm1 = Reflect101(x - 1, width);
                var xp1 = Reflect101(x + 1, width);

                var p00 = unwrappedRadians[rowM1 + xm1];
                var p01 = unwrappedRadians[rowM1 + x];
                var p02 = unwrappedRadians[rowM1 + xp1];
                var p10 = unwrappedRadians[row0 + xm1];
                var p12 = unwrappedRadians[row0 + xp1];
                var p20 = unwrappedRadians[rowP1 + xm1];
                var p21 = unwrappedRadians[rowP1 + x];
                var p22 = unwrappedRadians[rowP1 + xp1];

                var gx = (p02 - p00) + (2.0 * (p12 - p10)) + (p22 - p20);
                var gy = (p20 - p00) + (2.0 * (p21 - p01)) + (p22 - p02);
                var mag = double.Hypot(gx, gy);
                if (!double.IsFinite(mag))
                {
                    return 0.0;
                }

                magnitudes[row0 + x] = mag;
                if (mag > maxMag)
                {
                    maxMag = mag;
                }
            }
        }

        // 平坦常值相位场（梯度全为 0）：标准差精确为 0，平滑质量评分为 1.0，杜绝 0/0 = NaN
        if (maxMag <= 0.0)
        {
            return 1.0;
        }

        // 按 maxMag 归一化至 [0, 1] 后采用两遍中心化求总体标准差，防止大相位差下平方上溢或灾难性抵消负方差
        var sumNormalized = 0.0;
        for (var i = 0; i < total; i++)
        {
            sumNormalized += magnitudes[i] / maxMag;
        }

        var meanNormalized = sumNormalized / total;
        var sumSqDiff = 0.0;
        for (var i = 0; i < total; i++)
        {
            var diff = (magnitudes[i] / maxMag) - meanNormalized;
            sumSqDiff += diff * diff;
        }

        var varianceNormalized = Math.Max(0.0, sumSqDiff / total);
        var stddev = Math.Sqrt(varianceNormalized) * maxMag;
        if (!double.IsFinite(stddev))
        {
            return 0.0;
        }

        var quality = 1.0 / (1.0 + Math.Max(0.0, stddev));
        return double.IsFinite(quality) ? Math.Clamp(quality, 0.0, 1.0) : 0.0;
    }

    public static bool TryScaleUnwrappedPhaseToFloat(
        ReadOnlySpan<double> unwrappedRadians,
        double wavelength,
        out float[] scaledPhase,
        out string error)
    {
        scaledPhase = Array.Empty<float>();
        if (unwrappedRadians.IsEmpty)
        {
            error = "Unwrapped phase buffer cannot be empty.";
            return false;
        }

        if (!double.IsFinite(wavelength))
        {
            error = "Wavelength must be a finite number.";
            return false;
        }

        var applyPhysicalScale = wavelength > 0.0;
        var scaleFactor = applyPhysicalScale ? wavelength / TwoPi : 1.0;
        if (!double.IsFinite(scaleFactor))
        {
            error = "Wavelength physical scaling factor is non-finite.";
            return false;
        }

        var output = new float[unwrappedRadians.Length];
        for (var i = 0; i < unwrappedRadians.Length; i++)
        {
            var rad = unwrappedRadians[i];
            if (!double.IsFinite(rad))
            {
                error = $"Unwrapped phase contains non-finite value at index {i}.";
                return false;
            }

            var scaled = applyPhysicalScale ? rad * scaleFactor : rad;
            var scaledFloat = (float)scaled;
            if (!double.IsFinite(scaled) || !float.IsFinite(scaledFloat))
            {
                error = "UnwrappedPhase overflowed single-precision CV_32F range after Wavelength scaling.";
                return false;
            }

            output[i] = scaledFloat == 0f ? 0f : scaledFloat;
        }

        scaledPhase = output;
        error = string.Empty;
        return true;
    }

    public static bool TryExecute(
        ReadOnlySpan<float> wrappedPhase,
        int width,
        int height,
        PhaseClosureSettings settings,
        ReadOnlySpan<double> externalQualityWeights,
        out PhaseClosureExecutionResult result,
        out string error,
        CancellationToken cancellationToken = default)
    {
        result = default;
        if (!TryValidateImageLayout(width, height, DepthCv32F, channels: 1, "PhaseImage", out error))
        {
            return false;
        }

        var total = width * height;
        if (wrappedPhase.Length != total)
        {
            error = $"Wrapped phase buffer length {wrappedPhase.Length} does not match {width}x{height}.";
            return false;
        }

        if (!double.IsFinite(settings.Wavelength))
        {
            error = "Wavelength must be a finite number.";
            return false;
        }

        var normalizedWrapped = new float[total];
        for (var i = 0; i < total; i++)
        {
            var v = wrappedPhase[i];
            if (!float.IsFinite(v))
            {
                error = "PhaseImage contains non-finite floating-point values (NaN or Infinity).";
                return false;
            }

            normalizedWrapped[i] = WrapToMinusPiToPi(v);
        }

        if (!externalQualityWeights.IsEmpty)
        {
            if (externalQualityWeights.Length != total)
            {
                error = "QualityMap must match PhaseImage dimensions.";
                return false;
            }

            for (var i = 0; i < total; i++)
            {
                if (!double.IsFinite(externalQualityWeights[i]))
                {
                    error = "QualityMap contains non-finite floating-point values (NaN or Infinity).";
                    return false;
                }
            }
        }

        double[] unwrappedRadians = settings.Method switch
        {
            PhaseClosureUnwrapMethod.Quality => QualityGuidedUnwrapRadians(
                normalizedWrapped,
                width,
                height,
                externalQualityWeights,
                ReadOnlySpan<bool>.Empty,
                cancellationToken),
            PhaseClosureUnwrapMethod.FloodFill => FloodFillUnwrapRadians(
                normalizedWrapped,
                width,
                height,
                ReadOnlySpan<bool>.Empty,
                cancellationToken),
            _ => ItohUnwrapRadians(normalizedWrapped, width, height, cancellationToken)
        };

        var qualityScore = ComputeQualityScore(unwrappedRadians, width, height, cancellationToken);
        if (!double.IsFinite(qualityScore))
        {
            error = "PhaseClosure produced a non-finite Quality score.";
            return false;
        }

        if (!TryScaleUnwrappedPhaseToFloat(unwrappedRadians, settings.Wavelength, out var scaledPhase, out error))
        {
            return false;
        }

        var discontinuities = DetectDiscontinuities(normalizedWrapped, width, height, cancellationToken);
        result = new PhaseClosureExecutionResult(
            normalizedWrapped,
            scaledPhase,
            discontinuities,
            qualityScore,
            settings.Wavelength,
            settings.CanonicalMethod,
            width,
            height);
        return true;
    }

    public static bool TryQuantizeToDisplayBytes(
        ReadOnlySpan<float> values,
        Span<byte> destination,
        out string error,
        byte flatValue = 0)
    {
        if (values.IsEmpty)
        {
            error = "Display normalization input cannot be empty.";
            return false;
        }

        if (destination.Length != values.Length)
        {
            error = "Display normalization destination buffer length mismatch.";
            return false;
        }

        var promoted = new double[values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            promoted[i] = values[i];
        }

        return TryQuantizeToDisplayBytes((ReadOnlySpan<double>)promoted, destination, out error, flatValue);
    }

    public static bool TryQuantizeToDisplayBytes(
        ReadOnlySpan<double> values,
        Span<byte> destination,
        out string error,
        byte flatValue = 0)
    {
        error = string.Empty;
        if (values.IsEmpty)
        {
            error = "Display normalization input cannot be empty.";
            return false;
        }

        if (destination.Length != values.Length)
        {
            error = "Display normalization destination buffer length mismatch.";
            return false;
        }

        var minVal = double.PositiveInfinity;
        var maxVal = double.NegativeInfinity;
        for (var i = 0; i < values.Length; i++)
        {
            var v = values[i];
            if (!double.IsFinite(v))
            {
                error = $"Display normalization encountered non-finite value at index {i}.";
                return false;
            }

            if (v < minVal)
            {
                minVal = v;
            }

            if (v > maxVal)
            {
                maxVal = v;
            }
        }

        if (maxVal <= minVal)
        {
            destination.Fill(flatValue);
            return true;
        }

        var range = maxVal - minVal;
        if (!double.IsFinite(range))
        {
            // 异号极端大极差（如 [-1e308, +1e308]）先半幅缩放消除 maxVal - minVal 上溢
            var halfMin = 0.5 * minVal;
            var halfRange = (0.5 * maxVal) - halfMin;
            for (var i = 0; i < values.Length; i++)
            {
                var ratio = Math.Clamp(((0.5 * values[i]) - halfMin) / halfRange, 0.0, 1.0);
                var mapped = double.IsFinite(ratio) ? ratio * 255.0 : 0.0;
                destination[i] = (byte)Math.Clamp(Math.Round(mapped), 0.0, 255.0);
            }

            return true;
        }

        var scale = 255.0 / range;
        if (!double.IsNormal(scale) || !double.IsFinite(range * scale))
        {
            // 次正规/极小极差（如 [1e-310, 2e-310]）：避免 255.0 / range 上溢 +Infinity 导致 0 * Infinity = NaN
            for (var i = 0; i < values.Length; i++)
            {
                var ratio = Math.Clamp((values[i] - minVal) / range, 0.0, 1.0);
                var mapped = double.IsFinite(ratio) ? ratio * 255.0 : 0.0;
                destination[i] = (byte)Math.Clamp(Math.Round(mapped), 0.0, 255.0);
            }

            return true;
        }

        for (var i = 0; i < values.Length; i++)
        {
            var mapped = Math.Clamp((values[i] - minVal) * scale, 0.0, 255.0);
            destination[i] = (byte)Math.Clamp(Math.Round(double.IsFinite(mapped) ? mapped : 0.0), 0.0, 255.0);
        }

        return true;
    }

    private static bool TryResolveRawSettingValue(
        Operator? @operator,
        IReadOnlyDictionary<string, object>? inputs,
        string canonicalName,
        out bool hasValue,
        out object? rawValue,
        out string error)
    {
        if (!TryLookupCaseInsensitiveInput(inputs, canonicalName, out hasValue, out rawValue, out error))
        {
            return false;
        }

        if (hasValue)
        {
            return true;
        }

        if (@operator?.Parameters is null || @operator.Parameters.Count == 0)
        {
            return true;
        }

        var paramMatches = 0;
        object? paramValue = null;
        foreach (var parameter in @operator.Parameters)
        {
            if (parameter is not null &&
                string.Equals(parameter.Name, canonicalName, StringComparison.OrdinalIgnoreCase))
            {
                paramMatches++;
                if (paramMatches > 1)
                {
                    error = $"Ambiguous duplicate operator parameters for '{canonicalName}'.";
                    return false;
                }

                paramValue = parameter.Value;
            }
        }

        if (paramMatches == 1 && !IsNullOrJsonNull(paramValue))
        {
            hasValue = true;
            rawValue = paramValue;
        }

        return true;
    }

    private static bool TryParseInvariantFiniteDoubleString(
        string? rawText,
        out double value,
        out string error)
    {
        value = 0.0;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(rawText))
        {
            error = "Wavelength string cannot be empty.";
            return false;
        }

        // 严格关闭 NumberStyles.AllowThousands，仅使用 CultureInfo.InvariantCulture
        if (!double.TryParse(
                rawText.Trim(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out value) ||
            !double.IsFinite(value))
        {
            error = $"Wavelength '{rawText}' is not a valid culture-invariant finite floating-point number.";
            return false;
        }

        return true;
    }

    private static bool IsNullOrJsonNull(object? value) =>
        value is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };

    private static bool[] InitializeVisitedMask(
        ReadOnlySpan<float> wrappedPhase,
        double[] unwrapped,
        ReadOnlySpan<bool> preVisitedBarrier,
        int total)
    {
        var visited = new bool[total];
        if (!preVisitedBarrier.IsEmpty)
        {
            if (preVisitedBarrier.Length != total)
            {
                throw new ArgumentException("Pre-visited barrier mask length must equal width * height.", nameof(preVisitedBarrier));
            }

            for (var i = 0; i < total; i++)
            {
                if (preVisitedBarrier[i])
                {
                    visited[i] = true;
                    unwrapped[i] = wrappedPhase[i];
                }
            }
        }

        return visited;
    }

    private static int FindHighestQualityUnvisitedSeed(
        ReadOnlySpan<double> qualityWeights,
        ReadOnlySpan<bool> visited)
    {
        var bestIndex = -1;
        var bestQuality = double.NegativeInfinity;

        for (var i = 0; i < qualityWeights.Length; i++)
        {
            if (visited[i])
            {
                continue;
            }

            var q = NormalizeZero(qualityWeights[i]);
            if (bestIndex < 0 || q > bestQuality)
            {
                bestQuality = q;
                bestIndex = i;
            }
        }

        return bestIndex;
    }

    private static void ProcessQualityPriorityQueue(
        ReadOnlySpan<float> wrappedPhase,
        ReadOnlySpan<double> qualityWeights,
        int width,
        int height,
        double[] unwrappedRadians,
        bool[] visited,
        PriorityQueue<int, PhaseClosureQueuePriority> queue,
        CancellationToken cancellationToken)
    {
        var processed = 0;
        while (queue.Count > 0)
        {
            if ((processed++ & 4095) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var currentIdx = queue.Dequeue();
            var cx = currentIdx % width;
            var cy = currentIdx / width;
            var currentWrapped = (double)wrappedPhase[currentIdx];
            var currentUnwrapped = unwrappedRadians[currentIdx];

            if (cx > 0)
            {
                TryVisitQualityNeighbor(currentIdx - 1, currentWrapped, currentUnwrapped, wrappedPhase, qualityWeights, unwrappedRadians, visited, queue);
            }

            if (cx + 1 < width)
            {
                TryVisitQualityNeighbor(currentIdx + 1, currentWrapped, currentUnwrapped, wrappedPhase, qualityWeights, unwrappedRadians, visited, queue);
            }

            if (cy > 0)
            {
                TryVisitQualityNeighbor(currentIdx - width, currentWrapped, currentUnwrapped, wrappedPhase, qualityWeights, unwrappedRadians, visited, queue);
            }

            if (cy + 1 < height)
            {
                TryVisitQualityNeighbor(currentIdx + width, currentWrapped, currentUnwrapped, wrappedPhase, qualityWeights, unwrappedRadians, visited, queue);
            }
        }
    }

    private static void TryVisitQualityNeighbor(
        int neighborIdx,
        double currentWrapped,
        double currentUnwrapped,
        ReadOnlySpan<float> wrappedPhase,
        ReadOnlySpan<double> qualityWeights,
        double[] unwrappedRadians,
        bool[] visited,
        PriorityQueue<int, PhaseClosureQueuePriority> queue)
    {
        if (visited[neighborIdx])
        {
            return;
        }

        var delta = WrappedDifferenceDouble(wrappedPhase[neighborIdx], currentWrapped);
        unwrappedRadians[neighborIdx] = currentUnwrapped + delta;
        visited[neighborIdx] = true;
        var neighborQuality = neighborIdx < qualityWeights.Length ? NormalizeZero(qualityWeights[neighborIdx]) : 0.0;
        queue.Enqueue(neighborIdx, new PhaseClosureQueuePriority(neighborQuality, neighborIdx));
    }

    private static void ProcessFloodFillQueue(
        ReadOnlySpan<float> wrappedPhase,
        int width,
        int height,
        double[] unwrappedRadians,
        bool[] visited,
        Queue<int> fifo,
        CancellationToken cancellationToken)
    {
        var processed = 0;
        while (fifo.Count > 0)
        {
            if ((processed++ & 4095) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var currentIdx = fifo.Dequeue();
            var cx = currentIdx % width;
            var cy = currentIdx / width;
            var currentWrapped = (double)wrappedPhase[currentIdx];
            var currentUnwrapped = unwrappedRadians[currentIdx];

            if (cx > 0)
            {
                TryVisitFloodFillNeighbor(currentIdx - 1, currentWrapped, currentUnwrapped, wrappedPhase, unwrappedRadians, visited, fifo);
            }

            if (cx + 1 < width)
            {
                TryVisitFloodFillNeighbor(currentIdx + 1, currentWrapped, currentUnwrapped, wrappedPhase, unwrappedRadians, visited, fifo);
            }

            if (cy > 0)
            {
                TryVisitFloodFillNeighbor(currentIdx - width, currentWrapped, currentUnwrapped, wrappedPhase, unwrappedRadians, visited, fifo);
            }

            if (cy + 1 < height)
            {
                TryVisitFloodFillNeighbor(currentIdx + width, currentWrapped, currentUnwrapped, wrappedPhase, unwrappedRadians, visited, fifo);
            }
        }
    }

    private static void TryVisitFloodFillNeighbor(
        int neighborIdx,
        double currentWrapped,
        double currentUnwrapped,
        ReadOnlySpan<float> wrappedPhase,
        double[] unwrappedRadians,
        bool[] visited,
        Queue<int> fifo)
    {
        if (visited[neighborIdx])
        {
            return;
        }

        var delta = WrappedDifferenceDouble(wrappedPhase[neighborIdx], currentWrapped);
        unwrappedRadians[neighborIdx] = currentUnwrapped + delta;
        visited[neighborIdx] = true;
        fifo.Enqueue(neighborIdx);
    }

    private static int Reflect101(int index, int length)
    {
        if (length <= 1)
        {
            return 0;
        }

        if (index < 0)
        {
            return Math.Min(-index, length - 1);
        }

        if (index >= length)
        {
            return Math.Max((2 * length) - index - 2, 0);
        }

        return index;
    }

    private static double NormalizeZero(double value) => value == 0.0 ? 0.0 : value;

    private static void ValidateSpanDimensions(int spanLength, int width, int height)
    {
        if (width <= 0 || height <= 0 || (long)width * height != spanLength)
        {
            throw new ArgumentException($"Buffer length {spanLength} does not match {width}x{height}.");
        }
    }

    private static string ToDepthName(int depth) => depth switch
    {
        DepthCv8U => "CV_8U",
        DepthCv8S => "CV_8S",
        DepthCv16U => "CV_16U",
        DepthCv16S => "CV_16S",
        DepthCv32S => "CV_32S",
        DepthCv32F => "CV_32F",
        DepthCv64F => "CV_64F",
        _ => depth.ToString(CultureInfo.InvariantCulture)
    };
}
