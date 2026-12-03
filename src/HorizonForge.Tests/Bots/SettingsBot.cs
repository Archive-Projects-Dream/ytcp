using Brutal.GlfwApi;
using Xunit;
using HorizonForge.Proof;

namespace HorizonForge.Tests.Bots;

/// <summary>
/// Бот «ControlSettings»: настройки управления — биндинги по умолчанию, обмен
/// клавиш при переназначении (одна клавиша — одно действие), сохранение и
/// загрузка JSON (roundtrip), устойчивость к мусору в файле и клампы значений;
/// меню настроек — навигация и переназначение без окна (DECISIONS T-13).
/// </summary>
public sealed class SettingsBot
{
    [Fact(DisplayName = "настройки: умолчания биндингов и обратный поиск")]
    public void DefaultBindings()
    {
        var settings = new ControlSettings();
        Assert.Equal(GlfwKey.W, settings[GameAction.MoveForward]);
        Assert.Equal(GlfwKey.S, settings[GameAction.MoveBack]);
        Assert.Equal(GlfwKey.A, settings[GameAction.MoveLeft]);
        Assert.Equal(GlfwKey.D, settings[GameAction.MoveRight]);
        Assert.Equal(GlfwKey.Space, settings[GameAction.Jump]);
        Assert.Equal(GlfwKey.M, settings[GameAction.ToggleBoots]);
        Assert.Equal(GlfwKey.G, settings[GameAction.ToggleGravity]);
        Assert.Equal(GlfwKey.H, settings[GameAction.CycleOcclusion]);
        Assert.Equal(GlfwKey.R, settings[GameAction.Restart]);
        Assert.Equal(GlfwKey.Q, settings[GameAction.CameraLeft]);
        Assert.Equal(GlfwKey.E, settings[GameAction.CameraRight]);
        Assert.Equal(GlfwKey.Tab, settings[GameAction.SettingsMenu]);

        // Обратный поиск: занятая и свободная клавиша.
        Assert.Equal(GameAction.MoveForward, settings.ActionFor(GlfwKey.W));
        Assert.Null(settings.ActionFor(GlfwKey.F5));

        // Умолчальная чувствительность в пределах.
        Assert.InRange(settings.MouseSensitivity, ControlSettings.MinSensitivity, ControlSettings.MaxSensitivity);
        Assert.False(settings.InvertMouseY);
    }

    [Fact(DisplayName = "настройки: переназначение на занятую клавишу меняет действия местами")]
    public void RebindSwapsOccupiedKeys()
    {
        var settings = new ControlSettings();
        settings.Rebind(GameAction.Jump, GlfwKey.D); // D занята движением вправо
        Assert.Equal(GlfwKey.D, settings[GameAction.Jump]);
        Assert.Equal(GlfwKey.Space, settings[GameAction.MoveRight]); // обмен, не дубль
        Assert.Null(settings.ActionFor(GlfwKey.F5)); // свободные не трогаем

        // Инвариант после обмена: одна клавиша — одно действие.
        foreach (var key in settings.BindingsSnapshot().Values)
        {
            Assert.Equal(1, settings.BindingsSnapshot().Values.Count(k => k == key));
        }

        // Повторное назначение на свободную клавишу — без обмена.
        settings.Rebind(GameAction.Jump, GlfwKey.F);
        Assert.Equal(GlfwKey.F, settings[GameAction.Jump]);
        Assert.Equal(GlfwKey.Space, settings[GameAction.MoveRight]);
    }

