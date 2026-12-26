namespace ClearVision.Product.Infrastructure.AI.Unsupervised;

public sealed record ThresholdRecommendation(
    double RecommendedThreshold,
    double OkMaxScore,
    double OkMeanScore,
    double? NgMinScore,
    double? NgMeanScore,
    double OkPassRate,
    double? NgDetectionRate,
    string Strategy);

/// <summary>
/// 纯托管无监督阈值推荐工具：
/// 仅提供 OK 样本时基于 OK 分数分位与安全裕量建议阈值；
/// 同时提供 OK 与 NG 样本时在候选切分点中最大化平衡准确率（TPR + TNR）/ 2 并取最大间隔中点。
/// </summary>
public static class UnsupervisedThresholdAdvisor
{
    public static ThresholdRecommendation Recommend(
        IReadOnlyList<double> okScores,
        IReadOnlyList<double>? ngScores = null,
        double fallbackThreshold = 0.35)
    {
        var validOk = (okScores ?? Array.Empty<double>())
            .Where(double.IsFinite)
            .Select(v => Math.Clamp(v, 0.0, 1.0))
            .OrderBy(v => v)
            .ToArray();

        var validNg = (ngScores ?? Array.Empty<double>())
            .Where(double.IsFinite)
            .Select(v => Math.Clamp(v, 0.0, 1.0))
            .OrderBy(v => v)
            .ToArray();

        var safeFallback = double.IsFinite(fallbackThreshold) ? Math.Clamp(fallbackThreshold, 0.01, 0.99) : 0.35;
        if (validOk.Length == 0 && validNg.Length == 0)
        {
            return new ThresholdRecommendation(safeFallback, 0, 0, null, null, 1.0, null, "default_fallback");
        }

        if (validOk.Length == 0)
        {
            var ngMin = validNg[0];
            var ngMean = validNg.Average();
            var recommended = Math.Clamp(ngMin * 0.7, 0.02, 0.98);
            var ngDetect = validNg.Count(s => s >= recommended) / (double)validNg.Length;
            return new ThresholdRecommendation(recommended, 0, 0, ngMin, ngMean, 1.0, ngDetect, "ng_only_margin");
        }

        var okMax = validOk[^1];
        var okMean = validOk.Average();
        var okStd = ComputeStd(validOk, okMean);

        if (validNg.Length == 0)
        {
            var p95 = Percentile(validOk, 0.95);
            var margin = Math.Max(0.05, Math.Max(okStd * 2.5, (okMax - p95) * 1.5));
            var recommended = Math.Clamp(Math.Max(okMax + 0.03, p95 + margin), 0.05, 0.98);
            var okPass = validOk.Count(s => s < recommended) / (double)validOk.Length;
            return new ThresholdRecommendation(
                Math.Round(recommended, 4),
                Math.Round(okMax, 4),
                Math.Round(okMean, 4),
                null,
                null,
                Math.Round(okPass, 4),
                null,
                "ok_only_margin");
        }

        var ngMinScore = validNg[0];
        var ngMeanScore = validNg.Average();

        // 若 OK 与 NG 严格可分，直接取最大间隔中点
        if (okMax < ngMinScore)
        {
            var midpoint = Math.Clamp((okMax + ngMinScore) * 0.5, 0.01, 0.99);
            return new ThresholdRecommendation(
                Math.Round(midpoint, 4),
                Math.Round(okMax, 4),
                Math.Round(okMean, 4),
                Math.Round(ngMinScore, 4),
                Math.Round(ngMeanScore, 4),
                1.0,
                1.0,
                "exact_margin_midpoint");
        }

        // 存在分数重叠时，扫描所有相邻唯一分数中点最大化平衡准确率 (TNR + TPR) / 2
        var allUnique = validOk.Concat(validNg).Distinct().OrderBy(v => v).ToArray();
        var candidates = new List<double>(allUnique.Length + 2)
        {
            Math.Clamp(allUnique[0] - 0.005, 0.01, 0.99),
            Math.Clamp(allUnique[^1] + 0.005, 0.01, 0.99)
        };
        for (var i = 0; i < allUnique.Length - 1; i++)
        {
            candidates.Add((allUnique[i] + allUnique[i + 1]) * 0.5);
        }

        var bestThreshold = safeFallback;
        var bestBalancedAcc = -1.0;
        var bestNgRecall = -1.0;
        var bestOkPass = 0.0;
        var bestNgDetect = 0.0;

        foreach (var threshold in candidates)
        {
            var clamped = Math.Clamp(threshold, 0.01, 0.99);
            var okPass = validOk.Count(s => s < clamped) / (double)validOk.Length;
            var ngDetect = validNg.Count(s => s >= clamped) / (double)validNg.Length;
            var balancedAcc = (okPass + ngDetect) * 0.5;

            if (balancedAcc > bestBalancedAcc + 1e-9 ||
                (Math.Abs(balancedAcc - bestBalancedAcc) <= 1e-9 && ngDetect > bestNgRecall + 1e-9))
            {
                bestBalancedAcc = balancedAcc;
                bestNgRecall = ngDetect;
                bestThreshold = clamped;
                bestOkPass = okPass;
                bestNgDetect = ngDetect;
            }
        }

        return new ThresholdRecommendation(
            Math.Round(bestThreshold, 4),
            Math.Round(okMax, 4),
            Math.Round(okMean, 4),
            Math.Round(ngMinScore, 4),
            Math.Round(ngMeanScore, 4),
            Math.Round(bestOkPass, 4),
            Math.Round(bestNgDetect, 4),
            "balanced_accuracy_optimal");
    }

    private static double ComputeStd(double[] values, double mean)
    {
        if (values.Length <= 1) return 0.0;
        var sumSq = 0.0;
        for (var i = 0; i < values.Length; i++)
        {
            var diff = values[i] - mean;
            sumSq += diff * diff;
        }
        return Math.Sqrt(sumSq / values.Length);
    }

    private static double Percentile(double[] sorted, double p)
    {
        if (sorted.Length == 0) return 0.0;
        if (sorted.Length == 1) return sorted[0];
        var index = Math.Clamp(p, 0.0, 1.0) * (sorted.Length - 1);
        var lo = (int)Math.Floor(index);
        var hi = (int)Math.Ceiling(index);
        if (lo == hi) return sorted[lo];
        var frac = index - lo;
        return sorted[lo] + (sorted[hi] - sorted[lo]) * frac;
    }
}
