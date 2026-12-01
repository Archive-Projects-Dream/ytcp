namespace HorizonForge.Shared.World;

/// <summary>
/// Типы тайлов. Соответствие из SS13: turf — тайл карты, здесь — значение в сетке.
/// Space — открытый космос, Floor — пол станции, Wall — стена (блокирует обзор и движение),
/// Door — шлюз: в закрытом виде держит обзор и проход, открывается по E (состояние — в Station.cs),
/// Glass — окно из прочного стекла: блокирует движение, но ПРОЗРАЧНО.
/// </summary>
public enum TileType : byte
{
    Space = 0,
    Floor = 1,
    Wall = 2,
    Door = 3,
    Glass = 4,
}

/// <summary>
/// Статические свойства тайлов — те, что не зависят от состояния мира.
/// Логика шлюза (закрыт = тень и преграда) живёт в Station.cs, потому что
/// требует знать состояние open/closed.
/// </summary>
public static class TileTypeExtensions
{
    /// <summary>
    /// Стена закрывает обзор — «отбрасывает тень», как atom_shadow в HorizonShadows (PR #77).
    /// Окно прозрачно, шлюз учитывает своё состояние в Station.BlocksSight.
    /// </summary>
    public static bool BlocksSight(this TileType tile) => tile == TileType.Wall;

    /// <summary>Непроходимые тайлы: стена, космос и окно. Закрытый шлюз — в Station.BlocksMovement.</summary>
    public static bool BlocksMovement(this TileType tile) =>
        tile == TileType.Wall || tile == TileType.Space || tile == TileType.Glass;
}
