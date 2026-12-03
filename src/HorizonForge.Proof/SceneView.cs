using Brutal.Numerics;

namespace HorizonForge.Proof;

/// <summary>
/// Наполнение кадра: плиты сцены, предметы, персонаж и отладочные маркеры — в мировых
/// координатах. Потолочные плиты между камерой и персонажем обрабатываются по режиму
/// сокрытия (CameraRig.Occlusion): Fade — полупрозрачные, Hide — не рисуются.
/// </summary>
public sealed class SceneView
{
    private readonly FrameGeometry _frame = new();

    public FrameGeometry Frame => _frame;

    public void Build(ProofScene scene, CharacterMotor motor, CameraRig camera)
    {
        _frame.BeginFrame();
        var character = motor.Position;
        var occlusion = camera.Occlusion;

        foreach (var slab in scene.Slabs)
        {
            var translucent = slab.Translucent;
            var color = new float4(slab.Color, 1f);
            if (slab.Translucent)
                color = new float4(slab.Color, 0.35f);

            // Потолочная плита: горизонтальная, ниже уровня пола быть не может
            // (в этой сцене все перекрытия выше y = 2.9).
            var isCeiling = slab.Center.Y > 2.9f && slab.Half.Y < 0.2f;
            if (isCeiling && occlusion != OcclusionMode.Opaque)
            {
                var slabBottom = slab.Center.Y - slab.Half.Y;
                var cameraAbove = camera.Eye.Y > slabBottom + 0.05f;
                var characterBelow = character.Y < slabBottom - 0.05f;
                if (cameraAbove && characterBelow)
                {
                    if (occlusion == OcclusionMode.Hide)
                        continue;
                    color = new float4(slab.Color, 0.22f);
                    translucent = true;
                }
            }

            _frame.AddBox(
                slab.Center,
                new float3(slab.Half.X, 0, 0),
                new float3(0, slab.Half.Y, 0),
                new float3(0, 0, slab.Half.Z),
                color,
                translucent
            );
        }

        foreach (var item in scene.Items)
        {
            scene.GetItemPose(item, out var position, out var rotation);
            var u = Math3.Rotate(rotation, new float3(1, 0, 0)) * item.Half.X;
            var v = Math3.Rotate(rotation, new float3(0, 1, 0)) * item.Half.Y;
            var w = Math3.Rotate(rotation, new float3(0, 0, 1)) * item.Half.Z;
            _frame.AddBox(position, u, v, w, new float4(item.Color, 1f), false);
        }

        DrawCharacter(motor);

        // Отладка: точки контактов капсулы — жёлтые кубики.
        for (var i = 0; i < motor.ContactPoints.Count; i++)
        {
            _frame.AddBox(
                motor.ContactPoints[i],
                new float3(0.045f, 0, 0),
                new float3(0, 0.045f, 0),
                new float3(0, 0, 0.045f),
                new float4(0.95f, 0.85f, 0.2f, 1f),
                false
            );
        }
    }

    /// <summary>Персонаж: корпус, голова, «нос» (куда смотрит) и зелёный маркер верха.</summary>
    private void DrawCharacter(CharacterMotor motor)
    {
        var up = motor.Up;
        var forward = motor.Facing;
        if (forward.Length() < 0.5f || Math3.NearlyParallel(forward, up, 0.02f))
            forward = Math3.Norm(new float3(0, 0, -1) - up * Math3.Dot(new float3(0, 0, -1), up));
        var right = Math3.Norm(Math3.Cross(up, forward));
        forward = Math3.Cross(right, up);

        var position = motor.Position;
        var body = new float4(0.82f, 0.84f, 0.88f, 1f);
        var head = new float4(0.9f, 0.72f, 0.3f, 1f);

        _frame.AddBox(
            position,
            right * 0.26f,
            up * 0.5f,
            forward * 0.22f,
            body,
            false
        );
        _frame.AddBox(
            position + up * 0.74f,
            right * 0.18f,
            up * 0.16f,
            forward * 0.16f,
            head,
            false
        );
        _frame.AddBox(
            position + up * 0.52f + forward * 0.28f,
            right * 0.05f,
            up * 0.05f,
            forward * 0.1f,
            new float4(0.35f, 0.4f, 0.45f, 1f),
            false
        );

        // Зелёный маркер «верх»: видно, куда повёрнут локальный верх персонажа.
        _frame.AddBox(
            position + up * 1.02f,
            right * 0.06f,
            up * 0.06f,
            forward * 0.06f,
            new float4(0.3f, 0.95f, 0.45f, 1f),
            false
        );
    }
}
