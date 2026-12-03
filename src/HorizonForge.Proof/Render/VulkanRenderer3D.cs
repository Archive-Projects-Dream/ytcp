using System.Diagnostics;
using Brutal;
using Brutal.GlfwApi;
using Brutal.Numerics;
using Brutal.ShaderCApi;
using Brutal.Strings;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Brutal.VulkanApi.Vma;

namespace HorizonForge.Proof.Render;

/// <summary>
/// Vulkan-рендерер Spatial Proof: 3D-геометрия кадра в мировых координатах, перспектива,
/// depth buffer и два пайплайна — непрозрачный и полупрозрачный (потолки в режиме Fade,
/// стекло). Построен на паттернах рендерера клиента фазы 1 (DemoVulkan): инстанс 1.3,
/// dynamic rendering, VMA, ShaderC, свопчейн в FIFO, пересоздание на ресайзе.
/// Отличия: depth-attachment, push constant c viewProj и два draw call на кадр.
/// </summary>
public sealed unsafe class VulkanRenderer3D : IDisposable
{
    private const int MaxVertices = FrameGeometry.MaxVertices * 2;

    private static readonly byte[] VertexGlsl = """
        #version 450

        layout(location = 0) in vec3 inPosition;
        layout(location = 1) in vec3 inNormal;
        layout(location = 2) in vec4 inColor;

        layout(push_constant) uniform Frame
        {
            mat4 viewProjection;
        } frame;

        layout(location = 0) out vec3 vNormal;
        layout(location = 1) out vec4 vColor;

        void main()
        {
            // Матрица приходит строково-мажорной (row-major) из C#, а GLSL mat4 —
            // колоночно-мажорная, поэтому умножаем вектор СЛЕВА: v * M == M * v.
            gl_Position = vec4(inPosition, 1.0) * frame.viewProjection;
            vNormal = inNormal;
            vColor = inColor;
        }
        """u8.ToArray();

    private static readonly byte[] FragmentGlsl = """
        #version 450

        layout(location = 0) in vec3 vNormal;
        layout(location = 1) in vec4 vColor;
        layout(location = 0) out vec4 outColor;

        void main()
        {
            // Одна направленная «лампа» станции + слабый заполняющий свет.
            vec3 light = normalize(vec3(0.30, 0.85, 0.42));
            float diffuse = max(dot(normalize(vNormal), light), 0.0);
            vec3 rgb = vColor.rgb * (0.32 + 0.68 * diffuse);
            outColor = vec4(rgb, vColor.a);
        }
        """u8.ToArray();

    private readonly GlfwWindow _window;
    private readonly SceneView _view;
    private readonly CameraRig _camera;

    private readonly Instance _instance;
    private VkSurfaceKHR _surface;
    private bool _surfaceLost;
    private readonly PhysicalDevice _physicalDevice;
    private readonly DeviceEx _device;
    private readonly Queue _queue;

    private readonly VmaAllocator _allocator;
    private readonly VkBuffer _vertexBuffer;
    private readonly VmaAllocation _vertexAllocation;
    private readonly VmaAllocationInfo _vertexAllocationInfo;

    private readonly ShaderStages _shaderStages;
    private readonly VkPipelineLayout _pipelineLayout;
    private readonly VkImageSubresourceRange _colorRange;
    private readonly VkImageSubresourceRange _depthRange;

    private VkPipeline _opaquePipeline;
    private VkPipeline _translucentPipeline;
    private bool _swapchainCreated;
    private VkSwapchainKHR _swapchain;
    private VkImage[] _images = [];
    private VkImageView[] _imageViews = [];
    private VkSemaphore[] _renderFinished = [];
    private VkExtent2D _extent;
    private VkFormat _format;
    private VkFormat _depthFormat;
    private bool _swapchainDirty;
    private int _fbWidth;
    private int _fbHeight;

    private VkImage _depthImage;
    private VkImageView _depthView;
    private VmaAllocation _depthAllocation;

    private readonly VkCommandPool _commandPool;
    private readonly CommandBuffer _commandBuffer;
    private readonly VkSemaphore _imageAvailable;
    private readonly VkFence _frameFence;

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _lastFrameSeconds;
    private int _framesSinceTitle;
    private double _lastTitleSeconds;

