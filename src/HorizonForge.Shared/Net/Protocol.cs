namespace HorizonForge.Shared.Net;

/// <summary>
/// Идентификаторы сообщений — первый байт кадра после заголовка длины.
/// </summary>
public static class MessageId
{
    // Клиент -> сервер
    public const byte JoinRequest = 1;
    public const byte InputCommand = 2;
    public const byte InteractCommand = 3;

    // Сервер -> клиент
    public const byte JoinAck = 101;
    public const byte MapSnapshot = 102;
    public const byte TickState = 103;
    public const byte DoorUpdate = 104;
}

/// <summary>Вход игрока.</summary>
public sealed record JoinRequest(string Name);

/// <summary>Подтверждение входа: id игрока и серверный тик в мс.</summary>
public sealed record JoinAck(int PlayerId, int TickMs);

/// <summary>
/// Снимок мира целиком — один раз при входе: все уровни станции (Tiles — Levels слоёв
/// Width×Height подряд) и состояние всех шлюзов.
/// </summary>
public sealed record MapSnapshot(int Width, int Height, int Levels, byte[] Tiles, DoorState[] Doors);

/// <summary>Пошаговое намерение движения на 1 тайл: Dx/Dy в диапазоне -1..1.</summary>
public sealed record InputCommand(int Dx, int Dy);

/// <summary>Нажатие E: взаимодействие с шлюзом под игроком или рядом с ним.</summary>
public sealed record InteractCommand;

/// <summary>Состояние шлюза: уровень, координаты тайла и «открыт?».</summary>
public sealed record DoorState(int Z, int X, int Y, bool Open);

/// <summary>Игрок, видимый в чьём-то FOV (тот же уровень).</summary>
public sealed record PlayerState(int Id, int X, int Y, int Z);

/// <summary>
/// Летающая техника: непрерывные координаты в тайлах (центр тайла x — x + 0.5),
/// уровень, вид (0 — «автобус», 1 — дрон). Клиент интерполирует между тиками.
/// </summary>
public sealed record VehicleState(int Id, int Kind, float X, float Y, int Z);

/// <summary>
/// Состояние мира, видимое ОДНОМУ игроку: своё положение (включая уровень),
/// индексы видимых тайлов СВОЕГО уровня (тени от стен уже вырезаны на сервере),
/// другие игроки в поле зрения и вся летающая техника (она в небе — видна всем,
/// кто стоит под открытым небом).
/// Аналог BYOND-механики, где клиенту автоматически приходят только видимые атомы.
/// </summary>
public sealed record TickState(
    long Tick, int SelfX, int SelfY, int SelfZ,
    int[] VisibleTiles, PlayerState[] Players, VehicleState[] Vehicles);
