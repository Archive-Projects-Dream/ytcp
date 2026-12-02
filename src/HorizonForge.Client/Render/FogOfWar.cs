using HorizonForge.Shared.World;

namespace HorizonForge.Client.Render;

/// <summary>
/// Туман войны клиента: что игрок уже видел — по каждому уровню отдельно.
/// Виденные тайлы остаются «памятью» навсегда — рисуются тускло, даже когда
/// сервер их больше не присылает. Единый источник для обоих рендереров:
/// Vulkan и консольного фолбэка.
/// </summary>
public sealed class FogOfWar
{
    private readonly Station _station;
    private readonly bool[][] _seen;
    private readonly byte[][] _lastSeen;

    public FogOfWar(Station station)
    {
        _station = station;
        _seen = new bool[station.LevelCount][];
        _lastSeen = new byte[station.LevelCount][];
        for (int z = 0; z < station.LevelCount; z++)
        {
            TileMap map = station.Level(z);
            _seen[z] = new bool[map.Width * map.Height];
            _lastSeen[z] = new byte[map.Width * map.Height];
        }
    }

    /// <summary>Тайл когда-либо был в поле зрения.</summary>
    public bool IsSeen(int z, int x, int y) => _seen[z][_station.Level(z).Index(x, y)];

    /// <summary>
    /// Последний виденный тип тайла — для «памяти». Состояние шлюза в памяти
    /// не хранится: закрытый шлюз в тумане так и остаётся закрытым.
    /// </summary>
    public TileType LastSeen(int z, int x, int y) => (TileType)_lastSeen[z][_station.Level(z).Index(x, y)];

    /// <summary>Запомнить всё, что видно в этом тике на уровне z: один раз увиденное не забывается.</summary>
    public void Observe(int z, IEnumerable<int> visibleIndices, TileMap map)
    {
        bool[] seen = _seen[z];
        byte[] lastSeen = _lastSeen[z];
        foreach (int idx in visibleIndices)
        {
            if ((uint)idx >= (uint)seen.Length)
                continue;
            seen[idx] = true;
            lastSeen[idx] = (byte)map[idx % map.Width, idx / map.Width];
        }
    }
}
