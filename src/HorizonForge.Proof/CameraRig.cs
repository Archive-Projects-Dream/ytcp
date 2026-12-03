using Brutal.Numerics;

namespace HorizonForge.Proof;

/// <summary>Режим показа потолочных плит между камерой и персонажем (TDD §7.1, B-11).</summary>
public enum OcclusionMode
{
    /// <summary>Плиты рисуются полупрозрачными — видно и план, и персонажа.</summary>
    Fade,

    /// <summary>Заслоняющие потолочные плиты не рисуются.</summary>
    Hide,

    /// <summary>Все плиты непрозрачны.</summary>
    Opaque,
}

/// <summary>
/// Камера Spatial Proof: вид от третьего лица (прямое решение пользователя
/// 2026-12-03, развивает A-03/T-07): глаз позади персонажа на настраиваемых
/// наклоне и дистанции, орбита вокруг персонажа мышью (удержание ПКМ + движение)
/// или клавишами, зум колесом. Цель плавно следует за персонажем, а луч
/// «цель → глаз» упирается в плиты сцены (аналитический ray-box по AABB плит),
/// чтобы камера не уходила ни в «космос» за стенами (вопрос 22 журнала), ни
/// сквозь геометрию. Верх камеры — мировой (доля следования за персонажем
/// B-11 остаётся вынесенной константой); заслоняющие потолочные плиты между
/// камерой и персонажем затемняются или скрываются (SceneView, OcclusionMode).
/// </summary>
public sealed class CameraRig
{
    private const float MinPitch = 4f * MathF.PI / 180f;
    private const float MaxPitch = 78f * MathF.PI / 180f;
    private const float MinDistance = 1.6f;
    private const float MaxDistance = 12f;

    /// <summary>Наклон по умолчанию: глаз чуть выше головы персонажа, персонаж читается в кадре.
    /// Подобран так, чтобы в комнате A (высота 3 м) дефолтная камера не упиралась в потолок.</summary>
    public const float DefaultPitch = 15f * MathF.PI / 180f;

    public const float DefaultDistance = 3.5f;

    /// <summary>Отступ глаза от плиты, перед которой остановился луч коллизии.</summary>
    private const float CollisionMargin = 0.18f;

    /// <summary>Минимальная дистанция при коллизии: глаз не втыкается в голову.</summary>
    private const float CollisionMinDistance = 0.45f;

    /// <summary>
    /// Степень поворота камеры вслед за локальным верхом персонажа (B-11, ОТКРЫТО):
    /// 0 — мировой верх, 1 — полная инверсия. Вынесено константой для экспериментов.
    /// </summary>
    private const float UpFollowFactor = 0f;

    /// <summary>Скорость сглаженного следования цели за персонажем (экспоненциальное, 1/с).</summary>
    private const float FollowRate = 14f;

    /// <summary>Скачок цели больше этого — мгновенный перенос (рестарт, телепорт).</summary>
    private const float FollowSnapDistance = 4f;

    /// <summary>Орбитальный угол камеры вокруг персонажа, рад: + поворачивает вид влево (на запад), — вправо (на восток).</summary>
    private float _yaw; // старт: вид на север — камера за спиной персонажа (стартует лицом на север)
    private float _pitch = DefaultPitch;
    private float _distance = DefaultDistance;
    private float3 _followTarget = new(0, 0.9f, 2.0f);
    private bool _followInitialized;

    public OcclusionMode Occlusion { get; private set; } = OcclusionMode.Fade;

    public float3 Up { get; private set; } = new(0, 1, 0);

    public float3 Eye { get; private set; }

    public float3 Target { get; private set; }

    /// <summary>Орбитальный угол камеры вокруг персонажа, рад (для тестов и отладки).</summary>
    public float Yaw => _yaw;
    /// <summary>Наклон камеры над горизонтом, рад (для тестов и отладки).</summary>
    public float Pitch => _pitch;

    /// <summary>Дистанция глаз–цель без коллизии, м (для тестов и отладки).</summary>
    public float Distance => _distance;

    /// <summary>Орбита на угол direction &gt; 0 — вид вправо (на восток), &lt; 0 — влево.</summary>
    public void Rotate(int direction) => _yaw -= direction * 2.4f;

    public void Zoom(float scroll) =>
        _distance = Math.Clamp(_distance - scroll * 0.6f, MinDistance, MaxDistance);

    /// <summary>
    /// Орбита мышью при удержании ПКМ (как в играх от третьего лица): dx &gt; 0 —
    /// вид поворачивается вправо (на восток), dy &gt; 0 — глаз поднимается выше
    /// (взгляд сверху вниз). sensitivity — рад на пиксель; при invertY
    /// вертикаль меняет знак.
    /// </summary>
    public void AddMouseDelta(float dx, float dy, float sensitivity, bool invertY)
    {
        _yaw -= dx * sensitivity;
        var dySign = invertY ? -1f : 1f;
        _pitch = Math.Clamp(_pitch + dy * sensitivity * dySign, MinPitch, MaxPitch);
    }

