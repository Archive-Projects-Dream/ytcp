namespace HorizonForge.Shared.World;

/// <summary>
/// Плотная сетка тайлов одного уровня — аналог одного z-level из BYOND.
/// Несколько уровней (улица, мосты, палубы) живут в <see cref="Station"/>.
/// Один байт на тайл: карта 64x40 занимает 2,5 КБ, поэтому даже три уровня
/// дёшево отправить целиком при входе.
/// </summary>
public sealed class TileMap
{
    private readonly TileType[] _tiles;

    public int Width { get; }
    public int Height { get; }

    public TileMap(int width, int height)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException($"Некорректный размер карты: {width}x{height}");
        Width = width;
        Height = height;
        _tiles = new TileType[width * height];
    }

    public int Index(int x, int y) => y * Width + x;

    public bool InBounds(int x, int y) =>
        (uint)x < (uint)Width && (uint)y < (uint)Height;

    public TileType this[int x, int y]
    {
        get => _tiles[Index(x, y)];
        set => _tiles[Index(x, y)] = value;
    }

    /// <summary>Снимок карты для протокола (индексация: y * Width + x).</summary>
    public byte[] ToBytes()
    {
        byte[] result = new byte[_tiles.Length];
        for (int i = 0; i < _tiles.Length; i++)
            result[i] = (byte)_tiles[i];
        return result;
    }

    public static TileMap FromBytes(int width, int height, byte[] data, int offset = 0)
    {
        var map = new TileMap(width, height);
        for (int i = 0; i < map._tiles.Length; i++)
        {
            int source = offset + i;
            if ((uint)source >= (uint)data.Length)
                break;
            map._tiles[i] = (TileType)data[source];
        }
        return map;
    }
}
