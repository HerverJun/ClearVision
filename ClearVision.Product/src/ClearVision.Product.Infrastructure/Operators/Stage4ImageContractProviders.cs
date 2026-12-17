using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Infrastructure.Operators;

public sealed class PixelStatisticsImageContractProvider : IOperatorImageContractProvider
{
    public IReadOnlyList<ImageInputContract> GetContracts(OperatorType operatorType, IReadOnlyList<string> imageInputPorts, OperatorLifecycle lifecycle)
    {
        return imageInputPorts.Select(port =>
        {
            if (port.Equals("Mask", StringComparison.OrdinalIgnoreCase))
            {
                var maskVariants = ImageContractVariantFactory.Allowed(
                    "Default", ["CV_8U"], [1, 3, 4],
                    "Mask is converted to single-channel binary 8U before sampling.",
                    (_, channels) => channels == 1 ? ImageContractVerification.VerifiedSupport : ImageContractVerification.VerifiedConversion,
                    "C3/C4 mask -> Gray -> binary 8U; C1 is thresholded directly.",
                    "No image output.", "Non-zero mask values select samples.", "E2_EXECUTABLE_PROBE").ToArray();
                return new ImageInputContract(
                    port, ["CV_8U"], [1, 3, 4], ["CV_8U"],
                    "Mask is an 8-bit selection image.",
                    "Optional color-to-gray conversion followed by binary thresholding.",
                    "No image output.", "Non-zero mask domain.", maskVariants,
                    "NotApplicableFor8U", "IMAGE_DEPTH_UNSUPPORTED", OperatorImageContractResolver.ContractVersion);
            }

            var variants = new List<ImageContractVariant>();
            variants.AddRange(ImageContractVariantFactory.Allowed(
                "Default", ["CV_8U", "CV_16U", "CV_32F"], [1, 3, 4],
                "Statistics are computed in the admitted input numeric domain; Channel selects Gray/R/G/B/All at runtime.",
                (_, channels) => channels == 1 ? ImageContractVerification.VerifiedSupport : ImageContractVerification.VerifiedConversion,
                "Channel split or supported color-to-gray conversion; no depth scaling.",
                "No image output.", "Exact source numeric values are accumulated as double.", "E2_NUMERICAL_ORACLE"));
            variants.AddRange(ImageContractVariantFactory.Allowed(
                "Default", ["CV_8S", "CV_16S", "CV_32S", "CV_64F"], [1],
                "Single-channel statistics use typed scalar reads without depth conversion.",
                (_, _) => ImageContractVerification.VerifiedSupport,
                "None.", "No image output.", "Exact source numeric values are accumulated as double.", "E2_EXECUTABLE_PROBE"));
            return new ImageInputContract(
                port,
                ["CV_8U", "CV_8S", "CV_16U", "CV_16S", "CV_32S", "CV_32F", "CV_64F"],
                [1, 3, 4],
                ["CV_8U", "CV_8S", "CV_16U", "CV_16S", "CV_32S", "CV_32F", "CV_64F"],
                "Exact support is declared per depth/channel pair.",
                "No implicit depth normalization; explicit channel selection only.",
                "No image output.", "Statistics retain the admitted input numeric domain.", variants,
                "RejectNaNAndInfinityForFloatingVariants", "IMAGE_DEPTH_UNSUPPORTED", OperatorImageContractResolver.ContractVersion);
        }).ToArray();
    }
}

