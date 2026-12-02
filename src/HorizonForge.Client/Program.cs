// HorizonForge.Client — фаза 1: станция, персонажи и тени рисуются в окне через Vulkan
// (BRUTAL: Vulkan.Abstractions + VMA + ShaderC, свопчейн из окна GLFW). Три уровня
// видимости — видно / память (туман войны) / тень — считаются на сервере (raycast-FOV),
// клиент лишь раскрашивает. Консольный рендер остался фолбэком: флаг --console или
// отсутствие Vulkan. Управление: WASD/стрелки — шаг, E — шлюз, -/= — масштаб, Esc — выход.
// Запуск: dotnet run --project src/HorizonForge.Client [хост [порт [имя]]] [--console]

using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Brutal.GlfwApi;
using Brutal.Numerics;
using HorizonForge.Client;
using HorizonForge.Client.Render;
using HorizonForge.Shared;
using HorizonForge.Shared.Net;
using HorizonForge.Shared.World;

// Аргументы: позиционные [хост [порт [имя]]] и флаг --console в любом месте.
string[] positional = args.Where(a => a != "--console").ToArray();
bool consoleMode = args.Contains("--console");
string host = positional.Length > 0 ? positional[0] : "127.0.0.1";
int port = positional.Length > 1 && int.TryParse(positional[1], out int parsed)
    ? parsed
    : Consts.DefaultPort;
string name = positional.Length > 2
    ? positional[2]
    : $"player-{Random.Shared.Next(100, 999)}";

try
{
    Console.OutputEncoding = Encoding.UTF8;
}
catch
{
    // вывод перенаправлен — кодировка не критична
}
if (OperatingSystem.IsWindows())
    WinAnsi.Enable(); // ANSI-цвета в консоли Windows (Windows Terminal и новые conhost)

// 1. Подключение и вход: JoinRequest -> JoinAck -> MapSnapshot.
// Подключаемся с несколькими попытками: при запуске из VS Code пресетом
// «Сервер + Клиент» клиент стартует одновременно с сервером и может
// прийти раньше, чем сервер успеет занять порт.
const int connectAttempts = 20; // 20 × 250 мс = до ~5 секунд ожидания сервера
TcpClient? connection = null;
Exception? lastError = null;
for (int attempt = 1; attempt <= connectAttempts; attempt++)
{
    var candidate = new TcpClient();
    try
    {
        await candidate.ConnectAsync(host, port);
        connection = candidate;
        break;
    }
    catch (Exception ex)
    {
        lastError = ex;
        candidate.Dispose(); // после неудачного Connect экземпляр непригоден — нужен новый
        if (attempt < connectAttempts)
        {
            Console.WriteLine($"Сервер {host}:{port} ещё не готов (попытка {attempt}/{connectAttempts})...");
            await Task.Delay(250);
        }
    }
}

if (connection is null)
{
    Console.WriteLine($"Не удалось подключиться к {host}:{port} за {connectAttempts} попыток. Сначала запусти сервер:");
    Console.WriteLine("  dotnet run --project src/HorizonForge.Server");
    Console.WriteLine($"Подробность: {lastError?.Message}");
    return 1;
}

using var tcp = connection;

NetworkStream stream = tcp.GetStream();
await MessageFraming.SendAsync(stream, MessageId.JoinRequest, new JoinRequest(name));
JoinAck ack = await MessageFraming.ReceiveAsync<JoinAck>(stream, MessageId.JoinAck);
MapSnapshot snapshot = await MessageFraming.ReceiveAsync<MapSnapshot>(stream, MessageId.MapSnapshot);

// Локальная копия станции: все уровни + состояние всех шлюзов из снимка.
var station = Station.FromSnapshot(snapshot);
Console.WriteLine(
    $"Подключено: id {ack.PlayerId}, карта {station.Width}x{station.Height}, " +
    $"уровней {station.LevelCount}, шлюзов: {snapshot.Doors.Length}, тик {ack.TickMs} мс");

// 2. Фоновый приём: свежий TickState + события шлюзов складываются в очереди.
var latest = new StateHolder();
var doorUpdates = new ConcurrentQueue<DoorState>();
_ = Task.Run(async () =>
{
    try
    {
        while (true)
        {
            var (id, json) = await MessageFraming.ReadAsync(stream);
            if (id == MessageId.TickState)
            {
                TickState? state = JsonSerializer.Deserialize<TickState>(json);
                if (state is not null)
                    latest.Set(state);
            }
            else if (id == MessageId.DoorUpdate)
            {
                DoorState? door = JsonSerializer.Deserialize<DoorState>(json);
                if (door is not null)
                    doorUpdates.Enqueue(door);
            }
        }
    }
    catch
    {
        latest.Closed = true;
    }
});

// 3. Окно через BRUTAL — паттерн из сэмплов HelloGlfw и DemoVulkan.
if (!Glfw.Init())
    throw new InvalidOperationException("Failed to initialize GLFW");

