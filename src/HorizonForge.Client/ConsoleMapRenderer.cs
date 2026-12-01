using System.Text;
using HorizonForge.Shared.Net;
using HorizonForge.Shared.World;

namespace HorizonForge.Client;

/// <summary>
/// Временный «рендерер» фазы 0: рисует станцию в консоль.
/// Три уровня видимости — сердце переносимых теней (HorizonShadows, PR #77):
///   — видимый тайл: яркий цвет (сервер прислал его в FOV);
///   — виденный раньше: серый «сувенир» памяти — туман войны, как в SS13;
///   — никогда не виденный: пустота, тайл клиенту даже не присылали.
/// Заменяется Vulkan-рендерером в фазе 1 (см. Render/VulkanRendererStub.cs).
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
    private const string MemoryColor = "\x1b[90m";  // тёмно-серый
    private const string SelfColor = "\x1b[92m";    // зелёный
    private const string OtherColor = "\x1b[95m";  // маджента

    private readonly TileMap _map;

    /// <summary>Тайл когда-либо был в FOV — туман войны.</summary>
    private readonly bool[] _seen;

    /// <summary>Последняя увиденная раскладка тайлов (для «памяти»).</summary>
    private readonly byte[] _lastSeen;

    public ConsoleMapRenderer(TileMap map)
    {
        _map = map;
        _seen = new bool[map.Width * map.Height];
        _lastSeen = new byte[map.Width * map.Height];
    }

    public void Draw(TickState state, Station station, int selfId)
    {
        var visible = new HashSet<int>(state.VisibleTiles);
        var othersByIndex = new Dictionary<int, int>();
        foreach (PlayerState player in state.Players)
            othersByIndex[_map.Index(player.X, player.Y)] = player.Id;

        // Память: всё, что видно сейчас, запоминается «навсегда».
        foreach (int idx in visible)
        {
            _seen[idx] = true;
            _lastSeen[idx] = (byte)station.Map[idx % _map.Width, idx / _map.Width];
        }

        var sb = new StringBuilder((_map.Width + 32) * (_map.Height + 4));
        sb.Append("tick ").Append(state.Tick)
          .Append(" | вы: ").Append(state.SelfX).Append(',').Append(state.SelfY)
          .Append(" | видно тайлов: ").Append(visible.Count).AppendLine()
          .Append("WASD — шаг, E — шлюз, Esc — выход | яркое = видно, серое = память").AppendLine();

        string color = "";
        for (int y = 0; y < _map.Height; y++)
        {
            for (int x = 0; x < _map.Width; x++)
            {
                int idx = _map.Index(x, y);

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
                    TileType tile = station.Map[x, y];
                    switch (tile)
                    {
                        case TileType.Wall:
                            SetColor(WallColor);
                            sb.Append('#');
                            break;
                        case TileType.Door:
                            SetColor(DoorColor);
                            sb.Append(station.IsDoorOpen(x, y) ? '/' : '+');
                            break;
                        case TileType.Glass:
                            SetColor(GlassColor);
                            sb.Append('=');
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
                else if (_seen[idx])
                {
                    // Тень памяти: тайл запомнился, но сейчас не виден.
                    // Состояние шлюза в памяти не хранится — рисуем закрытым.
                    SetColor(MemoryColor);
                    sb.Append(Glyph((TileType)_lastSeen[idx]));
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
          .Append(" | игроков в FOV: ").Append(state.Players.Length);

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
            _ => '·',
        };
    }
}
