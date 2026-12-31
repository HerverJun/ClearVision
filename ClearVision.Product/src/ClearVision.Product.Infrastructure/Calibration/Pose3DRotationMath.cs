using System.Numerics;

namespace ClearVision.Product.Infrastructure.Calibration;

public enum PoseLengthUnit
{
    Meter = 0,
    Millimeter = 1
}

public enum PoseAngleFormat
{
    Matrix4x4 = 0,
    ZYX_Deg = 1,
    XYZ_Deg = 2,
    ZXZ_Deg = 3,
    RotVec_Rad = 4
}

/// <summary>
/// 纯托管三维刚体变换与姿态表示数学工具（零 OpenCV 原生依赖）。
/// 矩阵存储遵循平台 <see cref="Matrix4x4"/> 行向量约定：p_target = p_source * matrix，
/// 平移分量位于第 4 行 (M41, M42, M43)，内部旋转计算采用标准列向量正交矩阵 R_col = M_3x3^T。
/// </summary>
public static class Pose3DRotationMath
{
    private const double DegToRad = Math.PI / 180.0;
    private const double RadToDeg = 180.0 / Math.PI;
    private const double GimbalEpsilon = 1e-6;

    public static bool TryParseLengthUnit(string? raw, out PoseLengthUnit unit, out string error)
    {
        unit = PoseLengthUnit.Meter;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            error = "长度单位不能为空（支持 m 或 mm）。";
            return false;
        }

