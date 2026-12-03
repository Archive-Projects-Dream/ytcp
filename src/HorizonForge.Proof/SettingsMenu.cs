using Brutal.GlfwApi;

namespace HorizonForge.Proof;

/// <summary>
/// Консольное меню настроек управления (клавиша из настроек, по умолчанию Tab):
/// список биндингов, чувствительность мыши, инверсия вертикали, сброс и выход.
/// Greybox-подход: меню живёт в терминале (VS Code integratedTerminal), окно
/// показывает замершую сцену — текстового слоя у Vulkan-рендерера прототипа нет.
/// Навигация: ↑/↓ — выбор, ←/→ — изменение значения, Enter — назначить
/// (следующая нажатая клавиша становится биндингом; Esc — отмена), Tab —
/// сохранить и выйти, Esc — выйти без сохранения.
/// </summary>
public sealed class SettingsMenu
{
    private readonly GameAction[] _actions = Enum.GetValues<GameAction>();

    private int _cursor;

    public bool IsOpen { get; private set; }

    /// <summary>Действие, ожидающее нажатия новой клавиши (режим переназначения).</summary>
    public GameAction? AwaitingKeyFor { get; private set; }

    public void Open(ControlSettings settings)
    {
        IsOpen = true;
        _cursor = 0;
        AwaitingKeyFor = null;
        Console.WriteLine();
        Console.WriteLine("[settings] меню открыто — симуляция на паузе");
        Draw(settings);
    }

    public void Close()
    {
        IsOpen = false;
        AwaitingKeyFor = null;
    }

    /// <summary>
    /// Обработать клавишу в открытом меню (только Press). Возвращает запрос:
    /// закрыть меню и сохранить ли настройки. Все клавиши в меню съедаются —
    /// игрового ввода при открытом меню нет.
    /// </summary>
    public (bool Close, bool Save) HandleKey(GlfwKey key, GlfwKeyAction action, ControlSettings settings)
    {
        if (action != GlfwKeyAction.Press)
            return (false, false);

        // Режим переназначения: любая клавиша становится биндингом, Esc — отмена.
        if (AwaitingKeyFor is { } awaiting)
        {
            if (key != GlfwKey.Escape)
            {
                settings.Rebind(awaiting, key);
                Console.WriteLine($"[settings] {DescribeAction(awaiting)}: {ControlSettings.DescribeKey(key)}");
            }
            AwaitingKeyFor = null;
            Draw(settings);
            return (false, false);
        }

        switch (key)
        {
            case GlfwKey.Up:
                _cursor = (_cursor + RowCount - 1) % RowCount;
                Draw(settings);
                return (false, false);
            case GlfwKey.Down:
                _cursor = (_cursor + 1) % RowCount;
                Draw(settings);
                return (false, false);
            case GlfwKey.Left:
                Adjust(settings, -1);
                Draw(settings);
                return (false, false);
            case GlfwKey.Right:
                Adjust(settings, +1);
                Draw(settings);
                return (false, false);
            case GlfwKey.Enter:
                return Activate(settings);
            case GlfwKey.Tab:
                return (true, true);
            case GlfwKey.Escape:
                return (true, false);
            default:
                return (false, false);
        }
    }

    private int RowCount => _actions.Length + 4; // биндинги + чувствительность + инверсия + сброс + выход

    /// <summary>Строки меню: индексы специальных строк после биндингов.</summary>
    private int SensitivityRow => _actions.Length;
    private int InvertRow => _actions.Length + 1;
    private int ResetRow => _actions.Length + 2;
    private int ExitRow => _actions.Length + 3;

    /// <summary>←/→: плавная подстройка значения в текущей строке (биндинги не меняются — только Enter).</summary>
    private void Adjust(ControlSettings settings, int direction)
    {
        if (_cursor == SensitivityRow)
        {
            var factor = direction > 0 ? 1.25f : 1f / 1.25f;
            settings.MouseSensitivity = Math.Clamp(
                settings.MouseSensitivity * factor,
                ControlSettings.MinSensitivity,
                ControlSettings.MaxSensitivity);
        }
        else if (_cursor == InvertRow)
        {
            settings.InvertMouseY = !settings.InvertMouseY;
        }
    }

    /// <summary>Enter: биндинг — режим переназначения; инверсия — переключить; сброс; выход с сохранением.</summary>
    private (bool Close, bool Save) Activate(ControlSettings settings)
    {
        if (_cursor < _actions.Length)
        {
            AwaitingKeyFor = _actions[_cursor];
            Draw(settings);
            return (false, false);
        }
        if (_cursor == InvertRow)
            settings.InvertMouseY = !settings.InvertMouseY;
        else if (_cursor == ResetRow)
            settings.ResetToDefaults();
        else if (_cursor == ExitRow)
            return (true, true);
        Draw(settings);
        return (false, false);
    }

    /// <summary>Полная отрисовка меню в консоль.</summary>
    public void Draw(ControlSettings settings)
    {
        Console.WriteLine();
        Console.WriteLine("=== НАСТРОЙКИ УПРАВЛЕНИЯ ===");
        if (AwaitingKeyFor is { } awaiting)
        {
            Console.WriteLine($">> НАЖМИТЕ НОВУЮ КЛАВИШУ для «{DescribeAction(awaiting)}» (Esc — отмена)");
        }
        else
        {
            Console.WriteLine("↑/↓ — выбор, ←/→ — изменить, Enter — назначить, Tab — сохранить и выйти, Esc — без сохранения");
        }

        for (var i = 0; i < _actions.Length; i++)
        {
            var action = _actions[i];
            Row(i, $"{i + 1,2}. {DescribeAction(action)}", ControlSettings.DescribeKey(settings[action]));
        }
        Row(SensitivityRow, $"{_actions.Length + 1,2}. Чувствительность мыши", $"{settings.MouseSensitivity:0.0000}");
        Row(InvertRow, $"{_actions.Length + 2,2}. Инвертировать вертикаль мыши", settings.InvertMouseY ? "вкл" : "выкл");
        Row(ResetRow, $"{_actions.Length + 3,2}. Сбросить настройки по умолчанию", "");
        Row(ExitRow, $"{_actions.Length + 4,2}. Сохранить и выйти", "");

        void Row(int index, string label, string value)
        {
            var marker = index == _cursor ? "→" : " ";
            var valuePart = value.Length > 0 ? $": {value}" : "";
            Console.WriteLine($" {marker} {label}{valuePart}");
        }
    }

    private static string DescribeAction(GameAction action) =>
        action switch
        {
            GameAction.MoveForward => "Вперёд",
            GameAction.MoveBack => "Назад",
            GameAction.MoveLeft => "Влево",
            GameAction.MoveRight => "Вправо",
            GameAction.Jump => "Прыжок",
            GameAction.ToggleBoots => "Магнитные ботинки",
            GameAction.ToggleGravity => "Гравитация вкл/0-G",
            GameAction.CycleOcclusion => "Режим потолка (Fade/Hide/Opaque)",
            GameAction.Restart => "Рестарт сцены",
            GameAction.CameraLeft => "Камера влево",
            GameAction.CameraRight => "Камера вправо",
            GameAction.SettingsMenu => "Меню настроек",
            _ => action.ToString(),
        };
}
