using System.Diagnostics;
using Brutal.Numerics;
using HorizonForge.Shared;
using HorizonForge.Shared.Net;
using HorizonForge.Shared.Vision;
using HorizonForge.Shared.World;

namespace HorizonForge.Client.Render;

/// <summary>
/// Вершина батчера: позиция в NDC (-1..1, Y вниз экрана) и RGBA-цвет.
/// Альфа нужна слоям поверх тайлов: тени, затухание света, силуэты верхнего уровня.
/// </summary>
public struct TileVertex(float2 position, float4 color)
{
    public float2 Position = position;
    public float4 Color = color;
}

/// <summary>
/// Сцена кадра — всё, что рисуется, собирается в один вершинный буфер (один draw call):
///   1. тайлы своего уровня: видимые — ярко, виденные раньше — тусклой «памятью»;
///   2. тень техники на земле (если стоим под открытым небом, а техника летит уровнем выше);
///   3. радиальное затухание света от центра обзора к краю;
///   4. тени от стен — не тайловые, а raycast: точный полигон видимости (лучи во все
///      углы стен), и тёмные «клинья» за каждым его ребром с мягким краем;
///   5. «небо»: силуэты конструкций уровня выше (мы на улице видим, что над головой);
///   6. актёры своего уровня;
///   7. летающая техника: на своём уровне — как актёр, уровнем выше — приподнятой,
///      с тенью на земле и тёплым пятном фар (эффект «объекта на другой плоскости»).
/// Камера следует за игроком с плавным запаздыванием, всё вне экрана отсекается.
/// </summary>
public sealed class TileScene
{
    /// <summary>Ёмкость буфера кадра: тайлы, тени, силуэты, техника — с запасом (вершин).</summary>
    public const int MaxVertices = 24576 * 6;

    /// <summary>Размер тайла в пикселях framebuffer (на HiDPI отличается от размера окна).</summary>
    public float TileSize { get; set; } = 36f;

    /// <summary>Толщина рамки тайла в пикселях.</summary>
    private const float BorderPx = 1.5f;

    // Тени от стен: темнота за рёбрами полигона видимости, мягкий край.
    // По референсу: вне света фон почти чёрный, видимость 5–15%.
    private const float ShadowAlpha = 0.78f;
    private const float SoftShadowPx = 18f;
    /// <summary>Темнота начинается за дальней гранью стены (√2 — худший скользящий угол), чтобы стена оставалась освещённой и свет не «протекал» сквозь неё.</summary>
    private const float WallDepthTiles = 1.45f;

    // Радиальное затухание света от центра обзора к краю.
    private const float FalloffInnerTiles = 4f;
    private const float FalloffAlpha = 0.50f;
    private const int FalloffSegments = 48;

    // Небо над улицей: силуэты уровня выше и приподнятая техника.
    private const float SilhouetteWallAlpha = 0.38f;
    private const float SilhouetteFloorAlpha = 0.15f;
    private const float AltitudePx = 12f;

    private readonly Station _station;
    private readonly FogOfWar _fog;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private TickState? _state;
    private HashSet<int> _visible = [];
    private List<Vec2> _polygon = [];

    // Интерполяция техники: позиция плавно едет от прошлого тика к текущему.
    private sealed class VehicleTrack(Vec2 position, double time)
    {
        public Vec2 From = position;
        public Vec2 To = position;
        public double Time = time;
    }

    private readonly Dictionary<int, VehicleTrack> _tracks = [];

    // Камера: левый верхний угол видимой области в «мировых пикселях».
    private float _camX, _camY;
    private bool _cameraInitialized;

    // Параметры текущего кадра.
    private readonly TileVertex[] _buffer = new TileVertex[MaxVertices];
    private int _width, _height;
    private float _tile;

    public TileScene(Station station, FogOfWar fog)
    {
        _station = station;
        _fog = fog;
    }

    public long CurrentTick => _state?.Tick ?? -1;

    public int VisibleCount => _visible.Count;

    /// <summary>Этаж, на котором стоит игрок (с единицы — для заголовка окна).</summary>
    public int Floor => (_state?.SelfZ ?? 0) + 1;

