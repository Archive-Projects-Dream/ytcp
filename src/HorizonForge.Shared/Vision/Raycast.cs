namespace HorizonForge.Shared.Vision;

/// <summary>Точка в тайловых координатах: целое — граница тайла, x + 0.5 — центр тайла x.</summary>
public readonly record struct Vec2(float X, float Y)
{
    public static Vec2 operator -(Vec2 a, Vec2 b) => new(a.X - b.X, a.Y - b.Y);
    public static Vec2 operator +(Vec2 a, Vec2 b) => new(a.X + b.X, a.Y + b.Y);
    public static Vec2 operator *(Vec2 a, float k) => new(a.X * k, a.Y * k);

    public float Length() => MathF.Sqrt(X * X + Y * Y);
}

/// <summary>
/// DDA-луч по сетке (Amanatides–Woo): идёт по клеткам ровно вдоль направления,
/// входя в каждую ровно один раз, без пропусков на диагоналях. Используется и
/// сервером (FOV: какие тайлы видимы), и клиентом (точный полигон тени).
/// Это и есть «raycast» механики HorizonShadows — общий для обеих сторон.
/// </summary>
public static class Raycast
{
    /// <summary>
    /// Пройти луч от (px, py) в направлении (dx, dy) (любой длины) не дальше maxDistance.
    /// Для каждой клетки, в которую луч входит, вызывается visit(cx, cy, enterDistance).
    /// Луч гаснет на первой клетке, где blocksSight(cx, cy) = true, на границе карты
    /// (blocksSight должен вернуть true вне карты) или на расстоянии maxDistance.
    /// Возвращает расстояние до точки остановки в тайлах.
    /// </summary>
    public static float Walk(
        float px, float py, float dx, float dy, float maxDistance,
        Func<int, int, bool> blocksSight, Action<int, int, float>? visit = null)
    {
        int cx = (int)MathF.Floor(px);
        int cy = (int)MathF.Floor(py);
        int stepX = dx > 0 ? 1 : dx < 0 ? -1 : 0;
        int stepY = dy > 0 ? 1 : dy < 0 ? -1 : 0;

        float tMaxX = stepX == 0 ? float.PositiveInfinity
            : (stepX > 0 ? cx + 1 - px : px - cx) / MathF.Abs(dx);
        float tMaxY = stepY == 0 ? float.PositiveInfinity
            : (stepY > 0 ? cy + 1 - py : py - cy) / MathF.Abs(dy);
        float tDeltaX = stepX == 0 ? float.PositiveInfinity : 1f / MathF.Abs(dx);
        float tDeltaY = stepY == 0 ? float.PositiveInfinity : 1f / MathF.Abs(dy);

        // Стартовая клетка: считается пройденной, но не может загородить луч сама себе.
        visit?.Invoke(cx, cy, 0f);

        while (true)
        {
            float t;
            if (tMaxX < tMaxY)
            {
                t = tMaxX;
                tMaxX += tDeltaX;
                cx += stepX;
            }
            else
            {
                t = tMaxY;
                tMaxY += tDeltaY;
                cy += stepY;
            }

            if (t > maxDistance)
                return maxDistance;

            visit?.Invoke(cx, cy, t);

            if (blocksSight(cx, cy))
                return t;
        }
    }
}
