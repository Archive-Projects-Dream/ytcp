using HorizonForge.Shared.Vision;

namespace HorizonForge.Shared.World;

/// <summary>
/// Детерминированная генерация тестовой станции из трёх уровней:
///   0 — земля: корпус станции, рассечённый улицей под открытым небом (Outdoor);
///   1 — мост над западной половиной улицы (Floor с окнами) и открытое небо над восточной,
///       где ходит летающая техника;
///   2 — верхняя палуба над мостом.
/// Лестницы стоят на одинаковых (x, y) соседних уровней, поэтому шаг на StairsUp
/// переносит наверх, а StairsDown — вниз. Заготовка на будущее: импорт карт
/// Horizon-Dream (.dmm) отдельным инструментом — фаза 2 плана.
/// </summary>
public static class WorldGen
{
    public const int Width = 64;
    public const int Height = 40;

    /// <summary>Ряды улицы (включительно): 19..22 — между горизонтальными переборками 16 и 26.</summary>
    public const int StreetTop = 19;
    public const int StreetBottom = 22;

    /// <summary>Точка входа игроков — середина улицы, под открытым небом.</summary>
    public const int SpawnX = 32;
    public const int SpawnY = 20;

    /// <summary>
    /// Лестницы с земли на мост (под плитой моста x=14..32). Стоят в стороне от
    /// осевой линии улицы (ряд 20) и от прохода по мосту, чтобы не «срабатывать»
    /// просто при ходьбе мимо.
    /// </summary>
    public static readonly (int X, int Y)[] GroundStairs = [(20, 19), (26, 22)];

    /// <summary>Лестница с моста на верхнюю палубу (в стороне от прохода).</summary>
    public static readonly (int X, int Y) BridgeStairsUp = (23, 21);

    public static Station GenerateStation() => new([GenerateGround(), GenerateSkybridge(), GenerateUpperDeck()]);

    /// <summary>
    /// Летающая техника над восточной половиной улицы (там над уровнем 1 открытое небо).
    /// Координаты — центры тайлов: 19.5 — середина ряда 19.
    /// </summary>
    public static List<Vehicle> CreateVehicles() =>
    [
        new Vehicle(
            1, 0, 1,
            new Vec2(34.5f, 19.5f),
            [new Vec2(34.5f, 19.5f), new Vec2(50.5f, 19.5f), new Vec2(50.5f, 22.5f), new Vec2(34.5f, 22.5f)],
            speedTilesPerSecond: 3.2f),
        new Vehicle(
            2, 1, 1,
            new Vec2(46.5f, 18.5f),
            [new Vec2(46.5f, 18.5f), new Vec2(46.5f, 23.5f)],
            speedTilesPerSecond: 2.4f),
    ];

    private static TileMap GenerateGround()
    {
        var map = new TileMap(Width, Height);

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

        // Панорамные окна в космос: верхняя стенка корпуса — видно пустоту.
        for (int x = 24; x <= 39; x++)
            map[x, 4] = TileType.Glass;

        // Улица под открытым небом: полоса через весь корпус.
        for (int y = StreetTop; y <= StreetBottom; y++)
        for (int x = 7; x <= 56; x++)
            map[x, y] = TileType.Outdoor;

        // Вертикальные переборки с дверными проёмами и окнами рядом:
        // сквозь стекло видно соседний отсек, но не пройти. Через улицу — ворота.
        foreach (int wallX in new[] { 18, 30, 42 })
        for (int y = 5; y <= 34; y++)
            map[wallX, y] = VerticalBulkheadTile(y);

        // Горизонтальные переборки с дверными проёмами и окнами.
        foreach (int wallY in new[] { 16, 26 })
        for (int x = 7; x <= 56; x++)
            map[x, wallY] = HorizontalBulkheadTile(x);

        // Пилоны в отсеках и на улице — дополнительные источники теней для FOV.
        foreach (var (pillarX, pillarY) in new[]
                 { (12, 10), (12, 30), (50, 10), (50, 30), (24, 21), (36, 21) })
        {
            map[pillarX, pillarY] = TileType.Wall;
        }

        // Терминалы с зелёными экранами — цветовые акценты, как в референсе.
        foreach (var (screenX, screenY) in new[]
                 { (10, 8), (10, 31), (50, 8), (50, 31), (24, 12), (36, 28) })
            map[screenX, screenY] = TileType.Screen;

        // Лестницы на мост.
        foreach ((int x, int y) in GroundStairs)
            map[x, y] = TileType.StairsUp;

        return map;
    }

    /// <summary>Мост над западной половиной улицы: плита с окнами, двумя лестницами вниз и одной вверх.</summary>
    private static TileMap GenerateSkybridge()
    {
        var map = new TileMap(Width, Height); // всё Space — открытое небо над улицей
        const int left = 14, right = 32, top = 18, bottom = 23;

        for (int y = top; y <= bottom; y++)
        for (int x = left; x <= right; x++)
            map[x, y] = TileType.Floor;

        for (int y = top; y <= bottom; y++)
        {
            map[left, y] = TileType.Wall;
            map[right, y] = TileType.Wall;
        }
        for (int x = left; x <= right; x++)
        {
            map[x, top] = x is >= 18 and <= 28 ? TileType.Glass : TileType.Wall;
            map[x, bottom] = x is >= 18 and <= 28 ? TileType.Glass : TileType.Wall;
        }

        map[17, 19] = TileType.Wall;
        map[29, 22] = TileType.Wall;
        map[15, 20] = TileType.Screen;

        foreach ((int x, int y) in GroundStairs)
            map[x, y] = TileType.StairsDown;
        map[BridgeStairsUp.X, BridgeStairsUp.Y] = TileType.StairsUp;

        return map;
    }

    /// <summary>Верхняя палуба над мостом: маленький отсек с окном и лестницей вниз.</summary>
    private static TileMap GenerateUpperDeck()
    {
        var map = new TileMap(Width, Height);
        const int left = 16, right = 24, top = 19, bottom = 22;

        for (int y = top; y <= bottom; y++)
        for (int x = left; x <= right; x++)
            map[x, y] = TileType.Floor;

        for (int y = top; y <= bottom; y++)
        {
            map[left, y] = TileType.Wall;
            map[right, y] = TileType.Wall;
        }
        for (int x = left; x <= right; x++)
        {
            map[x, top] = x is >= 18 and <= 22 ? TileType.Glass : TileType.Wall;
            map[x, bottom] = TileType.Wall;
        }

        map[18, 21] = TileType.Wall;
        map[17, 20] = TileType.Screen;
        map[BridgeStairsUp.X, BridgeStairsUp.Y] = TileType.StairsDown;

        return map;
    }

    private static bool IsVerticalDoorGap(int y) => y is 10 or 11 or 20 or 22;

    private static bool IsHorizontalDoorGap(int x) =>
        x is 12 or 13 or 24 or 25 or 36 or 37 or 48 or 49;

    /// <summary>Тайл вертикальной переборки: шлюз в проёме, окна — рядом с проёмами.</summary>
    private static TileType VerticalBulkheadTile(int y) =>
        IsVerticalDoorGap(y) ? TileType.Door
        : y is 8 or 9 or 12 or 13 or 19 or 21 ? TileType.Glass
        : TileType.Wall;

    /// <summary>Тайл горизонтальной переборки: шлюз в проёме, окна — между отсеками.</summary>
    private static TileType HorizontalBulkheadTile(int x) =>
        IsHorizontalDoorGap(x) ? TileType.Door
        : x is >= 20 and <= 23 or >= 44 and <= 47 ? TileType.Glass
        : TileType.Wall;
}
