// OrbFeatureMatchCore.cs
// ORB 特征匹配算子纯托管双精度核心引擎与双端口图像契约提供器（零 OpenCV P/Invoke 依赖）：
// 1. 文化无关严格参数解析（直接读取 Parameter.Value，检测重复参数，CultureInfo.InvariantCulture，关闭 AllowThousands，拒绝 bool 伪造、NaN/±Infinity 与非整数浮点）
// 2. 条件参数物理隔离（EnableCandidateProfile==false 时隔离 CandidateProfile；OriginMode!=Custom 时隔离 OriginX/OriginY）与 ScaleFactor > 1.0 金字塔防退化门禁
// 3. 绕齐次分母防大物理偏移误判的 3x3 单应矩阵验证（齐次分母同号与消隐线裕度门禁、消除中心平移后的 2x2 Schur 补局部雅可比行列式保向非奇异门禁、中心化鞋带面积与四顶点同向凸性校验、double.Hypot 重投影误差）
// 4. 次正规极差防溢出仿射范围量化（16U / 32F / 64F -> 8U）与 OpenCV XY_SHIFT=16（±16384）Liang-Barsky 安全视口裁剪
// 5. Image / Template 双输入端口 28 变体精确图像契约声明（0 Unknown，无隐式 MinMax 描述）

using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum OrbFeatureMatchOriginMode
{
    Center = 0,
    TopLeft = 1,
    Custom = 2
}

internal readonly record struct OrbFeatureMatchPoint2D(double X, double Y)
{
    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y);

    public Position ToPosition() => new(X, Y);
}

internal readonly record struct OrbFeatureMatchLineSegment(int X1, int Y1, int X2, int Y2);

internal readonly record struct OrbFeatureMatchCandidateProfileState(
    string Name,
    bool Enabled,
    bool Applied);

internal sealed record OrbFeatureMatchParameters(
    string TemplatePath,
    int MaxFeatures,
    double ScaleFactor,
    int NLevels,
    int EdgeThreshold,
    bool EnableSymmetryTest,
    int MinMatchCount,
    bool EnableCandidateProfile,
    string CandidateProfile,
    bool CandidateProfileApplied,
    double MatchRatio,
    double RansacThreshold,
    double MinInlierRatio,
    bool AllowCenterOnlyProjection,
    int FastThreshold,
    OrbFeatureMatchOriginMode OriginMode,
    string CanonicalOriginMode,
    double OriginX,
    double OriginY)
{
    public OrbFeatureMatchCandidateProfileState CandidateProfileState =>
        new(CandidateProfile, EnableCandidateProfile, CandidateProfileApplied);
}

internal readonly record struct OrbFeatureMatchHomographyVerificationResult(
    bool VerificationPassed,
    int MatchCount,
    int InlierCount,
    double InlierRatio,
    double MeanReprojectionError,
    double MaxReprojectionError,
    double AreaRatio,
    bool IsQuadrilateralGeometryValid,
    bool CornersValid,
    int CornersInsideCount,
    bool ProjectedCenterInside,
    OrbFeatureMatchPoint2D ProjectedCenter,
    OrbFeatureMatchPoint2D ProjectedReferenceOrigin,
    bool HasValidReferenceProjection,
    IReadOnlyList<OrbFeatureMatchPoint2D> Corners,
    double VerificationScore,
    string FailureReason);

internal static class OrbFeatureMatchCore
{
    public const string DefaultTemplatePath = "";
    public const int DefaultMaxFeatures = 500;
    public const int MinMaxFeatures = 100;
    public const int MaxMaxFeatures = 2000;

    public const double DefaultScaleFactor = 1.2;
    public const double MinScaleFactorMetadata = 1.01;
    public const double ExclusiveMinScaleFactor = 1.0;
    public const double MaxScaleFactor = 2.0;

    public const int DefaultNLevels = 8;
    public const int MinNLevels = 1;
    public const int MaxNLevels = 12;

    public const int DefaultEdgeThreshold = 31;
    public const int MinEdgeThreshold = 3;
    public const int MaxEdgeThreshold = 100;

    public const bool DefaultEnableSymmetryTest = true;

    public const int DefaultMinMatchCount = 10;
    public const int MinMinMatchCount = 3;
    public const int MaxMinMatchCount = 100;

    public const bool DefaultEnableCandidateProfile = false;
    public const string DefaultCandidateProfile = "default";
    public const string ReplaySafeDenseStrictProfile = "replay_safe_dense_strict";

    public const double DefaultMatchRatio = 0.75;
    public const double MinMatchRatio = 0.5;
    public const double MaxMatchRatio = 0.95;

    public const double DefaultRansacThreshold = 5.0;
    public const double MinRansacThreshold = 0.5;
    public const double MaxRansacThreshold = 10.0;

    public const double DefaultMinInlierRatio = 0.25;
    public const double MinMinInlierRatio = 0.1;
    public const double MaxMinInlierRatio = 1.0;

    public const bool DefaultAllowCenterOnlyProjection = false;

    public const int DefaultFastThreshold = 20;
    public const int MinFastThreshold = 1;
    public const int MaxFastThreshold = 100;

    public const string DefaultOriginMode = "Center";
    public const double DefaultOriginCoordinate = 0.0;

    public const int SafeFixedPointDrawLimit = 16_384;

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv32F = "CV_32F";

    public const string FailureCodeDepthUnsupported = "IMAGE_DEPTH_UNSUPPORTED";
    public const string FailureCodeChannelsUnsupported = "IMAGE_CHANNELS_UNSUPPORTED";
    public const string FailureCodeNonFiniteInput = "IMAGE_NONFINITE_INPUT";

    public const string TemplateRuleReasonCode = "ORB_FEATURE_MATCH_TEMPLATE_FROM_PORT_OR_FILE";
    public const string CandidateProfileRuleReasonCode = "ORB_FEATURE_MATCH_CANDIDATE_PROFILE_ONLY_WHEN_ENABLED";
    public const string CustomOriginRuleReasonCode = "ORB_FEATURE_MATCH_CUSTOM_ORIGIN_ONLY";

