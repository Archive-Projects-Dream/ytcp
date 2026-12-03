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
/// перемещение по полу, стенам и нижней стороне потолка, наклонная камера, прыжок,
/// гравитация и режим невесомости.
///
/// Управление: WASD — движение (относительно камеры), Space — прыжок, M — ботинки,
/// G — мировая гравитация, H — режим показа потолка (Fade/Hide/Opaque),
/// Q/E — поворот камеры, колесо — зум, R — рестарт, Esc — выход.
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
        Glfw.WindowHint(GlfwWindowHint.ClientApi, Glfw.Constants.GLFW_NO_API);
        Glfw.WindowHint(GlfwWindowHint.Resizable, Glfw.Constants.GLFW_TRUE);
        using var window = Glfw.CreateWindow(
            new GlfwWindow.CreateInfo { Title = "HorizonForge — Spatial Proof", Size = new int2(1280, 800) });

        var input = new InputState();
        window.OnKey += (handle, key, _, action, _) =>
        {
            if (action is not (GlfwKeyAction.Press or GlfwKeyAction.Repeat))
                return;
            switch (key)
            {
                case GlfwKey.Escape:
                    handle.ShouldClose = true;
                    break;
                case GlfwKey.Space:
                    input.JumpPressed = true;
                    break;
                case GlfwKey.M:
                    input.ToggleBoots = true;
                    break;
                case GlfwKey.G:
                    input.ToggleGravity = true;
                    break;
                case GlfwKey.H:
                    input.CycleOcclusion = true;
                    break;
                case GlfwKey.R:
                    input.Restart = true;
                    break;
            }
        };
        window.OnScroll += (_, offset) => input.Scroll += (float)offset.Y;

        using var scene = new ProofScene();
        var motor = new CharacterMotor(scene, new float3(0, 1.0f, 2.0f));
        var camera = new CameraRig();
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
            accumulator = Math.Min(accumulator + frameDt, 0.25);

            while (accumulator >= SimStep)
            {
                var step = (float)SimStep;

                var commands = autopilot is not null
                    ? default(MoveCommands)
                    : new MoveCommands(BuildMoveInput(window, camera), input.ConsumeJump());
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

            var rotateLeft = window.GetKey(GlfwKey.Q) == GlfwKeyAction.Press;
            var rotateRight = window.GetKey(GlfwKey.E) == GlfwKeyAction.Press;
            camera.Update((float)frameDt, motor.Position, motor.CameraUp, rotateLeft, rotateRight);
            if (autopilot is null)
                camera.Zoom(input.ConsumeScroll());
            else
                _ = input.ConsumeScroll();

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

    /// <summary>Мировое направление движения от WASD относительно камеры.</summary>
    private static float3 BuildMoveInput(GlfwWindow window, CameraRig camera)
    {
        var forward = 0f;
        var right = 0f;
        if (window.GetKey(GlfwKey.W) == GlfwKeyAction.Press)
            forward += 1f;
        if (window.GetKey(GlfwKey.S) == GlfwKeyAction.Press)
            forward -= 1f;
        if (window.GetKey(GlfwKey.D) == GlfwKeyAction.Press)
            right += 1f;
        if (window.GetKey(GlfwKey.A) == GlfwKeyAction.Press)
            right -= 1f;
        if (forward == 0 && right == 0)
            return new float3(0, 0, 0);
        var move = camera.MoveForward * forward + camera.MoveRight * right;
        return move.Length() < 0.01f ? new float3(0, 0, 0) : Math3.Norm(move);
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
