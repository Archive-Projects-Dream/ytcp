using System.Diagnostics;
using Brutal;
using Brutal.GlfwApi;
using Brutal.Numerics;
using Brutal.ShaderCApi;
using Brutal.Strings;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Brutal.VulkanApi.Vma;
using HorizonForge.Shared.Net;
using HorizonForge.Shared.World;

namespace HorizonForge.Client.Render;

/// <summary>
/// Vulkan-рендерер фазы 1: станция, персонажи и три уровня видимости — в окне GLFW.
/// Устроен по образцу сэмпла DemoVulkan из репозитория BRUTAL: инстанс Vulkan 1.3
/// с dynamic rendering, поверхность из окна GLFW, одна очередь на рисование и
/// показ, вершинный буфер в VMA (host-visible, постоянно маппнутый), шейдеры
/// компилируются из GLSL в SPIR-V при старте через ShaderC.
///
/// Кадр: сцена (<see cref="TileScene"/>) собирает цветные квадраты (тайлы, лучевые
/// тени, силуэты верхнего уровня, технику) в один буфер, один draw call с альфа-смешиванием,
/// свопчейн в FIFO (vsync). При изменении размера окна свопчейн и пайплайн пересоздаются;
/// свёрнутое окно пропускается.
/// </summary>
public sealed unsafe class VulkanRenderer : IDisposable
{
    // Ёмкость буфера кадра задаёт сцена (TileScene.MaxVertices): тайлы, тени, техника.
    private const int MaxVertices = TileScene.MaxVertices;

    private static readonly byte[] VertexGlsl = """
        #version 450

        layout(location = 0) in vec2 position;
        layout(location = 1) in vec4 inColor;
        layout(location = 0) out vec4 fragColor;

        void main()
        {
            gl_Position = vec4(position, 0.0, 1.0);
            fragColor = inColor;
        }
        """u8.ToArray();

    private static readonly byte[] FragmentGlsl = """
        #version 450

        layout(location = 0) in vec4 fragColor;
        layout(location = 0) out vec4 outColor;

        void main()
        {
            outColor = fragColor;
        }
        """u8.ToArray();

    private readonly GlfwWindow _window;
    private readonly TileScene _scene;

    private readonly Instance _instance;
    private VkSurfaceKHR _surface; // не readonly: пересоздаётся при VK_ERROR_SURFACE_LOST_KHR
    private bool _surfaceLost;
    private readonly PhysicalDevice _physicalDevice;
    private readonly int _queueFamily;
    private readonly DeviceEx _device;
    private readonly Queue _queue;

    private readonly VmaAllocator _allocator;
    private readonly VkBuffer _vertexBuffer;
    private readonly VmaAllocation _vertexAllocation;
    private readonly VmaAllocationInfo _vertexAllocationInfo;

    private readonly ShaderStages _shaderStages;
    private readonly VkPipelineLayout _pipelineLayout;
    private readonly VkImageSubresourceRange _colorRange;

    private VkPipeline _pipeline;
    private bool _swapchainCreated;
    private VkSwapchainKHR _swapchain;
    private VkImage[] _images = [];
    private VkImageView[] _imageViews = [];
    private VkSemaphore[] _renderFinished = [];
    private VkExtent2D _extent;
    private VkFormat _format;
    private bool _swapchainDirty;
    private int _fbWidth, _fbHeight; // размер framebuffer, на который создан свопчейн

    private readonly VkCommandPool _commandPool;
    private readonly CommandBuffer _commandBuffer;
    private readonly VkSemaphore _imageAvailable;
    private readonly VkFence _frameFence;

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _lastFrameSeconds;
    private long _lastSceneTick = -1;
    private int _framesSinceTitle;
    private double _lastTitleSeconds;

