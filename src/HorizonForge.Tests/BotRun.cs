using Brutal.Numerics;
using HorizonForge.Proof;
using Xunit;

namespace HorizonForge.Tests;

/// <summary>
/// Головлес-прогон бота: своя ProofScene + CharacterMotor, шаги 60 Гц без окна и
/// Vulkan. Бот ведёт персонажа фазами (Run/Toward/Jump), между фазами снимает
/// контрольные проверки (Check). AssertAll в конце теста вываливает журнал с
/// провалами разом — так проще читать, чем обрыв на первом Assert.
/// </summary>
public sealed class BotRun : IDisposable
{
    public const float Dt = 1.0f / 60.0f;

    private readonly string _name;
    private readonly List<string> _journal = [];
    private readonly List<string> _failures = [];

    public BotRun(string name, float3? spawn = null)
    {
        JoltEnv.EnsureRegistered();
        _name = name;
        Scene = new ProofScene();
        Motor = new CharacterMotor(Scene, spawn ?? new float3(0, 1.0f, 2.0f));
    }

    public ProofScene Scene { get; }

    public CharacterMotor Motor { get; }

    /// <summary>Время симуляции бота, с.</summary>
    public double T { get; private set; }

    /// <summary>Один шаг симуляции: направление движения в мире + прыжок.</summary>
    public void Step(float3 move, bool jump = false)
    {
        Motor.Step(Dt, new MoveCommands(move, jump));
        Scene.Step(Dt);
        T += Dt;
    }

    /// <summary>Прогнать фазу с постоянным направлением движения.</summary>
    public void Run(float duration, float3 move) => Run(duration, _ => move);

    /// <summary>Прогнать фазу; направление спрашивается каждый шаг (t — локальное время фазы).</summary>
    public void Run(float duration, Func<double, float3> move)
    {
        var start = T;
        var end = start + duration;
        while (T < end - Dt * 0.5)
            Step(move(T - start));
    }

    /// <summary>Прыжок: один шаг с командой прыжка.</summary>
    public void Jump() => Step(new float3(0, 0, 0), jump: true);

    /// <summary>Направление к путевой точке в плоскости XZ (0 — «на месте», если дошёл).</summary>
    public float3 Toward(float x, float z)
    {
        var p = Motor.Position;
        var delta = new float3(x - p.X, 0, z - p.Z);
        return delta.Length() < 0.25f ? new float3(0, 0, 0) : Math3.Norm(delta);
    }

    /// <summary>Контрольная проверка бота: PASS/FAIL строка в журнал.</summary>
    public void Check(string name, bool passed, string details)
    {
        var line = $"[{(passed ? "PASS" : "FAIL")}] t={T:F2} {name}: {details}";
        _journal.Add(line);
        if (!passed)
            _failures.Add(line);
    }

    /// <summary>Сводка позиции персонажа для строк проверок.</summary>
    public string Pos()
    {
        var p = Motor.Position;
        return $"pos=({p.X:F2}, {p.Y:F2}, {p.Z:F2})";
    }

    /// <summary>Сводка локального верха персонажа для строк проверок.</summary>
    public string Up()
    {
        var u = Motor.Up;
        return $"up=({u.X:F2}, {u.Y:F2}, {u.Z:F2})";
    }

    /// <summary>Провалить тест, если есть непрошедшие проверки: все провалы + хвост журнала.</summary>
    public void AssertAll()
    {
        if (_failures.Count == 0)
            return;
        var journalTail = _journal.Count > 40 ? _journal.TakeLast(40) : _journal;
        Assert.Fail(
            $"Бот «{_name}»: провалено проверок — {_failures.Count}.\n" +
            string.Join('\n', _failures) + "\n— журнал (хвост) —\n" + string.Join('\n', journalTail)
        );
    }

    public void Dispose()
    {
        Motor.Dispose();
        Scene.Dispose();
    }
}
