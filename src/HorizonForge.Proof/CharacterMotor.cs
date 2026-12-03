using System.Diagnostics;
using Brutal.JoltApi;
using Brutal.Numerics;

namespace HorizonForge.Proof;

/// <summary>Команды персонажу за шаг симуляции. WorldMove — желаемое направление в мире.</summary>
public readonly record struct MoveCommands(float3 WorldMove, bool JumpPressed);

/// <summary>Какую поверхность персонаж «считает полом».</summary>
public enum SurfaceKind
{
    Floor,
    Wall,
    Ceiling,
    Airborne,
}

/// <summary>
/// Контроллер персонажа Spatial Proof: капсула Jolt CharacterVirtual, чей вектор
/// гравитации мы направляем сами — это и есть магнитное сцепление (DECISIONS B-01…B-10).
///
/// Модель:
/// - Up — «верх» персонажа, нормаль поверхности, по которой он ходит. Пока ботинки
///   держат (Attached), гравитация шага = -TargetUp * G: персонаж прижат к текущей
///   поверхности даже против мирового поля, а Up плавно поворачивается к TargetUp.
/// - Переход на соседнюю поверхность автоматический (B-05): если ботинки держат и
///   игрок вжимается в магнитную боковую поверхность (стена/потолок), TargetUp
///   становится нормалью этой поверхности — персонаж «заворачивает» на неё.
/// - Прыжок (B-06): сцепление снимается, импульс по нормали; дальше действует
///   мировое поле (B-07) либо инерция в невесомости. Приземление с включёнными
///   ботинками на магнитную поверхность — повторное сцепление (в т.ч. в невесомости).
/// - Ботинки удерживают только персонажа (B-08); предметы живут в ProofScene.
/// </summary>
public sealed class CharacterMotor : IDisposable
{
    private const float Gravity = 9.81f;
    private const float WalkSpeed = 4.0f;
    private const float Acceleration = 40.0f;
    private const float JumpSpeed = 4.6f;
    /// <summary>Скорость поворота Up к TargetUp: 90° за ~0.18 с — читаемо, но не мгновенно.</summary>
    private const float UpTurnSpeed = 8.0f; // рад/с
    /// <summary>Пока Up не доворачивается, прижим сильнее — «примагничивание».</summary>
    private const float TransitionGrip = 2.2f;
    /// <summary>Насколько сильно надо вжиматься в боковую поверхность, чтобы перейти на неё.</summary>
    private const float TransitionIntoDot = 0.35f;
    /// <summary>Минимальная скорость навстречу магнитной поверхности для повторного сцепления в полёте.</summary>
    private const float ReattachSpeed = 0.8f;
    private const float SameNormalDot = 0.92f;

    private readonly ProofScene _scene;
    private readonly CharacterVirtual _character;
    private readonly BroadPhaseLayerFilter _broadPhaseFilter;
    private readonly ObjectLayerFilter _objectFilter;
    private readonly BodyFilter _bodyFilter;
    private readonly ShapeFilter _shapeFilter;

    private float3 _up = new(0, 1, 0);
    private float3 _targetUp = new(0, 1, 0);
    private float3 _facing = new(0, 0, -1);
    private float3 _desiredDirection;
    private bool _attached = true;

    /// <summary>
    /// После прыжка ground state ещё шаг-другой «помнит» опору — ждём настоящего
    /// отрыва (ground != OnGround), и только потом разрешаем повторное сцепление.
    /// </summary>
    private bool _awaitingAirborne;

    /// <summary>Сглаженный «верх» персонажа для камеры (в реальном Up он поворачивается быстрее).</summary>
    public float3 CameraUp { get; private set; } = new(0, 1, 0);

    public bool BootsOn { get; private set; } = true;

    public bool Attached => _attached;

    /// <summary>Ground state последнего шага (для отладки и автопилота).</summary>
    public CharacterBase.GroundState GroundState { get; private set; }

    /// <summary>Тело-опора последнего шага (0 — нет).</summary>
    public uint GroundBodyId { get; private set; }

    public float3 Position => _character.GetPosition();

    public float3 Velocity => _character.GetLinearVelocity();

    public float3 Up => _up;

    public float3 Facing => _facing;

    /// <summary>Точки активных контактов капсулы (для отладочной отрисовки).</summary>
    public readonly List<float3> ContactPoints = [];

    /// <summary>Нормали активных контактов (отладка).</summary>
    public readonly List<float3> ContactNormals = [];

    /// <summary>Тела активных контактов (для проверки материала поверхности).</summary>
    public readonly List<uint> ContactBodies = [];

    public SurfaceKind Surface
    {
        get
        {
            if (!_attached)
                return SurfaceKind.Airborne;
            if (_up.Y > 0.7f)
                return SurfaceKind.Floor;
            if (_up.Y < -0.7f)
                return SurfaceKind.Ceiling;
            return SurfaceKind.Wall;
        }
    }