    private const double MinRelativeHomogeneousDenominator = 1e-6;
    private const double MinAbsoluteHomogeneousDenominator = 1e-18;
    private const double MinLocalJacobianDeterminant = 1e-4;
    private const double MaxLocalJacobianDeterminant = 1e4;
    private const double MinProjectedPolygonAreaPx2 = 1e-3;
    private const double MinProjectedEdgeLengthPx = 1e-3;
    private const double MinCornerSine = 1e-6;
    private const double MinAllowedAreaRatio = 0.1;
    private const double MaxAllowedAreaRatio = 8.0;
    private const double CenterOnlyMaxAreaRatio = 1.5;
    private const double CenterOnlyMaxMeanReprojectionErrorPx = 1.2;
    private const double CenterOnlyMinInlierRatio = 0.75;

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryResolveParametersCore(@operator, enforceBareCandidateProfileInStaticValidation: true, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryResolveParameters(
        Operator @operator,
        out OrbFeatureMatchParameters parameters,
        out string error) =>
        TryResolveParametersCore(@operator, enforceBareCandidateProfileInStaticValidation: false, out parameters, out error);

    private static bool TryResolveParametersCore(
        Operator @operator,
        bool enforceBareCandidateProfileInStaticValidation,
        out OrbFeatureMatchParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = null!;

        if (!TryBuildUniqueParameterMap(@operator, out var paramMap, out error))
        {
            return false;
        }

        // TemplatePath 受 SatisfiedByInputPorts = ["Template"] 豁免：静态校验允许空字符串或尚未落盘路径，仅校验类型合法性。
        if (!TryReadOptionalStringParam(paramMap, "TemplatePath", DefaultTemplatePath, out var templatePath))
        {
            return Fail("TemplatePath must be a string value.", out error);
        }

        if (!TryReadStrictIntParam(paramMap, "MaxFeatures", DefaultMaxFeatures, out var maxFeatures) ||
            maxFeatures < MinMaxFeatures ||
            maxFeatures > MaxMaxFeatures)
        {
            return Fail($"最大特征点必须在 {MinMaxFeatures}-{MaxMaxFeatures} 之间。", out error);
        }

        // ScaleFactor 必须严格 > 1.0（且转 float 后仍严格 > 1.0f）并 <= 2.0，防止 OpenCV ORB log(scaleFactor)==0 金字塔零缩放除零退化。
        if (!TryReadStrictDoubleParam(paramMap, "ScaleFactor", DefaultScaleFactor, out var scaleFactor) ||
            scaleFactor <= ExclusiveMinScaleFactor ||
            (float)scaleFactor <= 1.0f ||
            scaleFactor > MaxScaleFactor)
        {
            return Fail("尺度因子必须严格大于 1.0 且不超过 2.0。", out error);
        }

        if (!TryReadStrictIntParam(paramMap, "NLevels", DefaultNLevels, out var nLevels) ||
            nLevels < MinNLevels ||
            nLevels > MaxNLevels)
        {
            return Fail($"金字塔层数必须在 {MinNLevels}-{MaxNLevels} 之间。", out error);
        }

        if (!TryReadStrictIntParam(paramMap, "EdgeThreshold", DefaultEdgeThreshold, out var edgeThreshold) ||
            edgeThreshold < MinEdgeThreshold ||
            edgeThreshold > MaxEdgeThreshold)
        {
            return Fail($"边缘阈值必须在 {MinEdgeThreshold}-{MaxEdgeThreshold} 之间。", out error);
        }

        if (!TryReadStrictBoolParam(paramMap, "EnableSymmetryTest", DefaultEnableSymmetryTest, out var enableSymmetryTest))
        {
            return Fail("EnableSymmetryTest must be a boolean value.", out error);
        }

        if (!TryReadStrictIntParam(paramMap, "MinMatchCount", DefaultMinMatchCount, out var minMatchCount) ||
            minMatchCount < MinMinMatchCount ||
            minMatchCount > MaxMinMatchCount)
        {
            return Fail($"最小匹配数必须在 {MinMinMatchCount}-{MaxMinMatchCount} 之间。", out error);
        }

        var hasExplicitEnableCandidateProfile = paramMap.ContainsKey("EnableCandidateProfile");
        if (!TryReadStrictBoolParam(paramMap, "EnableCandidateProfile", DefaultEnableCandidateProfile, out var enableCandidateProfile))
        {
            return Fail("EnableCandidateProfile must be a boolean value.", out error);
        }

        var candidateProfile = DefaultCandidateProfile;
        var candidateProfileApplied = false;
        if (enableCandidateProfile)
        {
            if (!TryReadCandidateProfileParam(paramMap, out candidateProfile))
            {
                return Fail($"CandidateProfile must be one of: {DefaultCandidateProfile}, {ReplaySafeDenseStrictProfile}.", out error);
            }
        }
        else if (!hasExplicitEnableCandidateProfile &&
                 enforceBareCandidateProfileInStaticValidation &&
                 paramMap.ContainsKey("CandidateProfile"))
        {
            // 兼容裸构造 Operator 仅传入 CandidateProfile 而未显式配置 EnableCandidateProfile 的静态契约校验，生效值仍保持物理隔离为 default。
            if (!TryReadCandidateProfileParam(paramMap, out _))
            {
                return Fail($"CandidateProfile must be one of: {DefaultCandidateProfile}, {ReplaySafeDenseStrictProfile}.", out error);
            }
        }

        if (!TryReadStrictDoubleParam(paramMap, "MatchRatio", DefaultMatchRatio, out var matchRatio) ||
            matchRatio < MinMatchRatio ||
            matchRatio > MaxMatchRatio)
        {
            return Fail("MatchRatio must be between 0.5 and 0.95.", out error);
        }

        if (!TryReadStrictDoubleParam(paramMap, "RansacThreshold", DefaultRansacThreshold, out var ransacThreshold) ||
            ransacThreshold < MinRansacThreshold ||
            ransacThreshold > MaxRansacThreshold)
        {
            return Fail("RansacThreshold must be between 0.5 and 10.0.", out error);
        }

        if (!TryReadStrictDoubleParam(paramMap, "MinInlierRatio", DefaultMinInlierRatio, out var minInlierRatio) ||
            minInlierRatio < MinMinInlierRatio ||
            minInlierRatio > MaxMinInlierRatio)
        {
            return Fail("MinInlierRatio must be between 0.1 and 1.0.", out error);
        }

        if (!TryReadStrictBoolParam(paramMap, "AllowCenterOnlyProjection", DefaultAllowCenterOnlyProjection, out var allowCenterOnlyProjection))
        {
            return Fail("AllowCenterOnlyProjection must be a boolean value.", out error);
        }

        if (!TryReadStrictIntParam(paramMap, "FastThreshold", DefaultFastThreshold, out var fastThreshold) ||
            fastThreshold < MinFastThreshold ||
            fastThreshold > MaxFastThreshold)
        {
            return Fail("FastThreshold must be between 1 and 100.", out error);
        }

        if (!TryReadOriginModeParam(paramMap, out var originMode, out var canonicalOriginMode))
        {
            return Fail("OriginMode must be Center, TopLeft, or Custom.", out error);
        }

        // 条件参数物理隔离：当 OriginMode != Custom 时绝不读取/校验 OriginX 与 OriginY，固定为 0.0。
        var originX = DefaultOriginCoordinate;
        var originY = DefaultOriginCoordinate;
        if (originMode == OrbFeatureMatchOriginMode.Custom)
        {
            if (!TryReadStrictDoubleParam(paramMap, "OriginX", DefaultOriginCoordinate, out originX))
            {
                return Fail("OriginX must be a finite floating-point value when OriginMode is Custom.", out error);
            }

            if (!TryReadStrictDoubleParam(paramMap, "OriginY", DefaultOriginCoordinate, out originY))
            {
                return Fail("OriginY must be a finite floating-point value when OriginMode is Custom.", out error);
            }
        }

        if (enableCandidateProfile &&
            string.Equals(candidateProfile, ReplaySafeDenseStrictProfile, StringComparison.Ordinal))
        {
            maxFeatures = 2000;
            edgeThreshold = 10;
            minMatchCount = 6;
            matchRatio = 0.70;
            ransacThreshold = 7.0;
            minInlierRatio = 0.25;
            allowCenterOnlyProjection = false;
            fastThreshold = 16;
            candidateProfileApplied = true;
        }

        parameters = new OrbFeatureMatchParameters(
            templatePath,
            maxFeatures,
            scaleFactor,
            nLevels,
            edgeThreshold,
            enableSymmetryTest,
            minMatchCount,
            enableCandidateProfile,
            candidateProfile,
            candidateProfileApplied,
            matchRatio,
            ransacThreshold,
            minInlierRatio,
            allowCenterOnlyProjection,
            fastThreshold,
            originMode,
            canonicalOriginMode,
            originX,
            originY);
        error = string.Empty;
        return true;
    }

    public static bool TryNormalizeCandidateProfile(string? raw, out string normalizedProfile)
    {
        if (!TryExtractEnumToken(raw, out var token))
        {
            normalizedProfile = string.Empty;
            return false;
        }

        if (token.Equals(DefaultCandidateProfile, StringComparison.OrdinalIgnoreCase))
        {
            normalizedProfile = DefaultCandidateProfile;
            return true;
        }

        if (token.Equals(ReplaySafeDenseStrictProfile, StringComparison.OrdinalIgnoreCase))
        {
            normalizedProfile = ReplaySafeDenseStrictProfile;
            return true;
        }

        normalizedProfile = string.Empty;
        return false;
    }

    public static bool TryNormalizeOriginMode(
        string? raw,
        out OrbFeatureMatchOriginMode originMode,
        out string canonicalOriginMode)
    {
        if (!TryExtractEnumToken(raw, out var token))
        {
            originMode = OrbFeatureMatchOriginMode.Center;
            canonicalOriginMode = string.Empty;
            return false;
        }

        if (token.Equals("Center", StringComparison.OrdinalIgnoreCase))
        {
            originMode = OrbFeatureMatchOriginMode.Center;
            canonicalOriginMode = "Center";
            return true;
        }

        if (token.Equals("TopLeft", StringComparison.OrdinalIgnoreCase))
        {
            originMode = OrbFeatureMatchOriginMode.TopLeft;
            canonicalOriginMode = "TopLeft";
            return true;
        }

        if (token.Equals("Custom", StringComparison.OrdinalIgnoreCase))
        {
            originMode = OrbFeatureMatchOriginMode.Custom;
            canonicalOriginMode = "Custom";
            return true;
        }

        originMode = OrbFeatureMatchOriginMode.Center;
        canonicalOriginMode = string.Empty;
        return false;
    }

    public static OrbFeatureMatchPoint2D ResolveReferenceOrigin(
        OrbFeatureMatchParameters parameters,
        int templateWidth,
        int templateHeight)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        if (templateWidth <= 0 || templateHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(templateWidth), "Template dimensions must be positive.");
        }

