using Brutal;
using Brutal.JoltApi;

namespace HorizonForge.Tests;

/// <summary>
/// Глобальное состояние Jolt на процесс тестов: аллокатор, фабрика, типы —
/// как в Main прототипа. Регистрируется один раз на весь тест-хост:
/// Factory — синглтон на процесс, а боты (последовательно, см. xunit.runner.json)
/// создают и уничтожают свои ProofScene внутри одной фабрики.
/// Освобождение — при выходе из процесса тест-хоста, как в DemoJolt.
/// </summary>
public static class JoltEnv
{
    private static bool _registered;

    public static void EnsureRegistered()
    {
        if (_registered)
            return;
        Jolt.RegisterDefaultAllocator();
        Factory.Instance = Factory.Create();
        Jolt.RegisterTypes();
        _registered = true;
    }
}
