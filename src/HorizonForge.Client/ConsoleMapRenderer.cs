using System.Text;
using HorizonForge.Client.Render;
using HorizonForge.Shared.Net;
using HorizonForge.Shared.World;

namespace HorizonForge.Client;

/// <summary>
/// Консольный рендер — фолбэк на случай, если Vulkan недоступен, или режим --console.
/// Рисует этаж игрока в терминал с ANSI-цветами. Три уровня видимости — сердце
/// переносимых теней (HorizonShadows, PR #77): видимый тайл — яркий цвет,
/// виденный раньше — серый, никогда не виденный — пустота. Лучевые тени с мягким
/// краем и «рентген» верхнего уровня — только в Vulkan-рендерере; здесь тайлы.
/// Память виденного хранит <see cref="FogOfWar"/> — общая с Vulkan-рендерером.
/// </summary>
public sealed class ConsoleMapRenderer
{
    // ANSI SGR-цвета (в Windows включаются через WinAnsi.Enable()).
    private const string Reset = "\x1b[0m";
    private const string WallColor = "\x1b[97m";    // ярко-белый
    private const string FloorColor = "\x1b[37m";   // серый
    private const string DoorColor = "\x1b[93m";    // жёлтый
    private const string GlassColor = "\x1b[96m";   // голубой
    private const string SpaceColor = "\x1b[94m";   // синий
    private const string StreetColor = "\x1b[92m";  // зелёный — улица
    private const string StairsColor = "\x1b[97m";  // белый
    private const string ScreenColor = "\x1b[92m";  // зелёный терминал
    private const string MemoryColor = "\x1b[90m";  // тёмно-серый
    private const string SelfColor = "\x1b[92m";    // зелёный
    private const string OtherColor = "\x1b[95m";   // маджента

    private readonly Station _station;
    private readonly FogOfWar _fog;

    public ConsoleMapRenderer(Station station, FogOfWar fog)
    {
        _station = station;
        _fog = fog;
    }

    public void Draw(TickState state, Station station, int selfId)
    {
        int z = state.SelfZ;
        TileMap map = station.Level(z);
        var visible = new HashSet<int>(state.VisibleTiles);
        var othersByIndex = new Dictionary<int, int>();
        foreach (PlayerState player in state.Players)
        {
            if (player.Z == z)
                othersByIndex[map.Index(player.X, player.Y)] = player.Id;
        }

        // Память: всё, что видно сейчас, запоминается «навсегда».
        _fog.Observe(z, state.VisibleTiles, map);

        var sb = new StringBuilder((map.Width + 32) * (map.Height + 4));
        sb.Append("tick ").Append(state.Tick)
          .Append(" | вы: ").Append(state.SelfX).Append(',').Append(state.SelfY)
          .Append(" | этаж ").Append(z + 1).Append('/').Append(station.LevelCount)
          .Append(" | видно тайлов: ").Append(visible.Count).AppendLine()
          .Append("WASD — шаг, E — шлюз, Esc — выход | яркое = видно, серое = память | ^ лестница вверх, v вниз")
          .AppendLine();

        // Техника над головой: стоим под открытым небом, а она летит этажом выше.
        if (map[state.SelfX, state.SelfY] == TileType.Outdoor && station.HasLevel(z + 1))
        {
            int overhead = 0;
            foreach (VehicleState vehicle in state.Vehicles)
            {
                if (vehicle.Z == z + 1)
                {
                    overhead++;
                    sb.Append("над головой: техника ").Append(vehicle.Kind == 0 ? "автобус" : "дрон")
                      .Append(" в (").Append(vehicle.X.ToString("F1")).Append(", ")
                      .Append(vehicle.Y.ToString("F1")).Append(")  ");
                }
            }

            if (overhead > 0)
                sb.AppendLine();
        }

        string color = "";
        for (int y = 0; y < map.Height; y++)
        {
            for (int x = 0; x < map.Width; x++)
            {
                int idx = map.Index(x, y);

                // Персонаж — всегда на виду: свои координаты клиенту известны.
                if (state.SelfX == x && state.SelfY == y)
                {
                    SetColor(SelfColor);
                    sb.Append('@');
                    continue;
                }

                // Другие игроки: сервер присылает только тех, кто в FOV.
                if (othersByIndex.TryGetValue(idx, out _))
                {
                    SetColor(OtherColor);
                    sb.Append('o');
                    continue;
                }

                if (visible.Contains(idx))
                {
                    TileType tile = map[x, y];
                    switch (tile)
                    {
                        case TileType.Wall:
                            SetColor(WallColor);
                            sb.Append('#');
                            break;
                        case TileType.Door:
                            SetColor(DoorColor);
                            sb.Append(station.IsDoorOpen(z, x, y) ? '/' : '+');
                            break;
                        case TileType.Glass:
                            SetColor(GlassColor);
                            sb.Append('=');
                            break;
                        case TileType.Outdoor:
                            SetColor(StreetColor);
                            sb.Append(',');
                            break;
                        case TileType.StairsUp:
                            SetColor(StairsColor);
                            sb.Append('^');
                            break;
                        case TileType.StairsDown:
                            SetColor(StairsColor);
                            sb.Append('v');
                            break;
                        case TileType.Screen:
                            SetColor(ScreenColor);
                            sb.Append('$');
                            break;
                        case TileType.Floor:
                            SetColor(FloorColor);
                            sb.Append('.');
                            break;
                        default:
                            SetColor(SpaceColor);
                            sb.Append('·');
                            break;
                    }
                }
                else if (_fog.IsSeen(z, x, y))
                {
                    // Тень памяти: тайл запомнился, но сейчас не виден.
                    // Состояние шлюза в памяти не хранится — рисуем закрытым.
                    SetColor(MemoryColor);
                    sb.Append(Glyph(_fog.LastSeen(z, x, y)));
                }
                else
                {
                    // Тень: тайла нет ни в FOV, ни в памяти.
                    sb.Append(' ');
                }
            }

            sb.AppendLine().Append(Reset);
            color = "";
        }

        sb.Append("id ").Append(selfId)
          .Append(" | игроков в FOV: ").Append(state.Players.Length)
          .Append(" | техники в небе: ").Append(state.Vehicles.Length);

        Console.SetCursorPosition(0, 0);
        Console.Write(sb.ToString());

        return;

        // Меняет цвет, только если он действительно поменялся.
        void SetColor(string next)
        {
            if (next == color)
                return;
            sb.Append(next);
            color = next;
        }

        static char Glyph(TileType tile) => tile switch
        {
            TileType.Wall => '#',
            TileType.Door => '+',
            TileType.Glass => '=',
            TileType.Floor => '.',
            TileType.Outdoor => ',',
            TileType.StairsUp => '^',
            TileType.StairsDown => 'v',
            TileType.Screen => '$',
            _ => '·',
        };
    }
}