    /// <summary>Стоим под открытым небом и есть уровень выше — видно, что над головой.</summary>
    public bool SkyOpen =>
        _state is not null
        && _station.HasLevel(_state.SelfZ + 1)
        && _station.Level(_state.SelfZ)[_state.SelfX, _state.SelfY] == TileType.Outdoor;

    /// <summary>Принять свежий тик от сервера: память, полигон тени, треки техники.</summary>
    public void Update(TickState state)
    {
        _state = state;
        _visible = new HashSet<int>(state.VisibleTiles);

        int z = state.SelfZ;
        _fog.Observe(z, state.VisibleTiles, _station.Level(z));
        _polygon = ShadowPolygon.Build(_station, state.SelfX, state.SelfY, z, Consts.ViewRadius);

        double now = _clock.Elapsed.TotalSeconds;
        foreach (VehicleState vehicle in state.Vehicles)
        {
            var position = new Vec2(vehicle.X, vehicle.Y);
            if (_tracks.TryGetValue(vehicle.Id, out VehicleTrack? track))
            {
                track.From = track.To;
                track.To = position;
                track.Time = now;
            }
            else
            {
                _tracks[vehicle.Id] = new VehicleTrack(position, now);
            }
        }
    }

    /// <summary>Собрать кадр. Возвращает число вершин; сами вершины — <see cref="Vertices"/>.</summary>
    public int Build(int width, int height, double dtSeconds)
    {
        _width = width;
        _height = height;
        _tile = TileSize;

        if (_state is null)
            return 0;

        var state = _state;
        int z = state.SelfZ;
        TileMap map = _station.Level(z);
        Vec2 player = new(state.SelfX + 0.5f, state.SelfY + 0.5f);

        UpdateCamera(player, width, height, dtSeconds);

        int count = 0;

        // 1. Тайлы — индустриальная сталь по референсу: тёмные плиты с почти чёрными швами,
        //    фаска на стенах, предупреждающая рамка на шлюзах, лёгкая «грязь» на плитах.
        for (int y = 0; y < map.Height; y++)
        {
            for (int x = 0; x < map.Width; x++)
            {
                if (!OnScreen(x, y))
                    continue;

                int idx = map.Index(x, y);
                TileType tile = map[x, y];
                float4 fill, border;
                if (_visible.Contains(idx))
                {
                    (fill, border) = Palette.Visible(tile, _station.IsDoorOpen(z, x, y));
                }
                else if (_fog.IsSeen(z, x, y))
                {
                    (fill, border) = Palette.Memory(_fog.LastSeen(z, x, y));
                }
                else
                {
                    continue; // никогда не видели — остаётся фон
                }

                if (!DrawTile(ref count, x, y, tile, fill, border))
                    return count;
            }
        }

        bool skyOpen = SkyOpen;
        float nowSeconds = (float)_clock.Elapsed.TotalSeconds;

        // 2. Тень техники на земле (она летит уровнем выше).
        if (skyOpen)
        {
            foreach (VehicleState vehicle in state.Vehicles)
            {
                if (vehicle.Z != z + 1)
                    continue;
                Vec2 ground = VehiclePosition(vehicle, nowSeconds);
                if (!DrawVehicleShadow(ref count, ground, vehicle.Kind))
                    return count;
            }
        }

        // 3. Свет тускнеет к краю обзора.
        if (!DrawFalloff(ref count, player))
            return count;

        // 4. Тени от стен — за рёбрами полигона видимости.
        if (!DrawShadows(ref count, player))
            return count;

        // 5. Небо: что над головой (конструкции уровня выше — тёмные силуэты).
        if (skyOpen && !DrawSilhouettes(ref count, z + 1))
            return count;

        // 6. Актёры своего уровня.
        float size = 0.72f, inner = 0.26f;
        if (!DrawActor(ref count, state.SelfX, state.SelfY, size, inner, Palette.SelfFill, Palette.SelfBorder, Palette.SelfCore))
            return count;
        foreach (PlayerState other in state.Players)
        {
            if (other.Z != z)
                continue;
            if (!DrawActor(ref count, other.X, other.Y, size, inner, Palette.OtherFill, Palette.OtherBorder, Palette.OtherCore))
                return count;
        }

        // 7. Техника: свой уровень — как объект на карте; уровнем выше — приподнятая.
        foreach (VehicleState vehicle in state.Vehicles)
        {
            Vec2 position = VehiclePosition(vehicle, nowSeconds);
            if (vehicle.Z == z)
            {
                if (!DrawVehicle(ref count, position, vehicle.Kind, hover: 0f))
                    return count;
            }
            else if (skyOpen && vehicle.Z == z + 1)
            {
                // Лёгкое покачивание и «высота»: спрайт смещён вверх, тень осталась на земле.
                float hover = AltitudePx + MathF.Sin(nowSeconds * 2.2f + vehicle.Id) * 2f;
                if (!DrawVehicle(ref count, position, vehicle.Kind, hover))
                    return count;
            }
        }

        // 8. Свечение поверх темноты: открытые шлюзы «льют тёплый свет», окна — холодный.
        if (!DrawEmissiveGlow(ref count, map, z))
            return count;

        return count;
    }

