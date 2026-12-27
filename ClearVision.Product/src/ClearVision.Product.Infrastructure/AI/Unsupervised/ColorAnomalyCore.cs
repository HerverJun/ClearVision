using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClearVision.Product.Infrastructure.AI.Unsupervised;

public sealed class ColorAnomalyBuildOptions
{
    public int PatchSize { get; init; } = 16;
    public int PatchStride { get; init; } = 8;
    public double RegularizationEpsilon { get; init; } = 1e-3;
    public UnsupervisedRoiRect? Roi { get; init; }
}

public sealed class ColorAnomalyModelAsset
{
    public const string CurrentSchemaVersion = "cv_color_anomaly:v1";
    public const int FeatureDimension = 6; // [meanL, meanA, meanB, stdL, stdA, stdB]

    [JsonPropertyName("schema_version")]
    public string SchemaVersion { get; init; } = CurrentSchemaVersion;

    [JsonPropertyName("color_space")]
    public string ColorSpace { get; init; } = "CIE_Lab";

    [JsonPropertyName("patch_size")]
    public int PatchSize { get; init; } = 16;

    [JsonPropertyName("patch_stride")]
    public int PatchStride { get; init; } = 8;

    [JsonPropertyName("feature_dim")]
    public int FeatureDim { get; init; } = FeatureDimension;

    [JsonPropertyName("training_image_count")]
    public int TrainingImageCount { get; init; }

    [JsonPropertyName("training_patch_count")]
    public int TrainingPatchCount { get; init; }

    [JsonPropertyName("roi")]
    public UnsupervisedRoiRect? Roi { get; init; }

    [JsonPropertyName("mean_vector")]
    public double[] MeanVector { get; init; } = [];

    [JsonPropertyName("inv_covariance")]
    public double[] InvCovariance { get; init; } = [];

    [JsonPropertyName("mean_distance")]
    public double MeanDistance { get; init; }

    [JsonPropertyName("std_distance")]
    public double StdDistance { get; init; }

    [JsonPropertyName("p99_distance")]
    public double P99Distance { get; init; }

    [JsonPropertyName("recommended_score_threshold")]
    public double RecommendedScoreThreshold { get; init; } = 0.35;

    [JsonPropertyName("recommended_area_ratio_threshold")]
    public double RecommendedAreaRatioThreshold { get; init; } = 0.005;

    [JsonPropertyName("created_at_utc")]
    public DateTime CreatedAtUtc { get; init; } = DateTime.UtcNow;
}

public sealed record ColorAnomalyPatchScore(int X, int Y, int Width, int Height, float Score);

public sealed record ColorAnomalyAnalysisResult(
    float AnomalyScore,
    double AbnormalAreaRatio,
    int PatchCount,
    float[] NormalizedScoreMap,
    byte[] BinaryMask,
    IReadOnlyList<ColorAnomalyPatchScore> PatchScores);

