using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

internal static class SpatialFilterKernel
{
    private static readonly string[] AllDepths = ["CV_8U", "CV_16U", "CV_16S", "CV_32F", "CV_64F"];
    private static readonly string[] MedianIdentityDepths = ["CV_8U", "CV_16U", "CV_16S", "CV_32F", "CV_64F"];
    private static readonly string[] MedianSmallKernelDepths = ["CV_8U", "CV_16U", "CV_32F"];
    private static readonly string[] BilateralDepths = ["CV_8U", "CV_32F"];

    public static ImageInputContract CreateImageInputContract(OperatorType operatorType, string inputPort)
    {
        var mode = operatorType switch
        {
            OperatorType.MeanFilter => SpatialFilterMode.Mean,
            OperatorType.MedianBlur => SpatialFilterMode.Median,
            OperatorType.BilateralFilter => SpatialFilterMode.Bilateral,
            _ => (SpatialFilterMode?)null
        };
        var variants = BuildVariants();
        if (mode.HasValue)
        {
            variants = variants
                .Where(item => item.Mode.StartsWith(mode.Value.ToString(), StringComparison.Ordinal))
                .ToList();
        }
        var allowed = variants.Where(item => item.Admission == ImageContractAdmission.Allowed).ToArray();
        var supportedDepths = allowed.Select(item => item.Depth).Distinct(StringComparer.Ordinal).ToArray();
        var supportedChannels = allowed.Select(item => item.Channels).Distinct().ToArray();

        return new ImageInputContract(
            inputPort,
            supportedDepths,
            supportedChannels,
            supportedDepths,
            mode.HasValue
                ? $"{mode.Value} shared-kernel admission matrix."
                : "Unified FilterMode selects the shared Gaussian/Mean/Median/Bilateral admission matrix.",
            "None",
            "Preserve input depth and channel count.",
            "Preserve native numeric domain; floating inputs containing NaN/Infinity are rejected.",
            variants,
            "RejectNaNAndInfinity",
            "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion);
    }

    public static bool TryParseMode(string? raw, out SpatialFilterMode mode) =>
        SpatialFilterCore.TryParseMode(raw, out mode);

    public static bool TryValidate(SpatialFilterSettings settings, out string error) =>
        SpatialFilterCore.TryValidate(settings, out error);

    public static bool TryValidateInput(
        Mat source,
        SpatialFilterSettings settings,
        OperatorType operatorType,
        out string error)
    {
        error = string.Empty;
        ArgumentNullException.ThrowIfNull(source);

        var contract = CreateImageInputContract(operatorType, "Image");
        return ImageInputRuntimeContractEvaluator.TryValidateResolvedMode(
            operatorType,
            contract,
            source,
            ResolveContractMode(settings),
            out error);
    }

    public static SpatialFilterAppliedSettings Apply(
        Mat source,
        Mat destination,
        SpatialFilterSettings settings,
        OperatorType operatorType)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);

        if (source.Empty())
        {
            throw new ArgumentException("Source image must not be empty.", nameof(source));
        }

        if (!TryValidate(settings, out var error))
        {
            throw new ArgumentOutOfRangeException(nameof(settings), error);
        }

        if (!TryValidateInput(source, settings, operatorType, out error))
        {
            throw new InvalidOperationException(error);
        }

        var kernelSize = settings.Mode == SpatialFilterMode.Mean
            ? settings.KernelSize
            : NormalizeOddKernelSize(settings.KernelSize);
        var borderType = (BorderTypes)settings.BorderType;