    public CharacterMotor(ProofScene scene, float3 spawn)
    {
        _scene = scene;

        // Капсула: цилиндр 1.0 м + радиус 0.3 → рост 1.6 м.
        using var capsuleSettings = CapsuleShapeSettings.Create(0.5f, 0.3f, default);
        using var settings = CharacterVirtualSettings.Create();
        settings.SetUp(new float3(0, 1, 0));
        settings.SetMaxSlopeAngle(float.DegreesToRadians(50f));
        settings.SetShape(capsuleSettings.CreateShape());

        _character = CharacterVirtual.Create(settings, spawn, floatQuat.Identity, 0, scene.Physics);

        // Фильтры «принимать всё»: персонажу важны все плиты сцены.
        _broadPhaseFilter = BroadPhaseLayerFilter.Create();
        _objectFilter = ObjectLayerFilter.Create();
        _bodyFilter = BodyFilter.Create();
        _shapeFilter = ShapeFilter.Create();
    }

    public void ToggleBoots()
    {
        BootsOn = !BootsOn;
        if (!BootsOn)
            _attached = false; // выключил ботинки на потолке — падает по мировому полю (B-08).
    }

    public void Step(float dt, in MoveCommands commands)
    {
        var groundState = _character.GetGroundState();
        GroundState = groundState;
        GroundBodyId = _character.GetGroundBodyID();

        // 1. Поворот Up к TargetUp: сцепление держит «низ» там, где поверхность.
        var turning = Math3.Dot(_up, _targetUp) < SameNormalDot;
        _up = Math3.RotateTowards(_up, _targetUp, UpTurnSpeed * dt);
        _character.SetUp(_up);
        // Поворот капсулы вслед за Up: supporting volume (какая часть капсулы «держит
        // вес») задаётся в ЛОКАЛЬНЫХ осях — без этого Jolt не считает потолок опорой
        // и скорость в поверхность накапливается.
        _character.SetRotation(Math3.FromToRotation(new float3(0, 1, 0), _up));
        CameraUp = Math3.SlerpDirection(CameraUp, _up, 1f - MathF.Exp(-10f * dt));

        // 2. Желаемое движение: проекция мирового направления на плоскость текущей поверхности.
        _desiredDirection = Math3.Norm(commands.WorldMove);
        if (_desiredDirection.Length() > 0.5f)
        {
            var tangent =
                _desiredDirection - _up * Math3.Dot(_desiredDirection, _up);
            if (tangent.Length() > 0.05f)
            {
                _facing = Math3.Norm(tangent);
                _desiredDirection = _facing;
            }
            else
            {
                _desiredDirection = new float3(0, 0, 0);
            }
        }
        else
        {
            _desiredDirection = new float3(0, 0, 0);
        }

        // 3. Скорость: плавное ускорение тангенциально; нормальную часть на опоре
        //    обнуляем (гравитация шага прижимает, и без обнуления нормальная скорость
        //    копится и съедает импульс прыжка).
        var velocity = _character.GetLinearVelocity();
        var grounded = groundState == CharacterBase.GroundState.OnGround;
        var normalSpeed = _attached && grounded ? 0f : Math3.Dot(velocity, _up);
        var tangential = velocity - _up * Math3.Dot(velocity, _up);
        var desiredTangential = _desiredDirection * WalkSpeed;
        var delta = desiredTangential - tangential;
        var deltaLength = delta.Length();
        if (deltaLength > Acceleration * dt)
            delta *= Acceleration * dt / deltaLength;
        var normalPart = _up * normalSpeed;
        _character.SetLinearVelocity(tangential + delta + normalPart);

        // 4. Гравитация шага: пока сцепление держит — прижим к текущей поверхности
        //    (усиленный на повороте), иначе мировое поле (или ничего в невесомости).
        float3 stepGravity;
        if (_attached)
        {
            var grip = turning ? TransitionGrip : 1f;
            stepGravity = -_targetUp * (Gravity * grip);
        }
        else
        {
            stepGravity = _scene.GravityOn ? new float3(0, -Gravity, 0) : new float3(0, 0, 0);
        }

        // CharacterVirtual.Update в этом пакете НЕ применяет гравитацию к скорости сам
        // (документация Brutal.Jolt: «It's your own responsibility to apply gravity
        // to the character velocity») — применяем к линейной скорости сами. В Update
        // передаём ноль, чтобы при возможном исправлении биндинга не задвоить поле.
        var gravity = stepGravity * dt;
        if (gravity.Length() > 1e-9f)
            _character.SetLinearVelocity(_character.GetLinearVelocity() + gravity);

        _character.Update(
            dt,
            new float3(0, 0, 0),
            _broadPhaseFilter,
            _objectFilter,
            _bodyFilter,
            _shapeFilter,
            _scene.Allocator
        );

        // 5. Разбор контактов после шага.
        CollectContacts();

        if (_attached)
        {
            HandleAttachedTransitions(groundState);
        }
        else
        {
            HandleDetachedContacts();
        }

        // 6. Прыжок — после Update, чтобы отрыв начался со следующего шага,
        //    а контакты этого шага уже разобраны.
        if (commands.JumpPressed)
        {
            if (groundState == CharacterBase.GroundState.OnGround)
            {
                _attached = false;
                _awaitingAirborne = true;
                var jump = _character.GetLinearVelocity() + _up * JumpSpeed;
                _character.SetLinearVelocity(jump);
            }
            else
            {
                Console.Error.WriteLine(
                    $"[motor] прыжок пропущен: groundState={groundState} up=({_up.X:F2},{_up.Y:F2},{_up.Z:F2})");
            }
        }
    }

