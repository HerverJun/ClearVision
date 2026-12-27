using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

internal readonly record struct GradientLineSegment(int X1, int Y1, int X2, int Y2);

internal readonly record struct GradientSearchRoi(int X, int Y, int Width, int Height);
internal readonly record struct GradientPoint2D(double X, double Y);
internal readonly record struct GradientShapeCandidate(int LocalX, int LocalY, double Angle, double Score);
internal readonly record struct GradientBaseFeature(int PixelX, int PixelY, double RelX, double RelY, double AngleRad, ushort Strength);

internal readonly record struct GradientRestoredMatch(
    int SceneX, int SceneY, double Angle, double Score,
    int BoundingX, int BoundingY, int BoundingWidth, int BoundingHeight, GradientPoint2D[] Corners);

internal readonly record struct GradientParsedParameters(
    string TemplatePath, double MinScore, int TopK, int AngleRange, int AngleStep,
    int MagnitudeThreshold, bool EnableCache, bool UseRoi, int RoiX, int RoiY, int RoiWidth, int RoiHeight);

internal sealed record GradientRotatedModel(
    double Angle, short[] OffsetX, short[] OffsetY, byte[] Directions, int MinX, int MaxX, int MinY, int MaxY)
{
    public int Width => MaxX - MinX + 1;
    public int Height => MaxY - MinY + 1;
}

internal sealed record GradientTrainedModel(
    int TemplateWidth, int TemplateHeight, int AngleRange, IReadOnlyList<GradientRotatedModel> RotatedModels);

/// <summary>
/// 梯度形状匹配纯托管核心（零 OpenCV 原生依赖）：负责文化无关参数校验、ROI 裁剪与坐标还原、
/// 零点锚定对称角度采样、基于 (W-1)*0.5 几何中心的旋转模板构建、可取消多角度检索与方向椭圆 NMS。
/// </summary>
internal static class GradientShapeMatchCore
{
    internal const int NumDirections = 8;
    internal const int MinTemplateFeatureCount = 10;
    public const int MaxCanvasDimension = 32768;
    public const int LargeCanvasBisectSpan = 8192;
    private const double DirectionStep = Math.PI / 4.0;
    private static readonly string[] CanonicalInputPorts = ["Image", "Template"];

    public static bool TryNormalizeInputPorts(
        Dictionary<string, object>? inputs,
        out string error)
    {
        error = string.Empty;
        if (inputs is null)
        {
            return true;
        }

        var canonicalOwner = new Dictionary<string, string>(StringComparer.Ordinal);
        var replacements = new List<(string OriginalKey, string CanonicalKey, object Value)>();

        foreach (var key in inputs.Keys)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                return Fail("输入端口名不能为空", out error);
            }

            var canonical = CanonicalInputPorts.FirstOrDefault(
                port => string.Equals(port, key, StringComparison.OrdinalIgnoreCase));
            if (canonical is null)
            {
                // Preserve FlowExecutionService-injected parameter keys and sidecar context keys.
                continue;
            }

            if (canonicalOwner.TryGetValue(canonical, out var existingKey))
            {
                return Fail($"输入端口 '{key}' 与 '{existingKey}' 存在大小写冲突（规范端口 '{canonical}'）", out error);
            }

