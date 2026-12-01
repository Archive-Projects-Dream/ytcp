using System.Collections.Concurrent;
using System.Net.Sockets;
using HorizonForge.Shared.Net;

namespace HorizonForge.Server;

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

    /// <summary>Входящие намерения клиента; их исполняет тик-цикл.</summary>
    public ConcurrentQueue<InputCommand> Commands { get; } = new();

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
/// Сущность игрока в мире — аналог /mob из DM, пока только координаты.
/// </summary>
public sealed class PlayerEntity
{
    public PlayerEntity(int id) => Id = id;

    public int Id { get; }
    public int X { get; set; }
    public int Y { get; set; }
}