    private void CollectContacts()
    {
        ContactPoints.Clear();
        ContactNormals.Clear();
        ContactBodies.Clear();
        unsafe
        {
            foreach (var contact in _character.GetActiveContacts())
            {
                if (ContactPoints.Count >= 16)
                    break;
                ContactPoints.Add(contact.Position);
                ContactNormals.Add(contact.SurfaceNormal);
                ContactBodies.Add(contact.BodyB);
            }
        }
    }

    /// <summary>Автоматические переходы на соседние магнитные поверхности (B-05).</summary>
    private void HandleAttachedTransitions(CharacterBase.GroundState groundState)
    {
        if (!BootsOn)
        {
            // Формально ботинки выключены при прикреплении (переходный шаг) — отпускаем.
            _attached = false;
            return;
        }

        // Ищем магнитную боковую поверхность, в которую игрок вжимается ходом.
        float3? transition = null;
        var bestInto = TransitionIntoDot;
        for (var i = 0; i < ContactNormals.Count; i++)
        {
            var surfaceNormal = ContactNormals[i];
            if (Math3.Dot(surfaceNormal, _targetUp) > SameNormalDot)
                continue; // это текущая поверхность
            if (!IsContactSurfaceMagnetic(i))
                continue;
            var into = Math3.Dot(_desiredDirection, -surfaceNormal);
            if (into > bestInto)
            {
                bestInto = into;
                transition = surfaceNormal;
            }
        }
        if (transition is { } newUp)
        {
            _targetUp = newUp;
            return;
        }

        if (groundState == CharacterBase.GroundState.OnGround)
        {
            // Выравнивание по грунту: мелкие неровности не должны накапливать ошибку.
            var groundNormal = _character.GetGroundNormal();
            if (groundNormal.Length() > 0.5f)
                _targetUp = Math3.Norm(groundNormal);
        }
    }

    /// <summary>
    /// Приземление/повторное сцепление после отрыва (прыжок, падение, невесомость).
    /// Нормаль поверхности посадки выбирается из активных контактов ПРОТИВ направления
    /// падения: ground normal самого Jolt здесь не годится — она считается относительно
    /// текущего up персонажа и после полёта «вверх ногами» врёт.
    /// </summary>
    private void HandleDetachedContacts()
    {
        var groundState = _character.GetGroundState();
        if (_awaitingAirborne)
        {
            // Дожидаемся настоящего отрыва от поверхности, с которой прыгнули.
            if (groundState == CharacterBase.GroundState.OnGround)
                return;
            _awaitingAirborne = false;
        }

        // Направление движения к поверхности посадки: вдоль скорости (в невесомости
        // это может быть и «вверх»), при тихом полёте — вдоль поля или от текущей опоры.
        var velocity = _character.GetLinearVelocity();
        float3 fallDir;
        if (velocity.Length() > 0.5f)
            fallDir = Math3.Norm(velocity);
        else if (_scene.GravityOn)
            fallDir = new float3(0, -1, 0);
        else
            fallDir = -_up;

        // Лучший контакт — нормаль, наиболее смотрящая навстречу падению.
        var landed = false;
        var landingNormal = new float3(0, 0, 0);
        var landingBody = 0u;
        var bestFacing = 0.55f;
        for (var i = 0; i < ContactNormals.Count; i++)
        {
            var surfaceNormal = Math3.Norm(ContactNormals[i]);
            var facing = Math3.Dot(surfaceNormal, -fallDir);
            if (facing > bestFacing)
            {
                bestFacing = facing;
                landed = true;
                landingNormal = surfaceNormal;
                landingBody = ContactBodies[i];
            }
        }

        if (!landed)
            return;

        // Прилипаем ботинками к магнитной поверхности (в т.ч. в невесомости),
        // иначе — просто стоим, если нормаль «вверх миром».
        if (BootsOn && _scene.IsMagneticBody(landingBody))
        {
            _attached = true;
            _up = landingNormal;
            _targetUp = landingNormal;
        }
        else if (landingNormal.Y > 0.5f)
        {
            _up = landingNormal;
            _targetUp = landingNormal;
        }
    }

    private bool IsContactSurfaceMagnetic(int contactIndex) =>
        contactIndex < ContactBodies.Count && _scene.IsMagneticBody(ContactBodies[contactIndex]);

    public void Dispose()
    {
        _shapeFilter.Dispose();
        _bodyFilter.Dispose();
        _objectFilter.Dispose();
        _broadPhaseFilter.Dispose();
        _character.Dispose();
    }
}
