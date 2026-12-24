using ClearVision.Product.Core.Entities;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

internal static class MeasurementRoiHelper
{
    public static Rect ResolveRoi(Operator @operator, int width, int height)
    {
        var x = ReadIntParameter(@operator, "RoiX", 0);
        var y = ReadIntParameter(@operator, "RoiY", 0);
        var w = ReadIntParameter(@operator, "RoiW", 0);
        var h = ReadIntParameter(@operator, "RoiH", 0);

        return ClipToImage(x, y, w, h, width, height);
    }

    public static Rect ClipToImage(int x, int y, int w, int h, int width, int height)
    {
        var left = Math.Max(0, x);
        var top = Math.Max(0, y);
        // A zero extent means "to the edge" on that axis.
        var right = w == 0 ? width : Math.Min(width, (long)x + w);
        var bottom = h == 0 ? height : Math.Min(height, (long)y + h);
        if (right <= left || bottom <= top)
        {
            return default;
        }
        return new Rect(left, top, (int)(right - left), (int)(bottom - top));
    }

    public static int ReadIntParameter(Operator @operator, string name, int fallback)
    {
        var raw = @operator.Parameters.FirstOrDefault(parameter => parameter.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;
        if (raw == null)
        {
            return fallback;
        }

        return int.TryParse(
            Convert.ToString(raw, System.Globalization.CultureInfo.InvariantCulture)?.Trim(),
            System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture,
            out var value) ? value : fallback;
    }
}
