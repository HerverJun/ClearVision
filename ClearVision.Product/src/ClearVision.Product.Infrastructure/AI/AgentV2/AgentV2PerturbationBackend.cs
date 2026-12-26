using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.AI.AgentV2;

/// <summary>
/// 物理图像退化原语执行后端接口（便于 Linux 无 OpenCV 原生库环境下的纯托管单元测试与未来扩展）。
/// </summary>
public interface IAgentV2ImagePerturbationBackend
{
    bool IsSupportedPrimitive(string type);

    byte[] ApplyPrimitive(byte[] imageBytes, AgentV2PerturbationStep step);
}

/// <summary>
/// 基于 OpenCvSharp 的确定性工业物理退化后端（13 种可串联原语，无额外第三方依赖，全托管/Mat 严格释放）。
/// </summary>
public sealed class OpenCvImagePerturbationBackend : IAgentV2ImagePerturbationBackend
{
    public static OpenCvImagePerturbationBackend Instance { get; } = new();

    private static readonly HashSet<string> SupportedPrimitives = new(StringComparer.OrdinalIgnoreCase)
    {
        "brightness_contrast",
        "gamma",
        "lighting_gradient",
        "glare",
        "translate_rotate_scale",
        "perspective",
        "gaussian_blur",
        "motion_blur",
        "gaussian_noise",
        "salt_pepper",
        "occlusion",
        "color_shift",
        "jpeg_compress"
    };

    public static IReadOnlyCollection<string> SupportedPrimitiveNames => SupportedPrimitives;

    public bool IsSupportedPrimitive(string type) =>
        !string.IsNullOrWhiteSpace(type) && SupportedPrimitives.Contains(type.Trim());

    public byte[] ApplyPrimitive(byte[] imageBytes, AgentV2PerturbationStep step)
    {
        ArgumentNullException.ThrowIfNull(imageBytes);
        ArgumentNullException.ThrowIfNull(step);

        using var src = Cv2.ImDecode(imageBytes, ImreadModes.Color);
        if (src.Empty())
        {
            throw new InvalidOperationException("无法解码输入图像进行物理扰动。");
        }

        using var result = step.Type.Trim().ToLowerInvariant() switch
        {
            "brightness_contrast" => ApplyBrightnessContrast(src, step.Params),
            "gamma" => ApplyGamma(src, step.Params),
            "lighting_gradient" => ApplyLightingGradient(src, step.Params),
            "glare" => ApplyGlare(src, step.Params),
            "translate_rotate_scale" => ApplyTranslateRotateScale(src, step.Params),
            "perspective" => ApplyPerspective(src, step.Params),
            "gaussian_blur" => ApplyGaussianBlur(src, step.Params),
            "motion_blur" => ApplyMotionBlur(src, step.Params),
            "gaussian_noise" => ApplyGaussianNoise(src, step.Params),
            "salt_pepper" => ApplySaltPepper(src, step.Params),
            "occlusion" => ApplyOcclusion(src, step.Params),
            "color_shift" => ApplyColorShift(src, step.Params),
            "jpeg_compress" => ApplyJpegCompress(src, step.Params),
            _ => throw new ArgumentException($"不支持的物理扰动原语类型 '{step.Type}'。")
        };

        Cv2.ImEncode(".png", result, out var encoded);
        return encoded;
    }

    private static Mat ApplyBrightnessContrast(Mat src, IReadOnlyDictionary<string, JsonElement> p)
    {
        var alpha = Math.Clamp(GetDouble(p, "alpha", 1.0), 0.2, 3.0);
        var beta = Math.Clamp(GetDouble(p, "beta", 0.0), -128.0, 128.0);
        var dst = new Mat();
        src.ConvertTo(dst, MatType.CV_8UC3, alpha, beta);
        return dst;
    }

    private static Mat ApplyGamma(Mat src, IReadOnlyDictionary<string, JsonElement> p)
    {
        var gamma = Math.Clamp(GetDouble(p, "gamma", 1.0), 0.2, 4.0);
        var lutData = new byte[256];
        var invGamma = 1.0 / gamma;
        for (var i = 0; i < 256; i++)
        {
            var val = Math.Pow(i / 255.0, invGamma) * 255.0;
            lutData[i] = (byte)Math.Clamp((int)Math.Round(val), 0, 255);
        }

        using var lut = new Mat(1, 256, MatType.CV_8UC1);
        Marshal.Copy(lutData, 0, lut.Data, 256);
        var dst = new Mat();
        Cv2.LUT(src, lut, dst);
        return dst;
    }

