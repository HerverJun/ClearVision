using System.Numerics;

namespace ClearVision.Product.Infrastructure.PointCloud.Features;

/// <summary>
/// Point Pair Feature (PPF) as a 4D descriptor:
/// - Distance: ||p2 - p1||
/// - Angle1: angle between n1 and (p2 - p1)
/// - Angle2: angle between n2 and (p2 - p1)
/// - AngleNormals: angle between n1 and n2
/// </summary>
public readonly record struct PPFFeature(float Distance, float Angle1, float Angle2, float AngleNormals)
{
    private const float MinValidLengthSquared = 1e-20f;

    public static PPFFeature Compute(Vector3 p1, Vector3 n1, Vector3 p2, Vector3 n2)
    {
        return TryCompute(p1, n1, p2, n2, out var feature) ? feature : default;
    }

    public static bool TryCompute(Vector3 p1, Vector3 n1, Vector3 p2, Vector3 n2, out PPFFeature feature)
    {
        feature = default;

        if (!IsFinite(p1) || !IsFinite(p2) || !IsFinite(n1) || !IsFinite(n2))
        {
            return false;
        }

        var d = p2 - p1;
        var dist2 = d.LengthSquared();
        if (dist2 <= MinValidLengthSquared || !float.IsFinite(dist2))
        {
            return false;
        }

        var dist = MathF.Sqrt(dist2);
        if (dist <= 0f || !float.IsFinite(dist))
        {
            return false;
        }

        d /= dist;

        if (!TryNormalize(n1, out var unitN1) || !TryNormalize(n2, out var unitN2))
        {
            return false;
        }

        var a1 = AcosSigned(Vector3.Dot(unitN1, d));
        var a2 = AcosSigned(Vector3.Dot(unitN2, d));
        var an = AcosSigned(Vector3.Dot(unitN1, unitN2));

        if (!float.IsFinite(a1) || !float.IsFinite(a2) || !float.IsFinite(an))
        {
            return false;
        }

        feature = new PPFFeature(dist, a1, a2, an);
        return true;
    }

    private static bool TryNormalize(Vector3 v, out Vector3 normalized)
    {
        var len2 = v.LengthSquared();
        if (len2 <= MinValidLengthSquared || !float.IsFinite(len2))
        {
            normalized = default;
            return false;
        }

        normalized = v / MathF.Sqrt(len2);
        return IsFinite(normalized);
    }

    private static bool IsFinite(Vector3 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    private static float AcosSigned(float x)
    {
        // x should be within [-1,1], but numerical drift happens.
        x = Math.Clamp(x, -1f, 1f);
        return MathF.Acos(x);
    }
}
