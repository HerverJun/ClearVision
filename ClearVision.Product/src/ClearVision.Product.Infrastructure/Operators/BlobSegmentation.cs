using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

internal static class BlobSegmentation
{
    public static void ApplyOtsu(Mat gray, Mat mask, bool detectDarkObjects = false)
    {
        Cv2.MinMaxLoc(gray, out double min, out double max);
        if (max == min)
        {
            mask.Create(gray.Rows, gray.Cols, MatType.CV_8UC1);
            mask.SetTo(Scalar.Black);
            return;
        }

        var polarity = detectDarkObjects ? ThresholdTypes.BinaryInv : ThresholdTypes.Binary;
        Cv2.Threshold(gray, mask, 0, 255, polarity | ThresholdTypes.Otsu);
        if (mask.Depth() != MatType.CV_8U)
        {
            mask.ConvertTo(mask, MatType.CV_8U);
        }
    }
}