    private static Mat ApplyLightingGradient(Mat src, IReadOnlyDictionary<string, JsonElement> p)
    {
        var direction = GetString(p, "direction", "left").ToLowerInvariant();
        var strength = Math.Clamp(GetDouble(p, "strength", -0.3), -0.8, 0.8);

        var rows = src.Rows;
        var cols = src.Cols;
        var maskData = new float[rows * cols];
        var maxR = Math.Sqrt(0.25 + 0.25);

        for (var y = 0; y < rows; y++)
        {
            var ny = rows > 1 ? (double)y / (rows - 1) : 0.5;
            var rowOffset = y * cols;
            for (var x = 0; x < cols; x++)
            {
                var nx = cols > 1 ? (double)x / (cols - 1) : 0.5;
                var t = direction switch
                {
                    "right" => nx,
                    "top" => 1.0 - ny,
                    "bottom" => ny,
                    "diagonal" => (nx + ny) * 0.5,
                    "radial" => Math.Min(1.0, Math.Sqrt((nx - 0.5) * (nx - 0.5) + (ny - 0.5) * (ny - 0.5)) / maxR),
                    _ => 1.0 - nx // "left"
                };

                var factor = Math.Clamp(1.0 + strength * t, 0.15, 2.2);
                maskData[rowOffset + x] = (float)factor;
            }
        }

        using var mask1 = new Mat(rows, cols, MatType.CV_32FC1);
        Marshal.Copy(maskData, 0, mask1.Data, maskData.Length);
        using var mask3 = new Mat();
        Cv2.Merge([mask1, mask1, mask1], mask3);

        using var srcFloat = new Mat();
        src.ConvertTo(srcFloat, MatType.CV_32FC3);
        using var mul = new Mat();
        Cv2.Multiply(srcFloat, mask3, mul);

        var dst = new Mat();
        mul.ConvertTo(dst, MatType.CV_8UC3);
        return dst;
    }

    private static Mat ApplyGlare(Mat src, IReadOnlyDictionary<string, JsonElement> p)
    {
        var xRatio = Math.Clamp(GetDouble(p, "xRatio", 0.5), 0.0, 1.0);
        var yRatio = Math.Clamp(GetDouble(p, "yRatio", 0.5), 0.0, 1.0);
        var radiusRatio = Math.Clamp(GetDouble(p, "radiusRatio", 0.18), 0.02, 0.8);
        var intensity = Math.Clamp(GetDouble(p, "intensity", 90.0), 10.0, 220.0);

        var rows = src.Rows;
        var cols = src.Cols;
        var cx = xRatio * cols;
        var cy = yRatio * rows;
        var sigma = Math.Max(4.0, radiusRatio * Math.Min(rows, cols));
        var invTwoSigmaSq = 1.0 / (2.0 * sigma * sigma);

        var glareData = new float[rows * cols];
        for (var y = 0; y < rows; y++)
        {
            var dy = y - cy;
            var dySq = dy * dy;
            var rowOffset = y * cols;
            for (var x = 0; x < cols; x++)
            {
                var dx = x - cx;
                var val = intensity * Math.Exp(-(dx * dx + dySq) * invTwoSigmaSq);
                glareData[rowOffset + x] = (float)val;
            }
        }

        using var g1 = new Mat(rows, cols, MatType.CV_32FC1);
        Marshal.Copy(glareData, 0, g1.Data, glareData.Length);
        using var g3 = new Mat();
        Cv2.Merge([g1, g1, g1], g3);

        using var srcFloat = new Mat();
        src.ConvertTo(srcFloat, MatType.CV_32FC3);
        using var added = new Mat();
        Cv2.Add(srcFloat, g3, added);

        var dst = new Mat();
        added.ConvertTo(dst, MatType.CV_8UC3);
        return dst;
    }

