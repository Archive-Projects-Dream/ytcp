using Brutal.JoltApi;
using Brutal.Numerics;

namespace HorizonForge.Proof;

/// <summary>
/// Greybox-сцена Spatial Proof (GDD §19): два герметичных помещения разной высоты,
/// соединённые дверным проёмом, стеклянная (немагнитная) вставка в южной стене и
/// физические ящики. Вся геометрия — статические боксы Jolt; материал поверхности
/// (магнитный/нет) хранится в userData тела (индекс плиты + 1, 0 — не плита сцены).
///
/// Помещение A: x ∈ [-5, 5], z ∈ [-4, 4], высота 3 м.
/// Помещение B: x ∈ [5.3, 13.3], высота 5 м. Разделитель с дверью 1.6×2.2 м.
/// </summary>
public sealed class ProofScene : IDisposable
{
    public const ushort StaticLayer = 0;
    public const ushort MovingLayer = 1;
    public const float WallThickness = 0.3f;

    /// <summary>Плита сцены: бокс в мировых координатах + материал и цвет greybox.</summary>
    public readonly record struct SlabSpec(
        float3 Center,
        float3 Half,
        float3 Color,
        bool Magnetic,
        bool Translucent
    );

    /// <summary>Динамический предмет: бокс Jolt + параметры отрисовки.</summary>
    public sealed class Item
    {
        public required uint Body;
        public required float3 Half;
        public required float3 Color;
    }

    // Типы Jolt в этих биндингах — структуры, поэтому поля без nullable-аннотаций;
    // корректность обращения отслеживает флаг _created. Таблицы слоёв объявлены
    // раньше физической системы и уничтожаются позже неё: PhysicsSystem держит
    // на них нативные указатели (паттерн порядка using в DemoJolt).
    private TempAllocatorImpl _tempAllocator;
    private JobSystemThreadPool _jobs;
    private BroadPhaseLayerInterfaceTable _broadPhaseLayers;
    private ObjectLayerPairFilterTable _pairFilter;
    private ObjectVsBroadPhaseLayerFilterTable _broadPhaseFilter;
    private PhysicsSystem _physics;
    private BodyInterface _bodies;
    private bool _created;

    /// <summary>Плиты сцены в порядке создания тел; индекс+1 пишется в userData тела.</summary>
    public readonly List<SlabSpec> Slabs = [];

    public readonly List<Item> Items = [];

    /// <summary>Мировая гравитация включена (клавиша G переключает; для проверки невесомости).</summary>
    public bool GravityOn { get; private set; } = true;

    public PhysicsSystem Physics =>
        _created ? _physics : throw new ObjectDisposedException(nameof(ProofScene));

    public BodyInterface Bodies =>
        _created ? _bodies : throw new ObjectDisposedException(nameof(ProofScene));

    public TempAllocatorImpl Allocator =>
        _created ? _tempAllocator : throw new ObjectDisposedException(nameof(ProofScene));

    public ProofScene()
    {
        // Jolt: аллокатор, слои коллизий и система — паттерн DemoJolt из репозитория BRUTAL.
        _tempAllocator = TempAllocatorImpl.Create(10 * 1024 * 1024);
        _jobs = JobSystemThreadPool.Create(2048, 8, -1);

        _broadPhaseLayers = BroadPhaseLayerInterfaceTable.Create(2, 2);
        _broadPhaseLayers.MapObjectToBroadPhaseLayer(StaticLayer, 0);
        _broadPhaseLayers.MapObjectToBroadPhaseLayer(MovingLayer, 1);

        _pairFilter = ObjectLayerPairFilterTable.Create(2);
        _pairFilter.EnableCollision(StaticLayer, MovingLayer);
        _pairFilter.EnableCollision(MovingLayer, MovingLayer);

        _broadPhaseFilter = ObjectVsBroadPhaseLayerFilterTable.Create(
            _broadPhaseLayers,
            2,
            _pairFilter,
            2
        );

        _physics = PhysicsSystem.Create();
        _physics.Init(1024, 0, 1024, 1024, _broadPhaseLayers, _broadPhaseFilter, _pairFilter);
        _bodies = _physics.GetBodyInterface();

        BuildScene();
        _physics.SetGravity(new float3(0, -9.81f, 0));
        _created = true;
    }

