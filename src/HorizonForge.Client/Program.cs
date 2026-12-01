// HorizonForge.Client — скелет фазы 0: подключается к серверу, открывает окно
// через BRUTAL (GLFW) и рисует видимый срез мира в консоль, пока не построен
// Vulkan-рендерер (фаза 1 дорожной карты).
// Запуск: dotnet run --project src/HorizonForge.Client [хост [порт [имя]]]

using System.Net.Sockets;
using System.Text;
using Brutal.GlfwApi;
using Brutal.Numerics;
using HorizonForge.Shared;
using HorizonForge.Shared.Net;
using HorizonForge.Shared.World;

string host = args.Length > 0 ? args[0] : "127.0.0.1";
int port = args.Length > 1 && int.TryParse(args[1], out int parsed)
    ? parsed
    : Consts.DefaultPort;
string name = args.Length > 2
    ? args[2]
    : $"player-{Random.Shared.Next(100, 999)}";

try
{
    Console.OutputEncoding = Encoding.UTF8;
}
catch
{
    // вывод перенаправлен — кодировка не критична
}

// 1. Подключение и вход: JoinRequest -> JoinAck -> MapSnapshot.
using var tcp = new TcpClient();
try
{
    await tcp.ConnectAsync(host, port);
}
catch (Exception ex)
{
    Console.WriteLine($"Не удалось подключиться к {host}:{port}. Сначала запусти сервер:");
    Console.WriteLine("  dotnet run --project src/HorizonForge.Server");
    Console.WriteLine($"Подробность: {ex.Message}");
    return 1;
}

NetworkStream stream = tcp.GetStream();
await MessageFraming.SendAsync(stream, MessageId.JoinRequest, new JoinRequest(name));
JoinAck ack = await MessageFraming.ReceiveAsync<JoinAck>(stream, MessageId.JoinAck);
MapSnapshot snapshot = await MessageFraming.ReceiveAsync<MapSnapshot>(stream, MessageId.MapSnapshot);
TileMap map = TileMap.FromBytes(snapshot.Width, snapshot.Height, snapshot.Tiles);
Console.WriteLine($"Подключено: id {ack.PlayerId}, карта {map.Width}x{map.Height}, тик {ack.TickMs} мс");

// 2. Фоновый приём: складывает свежий TickState.
var latest = new StateHolder();
_ = Task.Run(async () =>
{
    try
    {
        while (true)
        {
            TickState state =
                await MessageFraming.ReceiveAsync<TickState>(stream, MessageId.TickState);
            latest.Set(state);
        }
    }
    catch
    {
        latest.Closed = true;
    }
});

// 3. Окно через BRUTAL — код из официального README фреймворка (проверенный минимум).
if (!Glfw.Init())
    throw new Exception("Failed to initialize GLFW");

Glfw.WindowHint(GlfwWindowHint.ClientApi, 0);
var window = Glfw.CreateWindow(new GlfwWindow.CreateInfo
{
    Title = "HorizonForge — BRUTAL client (фаза 0: рендер в консоли)",
    Size = new int2(1280, 720),
});
Console.WriteLine("Окно GLFW открыто. Vulkan-рендерер — фаза 1 плана.");
Console.WriteLine("Управление: WASD/стрелки — шаг. Видно только FOV: тени отбрасывают стены.");

var renderer = new ConsoleMapRenderer(map);
long lastRenderedTick = -1;

// 4. Клиентский цикл: события окна + ввод + отрисовка свежего состояния.
while (!window.ShouldClose)
{
    Glfw.PollEvents();

    if (latest.Closed)
    {
        Console.WriteLine("Соединение с сервером закрыто.");
        break;
    }

    if (Console.KeyAvailable)
    {
        ConsoleKeyInfo key = Console.ReadKey(intercept: true);
        (int dx, int dy) = key.Key switch
        {
            ConsoleKey.W or ConsoleKey.UpArrow => (0, -1),
            ConsoleKey.S or ConsoleKey.DownArrow => (0, 1),
            ConsoleKey.A or ConsoleKey.LeftArrow => (-1, 0),
            ConsoleKey.D or ConsoleKey.RightArrow => (1, 0),
            _ => (0, 0),
        };

        if (dx != 0 || dy != 0)
            await MessageFraming.SendAsync(
                stream, MessageId.InputCommand, new InputCommand(dx, dy));
    }

    TickState? state = latest.Get();
    if (state is not null && state.Tick != lastRenderedTick)
    {
        renderer.Draw(state, ack.PlayerId);
        lastRenderedTick = state.Tick;
    }

    Thread.Sleep(16); // ~60 Гц опроса ввода; серверные тики идут с частотой 10 Гц
}

Glfw.Terminate();
Console.WriteLine("Клиент завершил работу.");
return 0;

/// <summary>Потокобезопасное хранилище последнего TickState.</summary>
internal sealed class StateHolder
{
    private readonly object _lock = new();
    private TickState? _state;

    public bool Closed { get; set; }

    public void Set(TickState state)
    {
        lock (_lock)
            _state = state;
    }

    public TickState? Get()
    {
        lock (_lock)
            return _state;
    }
}
