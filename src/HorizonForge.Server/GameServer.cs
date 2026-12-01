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
    private readonly Station _station = new(WorldGen.GenerateStation());
    private int _nextPlayerId = 1;

    public async Task RunAsync(int port)
    {
        var listener = new TcpListener(IPAddress.Any, port);
        listener.Start();
        Console.WriteLine(
            $"[Server] станция {_station.Map.Width}x{_station.Map.Height}, порт {port}, тик {Consts.TickMs} мс");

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
                new MapSnapshot(
                    _station.Map.Width, _station.Map.Height,
                    _station.Map.ToBytes(), _station.AllDoors()));
            Console.WriteLine($"[Server] вошёл {session.Name} (id {session.Entity.Id})");

            // Клиент уже получил все шлюзы в MapSnapshot — отмечаем их
            // «известными», чтобы не слать дублирующую синхронизацию в первом тике.
            foreach ((int doorX, int doorY) in _station.DoorTiles())
                session.SentDoorStates[_station.Index(doorX, doorY)] =
                    _station.IsDoorOpen(doorX, doorY);

            session.Joined = true; // теперь игрок получает тики

            // Читаем намерения клиента до отключения; исполняет их тик-цикл.
            while (session.Connected)
            {
                var (id, json) = await MessageFraming.ReadAsync(session.Stream);
                if (id == MessageId.InputCommand)
                {
                    var cmd = JsonSerializer.Deserialize<InputCommand>(json);
                    if (cmd is { Dx: >= -1 and <= 1, Dy: >= -1 and <= 1 })
                        session.Commands.Enqueue(new PlayerIntent(cmd.Dx, cmd.Dy, Interact: false));
                }
                else if (id == MessageId.InteractCommand)
                {
                    if (JsonSerializer.Deserialize<InteractCommand>(json) is not null)
                        session.Commands.Enqueue(new PlayerIntent(0, 0, Interact: true));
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
        int centerX = _station.Map.Width / 2;
        int centerY = _station.Map.Height / 2;
        int maxRadius = Math.Max(_station.Map.Width, _station.Map.Height);

        for (int r = 0; r < maxRadius; r++)
        for (int dy = -r; dy <= r; dy++)
        for (int dx = -r; dx <= r; dx++)
        {
            int x = centerX + dx;
            int y = centerY + dy;
            if (_station.InBounds(x, y) && _station.Map[x, y] == TileType.Floor)
            {
                entity.X = x;
                entity.Y = y;
                return;
            }
        }
    }

    /// <summary>
    /// Нажатие E: если игрок стоит в шлюзе — переключается этот шлюз;
    /// иначе — шлюз в одном из четырёх соседних тайлов.
    /// Шлюз не закрывается, пока кто-то стоит в проёме (как в SS13).
    /// </summary>
    private void ToggleDoorNear(Session actor, Session[] alive)
    {
        if (_station.IsDoor(actor.Entity.X, actor.Entity.Y))
        {
            TryToggle(actor.Entity.X, actor.Entity.Y, alive);
            return;
        }

        (int dx, int dy)[] offsets = { (0, -1), (0, 1), (-1, 0), (1, 0) };
        foreach (var (dx, dy) in offsets)
        {
            int x = actor.Entity.X + dx;
            int y = actor.Entity.Y + dy;
            if (_station.IsDoor(x, y) && TryToggle(x, y, alive))
                return; // одно нажатие E — один шлюз
        }
    }

    /// <summary>Переключить шлюз; false, если закрываемый шлюз занят игроком.</summary>
    private bool TryToggle(int x, int y, Session[] alive)
    {
        bool closing = _station.IsDoorOpen(x, y);
        if (closing && alive.Any(p => p.Entity.X == x && p.Entity.Y == y))
            return false; // в проёме стоит игрок — не закрываем

        return _station.ToggleDoor(x, y);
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
                alive = [.. _sessions.Where(s => s.Joined)];
            if (alive.Length == 0)
                continue;

            // 1. Исполняем накопленные намерения: шаги и взаимодействие (E).
            foreach (Session s in alive)
            {
                while (s.Commands.TryDequeue(out var intent))
                {
                    if (intent.Interact)
                    {
                        ToggleDoorNear(s, alive);
                        continue;
                    }

                    int nx = s.Entity.X + intent.Dx;
                    int ny = s.Entity.Y + intent.Dy;
                    if (_station.InBounds(nx, ny) && !_station.BlocksMovement(nx, ny))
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
                    _station, s.Entity.X, s.Entity.Y, Consts.ViewRadius, visible);

                PlayerState[] others = alive
                    .Where(o => o != s && visible.Contains(_station.Index(o.Entity.X, o.Entity.Y)))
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
                    continue;
                }

                // 3. Шлюзы в поле зрения: слит состояние, только если оно устарело
                //    для этого игрока (впервые увидел или кто-то переключил).
                foreach ((int doorX, int doorY) in _station.DoorTiles())
                {
                    int doorIdx = _station.Index(doorX, doorY);
                    if (!visible.Contains(doorIdx))
                        continue;

                    bool open = _station.IsDoorOpen(doorX, doorY);
                    if (s.SentDoorStates.TryGetValue(doorIdx, out bool sent) && sent == open)
                        continue;

                    s.SentDoorStates[doorIdx] = open;
                    try
                    {
                        await s.SendAsync(
                            MessageId.DoorUpdate, new DoorState(doorX, doorY, open));
                    }
                    catch
                    {
                        s.Close();
                    }
                }
            }

            if (tick % 600 == 0) // раз в минуту — сводка
                Console.WriteLine($"[Server] tick {tick}, игроков: {alive.Length}");
        }
    }
}