        switch (settings.Mode)
        {
            case SpatialFilterMode.Gaussian:
                Cv2.GaussianBlur(
                    source,
                    destination,
                    new Size(kernelSize, kernelSize),
                    settings.SigmaX,
                    settings.SigmaY,
                    borderType);
                break;
            case SpatialFilterMode.Mean:
                Cv2.Blur(
                    source,
                    destination,
                    new Size(kernelSize, kernelSize),
                    new Point(-1, -1),
                    borderType);
                break;
            case SpatialFilterMode.Median:
                Cv2.MedianBlur(source, destination, kernelSize);
                break;
            case SpatialFilterMode.Bilateral:
                var effectiveDiameter = NormalizeBilateralDiameter(settings.Diameter);
                Cv2.BilateralFilter(
                    source,
                    destination,
                    effectiveDiameter,
                    settings.SigmaColor,
                    settings.SigmaSpace,
                    borderType);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(settings), settings.Mode, "Unsupported spatial filter mode.");
        }

        return new SpatialFilterAppliedSettings(
            settings.Mode,
            kernelSize,
            settings.SigmaX,
            settings.SigmaY,
            settings.BorderType,
            NormalizeBilateralDiameter(settings.Diameter),
            settings.SigmaColor,
            settings.SigmaSpace);
    }

    internal static int NormalizeOddKernelSize(int value) =>
        SpatialFilterCore.NormalizeOddKernelSize(value);

    internal static int NormalizeBilateralDiameter(int value) =>
        SpatialFilterCore.NormalizeBilateralDiameter(value);

    internal static string ResolveContractMode(SpatialFilterSettings settings) =>
        SpatialFilterCore.ResolveContractMode(settings);

    private static List<ImageContractVariant> BuildVariants()
    {
        var variants = new List<ImageContractVariant>();
        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Gaussian", AllDepths, [1, 3, 4],
            "KernelSize 1..31; effective kernel is odd; border 0/1/2/4.",
            (_, _) => ImageContractVerification.VerifiedSupport,
            "None", "Preserve input depth/channels.", "Preserve native numeric domain.",
            "E2_EXECUTABLE_PROBE"));
        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Mean", AllDepths, [1, 3, 4],
            "KernelSize 1..63; even kernels remain even; border 0/1/2/4.",
            (_, _) => ImageContractVerification.VerifiedSupport,
            "None", "Preserve input depth/channels.", "Preserve native numeric domain.",
            "E2_EXECUTABLE_PROBE"));
        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Median:Identity", MedianIdentityDepths, [1, 3, 4],
            "Effective kernel equals 1 and behaves as identity.",
            (_, _) => ImageContractVerification.VerifiedSupport,
            "None", "Preserve input depth/channels.", "Preserve native numeric domain.",
            "E2_EXECUTABLE_PROBE"));
        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Median:Kernel3Or5", MedianSmallKernelDepths, [1, 3, 4],
            "Effective kernel is 3 or 5.",
            (_, _) => ImageContractVerification.VerifiedSupport,
            "None", "Preserve input depth/channels.", "Preserve native numeric domain.",
            "E2_EXECUTABLE_PROBE"));
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Median:Kernel3Or5", ["CV_16S", "CV_64F"], [1, 3, 4],
            "The installed median kernel 3/5 path admits only 8U/16U/32F.",
            "IMAGE_MODE_DEPTH_UNSUPPORTED", "E2_EXECUTABLE_PROBE"));
        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Median:Kernel7Plus", ["CV_8U"], [1, 3, 4],
            "Effective kernel is >=7 and <=31.",
            (_, _) => ImageContractVerification.VerifiedSupport,
            "None", "Preserve input depth/channels.", "Preserve native numeric domain.",
            "E2_EXECUTABLE_PROBE"));
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Median:Kernel7Plus", ["CV_16U", "CV_16S", "CV_32F", "CV_64F"], [1, 3, 4],
            "The installed median kernels >=7 path admits CV_8U only.",
            "IMAGE_MODE_DEPTH_UNSUPPORTED", "E2_EXECUTABLE_PROBE"));
        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Bilateral", BilateralDepths, [1, 3],
            "Diameter 1..25; effective diameter=max(3,2*floor(d/2)+1); border 0/1/2/4.",
            (_, _) => ImageContractVerification.VerifiedSupport,
            "None", "Preserve input depth/channels.", "Preserve native numeric domain.",
            "E2_EXECUTABLE_PROBE"));
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Bilateral", BilateralDepths, [4],
            "The installed bilateral path admits C1/C3 only.",
            "IMAGE_CHANNELS_UNSUPPORTED", "E2_EXECUTABLE_PROBE"));
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Bilateral", ["CV_16U", "CV_16S", "CV_64F"], [1, 3, 4],
            "The installed bilateral path admits CV_8U/CV_32F only.",
            "IMAGE_DEPTH_UNSUPPORTED", "E2_EXECUTABLE_PROBE"));
        return variants;
    }
}
