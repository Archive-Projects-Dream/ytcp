using Brutal.Numerics;
using Xunit;
using HorizonForge.Proof;

namespace HorizonForge.Tests.Bots;

/// <summary>
/// Бот «MathProver»: юнит-проверки математики прототипа (Math3) — повороты
/// направлений с лимитом угла, кватернионы FromToRotation, нормализация,
/// slerp и конвенции матриц камеры (LookAt, PerspectiveVulkan). Рендер и Jolt
/// строятся на этих функциях, поэтому ошибки здесь дешевле ловить тестом.
/// </summary>
public sealed class MathBot
{
    private const float Tolerance = 1e-4f;

    [Fact(DisplayName = "математика: Norm — нулевой вектор и обычный")]
    public void NormHandlesZeroAndRegular()
    {
        var zero = Math3.Norm(new float3(0, 0, 0));
        Assert.True((zero - new float3(0, 0, 0)).Length() < Tolerance, "Norm(0) должен быть 0");

        var unit = Math3.Norm(new float3(3, 4, 0));
        Assert.True(MathF.Abs(unit.X - 0.6f) < Tolerance && MathF.Abs(unit.Y - 0.8f) < Tolerance,
            $"Norm(3,4,0) = ({unit.X}, {unit.Y})");
    }

    [Fact(DisplayName = "математика: RotateTowards — лимит угла, точное попадание, разворот на 180°")]
    public void RotateTowardsRespectsLimit()
    {
        var from = new float3(1, 0, 0);
        var to = new float3(0, 1, 0); // 90° от from

        // Малый лимит: поворот ровно на лимит, результат единичный.
        var small = Math3.RotateTowards(from, to, 0.1f);
        Assert.True(MathF.Abs(small.Length() - 1f) < Tolerance, "результат не единичный");
        var angle = MathF.Acos(Math.Clamp(Math3.Dot(small, from), -1, 1));
        Assert.True(MathF.Abs(angle - 0.1f) < 5e-3f, $"угол {angle:F4} вместо 0.1");

        // Большой лимит: сразу цель.
        var big = Math3.RotateTowards(from, to, 2f);
        Assert.True(Math3.Dot(big, to) > 1f - Tolerance, "не достиг цели при большом лимите");

        // Противоположные направления (вверх → вниз): ось любая, от начала — на лимит,
        // и шаг реально приближает к цели (dot с b растёт от -1).
        var flipped = Math3.RotateTowards(new float3(0, 1, 0), new float3(0, -1, 0), 0.1f);
        Assert.True(MathF.Abs(flipped.Length() - 1f) < Tolerance, "разворот: не единичный");
        var fromStart = MathF.Acos(Math.Clamp(Math3.Dot(flipped, new float3(0, 1, 0)), -1, 1));
        Assert.True(MathF.Abs(fromStart - 0.1f) < 5e-3f,
            $"разворот: от начала {fromStart:F4} вместо 0.1");
        Assert.True(Math3.Dot(flipped, new float3(0, -1, 0)) > -0.996f,
            $"разворот не приблизил к цели: dot={Math3.Dot(flipped, new float3(0, -1, 0)):F4}, а должно стать ~−cos(0.1)");
    }

    [Fact(DisplayName = "математика: FromToRotation — поворот переводит from в to")]
    public void FromToRotationMapsVectors()
    {
        var cases = new[]
        {
            (new float3(0, 1, 0), new float3(1, 0, 0)),
            (new float3(0, 0, -1), new float3(0, 1, 0)),
            (new float3(1, 1, 0), new float3(-1, 1, 1)), // неколлинеарные
            (new float3(0, 1, 0), new float3(0, 1, 0)), // Identity-случай
        };
        foreach (var (from, to) in cases)
        {
            var q = Math3.FromToRotation(from, to);
            var rotated = Math3.Rotate(q, from);
            var target = Math3.Norm(to);
            Assert.True(Math3.Dot(Math3.Norm(rotated), target) > 1f - 1e-3f,
                $"FromToRotation({from.X},{from.Y},{from.Z} → {to.X},{to.Y},{to.Z}) не перевёл вектор");
        }

        // Разворот на 180°: любой перпендикулярной осью, но вектор должен перевернуться.
        var halfTurn = Math3.FromToRotation(new float3(0, 1, 0), new float3(0, -1, 0));
        var flipped = Math3.Rotate(halfTurn, new float3(0, 1, 0));
        Assert.True(Math3.Dot(flipped, new float3(0, -1, 0)) > 1f - 1e-3f, "разворот на 180° не перевернул вектор");
    }

