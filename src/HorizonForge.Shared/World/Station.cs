using HorizonForge.Shared.Net;

namespace HorizonForge.Shared.World;

/// <summary>
/// Станция: несколько уровней (тайловых сеток одинакового размера) + состояние шлюзов.
/// Аналог связки world/turf + /obj/machinery/door из DM с многоэтажностью.
/// Уровень 0 — земля с улицей, выше — мосты и палубы; лестницы связывают одинаковые (x, y).
/// Один и тот же класс работает на обеих сторонах:
///   — сервер считает его авторитетным миром (меняет шлюзы, считает FOV, двигает технику);
///   — клиент держит локальную копию известного состояния (MapSnapshot + DoorUpdate).
/// Потокобезопасности нет намеренно: сервер крутит станцию только в тик-цикле,
/// клиент — только в главном кадре.
/// </summary>
public sealed class Station
{
    public IReadOnlyList<TileMap> Levels { get; }

    public int LevelCount => Levels.Count;

    /// <summary>Уровень 0 — земля. Все уровни имеют тот же размер.</summary>
    public TileMap Map => Levels[0];

    public int Width => Map.Width;
    public int Height => Map.Height;

    private readonly Dictionary<(int Z, int X, int Y), bool> _openDoors = new();

    public Station(IEnumerable<TileMap> levels)
    {
        Levels = [.. levels];
        if (Levels.Count == 0)
            throw new ArgumentException("Станция должна иметь хотя бы один уровень.", nameof(levels));
        for (int z = 1; z < Levels.Count; z++)
        {
            if (Levels[z].Width != Width || Levels[z].Height != Height)
                throw new ArgumentException("Все уровни станции должны иметь одинаковый размер.");
        }
    }

    public TileMap Level(int z) => Levels[z];

    public bool HasLevel(int z) => (uint)z < (uint)LevelCount;

    public int Index(int x, int y) => Map.Index(x, y);

    public bool InBounds(int x, int y) => Map.InBounds(x, y);

    public bool IsDoor(int z, int x, int y) =>
        HasLevel(z) && Level(z).InBounds(x, y) && Level(z)[x, y] == TileType.Door;

    public bool IsDoorOpen(int z, int x, int y) =>
        _openDoors.TryGetValue((z, x, y), out bool open) && open;

    /// <summary>
    /// Закрывает ли тайл обзор. Стена и ЗАКРЫТЫЙ шлюз гасят луч — «тень»
    /// из HorizonShadows (PR #77). Окно, улица и лестницы прозрачны.
    /// </summary>
    public bool BlocksSight(int z, int x, int y)
    {
        TileType tile = Level(z)[x, y];
        return tile == TileType.Wall
               || (tile == TileType.Door && !IsDoorOpen(z, x, y));
    }

    /// <summary>Непроходимо ли тайл: стена, космос, окно или закрытый шлюз.</summary>
    public bool BlocksMovement(int z, int x, int y)
    {
        TileType tile = Level(z)[x, y];
        if (tile.BlocksMovement())
            return true;
        return tile == TileType.Door && !IsDoorOpen(z, x, y);
    }

    /// <summary>Сменить состояние шлюза; true, если по этим координатам шлюз.</summary>
    public bool ToggleDoor(int z, int x, int y)
    {
        if (!IsDoor(z, x, y))
            return false;
        _openDoors[(z, x, y)] = !IsDoorOpen(z, x, y);
        return true;
    }

    /// <summary>Прямая установка состояния (клиент применяет DoorUpdate от сервера).</summary>
    public void SetDoor(int z, int x, int y, bool open)
    {
        if (IsDoor(z, x, y))
            _openDoors[(z, x, y)] = open;
    }

    /// <summary>Все шлюзы станции с их состоянием — для MapSnapshot при входе.</summary>
    public DoorState[] AllDoors()
    {
        var doors = new List<DoorState>();
        foreach ((int z, int x, int y) in DoorTiles())
            doors.Add(new DoorState(z, x, y, IsDoorOpen(z, x, y)));
        return doors.ToArray();
    }

    /// <summary>Обход всех шлюзов всех уровней (их немного, полный перебор — дёшево).</summary>
    public IEnumerable<(int Z, int X, int Y)> DoorTiles()
    {
        for (int z = 0; z < LevelCount; z++)
        {
            TileMap map = Levels[z];
            for (int y = 0; y < map.Height; y++)
            for (int x = 0; x < map.Width; x++)
                if (map[x, y] == TileType.Door)
                    yield return (z, x, y);
        }
    }

    /// <summary>Все уровни подряд, слой за слоем (z, потом y, потом x) — для MapSnapshot.</summary>
    public byte[] AllLevelsToBytes()
    {
        var result = new byte[LevelCount * Width * Height];
        for (int z = 0; z < LevelCount; z++)
            Levels[z].ToBytes().CopyTo(result, z * Width * Height);
        return result;
    }

    /// <summary>Клиент: собрать станцию из снимка при входе.</summary>
    public static Station FromSnapshot(MapSnapshot snapshot)
    {
        int perLevel = checked(snapshot.Width * snapshot.Height);
        var levels = new List<TileMap>(snapshot.Levels);
        for (int z = 0; z < snapshot.Levels; z++)
            levels.Add(TileMap.FromBytes(snapshot.Width, snapshot.Height, snapshot.Tiles, z * perLevel));

        var station = new Station(levels);
        foreach (DoorState door in snapshot.Doors)
            station.SetDoor(door.Z, door.X, door.Y, door.Open);
        return station;
    }
}
