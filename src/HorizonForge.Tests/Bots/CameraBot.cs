using Brutal.Numerics;
using Xunit;
using HorizonForge.Proof;

namespace HorizonForge.Tests.Bots;

/// <summary>
/// Бот «ThirdPersonCamera»: вид от третьего лица — глаз позади персонажа по орбите,
/// базис движения относительно камеры, орбита мышью и клавишами, зум и наклон в
/// пределах, сглаженное следование цели с мгновенным переносом при телепорте и
/// коллизия луча «цель → глаз» с плитами сцены: камера не проходит сквозь стены
/// и не уходит в «космос» (вопрос 22 журнала, DECISIONS T-13).
/// </summary>
public sealed class CameraBot
{
    private const float Dt = 1.0f / 60.0f;

    [Fact(DisplayName = "камера: вид от 3-го лица — глаз позади и выше, движение относительно камеры")]
    public void ThirdPersonDefaults()
    {
        JoltEnv.EnsureRegistered();
        using var scene = new ProofScene();
        var camera = new CameraRig();
        var anchor = new float3(0, 1, -1); // центр комнаты A: дефолтная камера без коллизий
        camera.Update(Dt, anchor, new float3(0, 1, 0), false, false, scene);

        // Старт: вид на север (персонаж стартует лицом на север) — глаз южнее
        // цели (за спиной) и выше цели, на дистанции по умолчанию.
        Assert.True(camera.Eye.Z > camera.Target.Z + 3f,
            $"глаз должен быть южнее цели (за спиной): eye.z={camera.Eye.Z:F2}, target.z={camera.Target.Z:F2}");
        Assert.True(camera.Eye.Y > camera.Target.Y,
            $"глаз должен быть выше цели: eye.y={camera.Eye.Y:F2}");
        var distance = (camera.Eye - camera.Target).Length();
        Assert.InRange(distance, CameraRig.DefaultDistance - 0.05f, CameraRig.DefaultDistance + 0.05f);

        // Базис движения относительно камеры: взгляд на север, D — на восток.
        Assert.True(Math3.Dot(camera.MoveForward, new float3(0, 0, -1)) > 0.999f,
            $"W должен идти на север: ({camera.MoveForward.X:F2},{camera.MoveForward.Y:F2},{camera.MoveForward.Z:F2})");
        Assert.True(Math3.Dot(camera.MoveRight, new float3(1, 0, 0)) > 0.999f,
            $"D должен идти на восток: ({camera.MoveRight.X:F2},{camera.MoveRight.Y:F2},{camera.MoveRight.Z:F2})");
    }

    [Fact(DisplayName = "камера: орбита мышью — вправо/влево, наклон вверх/вниз с клампом и инверсией")]
    public void MouseOrbitPitchAndClamps()
    {
        JoltEnv.EnsureRegistered();
        using var scene = new ProofScene();
        var camera = new CameraRig();
        var anchor = new float3(0, 1, 2);
        const float sens = 0.0032f;

        // Мышь вправо — вид поворачивается вправо (на восток).
        camera.AddMouseDelta(100f, 0f, sens, false);
        camera.Update(Dt, anchor, new float3(0, 1, 0), false, false, scene);
        Assert.True(camera.MoveForward.X > 0.2f,
            $"взгляд должен повернуться на восток: ({camera.MoveForward.X:F2},{camera.MoveForward.Z:F2})");

        // Новая камера: мышь влево — вид на запад.
        var cameraLeft = new CameraRig();
        cameraLeft.AddMouseDelta(-100f, 0f, sens, false);
        cameraLeft.Update(Dt, anchor, new float3(0, 1, 0), false, false, scene);
        Assert.True(cameraLeft.MoveForward.X < -0.2f, "взгляд должен повернуться на запад");

        // Мышь вниз — глаз поднимается выше (наклон растёт), клампы на пределах.
        var cameraPitch = new CameraRig();
        cameraPitch.AddMouseDelta(0f, 10000f, sens, false);
        Assert.True(MathF.Abs(cameraPitch.Pitch - 78f * MathF.PI / 180f) < 1e-3f,
            $"наклон должен быть зажат сверху: {cameraPitch.Pitch * 180f / MathF.PI:F1}°");

        // Инверсия вертикали: та же мышь вниз — наклон урезается снизу.
        var cameraInverted = new CameraRig();
        cameraInverted.AddMouseDelta(0f, 10000f, sens, true);
        Assert.True(MathF.Abs(cameraInverted.Pitch - 4f * MathF.PI / 180f) < 1e-3f,
            $"инверсия: наклон должен быть зажат снизу: {cameraInverted.Pitch * 180f / MathF.PI:F1}°");

        // Клавиши орбиты: Q (влево) против E (вправо) — противоположные направления.
        var cameraKeysLeft = new CameraRig();
        cameraKeysLeft.Update(Dt, anchor, new float3(0, 1, 0), true, false, scene);
        var cameraKeysRight = new CameraRig();
        cameraKeysRight.Update(Dt, anchor, new float3(0, 1, 0), false, true, scene);
        Assert.True(cameraKeysLeft.Yaw > 0.02f && cameraKeysRight.Yaw < -0.02f,
            $"Q должна вращать вид влево (+yaw), E — вправо (−yaw): {cameraKeysLeft.Yaw:F3} / {cameraKeysRight.Yaw:F3}");
    }

