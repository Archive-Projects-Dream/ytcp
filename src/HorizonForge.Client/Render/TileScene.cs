using Brutal.Numerics;
using HorizonForge.Shared;
using HorizonForge.Shared.Net;
using HorizonForge.Shared.World;

namespace HorizonForge.Client.Render;

/// <summary>Вершина тайлового батчера: позиция в NDC (-1..1, Y вниз экрана) и цвет.</summary>
public struct TileVertex(float2 position, float4 color)
{
    public float2 Position = position;
    public float4 Color = color;
}

/// <summary>
/// Сцена кадра: превращает состояние мира в цветные квадраты (по два треугольника
/// на квад) — общий вершинный буфер, один draw call. Камера следует за игроком
/// с плавным запаздыванием, всё вне экрана отсекается. Три уровня видимости —
/// как в консольном рендерере: видно (ярко, с падением света к краю обзора),
/// память (тускло-серое) и тень (ничего, чёрный фон кадра).
/// </summary>
public sealed class TileScene
{
    /// <summary>Размер тайла в пикселях framebuffer (на HiDPI отличается от размера окна).</summary>
    public float TileSize { get; set; } = 36f;

    /// <summary>Толщина рамки тайла в пикселях.</summary>
    private const float Border = 2f;

    private readonly TileMap _map;
    private readonly FogOfWar _fog;

    // Последнее состояние мира — обновляется с частотой серверных тиков (10 Гц).
    private TickState? _state;
    private Station? _station;
    private HashSet<int> _visible = [];

    // Камера: левый верхний угол видимой области в «мировых пикселях».
    private float _camX, _camY;
    private bool _cameraInitialized;

    public TileScene(TileMap map, FogOfWar fog)
    {
        _map = map;
        _fog = fog;
    }

    public long CurrentTick => _state?.Tick ?? -1;

    public int VisibleCount => _visible.Count;

    /// <summary>Принять свежий тик от сервера (вызывается один раз на новый тик).</summary>
    public void Update(TickState state, Station station)
    {
        _state = state;
        _station = station;
        _visible = new HashSet<int>(state.VisibleTiles);
        _fog.Observe(state.VisibleTiles, station.Map);
    }

    /// <summary>
    /// Собрать вершины кадра в буфер. Возвращает число записанных вершин.
    /// </summary>
    public int Build(Span<TileVertex> vertices, int width, int height, double dtSeconds)
    {
        if (_state is null || _station is null)
            return 0;

        int count = 0;
        float tile = TileSize;
        var state = _state;
        var station = _station;

        UpdateCamera(state, tile, width, height, dtSeconds);

        // 1. Тайлы: полный квад в цвете рамки + уменьшенный внутрь квад в цвете заливки.
        for (int y = 0; y < _map.Height; y++)
        {
            for (int x = 0; x < _map.Width; x++)
            {
                float px = x * tile - _camX;
                float py = y * tile - _camY;
                if (px + tile < 0 || px > width || py + tile < 0 || py > height)
                    continue; // вне экрана

                int idx = _map.Index(x, y);
                float4 fill, border;
                if (_visible.Contains(idx))
                {
                    (fill, border) = Palette.Visible(station.Map[x, y], station.IsDoorOpen(x, y));

                    // Свет тускнеет к краю обзора — тень от стен становится мягкой.
                    float dx = x - state.SelfX;
                    float dy = y - state.SelfY;
                    float distance = MathF.Sqrt(dx * dx + dy * dy);
                    float light = 1f - 0.55f * Math.Clamp(distance / Consts.ViewRadius, 0f, 1f);
                    fill = Palette.Scale(fill, light);
                    border = Palette.Scale(border, light);
                }
                else if (_fog.IsSeen(x, y))
                {
                    (fill, border) = Palette.Memory(_fog.LastSeen(x, y));
                }
                else
                {
                    continue; // тень: остаётся чёрный фон кадра
                }

                if (count + 12 > vertices.Length)
                    break;

                count = EmitQuad(vertices, count, px, py, tile, tile, border, width, height);
                count = EmitQuad(
                    vertices, count,
                    px + Border, py + Border, tile - Border * 2, tile - Border * 2,
                    fill, width, height);
            }
        }

        // 2. Игроки — поверх тайлов. Свои координаты клиенту известны всегда,
        //    остальные приходят только в FOV.
        float size = tile * 0.72f;
        float inset = (tile - size) / 2f;
        float inner = tile * 0.26f;
        float innerInset = (tile - inner) / 2f;

        count = EmitActor(
            vertices, count,
            state.SelfX * tile - _camX, state.SelfY * tile - _camY, inset, size, innerInset, inner,
            Palette.SelfFill, Palette.SelfBorder, Palette.SelfCore, width, height);

        foreach (PlayerState player in state.Players)
        {
            count = EmitActor(
                vertices, count,
                player.X * tile - _camX, player.Y * tile - _camY, inset, size, innerInset, inner,
                Palette.OtherFill, Palette.OtherBorder, Palette.OtherCore, width, height);
        }

        return count;
    }