    public void CycleOcclusion() =>
        Occlusion = Occlusion switch
        {
            OcclusionMode.Fade => OcclusionMode.Hide,
            OcclusionMode.Hide => OcclusionMode.Opaque,
            _ => OcclusionMode.Fade,
        };

    /// <summary>
    /// Обновить камеру по позиции персонажа и его локальному верху; dt — кадр.
    /// scene — плиты для коллизии луча «цель → глаз» (null — без коллизии).
    /// rotateLeft/rotateRight — клавиши орбиты, нажатые в этом кадре.
    /// </summary>
    public void Update(
        float dt,
        float3 anchor,
        float3 characterUp,
        bool rotateLeft,
        bool rotateRight,
        ProofScene? scene = null
    )
    {
        // Верх камеры: мировой верх с настраиваемой долей следования за персонажем (B-11).
        var rate = 1f - MathF.Exp(-7f * Math.Clamp(dt, 0.001f, 0.1f));
        var followed = Math3.SlerpDirection(new float3(0, 1, 0), characterUp, UpFollowFactor);
        Up = Math3.SlerpDirection(Up, followed, rate);

        if (rotateLeft)
            _yaw += 2.2f * Math.Clamp(dt, 0f, 0.1f); // Q: вид влево (на запад)
        if (rotateRight)
            _yaw -= 2.2f * Math.Clamp(dt, 0f, 0.1f); // E: вид вправо (на восток)

        // Стабильная база «вперёд»: проекция мирового -Z на плоскость ⊥ Up,
        // повёрнутая на угол орбиты вокруг Up.
        var reference = new float3(0, 0, -1);
        if (Math3.NearlyParallel(reference, Up))
            reference = new float3(1, 0, 0);
        var flatForward = reference - Up * Math3.Dot(reference, Up);
        flatForward = Math3.Norm(flatForward);
        var forward = Math3.RotateAroundAxis(flatForward, Up, _yaw);

        // Базис движения игрока — относительно камеры (README: «WASD — движение
        // относительно камеры»): «вперёд» — горизонтальное направление взгляда
        // камеры (с орбитой), «вправо» — от него.
        MoveForward = forward;
        MoveRight = Math3.Norm(Math3.Cross(MoveForward, Up));

        // Цель — голова персонажа по его ЛОКАЛЬНОМУ верху: на потолке/стене
        // голова обращена в комнату, а не внутрь плиты (иначе луч коллизии
        // «цель → глаз» начинается уже в геометрии и камера липнет к затылку).
        // Следует за персонажем с лёгким экспоненциальным лагом.
        var head = anchor + characterUp * 0.9f;
        if (!_followInitialized || (head - _followTarget).Length() > FollowSnapDistance)
        {
            _followTarget = head;
            _followInitialized = true;
        }
        else
            _followTarget += (head - _followTarget) * (1f - MathF.Exp(-FollowRate * Math.Clamp(dt, 0.001f, 0.1f)));
        Target = _followTarget;

        // Желаемый глаз: позади цели по орбите, выше на наклон.
        var horizontal = MathF.Cos(_pitch) * _distance;
        var vertical = MathF.Sin(_pitch) * _distance;
        var desired = _followTarget - forward * horizontal + Up * vertical;

        // Коллизия: луч «цель → глаз» не проходит сквозь плиты сцены —
        // дистанция урезается до ближайшего пересечения с запасом.
        var offset = desired - _followTarget;
        var length = offset.Length();
        var allowed = length;
        if (scene is not null && length > 1e-4f)
        {
            var direction = offset * (1f / length);
            var blocked = length;
            foreach (var slab in scene.Slabs)
            {
                if (Math3.RayBoxDistance(_followTarget, direction, slab.Center, slab.Half, out var hit)
                    && hit < blocked)
                    blocked = hit;
            }
            if (blocked < length) // было пересечение — не урезаем дистанцию без нужды
                allowed = MathF.Max(blocked - CollisionMargin, CollisionMinDistance);
        }

        Eye = _followTarget + (length > 1e-4f ? Math3.Norm(offset) * allowed : new float3(0, 0, 0));
    }

    /// <summary>Куда движется W: направление взгляда камеры в плоскости, перпендикулярной её верху.</summary>
    public float3 MoveForward { get; private set; } = new(0, 0, -1);

    /// <summary>Куда движется D: вправо от направления камеры.</summary>
    public float3 MoveRight { get; private set; } = new(1, 0, 0);
}
