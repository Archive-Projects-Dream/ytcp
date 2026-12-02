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
/// Станция многоуровневая: игрок ходит по своему уровню, лестницы переносят
/// на уровень выше/ниже, FOV считается по уровню игрока. Летающая техника
/// двигается по маршрутам на своём уровне и рассылается всем — она в небе.
/// </summary>
public sealed class GameServer
{
    private readonly object _lock = new();
    private readonly List<Session> _sessions = [];
    private readonly Station _station = WorldGen.GenerateStation();
    private readonly List<Vehicle> _vehicles = WorldGen.CreateVehicles();
    private int _nextPlayerId = 1;

    public async Task RunAsync(int port)
    {
        var listener = new TcpListener(IPAddress.Any, port);
        listener.Start();
        Console.WriteLine(
            $"[Server] станция {_station.Width}x{_station.Height}, уровней {_station.LevelCount}, " +
            $"техники {_vehicles.Count}, порт {port}, тик {Consts.TickMs} мс");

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

            SpawnAtStreet(session.Entity);

            await session.SendAsync(
                MessageId.JoinAck, new JoinAck(session.Entity.Id, Consts.TickMs));
            await session.SendAsync(
                MessageId.MapSnapshot,
                new MapSnapshot(
                    _station.Width, _station.Height, _station.LevelCount,
                    _station.AllLevelsToBytes(), _station.AllDoors()));
            Console.WriteLine(
                $"[Server] вошёл {session.Name} (id {session.Entity.Id}) на уровень {session.Entity.Z + 1}");

            // Клиент уже получил все шлюзы в MapSnapshot — отмечаем их
            // «известными», чтобы не слать дублирующую синхронизацию в первом тике.
            foreach ((int doorZ, int doorX, int doorY) in _station.DoorTiles())
                session.SentDoorStates[DoorKey(doorZ, doorX, doorY)] =
                    _station.IsDoorOpen(doorZ, doorX, doorY);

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

    /// <summary>Ключ шлюза для SentDoorStates: уровень + индекс тайла.</summary>
    private int DoorKey(int z, int x, int y) => z * _station.Width * _station.Height + _station.Index(x, y);

    /// <summary>Точка входа — ближайшая к центру улицы клетка под открытым небом (или пол).</summary>
    private void SpawnAtStreet(PlayerEntity entity)
    {
        entity.Z = 0;
        TileMap map = _station.Map;
        int maxRadius = Math.Max(map.Width, map.Height);

        for (int r = 0; r < maxRadius; r++)
        for (int dy = -r; dy <= r; dy++)
        for (int dx = -r; dx <= r; dx++)
        {
            int x = WorldGen.SpawnX + dx;
            int y = WorldGen.SpawnY + dy;
            if (!map.InBounds(x, y))
                continue;

            TileType tile = map[x, y];
            if (tile == TileType.Outdoor || tile == TileType.Floor)
            {
                entity.X = x;
                entity.Y = y;
                return;
            }
        }
    }

    /// <summary>
    /// Нажатие E: если игрок стоит в шлюзе — переключается этот шлюз;
    /// иначе — шлюз в одном из четырёх соседних тайлов того же уровня.
    /// Шлюз не закрывается, пока кто-то стоит в проёме (как в SS13).
    /// </summary>
    private void ToggleDoorNear(Session actor, Session[] alive)
    {
        int z = actor.Entity.Z;
        if (_station.IsDoor(z, actor.Entity.X, actor.Entity.Y))
        {
            TryToggle(z, actor.Entity.X, actor.Entity.Y, alive);
            return;
        }

        (int dx, int dy)[] offsets = { (0, -1), (0, 1), (-1, 0), (1, 0) };
        foreach (var (dx, dy) in offsets)
        {
            int x = actor.Entity.X + dx;
            int y = actor.Entity.Y + dy;
            if (_station.IsDoor(z, x, y) && TryToggle(z, x, y, alive))
                return; // одно нажатие E — один шлюз
        }
    }

    /// <summary>Переключить шлюз; false, если закрываемый шлюз занят игроком.</summary>
    private bool TryToggle(int z, int x, int y, Session[] alive)
    {
        bool closing = _station.IsDoorOpen(z, x, y);
        if (closing && alive.Any(p => p.Entity.Z == z && p.Entity.X == x && p.Entity.Y == y))
            return false; // в проёме стоит игрок — не закрываем

        return _station.ToggleDoor(z, x, y);
    }

    private async Task TickLoopAsync()
    {
        long tick = 0;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(Consts.TickMs));

        while (await timer.WaitForNextTickAsync())
        {
            tick++;

            // 0. Летающая техника идёт по маршрутам независимо от наличия игроков.
            float dt = Consts.TickMs / 1000f;
            foreach (Vehicle vehicle in _vehicles)
                vehicle.Advance(dt);
            VehicleState[] vehicleStates = [.. _vehicles.Select(v => v.ToState())];

            Session[] alive;
            lock (_lock)
                alive = [.. _sessions.Where(s => s.Joined)];
            if (alive.Length == 0)
                continue;

            // 1. Исполняем накопленные намерения: шаги (с лестницами) и взаимодействие (E).
            foreach (Session s in alive)
            {
                while (s.Commands.TryDequeue(out var intent))
                {
                    if (intent.Interact)
                    {
                        ToggleDoorNear(s, alive);
                        continue;
                    }

                    PlayerEntity e = s.Entity;
                    int nx = e.X + intent.Dx;
                    int ny = e.Y + intent.Dy;
                    int z = e.Z;
                    if (!_station.InBounds(nx, ny) || _station.BlocksMovement(z, nx, ny))
                        continue;

                    e.X = nx;
                    e.Y = ny;

                    // Шаг на лестницу: тот же (x, y) уровнем выше/ниже, если там можно стоять.
                    TileType tile = _station.Level(z)[nx, ny];
                    if (tile == TileType.StairsUp)
                        TryChangeLevel(e, z + 1);
                    else if (tile == TileType.StairsDown)
                        TryChangeLevel(e, z - 1);
                }
            }

            // 2. FOV каждого игрока по его уровню; каждому отправляем ТОЛЬКО видимое.
            foreach (Session s in alive)
            {
                PlayerEntity e = s.Entity;
                int z = e.Z;
                var visible = new HashSet<int>();
                FieldOfView.ComputeVisible(_station, e.X, e.Y, z, Consts.ViewRadius, visible);

                PlayerState[] others = alive
                    .Where(o => o != s && o.Entity.Z == z && visible.Contains(_station.Index(o.Entity.X, o.Entity.Y)))
                    .Select(o => new PlayerState(o.Entity.Id, o.Entity.X, o.Entity.Y, o.Entity.Z))
                    .ToArray();

                var state = new TickState(
                    tick, e.X, e.Y, z, [.. visible], others, vehicleStates);

                try
                {
                    await s.SendAsync(MessageId.TickState, state);
                }
                catch
                {
                    s.Close(); // сокет умер — сессию уберёт HandleClientAsync
                    continue;
                }

                // 3. Шлюзы в поле зрения: шлём состояние, только если оно устарело
                //    для этого игрока (впервые увидел или кто-то переключил).
                foreach ((int doorZ, int doorX, int doorY) in _station.DoorTiles())
                {
                    if (doorZ != z || !visible.Contains(_station.Index(doorX, doorY)))
                        continue;

                    int key = DoorKey(doorZ, doorX, doorY);
                    bool open = _station.IsDoorOpen(doorZ, doorX, doorY);
                    if (s.SentDoorStates.TryGetValue(key, out bool sent) && sent == open)
                        continue;

                    s.SentDoorStates[key] = open;
                    try
                    {
                        await s.SendAsync(
                            MessageId.DoorUpdate, new DoorState(doorZ, doorX, doorY, open));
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

    private bool TryChangeLevel(PlayerEntity e, int targetZ)
    {
        if (!_station.HasLevel(targetZ) || _station.BlocksMovement(targetZ, e.X, e.Y))
            return false;

        e.Z = targetZ;
        return true;
    }
}
