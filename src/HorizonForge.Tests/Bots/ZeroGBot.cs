using Brutal.Numerics;
using Xunit;
using HorizonForge.Proof;

namespace HorizonForge.Tests.Bots;

/// <summary>
/// Бот «ZeroGDrifter»: в невесомости импульс сохраняется (B-07), оттолкнувшись —
/// прилепляешься к потолку ботинками; по потолку и далее по стене можно ходить
/// без гравитации (B-05, B-07), спуск по стене до пола тоже работает без поля.
/// </summary>
public sealed class ZeroGBot
{
    [Fact(DisplayName = "бот: невесомость — импульс, прилипание, потолок и стена без поля")]
    public void DriftsAndSticksInZeroG()
    {
        using var bot = new BotRun("ZeroGDrifter");
        bot.Run(0.8f, new float3(0, 0, 0));
        bot.Scene.SetGravity(false);

        // Оттолкнуться от пола: импульс прыжка сохраняется — поле не тормозит.
        bot.Jump();
        bot.Run(0.15f, new float3(0, 0, 0));
        var velocity = bot.Motor.Velocity;
        bot.Check(
            "в невесомости импульс сохраняется (B-07)",
            velocity.Y > 4.0f,
            $"vel.y={velocity.Y:F2}");

        // Долететь до потолка A и прилепиться ботинками.
        bot.Run(1.0f, new float3(0, 0, 0));
        var up = bot.Motor.Up;
        bot.Check(
            "прилип к потолку в невесомости",
            bot.Motor.Attached && Math3.Dot(up, new float3(0, -1, 0)) > 0.85f,
            $"{bot.Up()} attached={bot.Motor.Attached}");

        // Ходьба по потолку без поля.
        var startWalk = bot.Motor.Position;
        bot.Run(0.8f, new float3(-1, 0, 0));
        var p = bot.Motor.Position;
        bot.Check(
            "ходьба по потолку в невесомости",
            p.X < startWalk.X - 0.5f && bot.Motor.Up.Y < -0.9f,
            $"{bot.Pos()} {bot.Up()}");

        // Дойти до западной стены — автоматический переход потолок → стена (B-05).
        bot.Run(2.2f, new float3(-1, 0, 0));
        up = bot.Motor.Up;
        bot.Check(
            "переход потолок → стена в невесомости (B-05)",
            bot.Motor.Attached && Math3.Dot(up, new float3(1, 0, 0)) > 0.85f,
            $"{bot.Up()} attached={bot.Motor.Attached}");

        // Спуск по стене до пола — ботинки держат и без поля.
        bot.Run(3.5f, new float3(0, -1, 0));
        up = bot.Motor.Up;
        p = bot.Motor.Position;
        bot.Check(
            "спуск по стене на пол в невесомости",
            bot.Motor.Attached && Math3.Dot(up, new float3(0, 1, 0)) > 0.85f && p.Y < 1.0f,
            $"{bot.Up()} {bot.Pos()}");

        bot.Scene.SetGravity(true);
        bot.AssertAll();
    }
}