        switch (raw.Trim().ToLowerInvariant())
        {
            case "m" or "meter" or "meters":
                unit = PoseLengthUnit.Meter;
                return true;
            case "mm" or "millimeter" or "millimeters":
                unit = PoseLengthUnit.Millimeter;
                return true;
            default:
                error = $"不支持的长度单位 '{raw}'，仅支持 m 或 mm。";
                return false;
        }
    }

    public static string ToUnitSymbol(PoseLengthUnit unit) => unit switch
    {
        PoseLengthUnit.Meter => "m",
        PoseLengthUnit.Millimeter => "mm",
        _ => throw new ArgumentOutOfRangeException(nameof(unit), unit, null)
    };

    public static double ConvertLength(double value, PoseLengthUnit from, PoseLengthUnit to)
    {
        if (from == to)
        {
            return value;
        }

        return (from, to) switch
        {
            (PoseLengthUnit.Meter, PoseLengthUnit.Millimeter) => value * 1000.0,
            (PoseLengthUnit.Millimeter, PoseLengthUnit.Meter) => value / 1000.0,
            _ => value
        };
    }

    public static Matrix4x4 ScaleTranslation(Matrix4x4 matrix, PoseLengthUnit from, PoseLengthUnit to)
    {
        if (from == to)
        {
            return matrix;
        }

        var factor = (float)ConvertLength(1.0, from, to);
        matrix.M41 *= factor;
        matrix.M42 *= factor;
        matrix.M43 *= factor;
        return matrix;
    }

    public static bool TryParseAngleFormat(string? raw, out PoseAngleFormat format, out string error)
    {
        format = PoseAngleFormat.ZYX_Deg;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            error = "姿态格式不能为空（支持 Matrix4x4、ZYX_Deg、XYZ_Deg、ZXZ_Deg、RotVec_Rad）。";
            return false;
        }

        switch (raw.Trim().ToLowerInvariant())
        {
            case "matrix4x4":
                format = PoseAngleFormat.Matrix4x4;
                return true;
            case "zyx_deg":
                format = PoseAngleFormat.ZYX_Deg;
                return true;
            case "xyz_deg":
                format = PoseAngleFormat.XYZ_Deg;
                return true;
            case "zxz_deg":
                format = PoseAngleFormat.ZXZ_Deg;
                return true;
            case "rotvec_rad":
                format = PoseAngleFormat.RotVec_Rad;
                return true;
            default:
                error = $"不支持的姿态格式 '{raw}'，仅支持 Matrix4x4、ZYX_Deg、XYZ_Deg、ZXZ_Deg 或 RotVec_Rad。";
                return false;
        }
    }

    public static bool TryValidateRigidMatrix4x4(Matrix4x4 m, string name, out string error)
    {
        error = string.Empty;
        if (!float.IsFinite(m.M11) || !float.IsFinite(m.M12) || !float.IsFinite(m.M13) || !float.IsFinite(m.M14) ||
            !float.IsFinite(m.M21) || !float.IsFinite(m.M22) || !float.IsFinite(m.M23) || !float.IsFinite(m.M24) ||
            !float.IsFinite(m.M31) || !float.IsFinite(m.M32) || !float.IsFinite(m.M33) || !float.IsFinite(m.M34) ||
            !float.IsFinite(m.M41) || !float.IsFinite(m.M42) || !float.IsFinite(m.M43) || !float.IsFinite(m.M44))
        {
            error = $"{name} 包含非有限数值（NaN/Infinity）。";
            return false;
        }

        if (Math.Abs(m.M14) > 1e-3 || Math.Abs(m.M24) > 1e-3 || Math.Abs(m.M34) > 1e-3 || Math.Abs(m.M44 - 1.0) > 1e-3)
        {
            error = $"{name} 不是标准齐次刚体变换矩阵（透视列必须接近 [0, 0, 0, 1]）。";
            return false;
        }

        var r = ExtractColumnRotation(m);
        double frobSq = 0.0;
        for (var i = 0; i < 3; i++)
        {
            for (var j = 0; j < 3; j++)
            {
                var dot = r[0, i] * r[0, j] + r[1, i] * r[1, j] + r[2, i] * r[2, j];
                var diff = dot - (i == j ? 1.0 : 0.0);
                frobSq += diff * diff;
            }
        }

        if (Math.Sqrt(frobSq) > 1e-2)
        {
            error = $"{name} 旋转子矩阵不满足正交约束（||R^T*R - I||_F={Math.Sqrt(frobSq):E2}）。";
            return false;
        }

        var det =
            r[0, 0] * (r[1, 1] * r[2, 2] - r[1, 2] * r[2, 1]) -
            r[0, 1] * (r[1, 0] * r[2, 2] - r[1, 2] * r[2, 0]) +
            r[0, 2] * (r[1, 0] * r[2, 1] - r[1, 1] * r[2, 0]);

        if (Math.Abs(det - 1.0) > 1e-2)
        {
            error = $"{name} 旋转子矩阵行列式必须接近 +1（当前 det={det:F4}）。";
            return false;
        }

        return true;
    }

    public static Matrix4x4 MultiplyRigid(Matrix4x4 left, Matrix4x4 right)
    {
        return new Matrix4x4(
            (float)((double)left.M11 * right.M11 + (double)left.M12 * right.M21 + (double)left.M13 * right.M31 + (double)left.M14 * right.M41),
            (float)((double)left.M11 * right.M12 + (double)left.M12 * right.M22 + (double)left.M13 * right.M32 + (double)left.M14 * right.M42),
            (float)((double)left.M11 * right.M13 + (double)left.M12 * right.M23 + (double)left.M13 * right.M33 + (double)left.M14 * right.M43),
            (float)((double)left.M11 * right.M14 + (double)left.M12 * right.M24 + (double)left.M13 * right.M34 + (double)left.M14 * right.M44),

            (float)((double)left.M21 * right.M11 + (double)left.M22 * right.M21 + (double)left.M23 * right.M31 + (double)left.M24 * right.M41),
            (float)((double)left.M21 * right.M12 + (double)left.M22 * right.M22 + (double)left.M23 * right.M32 + (double)left.M24 * right.M42),
            (float)((double)left.M21 * right.M13 + (double)left.M22 * right.M23 + (double)left.M23 * right.M33 + (double)left.M24 * right.M43),
            (float)((double)left.M21 * right.M14 + (double)left.M22 * right.M24 + (double)left.M23 * right.M34 + (double)left.M24 * right.M44),

            (float)((double)left.M31 * right.M11 + (double)left.M32 * right.M21 + (double)left.M33 * right.M31 + (double)left.M34 * right.M41),
            (float)((double)left.M31 * right.M12 + (double)left.M32 * right.M22 + (double)left.M33 * right.M32 + (double)left.M34 * right.M42),
            (float)((double)left.M31 * right.M13 + (double)left.M32 * right.M23 + (double)left.M33 * right.M33 + (double)left.M34 * right.M43),
            (float)((double)left.M31 * right.M14 + (double)left.M32 * right.M24 + (double)left.M33 * right.M34 + (double)left.M34 * right.M44),

            (float)((double)left.M41 * right.M11 + (double)left.M42 * right.M21 + (double)left.M43 * right.M31 + (double)left.M44 * right.M41),
            (float)((double)left.M41 * right.M12 + (double)left.M42 * right.M22 + (double)left.M43 * right.M32 + (double)left.M44 * right.M42),
            (float)((double)left.M41 * right.M13 + (double)left.M42 * right.M23 + (double)left.M43 * right.M33 + (double)left.M44 * right.M43),
            1f);
    }

    public static double[,] ExtractColumnRotation(Matrix4x4 m) => new[,]
    {
        { (double)m.M11, m.M21, m.M31 },
        { (double)m.M12, m.M22, m.M32 },
        { (double)m.M13, m.M23, m.M33 }
    };

    public static Matrix4x4 FromColumnRotationAndTranslation(double[,] rCol, double x, double y, double z) => new(
        (float)rCol[0, 0], (float)rCol[1, 0], (float)rCol[2, 0], 0f,
        (float)rCol[0, 1], (float)rCol[1, 1], (float)rCol[2, 1], 0f,
        (float)rCol[0, 2], (float)rCol[1, 2], (float)rCol[2, 2], 0f,
        (float)x, (float)y, (float)z, 1f);

    public static Matrix4x4 FromPose6D(PoseAngleFormat format, double x, double y, double z, double rx, double ry, double rz)
    {
        var rCol = RotationFromAngles(format, rx, ry, rz);
        return FromColumnRotationAndTranslation(rCol, x, y, z);
    }

    public static (double X, double Y, double Z, double Rx, double Ry, double Rz) DecomposeMatrix(
        Matrix4x4 matrix,
        PoseAngleFormat outputFormat)
    {
        var effectiveFormat = outputFormat == PoseAngleFormat.Matrix4x4 ? PoseAngleFormat.ZYX_Deg : outputFormat;
        var rCol = ProjectToSo3(ExtractColumnRotation(matrix));
        var (rx, ry, rz) = RotationToAngles(rCol, effectiveFormat);
        return (matrix.M41, matrix.M42, matrix.M43, rx, ry, rz);
    }

    public static double[,] RotationFromAngles(PoseAngleFormat format, double rx, double ry, double rz)
    {
        return format switch
        {
            PoseAngleFormat.ZYX_Deg => Multiply3x3(RotationZ(rz * DegToRad), Multiply3x3(RotationY(ry * DegToRad), RotationX(rx * DegToRad))),
            PoseAngleFormat.XYZ_Deg => Multiply3x3(RotationX(rx * DegToRad), Multiply3x3(RotationY(ry * DegToRad), RotationZ(rz * DegToRad))),
            PoseAngleFormat.ZXZ_Deg => Multiply3x3(RotationZ(rx * DegToRad), Multiply3x3(RotationX(ry * DegToRad), RotationZ(rz * DegToRad))),
            PoseAngleFormat.RotVec_Rad => RotationFromVector(rx, ry, rz),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Requires Euler or RotVec format.")
        };
    }

    public static (double Rx, double Ry, double Rz) RotationToAngles(double[,] rCol, PoseAngleFormat format)
    {
        var r = ProjectToSo3(rCol);
        switch (format)
        {
            case PoseAngleFormat.ZYX_Deg:
            {
                var cosB = Math.Sqrt(r[0, 0] * r[0, 0] + r[1, 0] * r[1, 0]);
                var ry = Math.Atan2(-r[2, 0], cosB);
                double rx, rz;
                if (cosB > GimbalEpsilon)
                {
                    rx = Math.Atan2(r[2, 1], r[2, 2]);
                    rz = Math.Atan2(r[1, 0], r[0, 0]);
                }
                else
                {
                    rx = 0.0;
                    rz = Math.Atan2(-r[0, 1], r[1, 1]);
                }

                return (rx * RadToDeg, ry * RadToDeg, rz * RadToDeg);
            }
            case PoseAngleFormat.XYZ_Deg:
            {
                var cosB = Math.Sqrt(r[0, 0] * r[0, 0] + r[0, 1] * r[0, 1]);
                var ry = Math.Atan2(r[0, 2], cosB);
                double rx, rz;
                if (cosB > GimbalEpsilon)
                {
                    rx = Math.Atan2(-r[1, 2], r[2, 2]);
                    rz = Math.Atan2(-r[0, 1], r[0, 0]);
                }
                else
                {
                    rz = 0.0;
                    rx = Math.Atan2(r[2, 1], r[1, 1]);
                }

                return (rx * RadToDeg, ry * RadToDeg, rz * RadToDeg);
            }
            case PoseAngleFormat.ZXZ_Deg:
            {
                var sinB = Math.Sqrt(r[2, 0] * r[2, 0] + r[2, 1] * r[2, 1]);
                var ry = Math.Atan2(sinB, r[2, 2]);
                double rx, rz;
                if (sinB > GimbalEpsilon)
                {
                    rx = Math.Atan2(r[0, 2], -r[1, 2]);
                    rz = Math.Atan2(r[2, 0], r[2, 1]);
                }
                else
                {
                    rz = 0.0;
                    rx = Math.Atan2(r[1, 0], r[0, 0]);
                }

                return (rx * RadToDeg, ry * RadToDeg, rz * RadToDeg);
            }
            case PoseAngleFormat.RotVec_Rad:
            {
                var (w, x, y, z) = ColumnRotationToUnitQuaternion(r);
                var normV = Math.Sqrt(x * x + y * y + z * z);
                if (normV < 1e-12)
                {
                    return (2.0 * x, 2.0 * y, 2.0 * z);
                }

                var theta = 2.0 * Math.Atan2(normV, w);
                var scale = theta / normV;
                return (x * scale, y * scale, z * scale);
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(format), format, "Requires Euler or RotVec format.");
        }
    }

    public static bool TryParsePose(
        object? raw,
        PoseAngleFormat fallback6DFormat,
        bool allow6D,
        bool requireMatrix4x4,
        out Matrix4x4 pose,
        out string error) =>
        Pose3DInputParser.TryParsePose(raw, fallback6DFormat, allow6D, requireMatrix4x4, out pose, out error);

    public static bool TryConvertFiniteDouble(object? raw, out double value) =>
        Pose3DInputParser.TryConvertFiniteDouble(raw, out value);

    private static double[,] RotationX(double rad)
    {
        var (s, c) = Math.SinCos(rad);
        return new[,] { { 1.0, 0.0, 0.0 }, { 0.0, c, -s }, { 0.0, s, c } };
    }

    private static double[,] RotationY(double rad)
    {
        var (s, c) = Math.SinCos(rad);
        return new[,] { { c, 0.0, s }, { 0.0, 1.0, 0.0 }, { -s, 0.0, c } };
    }

    private static double[,] RotationZ(double rad)
    {
        var (s, c) = Math.SinCos(rad);
        return new[,] { { c, -s, 0.0 }, { s, c, 0.0 }, { 0.0, 0.0, 1.0 } };
    }

    private static double[,] RotationFromVector(double rx, double ry, double rz)
    {
        var thetaSq = rx * rx + ry * ry + rz * rz;
        if (thetaSq < 1e-24)
        {
            return new[,]
            {
                { 1.0 - 0.5 * (ry * ry + rz * rz), -rz + 0.5 * rx * ry, ry + 0.5 * rx * rz },
                { rz + 0.5 * rx * ry, 1.0 - 0.5 * (rx * rx + rz * rz), -rx + 0.5 * ry * rz },
                { -ry + 0.5 * rx * rz, rx + 0.5 * ry * rz, 1.0 - 0.5 * (rx * rx + ry * ry) }
            };
        }

        var theta = Math.Sqrt(thetaSq);
        var ux = rx / theta;
        var uy = ry / theta;
        var uz = rz / theta;
        var (s, c) = Math.SinCos(theta);
        var v = 1.0 - c;

        return new[,]
        {
            { c + ux * ux * v, ux * uy * v - uz * s, ux * uz * v + uy * s },
            { uy * ux * v + uz * s, c + uy * uy * v, uy * uz * v - ux * s },
            { uz * ux * v - uy * s, uz * uy * v + ux * s, c + uz * uz * v }
        };
    }

    private static double[,] Multiply3x3(double[,] a, double[,] b)
    {
        var r = new double[3, 3];
        for (var i = 0; i < 3; i++)
        {
            for (var j = 0; j < 3; j++)
            {
                r[i, j] = a[i, 0] * b[0, j] + a[i, 1] * b[1, j] + a[i, 2] * b[2, j];
            }
        }

        return r;
    }

    private static double[,] ProjectToSo3(double[,] r)
    {
        var (w, x, y, z) = ColumnRotationToUnitQuaternion(r);
        var xx = x * x;
        var yy = y * y;
        var zz = z * z;
        var xy = x * y;
        var xz = x * z;
        var yz = y * z;
        var wx = w * x;
        var wy = w * y;
        var wz = w * z;

        return new[,]
        {
            { 1.0 - 2.0 * (yy + zz), 2.0 * (xy - wz), 2.0 * (xz + wy) },
            { 2.0 * (xy + wz), 1.0 - 2.0 * (xx + zz), 2.0 * (yz - wx) },
            { 2.0 * (xz - wy), 2.0 * (yz + wx), 1.0 - 2.0 * (xx + yy) }
        };
    }

    private static (double W, double X, double Y, double Z) ColumnRotationToUnitQuaternion(double[,] r)
    {
        var trace = r[0, 0] + r[1, 1] + r[2, 2];
        double w, x, y, z;
        if (trace > 0.0)
        {
            var s = Math.Sqrt(trace + 1.0) * 2.0;
            w = 0.25 * s;
            x = (r[2, 1] - r[1, 2]) / s;
            y = (r[0, 2] - r[2, 0]) / s;
            z = (r[1, 0] - r[0, 1]) / s;
        }
        else if (r[0, 0] > r[1, 1] && r[0, 0] > r[2, 2])
        {
            var s = Math.Sqrt(1.0 + r[0, 0] - r[1, 1] - r[2, 2]) * 2.0;
            w = (r[2, 1] - r[1, 2]) / s;
            x = 0.25 * s;
            y = (r[0, 1] + r[1, 0]) / s;
            z = (r[0, 2] + r[2, 0]) / s;
        }
        else if (r[1, 1] > r[2, 2])
        {
            var s = Math.Sqrt(1.0 + r[1, 1] - r[0, 0] - r[2, 2]) * 2.0;
            w = (r[0, 2] - r[2, 0]) / s;
            x = (r[0, 1] + r[1, 0]) / s;
            y = 0.25 * s;
            z = (r[1, 2] + r[2, 1]) / s;
        }
        else
        {
            var s = Math.Sqrt(1.0 + r[2, 2] - r[0, 0] - r[1, 1]) * 2.0;
            w = (r[1, 0] - r[0, 1]) / s;
            x = (r[0, 2] + r[2, 0]) / s;
            y = (r[1, 2] + r[2, 1]) / s;
            z = 0.25 * s;
        }

        var norm = Math.Sqrt(w * w + x * x + y * y + z * z);
        if (norm < 1e-15)
        {
            return (1.0, 0.0, 0.0, 0.0);
        }

        w /= norm;
        x /= norm;
        y /= norm;
        z /= norm;
        if (w < 0.0)
        {
            w = -w;
            x = -x;
            y = -y;
            z = -z;
        }

        return (w, x, y, z);
    }
}
