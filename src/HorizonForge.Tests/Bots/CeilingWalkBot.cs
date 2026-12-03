using Brutal.Numerics;
using Xunit;
using HorizonForge.Proof;

namespace HorizonForge.Tests.Bots;

/// <summary>
/// Бот «CeilingWalker»: ходьба по потолку помещения A туда-обратно и падение при
/// выключении ботинок — ботинки удерживают персонажа только пока включены (B-01, B-08).
/// </summary>
public sealed class CeilingWalkBot
{
    [Fact(DisplayName = "бот: потолок — ходьба в обе стороны и падение без ботинок")]
    public void WalksOnCeilingAndFallsWithoutBoots()
    {
        using var bot = new BotRun("CeilingWalker");
        bot.Run(0.8f, new float3(0, 0, 0));

        // Подъём: вжаться в восточную стену и подняться до потолка.
        bot.Run(2.7f, t => bot.Toward(6.0f, 2.0f));
        bot.Run(3.5f, new float3(0, 1, 0));
        var up = bot.Motor.Up;
        bot.Check("на потолке перед ходьбой", Math3.Dot(up, new float3(0, -1, 0)) > 0.85f, bot.Up());

        // Ходьба по потолку на запад и обратно: сцепление держит, высота не меняется.
        var west = bot.Motor.Position;
        bot.Run(1.2f, new float3(-1, 0, 0));
        var mid = bot.Motor.Position;
        bot.Check("потолок: шаг на запад", mid.X < west.X - 0.8f, bot.Pos());
        bot.Check("потолок: верх остаётся инвертированным", bot.Motor.Up.Y < -0.9f, bot.Up());

        bot.Run(1.2f, new float3(1, 0, 0));
        var east = bot.Motor.Position;
        bot.Check("потолок: шаг обратно на восток", east.X > mid.X + 0.8f, bot.Pos());
        bot.Check("потолок: высота не уехала", east.Y is > 2.05f and < 2.35f, bot.Pos());

        // Выключить ботинки на потолке — персонаж падает на пол (B-08: держит только ботинки).
        bot.Motor.ToggleBoots();
        bot.Check("ботинки выключены", !bot.Motor.BootsOn, $"boots={bot.Motor.BootsOn}");
        bot.Run(2.0f, new float3(0, 0, 0));
        var p = bot.Motor.Position;
        up = bot.Motor.Up;
        bot.Check(
            "падение с потолка после выключения ботинок",
            p.Y < 1.5f && up.Y > 0.9f,
            $"{bot.Up()} {bot.Pos()}");
        bot.Check("приземление на пол по мировому полю", p.Y is > 0.6f and < 1.0f, bot.Pos());

        bot.AssertAll();
    }
}
