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

    public bool HasBounds { get; private set; }
    public Vector3 BoundsMin { get; private set; }
    public Vector3 BoundsMax { get; private set; }
    public float SceneRadius { get; private set; } = 100f;

    public float MinDistance => HasBounds ? Math.Clamp(SceneRadius * 1e-4f, 1e-3f, 0.5f) : 0.05f;
    public float MaxDistance => HasBounds ? MathF.Max(SceneRadius * 50f, 100000f) : 100000f;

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

    public void GetBasis(out Vector3 eye, out Vector3 forward, out Vector3 right, out Vector3 up)
    {
        eye = EyePosition;
        var toTarget = Target - eye;
        float len = toTarget.Length();
        if (len > 1e-8f)
        {
            forward = toTarget / len;
        }
        else
        {
            float cosP = MathF.Cos(Pitch);
            forward = Vector3.Normalize(new Vector3(-cosP * MathF.Cos(Yaw), -cosP * MathF.Sin(Yaw), -MathF.Sin(Pitch)));
        }

        right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitZ));
        up = Vector3.Normalize(Vector3.Cross(right, forward));
    }

    public Matrix4x4 GetViewMatrix()
    {
        return Matrix4x4.CreateLookAt(EyePosition, Target, Vector3.UnitZ);
    }

    public void GetClipPlanes(out float near, out float far)
    {
        if (!HasBounds)
        {
            far = MathF.Max(Distance * 40f, 2000f);
            near = IsOrthographic ? -far : MathF.Max(Distance * 0.002f, 0.05f);
            return;
        }

        var view = GetViewMatrix();
        ComputeBoundsViewDepthRange(view, out float minDepth, out float maxDepth);

        float margin = MathF.Max(SceneRadius * 0.02f, 0.05f);
        float sceneMin = minDepth - margin;
        float sceneMax = maxDepth + margin;

        if (IsOrthographic)
        {
            near = MathF.Min(sceneMin, Distance - SceneRadius * 0.5f);
            far = MathF.Max(sceneMax, Distance + SceneRadius * 0.5f);
            float minSpan = MathF.Max(SceneRadius * 0.1f, 1f);
            if (far - near < minSpan)
            {
                float mid = (near + far) * 0.5f;
                near = mid - minSpan * 0.5f;
                far = mid + minSpan * 0.5f;
            }
            return;
        }

        far = MathF.Max(sceneMax, MathF.Max(Distance * 4f, SceneRadius * 2f));
        far = MathF.Max(far, 1f);

        float maxNear = MathF.Max(Distance * 0.1f, 1e-4f);
        float ratioMinNear = MathF.Max(far / 30000f, 1e-4f);

        if (sceneMin > ratioMinNear)
        {
            // Entire model sits safely in front of the camera: fit near tightly to maximize 24-bit Z precision.
            near = MathF.Min(sceneMin, far * 0.5f);
        }
        else
        {
            // Camera is close to or inside the model bounding box: keep near tight to current detail scale.
            float desiredNear = MathF.Min(Distance * 0.015f, SceneRadius * 0.001f);
            float minNear = MathF.Min(MathF.Max(far / 50000f, 1e-4f), maxNear);
            near = Math.Clamp(desiredNear, minNear, maxNear);
        }

        far = MathF.Max(far, near * 10f);
    }

    public Matrix4x4 GetProjectionMatrix(float aspect)
    {
        float safeAspect = MathF.Max(aspect, 0.01f);
        GetClipPlanes(out float near, out float far);

        if (IsOrthographic)
        {
            float halfH = Distance * MathF.Tan(FovYRadians * 0.5f);
            float halfW = halfH * safeAspect;
            return CreateOpenGlOrthographic(halfW * 2f, halfH * 2f, near, far);
        }

        return CreateOpenGlPerspective(FovYRadians, safeAspect, near, far);
    }

    public void GetPickRay(double dipX, double dipY, double viewportWidth, double viewportHeight, out Vector3 origin, out Vector3 direction)
    {
        double safeW = Math.Max(viewportWidth, 1.0);
        double safeH = Math.Max(viewportHeight, 1.0);
        float ndcX = (float)(dipX / safeW * 2.0 - 1.0);
        float ndcY = (float)(1.0 - dipY / safeH * 2.0);

        GetBasis(out var eye, out var forward, out var right, out var up);
        float tanHalfFov = MathF.Tan(FovYRadians * 0.5f);
        float safeAspect = MathF.Max((float)(safeW / safeH), 0.01f);

        if (IsOrthographic)
        {
            float halfH = Distance * tanHalfFov;
            float halfW = halfH * safeAspect;
            float backOffset = HasBounds
                ? MathF.Max(Distance + SceneRadius * 4f, 1000f)
                : MathF.Max(Distance * 4f, 1000f);

            origin = Target - forward * backOffset + right * (ndcX * halfW) + up * (ndcY * halfH);
            direction = forward;
            return;
        }

        origin = eye;
        direction = Vector3.Normalize(forward + right * (ndcX * tanHalfFov * safeAspect) + up * (ndcY * tanHalfFov));
    }

    public void Orbit(float deltaX, float deltaY)
    {
        Yaw -= deltaX * 0.008f;
        Pitch = Math.Clamp(Pitch + deltaY * 0.008f, -MathF.PI * 0.49f, MathF.PI * 0.49f);
    }

    public void Pan(float deltaX, float deltaY, float viewportHeight)
    {
        GetBasis(out _, out _, out var right, out var up);

        float worldPerPixel = (2f * Distance * MathF.Tan(FovYRadians * 0.5f)) / MathF.Max(viewportHeight, 1f);
        Target -= right * (deltaX * worldPerPixel);
        Target += up * (deltaY * worldPerPixel);
    }

    public void Zoom(float wheelDelta)
    {
        float clampedDelta = Math.Clamp(wheelDelta, -10f, 10f);
        float factor = MathF.Pow(0.85f, clampedDelta);
        Distance = Math.Clamp(Distance * factor, MinDistance, MaxDistance);
    }

    public void ZoomAtCursor(
        float wheelDelta,
        double dipX,
        double dipY,
        double viewportWidth,
        double viewportHeight,
        SceneRaycaster? raycaster,
        HashSet<int>? hiddenFaceIds)
    {
        if (MathF.Abs(wheelDelta) < 1e-6f) return;
        if (viewportWidth <= 1.0 || viewportHeight <= 1.0)
        {
            Zoom(wheelDelta);
            return;
        }

        float clampedDelta = Math.Clamp(wheelDelta, -10f, 10f);
        float factor = MathF.Pow(0.85f, clampedDelta);

        GetBasis(out var eye, out var forward, out var right, out var up);
        GetPickRay(dipX, dipY, viewportWidth, viewportHeight, out var rayOrigin, out var rayDir);

        float minRayT = 0f;
        if (!IsOrthographic)
        {
            GetClipPlanes(out float currentNear, out _);
            minRayT = currentNear * 0.5f;
        }

        Vector3 hitPoint = default;
        bool hitMesh = raycaster != null &&
                       raycaster.RaycastMesh(rayOrigin, rayDir, hiddenFaceIds, minRayT, out hitPoint, out _);

        if (IsOrthographic)
        {
            float newDist = Math.Clamp(Distance * factor, MinDistance, MaxDistance);
            float actualFactor = newDist / MathF.Max(Distance, 1e-6f);

            Vector3 anchor = hitMesh
                ? hitPoint
                : rayOrigin + forward * Vector3.Dot(Target - rayOrigin, forward);

            Vector3 delta = anchor - Target;
            float offR = Vector3.Dot(delta, right);
            float offU = Vector3.Dot(delta, up);
            float offF = hitMesh ? Vector3.Dot(delta, forward) : 0f;

            Target += right * (offR * (1f - actualFactor))
                    + up * (offU * (1f - actualFactor))
                    + forward * offF;
            Distance = newDist;
            return;
        }

        if (hitMesh)
        {
            float hitDepth = Vector3.Dot(hitPoint - eye, forward);
            if (hitDepth > 1e-4f)
            {
                float newDepth = Math.Clamp(hitDepth * factor, MinDistance, MaxDistance);
                float actualFactor = newDepth / hitDepth;
                Vector3 newEye = hitPoint + (eye - hitPoint) * actualFactor;
                Distance = newDepth;
                Target = newEye + forward * newDepth;
                return;
            }
        }

        // Cursor is over background or an opening in the model: pick a sensible reference depth
        // so the camera never stalls against an empty floating Target.
        float refDepth = Distance;
        float cosAngle = MathF.Max(Vector3.Dot(rayDir, forward), 0.1f);

        if (HasBounds)
        {
            if (raycaster != null &&
                raycaster.RaycastBounds(rayOrigin, rayDir, out float tEnter, out float tExit) &&
                tExit > 1e-4f)
            {
                float dEnter = MathF.Max(0f, tEnter) * cosAngle;
                float dExit = tExit * cosAngle;

                if (dEnter > 1e-4f && refDepth < dEnter)
                {
                    refDepth = dEnter;
                }
                else if (clampedDelta > 0f && tEnter <= 0f && refDepth < dExit * 0.1f)
                {
                    refDepth = MathF.Max(refDepth, MathF.Min(dExit * 0.25f, SceneRadius * 0.1f));
                }
            }
            else
            {
                Vector3 center = (BoundsMin + BoundsMax) * 0.5f;
                float centerDepth = Vector3.Dot(center - eye, forward);
                if (centerDepth > 1e-4f && refDepth < centerDepth * 0.1f)
                {
                    refDepth = MathF.Min(centerDepth, MathF.Max(refDepth, SceneRadius * 0.05f));
                }
            }
        }

        float fallbackNewDepth = Math.Clamp(refDepth * factor, MinDistance, MaxDistance);
        float fallbackFactor = fallbackNewDepth / MathF.Max(refDepth, 1e-6f);
        Vector3 fallbackAnchor = eye + rayDir * (refDepth / cosAngle);
        Vector3 fallbackNewEye = fallbackAnchor + (eye - fallbackAnchor) * fallbackFactor;
        Distance = fallbackNewDepth;
        Target = fallbackNewEye + forward * fallbackNewDepth;
    }

    public void FitToBounds(Vector3 min, Vector3 max)
    {
        BoundsMin = min;
        BoundsMax = max;
        HasBounds = true;

        Target = (min + max) * 0.5f;
        float radius = Vector3.Distance(min, max) * 0.5f;
        if (radius < 1e-4f) radius = 50f;
        SceneRadius = radius;
        Distance = (radius / MathF.Sin(FovYRadians * 0.5f)) * 1.15f;
    }

    public void UpdateBounds(Vector3 min, Vector3 max)
    {
        BoundsMin = min;
        BoundsMax = max;
        HasBounds = true;
        float radius = Vector3.Distance(min, max) * 0.5f;
        if (radius >= 1e-4f)
        {
            SceneRadius = radius;
        }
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

    private void ComputeBoundsViewDepthRange(Matrix4x4 view, out float minDepth, out float maxDepth)
    {
        minDepth = float.PositiveInfinity;
        maxDepth = float.NegativeInfinity;

        for (int i = 0; i < 8; i++)
        {
            var corner = new Vector3(
                (i & 1) == 0 ? BoundsMin.X : BoundsMax.X,
                (i & 2) == 0 ? BoundsMin.Y : BoundsMax.Y,
                (i & 4) == 0 ? BoundsMin.Z : BoundsMax.Z);

            var viewCorner = Vector3.Transform(corner, view);
            float depth = -viewCorner.Z;
            if (depth < minDepth) minDepth = depth;
            if (depth > maxDepth) maxDepth = depth;
        }
    }

    private static Matrix4x4 CreateOpenGlPerspective(float fovYRadians, float aspect, float near, float far)
    {
        float yScale = 1f / MathF.Tan(fovYRadians * 0.5f);
        float xScale = yScale / aspect;
        float invRange = 1f / (far - near);

        return new Matrix4x4(
            xScale, 0f, 0f, 0f,
            0f, yScale, 0f, 0f,
            0f, 0f, -(far + near) * invRange, -1f,
            0f, 0f, -(2f * far * near) * invRange, 0f);
    }

    private static Matrix4x4 CreateOpenGlOrthographic(float width, float height, float near, float far)
    {
        float invRange = 1f / (far - near);

        return new Matrix4x4(
            2f / width, 0f, 0f, 0f,
            0f, 2f / height, 0f, 0f,
            0f, 0f, -2f * invRange, 0f,
            0f, 0f, -(far + near) * invRange, 1f);
    }
}