        return parameters.OriginMode switch
        {
            OrbFeatureMatchOriginMode.TopLeft => new OrbFeatureMatchPoint2D(0.0, 0.0),
            OrbFeatureMatchOriginMode.Custom => new OrbFeatureMatchPoint2D(parameters.OriginX, parameters.OriginY),
            _ => new OrbFeatureMatchPoint2D(templateWidth / 2.0, templateHeight / 2.0)
        };
    }

    public static bool TryValidateImageLayout(
        string depthName,
        int channels,
        int width,
        int height,
        string portName,
        out string failureCode,
        out string error)
    {
        if (width <= 0 || height <= 0)
        {
            failureCode = "IMAGE_EMPTY";
            error = $"Input port '{portName}' image dimensions must be positive.";
            return false;
        }

        var depthAllowed = string.Equals(depthName, DepthCv8U, StringComparison.Ordinal) ||
                           string.Equals(depthName, DepthCv16U, StringComparison.Ordinal) ||
                           string.Equals(depthName, DepthCv32F, StringComparison.Ordinal);

        if (channels == 2 || channels is < 1 or > 4)
        {
            failureCode = depthAllowed ? FailureCodeChannelsUnsupported : FailureCodeDepthUnsupported;
            error = $"{failureCode}: OperatorType={OperatorType.OrbFeatureMatch}; InputPort={portName}; Depth={depthName}; Channels={channels}.";
            return false;
        }

        if (!depthAllowed)
        {
            failureCode = FailureCodeDepthUnsupported;
            error = $"{failureCode}: OperatorType={OperatorType.OrbFeatureMatch}; InputPort={portName}; Depth={depthName}; Channels={channels}.";
            return false;
        }

        failureCode = string.Empty;
        error = string.Empty;
        return true;
    }

    public static void Quantize16UTo8U(ReadOnlySpan<ushort> source, Span<byte> destination)
    {
        if (destination.Length < source.Length)
        {
            throw new ArgumentException("Destination buffer is smaller than source buffer.", nameof(destination));
        }

        if (source.IsEmpty)
        {
            return;
        }

        ushort minVal = ushort.MaxValue;
        ushort maxVal = ushort.MinValue;
        for (var i = 0; i < source.Length; i++)
        {
            var v = source[i];
            if (v < minVal) minVal = v;
            if (v > maxVal) maxVal = v;
        }

        if (maxVal <= minVal)
        {
            // 零极差平坦图：全部置 0（与 ConvertSingleChannelToByte 平坦退化语义保持一致，避免伪边缘噪声）。
            destination[..source.Length].Clear();
            return;
        }

        var range = (double)(maxVal - minVal);
        var scale = 255.0 / range;
        for (var i = 0; i < source.Length; i++)
        {
            var normalized = (source[i] - minVal) * scale;
            destination[i] = SaturateToByte(normalized);
        }
    }

    public static bool TryQuantize32FTo8U(
        ReadOnlySpan<float> source,
        Span<byte> destination,
        out string error)
    {
        if (destination.Length < source.Length)
        {
            throw new ArgumentException("Destination buffer is smaller than source buffer.", nameof(destination));
        }

        if (source.IsEmpty)
        {
            error = string.Empty;
            return true;
        }

        var minVal = double.PositiveInfinity;
        var maxVal = double.NegativeInfinity;
        for (var i = 0; i < source.Length; i++)
        {
            var v = source[i];
            if (!float.IsFinite(v))
            {
                destination[..source.Length].Clear();
                error = $"{FailureCodeNonFiniteInput}: Floating-point image contains NaN or Infinity at pixel index {i}.";
                return false;
            }

            double dv = v;
            if (dv < minVal) minVal = dv;
            if (dv > maxVal) maxVal = dv;
        }

        QuantizeFiniteSpanCore(source, minVal, maxVal, destination);
        error = string.Empty;
        return true;
    }

    public static bool TryQuantize64FTo8U(
        ReadOnlySpan<double> source,
        Span<byte> destination,
        out string error)
    {
        if (destination.Length < source.Length)
        {
            throw new ArgumentException("Destination buffer is smaller than source buffer.", nameof(destination));
        }

        if (source.IsEmpty)
        {
            error = string.Empty;
            return true;
        }

        var minVal = double.PositiveInfinity;
        var maxVal = double.NegativeInfinity;
        for (var i = 0; i < source.Length; i++)
        {
            var v = source[i];
            if (!double.IsFinite(v))
            {
                destination[..source.Length].Clear();
                error = $"{FailureCodeNonFiniteInput}: Floating-point image contains NaN or Infinity at pixel index {i}.";
                return false;
            }

            if (v < minVal) minVal = v;
            if (v > maxVal) maxVal = v;
        }

        var range = maxVal - minVal;
        if (range <= 0.0)
        {
            destination[..source.Length].Clear();
            error = string.Empty;
            return true;
        }

        // 防次正规极小极差（如 [1e-310, 1.5e-310, 2e-310]）下 scale = 255 / range 上溢 +Infinity 导致 0 * Infinity = NaN，
        // 以及异号超大量程（[-1e308, 1e308]）下 range 上溢 +Infinity 的双精度退化。
        if (!double.IsFinite(range))
        {
            var halfMin = minVal * 0.5;
            var halfRange = (maxVal * 0.5) - halfMin;
            for (var i = 0; i < source.Length; i++)
            {
                var t = Math.Clamp(((source[i] * 0.5) - halfMin) / halfRange, 0.0, 1.0);
                destination[i] = SaturateToByte(t * 255.0);
            }

            error = string.Empty;
            return true;
        }

        var scale = 255.0 / range;
        var useDirectScale = double.IsNormal(scale) && double.IsFinite(range * scale);
        for (var i = 0; i < source.Length; i++)
        {
            double mapped;
            if (useDirectScale)
            {
                mapped = (source[i] - minVal) * scale;
            }
            else
            {
                var t = Math.Clamp((source[i] - minVal) / range, 0.0, 1.0);
                mapped = t * 255.0;
            }

            destination[i] = SaturateToByte(mapped);
        }

        error = string.Empty;
        return true;
    }

    private static void QuantizeFiniteSpanCore(
        ReadOnlySpan<float> source,
        double minVal,
        double maxVal,
        Span<byte> destination)
    {
        var range = maxVal - minVal;
        if (range <= 0.0)
        {
            destination[..source.Length].Clear();
            return;
        }

        var scale = 255.0 / range;
        var useDirectScale = double.IsNormal(scale) && double.IsFinite(range * scale);
        for (var i = 0; i < source.Length; i++)
        {
            double dv = source[i];
            double mapped;
            if (useDirectScale)
            {
                mapped = (dv - minVal) * scale;
            }
            else
            {
                var t = Math.Clamp((dv - minVal) / range, 0.0, 1.0);
                mapped = t * 255.0;
            }

            destination[i] = SaturateToByte(mapped);
        }
    }

    private static byte SaturateToByte(double value)
    {
        if (!double.IsFinite(value) || value <= 0.0)
        {
            return 0;
        }

        if (value >= 255.0)
        {
            return 255;
        }

        var rounded = Math.Round(value, MidpointRounding.AwayFromZero);
        return (byte)Math.Clamp((int)rounded, 0, 255);
    }

    public static int[] SelectTopFeatureIndices(
        ReadOnlySpan<float> responses,
        ReadOnlySpan<float> xs,
        ReadOnlySpan<float> ys,
        int maxFeatures)
    {
        if (maxFeatures <= 0 || responses.IsEmpty)
        {
            return Array.Empty<int>();
        }

        if (xs.Length != responses.Length || ys.Length != responses.Length)
        {
            throw new ArgumentException("Keypoint coordinate arrays must match response array length.");
        }

        if (responses.Length <= maxFeatures)
        {
            var identity = new int[responses.Length];
            for (var i = 0; i < identity.Length; i++)
            {
                identity[i] = i;
            }

            return identity;
        }

        var indices = new int[responses.Length];
        for (var i = 0; i < indices.Length; i++)
        {
            indices[i] = i;
        }

        var respArray = responses.ToArray();
        var xArray = xs.ToArray();
        var yArray = ys.ToArray();
        Array.Sort(indices, (a, b) =>
        {
            var cmp = respArray[b].CompareTo(respArray[a]);
            if (cmp != 0) return cmp;
            cmp = yArray[a].CompareTo(yArray[b]);
            if (cmp != 0) return cmp;
            cmp = xArray[a].CompareTo(xArray[b]);
            if (cmp != 0) return cmp;
            return a.CompareTo(b);
        });

        var selected = new int[maxFeatures];
        Array.Copy(indices, selected, maxFeatures);
        return selected;
    }

    public static string BuildTemplateCacheKey(
        string fileMetadataKey,
        ReadOnlySpan<byte> fileBytes,
        int maxFeatures,
        double scaleFactor,
        int nLevels,
        int edgeThreshold,
        int fastThreshold)
    {
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(fileBytes, hash);
        var contentHash = Convert.ToHexString(hash);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"ORB|{fileMetadataKey}|{contentHash}|{maxFeatures}|{scaleFactor:R}|{nLevels}|{edgeThreshold}|{fastThreshold}");
    }

    public static OrbFeatureMatchHomographyVerificationResult CreateInsufficientCorrespondencesResult(int matchCount) =>
        new(
            VerificationPassed: false,
            MatchCount: Math.Max(0, matchCount),
            InlierCount: 0,
            InlierRatio: 0.0,
            MeanReprojectionError: 0.0,
            MaxReprojectionError: 0.0,
            AreaRatio: 0.0,
            IsQuadrilateralGeometryValid: false,
            CornersValid: false,
            CornersInsideCount: 0,
            ProjectedCenterInside: false,
            ProjectedCenter: new OrbFeatureMatchPoint2D(0.0, 0.0),
            ProjectedReferenceOrigin: new OrbFeatureMatchPoint2D(0.0, 0.0),
            HasValidReferenceProjection: false,
            Corners: Array.Empty<OrbFeatureMatchPoint2D>(),
            VerificationScore: 0.0,
            FailureReason: "At least four point correspondences are required.");

    public static OrbFeatureMatchHomographyVerificationResult CreateEstimationFailedResult(int matchCount) =>
        new(
            VerificationPassed: false,
            MatchCount: Math.Max(0, matchCount),
            InlierCount: 0,
            InlierRatio: 0.0,
            MeanReprojectionError: 0.0,
            MaxReprojectionError: 0.0,
            AreaRatio: 0.0,
            IsQuadrilateralGeometryValid: false,
            CornersValid: false,
            CornersInsideCount: 0,
            ProjectedCenterInside: false,
            ProjectedCenter: new OrbFeatureMatchPoint2D(0.0, 0.0),
            ProjectedReferenceOrigin: new OrbFeatureMatchPoint2D(0.0, 0.0),
            HasValidReferenceProjection: false,
            Corners: Array.Empty<OrbFeatureMatchPoint2D>(),
            VerificationScore: 0.0,
            FailureReason: "Homography estimation failed.");

    public static OrbFeatureMatchHomographyVerificationResult VerifyHomography(
        double[,]? homography,
        IReadOnlyList<OrbFeatureMatchPoint2D> templatePoints,
        IReadOnlyList<OrbFeatureMatchPoint2D> scenePoints,
        IReadOnlyList<bool> inlierFlags,
        int templateWidth,
        int templateHeight,
        int searchWidth,
        int searchHeight,
        OrbFeatureMatchPoint2D referenceOrigin,
        double ransacThreshold,
        int minMatchCount,
        int minInliers,
        double minInlierRatio,
        bool allowCenterOnlyProjection)
    {
        ArgumentNullException.ThrowIfNull(templatePoints);
        ArgumentNullException.ThrowIfNull(scenePoints);
        ArgumentNullException.ThrowIfNull(inlierFlags);

        var matchCount = templatePoints.Count;
        if (matchCount != scenePoints.Count || matchCount != inlierFlags.Count || matchCount < 4)
        {
            return CreateInsufficientCorrespondencesResult(matchCount);
        }

        if (homography is null ||
            homography.GetLength(0) != 3 ||
            homography.GetLength(1) != 3 ||
            templateWidth <= 0 ||
            templateHeight <= 0 ||
            searchWidth <= 0 ||
            searchHeight <= 0 ||
            !referenceOrigin.IsFinite ||
            !double.IsFinite(ransacThreshold) ||
            ransacThreshold <= 0.0)
        {
            return CreateEstimationFailedResult(matchCount);
        }

        var h00 = homography[0, 0];
        var h01 = homography[0, 1];
        var h02 = homography[0, 2];
        var h10 = homography[1, 0];
        var h11 = homography[1, 1];
        var h12 = homography[1, 2];
        var h20 = homography[2, 0];
        var h21 = homography[2, 1];
        var h22 = homography[2, 2];

        if (!double.IsFinite(h00) || !double.IsFinite(h01) || !double.IsFinite(h02) ||
            !double.IsFinite(h10) || !double.IsFinite(h11) || !double.IsFinite(h12) ||
            !double.IsFinite(h20) || !double.IsFinite(h21) || !double.IsFinite(h22))
        {
            return CreateEstimationFailedResult(matchCount);
        }

        // 1. 齐次分母尺度基准与消隐线防翻转门禁（覆盖模板四角、中心与参考点）
        var denomScale = Math.Max(
            Math.Max(Math.Abs(h20) * templateWidth, Math.Abs(h21) * templateHeight),
            Math.Abs(h22));
        if (!double.IsFinite(denomScale) || denomScale <= MinAbsoluteHomogeneousDenominator)
        {
            return CreateEstimationFailedResult(matchCount);
        }

        var minAllowedAbsW = Math.Max(MinAbsoluteHomogeneousDenominator, denomScale * MinRelativeHomogeneousDenominator);
        var centerTemplate = new OrbFeatureMatchPoint2D(templateWidth / 2.0, templateHeight / 2.0);
        if (!TryProjectRaw(h00, h01, h02, h10, h11, h12, h20, h21, h22, centerTemplate.X, centerTemplate.Y, minAllowedAbsW, out var projectedCenter, out var centerW))
        {
            return CreateInvalidQuadrilateralFailureAfterInliers(
                h00, h01, h02, h10, h11, h12, h20, h21, h22,
                templatePoints, scenePoints, inlierFlags, minAllowedAbsW, 0,
                ransacThreshold, minMatchCount, minInliers, minInlierRatio);
        }

        var wSign = Math.Sign(centerW);

        // 2. 计算内点双精度重投影误差（double.Hypot 防大坐标差平方上溢；若内点跨越消隐线或非有限则几何无效）
        var inlierCount = 0;
        var reprojectionSum = 0.0;
        var maxReprojectionError = 0.0;
        var hasInvalidInlierProjection = false;

        for (var i = 0; i < matchCount; i++)
        {
            var tpl = templatePoints[i];
            var scn = scenePoints[i];
            if (!tpl.IsFinite || !scn.IsFinite)
            {
                return CreateEstimationFailedResult(matchCount);
            }

            if (!inlierFlags[i])
            {
                continue;
            }

            inlierCount++;
            if (!TryProjectRaw(h00, h01, h02, h10, h11, h12, h20, h21, h22, tpl.X, tpl.Y, MinAbsoluteHomogeneousDenominator, out var projPt, out var inlierW) ||
                Math.Sign(inlierW) != wSign)
            {
                hasInvalidInlierProjection = true;
                continue;
            }

            var err = double.Hypot(projPt.X - scn.X, projPt.Y - scn.Y);
            if (!double.IsFinite(err))
            {
                hasInvalidInlierProjection = true;
                continue;
            }

            reprojectionSum += err;
            if (err > maxReprojectionError)
            {
                maxReprojectionError = err;
            }
        }

        var inlierRatio = inlierCount / (double)matchCount;
        var hasValidInlierErrors = inlierCount > 0 && !hasInvalidInlierProjection && double.IsFinite(reprojectionSum);
        var meanReprojectionError = hasValidInlierErrors ? (reprojectionSum / inlierCount) : 0.0;
        if (!hasValidInlierErrors)
        {
            maxReprojectionError = 0.0;
        }

        // 3. 模板四角投影、同号齐次分母校验与绕齐次分母消除中心平移后的 2x2 Schur 补局部雅可比行列式校验
        Span<OrbFeatureMatchPoint2D> templateCorners =
        [
            new OrbFeatureMatchPoint2D(0.0, 0.0),
            new OrbFeatureMatchPoint2D(templateWidth, 0.0),
            new OrbFeatureMatchPoint2D(templateWidth, templateHeight),
            new OrbFeatureMatchPoint2D(0.0, templateHeight)
        ];

        var projectedCorners = new OrbFeatureMatchPoint2D[4];
        var allCornersProjectedSameHalfSpace = true;

        // 平移消除：令场景坐标减去投影中心 (projectedCenter.X, projectedCenter.Y)，
        // 使得局部分子 u~ = h~00*x + h~01*y + h~02 与大物理平移（如 (5000, 5000) 或 (50000, 50000)）彻底解耦！
        var sh00 = h00 - (projectedCenter.X * h20);
        var sh01 = h01 - (projectedCenter.X * h21);
        var sh02 = h02 - (projectedCenter.X * h22);
        var sh10 = h10 - (projectedCenter.Y * h20);
        var sh11 = h11 - (projectedCenter.Y * h21);
        var sh12 = h12 - (projectedCenter.Y * h22);

        var jacobianValid = IsLocalSchurJacobianValid(
            sh00, sh01, sh02, sh10, sh11, sh12, h20, h21, h22,
            centerTemplate.X, centerTemplate.Y, centerW);

        for (var i = 0; i < 4; i++)
        {
            var tc = templateCorners[i];
            if (!TryProjectRaw(h00, h01, h02, h10, h11, h12, h20, h21, h22, tc.X, tc.Y, minAllowedAbsW, out var pc, out var cornerW) ||
                Math.Sign(cornerW) != wSign)
            {
                allCornersProjectedSameHalfSpace = false;
                projectedCorners[i] = new OrbFeatureMatchPoint2D(0.0, 0.0);
                continue;
            }

            projectedCorners[i] = pc;
            if (jacobianValid &&
                !IsLocalSchurJacobianValid(sh00, sh01, sh02, sh10, sh11, sh12, h20, h21, h22, tc.X, tc.Y, cornerW))
            {
                jacobianValid = false;
            }
        }

        // 参考原点（Center / TopLeft / Custom）同样不得跨越消隐线或非有限
        var referenceOriginScale = Math.Max(
            denomScale,
            Math.Max(Math.Abs(h20 * referenceOrigin.X), Math.Abs(h21 * referenceOrigin.Y)));
        var minOriginAbsW = Math.Max(MinAbsoluteHomogeneousDenominator, referenceOriginScale * MinRelativeHomogeneousDenominator);
        var hasValidReferenceProjection =
            TryProjectRaw(h00, h01, h02, h10, h11, h12, h20, h21, h22, referenceOrigin.X, referenceOrigin.Y, minOriginAbsW, out var projectedReferenceOrigin, out var originW) &&
            Math.Sign(originW) == wSign;
        if (!hasValidReferenceProjection)
        {
            projectedReferenceOrigin = new OrbFeatureMatchPoint2D(0.0, 0.0);
        }

        var projectedCenterInside = IsPointInsideSearchBounds(projectedCenter, searchWidth, searchHeight);
        var cornersInsideCount = 0;
        if (allCornersProjectedSameHalfSpace)
        {
            for (var i = 0; i < 4; i++)
            {
                if (IsPointInsideSearchBounds(projectedCorners[i], searchWidth, searchHeight))
                {
                    cornersInsideCount++;
                }
            }
        }

        // 4. 中心化双精度鞋带公式面积与保向四顶点严格正叉积凸性校验
        var areaRatio = 0.0;
        var quadGeometryValid = false;
        if (allCornersProjectedSameHalfSpace &&
            jacobianValid &&
            hasValidReferenceProjection &&
            TryEvaluateOrientationPreservingConvexQuad(projectedCorners, templateWidth, templateHeight, out areaRatio))
        {
            quadGeometryValid = true;
        }

        var cornersValidInViewport = quadGeometryValid &&
                                     (cornersInsideCount >= 3 || (cornersInsideCount >= 2 && projectedCenterInside));

        var centerOnlyAccepted = allowCenterOnlyProjection &&
                                 quadGeometryValid &&
                                 projectedCenterInside &&
                                 hasValidInlierErrors &&
                                 inlierRatio >= CenterOnlyMinInlierRatio &&
                                 (areaRatio <= CenterOnlyMaxAreaRatio || meanReprojectionError <= CenterOnlyMaxMeanReprojectionErrorPx);

        var effectiveCornersValid = cornersValidInViewport || centerOnlyAccepted;
        var maxMeanReprojectionError = Math.Max(1.0, ransacThreshold * 1.35);
        var maxPeakReprojectionError = Math.Max(2.0, ransacThreshold * 2.5);

        string failureReason;
        if (matchCount < minMatchCount)
        {
            failureReason = string.Create(CultureInfo.InvariantCulture, $"Insufficient feature matches ({matchCount} < {minMatchCount}).");
        }
        else if (inlierCount < minInliers)
        {
            failureReason = string.Create(CultureInfo.InvariantCulture, $"Insufficient inliers ({inlierCount} < {minInliers}).");
        }
        else if (inlierRatio < minInlierRatio)
        {
            failureReason = string.Create(CultureInfo.InvariantCulture, $"Inlier ratio too low ({inlierRatio:F2} < {minInlierRatio:F2}).");
        }
        else if (!hasValidInlierErrors)
        {
            failureReason = "Projected quadrilateral is invalid.";
        }
        else if (meanReprojectionError > maxMeanReprojectionError || maxReprojectionError > maxPeakReprojectionError)
        {
            failureReason = string.Create(
                CultureInfo.InvariantCulture,
                $"Reprojection error too large (mean={meanReprojectionError:F2}px, max={maxReprojectionError:F2}px).");
        }
        else if (!effectiveCornersValid)
        {
            failureReason = "Projected quadrilateral is invalid.";
        }
        else
        {
            failureReason = string.Empty;
        }

        var verificationPassed = failureReason.Length == 0;
        var verificationScore = ComputeVerificationScore(
            effectiveCornersValid && hasValidInlierErrors,
            inlierCount,
            inlierRatio,
            meanReprojectionError,
            areaRatio,
            ransacThreshold);

        return new OrbFeatureMatchHomographyVerificationResult(
            VerificationPassed: verificationPassed,
            MatchCount: matchCount,
            InlierCount: inlierCount,
            InlierRatio: EnsureFiniteOrZero(inlierRatio),
            MeanReprojectionError: EnsureFiniteOrZero(meanReprojectionError),
            MaxReprojectionError: EnsureFiniteOrZero(maxReprojectionError),
            AreaRatio: EnsureFiniteOrZero(areaRatio),
            IsQuadrilateralGeometryValid: quadGeometryValid,
            CornersValid: effectiveCornersValid,
            CornersInsideCount: cornersInsideCount,
            ProjectedCenterInside: projectedCenterInside,
            ProjectedCenter: projectedCenter,
            ProjectedReferenceOrigin: verificationPassed ? projectedReferenceOrigin : new OrbFeatureMatchPoint2D(0.0, 0.0),
            HasValidReferenceProjection: verificationPassed && hasValidReferenceProjection,
            Corners: verificationPassed ? projectedCorners : Array.Empty<OrbFeatureMatchPoint2D>(),
            VerificationScore: EnsureFiniteOrZero(verificationScore),
            FailureReason: failureReason);
    }

    public static double ComputeVerificationScore(
        bool cornersValid,
        int inlierCount,
        double inlierRatio,
        double meanReprojectionError,
        double areaRatio,
        double ransacThreshold)
    {
        if (!cornersValid ||
            inlierCount <= 0 ||
            !double.IsFinite(inlierRatio) ||
            !double.IsFinite(meanReprojectionError) ||
            !double.IsFinite(areaRatio) ||
            !double.IsFinite(ransacThreshold))
        {
            return 0.0;
        }

        var inlierScore = Math.Clamp(inlierRatio, 0.0, 1.0);
        var reprojectionPenalty = Math.Clamp(meanReprojectionError / Math.Max(1.0, ransacThreshold * 1.35), 0.0, 1.0);
        var reprojectionScore = 1.0 - reprojectionPenalty;
        var areaScore = areaRatio switch
        {
            < 0.25 => Math.Max(0.0, areaRatio / 0.25),
            > 4.0 => Math.Max(0.0, 1.0 - ((areaRatio - 4.0) / 4.0)),
            _ => 1.0
        };

        var score = (inlierScore * 0.55) + (reprojectionScore * 0.35) + (areaScore * 0.10);
        return double.IsFinite(score) ? Math.Clamp(score, 0.0, 1.0) : 0.0;
    }

    public static bool TryProjectPoint(
        double[,]? homography,
        double x,
        double y,
        out OrbFeatureMatchPoint2D projected)
    {
        projected = new OrbFeatureMatchPoint2D(0.0, 0.0);
        if (homography is null ||
            homography.GetLength(0) != 3 ||
            homography.GetLength(1) != 3 ||
            !double.IsFinite(x) ||
            !double.IsFinite(y))
        {
            return false;
        }

        var h00 = homography[0, 0];
        var h01 = homography[0, 1];
        var h02 = homography[0, 2];
        var h10 = homography[1, 0];
        var h11 = homography[1, 1];
        var h12 = homography[1, 2];
        var h20 = homography[2, 0];
        var h21 = homography[2, 1];
        var h22 = homography[2, 2];

        if (!double.IsFinite(h00) || !double.IsFinite(h01) || !double.IsFinite(h02) ||
            !double.IsFinite(h10) || !double.IsFinite(h11) || !double.IsFinite(h12) ||
            !double.IsFinite(h20) || !double.IsFinite(h21) || !double.IsFinite(h22))
        {
            return false;
        }

        var scale = Math.Max(Math.Max(Math.Abs(h20 * x), Math.Abs(h21 * y)), Math.Abs(h22));
        if (!double.IsFinite(scale) || scale <= MinAbsoluteHomogeneousDenominator)
        {
            return false;
        }

        var minAbsW = Math.Max(MinAbsoluteHomogeneousDenominator, scale * MinRelativeHomogeneousDenominator);
        return TryProjectRaw(h00, h01, h02, h10, h11, h12, h20, h21, h22, x, y, minAbsW, out projected, out _);
    }

    /// <summary>
    /// 使用 Liang-Barsky 参数化裁剪将任意双精度线段安全裁剪至 [-limit, limit] 视口，
    /// 彻底避免 OpenCV Line 内部 XY_SHIFT=16 定点坐标溢出回绕。
    /// </summary>
    public static bool TryClipSegmentToSafeViewport(
        OrbFeatureMatchPoint2D p1,
        OrbFeatureMatchPoint2D p2,
        out OrbFeatureMatchLineSegment clippedSegment,
        int limit = SafeFixedPointDrawLimit) =>
        TryClipSegmentToViewport(p1, p2, -limit, -limit, limit, limit, out clippedSegment);

    public static bool TryClipSegmentToViewport(
        OrbFeatureMatchPoint2D p1,
        OrbFeatureMatchPoint2D p2,
        int minX,
        int minY,
        int maxX,
        int maxY,
        out OrbFeatureMatchLineSegment clippedSegment)
    {
        clippedSegment = default;
        if (!p1.IsFinite || !p2.IsFinite || minX > maxX || minY > maxY)
        {
            return false;
        }

        var dx = p2.X - p1.X;
        var dy = p2.Y - p1.Y;
        if (!double.IsFinite(dx) || !double.IsFinite(dy))
        {
            return false;
        }

        var u1 = 0.0;
        var u2 = 1.0;

        if (!ClipLiangBarskyTest(-dx, p1.X - minX, ref u1, ref u2) ||
            !ClipLiangBarskyTest(dx, maxX - p1.X, ref u1, ref u2) ||
            !ClipLiangBarskyTest(-dy, p1.Y - minY, ref u1, ref u2) ||
            !ClipLiangBarskyTest(dy, maxY - p1.Y, ref u1, ref u2))
        {
            return false;
        }

        var cx1 = p1.X + (u1 * dx);
        var cy1 = p1.Y + (u1 * dy);
        var cx2 = p1.X + (u2 * dx);
        var cy2 = p1.Y + (u2 * dy);
        if (!double.IsFinite(cx1) || !double.IsFinite(cy1) || !double.IsFinite(cx2) || !double.IsFinite(cy2))
        {
            return false;
        }

        clippedSegment = new OrbFeatureMatchLineSegment(
            ClampRoundedToInt(cx1, minX, maxX),
            ClampRoundedToInt(cy1, minY, maxY),
            ClampRoundedToInt(cx2, minX, maxX),
            ClampRoundedToInt(cy2, minY, maxY));
        return true;
    }

    public static IReadOnlyList<OrbFeatureMatchLineSegment> ClipQuadrilateralForDrawing(
        IReadOnlyList<OrbFeatureMatchPoint2D> corners,
        int limit = SafeFixedPointDrawLimit)
    {
        if (corners is not { Count: 4 } || limit <= 0)
        {
            return Array.Empty<OrbFeatureMatchLineSegment>();
        }

        var segments = new List<OrbFeatureMatchLineSegment>(4);
        for (var i = 0; i < 4; i++)
        {
            if (TryClipSegmentToSafeViewport(corners[i], corners[(i + 1) % 4], out var seg, limit))
            {
                segments.Add(seg);
            }
        }

        return segments;
    }

    public static bool TryClipMarkerPointToSafeViewport(
        OrbFeatureMatchPoint2D point,
        int markerSize,
        out int drawX,
        out int drawY,
        int limit = SafeFixedPointDrawLimit)
    {
        drawX = 0;
        drawY = 0;
        if (!point.IsFinite || limit <= 0)
        {
            return false;
        }

        var margin = Math.Max(0, (Math.Max(0, markerSize) + 1) / 2);
        var safeBound = limit - margin;
        if (safeBound <= 0)
        {
            return false;
        }

        if (point.X < -safeBound || point.X > safeBound || point.Y < -safeBound || point.Y > safeBound)
        {
            return false;
        }

        drawX = ClampRoundedToInt(point.X, -safeBound, safeBound);
        drawY = ClampRoundedToInt(point.Y, -safeBound, safeBound);
        return true;
    }

    public static string SanitizeAsciiOverlayText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        foreach (var ch in text)
        {
            if (ch is < (char)0x20 or > (char)0x7E)
            {
                return "See FailureReason";
            }
        }

        return text;
    }

    private static OrbFeatureMatchHomographyVerificationResult CreateInvalidQuadrilateralFailureAfterInliers(
        double h00, double h01, double h02,
        double h10, double h11, double h12,
        double h20, double h21, double h22,
        IReadOnlyList<OrbFeatureMatchPoint2D> templatePoints,
        IReadOnlyList<OrbFeatureMatchPoint2D> scenePoints,
        IReadOnlyList<bool> inlierFlags,
        double minAllowedAbsW,
        int expectedSign,
        double ransacThreshold,
        int minMatchCount,
        int minInliers,
        double minInlierRatio)
    {
        var matchCount = templatePoints.Count;
        var inlierCount = 0;
        for (var i = 0; i < matchCount; i++)
        {
            if (!templatePoints[i].IsFinite || !scenePoints[i].IsFinite)
            {
                return CreateEstimationFailedResult(matchCount);
            }

            if (inlierFlags[i])
            {
                inlierCount++;
            }
        }

        var inlierRatio = inlierCount / (double)matchCount;
        string failureReason;
        if (matchCount < minMatchCount)
        {
            failureReason = string.Create(CultureInfo.InvariantCulture, $"Insufficient feature matches ({matchCount} < {minMatchCount}).");
        }
        else if (inlierCount < minInliers)
        {
            failureReason = string.Create(CultureInfo.InvariantCulture, $"Insufficient inliers ({inlierCount} < {minInliers}).");
        }
        else if (inlierRatio < minInlierRatio)
        {
            failureReason = string.Create(CultureInfo.InvariantCulture, $"Inlier ratio too low ({inlierRatio:F2} < {minInlierRatio:F2}).");
        }
        else
        {
            failureReason = "Projected quadrilateral is invalid.";
        }

        _ = h00; _ = h01; _ = h02;
        _ = h10; _ = h11; _ = h12;
        _ = h20; _ = h21; _ = h22;
        _ = minAllowedAbsW; _ = expectedSign; _ = ransacThreshold;

        return new OrbFeatureMatchHomographyVerificationResult(
            VerificationPassed: false,
            MatchCount: matchCount,
            InlierCount: inlierCount,
            InlierRatio: EnsureFiniteOrZero(inlierRatio),
            MeanReprojectionError: 0.0,
            MaxReprojectionError: 0.0,
            AreaRatio: 0.0,
            IsQuadrilateralGeometryValid: false,
            CornersValid: false,
            CornersInsideCount: 0,
            ProjectedCenterInside: false,
            ProjectedCenter: new OrbFeatureMatchPoint2D(0.0, 0.0),
            ProjectedReferenceOrigin: new OrbFeatureMatchPoint2D(0.0, 0.0),
            HasValidReferenceProjection: false,
            Corners: Array.Empty<OrbFeatureMatchPoint2D>(),
            VerificationScore: 0.0,
            FailureReason: failureReason);
    }

    private static bool TryProjectRaw(
        double h00, double h01, double h02,
        double h10, double h11, double h12,
        double h20, double h21, double h22,
        double x,
        double y,
        double minAbsW,
        out OrbFeatureMatchPoint2D projected,
        out double w)
    {
        projected = new OrbFeatureMatchPoint2D(0.0, 0.0);
        w = (h20 * x) + (h21 * y) + h22;
        if (!double.IsFinite(w) || Math.Abs(w) < minAbsW)
        {
            return false;
        }

        var u = (h00 * x) + (h01 * y) + h02;
        var v = (h10 * x) + (h11 * y) + h12;
        var px = u / w;
        var py = v / w;
        if (!double.IsFinite(px) || !double.IsFinite(py))
        {
            return false;
        }

        projected = new OrbFeatureMatchPoint2D(px, py);
        return true;
    }

    /// <summary>
    /// 在已消除投影中心物理偏移的局部齐次矩阵上，绕齐次分母 w 计算 2x2 Schur 补局部透视雅可比行列式。
    /// 该行列式对象素平移 (Tx, Ty) 与任意非零齐次缩放因子完全不变，可精确拒绝奇异坍缩与镜像反射（detJ &lt;= 0），
    /// 同时绝不会对 (5000, 5000) 乃至 (50000, 50000) 的大物理偏移场景产生误判。
    /// </summary>
    private static bool IsLocalSchurJacobianValid(
        double sh00, double sh01, double sh02,
        double sh10, double sh11, double sh12,
        double h20, double h21, double h22,
        double x,
        double y,
        double w)
    {
        _ = h22;
        if (!double.IsFinite(w) || w == 0.0)
        {
            return false;
        }

        var localDx = ((sh00 * x) + (sh01 * y) + sh02) / w;
        var localDy = ((sh10 * x) + (sh11 * y) + sh12) / w;
        if (!double.IsFinite(localDx) || !double.IsFinite(localDy))
        {
            return false;
        }

        var j00 = (sh00 / w) - ((h20 / w) * localDx);
        var j01 = (sh01 / w) - ((h21 / w) * localDx);
        var j10 = (sh10 / w) - ((h20 / w) * localDy);
        var j11 = (sh11 / w) - ((h21 / w) * localDy);
        var detJ = (j00 * j11) - (j01 * j10);

        return double.IsFinite(detJ) &&
               detJ > MinLocalJacobianDeterminant &&
               detJ < MaxLocalJacobianDeterminant;
    }

    private static bool TryEvaluateOrientationPreservingConvexQuad(
        OrbFeatureMatchPoint2D[] corners,
        int templateWidth,
        int templateHeight,
        out double areaRatio)
    {
        areaRatio = 0.0;
        if (corners.Length != 4 || templateWidth <= 0 || templateHeight <= 0)
        {
            return false;
        }

        // 先减四顶点质心消除大全局坐标，防止鞋带公式叉积相减发生灾难性有效位数抵消。
        var cx = 0.25 * (corners[0].X + corners[1].X + corners[2].X + corners[3].X);
        var cy = 0.25 * (corners[0].Y + corners[1].Y + corners[2].Y + corners[3].Y);
        if (!double.IsFinite(cx) || !double.IsFinite(cy))
        {
            return false;
        }

        Span<double> qx = stackalloc double[4];
        Span<double> qy = stackalloc double[4];
        for (var i = 0; i < 4; i++)
        {
            qx[i] = corners[i].X - cx;
            qy[i] = corners[i].Y - cy;
            if (!double.IsFinite(qx[i]) || !double.IsFinite(qy[i]))
            {
                return false;
            }
        }

        Span<double> edgeLengths = stackalloc double[4];
        var twiceSignedArea = 0.0;
        for (var i = 0; i < 4; i++)
        {
            var next = (i + 1) & 3;
            var edx = qx[next] - qx[i];
            var edy = qy[next] - qy[i];
            var len = double.Hypot(edx, edy);
            if (!double.IsFinite(len) || len < MinProjectedEdgeLengthPx)
            {
                return false;
            }

            edgeLengths[i] = len;
            twiceSignedArea += (qx[i] * qy[next]) - (qx[next] * qy[i]);
        }

        // 模板四角顺序 (0,0)->(W,0)->(W,H)->(0,H) 在图像坐标系下有向面积严格为正；
        // 若 <= 0 则发生了镜像翻转、共线退化或自交翻转。
        var signedArea = 0.5 * twiceSignedArea;
        if (!double.IsFinite(signedArea) || signedArea < MinProjectedPolygonAreaPx2)
        {
            return false;
        }

        // 每个相邻转向叉积必须严格 > 0（同时排除凹四边形、沙漏自交四边形、镜像反射与近共线针状退化）。
        for (var i = 0; i < 4; i++)
        {
            var j = (i + 1) & 3;
            var k = (i + 2) & 3;
            var e1x = qx[j] - qx[i];
            var e1y = qy[j] - qy[i];
            var e2x = qx[k] - qx[j];
            var e2y = qy[k] - qy[j];
            var cross = (e1x * e2y) - (e1y * e2x);
            var minCross = MinCornerSine * edgeLengths[i] * edgeLengths[j];
            if (!double.IsFinite(cross) || cross <= minCross)
            {
                return false;
            }
        }

        if (SegmentsProperlyOrCollinearlyIntersect(qx[0], qy[0], qx[1], qy[1], qx[2], qy[2], qx[3], qy[3]) ||
            SegmentsProperlyOrCollinearlyIntersect(qx[1], qy[1], qx[2], qy[2], qx[3], qy[3], qx[0], qy[0]))
        {
            return false;
        }

        var templateArea = (double)templateWidth * templateHeight;
        var ratio = signedArea / templateArea;
        if (!double.IsFinite(ratio) || ratio < MinAllowedAreaRatio || ratio > MaxAllowedAreaRatio)
        {
            return false;
        }

        areaRatio = ratio;
        return true;
    }

    private static bool SegmentsProperlyOrCollinearlyIntersect(
        double ax1, double ay1, double ax2, double ay2,
        double bx1, double by1, double bx2, double by2)
    {
        var d1 = Cross2D(ax2 - ax1, ay2 - ay1, bx1 - ax1, by1 - ay1);
        var d2 = Cross2D(ax2 - ax1, ay2 - ay1, bx2 - ax1, by2 - ay1);
        var d3 = Cross2D(bx2 - bx1, by2 - by1, ax1 - bx1, ay1 - by1);
        var d4 = Cross2D(bx2 - bx1, by2 - by1, ax2 - bx1, ay2 - by1);
        return (d1 * d2) < 0.0 && (d3 * d4) < 0.0;
    }

    private static double Cross2D(double ax, double ay, double bx, double by) =>
        (ax * by) - (ay * bx);

    private static bool IsPointInsideSearchBounds(OrbFeatureMatchPoint2D point, int searchWidth, int searchHeight) =>
        searchWidth > 0 &&
        searchHeight > 0 &&
        point.IsFinite &&
        point.X >= -1.0 &&
        point.Y >= -1.0 &&
        point.X <= searchWidth + 1.0 &&
        point.Y <= searchHeight + 1.0;

    private static bool ClipLiangBarskyTest(double p, double q, ref double u1, ref double u2)
    {
        if (p == 0.0)
        {
            return q >= 0.0;
        }

        var r = q / p;
        if (!double.IsFinite(r))
        {
            return false;
        }

        if (p < 0.0)
        {
            if (r > u2) return false;
            if (r > u1) u1 = r;
        }
        else
        {
            if (r < u1) return false;
            if (r < u2) u2 = r;
        }

        return true;
    }

    private static int ClampRoundedToInt(double coordinate, int minValue, int maxValue)
    {
        if (coordinate <= minValue) return minValue;
        if (coordinate >= maxValue) return maxValue;
        var rounded = Math.Round(coordinate, MidpointRounding.AwayFromZero);
        if (rounded <= minValue) return minValue;
        if (rounded >= maxValue) return maxValue;
        return (int)rounded;
    }

    private static double EnsureFiniteOrZero(double value) =>
        double.IsFinite(value) ? value : 0.0;

    private static bool TryBuildUniqueParameterMap(
        Operator @operator,
        out Dictionary<string, Parameter> map,
        out string error)
    {
        map = new Dictionary<string, Parameter>(StringComparer.OrdinalIgnoreCase);
        if (@operator.Parameters is null)
        {
            error = string.Empty;
            return true;
        }

        foreach (var param in @operator.Parameters)
        {
            if (param is null || string.IsNullOrWhiteSpace(param.Name))
            {
                error = "Operator contains a null or unnamed parameter entry.";
                return false;
            }

            var key = param.Name.Trim();
            if (!map.TryAdd(key, param))
            {
                error = $"Duplicate parameter '{key}' is not allowed.";
                return false;
            }
        }

        error = string.Empty;
        return true;
    }

    private static bool TryGetParameterRawValue(
        Dictionary<string, Parameter> paramMap,
        string name,
        out bool found,
        out object? raw)
    {
        if (!paramMap.TryGetValue(name, out var param))
        {
            found = false;
            raw = null;
            return true;
        }

        found = true;
        try
        {
            raw = param.Value;
            return true;
        }
        catch (JsonException)
        {
            raw = null;
            return false;
        }
    }

    private static bool TryReadOptionalStringParam(
        Dictionary<string, Parameter> paramMap,
        string name,
        string defaultValue,
        out string value)
    {
        if (!TryGetParameterRawValue(paramMap, name, out var found, out var raw))
        {
            value = string.Empty;
            return false;
        }

        if (!found || IsNullPayload(raw))
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case string text:
                value = text.Trim();
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je:
                value = (je.GetString() ?? string.Empty).Trim();
                return true;
            default:
                value = string.Empty;
                return false;
        }
    }

    private static bool TryReadCandidateProfileParam(
        Dictionary<string, Parameter> paramMap,
        out string candidateProfile)
    {
        if (!TryGetParameterRawValue(paramMap, "CandidateProfile", out var found, out var raw))
        {
            candidateProfile = string.Empty;
            return false;
        }

        if (!found || IsNullPayload(raw))
        {
            candidateProfile = DefaultCandidateProfile;
            return true;
        }

        return raw switch
        {
            string text => TryNormalizeCandidateProfile(text, out candidateProfile),
            JsonElement { ValueKind: JsonValueKind.String } je => TryNormalizeCandidateProfile(je.GetString(), out candidateProfile),
            _ => FailProfile(out candidateProfile)
        };

        static bool FailProfile(out string result)
        {
            result = string.Empty;
            return false;
        }
    }

    private static bool TryReadOriginModeParam(
        Dictionary<string, Parameter> paramMap,
        out OrbFeatureMatchOriginMode originMode,
        out string canonicalOriginMode)
    {
        if (!TryGetParameterRawValue(paramMap, "OriginMode", out var found, out var raw))
        {
            originMode = OrbFeatureMatchOriginMode.Center;
            canonicalOriginMode = string.Empty;
            return false;
        }

        if (!found || IsNullPayload(raw))
        {
            originMode = OrbFeatureMatchOriginMode.Center;
            canonicalOriginMode = DefaultOriginMode;
            return true;
        }

        switch (raw)
        {
            case string text:
                return TryNormalizeOriginMode(text, out originMode, out canonicalOriginMode);
            case JsonElement { ValueKind: JsonValueKind.String } je:
                return TryNormalizeOriginMode(je.GetString(), out originMode, out canonicalOriginMode);
            default:
                originMode = OrbFeatureMatchOriginMode.Center;
                canonicalOriginMode = string.Empty;
                return false;
        }
    }

    private static bool TryExtractEnumToken(string? raw, out string token)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            token = string.Empty;
            return false;
        }

        var trimmed = raw.Trim();
        var pipeIndex = trimmed.IndexOf('|');
        token = (pipeIndex >= 0 ? trimmed[..pipeIndex] : trimmed).Trim();
        return token.Length > 0;
    }

    private static bool TryReadStrictIntParam(
        Dictionary<string, Parameter> paramMap,
        string name,
        int defaultValue,
        out int value)
    {
        if (!TryGetParameterRawValue(paramMap, name, out var found, out var raw))
        {
            value = default;
            return false;
        }

        if (!found || IsNullPayload(raw))
        {
            value = defaultValue;
            return true;
        }

        return TryReadStrictIntValue(raw, out value);
    }

    public static bool TryReadStrictIntValue(object? raw, out int value)
    {
        switch (raw)
        {
            case bool:
                value = default;
                return false;
            case int i:
                value = i;
                return true;
            case short s16:
                value = s16;
                return true;
            case sbyte s8:
                value = s8;
                return true;
            case byte u8:
                value = u8;
                return true;
            case ushort u16:
                value = u16;
                return true;
            case uint u32 when u32 <= int.MaxValue:
                value = (int)u32;
                return true;
            case long i64 when i64 is >= int.MinValue and <= int.MaxValue:
                value = (int)i64;
                return true;
            case ulong u64 when u64 <= int.MaxValue:
                value = (int)u64;
                return true;
            case float f when float.IsFinite(f) && Math.Truncate(f) == f && f is >= int.MinValue and <= int.MaxValue:
                value = (int)f;
                return true;
            case double d when double.IsFinite(d) && Math.Truncate(d) == d && d is >= int.MinValue and <= int.MaxValue:
                value = (int)d;
                return true;
            case decimal m when decimal.Truncate(m) == m && m is >= int.MinValue and <= int.MaxValue:
                value = (int)m;
                return true;
            case string text when !string.IsNullOrWhiteSpace(text) &&
                                  int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed):
                value = parsed;
                return true;
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetInt32(out var ji):
                value = ji;
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je when
                je.GetString() is { } js &&
                !string.IsNullOrWhiteSpace(js) &&
                int.TryParse(js.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var jsi):
                value = jsi;
                return true;
            default:
                value = default;
                return false;
        }
    }

    private static bool TryReadStrictDoubleParam(
        Dictionary<string, Parameter> paramMap,
        string name,
        double defaultValue,
        out double value)
    {
        if (!TryGetParameterRawValue(paramMap, name, out var found, out var raw))
        {
            value = double.NaN;
            return false;
        }

        if (!found || IsNullPayload(raw))
        {
            value = defaultValue;
            return true;
        }

        return TryReadStrictDoubleValue(raw, out value);
    }

    public static bool TryReadStrictDoubleValue(object? raw, out double value)
    {
        // NumberStyles.Float = AllowLeadingWhite | AllowTrailingWhite | AllowLeadingSign | AllowDecimalPoint | AllowExponent（严格关闭 AllowThousands）
        const NumberStyles strictFloatStyles = NumberStyles.Float;
        switch (raw)
        {
            case bool:
                value = double.NaN;
                return false;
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
            case uint u32:
                value = u32;
                return true;
            case ulong u64:
                value = u64;
                return true;
            case decimal m:
                value = (double)m;
                return double.IsFinite(value);
            case string text when !string.IsNullOrWhiteSpace(text) &&
                                  double.TryParse(text.Trim(), strictFloatStyles, CultureInfo.InvariantCulture, out var parsed):
                value = parsed;
                return double.IsFinite(parsed);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd):
                value = jd;
                return double.IsFinite(jd);
            case JsonElement { ValueKind: JsonValueKind.String } je when
                je.GetString() is { } js &&
                !string.IsNullOrWhiteSpace(js) &&
                double.TryParse(js.Trim(), strictFloatStyles, CultureInfo.InvariantCulture, out var jsd):
                value = jsd;
                return double.IsFinite(jsd);
            default:
                value = double.NaN;
                return false;
        }
    }

    private static bool TryReadStrictBoolParam(
        Dictionary<string, Parameter> paramMap,
        string name,
        bool defaultValue,
        out bool value)
    {
        if (!TryGetParameterRawValue(paramMap, name, out var found, out var raw))
        {
            value = default;
            return false;
        }

        if (!found || IsNullPayload(raw))
        {
            value = defaultValue;
            return true;
        }

        return TryReadStrictBoolValue(raw, out value);
    }

    public static bool TryReadStrictBoolValue(object? raw, out bool value)
    {
        switch (raw)
        {
            case bool b:
                value = b;
                return true;
            case string text when !string.IsNullOrWhiteSpace(text) && bool.TryParse(text.Trim(), out var parsed):
                value = parsed;
                return true;
            case JsonElement { ValueKind: JsonValueKind.True or JsonValueKind.False } je:
                value = je.GetBoolean();
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je when
                je.GetString() is { } js &&
                !string.IsNullOrWhiteSpace(js) &&
                bool.TryParse(js.Trim(), out var jsb):
                value = jsb;
                return true;
            default:
                value = default;
                return false;
        }
    }

    private static bool IsNullPayload(object? raw) =>
        raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }
}

