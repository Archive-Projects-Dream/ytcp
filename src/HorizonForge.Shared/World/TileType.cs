namespace HorizonForge.Shared.World;

/// <summary>
/// Типы тайлов. Соответствие из SS13: turf — тайл карты, здесь — значение в сетке.
/// Space — открытый космос, Floor — пол станции, Wall — стена (блокирует обзор и движение),
/// Door — дверной проём (пока всегда проходим; состояние open/closed — фаза 4 плана).
/// </summary>
public enum TileType : byte
{
    Space = 0,
    Floor = 1,
    Wall = 2,
    Door = 3,
}

public static class TileTypeExtensions
{
    /// <summary>
    /// Стена закрывает обзор — «отбрасывает тень», как atom_shadow в HorizonShadows (PR #77).
    /// </summary>
    public static bool BlocksSight(this TileType tile) => tile == TileType.Wall;

    /// <summary>Стена и космос непроходимы; пол и дверной проём — проходимы.</summary>
    public static bool BlocksMovement(this TileType tile) =>
        tile == TileType.Wall || tile == TileType.Space;
}
