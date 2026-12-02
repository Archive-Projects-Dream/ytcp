using HorizonForge.Shared;
using HorizonForge.Shared.World;

namespace HorizonForge.Shared.Vision;

/// <summary>
/// Серверный raycast-FOV — прямой потомок HorizonShadows из PR #77:
/// из центра игрока выпускается пучок лучей (DDA по сетке), каждый луч гаснет
/// на первом тайле, закрывающем обзор (стена или закрытый шлюз), а все клетки,
/// через которые он прошёл, считаются видимыми. Окно прозрачно — свет проходит.
/// Скрытые тайлы клиенту просто не отправляются — это и есть «тень».
///
/// Тот же <see cref="Raycast.Walk"/> использует клиент для точного полигона тени
/// (<see cref="ShadowPolygon"/>), поэтому картинка и данные не расходятся.
/// </summary>
public static class FieldOfView
{
    /// <summary>Лучей на игрока за тик: один луч на полградуса.</summary>
    public const int Rays = 720;

    public static void ComputeVisible(
        Station station, int originX, int originY, int originZ, int radius, HashSet<int> visible)
    {
        visible.Clear();
        TileMap map = station.Level(originZ);
        if (!map.InBounds(originX, originY))
            return;

        float px = originX + 0.5f;
        float py = originY + 0.5f;

        bool Blocks(int cx, int cy) =>
            !map.InBounds(cx, cy) || station.BlocksSight(originZ, cx, cy);

        void Visit(int cx, int cy, float _)
        {
            if (map.InBounds(cx, cy))
                visible.Add(map.Index(cx, cy));
        }

        for (int i = 0; i < Rays; i++)
        {
            double angle = 2.0 * Math.PI * i / Rays;
            Raycast.Walk(px, py, (float)Math.Cos(angle), (float)Math.Sin(angle), radius, Blocks, Visit);
        }
    }
}