    /// <summary>Вершины последнего кадра (первые count штук имеют смысл).</summary>
    public ReadOnlySpan<TileVertex> Vertices(int count) => _buffer.AsSpan(0, count);

    // ---------------------------------------------------------------- geometry

    private void UpdateCamera(Vec2 player, int width, int height, double dtSeconds)
    {
        float mapW = _station.Width * _tile;
        float mapH = _station.Height * _tile;
        float targetX = player.X * _tile - width / 2f;
        float targetY = player.Y * _tile - height / 2f;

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

    private bool OnScreen(int x, int y)
    {
        float sx = x * _tile - _camX;
        float sy = y * _tile - _camY;
        return sx <= _width && sx + _tile >= 0 && sy <= _height && sy + _tile >= 0;
    }

    private float2 Ndc(Vec2 world)
    {
        float sx = world.X * _tile - _camX;
        float sy = world.Y * _tile - _camY;
        return new float2(sx / _width * 2f - 1f, 1f - sy / _height * 2f);
    }

    /// <summary>Квад в мировых координатах (порядок углов — по часовой), цвет на каждый угол.</summary>
    private bool Quad(ref int count, Vec2 p0, float4 c0, Vec2 p1, float4 c1, Vec2 p2, float4 c2, Vec2 p3, float4 c3)
    {
        if (count + 6 > _buffer.Length)
            return false;

        float2 a = Ndc(p0), b = Ndc(p1), c = Ndc(p2), d = Ndc(p3);
        _buffer[count++] = new TileVertex(a, c0);
        _buffer[count++] = new TileVertex(b, c1);
        _buffer[count++] = new TileVertex(c, c2);
        _buffer[count++] = new TileVertex(a, c0);
        _buffer[count++] = new TileVertex(c, c2);
        _buffer[count++] = new TileVertex(d, c3);
        return true;
    }

    /// <summary>Квад-«пятно» (для теней и света): один цвет, заданный полутолщиной в тайлах.</summary>
    private bool Blob(ref int count, Vec2 center, float half, float4 color) =>
        Quad(
            ref count,
            new Vec2(center.X - half, center.Y - half), color,
            new Vec2(center.X + half, center.Y - half), color,
            new Vec2(center.X + half, center.Y + half), color,
            new Vec2(center.X - half, center.Y + half), color);

    /// <summary>Тайл (x, y) с отступом inset (в тайлах), один цвет.</summary>
    private bool TileQuad(ref int count, int x, int y, float inset, float4 color) =>
        Quad(
            ref count,
            new Vec2(x + inset, y + inset), color,
            new Vec2(x + 1 - inset, y + inset), color,
            new Vec2(x + 1 - inset, y + 1 - inset), color,
            new Vec2(x + inset, y + 1 - inset), color);

    /// <summary>Прямоугольник в тайловых координатах, один цвет (для фасок и рамок).</summary>
    private bool Rect(ref int count, float x0, float y0, float x1, float y1, float4 color) =>
        Quad(
            ref count,
            new Vec2(x0, y0), color,
            new Vec2(x1, y0), color,
            new Vec2(x1, y1), color,
            new Vec2(x0, y1), color);

    /// <summary>
    /// Тайл по типу: плиты — шов + заливка с лёгкой «грязью»; стены — фаска сверху-слева
    /// светлая, снизу-справа тёмная (псевдообъём); шлюз — предупреждающая рамка
    /// (жёлтая с чёрным кантом), открытый — рамка + пол.
    /// </summary>
    private bool DrawTile(ref int count, int x, int y, TileType tile, float4 fill, float4 border)
    {
        float b = BorderPx / _tile;

        switch (tile)
        {
            case TileType.Wall:
            {
                if (!TileQuad(ref count, x, y, 0f, border))
                    return false;
                if (!TileQuad(ref count, x, y, b, fill))
                    return false;

                // Фаска: светлый край сверху и слева, тёмный снизу и справа.
                float bevel = 0.09f;
                if (!Rect(ref count, x + b, y + b, x + 1 - b, y + b + bevel, Palette.WallBevelLight)
                    || !Rect(ref count, x + b, y + b, x + b + bevel, y + 1 - b, Palette.WallBevelLight)
                    || !Rect(ref count, x + 1 - b - bevel, y + b, x + 1 - b, y + 1 - b, Palette.WallBevelDark)
                    || !Rect(ref count, x + b, y + 1 - b - bevel, x + 1 - b, y + 1 - b, Palette.WallBevelDark))
                    return false;
                return true;
            }

            case TileType.Door:
            {
                // Закрытый: жёлтая предупрежд-рамка + чёрный кант + жёлтая заливка.
                // Открытый: та же рамка вокруг проёма с полом.
                if (!TileQuad(ref count, x, y, 0f, Palette.HazardYellow)
                    || !TileQuad(ref count, x, y, b, Palette.HazardBlack)
                    || !TileQuad(ref count, x, y, b * 2f, fill))
                    return false;
                return true;
            }

            default:
            {
                // Лёгкая детерминированная «грязь»: яркость плит и швов чуть плавает (±6%) —
                // не безупречная шахматка, а уложенные вразнобой панели.
                uint hash = (uint)(x * 73856093) ^ (uint)(y * 19349663);
                float grime = 0.94f + (hash & 0xFF) / 255f * 0.12f;
                border = new float4(border.X * grime, border.Y * grime, border.Z * grime, border.W);
                if (tile is TileType.Floor or TileType.Outdoor)
                    fill = new float4(fill.X * grime, fill.Y * grime, fill.Z * grime, fill.W);

                if (!TileQuad(ref count, x, y, 0f, border))
                    return false;
                return TileQuad(ref count, x, y, b, fill);
            }
        }
    }

    /// <summary>Свечение поверх темноты: видимые окна — холодный свет, открытые шлюзы — тёплый.</summary>
    private bool DrawEmissiveGlow(ref int count, TileMap map, int z)
    {
        for (int y = 0; y < map.Height; y++)
        {
            for (int x = 0; x < map.Width; x++)
            {
                if (!OnScreen(x, y) || !_visible.Contains(map.Index(x, y)))
                    continue;

                TileType tile = map[x, y];
                Vec2 center = new(x + 0.5f, y + 0.5f);

                if (tile == TileType.Glass)
                {
                    if (!Blob(ref count, center, 1.25f, Palette.GlassGlow))
                        return false;
                }
                else if (tile == TileType.Screen)
                {
                    if (!Blob(ref count, center, 1.2f, Palette.ScreenGlow))
                        return false;
                }
                else if (tile == TileType.Door && _station.IsDoorOpen(z, x, y))
                {
                    if (!Blob(ref count, center, 1.15f, Palette.DoorGlow))
                        return false;
                }
            }
        }

        return true;
    }

    private static Vec2 Norm(Vec2 v)
    {
        float length = MathF.Sqrt(v.X * v.X + v.Y * v.Y);
        return length > 1e-6f ? new Vec2(v.X / length, v.Y / length) : new Vec2(1f, 0f);
    }

    // ---------------------------------------------------------------- layers

    /// <summary>Радиальное затухание: веер от FalloffInnerTiles до радиуса обзора, прозрачный → тёмный.</summary>
    private bool DrawFalloff(ref int count, Vec2 player)
    {
        var clear = new float4(0f, 0f, 0f, 0f);
        var dim = new float4(0f, 0f, 0f, FalloffAlpha);
        float inner = FalloffInnerTiles;
        float outer = Consts.ViewRadius + 0.8f;

        for (int i = 0; i < FalloffSegments; i++)
        {
            float a0 = (float)(2.0 * Math.PI * i / FalloffSegments);
            float a1 = (float)(2.0 * Math.PI * (i + 1) / FalloffSegments);
            Vec2 i0 = player + new Vec2(MathF.Cos(a0), MathF.Sin(a0)) * inner;
            Vec2 i1 = player + new Vec2(MathF.Cos(a1), MathF.Sin(a1)) * inner;
            Vec2 o0 = player + new Vec2(MathF.Cos(a0), MathF.Sin(a0)) * outer;
            Vec2 o1 = player + new Vec2(MathF.Cos(a1), MathF.Sin(a1)) * outer;
            if (!Quad(ref count, i0, clear, i1, clear, o1, dim, o0, dim))
                return false;
        }

        return true;
    }

    /// <summary>
    /// Тень: всё, что вне полигона видимости, накрывается тёмными «клиньями» — по одному
    /// на ребро полигона. Клин начинается у ребра прозрачным и за SoftShadowPx набирает
    /// полную темноту; дальше тянется за экран. У стен тень стартует за дальней гранью
    /// стены, поэтому сама стена остаётся освещённой.
    /// </summary>
    private bool DrawShadows(ref int count, Vec2 player)
    {
        int n = _polygon.Count;
        if (n < 3)
            return true;

        float soft = SoftShadowPx / _tile;
        float far = MathF.Sqrt(_width * _width + _height * _height) / _tile + 2f;
        var clear = new float4(0f, 0f, 0f, 0f);
        var dark = new float4(0f, 0f, 0f, ShadowAlpha);

        for (int i = 0; i < n; i++)
        {
            Vec2 a = _polygon[i];
            Vec2 b = _polygon[(i + 1) % n];
            Vec2 da = Norm(a - player);
            Vec2 db = Norm(b - player);

            // Стена (луч упёрся раньше радиуса): тень начинается за её дальней гранью.
            float depthA = (a - player).Length() < Consts.ViewRadius - 0.01f ? WallDepthTiles : 0f;
            float depthB = (b - player).Length() < Consts.ViewRadius - 0.01f ? WallDepthTiles : 0f;

            Vec2 a0 = a + da * depthA;
            Vec2 b0 = b + db * depthB;
            Vec2 a1 = a0 + da * soft;
            Vec2 b1 = b0 + db * soft;
            Vec2 a2 = player + da * far;
            Vec2 b2 = player + db * far;

            if (!Quad(ref count, a0, clear, b0, clear, b1, dark, a1, dark))
                return false;
            if (!Quad(ref count, a1, dark, b1, dark, b2, dark, a2, dark))
                return false;
        }

        return true;
    }

    /// <summary>Силуэты конструкций уровня выше: мы на улице, над головой — мост или палуба.</summary>
    private bool DrawSilhouettes(ref int count, int aboveZ)
    {
        TileMap above = _station.Level(aboveZ);
        for (int y = 0; y < above.Height; y++)
        {
            for (int x = 0; x < above.Width; x++)
            {
                TileType tile = above[x, y];
                if (tile == TileType.Space || tile == TileType.Outdoor)
                    continue;
                if (!OnScreen(x, y))
                    continue;

                float alpha = tile == TileType.Wall ? SilhouetteWallAlpha : SilhouetteFloorAlpha;
                if (!TileQuad(ref count, x, y, 0f, new float4(0f, 0f, 0f, alpha)))
                    return false;
            }
        }

        return true;
    }

    /// <summary>Персонаж: тень-блоб на полу, квадрат с рамкой и светлым «ядром».</summary>
    private bool DrawActor(ref int count, int x, int y, float size, float inner, float4 fill, float4 border, float4 core)
    {
        Vec2 center = new(x + 0.5f, y + 0.5f);

        // Мягкая тень под персонажем — как в референсе: тёмный силуэт на полу.
        if (!Blob(ref count, center, 0.46f, new float4(0f, 0f, 0f, 0.20f))
            || !Blob(ref count, center, 0.32f, new float4(0f, 0f, 0f, 0.26f)))
            return false;

        float inset = (1f - size) / 2f;
        float coreInset = (1f - inner) / 2f;
        float b = BorderPx / _tile;

        return TileQuad(ref count, x, y, inset, border)
            && TileQuad(ref count, x, y, inset + b, fill)
            && TileQuad(ref count, x, y, coreInset, core);
    }

    /// <summary>Мягкая тень на земле под летящей техникой — три вложенных пятна.</summary>
    private bool DrawVehicleShadow(ref int count, Vec2 ground, int kind)
    {
        float scale = kind == 0 ? 1.0f : 0.55f;
        return Blob(ref count, ground, 1.5f * scale, new float4(0f, 0f, 0f, 0.10f))
            && Blob(ref count, ground, 1.05f * scale, new float4(0f, 0f, 0f, 0.16f))
            && Blob(ref count, ground, 0.6f * scale, new float4(0f, 0f, 0f, 0.24f));
    }

    /// <summary>
    /// Техника: корпус с рамкой, кабина, сопла и тёплое пятно фар на земле.
    /// hover — визуальная высота в пикселях (спрайт смещается вверх, пятно остаётся на земле).
    /// </summary>
    private bool DrawVehicle(ref int count, Vec2 ground, int kind, float hover)
    {
        Vec2 c = new(ground.X, ground.Y - hover / _tile);
        float4 body = kind == 0 ? Palette.BusBody : Palette.DroneBody;
        float4 edge = kind == 0 ? Palette.BusEdge : Palette.DroneEdge;

        float hw = kind == 0 ? 0.85f : 0.34f;
        float hh = kind == 0 ? 0.40f : 0.30f;
        float rim = kind == 0 ? 0.09f : 0.06f;

        Vec2 P(float dx, float dy) => new(c.X + dx, c.Y + dy);

        // Тёплое пятно фар на земле (рисуется первым — под корпусом).
        if (!Blob(ref count, ground, kind == 0 ? 1.4f : 0.8f, Palette.VehicleGlow))
            return false;

        // Сопла: два ярких квадрата позади корпуса.
        if (!Quad(ref count, P(-hw * 0.7f, hh), Palette.Thruster, P(-hw * 0.3f, hh), Palette.Thruster,
                P(-hw * 0.3f, hh + 0.16f), Palette.Thruster, P(-hw * 0.7f, hh + 0.16f), Palette.Thruster))
            return false;

        // Корпус с рамкой и кабина.
        return Quad(ref count, P(-hw, -hh), edge, P(hw, -hh), edge, P(hw, hh), edge, P(-hw, hh), edge)
            && Quad(ref count, P(-hw + rim, -hh + rim), body, P(hw - rim, -hh + rim), body,
                P(hw - rim, hh - rim), body, P(-hw + rim, hh - rim), body)
            && Quad(ref count, P(-hw * 0.25f, -hh * 0.45f), Palette.Cabin, P(hw * 0.45f, -hh * 0.45f), Palette.Cabin,
                P(hw * 0.45f, hh * 0.25f), Palette.Cabin, P(-hw * 0.25f, hh * 0.25f), Palette.Cabin);
    }

    private Vec2 VehiclePosition(VehicleState vehicle, float nowSeconds)
    {
        if (!_tracks.TryGetValue(vehicle.Id, out VehicleTrack? track))
            return new Vec2(vehicle.X, vehicle.Y);

        double elapsed = _clock.Elapsed.TotalSeconds - track.Time;
        float t = Math.Clamp((float)(elapsed / (Consts.TickMs / 1000.0)), 0f, 1f);
        return track.From + (track.To - track.From) * t;
    }
}

/// <summary>
/// Палитра «тёмная индустриальная станция» по референсу: тёмно-стальные плиты
/// с почти чёрными швами, объёмные стены, жёлтая предупрежд-разметка у шлюзов,
/// точечные яркие акценты (жёлтый, циан, зелёный) на почти монохромном фоне.
/// RGB в 0..1, альфа в W.
/// </summary>
internal static class Palette
{
    public static readonly float4 SelfFill = Rgba(0.36f, 0.92f, 0.45f);
    public static readonly float4 SelfBorder = Rgba(0.08f, 0.36f, 0.14f);
    public static readonly float4 SelfCore = Rgba(0.88f, 1.00f, 0.90f);