    private void BuildScene()
    {
        // Палитра greybox — тёмная промышленная сталь по референсу (арт-пасс f7d5851),
        /// чистый чёрный космос снаружи рисует очистка кадра.
        var floorColor = new float3(0.16f, 0.18f, 0.20f);
        var wallColor = new float3(0.24f, 0.27f, 0.30f);
        var ceilingColor = new float3(0.30f, 0.33f, 0.36f);
        var glassColor = new float3(0.35f, 0.72f, 0.75f);
        const float t = WallThickness;

        // Пол: единая плита под обоими помещениями, y ∈ [-t, 0].
        AddSlab(new float3((13.6f - 5.3f) / 2f, -t / 2f, 0), new float3((13.6f + 5.3f) / 2f, t / 2f, 4.3f), floorColor, true, false);

        // Потолок помещения A: y ∈ [3, 3+t], над x ∈ [-5.3, 5.3].
        AddSlab(new float3(0, 3f + t / 2f, 0), new float3(5.3f, t / 2f, 4.3f), ceilingColor, true, false);

        // Потолок помещения B: y ∈ [5, 5+t], над x ∈ [5.3, 13.6].
        AddSlab(new float3((5.3f + 13.6f) / 2f, 5f + t / 2f, 0), new float3((13.6f - 5.3f) / 2f, t / 2f, 4.3f), ceilingColor, true, false);

        // Западная стена A.
        AddSlab(new float3(-5f - t / 2f, 1.5f, 0), new float3(t / 2f, 1.5f, 4.3f), wallColor, true, false);

        // Северная стена A (z = 4..4.3), x от -5.3 до 5.3.
        AddSlab(new float3(0, 1.5f, 4f + t / 2f), new float3(5.3f, 1.5f, t / 2f), wallColor, true, false);

        // Южная стена A (z = -4.3..-4) со стеклянной вставкой: стекло x ∈ [-3, 3], y ∈ [0, 2.6]
        // (стекло до самого пола — иначе капсула касается стального простенка раньше стекла).
        AddSlab(new float3(-4.15f, 1.5f, -4f - t / 2f), new float3(1.15f, 1.5f, t / 2f), wallColor, true, false); // западный простенок
        AddSlab(new float3(4.15f, 1.5f, -4f - t / 2f), new float3(1.15f, 1.5f, t / 2f), wallColor, true, false); // восточный простенок
        AddSlab(new float3(0, 2.8f, -4f - t / 2f), new float3(3f, 0.2f, t / 2f), wallColor, true, false); // над стеклом
        AddSlab(new float3(0, 1.3f, -4f - t / 2f), new float3(3f, 1.3f, 0.05f), glassColor, false, true); // стекло: НЕ магнитное, прозрачное, от пола

        // Разделитель A|B: x ∈ [5, 5.3], высота 5 м, дверь z ∈ [-0.8, 0.8] × y ∈ [0, 2.2].
        AddSlab(new float3(5f + t / 2f, 2.5f, -2.475f), new float3(t / 2f, 2.5f, 1.675f), wallColor, true, false); // юг от двери
        AddSlab(new float3(5f + t / 2f, 2.5f, 2.475f), new float3(t / 2f, 2.5f, 1.675f), wallColor, true, false); // север от двери
        AddSlab(new float3(5f + t / 2f, 3.6f, 0), new float3(t / 2f, 1.4f, 0.8f), wallColor, true, false); // перемычка над дверью

        // Стены помещения B: восток, север, юг — высота 5 м.
        AddSlab(new float3(13.3f + t / 2f, 2.5f, 0), new float3(t / 2f, 2.5f, 4.3f), wallColor, true, false);
        AddSlab(new float3((5.3f + 13.6f) / 2f, 2.5f, 4f + t / 2f), new float3((13.6f - 5.3f) / 2f, 2.5f, t / 2f), wallColor, true, false);
        AddSlab(new float3((5.3f + 13.6f) / 2f, 2.5f, -4f - t / 2f), new float3((13.6f - 5.3f) / 2f, 2.5f, t / 2f), wallColor, true, false);

        // Динамические ящики: часть на полу A, часть на полу B — для проверки того,
        // что предметы падают по полю, а не держатся ботинками (B-08/B-09).
        AddItem(new float3(-3f, 0.8f, -2f), new float3(0.3f), new float3(0.42f, 0.31f, 0.19f));
        AddItem(new float3(-2.2f, 0.6f, -1.4f), new float3(0.25f, 0.25f, 0.25f), new float3(0.35f, 0.35f, 0.40f));
        AddItem(new float3(-3.1f, 0.55f, 1.8f), new float3(0.28f), new float3(0.42f, 0.31f, 0.19f));
        AddItem(new float3(2.2f, 0.65f, 2.4f), new float3(0.3f, 0.25f, 0.28f), new float3(0.35f, 0.35f, 0.40f));
        AddItem(new float3(-4.2f, 0.5f, 0.5f), new float3(0.24f), new float3(0.42f, 0.31f, 0.19f));
        AddItem(new float3(8.5f, 0.7f, -1.5f), new float3(0.3f), new float3(0.42f, 0.31f, 0.19f));
        AddItem(new float3(11.5f, 0.6f, 2.0f), new float3(0.28f), new float3(0.35f, 0.35f, 0.40f));
        AddItem(new float3(6.5f, 0.5f, 2.8f), new float3(0.22f), new float3(0.42f, 0.31f, 0.19f));
    }