public sealed class GlcmTextureImageContractProvider : IOperatorImageContractProvider
{
    public IReadOnlyList<ImageInputContract> GetContracts(OperatorType operatorType, IReadOnlyList<string> imageInputPorts, OperatorLifecycle lifecycle)
    {
        var variants = ImageContractVariantFactory.Allowed(
            "Default", ["CV_8U", "CV_16U", "CV_32F"], [1, 3, 4],
            "The selected ROI is converted to gray and explicitly quantized to an 8-bit affine range domain before GLCM construction.",
            (depth, channels) => depth == "CV_8U" && channels == 1
                ? ImageContractVerification.VerifiedSupport
                : ImageContractVerification.VerifiedConversion,
            "C3/C4 -> Gray; non-8U gray -> CV_32F -> per-ROI affine range mapping -> CV_8U.",
            "No image output.", "Texture features are computed in the explicit per-ROI 8-bit quantization domain.",
            "E2_NUMERICAL_ORACLE").ToArray();
        return imageInputPorts.Select(port => new ImageInputContract(
            port, ["CV_8U", "CV_16U", "CV_32F"], [1, 3, 4], ["CV_8U"],
            "Exact support is declared for the verified gray conversion and quantization path.",
            "Explicit color-to-gray conversion followed by per-ROI affine range mapping to CV_8U.",
            "No image output.", "Per-ROI 8-bit quantization domain.", variants,
            "RejectNaNAndInfinityForFloatingVariants", "IMAGE_DEPTH_UNSUPPORTED", OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}

public sealed class ShadingCorrectionImageContractProvider : IOperatorImageContractProvider
{
    public IReadOnlyList<ImageInputContract> GetContracts(OperatorType operatorType, IReadOnlyList<string> imageInputPorts, OperatorLifecycle lifecycle)
    {
        var variants = ImageContractVariantFactory.Allowed(
            "Default", ["CV_8U", "CV_16U", "CV_32F", "CV_64F"], [1, 3],
            "Gaussian, top-hat and explicit background correction preserve the admitted source depth; ColorMode controls luma-only versus per-channel processing.",
            (_, channels) => channels == 1 ? ImageContractVerification.VerifiedSupport : ImageContractVerification.VerifiedConversion,
            "C3 luma path uses an explicit byte-compatible color conversion; per-channel path preserves channel depth.",
            "Preserve input depth and channel count.",
            "Integer inputs retain their native output range; floating inputs retain their floating depth.",
            "E2_EXECUTABLE_PROBE").ToArray();
        return imageInputPorts.Select(port => new ImageInputContract(
            port, ["CV_8U", "CV_16U", "CV_32F", "CV_64F"], [1, 3], ["CV_8U", "CV_16U", "CV_32F", "CV_64F"],
            "Exact support is declared for one- and three-channel shading correction inputs.",
            "Only the documented luma/color processing conversions are applied.",
            "Preserve input depth and channel count.",
            "No hidden generic normalization outside the documented luma conversion path.", variants,
            "RejectNaNAndInfinityForFloatingVariants", "IMAGE_DEPTH_UNSUPPORTED", OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}

public sealed class ImageComposeImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] SupportedDepths = ["CV_8U", "CV_16U", "CV_32F"];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var variants = ImageContractVariantFactory.Allowed(
            "Default",
            SupportedDepths,
            [1, 3, 4],
            "ChannelMerge preserves native depth for homogeneous 8U/16U/32F inputs (and normalizes only mixed-depth inputs to 8U); spatial layout modes render onto a CV_8UC3 canvas.",
            (depth, channels) => depth == "CV_8U" && channels is 1 or 3
                ? ImageContractVerification.VerifiedSupport
                : ImageContractVerification.VerifiedConversion,
            "Same-depth ChannelMerge keeps native depth after single-channel gray conversion; spatial layout modes or mixed-depth ChannelMerge normalize to CV_8U.",
            "3-channel output preserving native depth for homogeneous ChannelMerge, or CV_8UC3 for spatial layouts / mixed-depth merge.",
            "Homogeneous ChannelMerge retains exact source numeric domain; spatial layouts use 8-bit visualization range.",
            "E2_EXECUTABLE_PROBE").ToArray();

        return imageInputPorts.Select(port => new ImageInputContract(
            port,
            SupportedDepths,
            [1, 3, 4],
            SupportedDepths,
            "Supports 8U/16U/32F 1/3/4-channel inputs across spatial composition and ChannelMerge.",
            "Homogeneous ChannelMerge preserves depth; mixed-depth ChannelMerge and spatial layouts convert to CV_8U.",
            "3-channel output matching native depth (homogeneous ChannelMerge) or CV_8UC3.",
            "Homogeneous ChannelMerge preserves native intensity scale; visualization layouts map to 8-bit.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
