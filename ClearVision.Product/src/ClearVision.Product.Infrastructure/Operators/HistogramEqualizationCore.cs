// HistogramEqualizationCore.cs
// 直方图均衡化算子纯托管核心与图像输入契约提供器（零 OpenCV 原生依赖）

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum HistogramEqualizationMethod
{
    Global = 0,
    Clahe = 1
}

internal enum HistogramEqualizationRoute
{
    SingleChannel = 0,
    PerColorChannel = 1,
    ColorLuminanceYuv8U = 2,
    ColorLuminanceLab8U = 3,
    ColorLuminanceYCrCb16U = 4,
    ColorLuminanceYCrCb32F = 5
}

internal readonly record struct HistogramEqualizationParameters(
    HistogramEqualizationMethod Method,
    string NormalizedMethod,
    double ClipLimit,
    int TileGridSize,
    bool ApplyToEachChannel);

internal readonly record struct HistogramEqualizationExecutionPlan(
    HistogramEqualizationRoute Route,
    string Depth,
    int InputChannels,
    int OutputChannels,
    bool PreserveAlpha,
    string ResolvedLuminanceSpace);

internal static class HistogramEqualizationCore
{
    public const string DefaultMethod = "Global";
    public const string ClaheMethod = "CLAHE";
    public const double DefaultClipLimit = 2.0;
    public const double MinClipLimit = 0.0;
    public const double MaxClipLimit = 100.0;
    public const int DefaultTileGridSize = 8;
    public const int MinTileGridSize = 1;
    public const int MaxTileGridSize = 64;
    public const bool DefaultApplyToEachChannel = false;

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv32F = "CV_32F";

    public const int ByteHistogramBins = 256;
    public const int UInt16HistogramBins = 65536;
    public const int FloatGlobalHistogramBins = 65536;
    public const int FloatClaheHistogramBins = 4096;

    // BT.601 标准亮度权重 (Y = 0.299*R + 0.587*G + 0.114*B)
    private const double Bt601RedWeight = 0.299;
    private const double Bt601GreenWeight = 0.587;
    private const double Bt601BlueWeight = 0.114;
    private const double InvBt601RedOverGreen = Bt601RedWeight / Bt601GreenWeight;
    private const double InvBt601BlueOverGreen = Bt601BlueWeight / Bt601GreenWeight;

    public static ValidationResult ValidateParameters(Operator @operator)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        return TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    public static bool TryParseParameters(
        Operator @operator,
        out HistogramEqualizationParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = default;

        if (!TryValidateNoDuplicateParameters(@operator, out error))
        {
            return false;
        }

        if (!TryReadStrictStringParam(@operator, "Method", DefaultMethod, out var rawMethod) ||
            !TryNormalizeMethod(rawMethod, out var method, out var normalizedMethod))
        {
            error = $"Unsupported histogram equalization method: {rawMethod}";
            return false;
        }

        if (!TryReadStrictDoubleParam(@operator, "ClipLimit", DefaultClipLimit, out var clipLimit) ||
            clipLimit < MinClipLimit ||
            clipLimit > MaxClipLimit)
        {
            error = $"ClipLimit must be a finite number between {MinClipLimit:F0} and {MaxClipLimit:F0}.";
            return false;
        }

        // 注意：必须无条件校验 TileGridSize / TileSize（含默认 Method="Global" 时），保持既有契约回归兼容。
        if (!TryResolveTileGridSize(@operator, out var tileGridSize, out var tileError))
        {
            error = tileError;
            return false;
        }

        if (!TryReadStrictBoolParam(@operator, "ApplyToEachChannel", DefaultApplyToEachChannel, out var applyToEachChannel))
        {
            error = "ApplyToEachChannel must be a valid boolean value.";
            return false;
        }

        parameters = new HistogramEqualizationParameters(
            method,
            normalizedMethod,
            clipLimit,
            tileGridSize,
            applyToEachChannel);
        error = string.Empty;
        return true;
    }

    public static bool TryBuildExecutionPlan(
        HistogramEqualizationParameters parameters,
        string inputDepth,
        int inputChannels,
        out HistogramEqualizationExecutionPlan plan,
        out string error)
    {
        plan = default;

        if (inputDepth is not (DepthCv8U or DepthCv16U or DepthCv32F))
        {
            error = $"Unsupported image depth '{inputDepth}'. HistogramEqualization supports CV_8U, CV_16U, and CV_32F.";
            return false;
        }

        if (inputChannels is not (1 or 3 or 4))
        {
            error = $"Unsupported image channel count '{inputChannels}'. Expected 1, 3, or 4 channels.";
            return false;
        }

        if (inputChannels == 1)
        {
            plan = new HistogramEqualizationExecutionPlan(
                HistogramEqualizationRoute.SingleChannel,
                inputDepth,
                1,
                1,
                PreserveAlpha: false,
                ResolvedLuminanceSpace: "Gray");
            error = string.Empty;
            return true;
        }

        var preserveAlpha = inputChannels == 4;
        if (parameters.ApplyToEachChannel)
        {
            plan = new HistogramEqualizationExecutionPlan(
                HistogramEqualizationRoute.PerColorChannel,
                inputDepth,
                inputChannels,
                inputChannels,
                preserveAlpha,
                ResolvedLuminanceSpace: "BGR");
            error = string.Empty;
            return true;
        }

        var (route, lumaSpace) = inputDepth switch
        {
            DepthCv8U => parameters.Method == HistogramEqualizationMethod.Clahe
                ? (HistogramEqualizationRoute.ColorLuminanceLab8U, "Lab")
                : (HistogramEqualizationRoute.ColorLuminanceYuv8U, "YUV"),
            DepthCv16U => (HistogramEqualizationRoute.ColorLuminanceYCrCb16U, "YCrCb"),
            DepthCv32F => (HistogramEqualizationRoute.ColorLuminanceYCrCb32F, "YCrCb"),
            _ => default
        };

        plan = new HistogramEqualizationExecutionPlan(
            route,
            inputDepth,
            inputChannels,
            inputChannels,
            preserveAlpha,
            lumaSpace);
        error = string.Empty;
        return true;
    }

