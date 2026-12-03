using System.Text.Json;
using System.Text.Json.Serialization;
using Brutal.GlfwApi;

namespace HorizonForge.Proof;

/// <summary>Действие управления, назначаемое на клавишу (настройки пользователя).</summary>
public enum GameAction
{
    MoveForward,
    MoveBack,
    MoveLeft,
    MoveRight,
    Jump,
    ToggleBoots,
    ToggleGravity,
    CycleOcclusion,
    Restart,
    CameraLeft,
    CameraRight,
    SettingsMenu,
}

/// <summary>
/// Настройки управления Spatial Proof: переназначаемые клавиши, чувствительность
/// мыши и инверсия вертикали. Хранятся в JSON рядом с исполняемым файлом
/// (bin-каталог — не попадает в git); отсутствующий или повреждённый файл
/// означает значения по умолчанию, приложение продолжает работать.
/// Одна клавиша — одно действие: при переназначении на занятую клавишу
/// действия меняются местами (swap), чтобы не появлялось дублей.
/// </summary>
public sealed class ControlSettings
{
    public const float MinSensitivity = 0.0005f;
    public const float MaxSensitivity = 0.02f;
    public const float DefaultSensitivity = 0.0032f;

    private Dictionary<GameAction, GlfwKey> _bindings = CreateDefaultBindings();

    public float MouseSensitivity { get; set; } = DefaultSensitivity;

    public bool InvertMouseY { get; set; }

    /// <summary>Клавиша действия (всегда валидна: отсутствующие биндинги добираются умолчаниями).</summary>
    public GlfwKey this[GameAction action] =>
        _bindings.TryGetValue(action, out var key) ? key : DefaultBinding(action);

    /// <summary>Действие, назначенное на клавишу; null — свободная клавиша.</summary>
    public GameAction? ActionFor(GlfwKey key)
    {
        foreach (var (action, bound) in _bindings)
        {
            if (bound == key)
                return action;
        }
        return null;
    }

    /// <summary>Назначить действие на клавишу. Если клавиша уже занята другим действием — обмен местами.</summary>
    public void Rebind(GameAction action, GlfwKey key)
    {
        var previous = this[action];
        if (ActionFor(key) is { } other)
            _bindings[other] = previous; // swap: старое действие получает прежнюю клавишу
        _bindings[action] = key;
    }

    public void ResetToDefaults()
    {
        _bindings = CreateDefaultBindings();
        MouseSensitivity = DefaultSensitivity;
        InvertMouseY = false;
    }

    /// <summary>Копия для сравнения до/после меню и для тестов.</summary>
    public IReadOnlyDictionary<GameAction, GlfwKey> BindingsSnapshot() => new Dictionary<GameAction, GlfwKey>(_bindings);

    public static GlfwKey DefaultBinding(GameAction action) =>
        action switch
        {
            GameAction.MoveForward => GlfwKey.W,
            GameAction.MoveBack => GlfwKey.S,
            GameAction.MoveLeft => GlfwKey.A,
            GameAction.MoveRight => GlfwKey.D,
            GameAction.Jump => GlfwKey.Space,
            GameAction.ToggleBoots => GlfwKey.M,
            GameAction.ToggleGravity => GlfwKey.G,
            GameAction.CycleOcclusion => GlfwKey.H,
            GameAction.Restart => GlfwKey.R,
            GameAction.CameraLeft => GlfwKey.Q,
            GameAction.CameraRight => GlfwKey.E,
            GameAction.SettingsMenu => GlfwKey.Tab,
            _ => GlfwKey.Unknown,
        };

    private static Dictionary<GameAction, GlfwKey> CreateDefaultBindings() =>
        Enum.GetValues<GameAction>()
            .Where(a => DefaultBinding(a) != GlfwKey.Unknown)
            .ToDictionary(a => a, DefaultBinding);

    private const int CurrentVersion = 1;

    /// <summary>Загрузка настроек из JSON. Ошибки не бросают: умолчания + текст ошибки.</summary>
    public static (ControlSettings Settings, string? Error) Load(string path)
    {
        var settings = new ControlSettings();
        if (!File.Exists(path))
            return (settings, null);
        try
        {
            var dto = JsonSerializer.Deserialize<Dto>(File.ReadAllText(path));
            if (dto is null)
                return (settings, "файл настроек пуст — использованы умолчания");
            if (dto.MouseSensitivity is > 0f)
                settings.MouseSensitivity = Math.Clamp(dto.MouseSensitivity, MinSensitivity, MaxSensitivity);
            settings.InvertMouseY = dto.InvertMouseY;
            foreach (var binding in dto.Bindings)
            {
                if (!Enum.TryParse<GameAction>(binding.Action, ignoreCase: true, out var action)
                    || !Enum.TryParse<GlfwKey>(binding.Key, ignoreCase: true, out var key)
                    || key == GlfwKey.Unknown)
                    return (settings, $"строка настроек не разобрана: {binding.Action}={binding.Key}");
                settings.Rebind(action, key);
            }
            return (settings, null);
        }
        catch (Exception exception) when (exception is JsonException or IOException)
        {
            return (settings, $"не удалось прочитать {Path.GetFileName(path)} ({exception.GetType().Name}) — умолчания");
        }
    }