    private static Mat ApplyTranslateRotateScale(Mat src, IReadOnlyDictionary<string, JsonElement> p)
    {
        var dx = Math.Clamp(GetDouble(p, "dx", 0.0), -200.0, 200.0);
        var dy = Math.Clamp(GetDouble(p, "dy", 0.0), -200.0, 200.0);
        var angleDeg = Math.Clamp(GetDouble(p, "angleDeg", 0.0), -45.0, 45.0);
        var scale = Math.Clamp(GetDouble(p, "scale", 1.0), 0.5, 1.5);
        var borderMode = GetString(p, "borderMode", "replicate").ToLowerInvariant() switch
        {
            "reflect" => BorderTypes.Reflect101,
            "constant" => BorderTypes.Constant,
            _ => BorderTypes.Replicate
        };

        var center = new Point2f(src.Cols / 2f, src.Rows / 2f);
        using var rotMat = Cv2.GetRotationMatrix2D(center, angleDeg, scale);
        rotMat.Set(0, 2, rotMat.Get<double>(0, 2) + dx);
        rotMat.Set(1, 2, rotMat.Get<double>(1, 2) + dy);

        var dst = new Mat();
        Cv2.WarpAffine(src, dst, rotMat, src.Size(), InterpolationFlags.Linear, borderMode, Scalar.Black);
        return dst;
    }

    private static Mat ApplyPerspective(Mat src, IReadOnlyDictionary<string, JsonElement> p)
    {
        var strength = Math.Clamp(GetDouble(p, "strength", 0.05), 0.005, 0.25);
        var direction = GetString(p, "direction", "tilt").ToLowerInvariant();

        var w = (float)src.Cols;
        var h = (float)src.Rows;
        var dx = (float)(w * strength);
        var dy = (float)(h * strength);

        Point2f[] srcPts = [new(0, 0), new(w - 1, 0), new(w - 1, h - 1), new(0, h - 1)];
        Point2f[] dstPts = direction switch
        {
            "left" => [new(0, dy), new(w - 1, 0), new(w - 1, h - 1), new(0, h - 1 - dy)],
            "right" => [new(0, 0), new(w - 1, dy), new(w - 1, h - 1 - dy), new(0, h - 1)],
            "top" => [new(dx, 0), new(w - 1 - dx, 0), new(w - 1, h - 1), new(0, h - 1)],
            "bottom" => [new(0, 0), new(w - 1, 0), new(w - 1 - dx, h - 1), new(dx, h - 1)],
            _ => [new(dx * 0.6f, dy * 0.5f), new(w - 1 - dx * 0.4f, 0), new(w - 1, h - 1 - dy * 0.5f), new(0, h - 1)]
        };

        using var hMat = Cv2.GetPerspectiveTransform(srcPts, dstPts);
        var dst = new Mat();
        Cv2.WarpPerspective(src, dst, hMat, src.Size(), InterpolationFlags.Linear, BorderTypes.Replicate);
        return dst;
    }

    private static Mat ApplyGaussianBlur(Mat src, IReadOnlyDictionary<string, JsonElement> p)
    {
        var k = Math.Clamp(GetInt(p, "kernelSize", 3), 3, 31);
        if (k % 2 == 0) k++;
        var sigma = Math.Clamp(GetDouble(p, "sigma", 0.0), 0.0, 20.0);

        var dst = new Mat();
        Cv2.GaussianBlur(src, dst, new Size(k, k), sigma);
        return dst;
    }

    private static Mat ApplyMotionBlur(Mat src, IReadOnlyDictionary<string, JsonElement> p)
    {
        var length = Math.Clamp(GetInt(p, "length", 7), 3, 31);
        if (length % 2 == 0) length++;
        var angleDeg = Math.Clamp(GetDouble(p, "angleDeg", 0.0), -180.0, 180.0);

        using var baseKernel = new Mat(length, length, MatType.CV_32FC1, Scalar.All(0));
        var mid = length / 2;
        for (var x = 0; x < length; x++)
        {
            baseKernel.Set(mid, x, 1.0f);
        }

        using var rot = Cv2.GetRotationMatrix2D(new Point2f(mid, mid), angleDeg, 1.0);
        using var rotated = new Mat();
        Cv2.WarpAffine(baseKernel, rotated, rot, new Size(length, length), InterpolationFlags.Linear, BorderTypes.Constant, Scalar.All(0));

        var sum = Cv2.Sum(rotated).Val0;
        if (sum > 1e-6)
        {
            Cv2.Divide(rotated, sum, rotated);
        }

        var dst = new Mat();
        Cv2.Filter2D(src, dst, -1, rotated, borderType: BorderTypes.Replicate);
        return dst;
    }

