using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using HorizonForge.Shared;
using HorizonForge.Shared.Net;
using HorizonForge.Shared.Vision;
using HorizonForge.Shared.World;

namespace HorizonForge.Server;

/// <summary>
/// Authoritative-сервер в духе SS13: один фиксированный игровой цикл (тики),
/// клиенты только присылают намерения и рисуют то, что сервер счёл видимым.
/// </summary>
public sealed class GameServer
{
    private readonly object _lock = new();
    private readonly List<Session> _sessions = [];
    private readonly TileMap _map = WorldGen.GenerateStation();
    private int _nextPlayerId = 1;

    public async Task RunAsync(int port)
    {
        var listener = new TcpListener(IPAddress.Any, port);
        listener.Start();
        Console.WriteLine(
            $"[Server] станция {_map.Width}x{_map.Height}, порт {port}, тик {Consts.TickMs} мс");

        _ = Task.Run(TickLoopAsync);

        while (true)
        {
            TcpClient tcp = await listener.AcceptTcpClientAsync();
            Session session = new(tcp, _nextPlayerId++);

            bool accepted;
            lock (_lock)
            {
                accepted = _sessions.Count < Consts.MaxPlayers;
                if (accepted)
                    _sessions.Add(session);
            }

            if (accepted)
                _ = Task.Run(() => HandleClientAsync(session));
            else
                tcp.Close();
        }
    }

    private async Task HandleClientAsync(Session session)
    {
        try
        {
            var join = await MessageFraming.ReceiveAsync<JoinRequest>(
                session.Stream, MessageId.JoinRequest);
            session.Name = string.IsNullOrWhiteSpace(join.Name)
                ? $"player-{session.Entity.Id}"
                : join.Name;

            SpawnAtStationCenter(session.Entity);

            await session.SendAsync(
                MessageId.JoinAck, new JoinAck(session.Entity.Id, Consts.TickMs));
            await session.SendAsync(
                MessageId.MapSnapshot,
                new MapSnapshot(_map.Width, _map.Height, _map.ToBytes()));
            Console.WriteLine($"[Server] вошёл {session.Name} (id {session.Entity.Id})");

            // Читаем намерения клиента до отключения; исполняет их тик-цикл.
            while (session.Connected)
            {
                var (id, json) = await MessageFraming.ReadAsync(session.Stream);
                if (id == MessageId.InputCommand)
                {
                    var cmd = JsonSerializer.Deserialize<InputCommand>(json);
                    if (cmd is { Dx: >= -1 and <= 1, Dy: >= -1 and <= 1 })
                        session.Commands.Enqueue(cmd);
                }
            }
        }
        catch (Exception ex) // обрыв соединения — штатная ситуация
        {
            Console.WriteLine($"[Server] {session.Name}: отключение ({ex.Message})");
        }
        finally
        {
            lock (_lock)
                _sessions.Remove(session);
            session.Dispose();
        }
    }

    private void SpawnAtStationCenter(PlayerEntity entity)
    {
        int centerX = _map.Width / 2;
        int centerY = _map.Height / 2;
        int maxRadius = Math.Max(_map.Width, _map.Height);

        for (int r = 0; r < maxRadius; r++)
        for (int dy = -r; dy <= r; dy++)
        for (int dx = -r; dx <= r; dx++)
        {
            int x = centerX + dx;
            int y = centerY + dy;
            if (_map.InBounds(x, y) && _map[x, y] == TileType.Floor)
            {
                entity.X = x;
                entity.Y = y;
                return;
            }
        }
    }

    private async Task TickLoopAsync()
    {
        long tick = 0;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(Consts.TickMs));

        while (await timer.WaitForNextTickAsync())
        {
            tick++;

            Session[] alive;
            lock (_lock)
                alive = [.. _sessions];
            if (alive.Length == 0)
                continue;

            // 1. Исполняем накопленные намерения — пошаговое движение по тайлам.
            foreach (Session s in alive)
            {
                while (s.Commands.TryDequeue(out var cmd))
                {
                    int nx = s.Entity.X + cmd.Dx;
                    int ny = s.Entity.Y + cmd.Dy;
                    if (_map.InBounds(nx, ny) && !_map[nx, ny].BlocksMovement())
                    {
                        s.Entity.X = nx;
                        s.Entity.Y = ny;
                    }
                }
            }

            // 2. FOV каждого игрока; каждому отправляем ТОЛЬКО видимое состояние.
            foreach (Session s in alive)
            {
                var visible = new HashSet<int>();
                FieldOfView.ComputeVisible(
                    _map, s.Entity.X, s.Entity.Y, Consts.ViewRadius, visible);

                PlayerState[] others = alive
                    .Where(o => o != s && visible.Contains(_map.Index(o.Entity.X, o.Entity.Y)))
                    .Select(o => new PlayerState(o.Entity.Id, o.Entity.X, o.Entity.Y))
                    .ToArray();

                var state = new TickState(
                    tick, s.Entity.X, s.Entity.Y, [.. visible], others);

                try
                {
                    await s.SendAsync(MessageId.TickState, state);
                }
                catch
                {
                    s.Close(); // сокет умер — сессию уберёт HandleClientAsync
                }
            }

            if (tick % 600 == 0) // раз в минуту — сводка
                Console.WriteLine($"[Server] tick {tick}, игроков: {alive.Length}");
        }
    }
}