    public VulkanRenderer(GlfwWindow window, Station station, FogOfWar fog)
    {
        _window = window;
        _scene = new TileScene(station, fog);

        // GLFW не находит Brutal-лоадер Vulkan (libVulkanEx, а не libvulkan) сам,
        // поэтому обращение к биндингам сначала подгружает его (паттерн DemoVulkan).
        _ = Vulkan.GetInstanceProcAddr;

        if (!Glfw.VulkanSupported())
            throw new InvalidOperationException(
                "GLFW не нашёл Vulkan-загрузчик. Обнови драйвер видеокарты " +
                "(на Windows он приносит Vulkan runtime) или установи Vulkan runtime вручную.");

        // Инстанс: платформенные расширения + те, что требует GLFW для поверхности.
        var instanceExtensions = new HashSet<string>();
        VulkanHelpers.AddPlatformRequiredExtensions(instanceExtensions);
        var glfwExtensions = Glfw.GetRequiredInstanceExtensions(out var glfwExtensionCount);
        for (var i = 0; i < glfwExtensionCount; i++)
            instanceExtensions.Add(Utf8.GetString(glfwExtensions[i]));

        // Слои валидации — только по явной просьбе (HF_VK_VALIDATION=1): иначе терминал зарастёт предупреждениями.
        var layers = new HashSet<string>();
        if (Environment.GetEnvironmentVariable("HF_VK_VALIDATION") == "1" && VulkanHelpers.Validation.IsSupported)
            VulkanHelpers.AddValidationLayers(layers);

        _instance = Vulkan.CreateInstance(
            new Instance.CreateInfo
            {
                AppInfo = new VkApplicationInfo { ApiVersion = (int)VulkanHelpers.Api.VERSION_1_3 },
                Flags = VulkanHelpers.GetPlatformRequiredInstanceCreateFlags(),
                EnabledExtensions = instanceExtensions,
                EnabledLayers = layers,
            }
        );

        if (Glfw.CreateWindowSurface(_instance.VkHandle, window, out var surfaceHandle) != (int)VkResult.Success)
            throw new InvalidOperationException("Не удалось создать Vulkan-поверхность окна (Glfw.CreateWindowSurface).");
        _surface = new VkSurfaceKHR((nint)surfaceHandle);

        // Устройство: одна очередь, которая умеет и рисовать, и показывать в окно.
        PhysicalDevice? physicalDevice = null;
        var queueFamily = -1;
        foreach (var candidate in _instance.PhysicalDevices)
        {
            var families = new VkQueueFamilyProperties[candidate.GetQueueFamilyProperties_Count()];
            candidate.GetQueueFamilyProperties_Write(families);

            for (var i = 0; i < families.Length && physicalDevice is null; i++)
            {
                if ((families[i].QueueFlags & VkQueueFlags.GraphicsBit) != 0 && candidate.GetSurfaceSupportKHR(i, _surface))
                    (physicalDevice, queueFamily) = (candidate, i);
            }
        }

        if (physicalDevice is null)
            throw new InvalidOperationException("Нет Vulkan-устройства с очередью, умеющей рисовать и показывать в окно.");

        _physicalDevice = physicalDevice;
        _queueFamily = queueFamily;

        var deviceExtensions = new HashSet<string>();
        VulkanHelpers.AddSwapchainExtensions(deviceExtensions);
        VulkanHelpers.AddMandatoryIfSupportedDeviceExtensions(deviceExtensions, physicalDevice);

        var priority = 1.0f;
        var vulkan13Features = new VkPhysicalDeviceVulkan13Features { DynamicRendering = true };

        _device = physicalDevice.CreateDevice(
            new DeviceEx.CreateInfo
            {
                Extensions = deviceExtensions,
                QueueCreateInfos =
                [
                    new VkDeviceQueueCreateInfo
                    {
                        QueueFamilyIndex = queueFamily,
                        QueueCount = 1,
                        QueuePriorities = &priority,
                    },
                ],
                Next = &vulkan13Features,
            }
        );

        _queue = _device.GetQueue(queueFamily, 0);

        // VMA: host-visible, постоянно маппнутый вершинный буфер максимального размера кадра.
        _allocator = _device.CreateVmaAllocator(
            new VmaAllocatorCreateInfo
            {
                Instance = _instance,
                PhysicalDevice = physicalDevice,
                Device = _device,
                VulkanApiVersion = (uint)VulkanHelpers.Api.VERSION_1_3,
            }
        );

        var vertexBufferSize = ByteSize.Of(sizeof(TileVertex) * MaxVertices);
        _allocator.CreateBuffer(
            new VkBufferCreateInfo { Size = vertexBufferSize, Usage = VkBufferUsageFlags.VertexBufferBit },
            new VmaAllocationCreateInfo
            {
                Usage = VmaMemoryUsage.Auto,
                Flags = VmaAllocationCreateFlags.HostAccessSequentialWriteBit | VmaAllocationCreateFlags.MappedBit,
            },
            out _vertexBuffer,
            out _vertexAllocation,
            out _vertexAllocationInfo
        );

        // Шейдеры: GLSL -> SPIR-V при старте. ShaderStages владеет модулями и уничтожает их при Dispose.
        using var compiler = ShaderC.CreateCompiler();
        using var options = ShaderC.CreateCompilerOptions();

        VkShaderModule CompileShader(ReadOnlySpan<byte> glsl, ShaderKind kind)
        {
            using var spirv = compiler.Compile(glsl, kind, "shader"u8, "main"u8, options);
            return ShaderModuleExtensions.FromSpirv(
                _device,
                new ReadOnlySpan<byte>(spirv.GetBytes(), (int)spirv.GetLength()),
                null
            );
        }

        _shaderStages = new ShaderStages(
            _device,
            [
                Presets.ShaderStage.Vertex(CompileShader(VertexGlsl, ShaderKind.VertexShader)),
                Presets.ShaderStage.Fragment(CompileShader(FragmentGlsl, ShaderKind.FragmentShader)),
            ],
            null
        );

        _pipelineLayout = _device.CreatePipelineLayout([], [], null);

        _colorRange = new VkImageSubresourceRange
        {
            AspectMask = VkImageAspectFlags.ColorBit,
            LevelCount = 1,
            LayerCount = 1,
        };

        // Команды и синхронизация: один кадр в полёте.
        _commandPool = _device.CreateCommandPool(
            new VkCommandPoolCreateInfo
            {
                QueueFamilyIndex = queueFamily,
                Flags = VkCommandPoolCreateFlags.ResetCommandBufferBit,
            },
            null
        );
        _commandBuffer = _device.AllocateCommandBuffer(
            new VkCommandBufferAllocateInfo { CommandPool = _commandPool, Level = VkCommandBufferLevel.Primary }
        );
        _imageAvailable = _device.CreateSemaphore(new VkSemaphoreCreateInfo(), null);
        _frameFence = _device.CreateFence(VkFenceCreateFlags.SignaledBit, null);

        CreateSwapchain();
        CreatePipeline();

        // Ресайз: событие приходит в Glfw.PollEvents() из главного потока — только ставим флаг.
        window.OnFramebufferSize += (_, size) =>
        {
            if (size.X > 0 && size.Y > 0)
                _swapchainDirty = true;
        };
    }