            canonicalOwner[canonical] = key;
            if (!string.Equals(key, canonical, StringComparison.Ordinal))
            {
                replacements.Add((key, canonical, inputs[key]));
            }
        }

        foreach (var (originalKey, canonicalKey, value) in replacements)
        {
            inputs.Remove(originalKey);
            inputs[canonicalKey] = value;
        }

        return true;
    }

    public static IReadOnlyList<GradientLineSegment> BisectLineSegment(
        int x1, int y1, int x2, int y2, int maxSpan = LargeCanvasBisectSpan)
    {
        var safeSpan = Math.Max(1, maxSpan);
        var result = new List<GradientLineSegment>();
        BisectRecursive(x1, y1, x2, y2, safeSpan, result);
        return result;
    }

    private static void BisectRecursive(
        int x1, int y1, int x2, int y2, int maxSpan, List<GradientLineSegment> output)
    {
        var dx = Math.Abs((long)x2 - x1);
        var dy = Math.Abs((long)y2 - y1);
        if (dx <= maxSpan && dy <= maxSpan)
        {
            output.Add(new GradientLineSegment(x1, y1, x2, y2));
            return;
        }

        var mx = (int)(((long)x1 + x2) / 2);
        var my = (int)(((long)y1 + y2) / 2);
        BisectRecursive(x1, y1, mx, my, maxSpan, output);
        BisectRecursive(mx, my, x2, y2, maxSpan, output);
    }

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryParseParameters(@operator, out _, out var error) ? ValidationResult.Valid() : ValidationResult.Invalid(error);

    public static bool TryParseParameters(Operator @operator, out GradientParsedParameters parsed, out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parsed = default;
        error = string.Empty;

        var templatePath = ReadStringParam(@operator, "TemplatePath", string.Empty);
        if (!TryReadDoubleParam(@operator, "MinScore", 80.0, out var minScore) || minScore < 0.0 || minScore > 100.0)
            return Fail("最小分数必须在 0-100 之间的有限数值", out error);
        if (!TryReadIntParam(@operator, "TopK", 1, out var topK) || topK < 1 || topK > 10)
            return Fail("TopK 必须在 1-10 之间", out error);
        if (!TryReadIntParam(@operator, "AngleRange", 180, out var angleRange) || angleRange < 0 || angleRange > 180)
            return Fail("角度范围必须在 0-180 之间", out error);
        if (!TryReadIntParam(@operator, "AngleStep", 1, out var angleStep) || angleStep < 1 || angleStep > 10)
            return Fail("角度步长必须在 1-10 之间", out error);
        if (!TryReadIntParam(@operator, "MagnitudeThreshold", 30, out var magnitudeThreshold) || magnitudeThreshold < 0 || magnitudeThreshold > 255)
            return Fail("梯度阈值必须在 0-255 之间", out error);
        if (!TryReadBoolParam(@operator, "EnableCache", true, out var enableCache) || !TryReadBoolParam(@operator, "UseRoi", false, out var useRoi))
            return Fail("布尔参数格式无效", out error);

        int roiX = 0, roiY = 0, roiWidth = 0, roiHeight = 0;
        if (useRoi)
        {
            if (!TryReadIntParam(@operator, "RoiX", 0, out roiX) || roiX > 100000 ||
                !TryReadIntParam(@operator, "RoiY", 0, out roiY) || roiY > 100000)
                return Fail("启用 ROI 时，RoiX 和 RoiY 必须为不超过 100000 的有效整数", out error);
            if (!TryReadIntParam(@operator, "RoiWidth", 0, out roiWidth) || !TryReadIntParam(@operator, "RoiHeight", 0, out roiHeight) ||
                roiWidth <= 0 || roiHeight <= 0 || roiWidth > 100000 || roiHeight > 100000)
                return Fail("启用 ROI 时，RoiWidth 和 RoiHeight 必须大于 0 且不超过 100000", out error);
        }

        parsed = new GradientParsedParameters(
            templatePath, minScore, topK, angleRange, angleStep, magnitudeThreshold, enableCache, useRoi, roiX, roiY, roiWidth, roiHeight);
        return true;
    }

    public static bool TryResolveSearchRoi(
        bool useRoi, int roiX, int roiY, int roiWidth, int roiHeight,
        int imageWidth, int imageHeight, out GradientSearchRoi effectiveRoi, out string error)
    {
        effectiveRoi = default;
        error = string.Empty;
        if (imageWidth <= 0 || imageHeight <= 0)
            return Fail("输入场景图像尺寸无效", out error);
        if (imageWidth > MaxCanvasDimension || imageHeight > MaxCanvasDimension)
            return Fail($"输入场景图像尺寸 ({imageWidth}x{imageHeight}) 超过最大支持上限 {MaxCanvasDimension}", out error);
        if (!useRoi)
        {
            effectiveRoi = new GradientSearchRoi(0, 0, imageWidth, imageHeight);
            return true;
        }
        if (roiWidth <= 0 || roiHeight <= 0)
            return Fail("启用 ROI 时，RoiWidth 和 RoiHeight 必须大于 0", out error);

        long x0 = Math.Max(0L, roiX), y0 = Math.Max(0L, roiY);
        long x1 = Math.Min((long)imageWidth, (long)roiX + roiWidth), y1 = Math.Min((long)imageHeight, (long)roiY + roiHeight);
        if (x1 <= x0 || y1 <= y0)
            return Fail("搜索 ROI 完全超出场景图像边界", out error);

        effectiveRoi = new GradientSearchRoi((int)x0, (int)y0, (int)(x1 - x0), (int)(y1 - y0));
        return true;
    }

    public static bool TryValidateSearchRegionForModel(GradientSearchRoi searchRoi, GradientTrainedModel model, out string error)
    {
        ArgumentNullException.ThrowIfNull(model);
        error = string.Empty;
        if (model.RotatedModels.Count == 0)
            return Fail("模型未包含任何可检索的旋转模板", out error);

        if (model.RotatedModels.Any(m => TryGetSearchBounds(m, searchRoi.Width, searchRoi.Height, out _, out _, out _, out _)))
            return true;

        var minSample = model.RotatedModels
            .OrderBy(static m => Math.Max(m.Width, m.Height))
            .ThenBy(static m => m.Width * m.Height)
            .First();
        return Fail(
            $"有效搜索区域 ({searchRoi.Width}x{searchRoi.Height}) 小于当前角度范围内可检索的最小旋转模板包络 ({minSample.Width}x{minSample.Height}，原始模板 {model.TemplateWidth}x{model.TemplateHeight})",
            out error);
    }

    internal static bool TryGetSearchBounds(
        GradientRotatedModel rotated,
        int sceneWidth,
        int sceneHeight,
        out int startX,
        out int endX,
        out int startY,
        out int endY)
    {
        startX = Math.Max(0, -rotated.MinX);
        startY = Math.Max(0, -rotated.MinY);
        endX = Math.Min(sceneWidth, sceneWidth - rotated.MaxX);
        endY = Math.Min(sceneHeight, sceneHeight - rotated.MaxY);
        return sceneWidth > 0 && sceneHeight > 0 && startX < endX && startY < endY;
    }

    public static double[] BuildAngleGrid(int angleRange, int angleStep)
    {
        if (angleRange < 0 || angleRange > 180) throw new ArgumentOutOfRangeException(nameof(angleRange));
        if (angleStep <= 0) throw new ArgumentOutOfRangeException(nameof(angleStep));
        if (angleRange == 0) return [0.0];

        var angles = new SortedSet<int> { 0, -angleRange, angleRange };
        for (var offset = angleStep; offset < angleRange; offset += angleStep)
        {
            angles.Add(-offset);
            angles.Add(offset);
        }
        return angles.Select(static a => (double)a).ToArray();
    }

    public static GradientTrainedModel TrainModel(
        ReadOnlySpan<short> gradX, ReadOnlySpan<short> gradY, int width, int height,
        int magnitudeThreshold, int angleRange, int angleStep, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (width < 3 || height < 3 || gradX.Length < width * height || gradY.Length < width * height)
            throw new GradientShapeInvalidTemplateException(0, MinTemplateFeatureCount);

        double centerX = (width - 1) * 0.5, centerY = (height - 1) * 0.5;
        int anchorX = width / 2, anchorY = height / 2;
        var raw = new List<GradientBaseFeature>(width * height / 16);

        for (var y = 1; y < height - 1; y++)
        {
            var row = y * width;
            for (var x = 1; x < width - 1; x++)
            {
                int gx = gradX[row + x], gy = gradY[row + x], mag = FastMagnitude(gx, gy);
                if (mag > 0 && mag >= magnitudeThreshold)
                    raw.Add(new GradientBaseFeature(x, y, x - centerX, y - centerY, Math.Atan2(gy, gx), (ushort)Math.Min(mag, ushort.MaxValue)));
            }
        }

        var baseFeatures = SparsifyGridFeatures(raw, width, height);
        if (baseFeatures.Count < MinTemplateFeatureCount)
            throw new GradientShapeInvalidTemplateException(baseFeatures.Count, MinTemplateFeatureCount);

        var angles = BuildAngleGrid(angleRange, angleStep);
        var rotatedModels = new List<GradientRotatedModel>(angles.Length);
        foreach (var angle in angles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            rotatedModels.Add(CreateRotatedModel(baseFeatures, angle, centerX, centerY, anchorX, anchorY));
        }
        return new GradientTrainedModel(width, height, angleRange, rotatedModels);
    }

    public static List<GradientShapeCandidate> SearchScene(
        ReadOnlySpan<short> sceneGradX, ReadOnlySpan<short> sceneGradY, int sceneWidth, int sceneHeight,
        GradientTrainedModel model, int magnitudeThreshold, double minScore, int topK, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        cancellationToken.ThrowIfCancellationRequested();
        if (sceneWidth <= 0 || sceneHeight <= 0 || topK <= 0) return [];

        int pixelCount = sceneWidth * sceneHeight;
        var sceneDirs = new byte[pixelCount];
        for (var i = 0; i < pixelCount; i++)
        {
            if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            int gx = sceneGradX[i], gy = sceneGradY[i], mag = FastMagnitude(gx, gy);
            sceneDirs[i] = mag > 0 && mag >= magnitudeThreshold
                ? QuantizeDirection(gx, gy)
                : (byte)0xFF;
        }

        double minScoreNorm = Math.Clamp(minScore / 100.0, 0.0, 1.0), coarseMinNorm = minScoreNorm * 0.7;
        var bag = new ConcurrentBag<GradientShapeCandidate>();

        Parallel.ForEach(model.RotatedModels, new ParallelOptions { CancellationToken = cancellationToken }, rotated =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryGetSearchBounds(rotated, sceneWidth, sceneHeight, out var startX, out var endX, out var startY, out var endY)) return;

            double bestCoarse = 0.0;
            int bestX = -1, bestY = -1;
            List<GradientShapeCandidate>? coarseHits = topK > 1 ? [] : null;

            for (var y = startY; y < endY; y += 2)
            {
                cancellationToken.ThrowIfCancellationRequested();
                for (var x = startX; x < endX; x += 2)
                {
                    var floor = topK == 1 ? Math.Max(coarseMinNorm, bestCoarse) : coarseMinNorm;
                    var s = ScoreAt(sceneDirs, sceneWidth, sceneHeight, rotated, x, y, floor);
                    if (topK == 1)
                    {
                        if (s > bestCoarse) { bestCoarse = s; bestX = x; bestY = y; }
                    }
                    else if (s >= coarseMinNorm)
                    {
                        coarseHits!.Add(new GradientShapeCandidate(x, y, rotated.Angle, s * 100.0));
                    }
                }
            }

            if (topK == 1)
            {
                if (bestX >= 0 && bestCoarse >= coarseMinNorm)
                {
                    var (rx, ry, rs) = RefinePeak(sceneDirs, sceneWidth, sceneHeight, rotated, bestX, bestY, startX, endX - 1, startY, endY - 1, minScoreNorm);
                    if (rs >= minScoreNorm) bag.Add(new GradientShapeCandidate(rx, ry, rotated.Angle, rs * 100.0));
                }
                return;
            }

            foreach (var c in SuppressNonMax(coarseHits!, model.TemplateWidth, model.TemplateHeight, topK * 3))
            {
                var (rx, ry, rs) = RefinePeak(sceneDirs, sceneWidth, sceneHeight, rotated, c.LocalX, c.LocalY, startX, endX - 1, startY, endY - 1, minScoreNorm);
                if (rs >= minScoreNorm) bag.Add(new GradientShapeCandidate(rx, ry, rotated.Angle, rs * 100.0));
            }
        });

        return SuppressNonMax(bag.ToArray(), model.TemplateWidth, model.TemplateHeight, topK);
    }

    public static List<GradientShapeCandidate> SuppressNonMax(
        IReadOnlyList<GradientShapeCandidate> candidates, int templateWidth, int templateHeight, int topK)
    {
        if (candidates.Count == 0 || topK <= 0) return [];
        var sorted = candidates
            .OrderByDescending(static c => c.Score)
            .ThenBy(static c => Math.Abs(c.Angle))
            .ThenBy(static c => c.Angle)
            .ThenBy(static c => c.LocalY)
            .ThenBy(static c => c.LocalX);

        double rx = Math.Max(5.0, Math.Max(1, templateWidth) * 0.45), ry = Math.Max(5.0, Math.Max(1, templateHeight) * 0.45);
        var kept = new List<GradientShapeCandidate>(Math.Min(topK, candidates.Count));
        foreach (var candidate in sorted)
        {
            if (kept.Any(existing => IsWithinOrientedFootprint(candidate, existing, rx, ry))) continue;
            kept.Add(candidate);
            if (kept.Count >= topK) break;
        }
        return kept;
    }

    public static GradientRestoredMatch RestoreSceneMatch(
        GradientShapeCandidate candidate, GradientSearchRoi searchRoi, int templateWidth, int templateHeight)
    {
        int sceneX = searchRoi.X + candidate.LocalX, sceneY = searchRoi.Y + candidate.LocalY;
        double centerX = sceneX + ((templateWidth - 1) * 0.5) - (templateWidth / 2);
        double centerY = sceneY + ((templateHeight - 1) * 0.5) - (templateHeight / 2);
        double halfW = templateWidth * 0.5, halfH = templateHeight * 0.5;
        double rad = candidate.Angle * (Math.PI / 180.0), cosA = Math.Cos(rad), sinA = Math.Sin(rad);

        Span<(double lx, double ly)> local = [(-halfW, -halfH), (halfW, -halfH), (halfW, halfH), (-halfW, halfH)];
        var corners = new GradientPoint2D[4];
        double minX = double.PositiveInfinity, maxX = double.NegativeInfinity, minY = double.PositiveInfinity, maxY = double.NegativeInfinity;
        for (var i = 0; i < 4; i++)
        {
            double gx = centerX + (local[i].lx * cosA) - (local[i].ly * sinA);
            double gy = centerY + (local[i].lx * sinA) + (local[i].ly * cosA);
            corners[i] = new GradientPoint2D(gx, gy);
            minX = Math.Min(minX, gx); maxX = Math.Max(maxX, gx);
            minY = Math.Min(minY, gy); maxY = Math.Max(maxY, gy);
        }

        int bx0 = (int)Math.Floor(minX + 0.5), by0 = (int)Math.Floor(minY + 0.5);
        int bx1 = (int)Math.Floor(maxX + 0.5), by1 = (int)Math.Floor(maxY + 0.5);
        return new GradientRestoredMatch(sceneX, sceneY, candidate.Angle, candidate.Score, bx0, by0, Math.Max(1, bx1 - bx0), Math.Max(1, by1 - by0), corners);
    }

    public static bool TryParseStrictDouble(object? raw, out double value)
    {
        value = double.NaN;
        if (raw is null or bool) return false;
        var ok = raw switch
        {
            double d => Assign(d, out value),
            float f => Assign(f, out value),
            int i => Assign(i, out value),
            long l => Assign(l, out value),
            short s => Assign(s, out value),
            byte b => Assign(b, out value),
            sbyte sb => Assign(sb, out value),
            ushort us => Assign(us, out value),
            uint ui => Assign(ui, out value),
            ulong ul => Assign(ul, out value),
            decimal m => Assign((double)m, out value),
            JsonElement { ValueKind: JsonValueKind.Number } je => je.TryGetDouble(out value),
            JsonElement { ValueKind: JsonValueKind.String } je => double.TryParse(je.GetString()?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value),
            string s => double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value),
            _ => false
        };
        return ok && double.IsFinite(value);
    }

    public static bool TryParseStrictInt(object? raw, out int value)
    {
        value = 0;
        return raw switch
        {
            int i => AssignInt(i, out value),
            long l when l >= int.MinValue && l <= int.MaxValue => AssignInt((int)l, out value),
            short s => AssignInt(s, out value),
            byte b => AssignInt(b, out value),
            double d when double.IsFinite(d) && Math.Truncate(d) == d && d >= int.MinValue && d <= int.MaxValue => AssignInt((int)d, out value),
            JsonElement { ValueKind: JsonValueKind.Number } je => je.TryGetInt32(out value),
            JsonElement { ValueKind: JsonValueKind.String } je => int.TryParse(je.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value),
            string s => int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value),
            _ => false
        };
    }

    private static bool Fail(string message, out string error) { error = message; return false; }
    private static bool Assign(double v, out double target) { target = v; return true; }
    private static bool AssignInt(int v, out int target) { target = v; return true; }

    private static bool IsWithinOrientedFootprint(GradientShapeCandidate a, GradientShapeCandidate b, double rx, double ry)
    {
        double dx = a.LocalX - b.LocalX, dy = a.LocalY - b.LocalY;
        return RotatedDistSq(dx, dy, b.Angle, rx, ry) < 1.0 || RotatedDistSq(dx, dy, a.Angle, rx, ry) < 1.0;
    }

    private static double RotatedDistSq(double dx, double dy, double angleDeg, double rx, double ry)
    {
        double rad = angleDeg * (Math.PI / 180.0), cosA = Math.Cos(rad), sinA = Math.Sin(rad);
        double u = ((dx * cosA) + (dy * sinA)) / rx, v = ((-dx * sinA) + (dy * cosA)) / ry;
        return (u * u) + (v * v);
    }

    private static GradientRotatedModel CreateRotatedModel(
        IReadOnlyList<GradientBaseFeature> baseFeatures, double angleDeg, double centerX, double centerY, int anchorX, int anchorY)
    {
        double rad = angleDeg * (Math.PI / 180.0), cosA = Math.Cos(rad), sinA = Math.Sin(rad);
        int count = baseFeatures.Count, minX = int.MaxValue, maxX = int.MinValue, minY = int.MaxValue, maxY = int.MinValue;
        var ox = new short[count]; var oy = new short[count]; var dirs = new byte[count];

        for (var i = 0; i < count; i++)
        {
            var f = baseFeatures[i];
            short rx = (short)((int)Math.Floor(centerX + (f.RelX * cosA) - (f.RelY * sinA) + 0.5) - anchorX);
            short ry = (short)((int)Math.Floor(centerY + (f.RelX * sinA) + (f.RelY * cosA) + 0.5) - anchorY);
            ox[i] = rx; oy[i] = ry; dirs[i] = QuantizeDirectionAngle(f.AngleRad + rad);
            if (rx < minX) minX = rx; if (rx > maxX) maxX = rx;
            if (ry < minY) minY = ry; if (ry > maxY) maxY = ry;
        }
        return new GradientRotatedModel(angleDeg, ox, oy, dirs, minX, maxX, minY, maxY);
    }

    private static List<GradientBaseFeature> SparsifyGridFeatures(List<GradientBaseFeature> features, int width, int height)
    {
        if (features.Count < 100) return features;
        var blocked = new bool[width * height];
        var sparse = new List<GradientBaseFeature>(features.Count / 4);
        foreach (var f in features.OrderByDescending(static item => item.Strength))
        {
            if (blocked[(f.PixelY * width) + f.PixelX]) continue;
            sparse.Add(f);
            for (var dy = -1; dy <= 1; dy++)
                for (var dx = -1; dx <= 1; dx++)
                    blocked[((f.PixelY + dy) * width) + f.PixelX + dx] = true;
        }
        return sparse;
    }

    private static (int x, int y, double score) RefinePeak(
        byte[] sceneDirs, int sceneWidth, int sceneHeight, GradientRotatedModel rotated,
        int cx, int cy, int minX, int maxX, int minY, int maxY, double minRequiredNorm)
    {
        double bestScore = 0.0;
        int bestX = cx, bestY = cy;
        for (var y = Math.Max(minY, cy - 2); y <= Math.Min(maxY, cy + 2); y++)
            for (var x = Math.Max(minX, cx - 2); x <= Math.Min(maxX, cx + 2); x++)
            {
                var s = ScoreAt(sceneDirs, sceneWidth, sceneHeight, rotated, x, y, Math.Max(minRequiredNorm, bestScore));
                if (s > bestScore) { bestScore = s; bestX = x; bestY = y; }
            }
        return (bestX, bestY, bestScore);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double ScoreAt(
        byte[] sceneDirs, int sceneWidth, int sceneHeight, GradientRotatedModel rotated, int cx, int cy, double minRatio)
    {
        var ox = rotated.OffsetX; var oy = rotated.OffsetY; var dirs = rotated.Directions;
        int count = dirs.Length, minMatches = Math.Max(1, (int)Math.Ceiling(minRatio * count)), matches = 0;
        for (var i = 0; i < count; i++)
        {
            int sx = cx + ox[i], sy = cy + oy[i];
            if ((uint)sx < (uint)sceneWidth && (uint)sy < (uint)sceneHeight)
            {
                var sDir = sceneDirs[(sy * sceneWidth) + sx];
                if (sDir != 0xFF)
                {
                    var diff = Math.Abs(dirs[i] - sDir);
                    if (diff <= 1 || diff == NumDirections - 1) matches++;
                }
            }
            if (matches + (count - i - 1) < minMatches) return 0.0;
        }
        return (double)matches / count;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int FastMagnitude(int gx, int gy)
    {
        int absX = gx >= 0 ? gx : -gx, absY = gy >= 0 ? gy : -gy;
        return absX > absY ? absX + ((absY * 3) >> 3) : absY + ((absX * 3) >> 3);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static byte QuantizeDirection(int gx, int gy) =>
        QuantizeDirectionAngle(Math.Atan2(gy, gx));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static byte QuantizeDirectionAngle(double angle)
    {
        var normalized = angle % (2.0 * Math.PI);
        if (normalized < 0) normalized += 2.0 * Math.PI;
        return (byte)((int)((normalized + (DirectionStep * 0.5)) / DirectionStep) % NumDirections);
    }

    private static Parameter? FindParam(Operator op, string name) =>
        op.Parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    private static string ReadStringParam(Operator op, string name, string defaultValue)
    {
        var raw = FindParam(op, name)?.Value;
        return raw is null ? defaultValue : Convert.ToString(raw, CultureInfo.InvariantCulture) ?? defaultValue;
    }

    private static bool TryReadDoubleParam(Operator op, string name, double defaultValue, out double value)
    {
        var raw = FindParam(op, name)?.Value;
        if (raw is null) { value = defaultValue; return true; }
        return TryParseStrictDouble(raw, out value);
    }

    private static bool TryReadIntParam(Operator op, string name, int defaultValue, out int value)
    {
        var raw = FindParam(op, name)?.Value;
        if (raw is null) { value = defaultValue; return true; }
        return TryParseStrictInt(raw, out value);
    }

    private static bool TryReadBoolParam(Operator op, string name, bool defaultValue, out bool value)
    {
        var raw = FindParam(op, name)?.Value;
        if (raw is null) { value = defaultValue; return true; }
        value = false;
        return raw switch
        {
            bool b => (value = b) || true,
            JsonElement { ValueKind: JsonValueKind.True or JsonValueKind.False } je => (value = je.GetBoolean()) || true,
            JsonElement { ValueKind: JsonValueKind.String } je => bool.TryParse(je.GetString(), out value),
            string str => bool.TryParse(str.Trim(), out value),
            _ => false
        };
    }
}

public sealed class GradientShapeMatchImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllowedDepths = ["CV_8U", "CV_16U", "CV_16S", "CV_32F", "CV_64F"];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_32S"];
    private static readonly string[] DefaultPorts = ["Image", "Template"];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var ports = imageInputPorts is { Count: > 0 } ? imageInputPorts : DefaultPorts;
        var variants = new List<ImageContractVariant>(28);

        foreach (var depth in AllowedDepths)
        {
            foreach (var channels in new[] { 1, 3, 4 })
            {
                var isFloat = string.Equals(depth, "CV_32F", StringComparison.Ordinal) ||
                              string.Equals(depth, "CV_64F", StringComparison.Ordinal);
                var verification = depth == "CV_8U" && channels == 1
                    ? ImageContractVerification.VerifiedSupport
                    : ImageContractVerification.VerifiedConversion;
                var conversionPolicy = depth == "CV_8U" && channels == 1
                    ? "Direct CV_8UC1 Sobel gradient extraction without depth conversion."
                    : depth == "CV_8U"
                        ? "BGR/BGRA converted to CV_8UC1 grayscale via explicit color conversion before Sobel gradient extraction."
                        : "C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F), then joint [min, max] linear quantization (or per-image affine range quantization when depths differ) to CV_8UC1 before Sobel gradient extraction.";

                variants.Add(new ImageContractVariant(
                    "Default",
                    depth,
                    channels,
                    isFloat
                        ? $"Finite {depth} {channels}-channel input is converted to CV_8UC1 working grayscale before Sobel gradient shape matching."
                        : $"{depth} {channels}-channel input is supported via explicit grayscale conversion and affine range quantization to CV_8UC1.",
                    ImageContractAdmission.Allowed,
                    verification,
                    conversionPolicy,
                    "Visualization output Image is CV_8UC3.",
                    "8-bit 0..255 working intensity domain for Sobel gradient extraction and direction quantization.",
                    isFloat ? ImageContractInputValuePolicy.RejectNonFinite : ImageContractInputValuePolicy.Any,
                    isFloat ? "IMAGE_NONFINITE_INPUT" : "IMAGE_DEPTH_UNSUPPORTED",
                    "E2_STAGE12_REGRESSION"));
            }

            variants.Add(CreateRejected(
                depth,
                2,
                "Unsupported 2-channel image layout for gradient shape matching.",
                "IMAGE_CHANNELS_UNSUPPORTED"));
        }

        foreach (var depth in RejectedDepths)
        {
            foreach (var channels in new[] { 1, 2, 3, 4 })
            {
                variants.Add(CreateRejected(
                    depth,
                    channels,
                    "Unsupported bit depth for gradient shape matching.",
                    "IMAGE_DEPTH_UNSUPPORTED"));
            }
        }

        return ports.Select(port => new ImageInputContract(
            port,
            AllowedDepths,
            [1, 3, 4],
            ["CV_8U"],
            "Verified support for CV_8U, CV_16U, CV_16S, and finite CV_32F/CV_64F grayscale, BGR, and BGRA inputs.",
            "Explicit color-to-gray conversion (BT.601 weighted Split+Add for CV_16S/CV_64F) and joint [min, max] linear quantization (or per-image affine range quantization when depths differ) to CV_8UC1 prior to Sobel gradient extraction.",
            "Visualization Image output is CV_8UC3.",
            "8-bit 0..255 working intensity domain.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }

    private static ImageContractVariant CreateRejected(string depth, int channels, string condition, string code) =>
        new(
            "Default",
            depth,
            channels,
            condition,
            ImageContractAdmission.Rejected,
            ImageContractVerification.VerifiedRejection,
            "None",
            "No output; rejected prior to native image processing.",
            "Not applicable.",
            ImageContractInputValuePolicy.Any,
            code,
            "E2_STAGE12_REGRESSION");
}
