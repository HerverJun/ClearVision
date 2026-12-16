namespace ClearVision.Product.Core.Enums;

public static class PortDataTypeCompatibility
{
    private const string ImageToRegionMismatchMessage =
        "当前输出是 Image/图像，不是 Region；请插入 BinaryImageToRegion。";

    private const string ContourToRegionMismatchMessage =
        "当前输出是 Contour/轮廓，不是 Region/像素区域。区域形态学需要 Region；请从二值图使用 BinaryImageToRegion 生成 Region，或改用轮廓测量、Blob特征处理算子。";

    private const string BlobListToRegionMismatchMessage =
        "当前输出是 BlobList/Blob结果列表，不是 Region/像素区域。区域形态学需要 Region；请从二值图使用 BinaryImageToRegion 生成 Region，或改用 Blob 特征处理算子。";

    public static bool AreCompatible(PortDataType source, PortDataType target)
    {
        return source == PortDataType.Any ||
               target == PortDataType.Any ||
               GetFamily(source) == GetFamily(target);
    }

    public static string FormatPortTypeLabel(PortDataType dataType)
    {
        return dataType switch
        {
            PortDataType.Any => "Any/任意",
            PortDataType.Image => "Image/图像",
            PortDataType.String => "String/文本",
            PortDataType.Integer => "Integer/整数",
            PortDataType.Float => "Float/浮点数",
            PortDataType.Boolean => "Boolean/布尔值",
            PortDataType.Point => "Point/点",
            PortDataType.Rectangle => "Rectangle/矩形",
            PortDataType.Contour => "Contour/轮廓",
            PortDataType.PointList => "PointList/点集",
            PortDataType.DetectionResult => "DetectionResult/检测结果",
            PortDataType.DetectionList => "DetectionList/检测结果列表",
            PortDataType.CircleData => "CircleData/圆数据",
            PortDataType.LineData => "LineData/线数据",
            PortDataType.Region => "Region/像素区域",
            PortDataType.BlobList => "BlobList/Blob结果列表",
            PortDataType.BlobFeatureList => "BlobFeatureList/Blob特征列表",
            _ => dataType.ToString()
        };
    }

    public static string BuildMismatchMessage(PortDataType source, PortDataType target)
    {
        if (source == PortDataType.Contour && target == PortDataType.Region)
        {
            return ContourToRegionMismatchMessage;
        }

        if (source == PortDataType.Image && target == PortDataType.Region)
        {
            return ImageToRegionMismatchMessage;
        }

        if (source == PortDataType.BlobList && target == PortDataType.Region)
        {
            return BlobListToRegionMismatchMessage;
        }

        return $"端口类型不匹配：{FormatPortTypeLabel(source)} -> {FormatPortTypeLabel(target)}。请连接同类型端口或使用明确支持该转换的算子。";
    }

    private static CompatibilityFamily GetFamily(PortDataType dataType)
    {
        return dataType switch
        {
            PortDataType.Image => CompatibilityFamily.Image,
            PortDataType.Integer or PortDataType.Float => CompatibilityFamily.Number,
            PortDataType.Boolean => CompatibilityFamily.Boolean,
            PortDataType.String => CompatibilityFamily.String,
            PortDataType.Point or PortDataType.Rectangle or PortDataType.PointList => CompatibilityFamily.Geometry,
            PortDataType.Contour => CompatibilityFamily.Contour,
            PortDataType.DetectionResult or PortDataType.DetectionList => CompatibilityFamily.Detection,
            PortDataType.CircleData => CompatibilityFamily.CircleData,
            PortDataType.LineData => CompatibilityFamily.LineData,
            PortDataType.Region => CompatibilityFamily.Region,
            PortDataType.BlobList => CompatibilityFamily.BlobList,
            PortDataType.BlobFeatureList => CompatibilityFamily.BlobFeatureList,
            PortDataType.Any => CompatibilityFamily.Any,
            _ => CompatibilityFamily.Other
        };
    }

    private enum CompatibilityFamily
    {
        Image,
        Number,
        Boolean,
        String,
        Geometry,
        Contour,
        Detection,
        CircleData,
        LineData,
        Region,
        BlobList,
        BlobFeatureList,
        Any,
        Other
    }
}
