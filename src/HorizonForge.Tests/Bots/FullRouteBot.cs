using Brutal.Numerics;
using Xunit;
using HorizonForge.Proof;

namespace HorizonForge.Tests.Bots;

/// <summary>
/// Бот «FullRoute»: головлес-реплей полного 30-секундного сценария автопилота
/// (тот же Autopilot, что гоняется в окне через --autopilot) как юнит-тест.
/// Это интеграционная проверка всего маршрута: пол → стена → потолок → прыжок →
/// стекло → дверь → помещение B → невесомость → потолок B → стена → пол.
/// </summary>
public sealed class FullRouteBot
{
    [Fact(DisplayName = "бот: полный маршрут автопилота — 13 контрольных точек")]
    public void ReplaysFullAutopilotRoute()
    {
        JoltEnv.EnsureRegistered();
        using var scene = new ProofScene();
        var motor = new CharacterMotor(scene, new float3(0, 1.0f, 2.0f));
        var autopilot = new Autopilot(motor, scene, 30.0);

        // Тот же цикл, что в Program.cs для --autopilot: 60 Гц, фиксированный шаг.
        const float dt = 1.0f / 60.0f;
        while (!autopilot.Finished)
        {
            var (commands, toggleGravity) = autopilot.Tick(dt);
            if (toggleGravity)
                scene.SetGravity(!scene.GravityOn);
            motor.Step(dt, commands);
            scene.Step(dt);
        }
        motor.Dispose();

        Assert.True(
            autopilot.Failures.Count == 0,
            $"Автопилот провалил проверок: {autopilot.Failures.Count}\n" +
            string.Join('\n', autopilot.Failures) + "\n— журнал —\n" + autopilot.Journal
        );
    }
}
