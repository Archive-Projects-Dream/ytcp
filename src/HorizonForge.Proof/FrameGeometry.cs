using System.Runtime.InteropServices;
using Brutal.Numerics;

namespace HorizonForge.Proof;

/// <summary>Вершина 3D-геометрии кадра: позиция, нормаль и цвет с альфой. Мировые координаты.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct V3
{
    public float3 Position;
    public float3 Normal;
    public float4 Color;

    public V3(float3 position, float3 normal, float4 color)
    {
        Position = position;
        Normal = normal;
        Color = color;
    }
}

/// <summary>
/// Сборка кадра в один вершинный буфер: все вершины — сразу в мировых координатах
/// (модельных матриц нет, push constant — только viewProj). Для greybox с парой
/// сотен боксов это самый простой и честный путь; переносить трансформации в шейдер
/// будем на этапе, когда объектов станет много. Непрозрачные и полупрозрачные части
/// копятся раздельно и рисуются двумя draw call (сперва непрозрачные).
/// </summary>
public sealed class FrameGeometry
{
    public const int MaxVertices = 32 * 1024;

    private readonly V3[] _opaque = new V3[MaxVertices];
    private readonly V3[] _translucent = new V3[MaxVertices];

    public int OpaqueCount { get; private set; }

    public int TranslucentCount { get; private set; }

    public ReadOnlySpan<V3> Opaque => _opaque.AsSpan(0, OpaqueCount);

    public ReadOnlySpan<V3> Translucent => _translucent.AsSpan(0, TranslucentCount);

    public int TotalCount => OpaqueCount + TranslucentCount;

    public void BeginFrame()
    {
        OpaqueCount = 0;
        TranslucentCount = 0;
    }

    /// <summary>Ориентированный бокс: центр + три полуоси-вектора (вместе задают и поворот).</summary>
    public void AddBox(
        float3 center,
        float3 halfU,
        float3 halfV,
        float3 halfW,
        float4 color,
        bool translucent
    )
    {
        Span<float3> corners =
        [
            center - halfU - halfV - halfW,
            center + halfU - halfV - halfW,
            center + halfU + halfV - halfW,
            center - halfU + halfV - halfW,
            center - halfU - halfV + halfW,
            center + halfU - halfV + halfW,
            center + halfU + halfV + halfW,
            center - halfU + halfV + halfW,
        ];
        AddQuad(corners[0], corners[1], corners[2], corners[3], -halfW, color, translucent);
        AddQuad(corners[5], corners[4], corners[7], corners[6], halfW, color, translucent);
        AddQuad(corners[4], corners[0], corners[3], corners[7], -halfU, color, translucent);
        AddQuad(corners[1], corners[5], corners[6], corners[2], halfU, color, translucent);
        AddQuad(corners[4], corners[5], corners[1], corners[0], -halfV, color, translucent);
        AddQuad(corners[3], corners[2], corners[6], corners[7], halfV, color, translucent);
    }

    private void AddQuad(float3 a, float3 b, float3 c, float3 d, float3 normal, float4 color, bool translucent)
    {
        var n = Math3.Norm(normal);
        Span<float3> points = [a, b, c, a, c, d];
        for (var i = 0; i < points.Length; i++)
            AddVertex(points[i], n, color, translucent);
    }

    private void AddVertex(float3 position, float3 normal, float4 color, bool translucent)
    {
        var target = translucent ? _translucent : _opaque;
        var count = translucent ? TranslucentCount : OpaqueCount;
        if (count >= MaxVertices)
            return;
        target[count] = new V3(position, normal, color);
        if (translucent)
            TranslucentCount++;
        else
            OpaqueCount++;
    }
}
