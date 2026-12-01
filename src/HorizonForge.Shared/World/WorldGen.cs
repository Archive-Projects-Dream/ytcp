namespace HorizonForge.Shared.World;

/// <summary>
/// Детерминированная генерация тестовой станции: прямоугольный корпус,
/// сетка отсеков с капитальными стенами и дверными проёмами, пилоновые
/// опоры для дополнительных теней.
/// Заготовка на будущее: импорт карт Horizon-Dream (.dmm) отдельным инструментом — фаза 2 плана.
/// </summary>
public static class WorldGen
{
    public static TileMap GenerateStation()
    {
        const int width = 64, height = 40;
        var map = new TileMap(width, height);

        // Корпус станции: рамка стен, внутри пол, снаружи космос.
        for (int y = 4; y <= 35; y++)
        for (int x = 6; x <= 57; x++)
            map[x, y] = TileType.Floor;

        for (int y = 4; y <= 35; y++)
        {
            map[6, y] = TileType.Wall;
            map[57, y] = TileType.Wall;
        }
        for (int x = 6; x <= 57; x++)
        {
            map[x, 4] = TileType.Wall;
            map[x, 35] = TileType.Wall;
        }

        // Вертикальные переборки с дверными проёмами.
        foreach (int wallX in new[] { 18, 30, 42 })
        for (int y = 5; y <= 34; y++)
            map[wallX, y] = IsVerticalDoorGap(y) ? TileType.Door : TileType.Wall;

        // Горизонтальные переборки с дверными проёмами.
        foreach (int wallY in new[] { 16, 26 })
        for (int x = 7; x <= 56; x++)
            map[x, wallY] = IsHorizontalDoorGap(x) ? TileType.Door : TileType.Wall;

        // Пилоны в отсеках — дополнительные источники теней для FOV.
        foreach (var (pillarX, pillarY) in new[]
                 { (12, 10), (12, 30), (50, 10), (50, 30), (24, 21), (36, 21) })
        {
            map[pillarX, pillarY] = TileType.Wall;
        }

        return map;
    }

    private static bool IsVerticalDoorGap(int y) => y is 10 or 11 or 22 or 23;

    private static bool IsHorizontalDoorGap(int x) =>
        x is 12 or 13 or 24 or 25 or 36 or 37 or 48 or 49;
}
