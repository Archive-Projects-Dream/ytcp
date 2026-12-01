using System.Text;
using System.Text.Json;

namespace HorizonForge.Shared.Net;

/// <summary>
/// Простейший фрейминг TCP-потока: [длина 4 байта BE][id 1 байт][JSON UTF-8].
/// JSON выбран сознательно: кадр читается в Wireshark, протокол легко менять на старте.
/// Фаза 2 плана — бинарный протокол (MessagePack) и/или Ahwoo.Brutal.RakNet.
/// </summary>
public static class MessageFraming
{
    private const int MaxFrameBytes = 16 * 1024 * 1024;

    public static async Task WriteAsync(Stream stream, byte id, string json)
    {
        byte[] payload = Encoding.UTF8.GetBytes(json);
        byte[] frame = new byte[5 + payload.Length];
        WriteUInt32BE(frame, 0, (uint)payload.Length + 1);
        frame[4] = id;
        payload.CopyTo(frame, 5);
        await stream.WriteAsync(frame);
        await stream.FlushAsync();
    }

    public static async Task<(byte Id, string Json)> ReadAsync(Stream stream)
    {
        byte[] header = await ReadExactAsync(stream, 5);
        int length = (int)ReadUInt32BE(header, 0) - 1;
        if (length < 0 || length > MaxFrameBytes)
            throw new InvalidDataException($"Некорректная длина кадра: {length}");
        byte[] payload = await ReadExactAsync(stream, length);
        return (header[4], Encoding.UTF8.GetString(payload));
    }

    public static Task SendAsync<T>(Stream stream, byte id, T message) =>
        WriteAsync(stream, id, JsonSerializer.Serialize(message));

    public static async Task<T> ReceiveAsync<T>(Stream stream, byte expectedId)
    {
        var (id, json) = await ReadAsync(stream);
        if (id != expectedId)
            throw new InvalidDataException($"Ожидался id {expectedId}, пришёл {id}");
        return JsonSerializer.Deserialize<T>(json)
               ?? throw new InvalidDataException($"Не удалось разобрать {typeof(T).Name}");
    }

    private static async Task<byte[]> ReadExactAsync(Stream stream, int count)
    {
        byte[] buffer = new byte[count];
        int read = 0;
        while (read < count)
        {
            int chunk = await stream.ReadAsync(buffer.AsMemory(read, count - read));
            if (chunk == 0)
                throw new EndOfStreamException("Соединение закрыто");
            read += chunk;
        }
        return buffer;
    }

    private static void WriteUInt32BE(byte[] b, int offset, uint value)
    {
        b[offset] = (byte)(value >> 24);
        b[offset + 1] = (byte)(value >> 16);
        b[offset + 2] = (byte)(value >> 8);
        b[offset + 3] = (byte)value;
    }

    private static uint ReadUInt32BE(byte[] b, int offset) =>
        (uint)(b[offset] << 24 | b[offset + 1] << 16 | b[offset + 2] << 8 | b[offset + 3]);
}