    [Fact(DisplayName = "камера: зум колесом в пределах")]
    public void ZoomClamps()
    {
        var camera = new CameraRig();
        camera.Zoom(-100f); // колесо от себя — отдалить
        Assert.True(MathF.Abs(camera.Distance - 12f) < 1e-3f, $"дистанция зажата сверху: {camera.Distance:F2}");
        camera.Zoom(100f); // на себя — приблизить
        Assert.True(MathF.Abs(camera.Distance - 1.6f) < 1e-3f, $"дистанция зажата снизу: {camera.Distance:F2}");
    }

    [Fact(DisplayName = "камера: следование за персонажем — сглаженный лаг и мгновенный перенос")]
    public void FollowSmoothing()
    {
        JoltEnv.EnsureRegistered();
        using var scene = new ProofScene();
        var camera = new CameraRig();
        var up = new float3(0, 1, 0);

        // Первый кадр — точная привязка к голове.
        camera.Update(Dt, new float3(0, 1, 2), up, false, false, scene);
        Assert.True(MathF.Abs(camera.Target.Z - 2f) < 1e-3f, "первый кадр: цель у головы");

        // Шаг на 1 м к северу: за один кадр цель уходит лишь на долю (лаг).
        camera.Update(Dt, new float3(0, 1, 3), up, false, false, scene);
        Assert.True(camera.Target.Z is > 2.15f and < 2.9f,
            $"один кадр: цель должна догонять с лагом: {camera.Target.Z:F2}");

        // Секунды достаточно для полного догоняния.
        for (var i = 0; i < 60; i++)
            camera.Update(Dt, new float3(0, 1, 3), up, false, false, scene);
        Assert.True(MathF.Abs(camera.Target.Z - 3f) < 0.03f,
            $"после 1 с цель у головы: {camera.Target.Z:F2}");

        // Телепорт дальше порога — мгновенный перенос, без длинного пролёта.
        camera.Update(Dt, new float3(0, 1, -6), up, false, false, scene);
        Assert.True(MathF.Abs(camera.Target.Z - (-6f)) < 1e-3f,
            $"телепорт: мгновенный перенос: {camera.Target.Z:F2}");
    }

    [Fact(DisplayName = "камера: коллизия — глаз не проходит сквозь стекло и потолок (вопрос 22)")]
    public void CollisionKeepsEyeInsideRoom()
    {
        JoltEnv.EnsureRegistered();
        using var scene = new ProofScene();
        const float sens = 0.0032f;

        // Персонаж у южной стеклянной стены (x=0, стекло z ∈ [−4.2, −4.1]),
        // поворачиваем вид на юг: желаемый глаз — за стеклом на улице.
        var camera = new CameraRig();
        camera.AddMouseDelta(MathF.PI / sens, 0f, sens, false); // вид на юг
        var anchor = new float3(0, 1, -3.5f);
        camera.Update(Dt, anchor, new float3(0, 1, 0), false, false, scene);
        Assert.True(camera.Eye.Z > -4.05f,
            $"глаз не должен проходить сквозь стекло: eye.z={camera.Eye.Z:F2}");
        Assert.True((camera.Eye - camera.Target).Length() < CameraRig.DefaultDistance - 0.5f,
            "дистанция должна урезаться коллизией");

        // Максимальный наклон и дистанция из центра комнаты A: глаз не выше потолка (y=3).
        var cameraHigh = new CameraRig();
        cameraHigh.AddMouseDelta(0f, 10000f, sens, false); // наклон зажат сверху
        cameraHigh.Zoom(-100f); // максимальная дистанция
        cameraHigh.Update(Dt, new float3(0, 1, 2), new float3(0, 1, 0), false, false, scene);
        Assert.True(cameraHigh.Eye.Y < 3f,
            $"глаз не должен проходить сквозь потолок: eye.y={cameraHigh.Eye.Y:F2}");
        Assert.True(cameraHigh.Eye is { X: > -5f and < 5f, Z: > -4f and < 4f },
            $"глаз должен остаться в комнате A: ({cameraHigh.Eye.X:F2},{cameraHigh.Eye.Y:F2},{cameraHigh.Eye.Z:F2})");
    }

