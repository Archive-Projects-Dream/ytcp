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
/// Камера Spatial Proof: высокая наклонная, в духе Foxhole/RimWorld (DECISIONS A-03).
/// Орбита вокруг персонажа с фиксированным наклоном, зум колесом, поворот Q/E.
/// Верх камеры — мировой (с настраиваемой долей следования за персонажем, B-11 ОТКРЫТО);
/// заслоняющие потолочные плиты между камерой и персонажем затемняются или скрываются
/// (SceneView, OcclusionMode) — персонаж на потолке читается сверху через потолок.
/// </summary>
public sealed class CameraRig
{
    private const float Pitch = 55f * MathF.PI / 180f;
    private const float MinDistance = 5.5f;
    private const float MaxDistance = 18f;

    /// <summary>
    /// Степень поворота камеры вслед за локальным верхом персонажа (B-11, ОТКРЫТО):
    /// 0 — мировой верх (RimWorld/Foxhole-стиль, потолок затемняется), 1 — полная
    /// инверсия. Полная инверсия в комнате 3 м упирает камеру под пол — на прототипе
    /// читаемее 0; значение вынесено константой для экспериментов.
    /// </summary>
    private const float UpFollowFactor = 0f;

    private float _yaw = MathF.PI; // старт: камера южнее, смотрит на север
    private float _distance = 11f;

    public OcclusionMode Occlusion { get; private set; } = OcclusionMode.Fade;

    public float3 Up { get; private set; } = new(0, 1, 0);

    public float3 Eye { get; private set; }

    public float3 Target { get; private set; }

    public void Rotate(int direction) => _yaw += direction * 2.4f;

    public void Zoom(float scroll) => _distance = Math.Clamp(_distance - scroll, MinDistance, MaxDistance);

    public void CycleOcclusion() =>
        Occlusion = Occlusion switch
        {
            OcclusionMode.Fade => OcclusionMode.Hide,
            OcclusionMode.Hide => OcclusionMode.Opaque,
            _ => OcclusionMode.Fade,
        };

    /// <summary>Обновить камеру по позиции персонажа и его локальному верху. dt — кадр.</summary>
    public void Update(float dt, float3 anchor, float3 characterUp, bool rotateLeft, bool rotateRight)
    {
        // Верх камеры: мировой верх с настраиваемой долей следования за персонажем (B-11).
        var rate = 1f - MathF.Exp(-7f * Math.Clamp(dt, 0.001f, 0.1f));
        var followed = Math3.SlerpDirection(new float3(0, 1, 0), characterUp, UpFollowFactor);
        Up = Math3.SlerpDirection(Up, followed, rate);

        if (rotateLeft)
            _yaw -= 2.2f * Math.Clamp(dt, 0f, 0.1f);
        if (rotateRight)
            _yaw += 2.2f * Math.Clamp(dt, 0f, 0.1f);

        // Стабильная база «вперёд»: проекция мирового -Z на плоскость ⊥ Up,
        // повёрнутая на угол орбиты вокруг Up.
        var reference = new float3(0, 0, -1);
        if (Math3.NearlyParallel(reference, Up))
            reference = new float3(1, 0, 0);
        var flatForward = reference - Up * Math3.Dot(reference, Up);
        flatForward = Math3.Norm(flatForward);
        var forward = Math3.RotateAroundAxis(flatForward, Up, _yaw);

        // Базис движения игрока: «вперёд» — куда смотрит камера, «вправо» — от неё.
        MoveForward = flatForward;
        MoveRight = Math3.Norm(Math3.Cross(MoveForward, Up));

        var horizontal = MathF.Cos(Pitch) * _distance;
        var vertical = MathF.Sin(Pitch) * _distance;
        Eye = anchor - forward * horizontal + Up * vertical;
        Target = anchor + Up * 0.8f;
    }

    /// <summary>Куда движется W: направление взгляда камеры в плоскости, перпендикулярной её верху.</summary>
    public float3 MoveForward { get; private set; } = new(0, 0, -1);

    /// <summary>Куда движется D: вправо от направления камеры.</summary>
    public float3 MoveRight { get; private set; } = new(1, 0, 0);
}