    public int Width => _extent.Width;
    public int Height => _extent.Height;

    /// <summary>Размер тайла в пикселях (делегируется сцене; меняется клавишами +/-).</summary>
    public float TileSize
    {
        get => _scene.TileSize;
        set => _scene.TileSize = Math.Clamp(value, 20f, 72f);
    }

    /// <summary>
    /// Нарисовать кадр. Вызывается каждый проход основного цикла; новый тик
    /// обновляет сцену, между тиками камера продолжает плыть плавно.
    /// </summary>
    public void Render(TickState? state, Station station)
    {
        double now = _clock.Elapsed.TotalSeconds;
        double dt = _lastFrameSeconds == 0 ? 1.0 / 60 : now - _lastFrameSeconds;
        _lastFrameSeconds = now;
        dt = Math.Clamp(dt, 0.001, 0.1);

        if (state is not null && state.Tick != _lastSceneTick)
        {
            _scene.Update(state);
            _lastSceneTick = state.Tick;
        }

        var fb = _window.FramebufferSize;
        if (fb.X <= 0 || fb.Y <= 0)
            return; // окно свёрнуто — рисовать некуда

        if (_swapchainDirty || fb.X != _fbWidth || fb.Y != _fbHeight)
        {
            try
            {
                DestroySwapchain();
                if (_surfaceLost)
                {
                    RecreateSurface();
                    _surfaceLost = false;
                }
                CreateSwapchain();
                _device.DestroyPipeline(_pipeline, null);
                CreatePipeline();
            }
            catch (VkResultError)
            {
                // Например, surface ещё не подстроилась под восстановленное из свёрнутого окно:
                // пропускаем кадр и пробуем снова в следующем.
                _swapchainDirty = true;
                return;
            }
        }

        _device.WaitForFence(_frameFence, -1);
        _device.ResetFences([_frameFence]);

        int imageIndex;
        try
        {
            var acquired = _device.AcquireNextImageKHR(
                _swapchain, 1_000_000_000, _imageAvailable, VkFence.NullHandle, out imageIndex);
            if (acquired != VkResult.Success && acquired != VkResult.SuboptimalKHR)
                return; // таймаут — семафор не сигнализирован, кадр просто пропускаем
        }
        catch (VkResultError error) when (IsSwapchainError(error))
        {
            _swapchainDirty = true;
            if (error.Result == VkResult.ErrorSurfaceLostKHR)
                _surfaceLost = true;
            return;
        }

        // Сцена собирает кадр в свой буфер; копируем его в маппнутую память GPU.
        int count = _scene.Build(_extent.Width, _extent.Height, dt);
        if (count > 0)
        {
            var target = new Span<TileVertex>((void*)_vertexAllocationInfo.PMappedData, count);
            _scene.Vertices(count).CopyTo(target);
            _allocator.FlushAllocation(_vertexAllocation, ByteSize.Zero, ByteSize.Of(target));
        }

        var image = _images[imageIndex];
        _commandBuffer.Reset();
        _commandBuffer.Begin(VkCommandBufferUsageFlags.OneTimeSubmitBit);

        TransitionImage(
            image,
            VkImageLayout.Undefined,
            VkImageLayout.ColorAttachmentOptimal,
            VkPipelineStageFlags.ColorAttachmentOutputBit,
            VkPipelineStageFlags.ColorAttachmentOutputBit,
            VkAccessFlags.None,
            VkAccessFlags.ColorAttachmentWriteBit
        );

        var colorAttachment = new VkRenderingAttachmentInfo
        {
            ImageView = _imageViews[imageIndex],
            ImageLayout = VkImageLayout.ColorAttachmentOptimal,
            LoadOp = VkAttachmentLoadOp.Clear,
            StoreOp = VkAttachmentStoreOp.Store,
            ClearValue = new VkClearColorValue { Float32 = new float4(0f, 0f, 0f, 1.0f) }, // фон вне света — чистый чёрный
        };

        _commandBuffer.BeginRendering(
            new VkRenderingInfo
            {
                RenderArea = new VkRect2D(_extent),
                LayerCount = 1,
                ColorAttachmentCount = 1,
                ColorAttachments = &colorAttachment,
            }
        );
        _commandBuffer.BindPipeline(VkPipelineBindPoint.Graphics, _pipeline);
        _commandBuffer.BindVertexBuffers(0, [_vertexBuffer], [new ByteSize64(0)]);
        if (count > 0)
            _commandBuffer.Draw(count, 1, 0, 0);
        _commandBuffer.EndRendering();

        TransitionImage(
            image,
            VkImageLayout.ColorAttachmentOptimal,
            VkImageLayout.PresentSrcKHR,
            VkPipelineStageFlags.ColorAttachmentOutputBit,
            VkPipelineStageFlags.BottomOfPipeBit,
            VkAccessFlags.ColorAttachmentWriteBit,
            VkAccessFlags.None
        );

        _commandBuffer.End();

        var signalSemaphore = _renderFinished[imageIndex];
        _queue.Submit(
            [_imageAvailable],
            [VkPipelineStageFlags.ColorAttachmentOutputBit],
            [_commandBuffer],
            [signalSemaphore],
            _frameFence
        );

        try
        {
            // Адреса берём у локальных копий: компилятор принимает &локальная, но не &поле.
            var swapchain = _swapchain;
            var presented = _queue.PresentKHR(
                new VkPresentInfoKHR
                {
                    WaitSemaphoreCount = 1,
                    WaitSemaphores = &signalSemaphore,
                    SwapchainCount = 1,
                    Swapchains = &swapchain,
                    ImageIndices = &imageIndex,
                }
            );
            if (presented == VkResult.ErrorOutOfDateKHR || presented == VkResult.SuboptimalKHR)
                _swapchainDirty = true;
        }
        catch (VkResultError error) when (IsSwapchainError(error))
        {
            // Свопчейн пересоздастся в следующем кадре вместе с семафорами.
            _swapchainDirty = true;
            if (error.Result == VkResult.ErrorSurfaceLostKHR)
                _surfaceLost = true;
        }

        // Заголовок окна — живой индикатор: FPS, размер свопчейна, тик.
        _framesSinceTitle++;
        if (now - _lastTitleSeconds >= 1.0)
        {
            _window.Title =
                $"HorizonForge — Vulkan {_extent.Width}x{_extent.Height} | {_framesSinceTitle} FPS | " +
                $"этаж {_scene.Floor} | тик {_scene.CurrentTick} | видно тайлов: {_scene.VisibleCount}";
            _framesSinceTitle = 0;
            _lastTitleSeconds = now;
        }
    }

