using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClearVision.Product.Infrastructure.AI.Unsupervised;

public sealed record UnsupervisedRoiRect(int X, int Y, int Width, int Height);

public sealed class VariationModelBuildOptions
{
    public const string EstimationMeanStd = "mean_std";
    public const string EstimationMedianMad = "median_mad";

    public string EstimationMode { get; init; } = EstimationMedianMad;
    public int EdgeToleranceDilateRadius { get; init; } = 1;
    public bool UseColor { get; init; } = false;
    public double DefaultAbsThreshold { get; init; } = 15.0;
    public double DefaultVarThreshold { get; init; } = 3.0;
    public UnsupervisedRoiRect? Roi { get; init; }
}

public sealed class VariationModelAsset
{
    public const string CurrentSchemaVersion = "cv_variation_model:v1";

    [JsonPropertyName("schema_version")]
    public string SchemaVersion { get; init; } = CurrentSchemaVersion;

    [JsonPropertyName("width")]
    public int Width { get; init; }

    [JsonPropertyName("height")]
    public int Height { get; init; }

    [JsonPropertyName("channels")]
    public int Channels { get; init; } = 1;

    [JsonPropertyName("estimation_mode")]
    public string EstimationMode { get; init; } = VariationModelBuildOptions.EstimationMedianMad;

    [JsonPropertyName("edge_tolerance_dilate_radius")]
    public int EdgeToleranceDilateRadius { get; init; } = 1;

    [JsonPropertyName("training_image_count")]
    public int TrainingImageCount { get; init; }

    [JsonPropertyName("roi")]
    public UnsupervisedRoiRect? Roi { get; init; }

    [JsonPropertyName("recommended_abs_threshold")]
    public double RecommendedAbsThreshold { get; init; } = 15.0;

    [JsonPropertyName("recommended_var_threshold")]
    public double RecommendedVarThreshold { get; init; } = 3.0;

    [JsonPropertyName("recommended_score_threshold")]
    public double RecommendedScoreThreshold { get; init; } = 0.35;

    [JsonPropertyName("mean_pixels_base64")]
    public string MeanPixelsBase64 { get; init; } = string.Empty;

    [JsonPropertyName("std_pixels_base64")]
    public string StdPixelsBase64 { get; init; } = string.Empty;

    [JsonPropertyName("created_at_utc")]
    public DateTime CreatedAtUtc { get; init; } = DateTime.UtcNow;

    [JsonIgnore]
    public float[] MeanPixels { get; internal set; } = [];

    [JsonIgnore]
    public float[] StdPixels { get; internal set; } = [];
}

public sealed record VariationPixelAnalysisResult(
    float AnomalyScore,
    double MaxDeviationRatio,
    int ExceededPixelCount,
    double ExceededAreaRatio,
    float[] NormalizedDiffMap,
    byte[] BinaryMask);