/// <summary>
/// 颜色与均匀材质无监督正常分布模型纯托管核心（零 OpenCvSharp 原生依赖）：
/// 在 CIE Lab 空间按滑窗提取 6 维色彩+纹理特征 [meanL, meanA, meanB, stdL, stdA, stdB]，
/// 使用正则化多元高斯分布（均值 + 协方差逆矩阵）与马氏距离评估局部色差和材质异常。
/// </summary>
public static class ColorAnomalyCore
{
    private const int Dim = ColorAnomalyModelAsset.FeatureDimension;
    private const double MinScaleSpan = 0.5;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static ColorAnomalyModelAsset BuildFromLabSamples(
        IReadOnlyList<(int Width, int Height, byte[] LabBytes)> samples,
        ColorAnomalyBuildOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (samples.Count == 0)
        {
            throw new InvalidOperationException("ColorAnomaly training requires at least 1 valid normal (OK) image.");
        }

        var opts = options ?? new ColorAnomalyBuildOptions();
        var patchSize = Math.Clamp(opts.PatchSize, 4, 128);
        var patchStride = Math.Clamp(opts.PatchStride, 2, 128);
        var regEps = Math.Clamp(opts.RegularizationEpsilon, 1e-6, 1.0);

        var perImageFeatures = new List<List<double[]>>(samples.Count);
        var allFeatures = new List<double[]>();

        for (var i = 0; i < samples.Count; i++)
        {
            var (w, h, bytes) = samples[i];
            var imageFeatures = ExtractLabPatchFeatures(bytes, w, h, patchSize, patchStride);
            if (imageFeatures.Count == 0)
            {
                throw new InvalidOperationException($"Sample #{i} ({w}x{h}) produced zero valid patches.");
            }

            perImageFeatures.Add(imageFeatures.Select(p => p.Feature).ToList());
            allFeatures.AddRange(imageFeatures.Select(p => p.Feature));
        }

        if (allFeatures.Count < 2)
        {
            throw new InvalidOperationException("ColorAnomaly training requires at least 2 patches across normal samples.");
        }

        var mean = ComputeMean(allFeatures);
        var cov = ComputeCovariance(allFeatures, mean, regEps);
        var invCov = InvertSymmetricMatrix(cov, Dim);

        var allDistances = new double[allFeatures.Count];
        for (var i = 0; i < allFeatures.Count; i++)
        {
            allDistances[i] = ComputeMahalanobisDistance(allFeatures[i], mean, invCov);
        }

        Array.Sort(allDistances);
        var meanDist = allDistances.Average();
        var stdDist = ComputeStd(allDistances, meanDist);
        var p99Dist = Percentile(allDistances, 0.99);

        // 在训练样本上估算每张 OK 图的最高归一化分数以给出建议阈值
        var okScores = new double[perImageFeatures.Count];
        for (var i = 0; i < perImageFeatures.Count; i++)
        {
            var maxNorm = 0.0;
            foreach (var feat in perImageFeatures[i])
            {
                var d = ComputeMahalanobisDistance(feat, mean, invCov);
                var norm = NormalizeDistance(d, meanDist, stdDist, p99Dist);
                if (norm > maxNorm) maxNorm = norm;
            }

            okScores[i] = maxNorm;
        }

        var thresholdRec = UnsupervisedThresholdAdvisor.Recommend(okScores, null, fallbackThreshold: 0.35);

        return new ColorAnomalyModelAsset
        {
            SchemaVersion = ColorAnomalyModelAsset.CurrentSchemaVersion,
            ColorSpace = "CIE_Lab",
            PatchSize = patchSize,
            PatchStride = patchStride,
            FeatureDim = Dim,
            TrainingImageCount = samples.Count,
            TrainingPatchCount = allFeatures.Count,
            Roi = opts.Roi,
            MeanVector = mean,
            InvCovariance = invCov,
            MeanDistance = meanDist,
            StdDistance = stdDist,
            P99Distance = p99Dist,
            RecommendedScoreThreshold = thresholdRec.RecommendedThreshold,
            RecommendedAreaRatioThreshold = 0.005,
            CreatedAtUtc = DateTime.UtcNow
        };
    }

