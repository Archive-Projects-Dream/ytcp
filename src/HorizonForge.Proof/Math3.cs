using System.Runtime.InteropServices;
using Brutal.Numerics;

namespace HorizonForge.Proof;

/// <summary>
/// Своя минимальная математика 3D для Spatial Proof: матрица 4×4 и повороты направлений.
/// Никаких предположений о соглашениях Brutal.Numerics не делаем — только проверенные
/// операции float3/floatQuat (сложение, умножение на скаляр, Cross/Length из сэмплов).
/// Конвенция матрицы: row-major, умножение M * v (перенос в строке R3) — как в GLSL-шейдерах.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct Mat4
{
    public float4 R0;
    public float4 R1;
    public float4 R2;
    public float4 R3;

    public static readonly Mat4 Identity = new()
    {
        R0 = new float4(1, 0, 0, 0),
        R1 = new float4(0, 1, 0, 0),
        R2 = new float4(0, 0, 1, 0),
        R3 = new float4(0, 0, 0, 1),
    };

    /// <summary>Композиция: (a * b) * v = a * (b * v) — сначала b, потом a.</summary>
    public static Mat4 operator *(in Mat4 a, in Mat4 b)
    {
        var result = new Mat4();
        MultiplyRow(in a, in b, 0, out result.R0);
        MultiplyRow(in a, in b, 1, out result.R1);
        MultiplyRow(in a, in b, 2, out result.R2);
        MultiplyRow(in a, in b, 3, out result.R3);
        return result;

        static void MultiplyRow(in Mat4 left, in Mat4 right, int row, out float4 outRow)
        {
            Span<float> values = stackalloc float[4];
            var l = row switch
            {
                0 => left.R0,
                1 => left.R1,
                2 => left.R2,
                _ => left.R3,
            };
            ref readonly var r0 = ref right.R0;
            ref readonly var r1 = ref right.R1;
            ref readonly var r2 = ref right.R2;
            ref readonly var r3 = ref right.R3;
            for (var column = 0; column < 4; column++)
            {
                values[column] =
                    l.X * At(in r0, column)
                    + l.Y * At(in r1, column)
                    + l.Z * At(in r2, column)
                    + l.W * At(in r3, column);
            }
            outRow = new float4(values[0], values[1], values[2], values[3]);
        }

        static float At(in float4 vector, int index) => index switch
        {
            0 => vector.X,
            1 => vector.Y,
            2 => vector.Z,
            _ => vector.W,
        };
    }
}

public static class Math3
{
    public const float Epsilon = 1e-6f;

    /// <summary>Безопасная длина: 0 для нулевого вектора.</summary>
    public static float Len(float3 v) => v.Length();

    public static float3 Norm(float3 v)
    {
        var length = v.Length();
        return length < Epsilon ? new float3(0, 0, 0) : v * (1f / length);
    }

