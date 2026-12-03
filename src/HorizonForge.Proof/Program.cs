using System.Diagnostics;
using System.Text;
using Brutal;
using Brutal.GlfwApi;
using Brutal.JoltApi;
using Brutal.Numerics;
using HorizonForge.Proof.Render;

namespace HorizonForge.Proof;

/// <summary>
/// Spatial Proof (Этап 1 ROADMAP, GDD §19): одиночный greybox-прототип — магнтное
/// перемещение по полу, стенам и нижней стороне потолка, вид от третьего лица,
/// прыжок, гравитация и режим невесомости.
///
/// Управление (клавиши переназначаются в меню, по умолчанию): WASD — движение
/// (относительно камеры), Space — прыжок, M — ботинки, G — мировая гравитация,
/// H — режим показа потолка (Fade/Hide/Opaque), R — рестарт, Q/E — поворот камеры,
/// колесо — зум, ПКМ + движение мыши — орбита камеры (наклон и поворот),
/// Tab — меню настроек управления (биндинги, чувствительность мыши, инверсия Y;
/// настройки сохраняются в JSON рядом с исполняемым файлом).
/// --autopilot — воспроизводимый тестовый сценарий вместо ручного ввода.
/// </summary>
public static class Program
{
    private const double SimStep = 1.0 / 60.0;

    public static int Main(string[] args)
    {
        var autopilotMode = args.Contains("--autopilot");

        // Библиотечное состояние Jolt, как в DemoJolt: аллокатор, фабрика, типы.
        Jolt.RegisterDefaultAllocator();
        Factory.Instance = Factory.Create();
        Jolt.RegisterTypes();
        try
        {
            if (!Glfw.Init())
            {
                var errorCode = Glfw.GetError(out var errorMessage);
                throw new InvalidOperationException($"Не удалось инициализировать GLFW: {errorCode}, {errorMessage}");
            }
            try
            {
                return Run(autopilotMode);
            }
            finally
            {
                Glfw.Terminate();
            }
        }
        finally
        {
            Jolt.UnregisterTypes();
            Factory.DestroyInstance();
        }
    }

