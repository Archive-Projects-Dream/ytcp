using HorizonForge.Shared.Net;

namespace HorizonForge.Shared.World;

/// <summary>
/// Станция: сетка тайлов + состояние шлюзов. Аналог связки world/turf +
/// /obj/machinery/door из DM. Один и тот же класс работает на обеих сторонах:
///   — сервер считает его авторитетным миром (меняет шлюзы, считает FOV);
///   — клиент держит локальную копию известного состояния (MapSnapshot + DoorUpdate).
/// Потокобезопасности нет намеренно: сервер крутит станцию только в тик-цикле,
/// клиент — только в главном кадре.
/// </summary>
public sealed class Station
{
    public TileMap Map { get; }

    /// <summary>Индекс тайла (y*Width+x) — шлюз открыт?</summary>
    private readonly Dictionary<int, bool> _openDoors = new();

    public Station(TileMap map) => Map = map;

    public int Index(int x, int y) => Map.Index(x, y);

    public bool InBounds(int x, int y) => Map.InBounds(x, y);

    public bool IsDoor(int x, int y) =>
        Map.InBounds(x, y) && Map[x, y] == TileType.Door;

    public bool IsDoorOpen(int x, int y) =>
        _openDoors.TryGetValue(Map.Index(x, y), out bool open) && open;

    /// <summary>
    /// Закрывает ли тайл обзор. Стена и ЗАКРЫТЫЙ шлюз гасят луч — «тень»
    /// из HorizonShadows (PR #77). Окно прозрачно: сквозь него видно,
    /// но не пройти.
    /// </summary>
    public bool BlocksSight(int x, int y)
    {
        TileType tile = Map[x, y];
        return tile == TileType.Wall
               || (tile == TileType.Door && !IsDoorOpen(x, y));
    }

    /// <summary>Непроходимо ли тайл: стена, космос, окно или закрытый шлюз.</summary>
    public bool BlocksMovement(int x, int y)
    {
        TileType tile = Map[x, y];
        if (tile.BlocksMovement())
            return true;
        return tile == TileType.Door && !IsDoorOpen(x, y);
    }

    /// <summary>Сменить состояние шлюза; true, если по этим координатам шлюз.</summary>
    public bool ToggleDoor(int x, int y)
    {
        if (!IsDoor(x, y))
            return false;
        _openDoors[Map.Index(x, y)] = !IsDoorOpen(x, y);
        return true;
    }

    /// <summary>Прямая установка состояния (клиент применяет DoorUpdate от сервера).</summary>
    public void SetDoor(int x, int y, bool open)
    {
        if (IsDoor(x, y))
            _openDoors[Map.Index(x, y)] = open;
    }

    /// <summary>Все шлюзы станции с их состоянием — для MapSnapshot при входе.</summary>
    public DoorState[] AllDoors()
    {
        var doors = new List<DoorState>();
        foreach ((int x, int y) in DoorTiles())
            doors.Add(new DoorState(x, y, IsDoorOpen(x, y)));
        return doors.ToArray();
    }

    /// <summary>Обход всех шлюзов карты (их немного, полный перебор — дёшево).</summary>
    public IEnumerable<(int X, int Y)> DoorTiles()
    {
        for (int y = 0; y < Map.Height; y++)
        for (int x = 0; x < Map.Width; x++)
            if (Map[x, y] == TileType.Door)
                yield return (x, y);
    }
}