    public static readonly float4 OtherFill = Rgba(0.90f, 0.42f, 0.95f);
    public static readonly float4 OtherBorder = Rgba(0.40f, 0.10f, 0.46f);
    public static readonly float4 OtherCore = Rgba(1.00f, 0.82f, 1.00f);

    public static readonly float4 BusBody = Rgba(0.96f, 0.74f, 0.28f);
    public static readonly float4 BusEdge = Rgba(0.44f, 0.28f, 0.07f);
    public static readonly float4 DroneBody = Rgba(0.45f, 0.92f, 1.00f);
    public static readonly float4 DroneEdge = Rgba(0.07f, 0.32f, 0.42f);
    public static readonly float4 Thruster = Rgba(1.00f, 1.00f, 0.85f);
    public static readonly float4 Cabin = Rgba(0.88f, 0.97f, 1.00f);
    public static readonly float4 VehicleGlow = new(1.00f, 0.90f, 0.60f, 0.16f);

    // Сталь: фаска стен и предупрежд-разметка шлюзов (жёлтая рамка с чёрным кантом).
    public static readonly float4 WallBevelLight = Rgba(0.30f, 0.31f, 0.34f);
    public static readonly float4 WallBevelDark = Rgba(0.06f, 0.06f, 0.07f);
    public static readonly float4 HazardYellow = Rgba(0.80f, 0.68f, 0.14f);
    public static readonly float4 HazardBlack = Rgba(0.03f, 0.03f, 0.04f);