/// <summary>
/// 统计黄金模板（Variation Model）纯托管核心（零 OpenCvSharp 原生依赖）：
/// 支持 Welford 均值/标准差与稳健中位数/MAD 两种像素统计建模、边界标准差最大值膨胀、
/// 像素级自适应容差比对以及 GZip 自包含单文件（.cvvar）持久化。
/// </summary>
public static class VariationModelCore
{
    private const double MadToSigmaFactor = 1.4826;
    private const double MinToleranceFloor = 1.0;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true
    };

    public static string NormalizeEstimationMode(string? mode)
    {
        if (string.IsNullOrWhiteSpace(mode))
        {
            return VariationModelBuildOptions.EstimationMedianMad;
        }

        return mode.Trim().ToLowerInvariant() switch
        {
            "mean_std" or "meanstd" or "mean" => VariationModelBuildOptions.EstimationMeanStd,
            "median_mad" or "medianmad" or "robust" or "median" => VariationModelBuildOptions.EstimationMedianMad,
            _ => throw new ArgumentException($"Unsupported VariationModel estimation mode: '{mode}'.", nameof(mode))
        };
    }

    public static VariationModelAsset BuildFromSamples(
        int width,
        int height,
        int channels,
        IReadOnlyList<byte[]> samples,
        VariationModelBuildOptions? options = null)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Template width and height must be positive.");
        }

        if (channels is not (1 or 3))
        {
            throw new ArgumentOutOfRangeException(nameof(channels), "VariationModel supports 1-channel grayscale or 3-channel BGR only.");
        }

        ArgumentNullException.ThrowIfNull(samples);
        if (samples.Count < 2)
        {
            throw new InvalidOperationException("VariationModel training requires at least 2 valid normal (OK) images.");
        }

        var expectedLength = checked(width * height * channels);
        for (var i = 0; i < samples.Count; i++)
        {
            if (samples[i] == null || samples[i].Length != expectedLength)
            {
                throw new InvalidOperationException($"Sample #{i} byte length mismatch. Expected {expectedLength} bytes.");
            }
        }

        var resolvedOptions = options ?? new VariationModelBuildOptions();
        var estimationMode = NormalizeEstimationMode(resolvedOptions.EstimationMode);
        var dilateRadius = Math.Clamp(resolvedOptions.EdgeToleranceDilateRadius, 0, 8);
        var absThreshold = Math.Clamp(resolvedOptions.DefaultAbsThreshold, 1.0, 255.0);
        var varThreshold = Math.Clamp(resolvedOptions.DefaultVarThreshold, 0.5, 20.0);

        var mean = new float[expectedLength];
        var std = new float[expectedLength];

        if (estimationMode == VariationModelBuildOptions.EstimationMeanStd)
        {
            ComputeMeanStd(samples, mean, std);
        }
        else
        {
            ComputeMedianMad(samples, mean, std);
        }

        if (dilateRadius > 0)
        {
            std = DilateMax(std, width, height, channels, dilateRadius);
        }

        // 用训练集自身留一近似评估正常分数分布以自动建议默认评分阈值
        var okScores = new double[samples.Count];
        for (var i = 0; i < samples.Count; i++)
        {
            var eval = AnalyzeRawPixels(samples[i], mean, std, width, height, channels, absThreshold, varThreshold);
            okScores[i] = eval.AnomalyScore;
        }

        var thresholdRec = UnsupervisedThresholdAdvisor.Recommend(okScores, null, fallbackThreshold: 0.35);

        return new VariationModelAsset
        {
            SchemaVersion = VariationModelAsset.CurrentSchemaVersion,
            Width = width,
            Height = height,
            Channels = channels,
            EstimationMode = estimationMode,
            EdgeToleranceDilateRadius = dilateRadius,
            TrainingImageCount = samples.Count,
            Roi = resolvedOptions.Roi,
            RecommendedAbsThreshold = absThreshold,
            RecommendedVarThreshold = varThreshold,
            RecommendedScoreThreshold = thresholdRec.RecommendedThreshold,
            MeanPixelsBase64 = EncodeFloatArray(mean),
            StdPixelsBase64 = EncodeFloatArray(std),
            MeanPixels = mean,
            StdPixels = std,
            CreatedAtUtc = DateTime.UtcNow
        };
    }

    public static VariationPixelAnalysisResult AnalyzeRawPixels(
        byte[] pixels,
        VariationModelAsset asset,
        double absThreshold,
        double varThreshold)
    {
        ArgumentNullException.ThrowIfNull(asset);
        EnsureDecodedArrays(asset);
        return AnalyzeRawPixels(
            pixels,
            asset.MeanPixels,
            asset.StdPixels,
            asset.Width,
            asset.Height,
            asset.Channels,
            absThreshold,
            varThreshold);
    }

    public static VariationPixelAnalysisResult AnalyzeRawPixels(
        byte[] pixels,
        float[] meanPixels,
        float[] stdPixels,
        int width,
        int height,
        int channels,
        double absThreshold,
        double varThreshold)
    {
        var pixelCount = checked(width * height);
        var expectedLength = checked(pixelCount * channels);
        if (pixels == null || pixels.Length != expectedLength)
        {
            throw new InvalidOperationException($"Input image byte length mismatch. Expected {expectedLength} bytes.");
        }

        var safeAbs = double.IsFinite(absThreshold) ? Math.Clamp(absThreshold, 0.0, 255.0) : 15.0;
        var safeVar = double.IsFinite(varThreshold) ? Math.Clamp(varThreshold, 0.0, 20.0) : 3.0;

        var diffMap = new float[pixelCount];
        var binaryMask = new byte[pixelCount];
        var exceededCount = 0;
        var maxDeviationRatio = 0.0;
        var topExcessSum = 0.0;
        var topExcessCount = 0;

        for (var p = 0; p < pixelCount; p++)
        {
            var maxPixelExcessRatio = 0.0;
            var offset = p * channels;
            for (var c = 0; c < channels; c++)
            {
                var idx = offset + c;
                var diff = Math.Abs(pixels[idx] - meanPixels[idx]);
                var stdVal = stdPixels[idx];
                var safeStd = float.IsFinite(stdVal) && stdVal > 0f ? stdVal : 0.0;
                var tol = Math.Max(MinToleranceFloor, Math.Max(safeAbs, safeVar * safeStd));
                var excess = diff - tol;
                if (excess > 0.0)
                {
                    var ratio = excess / tol;
                    if (ratio > maxPixelExcessRatio)
                    {
                        maxPixelExcessRatio = ratio;
                    }
                }
            }

            if (maxPixelExcessRatio > 0.0)
            {
                exceededCount++;
                binaryMask[p] = 255;
                if (maxPixelExcessRatio > maxDeviationRatio)
                {
                    maxDeviationRatio = maxPixelExcessRatio;
                }

                // 将超限比例平滑压缩至 [0, 1]（ratio=1.0 时约 0.5，ratio>=4.0 趋近 1.0）
                var normalized = (float)(maxPixelExcessRatio / (1.0 + maxPixelExcessRatio));
                diffMap[p] = normalized;
                topExcessSum += normalized;
                topExcessCount++;
            }
        }

        var exceededAreaRatio = pixelCount > 0 ? exceededCount / (double)pixelCount : 0.0;
        var peakScore = maxDeviationRatio > 0.0 ? maxDeviationRatio / (1.0 + maxDeviationRatio) : 0.0;
        var meanExcessScore = topExcessCount > 0 ? topExcessSum / topExcessCount : 0.0;
        // 综合异常分：以峰值超限为主（确保小划痕不因面积小而被稀释），叠加均值超限形成区分度
        var anomalyScore = exceededCount == 0
            ? 0f
            : (float)Math.Clamp(peakScore * 0.75 + meanExcessScore * 0.25, 0.0, 1.0);

        return new VariationPixelAnalysisResult(
            anomalyScore,
            maxDeviationRatio,
            exceededCount,
            exceededAreaRatio,
            diffMap,
            binaryMask);
    }

    public static void Save(string path, VariationModelAsset asset)
    {
        ArgumentNullException.ThrowIfNull(asset);
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Variation model save path must not be empty.", nameof(path));
        }

        EnsureEncodedStrings(asset);

        var resolved = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(resolved);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(asset, JsonOptions);
        var tempPath = $"{resolved}.{Guid.NewGuid():N}.tmp";
        var backupPath = $"{resolved}.bak";

        try
        {
            using (var fileStream = File.Create(tempPath))
            using (var gzip = new GZipStream(fileStream, CompressionLevel.Fastest))
            {
                gzip.Write(jsonBytes, 0, jsonBytes.Length);
            }

            if (File.Exists(resolved))
            {
                File.Replace(tempPath, resolved, backupPath, ignoreMetadataErrors: true);
                if (File.Exists(backupPath))
                {
                    try { File.Delete(backupPath); } catch { /* ignore cleanup failure */ }
                }
            }
            else
            {
                File.Move(tempPath, resolved);
            }
        }
        catch
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* ignore cleanup failure */ }
            }

            throw;
        }
    }

    public static VariationModelAsset Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Variation model path must not be empty.", nameof(path));
        }

        var resolved = Path.GetFullPath(path);
        if (!File.Exists(resolved))
        {
            throw new FileNotFoundException($"Variation model file not found: {resolved}", resolved);
        }

        var rawBytes = File.ReadAllBytes(resolved);
        byte[] jsonBytes;
        if (rawBytes.Length >= 2 && rawBytes[0] == 0x1F && rawBytes[1] == 0x8B)
        {
            using var input = new MemoryStream(rawBytes);
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            gzip.CopyTo(output);
            jsonBytes = output.ToArray();
        }
        else
        {
            jsonBytes = rawBytes;
        }

        var asset = JsonSerializer.Deserialize<VariationModelAsset>(jsonBytes, JsonOptions)
            ?? throw new InvalidDataException("Variation model file is empty or invalid.");

        ValidateAsset(asset);
        EnsureDecodedArrays(asset);
        return asset;
    }

    public static string ComputeFileSha256(string path)
    {
        using var stream = File.OpenRead(Path.GetFullPath(path));
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    internal static void ValidateAsset(VariationModelAsset asset)
    {
        if (asset.Width <= 0 || asset.Height <= 0)
        {
            throw new InvalidDataException("Variation model dimensions must be positive.");
        }

        if (asset.Channels is not (1 or 3))
        {
            throw new InvalidDataException($"Unsupported variation model channels: {asset.Channels}.");
        }

        if (asset.TrainingImageCount <= 0)
        {
            throw new InvalidDataException("Variation model training image count must be positive.");
        }

        if (string.IsNullOrWhiteSpace(asset.MeanPixelsBase64) || string.IsNullOrWhiteSpace(asset.StdPixelsBase64))
        {
            throw new InvalidDataException("Variation model payload arrays are missing.");
        }
    }

    private static void ComputeMeanStd(IReadOnlyList<byte[]> samples, float[] meanOut, float[] stdOut)
    {
        var count = samples.Count;
        var length = meanOut.Length;
        for (var idx = 0; idx < length; idx++)
        {
            double mean = 0.0;
            double m2 = 0.0;
            for (var s = 0; s < count; s++)
            {
                var x = (double)samples[s][idx];
                var delta = x - mean;
                mean += delta / (s + 1);
                var delta2 = x - mean;
                m2 += delta * delta2;
            }

            meanOut[idx] = (float)mean;
            var variance = count > 1 ? m2 / (count - 1) : 0.0;
            stdOut[idx] = (float)Math.Sqrt(Math.Max(0.0, variance));
        }
    }

    private static void ComputeMedianMad(IReadOnlyList<byte[]> samples, float[] meanOut, float[] stdOut)
    {
        var count = samples.Count;
        var length = meanOut.Length;
        var buffer = new byte[count];
        var deviations = new float[count];
        var mid = count / 2;
        var isEven = (count & 1) == 0;

        for (var idx = 0; idx < length; idx++)
        {
            for (var s = 0; s < count; s++)
            {
                buffer[s] = samples[s][idx];
            }

            Array.Sort(buffer);
            var median = isEven ? (buffer[mid - 1] + buffer[mid]) * 0.5f : buffer[mid];
            meanOut[idx] = median;

            for (var s = 0; s < count; s++)
            {
                deviations[s] = Math.Abs(buffer[s] - median);
            }

            Array.Sort(deviations);
            var mad = isEven ? (deviations[mid - 1] + deviations[mid]) * 0.5f : deviations[mid];
            stdOut[idx] = (float)(mad * MadToSigmaFactor);
        }
    }

    internal static float[] DilateMax(float[] source, int width, int height, int channels, int radius)
    {
        if (radius <= 0)
        {
            return source;
        }

        // 可分离 1D 最大值滤波（先水平后垂直），复杂度 O(W*H*C*R) 远快于 2D 朴素窗口
        var temp = new float[source.Length];
        var dst = new float[source.Length];

        for (var y = 0; y < height; y++)
        {
            var rowBase = y * width;
            for (var x = 0; x < width; x++)
            {
                var xMin = Math.Max(0, x - radius);
                var xMax = Math.Min(width - 1, x + radius);
                var outOffset = (rowBase + x) * channels;
                for (var c = 0; c < channels; c++)
                {
                    var maxVal = float.NegativeInfinity;
                    for (var kx = xMin; kx <= xMax; kx++)
                    {
                        var val = source[(rowBase + kx) * channels + c];
                        if (val > maxVal) maxVal = val;
                    }
                    temp[outOffset + c] = maxVal;
                }
            }
        }

        for (var y = 0; y < height; y++)
        {
            var yMin = Math.Max(0, y - radius);
            var yMax = Math.Min(height - 1, y + radius);
            for (var x = 0; x < width; x++)
            {
                var outOffset = (y * width + x) * channels;
                for (var c = 0; c < channels; c++)
                {
                    var maxVal = float.NegativeInfinity;
                    for (var ky = yMin; ky <= yMax; ky++)
                    {
                        var val = temp[(ky * width + x) * channels + c];
                        if (val > maxVal) maxVal = val;
                    }
                    dst[outOffset + c] = maxVal;
                }
            }
        }

        return dst;
    }

    private static void EnsureEncodedStrings(VariationModelAsset asset)
    {
        if (string.IsNullOrWhiteSpace(asset.MeanPixelsBase64) && asset.MeanPixels.Length > 0)
        {
            throw new InvalidOperationException("VariationModelAsset must be constructed with encoded base64 payloads.");
        }
    }

    private static void EnsureDecodedArrays(VariationModelAsset asset)
    {
        var expectedLength = checked(asset.Width * asset.Height * asset.Channels);
        if (asset.MeanPixels.Length == expectedLength && asset.StdPixels.Length == expectedLength)
        {
            ValidateFloatBuffer(asset.MeanPixels, requireNonNegative: false, "MeanPixels");
            ValidateFloatBuffer(asset.StdPixels, requireNonNegative: true, "StdPixels");
            return;
        }

        asset.MeanPixels = DecodeFloatArray(asset.MeanPixelsBase64, expectedLength, requireNonNegative: false, "MeanPixels");
        asset.StdPixels = DecodeFloatArray(asset.StdPixelsBase64, expectedLength, requireNonNegative: true, "StdPixels");
    }

    private static string EncodeFloatArray(float[] data)
    {
        var bytes = new byte[data.Length * sizeof(float)];
        Buffer.BlockCopy(data, 0, bytes, 0, bytes.Length);
        return Convert.ToBase64String(bytes);
    }

    private static float[] DecodeFloatArray(string base64, int expectedCount, bool requireNonNegative, string fieldName)
    {
        var bytes = Convert.FromBase64String(base64);
        if (bytes.Length != expectedCount * sizeof(float))
        {
            throw new InvalidDataException($"Corrupt variation model float buffer. Expected {expectedCount * sizeof(float)} bytes, got {bytes.Length}.");
        }

        var result = new float[expectedCount];
        Buffer.BlockCopy(bytes, 0, result, 0, bytes.Length);
        ValidateFloatBuffer(result, requireNonNegative, fieldName);
        return result;
    }

    private static void ValidateFloatBuffer(float[] buffer, bool requireNonNegative, string fieldName)
    {
        for (var i = 0; i < buffer.Length; i++)
        {
            var value = buffer[i];
            if (!float.IsFinite(value))
            {
                throw new InvalidDataException($"Corrupt variation model '{fieldName}' contains non-finite value at index {i}.");
            }

            if (requireNonNegative && value < 0f)
            {
                throw new InvalidDataException($"Corrupt variation model '{fieldName}' contains negative value ({value}) at index {i}.");
            }
        }
    }
}
