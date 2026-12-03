using Brutal.Numerics;
using Xunit;
using HorizonForge.Proof;

namespace HorizonForge.Tests.Bots;

/// <summary>
/// Бот «Jumper»: прыжок снимает сцепление и даёт импульс по нормали поверхности (B-06);
/// после отрыва в гравитации персонаж падает по полю и повторно сцепляется при
/// посадке на магнитную поверхность (B-07) — с пола и с потолка.
/// </summary>
public sealed class JumpFallBot
{
    [Fact(DisplayName = "бот: прыжки — отрыв, импульс, посадка, с пола и с потолка")]
    public void JumpsFromFloorAndCeiling()
    {
        using var bot = new BotRun("Jumper");
        bot.Run(0.8f, new float3(0, 0, 0));

        // Прыжок с пола: сцепление снято, импульс ~4.6 м/с вверх.
        bot.Jump();
        var velocity = bot.Motor.Velocity;
        bot.Check(
            "прыжок снимает сцепление (B-06)",
            !bot.Motor.Attached,
            $"attached={bot.Motor.Attached}");
        bot.Check(
            "импульс прыжка по нормали пола",
            velocity.Y > 4.0f,
            $"vel.y={velocity.Y:F2}");

        // Полёт и посадка: падает по полю, приземляется, ботинки сцепляют снова.
        bot.Run(1.3f, new float3(0, 0, 0));
        var p = bot.Motor.Position;
        bot.Check(
            "посадка и повторное сцепление (B-07)",
            bot.Motor.Attached && bot.Motor.Up.Y > 0.9f && p.Y is > 0.6f and < 1.0f,
            $"{bot.Up()} {bot.Pos()}");

        // Второй прыжок подряд: то же поведение (нет потери контакта/залипания).
        bot.Jump();
        bot.Run(1.3f, new float3(0, 0, 0));
        p = bot.Motor.Position;
        bot.Check(
            "повторный прыжок: снова на полу",
            bot.Motor.Attached && p.Y is > 0.6f and < 1.0f,
            bot.Pos());

        // Подъём на потолок A и прыжок оттуда: падение по полю до пола.
        bot.Run(2.7f, t => bot.Toward(6.0f, 2.0f));
        bot.Run(3.5f, new float3(0, 1, 0));
        bot.Check("на потолке перед прыжком", bot.Motor.Up.Y < -0.9f, bot.Up());

        bot.Jump();
        bot.Check("прыжок с потолка снимает сцепление", !bot.Motor.Attached, $"attached={bot.Motor.Attached}");
        bot.Run(1.5f, new float3(0, 0, 0));
        var up = bot.Motor.Up;
        p = bot.Motor.Position;
        bot.Check(
            "падение с потолка на пол по полю (B-07)",
            up.Y > 0.9f && p.Y is > 0.6f and < 1.0f,
            $"{bot.Up()} {bot.Pos()}");
        bot.Check("после падения сцепление восстановлено", bot.Motor.Attached, $"attached={bot.Motor.Attached}");

        bot.AssertAll();
    }
}