    public static ColorAnomalyAnalysisResult AnalyzeLabPixels(
        byte[] labBytes,
        int width,
        int height,
        ColorAnomalyModelAsset asset,
        double scoreThreshold)
    {
        ArgumentNullException.ThrowIfNull(asset);
        ValidateAsset(asset);

        var patches = ExtractLabPatchFeatures(labBytes, width, height, asset.PatchSize, asset.PatchStride);
        if (patches.Count == 0)
        {
            throw new InvalidOperationException("Input image produced zero valid patches for color anomaly analysis.");
        }

        var clampedThreshold = (float)Math.Clamp(double.IsFinite(scoreThreshold) ? scoreThreshold : 0.35, 0.01, 1.0);
        var pixelCount = checked(width * height);
        var scoreMap = new float[pixelCount];
        var patchScores = new List<ColorAnomalyPatchScore>(patches.Count);
        var maxScore = 0f;

        foreach (var patch in patches)
        {
            var dist = ComputeMahalanobisDistance(patch.Feature, asset.MeanVector, asset.InvCovariance);
            var score = (float)NormalizeDistance(dist, asset.MeanDistance, asset.StdDistance, asset.P99Distance);
            if (score > maxScore) maxScore = score;
            patchScores.Add(new ColorAnomalyPatchScore(patch.X, patch.Y, patch.Width, patch.Height, score));

            var yEnd = Math.Min(height, patch.Y + patch.Height);
            var xEnd = Math.Min(width, patch.X + patch.Width);
            for (var y = patch.Y; y < yEnd; y++)
            {
                var rowOffset = y * width;
                for (var x = patch.X; x < xEnd; x++)
                {
                    if (score > scoreMap[rowOffset + x])
                    {
                        scoreMap[rowOffset + x] = score;
                    }
                }
            }
        }

        var mask = new byte[pixelCount];
        var abnormalPixels = 0;
        for (var i = 0; i < pixelCount; i++)
        {
            if (scoreMap[i] >= clampedThreshold)
            {
                mask[i] = 255;
                abnormalPixels++;
            }
        }

        var abnormalAreaRatio = pixelCount > 0 ? abnormalPixels / (double)pixelCount : 0.0;
        return new ColorAnomalyAnalysisResult(
            maxScore,
            abnormalAreaRatio,
            patches.Count,
            scoreMap,
            mask,
            patchScores);
    }

    public static void Save(string path, ColorAnomalyModelAsset asset)
    {
        ArgumentNullException.ThrowIfNull(asset);
        ValidateAsset(asset);
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Color anomaly model save path must not be empty.", nameof(path));
        }

        var resolved = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(resolved);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(asset, JsonOptions);
        var tempPath = $"{resolved}.{Guid.NewGuid():N}.tmp";
        var backupPath = $"{resolved}.bak";
        try
        {
            File.WriteAllText(tempPath, json);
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

    public static ColorAnomalyModelAsset Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Color anomaly model path must not be empty.", nameof(path));
        }

        var resolved = Path.GetFullPath(path);
        if (!File.Exists(resolved))
        {
            throw new FileNotFoundException($"Color anomaly model file not found: {resolved}", resolved);
        }

