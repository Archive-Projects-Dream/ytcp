using HorizonForge.Shared.World;

namespace HorizonForge.Client.Render;

/// <summary>
/// Туман войны клиента: что игрок уже видел. Виденные тайлы остаются «памятью»
/// навсегда — рисуются тускло, даже когда сервер их больше не присылает.
/// Единый источник для обоих рендереров: Vulkan и консольного фолбэка.
/// </summary>
public sealed class FogOfWar
{
    private readonly TileMap _map;
    private readonly bool[] _seen;
    private readonly byte[] _lastSeen;

    public FogOfWar(TileMap map)
    {
        _map = map;
        _seen = new bool[map.Width * map.Height];
        _lastSeen = new byte[map.Width * map.Height];
    }

    /// <summary>Тайл когда-либо был в поле зрения.</summary>
    public bool IsSeen(int x, int y) => _seen[_map.Index(x, y)];

    /// <summary>
    /// Последний виденный тип тайла — для «памяти». Состояние шлюза в памяти
    /// не хранится: закрытый шлюз в тумане так и остаётся закрытым.
    /// </summary>
    public TileType LastSeen(int x, int y) => (TileType)_lastSeen[_map.Index(x, y)];

    /// <summary>Запомнить всё, что видно в этом тике: один раз увиденное не забывается.</summary>
    public void Observe(IEnumerable<int> visibleIndices, TileMap map)
    {
        foreach (int idx in visibleIndices)
        {
            if ((uint)idx >= (uint)_seen.Length)
                continue;
            _seen[idx] = true;
            _lastSeen[idx] = (byte)map[idx % _map.Width, idx / _map.Width];
        }
    }
}