    private static bool IsSwapchainError(VkResultError error) =>
        error.Result is VkResult.ErrorOutOfDateKHR or VkResult.SuboptimalKHR or VkResult.ErrorSurfaceLostKHR;

    /// <summary>
    /// Поверхность теряется (VK_ERROR_SURFACE_LOST_KHR) редко — например, при перезапуске
    /// драйвера. Старая уже не используется (свопчейн уничтожен), поэтому сначала убираем её.
    /// </summary>
    private void RecreateSurface()
    {
        _instance.DestroySurfaceKHR(_surface, null);
        if (Glfw.CreateWindowSurface(_instance.VkHandle, _window, out var surfaceHandle) != (int)VkResult.Success)
            throw new InvalidOperationException("Не удалось пересоздать Vulkan-поверхность окна после VK_ERROR_SURFACE_LOST_KHR.");
        _surface = new VkSurfaceKHR((nint)surfaceHandle);
    }

    private void CreateSwapchain()
    {
        var capabilities = _physicalDevice.GetSurfaceCapabilitiesKHR(_surface);

        var extent = capabilities.CurrentExtent;
        var fb = _window.FramebufferSize;
        if (extent.Width == -1 && extent.Height == -1)
        {
            extent = new VkExtent2D(
                Math.Clamp(fb.X, capabilities.MinImageExtent.Width, capabilities.MaxImageExtent.Width),
                Math.Clamp(fb.Y, capabilities.MinImageExtent.Height, capabilities.MaxImageExtent.Height)
            );
        }

        // Двойная буферизация в пределах возможностей поверхности (MaxImageCount 0 = без лимита).
        var imageCount = Math.Max(capabilities.MinImageCount, 2);
        if (capabilities.MaxImageCount > 0)
            imageCount = Math.Min(imageCount, capabilities.MaxImageCount);

        VkCompositeAlphaFlagsKHR[] alphaModes =
        [
            VkCompositeAlphaFlagsKHR.OpaqueBitKHR,
            VkCompositeAlphaFlagsKHR.PreMultipliedBitKHR,
            VkCompositeAlphaFlagsKHR.PostMultipliedBitKHR,
            VkCompositeAlphaFlagsKHR.InheritBitKHR,
        ];
        var compositeAlpha = alphaModes.First(mode => (capabilities.SupportedCompositeAlpha & mode) != 0);

        Span<VkSurfaceFormatKHR> surfaceFormats =
            stackalloc VkSurfaceFormatKHR[_physicalDevice.GetSurfaceFormatsKHR_Count(_surface)];
        _physicalDevice.GetSurfaceFormatsKHR_Write(_surface, surfaceFormats);
        if (surfaceFormats.Length == 0)
            throw new InvalidOperationException("Поверхность окна не предложила ни одного формата свопчейна.");
        var format = surfaceFormats[0].Format;

        _swapchain = _device.CreateSwapchainKHR(
            new VkSwapchainCreateInfoKHR
            {
                Surface = _surface,
                MinImageCount = imageCount,
                ImageFormat = format,
                ImageColorSpace = surfaceFormats[0].ColorSpace,
                ImageExtent = extent,
                ImageArrayLayers = 1,
                ImageUsage = VkImageUsageFlags.ColorAttachmentBit,
                ImageSharingMode = VkSharingMode.Exclusive,
                PreTransform = capabilities.CurrentTransform,
                CompositeAlpha = compositeAlpha,
                PresentMode = VkPresentModeKHR.FifoKHR,
                Clipped = true,
            },
            null
        );
        _swapchainCreated = true;

        _images = new VkImage[_device.GetSwapchainImagesKHR_Count(_swapchain)];
        _device.GetSwapchainImagesKHR_Write(_swapchain, _images);

        _imageViews = new VkImageView[_images.Length];
        for (var i = 0; i < _images.Length; i++)
        {
            _imageViews[i] = _device.CreateImageView(
                new VkImageViewCreateInfo
                {
                    Image = _images[i],
                    ViewType = VkImageViewType._2D,
                    Format = format,
                    SubresourceRange = _colorRange,
                },
                null
            );
        }

        // По семафору завершения рендера на изображение; пересоздаются вместе со свопчейном.
        _renderFinished = _images.Select(_ => _device.CreateSemaphore(new VkSemaphoreCreateInfo(), null)).ToArray();

        _extent = extent;
        _format = format;
        _fbWidth = fb.X;
        _fbHeight = fb.Y;
        _swapchainDirty = false;
    }