    public static bool TryNormalizeMethod(
        string? rawMethod,
        out HistogramEqualizationMethod method,
        out string normalizedMethod)
    {
        if (!TryExtractOptionToken(rawMethod, out var token))
        {
            method = HistogramEqualizationMethod.Global;
            normalizedMethod = string.Empty;
            return false;
        }

        switch (token.ToLowerInvariant())
        {
            case "global":
                method = HistogramEqualizationMethod.Global;
                normalizedMethod = DefaultMethod;
                return true;
            case "clahe":
                method = HistogramEqualizationMethod.Clahe;
                normalizedMethod = ClaheMethod;
                return true;
            default:
                method = HistogramEqualizationMethod.Global;
                normalizedMethod = string.Empty;
                return false;
        }
    }

    private static bool TryValidateNoDuplicateParameters(Operator @operator, out string error)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in @operator.Parameters)
        {
            if (string.IsNullOrWhiteSpace(parameter.Name))
            {
                continue;
            }

            if (!seen.Add(parameter.Name))
            {
                error = $"Duplicate or case-conflicting parameter '{parameter.Name}' is not allowed.";
                return false;
            }
        }

        error = string.Empty;
        return true;
    }

    private static bool TryExtractOptionToken(string? raw, out string token)
    {
        token = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        var pipeIdx = trimmed.IndexOf('|');
        if (pipeIdx < 0)
        {
            token = trimmed;
            return true;
        }

        if (pipeIdx == 0 || trimmed.IndexOf('|', pipeIdx + 1) >= 0)
        {
            return false;
        }

        var candidate = trimmed[..pipeIdx].Trim();
        var label = trimmed[(pipeIdx + 1)..].Trim();
        if (string.IsNullOrEmpty(candidate) || string.IsNullOrEmpty(label))
        {
            return false;
        }

        token = candidate;
        return true;
    }

    public static bool TryResolveTileGridSize(Operator @operator, out int tileGridSize, out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        tileGridSize = DefaultTileGridSize;

        var hasTileGridParam = TryFindRawParameterValue(@operator, "TileGridSize", out var rawTileGridSize) &&
                               !IsNullPayload(rawTileGridSize);
        var hasLegacyTileSizeParam = TryFindRawParameterValue(@operator, "TileSize", out var rawLegacyTileSize) &&
                                     !IsNullPayload(rawLegacyTileSize);

        int resolved;
        if (hasTileGridParam)
        {
            if (!TryParseStrictIntValue(rawTileGridSize, out var parsedTileGrid))
            {
                error = $"TileGridSize must be an integer between {MinTileGridSize} and {MaxTileGridSize}.";
                return false;
            }

            if (hasLegacyTileSizeParam && parsedTileGrid == DefaultTileGridSize)
            {
                // 兼容历史流程：当元数据种子注入默认 TileGridSize=8 且同时携带旧参数 TileSize 时，优先读取旧参数。
                if (!TryParseStrictIntValue(rawLegacyTileSize, out var parsedLegacy))
                {
                    error = $"TileGridSize must be an integer between {MinTileGridSize} and {MaxTileGridSize}.";
                    return false;
                }

                resolved = parsedLegacy;
            }
            else
            {
                resolved = parsedTileGrid;
            }
        }
        else if (hasLegacyTileSizeParam)
        {
            if (!TryParseStrictIntValue(rawLegacyTileSize, out resolved))
            {
                error = $"TileGridSize must be an integer between {MinTileGridSize} and {MaxTileGridSize}.";
                return false;
            }
        }
        else
        {
            resolved = DefaultTileGridSize;
        }

        if (resolved < MinTileGridSize || resolved > MaxTileGridSize)
        {
            error = $"TileGridSize must be between {MinTileGridSize} and {MaxTileGridSize}.";
            return false;
        }

        tileGridSize = resolved;
        error = string.Empty;
        return true;
    }

    public static bool IsFlat8U(ReadOnlySpan<byte> data)
    {
        if (data.Length <= 1)
        {
            return true;
        }

        var first = data[0];
        for (var i = 1; i < data.Length; i++)
        {
            if (data[i] != first)
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsFlat16U(ReadOnlySpan<ushort> data)
    {
        if (data.Length <= 1)
        {
            return true;
        }

        var first = data[0];
        for (var i = 1; i < data.Length; i++)
        {
            if (data[i] != first)
            {
                return false;
            }
        }

        return true;
    }

    public static bool TryInspectRange32F(
        ReadOnlySpan<float> data,
        out float minValue,
        out float maxValue,
        out bool isFlat,
        out string error)
    {
        minValue = 0f;
        maxValue = 0f;
        isFlat = true;

        if (data.IsEmpty)
        {
            error = string.Empty;
            return true;
        }

        var first = data[0];
        if (!float.IsFinite(first))
        {
            error = "Input floating-point image contains non-finite values (NaN or Infinity).";
            return false;
        }

        var min = first;
        var max = first;
        for (var i = 1; i < data.Length; i++)
        {
            var v = data[i];
            if (!float.IsFinite(v))
            {
                error = "Input floating-point image contains non-finite values (NaN or Infinity).";
                return false;
            }

            if (v < min)
            {
                min = v;
            }

            if (v > max)
            {
                max = v;
            }
        }

        minValue = min;
        maxValue = max;
        isFlat = max <= min;
        error = string.Empty;
        return true;
    }

    public static byte[] EqualizeGlobal8U(ReadOnlySpan<byte> src)
    {
        if (src.IsEmpty)
        {
            return [];
        }

        var dst = new byte[src.Length];
        EqualizeGlobal8U(src, dst);
        return dst;
    }

    public static void EqualizeGlobal8U(ReadOnlySpan<byte> src, Span<byte> dst)
    {
        if (dst.Length < src.Length)
        {
            throw new ArgumentException("Destination span is shorter than source span.", nameof(dst));
        }

        if (src.IsEmpty)
        {
            return;
        }

        Span<int> hist = stackalloc int[ByteHistogramBins];
        for (var i = 0; i < src.Length; i++)
        {
            hist[src[i]]++;
        }

        var minBin = 0;
        while (minBin < ByteHistogramBins && hist[minBin] == 0)
        {
            minBin++;
        }

        var maxBin = ByteHistogramBins - 1;
        while (maxBin > minBin && hist[maxBin] == 0)
        {
            maxBin--;
        }

        // 平坦常值图退化保护：零动态范围时保持原常值不变，绝不坍缩为全黑 0。
        if (minBin >= maxBin)
        {
            src.CopyTo(dst);
            return;
        }

        long totalPixels = src.Length;
        long cdfMin = hist[minBin];
        var denom = (double)(totalPixels - cdfMin);

        Span<byte> lut = stackalloc byte[ByteHistogramBins];
        long cdf = 0;
        for (var v = 0; v < ByteHistogramBins; v++)
        {
            cdf += hist[v];
            if (v <= minBin)
            {
                lut[v] = 0;
            }
            else
            {
                var mapped = (int)Math.Round((cdf - cdfMin) * 255.0 / denom);
                lut[v] = (byte)Math.Clamp(mapped, 0, 255);
            }
        }

        for (var i = 0; i < src.Length; i++)
        {
            dst[i] = lut[src[i]];
        }
    }

    public static ushort[] EqualizeGlobal16U(ReadOnlySpan<ushort> src)
    {
        if (src.IsEmpty)
        {
            return [];
        }

        var dst = new ushort[src.Length];
        EqualizeGlobal16U(src, dst);
        return dst;
    }

    public static void EqualizeGlobal16U(ReadOnlySpan<ushort> src, Span<ushort> dst)
    {
        if (dst.Length < src.Length)
        {
            throw new ArgumentException("Destination span is shorter than source span.", nameof(dst));
        }

        if (src.IsEmpty)
        {
            return;
        }

        // 65536 桶全量程直方图，彻底消除 8 位往返 256 级阶梯截断损失。
        var hist = new int[UInt16HistogramBins];
        for (var i = 0; i < src.Length; i++)
        {
            hist[src[i]]++;
        }

        var minBin = 0;
        while (minBin < UInt16HistogramBins && hist[minBin] == 0)
        {
            minBin++;
        }

        var maxBin = UInt16HistogramBins - 1;
        while (maxBin > minBin && hist[maxBin] == 0)
        {
            maxBin--;
        }

        // 平坦常值图退化保护：保持 16 位原始常值像素不变，绝不坍缩为 0。
        if (minBin >= maxBin)
        {
            src.CopyTo(dst);
            return;
        }

        long totalPixels = src.Length;
        long cdfMin = hist[minBin];
        var denom = (double)(totalPixels - cdfMin);

        var lut = new ushort[UInt16HistogramBins];
        long cdf = 0;
        for (var v = 0; v < UInt16HistogramBins; v++)
        {
            cdf += hist[v];
            if (v <= minBin)
            {
                lut[v] = 0;
            }
            else
            {
                var mapped = (int)Math.Round((cdf - cdfMin) * 65535.0 / denom);
                lut[v] = (ushort)Math.Clamp(mapped, 0, ushort.MaxValue);
            }
        }

        for (var i = 0; i < src.Length; i++)
        {
            dst[i] = lut[src[i]];
        }
    }

    public static bool TryEqualizeGlobal32F(
        ReadOnlySpan<float> src,
        out float[] dst,
        out string error)
    {
        if (src.IsEmpty)
        {
            dst = [];
            error = string.Empty;
            return true;
        }

        dst = new float[src.Length];
        if (!TryEqualizeGlobal32F(src, dst.AsSpan(), out error))
        {
            dst = [];
            return false;
        }

        return true;
    }

    public static bool TryEqualizeGlobal32F(
        ReadOnlySpan<float> src,
        Span<float> dst,
        out string error)
    {
        if (dst.Length < src.Length)
        {
            throw new ArgumentException("Destination span is shorter than source span.", nameof(dst));
        }

        if (!TryInspectRange32F(src, out var minFloat, out var maxFloat, out var isFlat, out error))
        {
            return false;
        }

        if (src.IsEmpty)
        {
            return true;
        }

        if (isFlat)
        {
            src.CopyTo(dst);
            return true;
        }

        double minVal = minFloat;
        double maxVal = maxFloat;
        ResolveFloatTargetDomain(minVal, maxVal, out var outMin, out var outMax);
        return TryEqualizeGlobal32FWithTargetDomain(src, dst, minVal, maxVal, outMin, outMax, out error);
    }

    internal static bool TryEqualizeGlobal32FWithTargetDomain(
        ReadOnlySpan<float> src,
        Span<float> dst,
        double minVal,
        double maxVal,
        double outMin,
        double outMax,
        out string error)
    {
        var range = maxVal - minVal;
        if (!double.IsFinite(range) || range <= 0.0)
        {
            src.CopyTo(dst);
            error = string.Empty;
            return true;
        }

        var hist = new int[FloatGlobalHistogramBins];
        var binScale = FloatGlobalHistogramBins / range;
        for (var i = 0; i < src.Length; i++)
        {
            var pos = (src[i] - minVal) * binScale;
            var bin = Math.Clamp((int)Math.Floor(pos), 0, FloatGlobalHistogramBins - 1);
            hist[bin]++;
        }

        var edgeCdf = new long[FloatGlobalHistogramBins + 1];
        for (var b = 0; b < FloatGlobalHistogramBins; b++)
        {
            edgeCdf[b + 1] = edgeCdf[b] + hist[b];
        }

        var invTotal = 1.0 / src.Length;
        var outSpan = outMax - outMin;

        for (var i = 0; i < src.Length; i++)
        {
            var pos = Math.Clamp((src[i] - minVal) * binScale, 0.0, FloatGlobalHistogramBins);
            int bin;
            double frac;
            if (pos >= FloatGlobalHistogramBins)
            {
                bin = FloatGlobalHistogramBins - 1;
                frac = 1.0;
            }
            else
            {
                bin = (int)Math.Floor(pos);
                frac = pos - bin;
            }

            var interpCdf = edgeCdf[bin] + (frac * hist[bin]);
            var normalized = Math.Clamp(interpCdf * invTotal, 0.0, 1.0);
            var mapped = outMin + (normalized * outSpan);
            dst[i] = (float)Math.Clamp(mapped, outMin, outMax);
        }

        error = string.Empty;
        return true;
    }

    public static byte[] EqualizeClahe8U(
        ReadOnlySpan<byte> src,
        int width,
        int height,
        double clipLimit,
        int tileGridSize)
    {
        ValidateImageDimensions(src.Length, width, height, clipLimit, tileGridSize);
        var dst = new byte[src.Length];
        if (IsFlat8U(src))
        {
            src.CopyTo(dst);
            return dst;
        }

        BuildTileGrid(width, height, tileGridSize, out var tilesX, out var tilesY, out var xStarts, out var xEnds, out var yStarts, out var yEnds, out var cx, out var cy);
        var tileLuts = new float[tilesX * tilesY][];
        var hist = new int[ByteHistogramBins];

        for (var ty = 0; ty < tilesY; ty++)
        {
            var y0 = yStarts[ty];
            var y1 = yEnds[ty];
            for (var tx = 0; tx < tilesX; tx++)
            {
                Array.Clear(hist, 0, ByteHistogramBins);
                var x0 = xStarts[tx];
                var x1 = xEnds[tx];
                var tilePixels = (x1 - x0) * (y1 - y0);

                for (var y = y0; y < y1; y++)
                {
                    var rowOffset = y * width;
                    for (var x = x0; x < x1; x++)
                    {
                        hist[src[rowOffset + x]]++;
                    }
                }

                ClipAndRedistributeHistogram(hist, tilePixels, clipLimit);
                var lut = new float[ByteHistogramBins];
                var scale = 255.0 / tilePixels;
                long sum = 0;
                for (var b = 0; b < ByteHistogramBins; b++)
                {
                    sum += hist[b];
                    lut[b] = (float)Math.Clamp(sum * scale, 0.0, 255.0);
                }

                tileLuts[(ty * tilesX) + tx] = lut;
            }
        }

        ComputeAxisInterpolation(width, tilesX, cx, out var tx0Arr, out var tx1Arr, out var wxArr);
        ComputeAxisInterpolation(height, tilesY, cy, out var ty0Arr, out var ty1Arr, out var wyArr);

        for (var y = 0; y < height; y++)
        {
            var ty0 = ty0Arr[y];
            var ty1 = ty1Arr[y];
            var wy = wyArr[y];
            var rowOffset = y * width;

            for (var x = 0; x < width; x++)
            {
                var tx0 = tx0Arr[x];
                var tx1 = tx1Arr[x];
                var wx = wxArr[x];
                var v = src[rowOffset + x];

                var v00 = tileLuts[(ty0 * tilesX) + tx0][v];
                var v10 = tileLuts[(ty0 * tilesX) + tx1][v];
                var v01 = tileLuts[(ty1 * tilesX) + tx0][v];
                var v11 = tileLuts[(ty1 * tilesX) + tx1][v];

                var top = v00 + (wx * (v10 - v00));
                var bottom = v01 + (wx * (v11 - v01));
                var blended = top + (wy * (bottom - top));
                dst[rowOffset + x] = (byte)Math.Clamp((int)Math.Round(blended), 0, 255);
            }
        }

        return dst;
    }

    public static ushort[] EqualizeClahe16U(
        ReadOnlySpan<ushort> src,
        int width,
        int height,
        double clipLimit,
        int tileGridSize)
    {
        ValidateImageDimensions(src.Length, width, height, clipLimit, tileGridSize);
        var dst = new ushort[src.Length];
        if (IsFlat16U(src))
        {
            src.CopyTo(dst);
            return dst;
        }

        BuildTileGrid(width, height, tileGridSize, out var tilesX, out var tilesY, out var xStarts, out var xEnds, out var yStarts, out var yEnds, out var cx, out var cy);
        var tileLuts = new ushort[tilesX * tilesY][];
        var hist = new int[UInt16HistogramBins];

        for (var ty = 0; ty < tilesY; ty++)
        {
            var y0 = yStarts[ty];
            var y1 = yEnds[ty];
            for (var tx = 0; tx < tilesX; tx++)
            {
                Array.Clear(hist, 0, UInt16HistogramBins);
                var x0 = xStarts[tx];
                var x1 = xEnds[tx];
                var tilePixels = (x1 - x0) * (y1 - y0);

                for (var y = y0; y < y1; y++)
                {
                    var rowOffset = y * width;
                    for (var x = x0; x < x1; x++)
                    {
                        hist[src[rowOffset + x]]++;
                    }
                }

                ClipAndRedistributeHistogram(hist, tilePixels, clipLimit);
                var lut = new ushort[UInt16HistogramBins];
                var scale = 65535.0 / tilePixels;
                long sum = 0;
                for (var b = 0; b < UInt16HistogramBins; b++)
                {
                    sum += hist[b];
                    lut[b] = (ushort)Math.Clamp((int)Math.Round(sum * scale), 0, ushort.MaxValue);
                }

                tileLuts[(ty * tilesX) + tx] = lut;
            }
        }

        ComputeAxisInterpolation(width, tilesX, cx, out var tx0Arr, out var tx1Arr, out var wxArr);
        ComputeAxisInterpolation(height, tilesY, cy, out var ty0Arr, out var ty1Arr, out var wyArr);

        for (var y = 0; y < height; y++)
        {
            var ty0 = ty0Arr[y];
            var ty1 = ty1Arr[y];
            var wy = wyArr[y];
            var rowOffset = y * width;

            for (var x = 0; x < width; x++)
            {
                var tx0 = tx0Arr[x];
                var tx1 = tx1Arr[x];
                var wx = wxArr[x];
                var v = src[rowOffset + x];

                var v00 = tileLuts[(ty0 * tilesX) + tx0][v];
                var v10 = tileLuts[(ty0 * tilesX) + tx1][v];
                var v01 = tileLuts[(ty1 * tilesX) + tx0][v];
                var v11 = tileLuts[(ty1 * tilesX) + tx1][v];

                var top = v00 + (wx * (v10 - v00));
                var bottom = v01 + (wx * (v11 - v01));
                var blended = top + (wy * (bottom - top));
                dst[rowOffset + x] = (ushort)Math.Clamp((int)Math.Round(blended), 0, ushort.MaxValue);
            }
        }

        return dst;
    }

    public static bool TryEqualizeClahe32F(
        ReadOnlySpan<float> src,
        int width,
        int height,
        double clipLimit,
        int tileGridSize,
        out float[] dst,
        out string error)
    {
        ValidateImageDimensions(src.Length, width, height, clipLimit, tileGridSize);
        if (!TryInspectRange32F(src, out var minFloat, out var maxFloat, out var isFlat, out error))
        {
            dst = [];
            return false;
        }

        dst = new float[src.Length];
        if (isFlat)
        {
            src.CopyTo(dst);
            return true;
        }

        double minVal = minFloat;
        double maxVal = maxFloat;
        ResolveFloatTargetDomain(minVal, maxVal, out var outMin, out var outMax);
        return TryEqualizeClahe32FWithTargetDomain(src, width, height, clipLimit, tileGridSize, minVal, maxVal, outMin, outMax, dst.AsSpan(), out error);
    }

    internal static bool TryEqualizeClahe32FWithTargetDomain(
        ReadOnlySpan<float> src,
        int width,
        int height,
        double clipLimit,
        int tileGridSize,
        double minVal,
        double maxVal,
        double outMin,
        double outMax,
        Span<float> dst,
        out string error)
    {
        var range = maxVal - minVal;
        if (!double.IsFinite(range) || range <= 0.0)
        {
            src.CopyTo(dst);
            error = string.Empty;
            return true;
        }

        BuildTileGrid(width, height, tileGridSize, out var tilesX, out var tilesY, out var xStarts, out var xEnds, out var yStarts, out var yEnds, out var cx, out var cy);
        var tileEdgeCdfs = new float[tilesX * tilesY][];
        var hist = new int[FloatClaheHistogramBins];
        var binScale = FloatClaheHistogramBins / range;
        var outSpan = outMax - outMin;

        for (var ty = 0; ty < tilesY; ty++)
        {
            var y0 = yStarts[ty];
            var y1 = yEnds[ty];
            for (var tx = 0; tx < tilesX; tx++)
            {
                Array.Clear(hist, 0, FloatClaheHistogramBins);
                var x0 = xStarts[tx];
                var x1 = xEnds[tx];
                var tilePixels = (x1 - x0) * (y1 - y0);

                for (var y = y0; y < y1; y++)
                {
                    var rowOffset = y * width;
                    for (var x = x0; x < x1; x++)
                    {
                        var pos = (src[rowOffset + x] - minVal) * binScale;
                        var bin = Math.Clamp((int)Math.Floor(pos), 0, FloatClaheHistogramBins - 1);
                        hist[bin]++;
                    }
                }

                ClipAndRedistributeHistogram(hist, tilePixels, clipLimit);
                var edgeLut = new float[FloatClaheHistogramBins + 1];
                edgeLut[0] = (float)outMin;
                var invTile = 1.0 / tilePixels;
                long sum = 0;
                for (var b = 0; b < FloatClaheHistogramBins; b++)
                {
                    sum += hist[b];
                    var normalized = Math.Clamp(sum * invTile, 0.0, 1.0);
                    edgeLut[b + 1] = (float)(outMin + (normalized * outSpan));
                }

                tileEdgeCdfs[(ty * tilesX) + tx] = edgeLut;
            }
        }

        ComputeAxisInterpolation(width, tilesX, cx, out var tx0Arr, out var tx1Arr, out var wxArr);
        ComputeAxisInterpolation(height, tilesY, cy, out var ty0Arr, out var ty1Arr, out var wyArr);

        for (var y = 0; y < height; y++)
        {
            var ty0 = ty0Arr[y];
            var ty1 = ty1Arr[y];
            var wy = wyArr[y];
            var rowOffset = y * width;

            for (var x = 0; x < width; x++)
            {
                var tx0 = tx0Arr[x];
                var tx1 = tx1Arr[x];
                var wx = wxArr[x];

                var pos = Math.Clamp((src[rowOffset + x] - minVal) * binScale, 0.0, FloatClaheHistogramBins);
                int bin;
                double frac;
                if (pos >= FloatClaheHistogramBins)
                {
                    bin = FloatClaheHistogramBins - 1;
                    frac = 1.0;
                }
                else
                {
                    bin = (int)Math.Floor(pos);
                    frac = pos - bin;
                }

                var v00 = SampleContinuousTileLut(tileEdgeCdfs[(ty0 * tilesX) + tx0], bin, frac);
                var v10 = SampleContinuousTileLut(tileEdgeCdfs[(ty0 * tilesX) + tx1], bin, frac);
                var v01 = SampleContinuousTileLut(tileEdgeCdfs[(ty1 * tilesX) + tx0], bin, frac);
                var v11 = SampleContinuousTileLut(tileEdgeCdfs[(ty1 * tilesX) + tx1], bin, frac);

                var top = v00 + (wx * (v10 - v00));
                var bottom = v01 + (wx * (v11 - v01));
                var blended = top + (wy * (bottom - top));
                dst[rowOffset + x] = (float)Math.Clamp(blended, outMin, outMax);
            }
        }

        error = string.Empty;
        return true;
    }

    public static void EqualizeColor16U(
        ReadOnlySpan<ushort> bChannel,
        ReadOnlySpan<ushort> gChannel,
        ReadOnlySpan<ushort> rChannel,
        ReadOnlySpan<ushort> alphaChannel,
        int width,
        int height,
        HistogramEqualizationParameters parameters,
        out ushort[] outB,
        out ushort[] outG,
        out ushort[] outR,
        out ushort[]? outAlpha)
    {
        var pixelCount = checked(width * height);
        if (bChannel.Length != pixelCount || gChannel.Length != pixelCount || rChannel.Length != pixelCount)
        {
            throw new ArgumentException("BGR 16U channel lengths must match width * height.");
        }

        if (!alphaChannel.IsEmpty && alphaChannel.Length != pixelCount)
        {
            throw new ArgumentException("Alpha 16U channel length must match width * height.", nameof(alphaChannel));
        }

        outAlpha = alphaChannel.IsEmpty ? null : alphaChannel.ToArray();

        if (parameters.ApplyToEachChannel)
        {
            if (parameters.Method == HistogramEqualizationMethod.Clahe)
            {
                outB = EqualizeClahe16U(bChannel, width, height, parameters.ClipLimit, parameters.TileGridSize);
                outG = EqualizeClahe16U(gChannel, width, height, parameters.ClipLimit, parameters.TileGridSize);
                outR = EqualizeClahe16U(rChannel, width, height, parameters.ClipLimit, parameters.TileGridSize);
            }
            else
            {
                outB = EqualizeGlobal16U(bChannel);
                outG = EqualizeGlobal16U(gChannel);
                outR = EqualizeGlobal16U(rChannel);
            }

            return;
        }

        // 亮度模式：BT.601 YCrCb 空间仅对 16 位亮度 Y (0..65535) 均衡，严格保护色度分量 (dR, dB) 与平坦图恒等性。
        var y16 = new ushort[pixelCount];
        var dR = new double[pixelCount];
        var dB = new double[pixelCount];

        for (var i = 0; i < pixelCount; i++)
        {
            double b = bChannel[i];
            double g = gChannel[i];
            double r = rChannel[i];
            var yExact = (Bt601RedWeight * r) + (Bt601GreenWeight * g) + (Bt601BlueWeight * b);
            y16[i] = (ushort)Math.Clamp((int)Math.Round(yExact), 0, ushort.MaxValue);
            dR[i] = r - yExact;
            dB[i] = b - yExact;
        }

        if (IsFlat16U(y16))
        {
            outB = bChannel.ToArray();
            outG = gChannel.ToArray();
            outR = rChannel.ToArray();
            return;
        }

        var enhancedY = parameters.Method == HistogramEqualizationMethod.Clahe
            ? EqualizeClahe16U(y16, width, height, parameters.ClipLimit, parameters.TileGridSize)
            : EqualizeGlobal16U(y16);

        outB = new ushort[pixelCount];
        outG = new ushort[pixelCount];
        outR = new ushort[pixelCount];

        for (var i = 0; i < pixelCount; i++)
        {
            double yNew = enhancedY[i];
            var rNew = yNew + dR[i];
            var bNew = yNew + dB[i];
            var gNew = yNew - (InvBt601RedOverGreen * dR[i]) - (InvBt601BlueOverGreen * dB[i]);

            outB[i] = (ushort)Math.Clamp((int)Math.Round(bNew), 0, ushort.MaxValue);
            outG[i] = (ushort)Math.Clamp((int)Math.Round(gNew), 0, ushort.MaxValue);
            outR[i] = (ushort)Math.Clamp((int)Math.Round(rNew), 0, ushort.MaxValue);
        }
    }

    public static bool TryEqualizeColor32F(
        ReadOnlySpan<float> bChannel,
        ReadOnlySpan<float> gChannel,
        ReadOnlySpan<float> rChannel,
        ReadOnlySpan<float> alphaChannel,
        int width,
        int height,
        HistogramEqualizationParameters parameters,
        out float[] outB,
        out float[] outG,
        out float[] outR,
        out float[]? outAlpha,
        out string error)
    {
        outB = [];
        outG = [];
        outR = [];
        outAlpha = null;

        var pixelCount = checked(width * height);
        if (bChannel.Length != pixelCount || gChannel.Length != pixelCount || rChannel.Length != pixelCount)
        {
            throw new ArgumentException("BGR 32F channel lengths must match width * height.");
        }

        if (!alphaChannel.IsEmpty && alphaChannel.Length != pixelCount)
        {
            throw new ArgumentException("Alpha 32F channel length must match width * height.", nameof(alphaChannel));
        }

        // 前置校验所有通道（包含第 4 通道 Alpha）必须全部为有限浮点数。
        if (!TryInspectRange32F(bChannel, out var minB, out var maxB, out _, out error) ||
            !TryInspectRange32F(gChannel, out var minG, out var maxG, out _, out error) ||
            !TryInspectRange32F(rChannel, out var minR, out var maxR, out _, out error))
        {
            return false;
        }

        if (!alphaChannel.IsEmpty)
        {
            if (!TryInspectRange32F(alphaChannel, out _, out _, out _, out error))
            {
                return false;
            }

            outAlpha = alphaChannel.ToArray();
        }

        if (parameters.ApplyToEachChannel)
        {
            if (parameters.Method == HistogramEqualizationMethod.Clahe)
            {
                if (!TryEqualizeClahe32F(bChannel, width, height, parameters.ClipLimit, parameters.TileGridSize, out outB, out error) ||
                    !TryEqualizeClahe32F(gChannel, width, height, parameters.ClipLimit, parameters.TileGridSize, out outG, out error) ||
                    !TryEqualizeClahe32F(rChannel, width, height, parameters.ClipLimit, parameters.TileGridSize, out outR, out error))
                {
                    return false;
                }
            }
            else
            {
                if (!TryEqualizeGlobal32F(bChannel, out outB, out error) ||
                    !TryEqualizeGlobal32F(gChannel, out outG, out error) ||
                    !TryEqualizeGlobal32F(rChannel, out outR, out error))
                {
                    return false;
                }
            }

            return true;
        }

        // 亮度模式：双精度无损 BT.601 YCrCb 分解 (Y, dR = R - Y, dB = B - Y)，仅对亮度 Y 均衡并保持色度不变。
        var luma = new float[pixelCount];
        var dR = new double[pixelCount];
        var dB = new double[pixelCount];

        for (var i = 0; i < pixelCount; i++)
        {
            double b = bChannel[i];
            double g = gChannel[i];
            double r = rChannel[i];
            var yExact = (Bt601RedWeight * r) + (Bt601GreenWeight * g) + (Bt601BlueWeight * b);
            luma[i] = (float)yExact;
            dR[i] = r - yExact;
            dB[i] = b - yExact;
        }

        if (!TryInspectRange32F(luma, out var minYFloat, out var maxYFloat, out var isLumaFlat, out error))
        {
            return false;
        }

        if (isLumaFlat)
        {
            outB = bChannel.ToArray();
            outG = gChannel.ToArray();
            outR = rChannel.ToArray();
            return true;
        }

        double globalMin = Math.Min(minB, Math.Min(minG, minR));
        double globalMax = Math.Max(maxB, Math.Max(maxG, maxR));
        var isNormalizedUnitDomain = globalMin >= 0.0 && globalMax <= 1.0;
        var outMinY = isNormalizedUnitDomain ? 0.0 : (double)minYFloat;
        var outMaxY = isNormalizedUnitDomain ? 1.0 : (double)maxYFloat;
        var clampMin = isNormalizedUnitDomain ? 0.0 : Math.Min(globalMin, outMinY);
        var clampMax = isNormalizedUnitDomain ? 1.0 : Math.Max(globalMax, outMaxY);

        var enhancedY = new float[pixelCount];
        var ok = parameters.Method == HistogramEqualizationMethod.Clahe
            ? TryEqualizeClahe32FWithTargetDomain(
                luma,
                width,
                height,
                parameters.ClipLimit,
                parameters.TileGridSize,
                minYFloat,
                maxYFloat,
                outMinY,
                outMaxY,
                enhancedY,
                out error)
            : TryEqualizeGlobal32FWithTargetDomain(
                luma,
                enhancedY,
                minYFloat,
                maxYFloat,
                outMinY,
                outMaxY,
                out error);

        if (!ok)
        {
            return false;
        }

        outB = new float[pixelCount];
        outG = new float[pixelCount];
        outR = new float[pixelCount];

        for (var i = 0; i < pixelCount; i++)
        {
            double yNew = enhancedY[i];
            var rNew = yNew + dR[i];
            var bNew = yNew + dB[i];
            var gNew = yNew - (InvBt601RedOverGreen * dR[i]) - (InvBt601BlueOverGreen * dB[i]);

            outB[i] = (float)Math.Clamp(bNew, clampMin, clampMax);
            outG[i] = (float)Math.Clamp(gNew, clampMin, clampMax);
            outR[i] = (float)Math.Clamp(rNew, clampMin, clampMax);
        }

        return true;
    }

    private static void ResolveFloatTargetDomain(double minVal, double maxVal, out double outMin, out double outMax)
    {
        if (minVal >= 0.0 && maxVal <= 1.0)
        {
            outMin = 0.0;
            outMax = 1.0;
        }
        else
        {
            outMin = minVal;
            outMax = maxVal;
        }
    }

    private static double SampleContinuousTileLut(float[] edgeLut, int bin, double frac) =>
        edgeLut[bin] + (frac * (edgeLut[bin + 1] - edgeLut[bin]));

    private static void ValidateImageDimensions(
        int length,
        int width,
        int height,
        double clipLimit,
        int tileGridSize)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Image width and height must be positive.");
        }

        if (length != checked(width * height))
        {
            throw new ArgumentException("Buffer length must equal width * height.");
        }

        if (!double.IsFinite(clipLimit) || clipLimit < MinClipLimit || clipLimit > MaxClipLimit)
        {
            throw new ArgumentOutOfRangeException(nameof(clipLimit), $"ClipLimit must be in [{MinClipLimit}, {MaxClipLimit}].");
        }

        if (tileGridSize < MinTileGridSize || tileGridSize > MaxTileGridSize)
        {
            throw new ArgumentOutOfRangeException(nameof(tileGridSize), $"TileGridSize must be in [{MinTileGridSize}, {MaxTileGridSize}].");
        }
    }

    private static void BuildTileGrid(
        int width,
        int height,
        int tileGridSize,
        out int tilesX,
        out int tilesY,
        out int[] xStarts,
        out int[] xEnds,
        out int[] yStarts,
        out int[] yEnds,
        out double[] cx,
        out double[] cy)
    {
        tilesX = Math.Clamp(tileGridSize, 1, Math.Max(1, width / 2));
        tilesY = Math.Clamp(tileGridSize, 1, Math.Max(1, height / 2));

        xStarts = new int[tilesX];
        xEnds = new int[tilesX];
        cx = new double[tilesX];
        for (var tx = 0; tx < tilesX; tx++)
        {
            xStarts[tx] = (int)((long)tx * width / tilesX);
            xEnds[tx] = (int)((long)(tx + 1) * width / tilesX);
            cx[tx] = 0.5 * (xStarts[tx] + xEnds[tx] - 1);
        }

        yStarts = new int[tilesY];
        yEnds = new int[tilesY];
        cy = new double[tilesY];
        for (var ty = 0; ty < tilesY; ty++)
        {
            yStarts[ty] = (int)((long)ty * height / tilesY);
            yEnds[ty] = (int)((long)(ty + 1) * height / tilesY);
            cy[ty] = 0.5 * (yStarts[ty] + yEnds[ty] - 1);
        }
    }

    private static void ComputeAxisInterpolation(
        int size,
        int tileCount,
        double[] centers,
        out int[] idx0,
        out int[] idx1,
        out double[] weights)
    {
        idx0 = new int[size];
        idx1 = new int[size];
        weights = new double[size];

        var currentLeft = 0;
        for (var p = 0; p < size; p++)
        {
            if (tileCount <= 1 || p <= centers[0])
            {
                idx0[p] = 0;
                idx1[p] = 0;
                weights[p] = 0.0;
                continue;
            }

            if (p >= centers[tileCount - 1])
            {
                idx0[p] = tileCount - 1;
                idx1[p] = tileCount - 1;
                weights[p] = 0.0;
                continue;
            }

            while (currentLeft + 1 < tileCount - 1 && centers[currentLeft + 1] <= p)
            {
                currentLeft++;
            }

            idx0[p] = currentLeft;
            idx1[p] = currentLeft + 1;
            var span = centers[currentLeft + 1] - centers[currentLeft];
            weights[p] = span > 0.0 ? (p - centers[currentLeft]) / span : 0.0;
        }
    }

    private static void ClipAndRedistributeHistogram(int[] hist, int tilePixels, double clipLimit)
    {
        if (clipLimit <= 0.0)
        {
            return;
        }

        var histSize = hist.Length;
        var actualLimit = Math.Max((int)(clipLimit * tilePixels / histSize), 1);

        long clipped = 0;
        for (var i = 0; i < histSize; i++)
        {
            if (hist[i] > actualLimit)
            {
                clipped += hist[i] - actualLimit;
                hist[i] = actualLimit;
            }
        }

        if (clipped <= 0)
        {
            return;
        }

        var redistBatch = (int)(clipped / histSize);
        var residual = (int)(clipped - ((long)redistBatch * histSize));

        if (redistBatch > 0)
        {
            for (var i = 0; i < histSize; i++)
            {
                hist[i] += redistBatch;
            }
        }

        if (residual > 0)
        {
            var residualStep = Math.Max(histSize / residual, 1);
            for (var i = 0; i < histSize && residual > 0; i += residualStep, residual--)
            {
                hist[i]++;
            }
        }
    }

    public static bool TryReadStrictDoubleParam(
        Operator @operator,
        string paramName,
        double defaultValue,
        out double value)
    {
        if (!TryFindRawParameterValue(@operator, paramName, out var raw) || IsNullPayload(raw))
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case double d:
                value = d;
                return double.IsFinite(d);
            case float f:
                value = f;
                return double.IsFinite(value);
            case int i:
                value = i;
                return true;
            case long l:
                value = l;
                return true;
            case short s16:
                value = s16;
                return true;
            case ushort u16:
                value = u16;
                return true;
            case byte u8:
                value = u8;
                return true;
            case sbyte s8:
                value = s8;
                return true;
            case decimal dec:
                value = (double)dec;
                return double.IsFinite(value);
            case string str when double.TryParse(str.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed):
                value = parsed;
                return double.IsFinite(parsed);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd):
                value = jd;
                return double.IsFinite(jd);
            case JsonElement { ValueKind: JsonValueKind.String } je when
                double.TryParse(je.GetString()?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var jsd):
                value = jsd;
                return double.IsFinite(jsd);
            default:
                value = double.NaN;
                return false;
        }
    }

    public static bool TryReadStrictIntParam(
        Operator @operator,
        string paramName,
        int defaultValue,
        out int value)
    {
        if (!TryFindRawParameterValue(@operator, paramName, out var raw) || IsNullPayload(raw))
        {
            value = defaultValue;
            return true;
        }

        return TryParseStrictIntValue(raw, out value);
    }

    public static bool TryReadStrictBoolParam(
        Operator @operator,
        string paramName,
        bool defaultValue,
        out bool value)
    {
        if (!TryFindRawParameterValue(@operator, paramName, out var raw) || IsNullPayload(raw))
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case bool b:
                value = b;
                return true;
            case JsonElement { ValueKind: JsonValueKind.True }:
                value = true;
                return true;
            case JsonElement { ValueKind: JsonValueKind.False }:
                value = false;
                return true;
            case string str when bool.TryParse(str.Trim(), out var parsedBool):
                value = parsedBool;
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je when
                bool.TryParse(je.GetString()?.Trim(), out var jsonBool):
                value = jsonBool;
                return true;
            default:
                value = false;
                return false;
        }
    }

    public static bool TryReadStrictStringParam(
        Operator @operator,
        string paramName,
        string defaultValue,
        out string value)
    {
        if (!TryFindRawParameterValue(@operator, paramName, out var raw) || IsNullPayload(raw))
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case string str:
                value = str.Trim();
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je:
                value = je.GetString()?.Trim() ?? string.Empty;
                return true;
            default:
                value = raw?.ToString() ?? string.Empty;
                return false;
        }
    }

    private static bool TryParseStrictIntValue(object? raw, out int value)
    {
        switch (raw)
        {
            case int i:
                value = i;
                return true;
            case long l when l is >= int.MinValue and <= int.MaxValue:
                value = (int)l;
                return true;
            case short s16:
                value = s16;
                return true;
            case ushort u16:
                value = u16;
                return true;
            case byte u8:
                value = u8;
                return true;
            case sbyte s8:
                value = s8;
                return true;
            case double d when double.IsFinite(d) && d == Math.Truncate(d) && d is >= int.MinValue and <= int.MaxValue:
                value = (int)d;
                return true;
            case float f when float.IsFinite(f) && f == MathF.Truncate(f) && f is >= int.MinValue and <= int.MaxValue:
                value = (int)f;
                return true;
            case decimal dec when dec == decimal.Truncate(dec) && dec is >= int.MinValue and <= int.MaxValue:
                value = (int)dec;
                return true;
            case string str when int.TryParse(str.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed):
                value = parsed;
                return true;
            case JsonElement { ValueKind: JsonValueKind.Number } je:
                if (je.TryGetInt32(out var ji))
                {
                    value = ji;
                    return true;
                }

                if (je.TryGetDouble(out var jd) &&
                    double.IsFinite(jd) &&
                    jd == Math.Truncate(jd) &&
                    jd is >= int.MinValue and <= int.MaxValue)
                {
                    value = (int)jd;
                    return true;
                }

                value = default;
                return false;
            case JsonElement { ValueKind: JsonValueKind.String } je when
                int.TryParse(je.GetString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var jsi):
                value = jsi;
                return true;
            default:
                value = default;
                return false;
        }
    }

    private static bool TryFindRawParameterValue(Operator @operator, string paramName, out object? value)
    {
        var parameter = @operator.Parameters.FirstOrDefault(p =>
            string.Equals(p.Name, paramName, StringComparison.OrdinalIgnoreCase));
        if (parameter is null)
        {
            value = null;
            return false;
        }

        value = parameter.Value;
        return true;
    }

    private static bool IsNullPayload(object? raw) =>
        raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };
}

