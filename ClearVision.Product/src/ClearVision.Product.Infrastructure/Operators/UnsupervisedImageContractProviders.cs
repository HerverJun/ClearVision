using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Infrastructure.Operators;

public sealed class VariationModelImageContractProvider : IOperatorImageContractProvider
{
    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        return imageInputPorts.Select(port =>
        {
            var variants = ImageContractVariantFactory.Allowed(
                "Default", ["CV_8U"], [1, 3],
                "Statistical golden-template variation model supports 8-bit grayscale and BGR images.",
                (_, _) => ImageContractVerification.VerifiedSupport,
                "Input image is converted to match the trained template channel layout (1-channel gray or 3-channel BGR).",
                "Outputs 8-bit defect mask, Turbo heatmap DiffMap, and annotated BGR visualization.",
                "Legacy 0..255 8-bit intensity domain.",
                "E1_UNIT_TESTS").ToList();
            variants.AddRange(ImageContractVariantFactory.Rejected(
                "Default", ["CV_8U"], [2, 4],
                "VariationModel requires an 8-bit grayscale or 3-channel BGR image.",
                "IMAGE_CHANNELS_UNSUPPORTED",
                "E1_UNIT_TESTS"));

            return new ImageInputContract(
                port,
                ["CV_8U"],
                [1, 3],
                ["CV_8U"],
                "Verified 8-bit grayscale/BGR statistical variation template domain.",
                "Matches the trained template channel mode without dynamic range compression.",
                "8-bit defect mask, Turbo diff heatmap, and visualization output.",
                "Legacy 0..255 8-bit intensity domain.",
                variants,
                "NotApplicableFor8U",
                "IMAGE_DEPTH_UNSUPPORTED",
                OperatorImageContractResolver.ContractVersion);
        }).ToArray();
    }
}

public sealed class ColorAnomalyImageContractProvider : IOperatorImageContractProvider
{
    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        return imageInputPorts.Select(port =>
        {
            var variants = ImageContractVariantFactory.Allowed(
                "Default", ["CV_8U"], [3],
                "Unsupervised Lab color distribution anomaly detection requires 8-bit 3-channel BGR images.",
                (_, _) => ImageContractVerification.VerifiedSupport,
                "BGR input is converted into CIE Lab color space for patch Mahalanobis distance evaluation.",
                "Outputs 8-bit anomaly mask, Turbo heatmap, and annotated BGR visualization.",
                "Legacy 0..255 BGR color domain.",
                "E1_UNIT_TESTS").ToList();
            variants.AddRange(ImageContractVariantFactory.Rejected(
                "Default", ["CV_8U"], [1, 2, 4],
                "ColorAnomaly requires an 8-bit 3-channel BGR image.",
                "IMAGE_CHANNELS_UNSUPPORTED",
                "E1_UNIT_TESTS"));

            return new ImageInputContract(
                port,
                ["CV_8U"],
                [3],
                ["CV_8U"],
                "Verified 8-bit BGR color anomaly detection domain.",
                "Converts BGR to CIE Lab prior to multivariate Mahalanobis scoring.",
                "8-bit defect mask, heatmap, and annotated visualization.",
                "Legacy 0..255 BGR color domain.",
                variants,
                "NotApplicableFor8U",
                "IMAGE_DEPTH_UNSUPPORTED",
                OperatorImageContractResolver.ContractVersion);
        }).ToArray();
    }
}