    private void DestroySwapchain()
    {
        _device.WaitIdle();
        foreach (var semaphore in _renderFinished)
            _device.DestroySemaphore(semaphore, null);
        foreach (var view in _imageViews)
            _device.DestroyImageView(view, null);
        if (_swapchainCreated)
            _device.DestroySwapchainKHR(_swapchain, null);
        _swapchainCreated = false;
        _renderFinished = [];
        _imageViews = [];
        _images = [];
    }

    private void CreatePipeline()
    {
        // VertexInput собирает binding/attributes из полей структуры TileVertex.
        var vertexInput = new VertexInput(1, 2).AddBindingWithAttributes<TileVertex>(0, 0, VkVertexInputRate.Vertex);
        var viewport = new VkViewport
        {
            Width = _extent.Width,
            Height = _extent.Height,
            MaxDepth = 1,
        };
        var scissor = new VkRect2D(_extent);
        var viewportState = new VkPipelineViewportStateCreateInfo
        {
            ViewportCount = 1,
            Viewports = &viewport,
            ScissorCount = 1,
            Scissors = &scissor,
        };
        var format = _format;
        var rendering = new VkPipelineRenderingCreateInfo { ColorAttachmentCount = 1, ColorAttachmentFormats = &format };

        _pipeline = _device.CreateGraphicsPipeline(
            VkPipelineCache.NullHandle,
            new VkGraphicsPipelineCreateInfo
            {
                Next = &rendering,
                StageCount = _shaderStages.Count,
                Stages = _shaderStages,
                VertexInputState = vertexInput,
                InputAssemblyState = Presets.InputAssembly.TriangleList,
                ViewportState = &viewportState,
                RasterizationState = Presets.Rasterization.Fill.CullNone,
                MultisampleState = Presets.Multisample.None,
                // Альфа-смешивание: тайлы рисуются с альфой 1 (непрозрачно), а тени, затухание
                // света и силуэты верхнего уровня — полупрозрачными квадами поверх.
                ColorBlendState = Presets.BlendState.BlendColorAlpha,
                Layout = _pipelineLayout,
            },
            null
        );
    }

