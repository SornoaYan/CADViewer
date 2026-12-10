using System.Numerics;

namespace CADViewer.Renderer;

public sealed class OrbitCamera
{
    public Vector3 Target { get; set; } = Vector3.Zero;
    public float Distance { get; set; } = 180f;
    public float Yaw { get; set; } = MathF.PI * 0.25f;      // Azimuth around Z-up
    public float Pitch { get; set; } = MathF.PI * 0.18f;    // Elevation from XY plane
    public float FovYRadians { get; set; } = 38f * MathF.PI / 180f;
    public bool IsOrthographic { get; set; } = false;

    public Vector3 EyePosition
    {
        get
        {
            float cosP = MathF.Cos(Pitch);
            float x = Distance * cosP * MathF.Cos(Yaw);
            float y = Distance * cosP * MathF.Sin(Yaw);
            float z = Distance * MathF.Sin(Pitch);
            return Target + new Vector3(x, y, z);
        }
    }

    public Matrix4x4 GetViewMatrix()
    {
        return Matrix4x4.CreateLookAt(EyePosition, Target, Vector3.UnitZ);
    }

    public Matrix4x4 GetProjectionMatrix(float aspect)
    {
        float safeAspect = MathF.Max(aspect, 0.01f);
        float near = MathF.Max(Distance * 0.002f, 0.05f);
        float far = MathF.Max(Distance * 40f, 1000f);

        if (IsOrthographic)
        {
            float halfH = Distance * MathF.Tan(FovYRadians * 0.5f);
            float halfW = halfH * safeAspect;
            return Matrix4x4.CreateOrthographic(halfW * 2f, halfH * 2f, -far, far);
        }

        return Matrix4x4.CreatePerspectiveFieldOfView(FovYRadians, safeAspect, near, far);
    }

    public void Orbit(float deltaX, float deltaY)
    {
        Yaw -= deltaX * 0.008f;
        Pitch = Math.Clamp(Pitch + deltaY * 0.008f, -MathF.PI * 0.49f, MathF.PI * 0.49f);
    }

    public void Pan(float deltaX, float deltaY, float viewportHeight)
    {
        var forward = Vector3.Normalize(Target - EyePosition);
        var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitZ));
        var up = Vector3.Normalize(Vector3.Cross(right, forward));

        float worldPerPixel = (2f * Distance * MathF.Tan(FovYRadians * 0.5f)) / MathF.Max(viewportHeight, 1f);
        Target -= right * (deltaX * worldPerPixel);
        Target += up * (deltaY * worldPerPixel);
    }

    public void Zoom(float wheelDelta)
    {
        float factor = MathF.Pow(0.88f, wheelDelta);
        Distance = Math.Clamp(Distance * factor, 0.5f, 100000f);
    }

    public void FitToBounds(Vector3 min, Vector3 max)
    {
        Target = (min + max) * 0.5f;
        float radius = Vector3.Distance(min, max) * 0.5f;
        if (radius < 1e-4f) radius = 50f;
        Distance = (radius / MathF.Sin(FovYRadians * 0.5f)) * 1.15f;
    }

    public void SetStandardView(string viewName)
    {
        switch (viewName)
        {
            case "Top":
                Yaw = -MathF.PI * 0.5f;
                Pitch = MathF.PI * 0.49f;
                break;
            case "Front":
                Yaw = -MathF.PI * 0.5f;
                Pitch = 0f;
                break;
            case "Right":
                Yaw = 0f;
                Pitch = 0f;
                break;
            case "Iso":
            default:
                Yaw = -MathF.PI * 0.25f;
                Pitch = MathF.PI * 0.19f;
                break;
        }
    }
}