    /// <summary>Сохранение в JSON; текст ошибки вместо исключения.</summary>
    public string? Save(string path)
    {
        try
        {
            var dto = new Dto
            {
                MouseSensitivity = MouseSensitivity,
                InvertMouseY = InvertMouseY,
                Bindings = _bindings
                    .OrderBy(pair => (int)pair.Key)
                    .Select(pair => new BindingDto
                    {
                        Action = pair.Key.ToString(),
                        Key = pair.Value.ToString(),
                    })
                    .ToList(),
            };
            File.WriteAllText(path, JsonSerializer.Serialize(dto, JsonOptions));
            return null;
        }
        catch (IOException exception)
        {
            return $"не удалось записать {Path.GetFileName(path)}: {exception.Message}";
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private sealed class Dto
    {
        [JsonPropertyName("version")]
        public int Version { get; set; } = CurrentVersion;

        [JsonPropertyName("mouseSensitivity")]
        public float MouseSensitivity { get; set; }

        [JsonPropertyName("invertMouseY")]
        public bool InvertMouseY { get; set; }

        [JsonPropertyName("bindings")]
        public List<BindingDto> Bindings { get; set; } = [];
    }

    private sealed class BindingDto
    {
        [JsonPropertyName("action")]
        public string Action { get; set; } = "";

        [JsonPropertyName("key")]
        public string Key { get; set; } = "";
    }

    /// <summary>Человекочитаемое имя клавиши для меню и логов.</summary>
    public static string DescribeKey(GlfwKey key) =>
        key switch
        {
            GlfwKey.Space => "Space",
            GlfwKey.Escape => "Esc",
            GlfwKey.Tab => "Tab",
            GlfwKey.Enter => "Enter",
            GlfwKey.Backspace => "Backspace",
            GlfwKey.Insert => "Ins",
            GlfwKey.Delete => "Del",
            GlfwKey.PageUp => "PgUp",
            GlfwKey.PageDown => "PgDn",
            GlfwKey.Up => "↑",
            GlfwKey.Down => "↓",
            GlfwKey.Left => "←",
            GlfwKey.Right => "→",
            GlfwKey.LeftShift => "LShift",
            GlfwKey.LeftControl => "LCtrl",
            GlfwKey.LeftAlt => "LAlt",
            GlfwKey.LeftSuper => "LSuper",
            GlfwKey.RightShift => "RShift",
            GlfwKey.RightControl => "RCtrl",
            GlfwKey.RightAlt => "RAlt",
            GlfwKey.RightSuper => "RSuper",
            GlfwKey.CapsLock => "CapsLock",
            GlfwKey.ScrollLock => "ScrollLock",
            GlfwKey.NumLock => "NumLock",
            GlfwKey.PrintScreen => "PrtSc",
            GlfwKey.Pause => "Pause",
            GlfwKey.GraveAccent => "`",
            GlfwKey.Minus => "-",
            GlfwKey.Equal => "=",
            GlfwKey.LeftBracket => "[",
            GlfwKey.RightBracket => "]",
            GlfwKey.Semicolon => ";",
            GlfwKey.Apostrophe => "'",
            GlfwKey.Comma => ",",
            GlfwKey.Period => ".",
            GlfwKey.Slash => "/",
            GlfwKey.Backslash => "\\",
            GlfwKey.World1 => "World1",
            GlfwKey.World2 => "World2",
            GlfwKey.Menu => "Menu",
            GlfwKey.Number0 => "0",
            GlfwKey.Number1 => "1",
            GlfwKey.Number2 => "2",
            GlfwKey.Number3 => "3",
            GlfwKey.Number4 => "4",
            GlfwKey.Number5 => "5",
            GlfwKey.Number6 => "6",
            GlfwKey.Number7 => "7",
            GlfwKey.Number8 => "8",
            GlfwKey.Number9 => "9",
            _ when key >= GlfwKey.Kp0 && key <= GlfwKey.Kp9 => "Num" + (key - GlfwKey.Kp0),
            GlfwKey.KpDecimal => "Num.",
            GlfwKey.KpDivide => "Num/",
            GlfwKey.KpMultiply => "Num*",
            GlfwKey.KpSubtract => "Num-",
            GlfwKey.KpAdd => "Num+",
            GlfwKey.KpEnter => "NumEnter",
            GlfwKey.KpEqual => "Num=",
            _ => key.ToString(),
        };
}