    private void TransitionImage(
        VkImage image,
        VkImageLayout from,
        VkImageLayout to,
        VkPipelineStageFlags srcStage,
        VkPipelineStageFlags dstStage,
        VkAccessFlags srcAccess,
        VkAccessFlags dstAccess
    )
    {
        _commandBuffer.PipelineBarrier(
            srcStage,
            dstStage,
            VkDependencyFlags.None,
            [],
            [],
            [
                new VkImageMemoryBarrier
                {
                    SrcAccessMask = srcAccess,
                    DstAccessMask = dstAccess,
                    OldLayout = from,
                    NewLayout = to,
                    SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                    DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                    Image = image,
                    SubresourceRange = _colorRange,
                },
            ]
        );
    }

    public void Dispose()
    {
        _device.WaitIdle();

        foreach (var semaphore in _renderFinished)
            _device.DestroySemaphore(semaphore, null);
        _device.DestroySemaphore(_imageAvailable, null);
        _device.DestroyFence(_frameFence, null);
        _device.DestroyCommandPool(_commandPool, null);
        _device.DestroyPipeline(_pipeline, null);
        _device.DestroyPipelineLayout(_pipelineLayout, null);
        foreach (var view in _imageViews)
            _device.DestroyImageView(view, null);
        if (_swapchainCreated)
            _device.DestroySwapchainKHR(_swapchain, null);

        _allocator.DestroyBuffer(_vertexBuffer, _vertexAllocation);
        _device.DestroyVmaAllocator(_allocator);
        _shaderStages.Dispose();

        // Поверхность уничтожается до инстанса; окно живёт дольше рендерера — его уничтожает Program.
        _instance.DestroySurfaceKHR(_surface, null);
        _device.Dispose();
        _instance.Dispose();
    }
}
