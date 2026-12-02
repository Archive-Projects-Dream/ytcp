using System.Collections.Concurrent;
using System.Net.Sockets;
using HorizonForge.Shared.Net;

namespace HorizonForge.Server;

/// <summary>
/// Намерение игрока, уже проверенное на входе: шаг по Dx/Dy или
/// взаимодействие (E) с ближайшим шлюзом. Исполняет тик-цикл.
/// </summary>
public readonly record struct PlayerIntent(int Dx, int Dy, bool Interact);

/// <summary>
/// Сессия игрока: сокет + сущность в мире + очередь входящих намерений.
/// </summary>
public sealed class Session : IDisposable
{
    public Session(TcpClient tcp, int playerId)
    {
        Tcp = tcp;
        Stream = tcp.GetStream();
        Entity = new PlayerEntity(playerId);
    }

    public TcpClient Tcp { get; }
    public NetworkStream Stream { get; }
    public PlayerEntity Entity { get; }
    public string Name { get; set; } = "unknown";

    /// <summary>
    /// Handshake завершён (JoinAck + MapSnapshot отправлены): только после
    /// этого тик-цикл включает игрока в рассылку — иначе клиент может получить
    /// TickState раньше JoinAck/MapSnapshot (гонка accept vs тик).
    /// </summary>
    public bool Joined { get; set; }

    /// <summary>Входящие намерения клиента; их исполняет тик-цикл.</summary>
    public ConcurrentQueue<PlayerIntent> Commands { get; } = new();

    /// <summary>
    /// Какое состояние шлюза уже отправлено игроку (индекс тайла -> открыт?).
    /// Позволяет не слать DoorUpdate без изменений и подтягивать состояние,
    /// когда игрок впервые видит шлюз (или видит его после изменений за спиной).
    /// </summary>
    public Dictionary<int, bool> SentDoorStates { get; } = new();

    public bool Connected => Tcp.Connected;

    public Task SendAsync<T>(byte id, T message) =>
        MessageFraming.SendAsync(Stream, id, message);

    public void Close() => Tcp.Close();

    public void Dispose()
    {
        Stream.Dispose();
        Tcp.Dispose();
    }
}

/// <summary>
/// Сущность игрока в мире — аналог /mob из DM: тайл и уровень (этаж).
/// </summary>
public sealed class PlayerEntity
{
    public PlayerEntity(int id) => Id = id;

    public int Id { get; }
    public int X { get; set; }
    public int Y { get; set; }
    public int Z { get; set; }
}
