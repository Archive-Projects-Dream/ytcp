using HorizonForge.Shared;
using HorizonForge.Shared.World;

namespace HorizonForge.Shared.Vision;

/// <summary>
/// Серверный raycast-FOV — прямой потомок HorizonShadows из PR #77:
/// из позиции игрока выпускается пучок лучей, каждый луч гаснет на первом
/// тайле, закрывающем обзор (стена или закрытый шлюз), а все пройденные тайлы
/// считаются видимыми. Окно прозрачно — сквозь него свет проходит.
/// Скрытые тайлы клиенту просто не отправляются — это и есть «тень».
///
/// TODO (фаза 3 плана): заменить пошаговый луч на DDA/Bresenham (устраняет
/// пропуски на диагональных щелях) и распараллелить расчёт через job system
/// пакета Ahwoo.Brutal.Concurrency.
/// </summary>
public static class FieldOfView
{
    public static void ComputeVisible(
        Station station, int originX, int originY, int radius, HashSet<int> visible)
    {
        visible.Clear();
        if (!station.InBounds(originX, originY))
            return;

        TileMap map = station.Map;
        visible.Add(map.Index(originX, originY));

        int rays = Consts.RayCount;
        for (int i = 0; i < rays; i++)
        {
            double angle = 2.0 * Math.PI * i / rays;
            double dx = Math.Cos(angle);
            double dy = Math.Sin(angle);
            double x = originX + 0.5;
            double y = originY + 0.5;

            for (int step = 0; step < radius; step++)
            {
                int tx = (int)x;
                int ty = (int)y;
                if (!station.InBounds(tx, ty))
                    break;

                visible.Add(map.Index(tx, ty));

                if (station.BlocksSight(tx, ty))
                    break; // стена или закрытый шлюз отбросили тень — луч погас

                x += dx;
                y += dy;
            }
        }
    }
}