    public VulkanRenderer3D(GlfwWindow window, SceneView view, CameraRig camera)
    {
        _window = window;
        _view = view;
        _camera = camera;

        // Подгружаем Brutal-лоадер Vulkan до создания инстанса (паттерн DemoVulkan).
        _ = Vulkan.GetInstanceProcAddr;

        if (!Glfw.VulkanSupported())
            throw new InvalidOperationException(
                "GLFW не нашёл Vulkan-загрузчик. Обнови драйвер (на Windows он приносит " +
                "Vulkan runtime) или установи Vulkan runtime вручную.");

        var instanceExtensions = new HashSet<string>();
        VulkanHelpers.AddPlatformRequiredExtensions(instanceExtensions);
        var glfwExtensions = Glfw.GetRequiredInstanceExtensions(out var glfwExtensionCount);
        for (var i = 0; i < glfwExtensionCount; i++)
            instanceExtensions.Add(Utf8.GetString(glfwExtensions[i]));

        var layers = new HashSet<string>();
        if (Environment.GetEnvironmentVariable("HF_VKVALIDATION") == "1" && VulkanHelpers.Validation.IsSupported)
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
            throw new InvalidOperationException("Не удалось создать Vulkan-поверхность окна.");
        _surface = new VkSurfaceKHR((nint)surfaceHandle);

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
            throw new InvalidOperationException("Нет Vulkan-устройства с очередью рисования и показа в окно.");

        _physicalDevice = physicalDevice;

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

        _allocator = _device.CreateVmaAllocator(
            new VmaAllocatorCreateInfo
            {
                Instance = _instance,
                PhysicalDevice = physicalDevice,
                Device = _device,
                VulkanApiVersion = (uint)VulkanHelpers.Api.VERSION_1_3,
            }
        );

        var vertexBufferSize = ByteSize.Of(sizeof(V3) * MaxVertices);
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

        var pushRange = new VkPushConstantRange
        {
            StageFlags = VkShaderStageFlags.VertexBit,
            Offset = (ByteSize32)0,
            Size = (ByteSize32)64, // mat4 viewProjection
        };
        _pipelineLayout = _device.CreatePipelineLayout([], [pushRange], null);

        _colorRange = new VkImageSubresourceRange
        {
            AspectMask = VkImageAspectFlags.ColorBit,
            LevelCount = 1,
            LayerCount = 1,
        };
        _depthRange = new VkImageSubresourceRange
        {
            AspectMask = VkImageAspectFlags.DepthBit,
            LevelCount = 1,
            LayerCount = 1,
        };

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
        CreateDepthResources();
        CreatePipelines();

        window.OnFramebufferSize += (_, size) =>
        {
            if (size.X > 0 && size.Y > 0)
                _swapchainDirty = true;
        };
    }

    public int Width => _extent.Width;

    public int Height => _extent.Height;

    /// <summary>Нарисовать кадр: viewProj из камеры, геометрия из SceneView.</summary>
    public void Render()
    {
        double now = _clock.Elapsed.TotalSeconds;
        double dt = _lastFrameSeconds == 0 ? 1.0 / 60 : now - _lastFrameSeconds;
        _lastFrameSeconds = now;
        dt = Math.Clamp(dt, 0.001, 0.1);

        var fb = _window.FramebufferSize;
        if (fb.X <= 0 || fb.Y <= 0)
            return;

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
                CreateDepthResources();
                _device.DestroyPipeline(_opaquePipeline, null);
                _device.DestroyPipeline(_translucentPipeline, null);
                CreatePipelines();
            }
            catch (VkResultError)
            {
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
                return;
        }
        catch (VkResultError error) when (IsSwapchainError(error))
        {
            _swapchainDirty = true;
            if (error.Result == VkResult.ErrorSurfaceLostKHR)
                _surfaceLost = true;
            return;
        }

        var frame = _view.Frame;
        var opaqueCount = frame.OpaqueCount;
        var translucentCount = frame.TranslucentCount;
        var totalCount = opaqueCount + translucentCount;
        if (totalCount > 0)
        {
            var target = new Span<V3>((void*)_vertexAllocationInfo.PMappedData, totalCount);
            frame.Opaque.CopyTo(target[..opaqueCount]);
            frame.Translucent.CopyTo(target[opaqueCount..]);
            _allocator.FlushAllocation(_vertexAllocation, ByteSize.Zero, ByteSize.Of(target));
        }