try
{
    // Рисуем через Vulkan, поэтому окно создаётся БЕЗ OpenGL-контекста (GLFW_NO_API).
    // Без этого хинта GLFW делает OpenGL-контекст, в который никто не рисует, —
    // и окно остаётся белым. В консольном режиме окно всё равно нужно для ввода.
    Glfw.WindowHint(GlfwWindowHint.ClientApi, Glfw.Constants.GLFW_NO_API);

    using var window = Glfw.CreateWindow(new GlfwWindow.CreateInfo
    {
        Title = "HorizonForge — BRUTAL client (фаза 1: Vulkan)",
        Size = new int2(1280, 720),
        Monitor = GlfwMonitor.Null,
        Share = null,
    });

    // Нажатия по событиям: Esc — выход, E — шлюз, -/= — масштаб тайла.
    // Callback вызывается в Glfw.PollEvents() из главного потока, поэтому гонок нет.
    bool wantInteract = false;
    int zoomDelta = 0;
    window.OnKey += (handle, key, _, action, _) =>
    {
        if (action != GlfwKeyAction.Press)
            return;
        if (key == GlfwKey.Escape)
            handle.ShouldClose = true;
        else if (key == GlfwKey.E)
            wantInteract = true;
        else if (key == GlfwKey.Equal)
            zoomDelta += 4;
        else if (key == GlfwKey.Minus)
            zoomDelta -= 4;
    };

    Console.WriteLine("Управление: WASD/стрелки — шаг (окно должно быть в фокусе), E — шлюз, -/= — масштаб, Esc — выход.");
    Console.WriteLine("Яркие тайлы — в поле зрения, свет гаснет к краю; тускло-серые — память; чёрное — тень за стенами.");
    Console.WriteLine("Лестницы: светлый тайл с белой рамкой — наверх, с тёмной — вниз. На улице видно технику этажом выше.");

    // 4. Рендерер: Vulkan; если недоступен — честно говорим и рисуем в консоль.
    var fog = new FogOfWar(station);
    VulkanRenderer? gpu = null;
    ConsoleMapRenderer? consoleRenderer = null;
    if (consoleMode)
    {
        consoleRenderer = new ConsoleMapRenderer(station, fog);
        Console.WriteLine("Рендер: консоль (--console).");
    }
    else
    {
        try
        {
            gpu = new VulkanRenderer(window, station, fog);
            Console.WriteLine($"Рендер: Vulkan, свопчейн {gpu.Width}x{gpu.Height}, тайл {gpu.TileSize:F0} px.");
        }
        catch (Exception ex)
        {
            Console.WriteLine("Vulkan недоступен — переключаюсь на консольный рендер.");
            Console.WriteLine($"  Причина: {ex.Message}");
            consoleRenderer = new ConsoleMapRenderer(station, fog);
        }
    }

    long lastRenderedTick = -1;
    long lastMoveSentMs = 0;

    // 5. Клиентский цикл: события окна + ввод + отрисовка свежего состояния.
    while (!window.ShouldClose)
    {
        Glfw.PollEvents();

        if (latest.Closed)
        {
            Console.WriteLine("Соединение с сервером закрыто.");
            break;
        }

        // Зажатая клавиша — шаги с частотой серверного тика.
        int dx = 0, dy = 0;
        if (Held(GlfwKey.W) || Held(GlfwKey.Up)) dy = -1;
        else if (Held(GlfwKey.S) || Held(GlfwKey.Down)) dy = 1;
        else if (Held(GlfwKey.A) || Held(GlfwKey.Left)) dx = -1;
        else if (Held(GlfwKey.D) || Held(GlfwKey.Right)) dx = 1;

        try
        {
            long now = Environment.TickCount64;
            if ((dx != 0 || dy != 0) && now - lastMoveSentMs >= Consts.TickMs - 5)
            {
                await MessageFraming.SendAsync(
                    stream, MessageId.InputCommand, new InputCommand(dx, dy));
                lastMoveSentMs = now;
            }

            if (wantInteract)
            {
                await MessageFraming.SendAsync(
                    stream, MessageId.InteractCommand, new InteractCommand());
                wantInteract = false;
            }
        }
        catch
        {
            latest.Closed = true; // сокет умер — выйдем на следующей итерации
        }

        // Применяем шлюзы, изменённые в поле зрения (сервер их прислал).
        while (doorUpdates.TryDequeue(out DoorState? door))
            station.SetDoor(door.Z, door.X, door.Y, door.Open);

        if (zoomDelta != 0 && gpu is not null)
        {
            gpu.TileSize += zoomDelta;
            zoomDelta = 0;
        }

        // Vulkan рисует каждый кадр (камера плывёт плавно между тиками);
        // консоль перерисовывается только на новом тике — иначе мерцает.
        TickState? state = latest.Get();
        if (gpu is not null)
            gpu.Render(state, station);
        else if (state is not null && state.Tick != lastRenderedTick)
        {
            consoleRenderer!.Draw(state, station, ack.PlayerId);
            lastRenderedTick = state.Tick;
        }

        Thread.Sleep(16); // ~60 Гц опроса ввода; серверные тики идут с частотой 10 Гц

        // Локальная проверка зажатой клавиши (объявлена ниже по коду — это допустимо).
        bool Held(GlfwKey key) => window.GetKey(key) == GlfwKeyAction.Press;
    }

    // Рендерер уничтожается ДО окна: Vulkan-поверхность не должна пережить GLFW-окно.
    gpu?.Dispose();
}
finally
{
    Glfw.Terminate();
}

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

/// <summary>Включение ANSI-escape-последовательностей в консоли Windows.</summary>
internal static class WinAnsi
{
    [DllImport("kernel32.dll")]
    private static extern nint GetStdHandle(int handle);

    [DllImport("kernel32.dll")]
    private static extern bool GetConsoleMode(nint handle, out uint mode);

    [DllImport("kernel32.dll")]
    private static extern bool SetConsoleMode(nint handle, uint mode);

    public static void Enable()
    {
        const int stdOutputHandle = -11;
        const uint enableVirtualTerminalProcessing = 0x0004;
        nint handle = GetStdHandle(stdOutputHandle);
        if (GetConsoleMode(handle, out uint mode))
            SetConsoleMode(handle, mode | enableVirtualTerminalProcessing);
    }
}
