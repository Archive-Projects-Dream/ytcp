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
/// Снимок карты целиком — один раз при входе: сетка тайлов и состояние всех шлюзов.
/// </summary>
public sealed record MapSnapshot(int Width, int Height, byte[] Tiles, DoorState[] Doors);

/// <summary>Пошаговое намерение движения на 1 тайл: Dx/Dy в диапазоне -1..1.</summary>
public sealed record InputCommand(int Dx, int Dy);

/// <summary>Нажатие E: взаимодействие с шлюзом под игроком или рядом с ним.</summary>
public sealed record InteractCommand;

/// <summary>Состояние шлюза: координаты тайла и «открыт?».</summary>
public sealed record DoorState(int X, int Y, bool Open);

/// <summary>Игрок, видимый в чьём-то FOV.</summary>
public sealed record PlayerState(int Id, int X, int Y);

/// <summary>
/// Состояние мира, видимое ОДНОМУ игроку: свои координаты, индексы видимых
/// тайлов (тени от стен уже вырезаны на сервере) и другие игроки в поле зрения.
/// Аналог BYOND-механики, где клиенту автоматически приходят только видимые атомы.
/// </summary>
public sealed record TickState(
    long Tick, int SelfX, int SelfY, int[] VisibleTiles, PlayerState[] Players);