public sealed class OrbFeatureMatchImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllowedDepths = ["CV_8U", "CV_16U", "CV_32F"];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_16S", "CV_32S", "CV_64F"];
    private static readonly string[] DefaultPorts = ["Image", "Template"];

    internal static ImageInputContract ImageContract { get; } =
        new OrbFeatureMatchImageContractProvider()
            .GetContracts(OperatorType.OrbFeatureMatch, ["Image"], default)
            .Single(static c => c.InputPort == "Image");

    internal static ImageInputContract TemplateContract { get; } =
        new OrbFeatureMatchImageContractProvider()
            .GetContracts(OperatorType.OrbFeatureMatch, ["Template"], default)
            .Single(static c => c.InputPort == "Template");

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var ports = imageInputPorts is { Count: > 0 } ? imageInputPorts : DefaultPorts;
        var variants = new List<ImageContractVariant>(28);

        foreach (var depth in AllowedDepths)
        {
            foreach (var ch in new[] { 1, 3, 4 })
            {
                var isNative8UGray = depth == "CV_8U" && ch == 1;
                variants.Add(new ImageContractVariant(
                    "Default",
                    depth,
                    ch,
                    isNative8UGray
                        ? "Native 8-bit single-channel grayscale input is passed directly to ORB feature extraction."
                        : "Input is converted to single-channel grayscale and quantized to CV_8UC1 via subnormal-safe affine range scaling before ORB extraction.",
                    ImageContractAdmission.Allowed,
                    isNative8UGray ? ImageContractVerification.VerifiedSupport : ImageContractVerification.VerifiedConversion,
                    isNative8UGray
                        ? "None"
                        : "C3/C4 -> Gray; non-8U gray -> per-image subnormal-safe affine range quantization to CV_8UC1 before ORB feature detection.",
                    "Output Image is CV_8UC3 visualization; Position, MatchPoint, and Corners are double-precision pixel geometry.",
                    "8-bit 0..255 binary descriptor extraction working domain.",
                    depth == "CV_32F" ? ImageContractInputValuePolicy.RejectNonFinite : ImageContractInputValuePolicy.Any,
                    depth == "CV_32F" ? OrbFeatureMatchCore.FailureCodeNonFiniteInput : OrbFeatureMatchCore.FailureCodeDepthUnsupported,
                    "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }

            variants.Add(CreateRejectedVariant(
                depth,
                2,
                "Unsupported 2-channel image layout for ORB feature matching.",
                OrbFeatureMatchCore.FailureCodeChannelsUnsupported));
        }

        foreach (var depth in RejectedDepths)
        {
            foreach (var ch in new[] { 1, 2, 3, 4 })
            {
                variants.Add(CreateRejectedVariant(
                    depth,
                    ch,
                    "Unsupported bit depth for ORB binary feature matching.",
                    OrbFeatureMatchCore.FailureCodeDepthUnsupported));
            }
        }

        return ports.Select(port => new ImageInputContract(
            port,
            AllowedDepths,
            [1, 3, 4],
            ["CV_8U"],
            "Verified support for 8U, 16U, and 32F grayscale, BGR, and BGRA inputs on both Image and Template ports.",
            "Explicit color-to-gray conversion and per-image subnormal-safe affine range quantization to CV_8UC1 before ORB extraction.",
            "Visualization Image output is always CV_8UC3.",
            "8-bit 0..255 ORB feature extraction domain.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            OrbFeatureMatchCore.FailureCodeDepthUnsupported,
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }

    private static ImageContractVariant CreateRejectedVariant(
        string depth,
        int channels,
        string condition,
        string failureCode) =>
        new(
            "Default",
            depth,
            channels,
            condition,
            ImageContractAdmission.Rejected,
            ImageContractVerification.VerifiedRejection,
            "None",
            "No output; rejected before native ORB execution.",
            "Not applicable.",
            ImageContractInputValuePolicy.Any,
            failureCode,
            "E2_OPERATOR_AND_PACKAGE_TESTS");
}