    [Fact(DisplayName = "математика: SlerpDirection — концы и середина")]
    public void SlerpDirectionEndsAndMiddle()
    {
        var a = new float3(1, 0, 0);
        var b = new float3(0, 1, 0);

        var atZero = Math3.SlerpDirection(a, b, 0f);
        Assert.True(Math3.Dot(atZero, a) > 1f - Tolerance, "slerp(0) != a");
        var atOne = Math3.SlerpDirection(a, b, 1f);
        Assert.True(Math3.Dot(atOne, b) > 1f - Tolerance, "slerp(1) != b");

        var middle = Math3.SlerpDirection(a, b, 0.5f);
        Assert.True(MathF.Abs(middle.Length() - 1f) < Tolerance, "slerp середина не единичная");
        Assert.True(MathF.Abs(Math3.Dot(middle, a) - MathF.Cos(MathF.PI / 4)) < 1e-3f,
            $"slerp(0.5) не посередине: dot={Math3.Dot(middle, a):F4}");
    }

    [Fact(DisplayName = "математика: LookAt — eye в начале вида, взгляд перед камерой")]
    public void LookAtPutsEyeAtOrigin()
    {
        var eye = new float3(1, 2, 3);
        var view = Math3.LookAt(eye, eye + new float3(0, 0, -1), new float3(0, 1, 0));

        var eyeView = Mul(view, eye, 1f);
        Assert.True(MathF.Abs(eyeView.X) < Tolerance && MathF.Abs(eyeView.Y) < Tolerance &&
                    MathF.Abs(eyeView.Z) < Tolerance && MathF.Abs(eyeView.W - 1f) < Tolerance,
            "eye не в начале координат вида");

        // Точка в 1 м перед камерой: в виде это -Z (камера смотрит вдоль -Z, w = -z = 1 > 0).
        var aheadView = Mul(view, eye + new float3(0, 0, -1), 1f);
        Assert.True(MathF.Abs(aheadView.Z + 1f) < Tolerance && MathF.Abs(aheadView.W - 1f) < Tolerance,
            $"точка перед камерой: z={aheadView.Z:F3}, w={aheadView.W:F3} — ожидалось z=-1, w=1");
    }

    [Fact(DisplayName = "математика: PerspectiveVulkan — Y перевёрнут, w = расстояние")]
    public void PerspectiveVulkanFlipsY()
    {
        var projection = Math3.PerspectiveVulkan(MathF.PI / 2f, 2f, 0.1f, 100f);

        Assert.True(MathF.Abs(projection.R0.X - 0.5f) < Tolerance, "R0.X = f/aspect = 0.5");
        Assert.True(MathF.Abs(projection.R1.Y + 1f) < Tolerance, "R1.Y = -f (Y перевёрнут для Vulkan)");

        // Точка в 1 м перед камерой: w_clip = -z_view = 1.
        var w = projection.R3.X * 0 + projection.R3.Y * 0 + projection.R3.Z * -1f + projection.R3.W * 1f;
        Assert.True(MathF.Abs(w - 1f) < Tolerance, $"w_clip = {w:F3} вместо 1");
    }

    private static float4 Mul(in Mat4 m, float3 p, float w) =>
        new(
            m.R0.X * p.X + m.R0.Y * p.Y + m.R0.Z * p.Z + m.R0.W * w,
            m.R1.X * p.X + m.R1.Y * p.Y + m.R1.Z * p.Z + m.R1.W * w,
            m.R2.X * p.X + m.R2.Y * p.Y + m.R2.Z * p.Z + m.R2.W * w,
            m.R3.X * p.X + m.R3.Y * p.Y + m.R3.Z * p.Z + m.R3.W * w
        );
}
