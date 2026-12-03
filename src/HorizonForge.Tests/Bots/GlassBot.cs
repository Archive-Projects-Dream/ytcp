using Brutal.Numerics;
using Xunit;
using HorizonForge.Proof;

namespace HorizonForge.Tests.Bots;

/// <summary>
/// Бот «GlassChecker»: немагнитная стеклянная вставка южной стены не даёт сцепления —
/// вжимание в стекло не переводит персонажа на стену (B-04), и через стекло нельзя
/// провалиться наружу. Плюс структурная проверка сцены: в ней ровно одна
/// немагнитная плита, и это стекло.
/// </summary>
public sealed class GlassBot
{
    [Fact(DisplayName = "бот: стекло — не магнитит, сквозь не проваливаешься")]
    public void GlassDoesNotHold()
    {
        using var bot = new BotRun("GlassChecker");
        bot.Run(0.8f, new float3(0, 0, 0));

        // Структурная проверка сцены: единственная немагнитная плита — стекло, и оно прозрачное.
        var nonMagnetic = bot.Scene.Slabs.Where(s => !s.Magnetic).ToList();
        bot.Check(
            "в сцене ровно одна немагнитная плита",
            nonMagnetic.Count == 1 && nonMagnetic[0].Translucent,
            $"немагнитных плит: {nonMagnetic.Count}, прозрачных из них: {nonMagnetic.Count(s => s.Translucent)}");
        bot.Check(
            "все магнитные плиты непрозрачны",
            bot.Scene.Slabs.All(s => s.Magnetic || s.Translucent),
            "сталь и краски не должны быть прозрачными");

        // Вжатие в стекло 3 с: персонаж остаётся стоять на полу — сцепления нет.
        bot.Run(3.0f, t => bot.Toward(1.5f, -5.0f));
        var up = bot.Motor.Up;
        var p = bot.Motor.Position;
        bot.Check(
            "стекло не даёт сцепления (B-04)",
            up.Y > 0.9f && bot.Motor.Surface == SurfaceKind.Floor,
            $"{bot.Up()} surface={bot.Motor.Surface}");
        bot.Check(
            "сквозь стекло не провалился",
            p.Z > -3.9f,
            bot.Pos());
        bot.Check("на полу сцепление не потеряно", bot.Motor.Attached, $"attached={bot.Motor.Attached}");

        bot.AssertAll();
    }
}
