// HorizonForge.Server — authoritative-сервер скелета: генерирует станцию
// и крутит фиксированные тики. Запуск: dotnet run --project src/HorizonForge.Server [порт]

using HorizonForge.Server;
using HorizonForge.Shared;

int port = args.Length > 0 && int.TryParse(args[0], out int parsed)
    ? parsed
    : Consts.DefaultPort;

Console.WriteLine("HorizonForge Server — скелет фазы 0 (план проекта на BRUTAL)");
try
{
    await new GameServer().RunAsync(port);
    return 0;
}
catch (Exception ex)
{
    Console.WriteLine($"[Server] фатальная ошибка: {ex}");
    return 1;
}