    private static Mat ApplyGaussianNoise(Mat src, IReadOnlyDictionary<string, JsonElement> p)
    {
        var sigma = Math.Clamp(GetDouble(p, "sigma", 6.0), 0.5, 60.0);
        var seed = GetInt(p, "seed", 42);
        var rng = new Random(seed);

        var dst = src.Clone();
        var totalBytes = checked((int)(dst.Total() * dst.ElemSize()));
        var buffer = new byte[totalBytes];
        Marshal.Copy(dst.Data, buffer, 0, totalBytes);

        for (var i = 0; i < totalBytes; i += 2)
        {
            var u1 = Math.Max(1e-12, 1.0 - rng.NextDouble());
            var u2 = 1.0 - rng.NextDouble();
            var mag = sigma * Math.Sqrt(-2.0 * Math.Log(u1));
            var z0 = mag * Math.Cos(2.0 * Math.PI * u2);
            buffer[i] = (byte)Math.Clamp((int)Math.Round(buffer[i] + z0), 0, 255);
            if (i + 1 < totalBytes)
            {
                var z1 = mag * Math.Sin(2.0 * Math.PI * u2);
                buffer[i + 1] = (byte)Math.Clamp((int)Math.Round(buffer[i + 1] + z1), 0, 255);
            }
        }

        Marshal.Copy(buffer, 0, dst.Data, totalBytes);
        return dst;
    }

    private static Mat ApplySaltPepper(Mat src, IReadOnlyDictionary<string, JsonElement> p)
    {
        var density = Math.Clamp(GetDouble(p, "density", 0.01), 0.0005, 0.2);
        var seed = GetInt(p, "seed", 42);
        var rng = new Random(seed);

        var dst = src.Clone();
        var channels = dst.Channels();
        var pixels = checked((int)dst.Total());
        var totalBytes = pixels * channels;
        var buffer = new byte[totalBytes];
        Marshal.Copy(dst.Data, buffer, 0, totalBytes);

        var half = density * 0.5;
        for (var px = 0; px < pixels; px++)
        {
            var r = rng.NextDouble();
            if (r < density)
            {
                byte v = r < half ? (byte)255 : (byte)0;
                var offset = px * channels;
                for (var c = 0; c < channels; c++)
                {
                    buffer[offset + c] = v;
                }
            }
        }

        Marshal.Copy(buffer, 0, dst.Data, totalBytes);
        return dst;
    }

    private static Mat ApplyOcclusion(Mat src, IReadOnlyDictionary<string, JsonElement> p)
    {
        var xRatio = Math.Clamp(GetDouble(p, "xRatio", 0.45), 0.0, 0.98);
        var yRatio = Math.Clamp(GetDouble(p, "yRatio", 0.45), 0.0, 0.98);
        var wRatio = Math.Clamp(GetDouble(p, "wRatio", 0.12), 0.01, 0.5);
        var hRatio = Math.Clamp(GetDouble(p, "hRatio", 0.12), 0.01, 0.5);
        var fill = GetString(p, "fill", "gray").ToLowerInvariant();
        var seed = GetInt(p, "seed", 42);

        var dst = src.Clone();
        var x = Math.Clamp((int)Math.Round(xRatio * dst.Cols), 0, Math.Max(0, dst.Cols - 1));
        var y = Math.Clamp((int)Math.Round(yRatio * dst.Rows), 0, Math.Max(0, dst.Rows - 1));
        var w = Math.Clamp((int)Math.Round(wRatio * dst.Cols), 1, dst.Cols - x);
        var h = Math.Clamp((int)Math.Round(hRatio * dst.Rows), 1, dst.Rows - y);
        var rect = new Rect(x, y, w, h);

        if (fill == "noise")
        {
            using var roi = new Mat(dst, rect);
            using var patch = new Mat(h, w, dst.Type());
            var rng = new Random(seed);
            var bytes = new byte[h * w * dst.Channels()];
            rng.NextBytes(bytes);
            Marshal.Copy(bytes, 0, patch.Data, bytes.Length);
            patch.CopyTo(roi);
        }
        else
        {
            var color = fill switch
            {
                "black" => new Scalar(0, 0, 0),
                "white" => new Scalar(255, 255, 255),
                "mean" => Cv2.Mean(dst),
                _ => new Scalar(128, 128, 128)
            };
            Cv2.Rectangle(dst, rect, color, -1);
        }

        return dst;
    }