    // Свечение поверх темноты: окна — холодный циан, открытый шлюз — тёплый, терминал — зелёный.
    public static readonly float4 GlassGlow = new(0.40f, 0.82f, 0.95f, 0.11f);
    public static readonly float4 DoorGlow = new(1.00f, 0.82f, 0.45f, 0.14f);
    public static readonly float4 ScreenGlow = new(0.35f, 0.95f, 0.55f, 0.12f);

    /// <summary>(Заливка, рамка/шов) видимого тайла. Открытый шлюз — пол с жёлтой рамкой.</summary>
    public static (float4 Fill, float4 Border) Visible(TileType tile, bool doorOpen) => tile switch
    {
        // Тёмная сталь с почти чёрными швами — по референсу: пол #2E2E33–#3A3A40, шов #0D0D10.
        TileType.Wall => (Rgba(0.16f, 0.16f, 0.18f), Rgba(0.045f, 0.045f, 0.05f)),
        TileType.Floor => (Rgba(0.23f, 0.235f, 0.26f), Rgba(0.05f, 0.05f, 0.055f)),
        TileType.Door when doorOpen => (Rgba(0.23f, 0.235f, 0.26f), HazardYellow),
        TileType.Door => (Rgba(0.78f, 0.66f, 0.16f), HazardYellow),
        TileType.Glass => (Rgba(0.05f, 0.10f, 0.13f), Rgba(0.28f, 0.62f, 0.74f)),
        TileType.Screen => (Rgba(0.09f, 0.20f, 0.13f), Rgba(0.22f, 0.62f, 0.34f)),
        TileType.Outdoor => (Rgba(0.145f, 0.15f, 0.14f), Rgba(0.06f, 0.065f, 0.06f)),
        TileType.StairsUp => (Rgba(0.34f, 0.33f, 0.32f), Rgba(0.85f, 0.85f, 0.80f)),
        TileType.StairsDown => (Rgba(0.34f, 0.33f, 0.32f), Rgba(0.12f, 0.12f, 0.13f)),
        _ => (Rgba(0.02f, 0.02f, 0.03f), Rgba(0.02f, 0.02f, 0.03f)), // открытый космос
    };

    /// <summary>(Заливка, рамка) тайла в памяти: обесцвеченный и тусклый, но узнаваемый.</summary>
    public static (float4 Fill, float4 Border) Memory(TileType tile)
    {
        var (fill, border) = Visible(tile, doorOpen: false);
        return (Dim(fill), Dim(border));
    }

    private static float4 Dim(float4 c)
    {
        float lum = 0.3f * c.X + 0.59f * c.Y + 0.11f * c.Z;
        float gray = lum * 0.55f;
        const float tint = 0.30f;
        return new float4(
            gray + (c.X * 0.55f - gray) * tint,
            gray + (c.Y * 0.55f - gray) * tint,
            gray + (c.Z * 0.55f - gray) * tint,
            1f);
    }

    private static float4 Rgba(float r, float g, float b) => new(r, g, b, 1f);
}