    public static float Dot(float3 a, float3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    public static float3 Cross(float3 a, float3 b) => float3.Cross(a, b);

    /// <summary>Поворот вектора v вокруг единичной оси axis на угол angle (радианы), Родригес.</summary>
    public static float3 RotateAroundAxis(float3 v, float3 axis, float angle)
    {
        var c = MathF.Cos(angle);
        var s = MathF.Sin(angle);
        return v * c + Cross(axis, v) * s + axis * (Dot(axis, v) * (1f - c));
    }

    /// <summary>
    /// Повернуть единичное направление a к единичному b не более чем на maxRadians.
    /// Возвращает b, если угол меньше лимита. a и b должны быть нормализованы.
    /// </summary>
    public static float3 RotateTowards(float3 a, float3 b, float maxRadians)
    {
        var dot = Math.Clamp(Dot(a, b), -1f, 1f);
        var angle = MathF.Acos(dot);
        if (angle <= maxRadians || angle < 1e-5f)
            return b;
        var axis = Norm(Cross(a, b));
        if (axis.Length() < Epsilon)
        {
            // Противоположные векторы: любая перпендикулярная ось.
            var helper = MathF.Abs(a.Y) < 0.9f ? new float3(0, 1, 0) : new float3(1, 0, 0);
            axis = Norm(Cross(a, helper));
        }
        return RotateAroundAxis(a, axis, maxRadians);
    }

    /// <summary>Сферическая интерполяция единичных направлений.</summary>
    public static float3 SlerpDirection(float3 a, float3 b, float t)
    {
        var dot = Math.Clamp(Dot(a, b), -1f, 1f);
        var angle = MathF.Acos(dot);
        if (angle < 1e-5f)
            return b;
        var sin = MathF.Sin(angle);
        var wa = MathF.Sin((1f - t) * angle) / sin;
        var wb = MathF.Sin(t * angle) / sin;
        return Norm(a * wa + b * wb);
    }

    /// <summary>Поворот вектора кватернионом (без предположений об API floatQuat).</summary>
    public static float3 Rotate(floatQuat q, float3 v)
    {
        var qv = new float3(q.X, q.Y, q.Z);
        var uv = Cross(qv, v);
        var uuv = Cross(qv, uv);
        return v + (uv * q.W + uuv) * 2f;
    }

    /// <summary>
    /// Матрица вида «камера смотрит из eye на target, верх — up».
    /// Конвенция M * v (GLSL): строки матрицы — базис камеры.
    /// </summary>
    public static Mat4 LookAt(float3 eye, float3 target, float3 up)
    {
        var forward = Norm(target - eye);
        var right = Norm(Cross(forward, up));
        var trueUp = Cross(right, forward);
        var m = Mat4.Identity;
        m.R0 = new float4(right.X, right.Y, right.Z, -Dot(right, eye));
        m.R1 = new float4(trueUp.X, trueUp.Y, trueUp.Z, -Dot(trueUp, eye));
        m.R2 = new float4(-forward.X, -forward.Y, -forward.Z, Dot(forward, eye));
        return m;
    }

    /// <summary>
    /// Перспективная матрица сразу под Vulkan: Y перевёрнут, глубина 0..1, fovY в радианах.
    /// Правая система: камера смотрит вдоль -Z, w_clip = -z_view (положителен для видимых точек).
    /// </summary>
    public static Mat4 PerspectiveVulkan(float fovY, float aspect, float near, float far)
    {
        var f = 1f / MathF.Tan(fovY * 0.5f);
        var m = new Mat4();
        m.R0 = new float4(f / aspect, 0, 0, 0);
        m.R1 = new float4(0, -f, 0, 0);
        m.R2 = new float4(0, 0, -far / (far - near), -near * far / (far - near));
        m.R3 = new float4(0, 0, -1, 0);
        return m;
    }

    /// <summary>Кватернион поворота от единичного направления from к to.</summary>
    public static floatQuat FromToRotation(float3 from, float3 to)
    {
        var f = Norm(from);
        var t = Norm(to);
        var dot = Math.Clamp(Dot(f, t), -1f, 1f);
        if (dot > 1f - 1e-4f)
            return floatQuat.Identity;
        if (dot < -1f + 1e-4f)
        {
            // Противоположные: поворот на 180° вокруг любой оси, перпендикулярной from.
            var helper = MathF.Abs(f.X) < 0.9f ? new float3(1, 0, 0) : new float3(0, 0, 1);
            var axis = Norm(Cross(f, helper));
            return new floatQuat(axis.X, axis.Y, axis.Z, 0f);
        }
        var cross = Cross(f, t);
        var s = MathF.Sqrt((1f + dot) * 2f);
        var q = new floatQuat(cross.X / s, cross.Y / s, cross.Z / s, s * 0.5f);
        var length = MathF.Sqrt(q.X * q.X + q.Y * q.Y + q.Z * q.Z + q.W * q.W);
        return new floatQuat(q.X / length, q.Y / length, q.Z / length, q.W / length);
    }

    /// <summary>Точка треугольной грани в мировые координаты уже не переводится: геометрия кадра собирается в мировых координатах.</summary>
    public static bool NearlyParallel(float3 a, float3 b, float threshold = 0.001f) =>
        MathF.Abs(Dot(Norm(a), Norm(b))) > 1f - threshold;

    /// <summary>
    /// Расстояние до пересечения луча с осевым боксом (AABB), метод слэбов.
    /// direction должен быть нормализован; возвращает false, если луч мимо бокса.
    /// Если начало внутри бокса, distance = 0 (считаем immediate попаданием —
    /// для коллизии камеры это и нужно: не выпускать глаз внутрь плиты).
    /// </summary>
    public static bool RayBoxDistance(float3 origin, float3 direction, float3 center, float3 half, out float distance)
    {
        var tMin = 0f;
        var tMax = float.MaxValue;
        if (!Slab(origin.X, direction.X, center.X - half.X, center.X + half.X, ref tMin, ref tMax)
            || !Slab(origin.Y, direction.Y, center.Y - half.Y, center.Y + half.Y, ref tMin, ref tMax)
            || !Slab(origin.Z, direction.Z, center.Z - half.Z, center.Z + half.Z, ref tMin, ref tMax))
        {
            distance = 0f;
            return false;
        }
        distance = MathF.Max(tMin, 0f);
        return tMax >= distance;

        // Одна ось метода слэбов: пересечение отрезков [t1, t2] по всем осям.
        static bool Slab(float o, float d, float low, float high, ref float tMin, ref float tMax)
        {
            if (MathF.Abs(d) < 1e-9f)
                return o >= low && o <= high; // луч параллелен оси: начало должно быть внутри слоя
            var t1 = (low - o) / d;
            var t2 = (high - o) / d;
            if (t1 > t2)
                (t1, t2) = (t2, t1);
            tMin = MathF.Max(tMin, t1);
            tMax = MathF.Min(tMax, t2);
            return tMin <= tMax;
        }
    }
}
