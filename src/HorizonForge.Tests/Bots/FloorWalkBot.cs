using Brutal.Numerics;
using Xunit;
using HorizonForge.Proof;

namespace HorizonForge.Tests.Bots;

/// <summary>
/// Бот «FloorWalker»: ходьба по полу помещения A — базовое движение, скорость,
/// устойчивое сцепление и отсутствие дрожания/провалов (B-01, B-03, DoD §10).
/// </summary>
public sealed class FloorWalkBot
{
    [Fact(DisplayName = "бот: ходьба по полу — скорость, сцепление, точность waypoints")]
    public void WalksAcrossRoomAFloor()
    {
        using var bot = new BotRun("FloorWalker");
        bot.Run(0.8f, new float3(0, 0, 0)); // успокоиться и осесть на пол после спавна

        // Разгон и скорость: 1 с ходьбы на восток по чистому коридору — ~4 м/с × 1 с.
        var start = bot.Motor.Position;
        bot.Run(1.0f, t => bot.Toward(4.0f, 0.0f));
        var afterSpeed = bot.Motor.Position;
        var travelled = new float3(afterSpeed.X - start.X, 0, afterSpeed.Z - start.Z).Length();
        bot.Check(
            "скорость ходьбы ~4 м/с",
            travelled is > 2.8f and < 4.6f,
            $"пройдено за 1 с: {travelled:F2} м");

        // Маршрут по чистым коридорам мимо ящиков: юго-восток → на запад вдоль южной стены.
        bot.Run(2.0f, t => bot.Toward(4.0f, -2.0f));
        bot.Run(5.0f, t => bot.Toward(-3.0f, -3.0f));
        var p = bot.Motor.Position;
        bot.Check(
            "прибытие в путевую точку (-3, -3)",
            MathF.Abs(p.X - -3f) < 0.6f && MathF.Abs(p.Z - -3f) < 0.6f,
            bot.Pos());

        // Всё время на полу: локальный верх — мировой, сцепление держит, высота капсулы.
        var up = bot.Motor.Up;
        bot.Check("верх остаётся (0,1,0)", up.Y > 0.99f && MathF.Abs(up.X) < 0.05f, bot.Up());
        bot.Check("сцепление держит", bot.Motor.Attached, $"attached={bot.Motor.Attached}");
        bot.Check("поверхность — пол", bot.Motor.Surface == SurfaceKind.Floor, $"surface={bot.Motor.Surface}");
        bot.Check("высота капсулы над полом ~0.8", p.Y is > 0.7f and < 0.95f, bot.Pos());

        // Стойка на месте 2 с: не должно уехать, дрожания нет (позиция стабильна).
        var stand = bot.Motor.Position;
        bot.Run(2.0f, new float3(0, 0, 0));
        var stilled = bot.Motor.Position;
        bot.Check(
            "на месте не уводит",
            (stilled - stand).Length() < 0.05f,
            $"сдвиг {MathF.Abs(stilled.X - stand.X):F3} м");

        bot.AssertAll();
    }
}