    [Fact(DisplayName = "камера: персонаж на потолке — цель в комнату, камера не липнет к затылку")]
    public void CeilingWalkerKeepsWorkableDistance()
    {
        JoltEnv.EnsureRegistered();
        using var scene = new ProofScene();

        // Персонаж ходит по потолку комнаты A (голова — вниз, в комнату):
        // цель камеры обязана быть ПОД плитой потолка, иначе луч коллизии
        // начинается внутри геометрии и дистанция схлопывается (баг, найден
        // по скриншотам автопилота 2026-12-03).
        var camera = new CameraRig();
        camera.Update(Dt, new float3(0, 2.75f, 0), new float3(0, -1, 0), false, false, scene);
        Assert.True(camera.Target.Y < 3f,
            $"цель должна быть в комнате, а не в плите потолка: target.y={camera.Target.Y:F2}");
        Assert.True((camera.Eye - camera.Target).Length() > 1.2f,
            $"камера не должна липнуть к персонажу на потолке: дистанция={(camera.Eye - camera.Target).Length():F2}");
        Assert.True(camera.Eye.Y < 3f,
            $"глаз под потолком: eye.y={camera.Eye.Y:F2}");

        // То же на восточной стене (голова — на запад, в комнату).
        var wallCamera = new CameraRig();
        wallCamera.Update(Dt, new float3(4.6f, 1.5f, 0), new float3(-1, 0, 0), false, false, scene);
        Assert.True(wallCamera.Target.X < 5f,
            $"цель должна быть в комнате, а не в стене: target.x={wallCamera.Target.X:F2}");
        Assert.True((wallCamera.Eye - wallCamera.Target).Length() > 1.2f,
            $"камера не должна липнуть к персонажу на стене: дистанция={(wallCamera.Eye - wallCamera.Target).Length():F2}");
    }

    [Fact(DisplayName = "математика: RayBoxDistance — попадание, промах, изнутри, параллельный слой")]
    public void RayBoxMath()
    {
        // Прямое попадание вдоль +X: вход на x=4.
        Assert.True(Math3.RayBoxDistance(
            new float3(0, 0, 0), new float3(1, 0, 0),
            new float3(5, 0, 0), new float3(1, 1, 1), out var hit));
        Assert.True(MathF.Abs(hit - 4f) < 1e-3f, $"вход на 4: {hit}");

        // Мимо по высоте.
        Assert.False(Math3.RayBoxDistance(
            new float3(0, 3, 0), new float3(1, 0, 0),
            new float3(5, 0, 0), new float3(1, 1, 1), out _));

        // Начало внутри бокса — immediate попадание (distance 0).
        Assert.True(Math3.RayBoxDistance(
            new float3(5, 0, 0), new float3(1, 0, 0),
            new float3(5, 0, 0), new float3(1, 1, 1), out var inside));
        Assert.True(inside < 1e-3f, $"изнутри: {inside}");

        // Параллельный слой с началом вне его — промах.
        Assert.False(Math3.RayBoxDistance(
            new float3(0, 3, 0), new float3(0, 0, 1),
            new float3(0, 0, 0), new float3(1, 1, 1), out _));

        // Диагональный луч: вход по дальнему углу.
        Assert.True(Math3.RayBoxDistance(
            new float3(0, 0.5f, 0.5f), new float3(1, 0, 0),
            new float3(5, 0.5f, 0.5f), new float3(1, 1, 1), out var diag));
        Assert.True(MathF.Abs(diag - 4f) < 1e-3f, $"диагональ: {diag}");
    }
}