    private void AddSlab(float3 center, float3 half, float3 color, bool magnetic, bool translucent)
    {
        if (half.X <= 0 || half.Y <= 0 || half.Z <= 0)
            throw new ArgumentException($"Плита с неположительными полуосями: half=({half.X},{half.Y},{half.Z})");
        var index = Slabs.Count;
        Slabs.Add(new SlabSpec(center, half, color, magnetic, translucent));
        using var shape = BoxShapeSettings.Create(half, 0.05f, default);
        using var settings = BodyCreationSettings.Create(
            shape,
            center,
            floatQuat.Identity,
            MotionType.Static,
            StaticLayer
        );
        // userData = индекс плиты + 1: 0 оставляем «не плите сцены» (например, предметам).
        settings.SetUserData((ulong)(index + 1));
        _bodies.CreateAndAddBody(settings, Activation.DontActivate);
    }

    private void AddItem(float3 position, float3 half, float3 color)
    {
        using var shape = BoxShapeSettings.Create(half, 0.05f, default);
        using var settings = BodyCreationSettings.Create(
            shape,
            position,
            floatQuat.Identity,
            MotionType.Dynamic,
            MovingLayer
        );
        var body = _bodies.CreateAndAddBody(settings, Activation.Activate);
        Items.Add(new Item { Body = body, Half = half, Color = color });
    }

    /// <summary>Материал плиты по идентификатору тела контакта; не плита сцены — не магнитный.</summary>
    public bool IsMagneticBody(uint bodyId)
    {
        if (bodyId == 0 || !_created)
            return false;
        var userData = _bodies.GetUserData(bodyId);
        if (userData == 0 || userData > (ulong)Slabs.Count)
            return false;
        return Slabs[(int)userData - 1].Magnetic;
    }

    public void SetGravity(bool on)
    {
        GravityOn = on;
        _physics.SetGravity(on ? new float3(0, -9.81f, 0) : new float3(0, 0, 0));
    }

    public void Step(float dt) => _physics.Update(dt, 1, _tempAllocator, _jobs);

    public void GetItemPose(Item item, out float3 position, out floatQuat rotation) =>
        _bodies.GetPositionAndRotation(item.Body, out position, out rotation);

    public void Dispose()
    {
        if (!_created)
            return;
        _created = false;
        foreach (var item in Items)
        {
            _bodies.RemoveBody(item.Body);
            _bodies.DestroyBody(item.Body);
        }
        // Порядок уничтожения — строго обратный созданию: физическая система раньше
        // таблиц слоёв, на которые она указывает.
        _physics.Dispose();
        _broadPhaseFilter.Dispose();
        _pairFilter.Dispose();
        _broadPhaseLayers.Dispose();
        _jobs.Dispose();
        _tempAllocator.Dispose();
    }
}
