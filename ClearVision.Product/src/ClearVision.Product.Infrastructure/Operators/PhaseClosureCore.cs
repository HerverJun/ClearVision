// PhaseClosureCore.cs
// 零原生 OpenCV P/Invoke 依赖的二维相位解缠绕（PhaseClosure）纯托管核心：
// 1. UnwrapMethod（itoh / quality / floodfill / dct_ls）与 Wavelength（CultureInfo.InvariantCulture，关闭 AllowThousands，拒绝 bool 与 NaN/±Infinity）严格解析
// 2. PhaseImage / QualityMap 输入键规范化、位深（CV_8U/16U/32F/64F）× 通道（1/3）二次兜底校验、尺寸一致性与非有限像素前置拦截
// 3. 包裹相位折叠 (-π, π]、2x2 闭合环路残差点诊断（ResidueCount）、Itoh 行列积分、确定性破平局优先队列质量引导解缠、四邻域 FIFO 洪泛解缠（含未访问孤岛补填）、2D Type-II DCT 泊松最小二乘解缠（支持无权直接求解与 QualityMap PCG 加权求解）与 0.9π 跳变不连续检测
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
    FloodFill = 2,
    DctLs = 3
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
    int Height,
    int ResidueCount);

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
            error = "UnwrapMethod must be a string ('itoh', 'quality', 'floodfill', or 'dct_ls').";
            return false;
        }

        var trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            error = "UnwrapMethod cannot be empty; expected 'itoh', 'quality', 'floodfill', or 'dct_ls'.";
            return false;
        }

        var pipeIndex = trimmed.IndexOf('|');
        var token = pipeIndex >= 0 ? trimmed[..pipeIndex].Trim() : trimmed;
        if (token.Length == 0)
        {
            error = $"Unsupported UnwrapMethod '{text}'; expected 'itoh', 'quality', 'floodfill', or 'dct_ls'.";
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

        if (token.Equals("dct_ls", StringComparison.OrdinalIgnoreCase))
        {
            method = PhaseClosureUnwrapMethod.DctLs;
            canonicalMethod = "dct_ls";
            return true;
        }

        error = $"Unsupported UnwrapMethod '{text}'; expected 'itoh', 'quality', 'floodfill', or 'dct_ls'.";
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
                var p11 = (double)wrappedPhase[row0 + x];
                var p12 = (double)wrappedPhase[row0 + xp1];
                var p20 = (double)wrappedPhase[rowP1 + xm1];
                var p21 = (double)wrappedPhase[rowP1 + x];
                var p22 = (double)wrappedPhase[rowP1 + xp1];

                // 使用相邻单像素折返差分合成 3x3 Sobel 梯度，避免合法 ±π 条纹折返边被误判为高梯度噪点
                var dx0 = WrappedDifferenceDouble(p02, p01) + WrappedDifferenceDouble(p01, p00);
                var dx1 = WrappedDifferenceDouble(p12, p11) + WrappedDifferenceDouble(p11, p10);
                var dx2 = WrappedDifferenceDouble(p22, p21) + WrappedDifferenceDouble(p21, p20);
                var dy0 = WrappedDifferenceDouble(p20, p10) + WrappedDifferenceDouble(p10, p00);
                var dy1 = WrappedDifferenceDouble(p21, p11) + WrappedDifferenceDouble(p11, p01);
                var dy2 = WrappedDifferenceDouble(p22, p12) + WrappedDifferenceDouble(p12, p02);

                var gx = dx0 + (2.0 * dx1) + dx2;
                var gy = dy0 + (2.0 * dy1) + dy2;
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

    /// <summary>
    /// 统计二维包裹相位图中 2x2 闭合环路缠绕梯度和 Σ wrap(Δφ) 非零（±2π）的相位残差点总数。
    /// </summary>
    public static int CountResidues(
        ReadOnlySpan<float> wrappedPhase,
        int width,
        int height,
        CancellationToken cancellationToken = default)
    {
        ValidateSpanDimensions(wrappedPhase.Length, width, height);
        if (width < 2 || height < 2)
        {
            return 0;
        }

        var residueCount = 0;
        for (var y = 0; y < height - 1; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row0 = y * width;
            var row1 = (y + 1) * width;

            for (var x = 0; x < width - 1; x++)
            {
                var p00 = (double)wrappedPhase[row0 + x];
                var p10 = (double)wrappedPhase[row0 + x + 1];
                var p11 = (double)wrappedPhase[row1 + x + 1];
                var p01 = (double)wrappedPhase[row1 + x];

                var loopSum = WrappedDifferenceDouble(p10, p00)
                            + WrappedDifferenceDouble(p11, p10)
                            + WrappedDifferenceDouble(p01, p11)
                            + WrappedDifferenceDouble(p00, p01);

                if (Math.Abs(loopSum) > Math.PI)
                {
                    residueCount++;
                }
            }
        }

        return residueCount;
    }

    /// <summary>
    /// 基于 2D Type-II DCT 的全局最小二乘泊松方程（∇²φ = ρ）相位解缠绕（纯托管双精度 O(WH log(WH))）。
    /// 未提供外部质量图或权重均匀时执行一步精确无权 DCT-II 求解；提供非均匀外部质量图时使用以 DCT-II 为预条件子的 PCG 加权最小二乘求解。
    /// </summary>
    public static double[] DctLeastSquaresUnwrapRadians(
        ReadOnlySpan<float> wrappedPhase,
        int width,
        int height,
        ReadOnlySpan<double> externalQualityWeights = default,
        CancellationToken cancellationToken = default)
    {
        ValidateSpanDimensions(wrappedPhase.Length, width, height);
        var total = width * height;
        if (total == 1)
        {
            return [(double)wrappedPhase[0]];
        }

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
        }

        var dx = new double[total];
        var dy = new double[total];

        for (var y = 0; y < height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                var current = (double)wrappedPhase[idx];
                if (x + 1 < width)
                {
                    dx[idx] = WrappedDifferenceDouble(wrappedPhase[idx + 1], current);
                }

                if (y + 1 < height)
                {
                    dy[idx] = WrappedDifferenceDouble(wrappedPhase[idx + width], current);
                }
            }
        }

        var rowPlan = new Dct1DPlan(width);
        var colPlan = width == height ? rowPlan : new Dct1DPlan(height);
        var sinX2 = BuildHalfSinSquaredTable(width);
        var sinY2 = width == height ? sinX2 : BuildHalfSinSquaredTable(height);
        var colIn = new double[height];
        var colOut = new double[height];

        double[]? unweightedSolution = null;
        double[] solution;

        if (TryBuildNormalizedEdgeWeights(externalQualityWeights, width, height, out var wx, out var wy))
        {
            solution = SolveWeightedPoissonPcg(
                dx,
                dy,
                wx,
                wy,
                width,
                height,
                rowPlan,
                colPlan,
                sinX2,
                sinY2,
                colIn,
                colOut,
                cancellationToken,
                out var pcgValid);

            if (!pcgValid)
            {
                unweightedSolution = SolveUnweightedPoissonFromDifferences(
                    dx,
                    dy,
                    width,
                    height,
                    rowPlan,
                    colPlan,
                    sinX2,
                    sinY2,
                    colIn,
                    colOut,
                    cancellationToken);
                solution = unweightedSolution;
            }
        }
        else
        {
            unweightedSolution = SolveUnweightedPoissonFromDifferences(
                dx,
                dy,
                width,
                height,
                rowPlan,
                colPlan,
                sinX2,
                sinY2,
                colIn,
                colOut,
                cancellationToken);
            solution = unweightedSolution;
        }

        // 将泊松方程解的任意直流常数偏移锚定到 (0, 0) 像素的包裹相位，保证无残差场与路径积分锚点习惯一致
        var anchorOffset = (double)wrappedPhase[0] - solution[0];
        if (double.IsFinite(anchorOffset))
        {
            for (var i = 0; i < total; i++)
            {
                solution[i] = NormalizeZero(solution[i] + anchorOffset);
            }
        }

        return solution;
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
            PhaseClosureUnwrapMethod.DctLs => DctLeastSquaresUnwrapRadians(
                normalizedWrapped,
                width,
                height,
                externalQualityWeights,
                cancellationToken),
            _ => ItohUnwrapRadians(normalizedWrapped, width, height, cancellationToken)
        };

        var residueCount = CountResidues(normalizedWrapped, width, height, cancellationToken);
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
            height,
            residueCount);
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

    private static double[] BuildHalfSinSquaredTable(int length)
    {
        var table = new double[length];
        for (var k = 1; k < length; k++)
        {
            var s = Math.Sin(Math.PI * k / (2.0 * length));
            table[k] = s * s;
        }

        return table;
    }

    private static bool TryBuildNormalizedEdgeWeights(
        ReadOnlySpan<double> externalQualityWeights,
        int width,
        int height,
        out double[] wx,
        out double[] wy)
    {
        wx = Array.Empty<double>();
        wy = Array.Empty<double>();
        var total = width * height;
        if (externalQualityWeights.IsEmpty || externalQualityWeights.Length != total)
        {
            return false;
        }

        var maxVal = 0.0;
        var minVal = double.PositiveInfinity;
        for (var i = 0; i < total; i++)
        {
            var q = Math.Max(0.0, externalQualityWeights[i]);
            if (q > maxVal)
            {
                maxVal = q;
            }

            if (q < minVal)
            {
                minVal = q;
            }
        }

        if (!double.IsFinite(maxVal) || maxVal <= 0.0 || (maxVal - minVal) <= (1e-12 * maxVal))
        {
            return false;
        }

        const double minEdgeWeight = 1e-6;
        var nodeWeights = new double[total];
        for (var i = 0; i < total; i++)
        {
            var normalized = Math.Max(0.0, externalQualityWeights[i]) / maxVal;
            nodeWeights[i] = double.IsFinite(normalized)
                ? Math.Clamp(normalized, minEdgeWeight, 1.0)
                : minEdgeWeight;
        }

        wx = new double[total];
        wy = new double[total];
        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                var wHere = nodeWeights[idx];
                if (x + 1 < width)
                {
                    wx[idx] = Math.Min(wHere, nodeWeights[idx + 1]);
                }

                if (y + 1 < height)
                {
                    wy[idx] = Math.Min(wHere, nodeWeights[idx + width]);
                }
            }
        }

        return true;
    }

    private static double[] SolveUnweightedPoissonFromDifferences(
        double[] dx,
        double[] dy,
        int width,
        int height,
        Dct1DPlan rowPlan,
        Dct1DPlan colPlan,
        double[] sinX2,
        double[] sinY2,
        double[] colIn,
        double[] colOut,
        CancellationToken cancellationToken)
    {
        var rho = new double[width * height];
        for (var y = 0; y < height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                var divX = (x + 1 < width ? dx[idx] : 0.0) - (x > 0 ? dx[idx - 1] : 0.0);
                var divY = (y + 1 < height ? dy[idx] : 0.0) - (y > 0 ? dy[idx - width] : 0.0);
                rho[idx] = divX + divY;
            }
        }

        SolvePoissonDct2DInPlace(
            rho,
            width,
            height,
            rowPlan,
            colPlan,
            sinX2,
            sinY2,
            colIn,
            colOut,
            positiveDefinite: false,
            cancellationToken);
        return rho;
    }

    private static double[] SolveWeightedPoissonPcg(
        double[] dx,
        double[] dy,
        double[] wx,
        double[] wy,
        int width,
        int height,
        Dct1DPlan rowPlan,
        Dct1DPlan colPlan,
        double[] sinX2,
        double[] sinY2,
        double[] colIn,
        double[] colOut,
        CancellationToken cancellationToken,
        out bool isValid)
    {
        var total = width * height;
        var rhs = new double[total];
        var maxRhs = 0.0;

        for (var y = 0; y < height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                var bx = (x > 0 ? wx[idx - 1] * dx[idx - 1] : 0.0) - (x + 1 < width ? wx[idx] * dx[idx] : 0.0);
                var by = (y > 0 ? wy[idx - width] * dy[idx - width] : 0.0) - (y + 1 < height ? wy[idx] * dy[idx] : 0.0);
                var val = bx + by;
                rhs[idx] = val;
                var absVal = Math.Abs(val);
                if (absVal > maxRhs)
                {
                    maxRhs = absVal;
                }
            }
        }

        var phi = new double[total];
        if (maxRhs <= 1e-15)
        {
            isValid = true;
            return phi;
        }

        var r = (double[])rhs.Clone();
        var z = new double[total];
        var p = new double[total];
        var ap = new double[total];
        var tol = 1e-7 * Math.Max(1.0, maxRhs);
        var rzOld = 0.0;
        const int maxIterations = 80;
        var converged = false;

        for (var iter = 0; iter < maxIterations; iter++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Array.Copy(r, z, total);
            SolvePoissonDct2DInPlace(
                z,
                width,
                height,
                rowPlan,
                colPlan,
                sinX2,
                sinY2,
                colIn,
                colOut,
                positiveDefinite: true,
                cancellationToken);

            var rzNew = 0.0;
            for (var i = 0; i < total; i++)
            {
                rzNew += r[i] * z[i];
            }

            if (!double.IsFinite(rzNew) || rzNew <= 1e-30)
            {
                // Only treat early exit as converged when the residual itself is already within tolerance.
                var residualMax = 0.0;
                for (var i = 0; i < total; i++)
                {
                    var absR = Math.Abs(r[i]);
                    if (absR > residualMax)
                    {
                        residualMax = absR;
                    }
                }

                converged = double.IsFinite(residualMax) && residualMax <= tol;
                break;
            }

            if (iter == 0)
            {
                Array.Copy(z, p, total);
            }
            else
            {
                var beta = rzNew / rzOld;
                if (!double.IsFinite(beta))
                {
                    break;
                }

                for (var i = 0; i < total; i++)
                {
                    p[i] = z[i] + (beta * p[i]);
                }
            }

            ApplyWeightedNegLaplacian(p, wx, wy, width, height, ap, cancellationToken);

            var pAp = 0.0;
            for (var i = 0; i < total; i++)
            {
                pAp += p[i] * ap[i];
            }

            if (!double.IsFinite(pAp) || pAp <= 1e-30)
            {
                break;
            }

            var alpha = rzNew / pAp;
            if (!double.IsFinite(alpha))
            {
                break;
            }

            var maxResidual = 0.0;
            for (var i = 0; i < total; i++)
            {
                phi[i] += alpha * p[i];
                r[i] -= alpha * ap[i];
                var absR = Math.Abs(r[i]);
                if (absR > maxResidual)
                {
                    maxResidual = absR;
                }
            }

            rzOld = rzNew;
            if (maxResidual <= tol)
            {
                converged = true;
                break;
            }
        }

        if (!converged)
        {
            isValid = false;
            return phi;
        }

        for (var i = 0; i < total; i++)
        {
            if (!double.IsFinite(phi[i]))
            {
                isValid = false;
                return phi;
            }
        }

        isValid = true;
        return phi;
    }

    private static void ApplyWeightedNegLaplacian(
        double[] xField,
        double[] wx,
        double[] wy,
        int width,
        int height,
        double[] destination,
        CancellationToken cancellationToken)
    {
        for (var y = 0; y < height; y++)
        {
            if ((y & 63) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                var center = xField[idx];
                var acc = 0.0;

                if (x + 1 < width)
                {
                    acc += wx[idx] * (center - xField[idx + 1]);
                }

                if (x > 0)
                {
                    acc += wx[idx - 1] * (center - xField[idx - 1]);
                }

                if (y + 1 < height)
                {
                    acc += wy[idx] * (center - xField[idx + width]);
                }

                if (y > 0)
                {
                    acc += wy[idx - width] * (center - xField[idx - width]);
                }

                destination[idx] = acc;
            }
        }
    }

    private static void SolvePoissonDct2DInPlace(
        double[] buffer,
        int width,
        int height,
        Dct1DPlan rowPlan,
        Dct1DPlan colPlan,
        double[] sinX2,
        double[] sinY2,
        double[] colIn,
        double[] colOut,
        bool positiveDefinite,
        CancellationToken cancellationToken)
    {
        var rowTemp = new double[width];

        // 1. 前向 2D DCT-II（先行后列）
        for (var y = 0; y < height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rowSpan = buffer.AsSpan(y * width, width);
            rowPlan.ForwardDct2(rowSpan, rowTemp);
            rowTemp.AsSpan().CopyTo(rowSpan);
        }

        if (height > 1)
        {
            for (var x = 0; x < width; x++)
            {
                if ((x & 31) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                for (var y = 0; y < height; y++)
                {
                    colIn[y] = buffer[(y * width) + x];
                }

                colPlan.ForwardDct2(colIn, colOut);
                for (var y = 0; y < height; y++)
                {
                    buffer[(y * width) + x] = colOut[y];
                }
            }
        }

        // 2. 频域除以 Neumann 离散拉普拉斯特征值：λ(v,u) = -4*(sin²(πu/2W) + sin²(πv/2H))
        buffer[0] = 0.0;
        for (var v = 0; v < height; v++)
        {
            if ((v & 63) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var rowOffset = v * width;
            var sy = sinY2[v];
            var startU = v == 0 ? 1 : 0;
            for (var u = startU; u < width; u++)
            {
                var denomMag = 4.0 * (sinX2[u] + sy);
                buffer[rowOffset + u] /= positiveDefinite ? denomMag : -denomMag;
            }
        }

        // 3. 逆向 2D DCT-II（先列后行）
        if (height > 1)
        {
            for (var x = 0; x < width; x++)
            {
                if ((x & 31) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                for (var y = 0; y < height; y++)
                {
                    colIn[y] = buffer[(y * width) + x];
                }

                colPlan.InverseDct2(colIn, colOut);
                for (var y = 0; y < height; y++)
                {
                    buffer[(y * width) + x] = colOut[y];
                }
            }
        }

        for (var y = 0; y < height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rowSpan = buffer.AsSpan(y * width, width);
            rowPlan.InverseDct2(rowSpan, rowTemp);
            rowTemp.AsSpan().CopyTo(rowSpan);
        }
    }

    /// <summary>
    /// 任意正整数长度的纯托管 O(N log N) 正交 1D DCT-II / IDCT-II（Makhoul 1980 + Radix-2 / Bluestein FFT）。
    /// </summary>
    private sealed class Dct1DPlan
    {
        private readonly int _n;
        private readonly bool _isPowerOfTwo;
        private readonly double _scale0;
        private readonly double _scaleK;
        private readonly double[] _cosShift;
        private readonly double[] _sinShift;
        private readonly double[] _workRe;
        private readonly double[] _workIm;

        // 非 2 的幂长度使用的 Bluestein Chirp-Z 预计算表与工作区
        private readonly int _bluesteinSize;
        private readonly double[]? _chirpRe;
        private readonly double[]? _chirpIm;
        private readonly double[]? _kernelFftRe;
        private readonly double[]? _kernelFftIm;
        private readonly double[]? _bluesteinRe;
        private readonly double[]? _bluesteinIm;

        public Dct1DPlan(int length)
        {
            _n = length;
            _scale0 = length > 0 ? Math.Sqrt(1.0 / length) : 1.0;
            _scaleK = length > 0 ? Math.Sqrt(2.0 / length) : 1.0;
            _isPowerOfTwo = length > 0 && (length & (length - 1)) == 0;
            _cosShift = new double[length];
            _sinShift = new double[length];
            _workRe = new double[length];
            _workIm = new double[length];

            for (var k = 0; k < length; k++)
            {
                var angle = Math.PI * k / (2.0 * length);
                _cosShift[k] = Math.Cos(angle);
                _sinShift[k] = -Math.Sin(angle);
            }

            if (length > 1 && !_isPowerOfTwo)
            {
                var m = 1;
                var minLen = (2 * length) - 1;
                while (m < minLen)
                {
                    m <<= 1;
                }

                _bluesteinSize = m;
                _chirpRe = new double[length];
                _chirpIm = new double[length];
                _kernelFftRe = new double[m];
                _kernelFftIm = new double[m];
                _bluesteinRe = new double[m];
                _bluesteinIm = new double[m];

                var twoN = 2L * length;
                for (var k = 0; k < length; k++)
                {
                    var sqMod = ((long)k * k) % twoN;
                    var angle = Math.PI * sqMod / length;
                    _chirpRe[k] = Math.Cos(angle);
                    _chirpIm[k] = -Math.Sin(angle);
                }

                _kernelFftRe[0] = 1.0;
                _kernelFftIm[0] = 0.0;
                for (var k = 1; k < length; k++)
                {
                    var kr = _chirpRe[k];
                    var ki = -_chirpIm[k];
                    _kernelFftRe[k] = kr;
                    _kernelFftIm[k] = ki;
                    _kernelFftRe[m - k] = kr;
                    _kernelFftIm[m - k] = ki;
                }

                Radix2Fft(_kernelFftRe, _kernelFftIm, m, inverse: false);
            }
        }

        public void ForwardDct2(ReadOnlySpan<double> input, Span<double> output)
        {
            if (_n == 1)
            {
                output[0] = input[0];
                return;
            }

            var halfEven = (_n + 1) >> 1;
            var halfOdd = _n >> 1;
            for (var m = 0; m < halfEven; m++)
            {
                _workRe[m] = input[2 * m];
            }

            for (var m = 0; m < halfOdd; m++)
            {
                _workRe[_n - 1 - m] = input[(2 * m) + 1];
            }

            Array.Clear(_workIm, 0, _n);
            ForwardDftInPlace(_workRe, _workIm);

            output[0] = _scale0 * _workRe[0];
            for (var k = 1; k < _n; k++)
            {
                output[k] = _scaleK * ((_workRe[k] * _cosShift[k]) - (_workIm[k] * _sinShift[k]));
            }
        }

        public void InverseDct2(ReadOnlySpan<double> input, Span<double> output)
        {
            if (_n == 1)
            {
                output[0] = input[0];
                return;
            }

            _workRe[0] = _scale0 * input[0];
            _workIm[0] = 0.0;
            for (var k = 1; k < _n; k++)
            {
                var scaled = _scaleK * input[k];
                _workRe[k] = scaled * _cosShift[k];
                _workIm[k] = scaled * _sinShift[k];
            }

            ForwardDftInPlace(_workRe, _workIm);

            var halfEven = (_n + 1) >> 1;
            var halfOdd = _n >> 1;
            for (var m = 0; m < halfEven; m++)
            {
                output[2 * m] = _workRe[m];
            }

            for (var m = 0; m < halfOdd; m++)
            {
                output[(2 * m) + 1] = _workRe[_n - 1 - m];
            }
        }

        private void ForwardDftInPlace(double[] re, double[] im)
        {
            if (_isPowerOfTwo)
            {
                Radix2Fft(re, im, _n, inverse: false);
                return;
            }

            var m = _bluesteinSize;
            var aRe = _bluesteinRe!;
            var aIm = _bluesteinIm!;
            var cRe = _chirpRe!;
            var cIm = _chirpIm!;
            var bRe = _kernelFftRe!;
            var bIm = _kernelFftIm!;

            for (var k = 0; k < _n; k++)
            {
                var xr = re[k];
                var xi = im[k];
                var wr = cRe[k];
                var wi = cIm[k];
                aRe[k] = (xr * wr) - (xi * wi);
                aIm[k] = (xr * wi) + (xi * wr);
            }

            Array.Clear(aRe, _n, m - _n);
            Array.Clear(aIm, _n, m - _n);

            Radix2Fft(aRe, aIm, m, inverse: false);

            for (var j = 0; j < m; j++)
            {
                var ar = aRe[j];
                var ai = aIm[j];
                var br = bRe[j];
                var bi = bIm[j];
                aRe[j] = (ar * br) - (ai * bi);
                aIm[j] = (ar * bi) + (ai * br);
            }

            Radix2Fft(aRe, aIm, m, inverse: true);

            for (var k = 0; k < _n; k++)
            {
                var cr = aRe[k];
                var ci = aIm[k];
                var wr = cRe[k];
                var wi = cIm[k];
                re[k] = (cr * wr) - (ci * wi);
                im[k] = (cr * wi) + (ci * wr);
            }
        }

        private static void Radix2Fft(double[] re, double[] im, int n, bool inverse)
        {
            for (int i = 1, j = 0; i < n; i++)
            {
                var bit = n >> 1;
                for (; (j & bit) != 0; bit >>= 1)
                {
                    j ^= bit;
                }

                j ^= bit;

                if (i < j)
                {
                    (re[i], re[j]) = (re[j], re[i]);
                    (im[i], im[j]) = (im[j], im[i]);
                }
            }

            var sign = inverse ? 1.0 : -1.0;
            for (var len = 2; len <= n; len <<= 1)
            {
                var half = len >> 1;
                var angleStep = sign * TwoPi / len;
                var wLenRe = Math.Cos(angleStep);
                var wLenIm = Math.Sin(angleStep);

                for (var i = 0; i < n; i += len)
                {
                    var wRe = 1.0;
                    var wIm = 0.0;
                    for (var j = 0; j < half; j++)
                    {
                        var uRe = re[i + j];
                        var uIm = im[i + j];
                        var tRe = re[i + j + half];
                        var tIm = im[i + j + half];
                        var vRe = (tRe * wRe) - (tIm * wIm);
                        var vIm = (tRe * wIm) + (tIm * wRe);

                        re[i + j] = uRe + vRe;
                        im[i + j] = uIm + vIm;
                        re[i + j + half] = uRe - vRe;
                        im[i + j + half] = uIm - vIm;

                        var nextWRe = (wRe * wLenRe) - (wIm * wLenIm);
                        var nextWIm = (wRe * wLenIm) + (wIm * wLenRe);
                        wRe = nextWRe;
                        wIm = nextWIm;
                    }
                }
            }

            if (inverse)
            {
                var invN = 1.0 / n;
                for (var i = 0; i < n; i++)
                {
                    re[i] *= invN;
                    im[i] *= invN;
                }
            }
        }
    }
}
