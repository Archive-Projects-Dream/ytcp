using Brutal.Numerics;
using Xunit;
using HorizonForge.Proof;

namespace HorizonForge.Tests.Bots;

/// <summary>
/// Бот «CrateKeeper»: физические ящики живут по мировому полю — падают и
/// успокаиваются на полу (B-09), и магнитные ботинки их не удерживают: когда
/// персонаж улетает на потолок, ящики остаются на месте (B-08).
/// </summary>
public sealed class CratesBot
{
    [Fact(DisplayName = "бот: ящики — падают по полю, ботинками не держатся")]
    public void CratesFallAndAreNotMagnetic()
    {
        using var bot = new BotRun("CrateKeeper");
        bot.Run(3.0f, new float3(0, 0, 0)); // дать ящикам упасть и успокоиться

        // Ящики упали на пол и лежат: центр боксa = полуось по Y, скорость ~0 (B-09).
        foreach (var item in bot.Scene.Items)
        {
            bot.Scene.GetItemPose(item, out var position, out _);
            var velocity = bot.Scene.Bodies.GetLinearVelocity(item.Body);
            bot.Check(
                "ящик лежит на полу (B-09)",
                MathF.Abs(position.Y - item.Half.Y) < 0.08f,
                $"y={position.Y:F3} при полуоси {item.Half.Y:F2}");
            bot.Check(
                "ящик успокоился",
                velocity.Length() < 0.1f,
                $"|v|={velocity.Length():F3}");
        }

        // Невесомость + прыжок: персонаж улетает на потолок, ящики остаются —
        // ботинки удерживают только персонажа (B-08).
        var before = bot.Scene.Items.Select(i => RestPose(bot, i)).ToList();
        bot.Scene.SetGravity(false);
        bot.Jump();
        bot.Run(1.5f, new float3(0, 0, 0));

        var up = bot.Motor.Up;
        bot.Check(
            "персонаж прилепился к потолку",
            bot.Motor.Attached && up.Y < -0.9f,
            $"{bot.Up()} attached={bot.Motor.Attached}");

        for (var i = 0; i < bot.Scene.Items.Count; i++)
        {
            var now = RestPose(bot, bot.Scene.Items[i]);
            var moved = (now - before[i]).Length();
            bot.Check(
                $"ящик #{i} не потянулся за персонажем (B-08)",
                moved < 0.03f,
                $"сдвиг {moved:F3} м");
        }

        bot.Scene.SetGravity(true);
        bot.AssertAll();
    }

    private static Brutal.Numerics.float3 RestPose(BotRun bot, ProofScene.Item item)
    {
        bot.Scene.GetItemPose(item, out var position, out _);
        return position;
    }
}
