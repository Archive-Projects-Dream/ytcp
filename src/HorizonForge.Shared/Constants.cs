namespace HorizonForge.Shared;

/// <summary>
/// Общие константы клиента и сервера.
/// </summary>
public static class Consts
{
    /// <summary>
    /// Серверный тик: 10 Гц. Аналог world.tick_lag из BYOND — фиксированный
    /// игровой такт, к которому привязана вся симуляция.
    /// </summary>
    public const int TickMs = 100;

    public const int DefaultPort = 7777;

    public const int MaxPlayers = 32;

    /// <summary>Дальность обзора игрока в тайлах (радиус FOV).</summary>
    public const int ViewRadius = 12;

    /// <summary>Число лучей FOV на игрока за тик. 360 — примерно один луч на градус.</summary>
    public const int RayCount = 360;
}