public sealed class HistogramEqualizationImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AdmittedDepths =
    [
        HistogramEqualizationCore.DepthCv8U,
        HistogramEqualizationCore.DepthCv16U,
        HistogramEqualizationCore.DepthCv32F
    ];

    private static readonly string[] RejectedDepths =
    [
        "CV_8S",
        "CV_16S",
        "CV_32S",
        "CV_64F"
    ];

    private static readonly int[] AdmittedChannels = [1, 3, 4];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        const string evidence = "E2_OPERATOR_AND_PACKAGE_TESTS";
        var variants = new List<ImageContractVariant>(28);

        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Default",
            AdmittedDepths,
            AdmittedChannels,
            "CV_8U (256-bin), CV_16U (65536-bin native full-scale), and CV_32F (continuous interpolated CDF / CLAHE) execute without 8-bit round-trip truncation; flat constant channels remain identity; 4-channel inputs preserve Alpha untouched.",
            static (_, ch) => ch == 1 ? ImageContractVerification.VerifiedSupport : ImageContractVerification.VerifiedConversion,
            "Single-channel and per-channel modes equalize directly in native bit depth; 3/4-channel luminance mode converts BGR via YUV/Lab (CV_8U) or YCrCb (CV_16U/CV_32F) and preserves 4th-channel Alpha untouched.",
            "Preserve admitted source depth (CV_8U, CV_16U, or CV_32F) and channel count (1, 3, or 4).",
            "Native 8-bit [0..255], full 16-bit [0..65535], and domain-preserving floating-point CDF domain; zero-dynamic-range constant channels preserve original constant intensity.",
            evidence));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            AdmittedDepths,
            [2],
            "Unsupported 2-channel image layout; HistogramEqualization requires 1, 3, or 4 channels.",
            "IMAGE_CHANNELS_UNSUPPORTED",
            evidence));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            RejectedDepths,
            [1, 2, 3, 4],
            "Unsupported signed integer or 64-bit floating-point image depth; admitted depths are CV_8U, CV_16U, and CV_32F.",
            "IMAGE_DEPTH_UNSUPPORTED",
            evidence));

        return imageInputPorts.Select(port => new ImageInputContract(
            port,
            AdmittedDepths,
            AdmittedChannels,
            AdmittedDepths,
            "Admits CV_8U, CV_16U, and CV_32F images with 1, 3, or 4 channels at native precision without 8-bit quantization loss.",
            "No cross-depth byte down-quantization; 3/4-channel luminance equalization uses YUV/Lab (CV_8U) or YCrCb (CV_16U/CV_32F) while keeping Alpha untouched.",
            "Preserve admitted source depth and channel count.",
            "Native 8-bit [0..255], full 16-bit [0..65535], and domain-preserving floating-point histogram equalization; flat constant images remain unchanged.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
