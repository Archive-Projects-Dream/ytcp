using System.Text;
using HorizonForge.Shared.Net;
using HorizonForge.Shared.World;

namespace HorizonForge.Client;

/// <summary>
/// Временный «рендерер» фазы 0: рисует карту в консоль.
/// Тайлы вне FOV — пробелы: это и есть серверная raycast-тень.
/// Заменяется Vulkan-рендерером в фазе 1 (см. Render/VulkanRendererStub.cs).
/// </summary>
public sealed class ConsoleMapRenderer
{
    private readonly TileMap _map;

    public ConsoleMapRenderer(TileMap map) => _map = map;

    public void Draw(TickState state, int selfId)
    {
        var visible = new HashSet<int>(state.VisibleTiles);
        var othersByIndex = new Dictionary<int, int>();
        foreach (PlayerState player in state.Players)
            othersByIndex[_map.Index(player.X, player.Y)] = player.Id;

        var sb = new StringBuilder((_map.Width + 2) * (_map.Height + 4));
        sb.Append("tick ").Append(state.Tick)
          .Append(" | вы: ").Append(state.SelfX).Append(',').Append(state.SelfY)
          .Append(" | видно тайлов: ").Append(visible.Count)
          .Append(" | WASD — движение").AppendLine();

        for (int y = 0; y < _map.Height; y++)
        {
            for (int x = 0; x < _map.Width; x++)
            {
                int idx = _map.Index(x, y);

                if (state.SelfX == x && state.SelfY == y)
                {
                    sb.Append('@');
                    continue;
                }

                if (!visible.Contains(idx))
                {
                    sb.Append(' '); // тень: тайл вне FOV
                    continue;
                }

                if (othersByIndex.TryGetValue(idx, out _))
                {
                    sb.Append('o');
                    continue;
                }

                sb.Append(_map[x, y] switch
                {
                    TileType.Wall => '#',
                    TileType.Door => '+',
                    TileType.Floor => '.',
                    _ => ' ',
                });
            }

            sb.AppendLine();
        }

        sb.Append("id ").Append(selfId).Append(" | игроков в FOV: ").Append(state.Players.Length);

        Console.SetCursorPosition(0, 0);
        Console.Write(sb.ToString());
    }
}
