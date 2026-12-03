using System.Text;
using Brutal.Numerics;

namespace HorizonForge.Proof;

/// <summary>
/// Воспроизводимый тестовый сценарий Spatial Proof (DoD из AGENT_RULES §10 и GDD §19).
/// Работает вместо клавиатуры: --autopilot. Ведёт персонажа по контрольным точкам,
/// в фиксированные моменты проверяет состояние и пишет в stdout журнал + PASS/FAIL.
/// Выходной код 0 — все проверки пройдены, 1 — есть провалы.
/// </summary>
public sealed class Autopilot
{
    private readonly CharacterMotor _motor;
    private readonly ProofScene _scene;
    private readonly double _duration;
    private readonly StringBuilder _journal = new();
    private readonly List<string> _failures = [];
    private double _t;
    private double _lastLog;

    public Autopilot(CharacterMotor motor, ProofScene scene, double duration)
    {
        _motor = motor;
        _scene = scene;
        _duration = duration;
    }

    public bool Finished => _t >= _duration;

    public IReadOnlyList<string> Failures => _failures;

    /// <summary>Один шаг сценария: возвращает команды и флаги переключений на этот тик.</summary>
    public (MoveCommands Commands, bool ToggleGravity) Tick(float dt)
    {
        var tStart = _t;
        _t += dt;

        // Моментные события: прыжок на 9.5 с и 21.5 с; окно невесомости — 21.5…26.0 с.
        var jump = Math.Abs(_t - 9.5) < dt * 0.5 || Math.Abs(_t - 21.5) < dt * 0.5;
        var toggleGravity = Crossed(tStart, _t, 21.5) || Crossed(tStart, _t, 26.0);
        if (jump)
            Console.Error.WriteLine($"[autopilot] прыжок на t={_t:F3}");
        if (toggleGravity)
            Console.Error.WriteLine($"[autopilot] переключение гравитации на t={_t:F3}");

        var move = SegmentMove(tStart);

        // Журнал: строка каждые 0.25 с симуляции.
        if (_t - _lastLog >= 0.25)
        {
            _lastLog = _t;
            var p = _motor.Position;
            var u = _motor.Up;
            var v = _motor.Velocity;
            _journal.AppendLine(
                $"t={_t,5:F2}  pos=({p.X:F2}, {p.Y:F2}, {p.Z:F2})  up=({u.X:F2}, {u.Y:F2}, {u.Z:F2})  " +
                $"vel=({v.X:F1}, {v.Y:F1}, {v.Z:F1})  ground={_motor.GroundState}  " +
                $"attached={_motor.Attached}  surface={_motor.Surface}  gravity={(_scene.GravityOn ? "on" : "off")}"
            );
        }

        RunChecks(tStart, _t);

        return (new MoveCommands(move, jump), toggleGravity);
    }

    /// <summary>Движение сегмента сценария по времени.</summary>
    private float3 SegmentMove(double t)
    {
        // Возвращение к нулевому вектору — «стоять».
        float3 Move(float x, float y, float z) => new(x, y, z);

        if (t < 0.8)
            return Move(0, 0, 0); // успокоиться на полу
        if (t < 3.5)
            return Goto(6.0f, 2.0f); // вжиматься в восточную стену (севернее двери)
        if (t < 7.0)
            return Move(0, 1, 0); // подняться по стене до потолка A
        if (t < 8.8)
            return Move(-1, 0, 0); // идти по потолку на запад (не до стены!)
        if (t < 9.5)
            return Move(0, 0, 0); // постоять на потолке перед прыжком
        if (t < 12.0)
            return Move(0, 0, 0); // прыжок на 9.5 — падение на пол
        if (t < 15.0)
            return Goto(1.5f, -5.0f); // вжиматься в стекло (немагнитное)
        if (t < 18.5)
            return Goto(1.5f, 0.2f); // вернуться к линии двери
        if (t < 20.5)
            return Goto(9.5f, 0.2f); // пройти дверь в помещение B
        if (t < 21.5)
            return Move(0, 0, 0); // постоять под высоким потолком B
        if (t < 22.2)
            return Move(-1, 0, 0); // невесомость: прыжок на 21.5 вверх + дрейф на запад
        if (t < 23.0)
            return Move(0, 0, 0); // прилипнуть к потолку B (сцепление в невесомости)
        if (t < 24.0)
            return Move(-1, 0, 0); // по потолку на запад до разделителя, переход на стену
        if (t < 26.0)
            return Move(0, -1, 0); // по разделителю вниз (ботинки держат и в невесомости)
        if (t < 30.0)
            return Goto(7.0f, -2.0f); // походить по помещению B
        return Move(0, 0, 0);
    }

    /// <summary>Направление к путевой точке в плоскости XZ (для ходьбы по полу).</summary>
    private float3 Goto(float x, float z)
    {
        var position = _motor.Position;
        var delta = new float3(x - position.X, 0, z - position.Z);
        return delta.Length() < 0.25f ? new float3(0, 0, 0) : Math3.Norm(delta);
    }

