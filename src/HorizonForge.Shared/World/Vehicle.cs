using HorizonForge.Shared.Net;
using HorizonForge.Shared.Vision;

namespace HorizonForge.Shared.World;

/// <summary>
/// Летающая техника — серверная сущность: маршрут из точек, скорость, позиция
/// в непрерывных тайловых координатах (центр тайла x — это x + 0.5). Сервер
/// двигает её в тик-цикле и рассылает состояние; клиент интерполирует между
/// тиками и рисует с тенью на земле. Один и тот же класс описывает и «автобус»
/// по кольцу, и дрон, снующий туда-сюда: маршрут из двух точек — это челнок.
/// </summary>
public sealed class Vehicle
{
    private readonly Vec2[] _path;
    private int _next;

    public Vehicle(int id, int kind, int z, Vec2 start, Vec2[] path, float speedTilesPerSecond)
    {
        Id = id;
        Kind = kind;
        Z = z;
        X = start.X;
        Y = start.Y;
        Speed = speedTilesPerSecond;
        _path = [.. path];
        _next = 0;
    }

    public int Id { get; }
    /// <summary>Вид техники: 0 — «автобус» (большой), 1 — дрон (маленький). Клиент выбирает форму.</summary>
    public int Kind { get; }
    public int Z { get; }
    public float X { get; private set; }
    public float Y { get; private set; }
    public float Speed { get; }

    public void Advance(float dtSeconds)
    {
        if (_path.Length == 0)
            return;

        float remaining = Speed * dtSeconds;
        while (remaining > 0)
        {
            Vec2 target = _path[_next];
            float dx = target.X - X;
            float dy = target.Y - Y;
            float distance = MathF.Sqrt(dx * dx + dy * dy);

            if (distance <= remaining)
            {
                X = target.X;
                Y = target.Y;
                remaining -= distance;
                _next = (_next + 1) % _path.Length;
            }
            else
            {
                X += dx / distance * remaining;
                Y += dy / distance * remaining;
                remaining = 0;
            }
        }
    }

    public VehicleState ToState() => new(Id, Kind, X, Y, Z);
}
