namespace HorizonForge.Shared.World;

/// <summary>
/// Типы тайлов. Соответствие из SS13: turf — тайл карты, здесь — значение в сетке.
/// Space — открытый космос / воздух без пола, Floor — пол станции, Wall — стена
/// (блокирует обзор и движение), Door — шлюз: в закрытом виде держит обзор и проход,
/// открывается по E (состояние — в Station), Glass — окно: непроходимо, но прозрачно.
/// Многоуровневость: Outdoor — улица под открытым небом (стоя на ней, видно уровень
/// выше: силуэты конструкций и летающую технику), StairsUp / StairsDown — лестница:
/// шаг на неё переносит на те же (x, y) уровнем выше / ниже.
/// </summary>
public enum TileType : byte
{
    Space = 0,
    Floor = 1,
    Wall = 2,
    Door = 3,
    Glass = 4,
    Outdoor = 5,
    StairsUp = 6,
    StairsDown = 7,
    Screen = 8,
}

/// <summary>
/// Статические свойства тайлов — те, что не зависят от состояния мира.
/// Логика шлюза (закрыт = тень и преграда) живёт в Station, потому что
/// требует знать состояние open/closed.
/// </summary>
public static class TileTypeExtensions
{
    /// <summary>
    /// Стена закрывает обзор — «отбрасывает тень», как atom_shadow в HorizonShadows (PR #77).
    /// Окно, улица и лестницы прозрачны; шлюз учитывает своё состояние в Station.BlocksSight.
    /// </summary>
    public static bool BlocksSight(this TileType tile) => tile == TileType.Wall;

    /// <summary>Непроходимые тайлы: стена, космос, окно и терминал. Закрытый шлюз — в Station.BlocksMovement.</summary>
    public static bool BlocksMovement(this TileType tile) =>
        tile == TileType.Wall || tile == TileType.Space || tile == TileType.Glass || tile == TileType.Screen;

    /// <summary>Лестница (вверх или вниз): по ней ходят, и она меняет уровень.</summary>
    public static bool IsStairs(this TileType tile) =>
        tile == TileType.StairsUp || tile == TileType.StairsDown;
}