    /// <summary>Контрольные проверки сценария: PASS/FAIL в журнал.</summary>
    private void RunChecks(double from, double to)
    {
        void Check(string name, bool passed, string details)
        {
            var line = $"[{(passed ? "PASS" : "FAIL")}] t={to:F2} {name}: {details}";
            _journal.AppendLine(line);
            if (!passed)
                _failures.Add(line);
        }

        if (Crossed(from, to, 0.8))
        {
            var up = _motor.Up;
            Check("старт на полу", Math3.Dot(up, new float3(0, 1, 0)) > 0.9f, $"up=({up.X:F2},{up.Y:F2},{up.Z:F2})");
        }
        if (Crossed(from, to, 3.5))
        {
            var up = _motor.Up;
            Check(
                "сцепление с стеной при вжимании (B-04/B-05)",
                Math3.Dot(up, new float3(-1, 0, 0)) > 0.85f,
                $"up=({up.X:F2},{up.Y:F2},{up.Z:F2})"
            );
        }
        if (Crossed(from, to, 7.0))
        {
            var up = _motor.Up;
            Check(
                "подъём по стене на потолок",
                Math3.Dot(up, new float3(0, -1, 0)) > 0.85f,
                $"up=({up.X:F2},{up.Y:F2},{up.Z:F2})"
            );
        }
        if (Crossed(from, to, 9.5))
        {
            var up = _motor.Up;
            var p = _motor.Position;
            Check(
                "ходьба по потолку",
                Math3.Dot(up, new float3(0, -1, 0)) > 0.85f && p.X < 3.5f,
                $"up=({up.X:F2},{up.Y:F2},{up.Z:F2}) pos.x={p.X:F2}"
            );
        }
        if (Crossed(from, to, 12.0))
        {
            var up = _motor.Up;
            var p = _motor.Position;
            Check(
                "падение с потолка после прыжка (B-06/B-07)",
                Math3.Dot(up, new float3(0, 1, 0)) > 0.9f && p.Y < 1.5f,
                $"up=({up.X:F2},{up.Y:F2},{up.Z:F2}) pos.y={p.Y:F2}"
            );
        }
        if (Crossed(from, to, 15.0))
        {
            var up = _motor.Up;
            var p = _motor.Position;
            Check(
                "немагнитное стекло не даёт сцепления (B-04)",
                Math3.Dot(up, new float3(0, 1, 0)) > 0.9f && p.Z > -3.95f,
                $"up=({up.X:F2},{up.Y:F2},{up.Z:F2}) pos.z={p.Z:F2}"
            );
        }
        if (Crossed(from, to, 18.5))
        {
            var p = _motor.Position;
            Check("выход на линию двери", MathF.Abs(p.Z) < 0.7f && p.Y < 1.5f, $"pos=({p.X:F2},{p.Y:F2},{p.Z:F2})");
        }
        if (Crossed(from, to, 20.5))
        {
            var p = _motor.Position;
            Check("проход в помещение B через дверь", p.X > 6.3f, $"pos.x={p.X:F2}");
        }
        if (Crossed(from, to, 21.5))
        {
            var p = _motor.Position;
            Check("пол помещения B под потолком 5 м", p.X > 6.0f && p.Y < 1.5f, $"pos=({p.X:F2},{p.Y:F2},{p.Z:F2})");
        }
        if (Crossed(from, to, 22.8))
        {
            var up = _motor.Up;
            Check(
                "сцепление в невесомости при контакте с потолком (B-07)",
                _motor.Attached && Math3.Dot(up, new float3(0, -1, 0)) > 0.85f,
                $"up=({up.X:F2},{up.Y:F2},{up.Z:F2})"
            );
        }
        if (Crossed(from, to, 23.8))
        {
            var up = _motor.Up;
            Check(
                "переход потолок→стена в невесомости (B-05)",
                _motor.Attached && Math3.Dot(up, new float3(1, 0, 0)) > 0.85f,
                $"up=({up.X:F2},{up.Y:F2},{up.Z:F2})"
            );
        }
        if (Crossed(from, to, 26.0))
        {
            var up = _motor.Up;
            var p = _motor.Position;
            Check(
                "спуск по стене на пол в невесомости",
                Math3.Dot(up, new float3(0, 1, 0)) > 0.85f && p.Y < 1.0f,
                $"up=({up.X:F2},{up.Y:F2},{up.Z:F2}) pos.y={p.Y:F2}"
            );
        }
        if (Crossed(from, to, 30.0))
        {
            var p = _motor.Position;
            Check(
                "ходьба по помещению B после возврата гравитации",
                p.X is > 5.5f and < 13.0f && p.Z is > -4.0f and < 4.0f && p.Y < 1.6f,
                $"pos=({p.X:F2},{p.Y:F2},{p.Z:F2})"
            );
        }
    }

    private static bool Crossed(double from, double to, double moment) => from < moment && to >= moment;

    public string Journal => _journal.ToString();
}