        var viewProjection =
            Math3.PerspectiveVulkan(60f * MathF.PI / 180f, _extent.Width / (float)_extent.Height, 0.1f, 200f)
            * Math3.LookAt(_camera.Eye, _camera.Target, _camera.Up);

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
            VkAccessFlags.ColorAttachmentWriteBit,
            _colorRange
        );
        // Глубина: Undefined → DepthAttachmentOptimal каждый кадр (LoadOp = Clear,
        // старое содержимое не нужно).
        TransitionImage(
            _depthImage,
            VkImageLayout.Undefined,
            VkImageLayout.DepthAttachmentOptimal,
            VkPipelineStageFlags.EarlyFragmentTestsBit | VkPipelineStageFlags.LateFragmentTestsBit,
            VkPipelineStageFlags.EarlyFragmentTestsBit | VkPipelineStageFlags.LateFragmentTestsBit,
            VkAccessFlags.None,
            VkAccessFlags.DepthStencilAttachmentReadBit | VkAccessFlags.DepthStencilAttachmentWriteBit,
            _depthRange
        );

        var colorAttachment = new VkRenderingAttachmentInfo
        {
            ImageView = _imageViews[imageIndex],
            ImageLayout = VkImageLayout.ColorAttachmentOptimal,
            LoadOp = VkAttachmentLoadOp.Clear,
            StoreOp = VkAttachmentStoreOp.Store,
            ClearValue = new VkClearValue { Color = new VkClearColorValue { Float32 = new float4(0f, 0f, 0f, 1f) } },
        };
        var depthAttachment = new VkRenderingAttachmentInfo
        {
            ImageView = _depthView,
            ImageLayout = VkImageLayout.DepthAttachmentOptimal,
            LoadOp = VkAttachmentLoadOp.Clear,
            StoreOp = VkAttachmentStoreOp.DontCare,
            ClearValue = new VkClearValue { DepthStencil = new VkClearDepthStencilValue { Depth = 1f } },
        };

        _commandBuffer.BeginRendering(
            new VkRenderingInfo
            {
                RenderArea = new VkRect2D(_extent),
                LayerCount = 1,
                ColorAttachmentCount = 1,
                ColorAttachments = &colorAttachment,
                DepthAttachment = &depthAttachment,
            }
        );

        _commandBuffer.BindVertexBuffers(0, [_vertexBuffer], [new ByteSize64(0)]);

        if (opaqueCount > 0)
        {
            _commandBuffer.BindPipeline(VkPipelineBindPoint.Graphics, _opaquePipeline);
            _commandBuffer.PushConstants(_pipelineLayout, VkShaderStageFlags.VertexBit, ByteSize.Zero, viewProjection);
            _commandBuffer.Draw(opaqueCount, 1, 0, 0);
        }
        if (translucentCount > 0)
        {
            _commandBuffer.BindPipeline(VkPipelineBindPoint.Graphics, _translucentPipeline);
            _commandBuffer.PushConstants(_pipelineLayout, VkShaderStageFlags.VertexBit, ByteSize.Zero, viewProjection);
            _commandBuffer.Draw(translucentCount, 1, opaqueCount, 0);
        }
        _commandBuffer.EndRendering();

        TransitionImage(
            image,
            VkImageLayout.ColorAttachmentOptimal,
            VkImageLayout.PresentSrcKHR,
            VkPipelineStageFlags.ColorAttachmentOutputBit,
            VkPipelineStageFlags.BottomOfPipeBit,
            VkAccessFlags.ColorAttachmentWriteBit,
            VkAccessFlags.None,
            _colorRange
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
            _swapchainDirty = true;
            if (error.Result == VkResult.ErrorSurfaceLostKHR)
                _surfaceLost = true;
        }

        _framesSinceTitle++;
        if (now - _lastTitleSeconds >= 1.0)
        {
            _window.Title = $"HorizonForge Spatial Proof — {_extent.Width}x{_extent.Height} | {_framesSinceTitle} FPS";
            _framesSinceTitle = 0;
            _lastTitleSeconds = now;
        }
    }

    private static bool IsSwapchainError(VkResultError error) =>
        error.Result is VkResult.ErrorOutOfDateKHR or VkResult.SuboptimalKHR or VkResult.ErrorSurfaceLostKHR;

    private void RecreateSurface()
    {
        _instance.DestroySurfaceKHR(_surface, null);
        if (Glfw.CreateWindowSurface(_instance.VkHandle, _window, out var surfaceHandle) != (int)VkResult.Success)
            throw new InvalidOperationException("Не удалось пересоздать Vulkan-поверхность окна.");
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
            throw new InvalidOperationException("Поверхность окна не предложила ни одного формата.");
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

        _renderFinished = _images.Select(_ => _device.CreateSemaphore(new VkSemaphoreCreateInfo(), null)).ToArray();

        _extent = extent;
        _format = format;
        _fbWidth = fb.X;
        _fbHeight = fb.Y;
        _swapchainDirty = false;
    }

    private void CreateDepthResources()
    {
        _depthFormat = _physicalDevice.FindSupportedFormat(
            [VkFormat.D32SFloat, VkFormat.D32SFloatS8UInt, VkFormat.D24UNormS8UInt],
            VkImageTiling.Optimal,
            VkFormatFeatureFlags.DepthStencilAttachmentBit
        );
        if (_depthFormat == VkFormat.Undefined)
            throw new InvalidOperationException("Устройство не поддерживает ни одного формата глубины.");

        var result = _allocator.CreateImage(
            new VkImageCreateInfo
            {
                ImageType = VkImageType._2D,
                Format = _depthFormat,
                Extent = new VkExtent3D { Width = _extent.Width, Height = _extent.Height, Depth = 1 },
                MipLevels = 1,
                ArrayLayers = 1,
                Samples = VkSampleCountFlags._1Bit,
                Tiling = VkImageTiling.Optimal,
                Usage = VkImageUsageFlags.DepthStencilAttachmentBit,
                SharingMode = VkSharingMode.Exclusive,
                InitialLayout = VkImageLayout.Undefined,
            },
            new VmaAllocationCreateInfo { Usage = VmaMemoryUsage.Auto },
            out _depthImage,
            out _depthAllocation,
            out _
        );
        if (result != VkResult.Success)
            throw new InvalidOperationException($"VMA не выделила depth-изображение: {result}.");

        _depthView = _device.CreateImageView(
            new VkImageViewCreateInfo
            {
                Image = _depthImage,
                ViewType = VkImageViewType._2D,
                Format = _depthFormat,
                SubresourceRange = _depthRange,
            },
            null
        );
    }

    private void DestroySwapchain()
    {
        _device.WaitIdle();
        foreach (var semaphore in _renderFinished)
            _device.DestroySemaphore(semaphore, null);
        foreach (var view in _imageViews)
            _device.DestroyImageView(view, null);
        if (_depthView.VkHandle != 0)
            _device.DestroyImageView(_depthView, null);
        if (_depthImage.VkHandle != 0)
            _allocator.DestroyImage(_depthImage, _depthAllocation);
        _depthImage = default;
        _depthView = default;
        _depthAllocation = default;
        if (_swapchainCreated)
            _device.DestroySwapchainKHR(_swapchain, null);
        _swapchainCreated = false;
        _renderFinished = [];
        _imageViews = [];
        _images = [];
    }

    private void CreatePipelines()
    {
        var vertexInput = new VertexInput(1, 3)
            .AddBindingWithAttributes<V3>(0, 0, VkVertexInputRate.Vertex);
        var colorFormat = _format;
        var depthFormat = _depthFormat;
        var rendering = new VkPipelineRenderingCreateInfo
        {
            ColorAttachmentCount = 1,
            ColorAttachmentFormats = &colorFormat,
            DepthAttachmentFormat = depthFormat,
        };

        _opaquePipeline = CreatePipeline(rendering, vertexInput, translucent: false);
        _translucentPipeline = CreatePipeline(rendering, vertexInput, translucent: true);
    }

    /// <summary>Пайплайн кадра. Отдельный метод (не лямбда): локальные rendering/viewportState нельзя адресовать в замыкании.</summary>
    private VkPipeline CreatePipeline(
        VkPipelineRenderingCreateInfo rendering,
        VertexInput vertexInput,
        bool translucent
    )
    {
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

        return _device.CreateGraphicsPipeline(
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
                DepthStencilState = translucent
                    ? Presets.DepthStencil.DepthTestNoWrite
                    : Presets.DepthStencil.DepthTestWrite,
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
        VkAccessFlags dstAccess,
        VkImageSubresourceRange range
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
                    SubresourceRange = range,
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
        _device.DestroyPipeline(_opaquePipeline, null);
        _device.DestroyPipeline(_translucentPipeline, null);
        _device.DestroyPipelineLayout(_pipelineLayout, null);
        foreach (var view in _imageViews)
            _device.DestroyImageView(view, null);
        if (_depthView.VkHandle != 0)
            _device.DestroyImageView(_depthView, null);
        if (_depthImage.VkHandle != 0)
            _allocator.DestroyImage(_depthImage, _depthAllocation);
        if (_swapchainCreated)
            _device.DestroySwapchainKHR(_swapchain, null);

        _allocator.DestroyBuffer(_vertexBuffer, _vertexAllocation);
        _device.DestroyVmaAllocator(_allocator);
        _shaderStages.Dispose();

        _instance.DestroySurfaceKHR(_surface, null);
        _device.Dispose();
        _instance.Dispose();
    }
}