        var json = File.ReadAllText(resolved);
        var asset = JsonSerializer.Deserialize<ColorAnomalyModelAsset>(json, JsonOptions)
            ?? throw new InvalidDataException("Color anomaly model file is invalid.");
        ValidateAsset(asset);
        return asset;
    }

    public static string ComputeFileSha256(string path)
    {
        using var stream = File.OpenRead(Path.GetFullPath(path));
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    internal static void ValidateAsset(ColorAnomalyModelAsset asset)
    {
        if (asset.FeatureDim != Dim || asset.MeanVector.Length != Dim || asset.InvCovariance.Length != Dim * Dim)
        {
            throw new InvalidDataException($"Color anomaly model expects {Dim}-D mean and {Dim}x{Dim} inverse covariance.");
        }

        if (asset.PatchSize < 4 || asset.PatchStride < 1)
        {
            throw new InvalidDataException("Color anomaly model patch geometry is invalid.");
        }

        for (var i = 0; i < asset.MeanVector.Length; i++)
        {
            if (!double.IsFinite(asset.MeanVector[i]))
            {
                throw new InvalidDataException($"Color anomaly model MeanVector contains non-finite value at index {i}.");
            }
        }

        for (var i = 0; i < asset.InvCovariance.Length; i++)
        {
            if (!double.IsFinite(asset.InvCovariance[i]))
            {
                throw new InvalidDataException($"Color anomaly model InvCovariance contains non-finite value at index {i}.");
            }
        }

        for (var r = 0; r < Dim; r++)
        {
            if (asset.InvCovariance[(r * Dim) + r] <= 0.0)
            {
                throw new InvalidDataException($"Color anomaly model InvCovariance diagonal [{r},{r}] must be strictly positive.");
            }
        }

        if (!double.IsFinite(asset.MeanDistance) || asset.MeanDistance < 0.0 ||
            !double.IsFinite(asset.StdDistance) || asset.StdDistance < 0.0 ||
            !double.IsFinite(asset.P99Distance) || asset.P99Distance < 0.0)
        {
            throw new InvalidDataException("Color anomaly model distance statistics must be finite and non-negative.");
        }
    }

    internal static double NormalizeDistance(double distance, double meanDistance, double stdDistance, double p99Distance)
    {
        if (!double.IsFinite(distance) || distance <= 0.0)
        {
            return 0.0;
        }

        // 将正常样本上界（p99）映射到约 0.15~0.25 区间，超出正常包络后单调平滑拉升至 1.0
        var baseline = Math.Max(0.0, meanDistance);
        var scale = Math.Max(MinScaleSpan, Math.Max(stdDistance * 3.0, (p99Distance - baseline) * 1.5));
        var excess = Math.Max(0.0, distance - baseline);
        var ratio = excess / scale;
        return Math.Clamp(ratio / (1.0 + ratio), 0.0, 1.0);
    }

    internal static double ComputeMahalanobisDistance(double[] x, double[] mean, double[] invCov)
    {
        var diff = new double[Dim];
        for (var i = 0; i < Dim; i++)
        {
            diff[i] = x[i] - mean[i];
        }

        var quad = 0.0;
        for (var r = 0; r < Dim; r++)
        {
            var rowOffset = r * Dim;
            var acc = 0.0;
            for (var c = 0; c < Dim; c++)
            {
                acc += invCov[rowOffset + c] * diff[c];
            }

            quad += diff[r] * acc;
        }

        return quad > 0.0 ? Math.Sqrt(quad) : 0.0;
    }

    private static List<(int X, int Y, int Width, int Height, double[] Feature)> ExtractLabPatchFeatures(
        byte[] labBytes,
        int width,
        int height,
        int patchSize,
        int patchStride)
    {
        var expected = checked(width * height * 3);
        if (labBytes == null || labBytes.Length != expected)
        {
            throw new InvalidOperationException($"Lab image byte length mismatch. Expected {expected} bytes.");
        }

        var effPatchW = Math.Min(patchSize, width);
        var effPatchH = Math.Min(patchSize, height);
        var xs = BuildGridStarts(width, effPatchW, patchStride);
        var ys = BuildGridStarts(height, effPatchH, patchStride);
        var result = new List<(int, int, int, int, double[])>(xs.Count * ys.Count);

        foreach (var y0 in ys)
        {
            foreach (var x0 in xs)
            {
                var count = effPatchW * effPatchH;
                double sumL = 0, sumA = 0, sumB = 0;
                double sqL = 0, sqA = 0, sqB = 0;

                for (var y = y0; y < y0 + effPatchH; y++)
                {
                    var rowBase = y * width;
                    for (var x = x0; x < x0 + effPatchW; x++)
                    {
                        var offset = (rowBase + x) * 3;
                        var l = labBytes[offset] / 255.0;
                        var a = labBytes[offset + 1] / 255.0;
                        var b = labBytes[offset + 2] / 255.0;
                        sumL += l;
                        sumA += a;
                        sumB += b;
                        sqL += l * l;
                        sqA += a * a;
                        sqB += b * b;
                    }
                }

                var invN = 1.0 / count;
                var meanL = sumL * invN;
                var meanA = sumA * invN;
                var meanB = sumB * invN;
                var stdL = Math.Sqrt(Math.Max(0.0, sqL * invN - meanL * meanL));
                var stdA = Math.Sqrt(Math.Max(0.0, sqA * invN - meanA * meanA));
                var stdB = Math.Sqrt(Math.Max(0.0, sqB * invN - meanB * meanB));

                result.Add((x0, y0, effPatchW, effPatchH, [meanL, meanA, meanB, stdL, stdA, stdB]));
            }
        }

        return result;
    }

    private static List<int> BuildGridStarts(int length, int patchLength, int stride)
    {
        var starts = new List<int>();
        if (length <= patchLength)
        {
            starts.Add(0);
            return starts;
        }

        var step = Math.Max(1, stride);
        for (var pos = 0; pos + patchLength <= length; pos += step)
        {
            starts.Add(pos);
        }

        var last = length - patchLength;
        if (starts.Count == 0 || starts[^1] != last)
        {
            starts.Add(last);
        }

        return starts;
    }

    private static double[] ComputeMean(IReadOnlyList<double[]> features)
    {
        var mean = new double[Dim];
        for (var i = 0; i < features.Count; i++)
        {
            var f = features[i];
            for (var d = 0; d < Dim; d++)
            {
                mean[d] += f[d];
            }
        }

        var invN = 1.0 / features.Count;
        for (var d = 0; d < Dim; d++)
        {
            mean[d] *= invN;
        }

        return mean;
    }

    private static double[] ComputeCovariance(IReadOnlyList<double[]> features, double[] mean, double regEps)
    {
        var cov = new double[Dim * Dim];
        var denom = Math.Max(1, features.Count - 1);

        for (var i = 0; i < features.Count; i++)
        {
            var f = features[i];
            for (var r = 0; r < Dim; r++)
            {
                var dr = f[r] - mean[r];
                var rowOffset = r * Dim;
                for (var c = r; c < Dim; c++)
                {
                    cov[rowOffset + c] += dr * (f[c] - mean[c]);
                }
            }
        }

        for (var r = 0; r < Dim; r++)
        {
            for (var c = r; c < Dim; c++)
            {
                var val = cov[r * Dim + c] / denom;
                if (r == c)
                {
                    val += regEps;
                }

                cov[r * Dim + c] = val;
                cov[c * Dim + r] = val;
            }
        }

        return cov;
    }

    internal static double[] InvertSymmetricMatrix(double[] matrix, int n)
    {
        // Gauss-Jordan 主元消去法（6x6 矩阵固定尺寸，数值稳定且零外部线性代数依赖）
        var aug = new double[n, 2 * n];
        for (var r = 0; r < n; r++)
        {
            for (var c = 0; c < n; c++)
            {
                aug[r, c] = matrix[r * n + c];
            }
            aug[r, n + r] = 1.0;
        }

        for (var col = 0; col < n; col++)
        {
            var pivotRow = col;
            var maxAbs = Math.Abs(aug[col, col]);
            for (var r = col + 1; r < n; r++)
            {
                var candidate = Math.Abs(aug[r, col]);
                if (candidate > maxAbs)
                {
                    maxAbs = candidate;
                    pivotRow = r;
                }
            }

            if (maxAbs < 1e-12)
            {
                throw new InvalidOperationException("Color anomaly covariance matrix is singular even after regularization.");
            }

            if (pivotRow != col)
            {
                for (var j = 0; j < 2 * n; j++)
                {
                    (aug[col, j], aug[pivotRow, j]) = (aug[pivotRow, j], aug[col, j]);
                }
            }

            var pivot = aug[col, col];
            for (var j = 0; j < 2 * n; j++)
            {
                aug[col, j] /= pivot;
            }

            for (var r = 0; r < n; r++)
            {
                if (r == col) continue;
                var factor = aug[r, col];
                if (Math.Abs(factor) < 1e-15) continue;
                for (var j = 0; j < 2 * n; j++)
                {
                    aug[r, j] -= factor * aug[col, j];
                }
            }
        }

        var inv = new double[n * n];
        for (var r = 0; r < n; r++)
        {
            for (var c = 0; c < n; c++)
            {
                inv[r * n + c] = aug[r, n + c];
            }
        }

        return inv;
    }

    private static double ComputeStd(double[] values, double mean)
    {
        if (values.Length <= 1) return 0.0;
        var sumSq = 0.0;
        for (var i = 0; i < values.Length; i++)
        {
            var d = values[i] - mean;
            sumSq += d * d;
        }

        return Math.Sqrt(sumSq / values.Length);
    }

    private static double Percentile(double[] sorted, double p)
    {
        if (sorted.Length == 0) return 0.0;
        if (sorted.Length == 1) return sorted[0];
        var idx = Math.Clamp(p, 0.0, 1.0) * (sorted.Length - 1);
        var lo = (int)Math.Floor(idx);
        var hi = (int)Math.Ceiling(idx);
        return lo == hi ? sorted[lo] : sorted[lo] + (sorted[hi] - sorted[lo]) * (idx - lo);
    }
}