    /// <summary>
    /// Камера стремится к центру игрока с экспоненциальным сглаживанием
    /// (не выходит за края карты; карта уже экрана — центрируется).
    /// </summary>
    private void UpdateCamera(TickState state, float tile, int width, int height, double dtSeconds)
    {
        float mapW = _map.Width * tile;
        float mapH = _map.Height * tile;
        float targetX = (state.SelfX + 0.5f) * tile - width / 2f;
        float targetY = (state.SelfY + 0.5f) * tile - height / 2f;

        targetX = mapW > width ? Math.Clamp(targetX, 0f, mapW - width) : (mapW - width) / 2f;
        targetY = mapH > height ? Math.Clamp(targetY, 0f, mapH - height) : (mapH - height) / 2f;

        if (!_cameraInitialized)
        {
            _camX = targetX;
            _camY = targetY;
            _cameraInitialized = true;
            return;
        }

        float k = 1f - MathF.Exp(-(float)dtSeconds * 12f);
        _camX += (targetX - _camX) * k;
        _camY += (targetY - _camY) * k;
    }

    /// <summary>Квад в пикселях экрана -> два треугольника в NDC.</summary>
    private static int EmitQuad(
        Span<TileVertex> vertices, int count,
        float x, float y, float w, float h, float4 color, int width, int height)
    {
        float x0 = x / width * 2f - 1f;
        float x1 = (x + w) / width * 2f - 1f;
        float y0 = 1f - y / height * 2f;          // в NDC ось Y направлена вверх
        float y1 = 1f - (y + h) / height * 2f;

        vertices[count++] = new TileVertex(new float2(x0, y0), color);
        vertices[count++] = new TileVertex(new float2(x1, y0), color);
        vertices[count++] = new TileVertex(new float2(x1, y1), color);
        vertices[count++] = new TileVertex(new float2(x0, y0), color);
        vertices[count++] = new TileVertex(new float2(x1, y1), color);
        vertices[count++] = new TileVertex(new float2(x0, y1), color);
        return count;
    }

    /// <summary>Персонаж: квадрат с рамкой и светлым «ядром» — 3 квада.</summary>
    private static int EmitActor(
        Span<TileVertex> vertices, int count,
        float tileX, float tileY, float inset, float size, float coreInset, float coreSize,
        float4 fill, float4 border, float4 core, int width, int height)
    {
        if (count + 18 > vertices.Length)
            return count;

        count = EmitQuad(vertices, count, tileX + inset, tileY + inset, size, size, border, width, height);
        count = EmitQuad(vertices, count, tileX + inset + Border, tileY + inset + Border,
            size - Border * 2, size - Border * 2, fill, width, height);
        return EmitQuad(vertices, count, tileX + coreInset, tileY + coreInset, coreSize, coreSize, core, width, height);
    }
}

/// <summary>Палитра тайлов и персонажей (RGB в линейных 0..1).</summary>
internal static class Palette
{
    public static readonly float4 SelfFill = Rgba(0.30f, 0.92f, 0.45f);
    public static readonly float4 SelfBorder = Rgba(0.10f, 0.45f, 0.18f);
    public static readonly float4 SelfCore = Rgba(0.85f, 1.00f, 0.88f);

    public static readonly float4 OtherFill = Rgba(0.92f, 0.40f, 0.96f);
    public static readonly float4 OtherBorder = Rgba(0.45f, 0.12f, 0.50f);
    public static readonly float4 OtherCore = Rgba(1.00f, 0.80f, 1.00f);

    /// <summary>(Заливка, рамка) видимого тайла. Открытый шлюз рисуется как пол с жёлтой рамкой.</summary>
    public static (float4 Fill, float4 Border) Visible(TileType tile, bool doorOpen) => tile switch
    {
        TileType.Wall => (Rgba(0.80f, 0.82f, 0.87f), Rgba(0.50f, 0.53f, 0.60f)),
        TileType.Floor => (Rgba(0.45f, 0.48f, 0.53f), Rgba(0.29f, 0.31f, 0.36f)),
        TileType.Door when doorOpen => (Rgba(0.45f, 0.48f, 0.53f), Rgba(0.96f, 0.79f, 0.26f)),
        TileType.Door => (Rgba(0.96f, 0.79f, 0.26f), Rgba(0.60f, 0.47f, 0.12f)),
        TileType.Glass => (Rgba(0.10f, 0.17f, 0.22f), Rgba(0.40f, 0.88f, 0.97f)),
        _ => (Rgba(0.03f, 0.04f, 0.08f), Rgba(0.03f, 0.04f, 0.08f)), // открытый космос
    };

    /// <summary>(Заливка, рамка) тайла в памяти: тускло-серый с намёком на исходный цвет.</summary>
    public static (float4 Fill, float4 Border) Memory(TileType tile)
    {
        var (fill, border) = Visible(tile, doorOpen: false);
        return (Dim(fill), Dim(border));
    }

    public static float4 Scale(float4 c, float k) => new(c.X * k, c.Y * k, c.Z * k, 1f);

    private static float4 Dim(float4 c)
    {
        float lum = 0.3f * c.X + 0.59f * c.Y + 0.11f * c.Z;
        float gray = lum * 0.45f;
        const float tint = 0.35f;
        return new float4(
            gray + (c.X * 0.35f - gray) * tint,
            gray + (c.Y * 0.35f - gray) * tint,
            gray + (c.Z * 0.35f - gray) * tint,
            1f);
    }

    private static float4 Rgba(float r, float g, float b) => new(r, g, b, 1f);
}
