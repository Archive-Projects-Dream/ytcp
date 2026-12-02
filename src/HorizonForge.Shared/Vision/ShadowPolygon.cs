using HorizonForge.Shared.World;

namespace HorizonForge.Shared.Vision;

/// <summary>
/// Точный полигон видимости («света») вокруг игрока — то, во что превращаются
/// серверные лучи на экране. Вместо тайлового «виден / не виден» клиент получает
/// геометрию: лучи выпускаются во все углы блокирующих тайлов (±малый угол, чтобы
/// захватить обе стороны угла) плюс фоновые лучи по кругу, каждый проходит DDA
/// до первого препятствия или радиуса обзора. Точки отсортированы по углу,
/// полигон замкнут (последнее ребро — к первой точке).
/// </summary>
public static class ShadowPolygon
{
    /// <summary>Шаг фоновых лучей в градусах — чтобы граница радиуса обзора была плавной дугой.</summary>
    private const float BackgroundStepDegrees = 3f;

    /// <summary>Угловое отклонение для лучей «вбок от угла» (рад).</summary>
    private const float Epsilon = 0.0006f;

    public static List<Vec2> Build(Station station, int originX, int originY, int originZ, int radius)
    {
        TileMap map = station.Level(originZ);
        float px = originX + 0.5f;
        float py = originY + 0.5f;

        bool Blocks(int cx, int cy) =>
            !map.InBounds(cx, cy) || station.BlocksSight(originZ, cx, cy);

        // 1. Кандидаты по углам: все углы блокирующих тайлов в квадрате обзора, по три луча на угол.
        var angles = new List<float>(2048);
        for (int cy = originY - radius; cy <= originY + radius + 1; cy++)
        for (int cx = originX - radius; cx <= originX + radius + 1; cx++)
        {
            if (!map.InBounds(cx, cy) || !station.BlocksSight(originZ, cx, cy))
                continue;

            for (int corner = 0; corner < 4; corner++)
            {
                float ex = cx + ((corner & 1) == 0 ? 0 : 1);
                float ey = cy + ((corner & 2) == 0 ? 0 : 1);
                float a = MathF.Atan2(ey - py, ex - px);
                angles.Add(Normalize(a - Epsilon));
                angles.Add(Normalize(a));
                angles.Add(Normalize(a + Epsilon));
            }
        }

        // 2. Фоновые лучи по кругу.
        for (float degrees = 0; degrees < 360; degrees += BackgroundStepDegrees)
            angles.Add(degrees * MathF.PI / 180f);

        angles.Sort();

        // 3. Каждый угол — до первого препятствия; дубли углов пропускаем.
        var points = new List<Vec2>(angles.Count);
        float previous = float.NegativeInfinity;
        foreach (float angle in angles)
        {
            if (angle - previous < 1e-6f)
                continue;
            previous = angle;

            float cos = MathF.Cos(angle);
            float sin = MathF.Sin(angle);
            float distance = Raycast.Walk(px, py, cos, sin, radius, Blocks);
            points.Add(new Vec2(px + cos * distance, py + sin * distance));
        }

        return points;
    }

    private static float Normalize(float angle)
    {
        double a = angle % (2.0 * Math.PI);
        if (a < 0)
            a += 2.0 * Math.PI;
        return (float)a;
    }
}