    private static Mat ApplyColorShift(Mat src, IReadOnlyDictionary<string, JsonElement> p)
    {
        var hueShift = Math.Clamp(GetInt(p, "hueShift", 0), -90, 90);
        var satScale = Math.Clamp(GetDouble(p, "satScale", 1.0), 0.2, 2.0);
        var valScale = Math.Clamp(GetDouble(p, "valScale", 1.0), 0.2, 2.0);

        using var hsv = new Mat();
        Cv2.CvtColor(src, hsv, ColorConversionCodes.BGR2HSV);
        var channels = Cv2.Split(hsv);
        try
        {
            if (hueShift != 0)
            {
                var total = checked((int)channels[0].Total());
                var hBytes = new byte[total];
                Marshal.Copy(channels[0].Data, hBytes, 0, total);
                for (var i = 0; i < total; i++)
                {
                    var shifted = (hBytes[i] + hueShift) % 180;
                    if (shifted < 0) shifted += 180;
                    hBytes[i] = (byte)shifted;
                }
                Marshal.Copy(hBytes, 0, channels[0].Data, total);
            }

            if (Math.Abs(satScale - 1.0) > 1e-4)
            {
                channels[1].ConvertTo(channels[1], MatType.CV_8UC1, satScale, 0);
            }

            if (Math.Abs(valScale - 1.0) > 1e-4)
            {
                channels[2].ConvertTo(channels[2], MatType.CV_8UC1, valScale, 0);
            }

            using var merged = new Mat();
            Cv2.Merge(channels, merged);
            var dst = new Mat();
            Cv2.CvtColor(merged, dst, ColorConversionCodes.HSV2BGR);
            return dst;
        }
        finally
        {
            foreach (var ch in channels)
            {
                ch.Dispose();
            }
        }
    }

    private static Mat ApplyJpegCompress(Mat src, IReadOnlyDictionary<string, JsonElement> p)
    {
        var quality = Math.Clamp(GetInt(p, "quality", 55), 10, 95);
        Cv2.ImEncode(".jpg", src, out var jpgBytes, [new ImageEncodingParam(ImwriteFlags.JpegQuality, quality)]);
        return Cv2.ImDecode(jpgBytes, ImreadModes.Color);
    }

    private static double GetDouble(IReadOnlyDictionary<string, JsonElement> p, string name, double defaultValue)
    {
        if (!TryGetCaseInsensitive(p, name, out var el)) return defaultValue;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var d) && double.IsFinite(d)) return d;
        if (el.ValueKind == JsonValueKind.String &&
            double.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) &&
            double.IsFinite(parsed))
        {
            return parsed;
        }
        return defaultValue;
    }

    private static int GetInt(IReadOnlyDictionary<string, JsonElement> p, string name, int defaultValue)
    {
        if (!TryGetCaseInsensitive(p, name, out var el)) return defaultValue;
        if (el.ValueKind == JsonValueKind.Number)
        {
            if (el.TryGetInt32(out var i)) return i;
            if (el.TryGetDouble(out var d) && double.IsFinite(d)) return (int)Math.Round(d);
        }
        if (el.ValueKind == JsonValueKind.String &&
            int.TryParse(el.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }
        return defaultValue;
    }

    private static string GetString(IReadOnlyDictionary<string, JsonElement> p, string name, string defaultValue)
    {
        if (!TryGetCaseInsensitive(p, name, out var el)) return defaultValue;
        var val = el.ValueKind == JsonValueKind.String ? el.GetString() : el.ToString();
        return string.IsNullOrWhiteSpace(val) ? defaultValue : val.Trim();
    }

    private static bool TryGetCaseInsensitive(
        IReadOnlyDictionary<string, JsonElement> dict,
        string key,
        out JsonElement value)
    {
        if (dict.TryGetValue(key, out value)) return true;
        foreach (var kv in dict)
        {
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                value = kv.Value;
                return true;
            }
        }
        value = default;
        return false;
    }
}