    [Fact(DisplayName = "настройки: сохранение и загрузка JSON — полный roundtrip")]
    public void SaveLoadRoundtrip()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hf-settings-{Guid.NewGuid():N}.json");
        try
        {
            var saved = new ControlSettings();
            saved.Rebind(GameAction.Jump, GlfwKey.D); // с обменом
            saved.Rebind(GameAction.ToggleBoots, GlfwKey.F6);
            saved.MouseSensitivity = 0.0075f;
            saved.InvertMouseY = true;

            var saveError = saved.Save(path);
            Assert.Null(saveError);

            var (loaded, loadError) = ControlSettings.Load(path);
            Assert.Null(loadError);
            Assert.Equal(saved.MouseSensitivity, loaded.MouseSensitivity);
            Assert.Equal(saved.InvertMouseY, loaded.InvertMouseY);
            foreach (var (action, key) in saved.BindingsSnapshot())
                Assert.Equal(key, loaded[action]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact(DisplayName = "настройки: нет файла — умолчания без ошибки; мусор — умолчания с ошибкой")]
    public void MissingAndCorruptFiles()
    {
        // Нет файла: тихие умолчания.
        var missing = Path.Combine(Path.GetTempPath(), $"hf-missing-{Guid.NewGuid():N}.json");
        var (defaults, noError) = ControlSettings.Load(missing);
        Assert.Null(noError);
        Assert.Equal(GlfwKey.W, defaults[GameAction.MoveForward]);

        // Мусор в файле: умолчания и текст ошибки.
        var corrupt = Path.Combine(Path.GetTempPath(), $"hf-corrupt-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(corrupt, "{ это не json");
            var (fallback, error) = ControlSettings.Load(corrupt);
            Assert.NotNull(error);
            Assert.Equal(GlfwKey.W, fallback[GameAction.MoveForward]);
            Assert.InRange(fallback.MouseSensitivity, ControlSettings.MinSensitivity, ControlSettings.MaxSensitivity);
        }
        finally
        {
            File.Delete(corrupt);
        }
    }

    [Fact(DisplayName = "настройки: значения вне диапазона клампятся, мусорные биндинги отклоняются")]
    public void OutOfRangeValuesAreClamped()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hf-range-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path,
                """
                {
                  "version": 1,
                  "mouseSensitivity": 5.0,
                  "invertMouseY": true,
                  "bindings": [ { "action": "Nonsense", "key": "F7" } ]
                }
                """);
            var (loaded, error) = ControlSettings.Load(path);
            Assert.NotNull(error); // мусорный биндинг отклонён с текстом
            Assert.True(MathF.Abs(loaded.MouseSensitivity - ControlSettings.MaxSensitivity) < 1e-5f, "кламп сверху"); // кламп сверху
            Assert.True(loaded.InvertMouseY); // валидные поля до мусорного применены
            Assert.Equal(GlfwKey.W, loaded[GameAction.MoveForward]); // биндинги остались умолчальными
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact(DisplayName = "меню: навигация, переназначение клавиши и значения — без окна")]
    public void MenuNavigationAndRebind()
    {
        var settings = new ControlSettings();
        var menu = new SettingsMenu();
        menu.Open(settings);
        Assert.True(menu.IsOpen);
        Assert.Null(menu.AwaitingKeyFor);

        // Enter на первой строке (MoveForward) — режим переназначения.
        var (close, save) = menu.HandleKey(GlfwKey.Enter, GlfwKeyAction.Press, settings);
        Assert.False(close);
        Assert.Equal(GameAction.MoveForward, menu.AwaitingKeyFor);

        // Новая клавиша применяется: прыжок на Z, W освобождается.
        (close, save) = menu.HandleKey(GlfwKey.Z, GlfwKeyAction.Press, settings);
        Assert.False(close);
        Assert.Null(menu.AwaitingKeyFor);
        Assert.Equal(GlfwKey.Z, settings[GameAction.MoveForward]);

        // Esc в режиме переназначения — отмена, биндинг не меняется.
        menu.HandleKey(GlfwKey.Enter, GlfwKeyAction.Press, settings);
        (close, _) = menu.HandleKey(GlfwKey.Escape, GlfwKeyAction.Press, settings);
        Assert.False(close);
        Assert.Null(menu.AwaitingKeyFor);
        Assert.Equal(GlfwKey.Z, settings[GameAction.MoveForward]);

        // Вниз ×12 — чувствительность мыши, влево — уменьшается.
        for (var i = 0; i < 12; i++)
            menu.HandleKey(GlfwKey.Down, GlfwKeyAction.Press, settings);
        var before = settings.MouseSensitivity;
        menu.HandleKey(GlfwKey.Left, GlfwKeyAction.Press, settings);
        Assert.True(settings.MouseSensitivity < before, "влево должно уменьшать чувствительность");
        menu.HandleKey(GlfwKey.Right, GlfwKeyAction.Press, settings);
        Assert.True(MathF.Abs(settings.MouseSensitivity - before) < 1e-5f, "вправо должно возвращать чувствительность");

        // Вниз ×1 — инверсия вертикали, Enter переключает.
        menu.HandleKey(GlfwKey.Down, GlfwKeyAction.Press, settings);
        Assert.False(settings.InvertMouseY);
        menu.HandleKey(GlfwKey.Enter, GlfwKeyAction.Press, settings);
        Assert.True(settings.InvertMouseY);

        // Tab закрывает с сохранением, Esc — без.
        (close, save) = menu.HandleKey(GlfwKey.Tab, GlfwKeyAction.Press, settings);
        Assert.True(close);
        Assert.True(save);
        menu.Close();
        menu.Open(settings);
        (close, save) = menu.HandleKey(GlfwKey.Escape, GlfwKeyAction.Press, settings);
        Assert.True(close);
        Assert.False(save);

        // Release-события меню игнорирует (не ломается на автоповторе).
        var (ignoredClose, ignoredSave) = menu.HandleKey(GlfwKey.Tab, GlfwKeyAction.Release, settings);
        Assert.False(ignoredClose);
        Assert.False(ignoredSave);
    }
}