    private static int Run(bool autopilotMode)
    {
        // Настройки управления: JSON рядом с исполняемым файлом; при отсутствии
        // или повреждении — умолчания (приложение продолжает работать).
        var settingsPath = Path.Combine(AppContext.BaseDirectory, "control-settings.json");
        var (settings, settingsError) = ControlSettings.Load(settingsPath);
        if (settingsError is not null)
            Console.Error.WriteLine($"[settings] {settingsError}");

        Glfw.WindowHint(GlfwWindowHint.ClientApi, Glfw.Constants.GLFW_NO_API);
        Glfw.WindowHint(GlfwWindowHint.Resizable, Glfw.Constants.GLFW_TRUE);
        using var window = Glfw.CreateWindow(
            new GlfwWindow.CreateInfo { Title = "HorizonForge — Spatial Proof", Size = new int2(1280, 800) });

        var input = new InputState();
        var menu = new SettingsMenu();
        var camera = new CameraRig();
        var mouse = new MouseState();

        window.OnKey += (handle, key, _, action, _) =>
        {
            // Меню открыто: все клавиши уходят в меню (симуляция на паузе).
            if (menu.IsOpen)
            {
                var (close, save) = menu.HandleKey(key, action, settings);
                if (!close)
                    return;
                if (save)
                {
                    var saveError = settings.Save(settingsPath);
                    Console.WriteLine(
                        saveError is null
                            ? $"[settings] сохранено: {settingsPath}"
                            : $"[settings] {saveError}");
                }
                else
                {
                    Console.WriteLine("[settings] выход без сохранения");
                }
                menu.Close();
                return;
            }

            if (key == GlfwKey.Escape && action == GlfwKeyAction.Press)
            {
                handle.ShouldClose = true;
                return;
            }

            // Открытие меню — только Press, без авто-повтора.
            if (key == settings[GameAction.SettingsMenu])
            {
                if (action == GlfwKeyAction.Press)
                    menu.Open(settings);
                return;
            }

            // Игровые действия по биндингам: прыжок — с авто-повтором (прижал —
            // прыгает при каждом приземлении), дискретные переключатели — только Press.
            if (key == settings[GameAction.Jump]
                && action is (GlfwKeyAction.Press or GlfwKeyAction.Repeat))
            {
                input.JumpPressed = true;
                return;
            }
            if (action != GlfwKeyAction.Press)
                return;
            if (key == settings[GameAction.ToggleBoots])
                input.ToggleBoots = true;
            else if (key == settings[GameAction.ToggleGravity])
                input.ToggleGravity = true;
            else if (key == settings[GameAction.CycleOcclusion])
                input.CycleOcclusion = true;
            else if (key == settings[GameAction.Restart])
                input.Restart = true;
        };
        window.OnScroll += (_, offset) => input.Scroll += (float)offset.Y;

        // Орбита камеры мышью: удержание ПКМ + движение (наклон и поворот).
        window.OnMouseButton += (_, button, action, _) =>
        {
            if (button != GlfwMouseButton.Right)
                return;
            if (action == GlfwButtonAction.Press)
                mouse.RightHeld = true;
            else if (action == GlfwButtonAction.Release)
                mouse.RightHeld = false;
        };
        window.OnCursorPos += (_, position) =>
        {
            var dx = (float)(position.X - mouse.LastX);
            var dy = (float)(position.Y - mouse.LastY);
            mouse.LastX = position.X;
            mouse.LastY = position.Y;
            if (mouse.RightHeld && !menu.IsOpen)
                camera.AddMouseDelta(dx, dy, settings.MouseSensitivity, settings.InvertMouseY);
        };

        using var scene = new ProofScene();
        var motor = new CharacterMotor(scene, new float3(0, 1.0f, 2.0f));
        var view = new SceneView();
        using var renderer = new VulkanRenderer3D(window, view, camera);
        var autopilot = autopilotMode ? new Autopilot(motor, scene, 30.0) : null;

        var clock = Stopwatch.StartNew();
        double last = 0;
        double accumulator = 0;
        double titleClock = 0;
        var titleBuilder = new StringBuilder();
        var exitCode = 0;

        while (!window.ShouldClose && autopilot?.Finished != true)
        {
            double now = clock.Elapsed.TotalSeconds;
            var frameDt = Math.Clamp(now - last, 0.0005, 0.1);
            last = now;

            if (menu.IsOpen)
            {
                // Пауза: симуляции нет; накопленный ввод не должен выстрелить после меню.
                _ = input.ConsumeScroll();
            }
            else
            {
                accumulator = Math.Min(accumulator + frameDt, 0.25);

                while (accumulator >= SimStep)
                {
                    var step = (float)SimStep;

                    var commands = autopilot is not null
                        ? default(MoveCommands)
                        : new MoveCommands(BuildMoveInput(window, camera, settings), input.ConsumeJump());
                    var toggleGravity = false;
                    if (autopilot is not null)
                    {
                        var (autoCommands, autoToggleGravity) = autopilot.Tick(step);
                        commands = autoCommands;
                        toggleGravity = autoToggleGravity;
                    }
                    else if (input.ConsumeGravityToggle())
                    {
                        toggleGravity = true;
                    }

                    if (toggleGravity)
                        scene.SetGravity(!scene.GravityOn);
                    if (autopilot is null && input.ConsumeBootsToggle())
                        motor.ToggleBoots();
                    if (autopilot is null && input.ConsumeOcclusion())
                        camera.CycleOcclusion();

                    motor.Step(step, commands);
                    scene.Step(step);

                    accumulator -= SimStep;
                }

                if (autopilot is null && input.ConsumeRestart())
                {
                    motor.Dispose();
                    motor = new CharacterMotor(scene, new float3(0, 1.0f, 2.0f));
                }

                var rotateLeft = window.GetKey(settings[GameAction.CameraLeft]) == GlfwKeyAction.Press;
                var rotateRight = window.GetKey(settings[GameAction.CameraRight]) == GlfwKeyAction.Press;
                camera.Update((float)frameDt, motor.Position, motor.CameraUp, rotateLeft, rotateRight, scene);
                if (autopilot is null)
                    camera.Zoom(input.ConsumeScroll());
                else
                    _ = input.ConsumeScroll();
            }

            view.Build(scene, motor, camera);
            renderer.Render();

            if (now - titleClock > 0.25)
            {
                titleClock = now;
                var up = motor.Up;
                var position = motor.Position;
                titleBuilder.Clear();
                titleBuilder.Append("Spatial Proof | ");
                titleBuilder.Append($"up=({up.X:F1},{up.Y:F1},{up.Z:F1})");
                titleBuilder.Append($" | {motor.Surface}");
                titleBuilder.Append($" | ботинки {(motor.BootsOn ? "вкл" : "выкл")}");
                titleBuilder.Append($" | гравитация {(scene.GravityOn ? "вкл" : "0-G")}");
                titleBuilder.Append($" | потолок: {camera.Occlusion}");
                titleBuilder.Append($" | pos=({position.X:F1},{position.Y:F1},{position.Z:F1})");
                if (menu.IsOpen)
                    titleBuilder.Append(" | НАСТРОЙКИ (пауза)");
                window.Title = titleBuilder.ToString();
            }
        }

        if (autopilot is not null)
        {
            Console.WriteLine(autopilot.Journal);
            Console.WriteLine(
                autopilot.Failures.Count == 0
                    ? $"АВТОПИЛОТ: {autopilot.Failures.Count} провалов — СЦЕНАРИЙ ПРОЙДЕН"
                    : $"АВТОПИЛОТ: {autopilot.Failures.Count} провалов — СЦЕНАРИЙ ПРОВАЛЕН"
            );
            exitCode = autopilot.Failures.Count == 0 ? 0 : 1;
        }

        motor.Dispose();
        return exitCode;
    }

