namespace HorizonForge.Client.Render;

/// <summary>
/// Заглушка рендерера фазы 0. Целевая архитектура фазы 1 (раздел 5 плана проекта):
///   — Ahwoo.Brutal.Vulkan.Abstractions + Ahwoo.Brutal.Vulkan.Vma — инстанс, устройство, свопчейн;
///   — Ahwoo.Brutal.ShaderC — компиляция шейдеров в рантайме;
///   — камера 2.5D: наклонная перспектива над сеткой тайлов;
///   — источники «теней» уже считает сервер (FieldOfView) — на GPU это станет маской затенения.
/// Ориентир по API — сэмплы репозитория BRUTAL: samples/Hello и samples/Demo
/// (https://github.com/ahwootech/BRUTAL).
/// </summary>
public interface IRenderer : IDisposable
{
    void Initialize(nint windowHandle);

    void RenderFrame(in FrameContext context);
}

/// <summary>Контекст кадра: номер тика и центр камеры в тайлах.</summary>
public readonly record struct FrameContext(long Tick, int CameraX, int CameraY);

public sealed class VulkanRendererStub : IRenderer
{
    public void Initialize(nint windowHandle) =>
        throw new NotSupportedException(
            "Vulkan-рендерер запланирован на фазу 1 дорожной карты. Пока клиент рисует в консоль.");

    public void RenderFrame(in FrameContext context) =>
        throw new NotSupportedException();

    public void Dispose()
    {
    }
}
