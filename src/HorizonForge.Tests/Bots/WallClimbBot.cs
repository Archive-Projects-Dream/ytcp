using Brutal.Numerics;
using Xunit;
using HorizonForge.Proof;

namespace HorizonForge.Tests.Bots;

/// <summary>
/// Бот «WallClimber»: вжатие в восточную стену помещения A → сцепление со стеной →
/// подъём до потолка → ходьба по потолку. Проверяет переходы между связанными
/// поверхностями без отдельной кнопки (B-04, B-05) и ходьбу по нижней стороне
/// потолочной плиты (B-01).
/// </summary>
public sealed class WallClimbBot
{
    [Fact(DisplayName = "бот: пол → стена → потолок — магнитные переходы и подъём")]
    public void ClimbsWallOntoCeiling()
    {
        using var bot = new BotRun("WallClimber");
        bot.Run(0.8f, new float3(0, 0, 0)); // успокоиться

        // Вжатие в восточную (магнитную) стену севернее двери.
        bot.Run(2.7f, t => bot.Toward(6.0f, 2.0f));
        var up = bot.Motor.Up;
        bot.Check(
            "сцепление со стеной при вжимании (B-04/B-05)",
            Math3.Dot(up, new float3(-1, 0, 0)) > 0.85f,
            bot.Up());
        bot.Check("боты держат на стене", bot.Motor.Attached, $"attached={bot.Motor.Attached}");
        bot.Check("поверхность — стена", bot.Motor.Surface == SurfaceKind.Wall, $"surface={bot.Motor.Surface}");

        // Подъём по стене до потолка A (3 м).
        bot.Run(3.5f, new float3(0, 1, 0));
        up = bot.Motor.Up;
        bot.Check(
            "подъём по стене до потолка",
            Math3.Dot(up, new float3(0, -1, 0)) > 0.85f,
            bot.Up());
        bot.Check("поверхность — потолок", bot.Motor.Surface == SurfaceKind.Ceiling, $"surface={bot.Motor.Surface}");

        // Ходьба по потолку на запад.
        var startWalk = bot.Motor.Position;
        bot.Run(1.8f, new float3(-1, 0, 0));
        var p = bot.Motor.Position;
        up = bot.Motor.Up;
        bot.Check(
            "ходьба по потолку на запад",
            Math3.Dot(up, new float3(0, -1, 0)) > 0.85f && p.X < startWalk.X - 0.8f,
            $"{bot.Up()} {bot.Pos()}");
        bot.Check(
            "высота на потолке ~2.2 (3 м минус капсула)",
            p.Y is > 2.05f and < 2.35f,
            bot.Pos());

        bot.AssertAll();
    }
}