    /// <summary>Мировое направление движения от WASD относительно камеры (клавиши — из настроек).</summary>
    private static float3 BuildMoveInput(GlfwWindow window, CameraRig camera, ControlSettings settings)
    {
        var forward = 0f;
        var right = 0f;
        if (window.GetKey(settings[GameAction.MoveForward]) == GlfwKeyAction.Press)
            forward += 1f;
        if (window.GetKey(settings[GameAction.MoveBack]) == GlfwKeyAction.Press)
            forward -= 1f;
        if (window.GetKey(settings[GameAction.MoveRight]) == GlfwKeyAction.Press)
            right += 1f;
        if (window.GetKey(settings[GameAction.MoveLeft]) == GlfwKeyAction.Press)
            right -= 1f;
        if (forward == 0 && right == 0)
            return new float3(0, 0, 0);
        var move = camera.MoveForward * forward + camera.MoveRight * right;
        return move.Length() < 0.01f ? new float3(0, 0, 0) : Math3.Norm(move);
    }

    /// <summary>Состояние мыши: удержание ПКМ (орбита камеры) и последняя позиция курсора.</summary>
    private sealed class MouseState
    {
        public bool RightHeld;
        public double LastX;
        public double LastY;
    }

    /// <summary>Одноразовые команды ввода между тиками симуляции.</summary>
    private sealed class InputState
    {
        private bool _jump;
        private bool _toggleBoots;
        private bool _toggleGravity;
        private bool _cycleOcclusion;
        private bool _restart;
        private float _scroll;

        public bool JumpPressed { get => _jump; set => _jump |= value; }
        public bool ToggleBoots { get => _toggleBoots; set => _toggleBoots |= value; }
        public bool ToggleGravity { get => _toggleGravity; set => _toggleGravity |= value; }
        public bool CycleOcclusion { get => _cycleOcclusion; set => _cycleOcclusion |= value; }
        public bool Restart { get => _restart; set => _restart |= value; }

        public float Scroll { get => _scroll; set => _scroll += value; }

        public bool ConsumeJump() => Consume(ref _jump);
        public bool ConsumeBootsToggle() => Consume(ref _toggleBoots);
        public bool ConsumeGravityToggle() => Consume(ref _toggleGravity);
        public bool ConsumeOcclusion() => Consume(ref _cycleOcclusion);
        public bool ConsumeRestart() => Consume(ref _restart);

        public float ConsumeScroll()
        {
            var value = _scroll;
            _scroll = 0;
            return value;
        }

        private static bool Consume(ref bool flag)
        {
            if (!flag)
                return false;
            flag = false;
            return true;
        }
    }
}
