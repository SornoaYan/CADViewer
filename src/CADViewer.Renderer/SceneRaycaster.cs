using System.Numerics;
using CADViewer.Kernel;

namespace CADViewer.Renderer;

public sealed class SceneRaycaster
{
    private const int FacesPerGroup = 32;

    private readonly float[] _positions;
    private readonly uint[] _indices;
    private readonly FaceEntry[] _faces;
    private readonly GroupEntry[] _groups;

    public Vector3 BoundsMin { get; }
    public Vector3 BoundsMax { get; }

    private readonly struct FaceEntry
    {
        public readonly int FaceId;
        public readonly int IndexOffset;
        public readonly int IndexCount;
        public readonly Vector3 Min;
        public readonly Vector3 Max;

        public FaceEntry(int faceId, int indexOffset, int indexCount, Vector3 min, Vector3 max)
        {
            FaceId = faceId;
            IndexOffset = indexOffset;
            IndexCount = indexCount;
            Min = min;
            Max = max;
        }
    }

    private readonly struct GroupEntry
    {
        public readonly int StartFace;
        public readonly int EndFace;
        public readonly Vector3 Min;
        public readonly Vector3 Max;

        public GroupEntry(int startFace, int endFace, Vector3 min, Vector3 max)
        {
            StartFace = startFace;
            EndFace = endFace;
            Min = min;
            Max = max;
        }
    }

    public SceneRaycaster(FaceMeshData mesh, Vector3 bboxMin, Vector3 bboxMax)
    {
        _positions = mesh.Positions;
        _indices = mesh.Indices;
        BoundsMin = bboxMin;
        BoundsMax = bboxMax;

        var ranges = mesh.FaceRanges;
        var faceEntries = new List<FaceEntry>(ranges.Length);

        for (int i = 0; i < ranges.Length; i++)
        {
            var fr = ranges[i];
            int offset = (int)fr.IndexOffset;
            int count = (int)fr.IndexCount;
            if (count < 3 || offset < 0 || offset + count > _indices.Length)
                continue;

            var fMin = new Vector3(float.PositiveInfinity);
            var fMax = new Vector3(float.NegativeInfinity);

            int end = offset + count;
            for (int k = offset; k < end; k++)
            {
                int vi = (int)_indices[k] * 3;
                if (vi < 0 || vi + 2 >= _positions.Length) continue;
                var p = new Vector3(_positions[vi], _positions[vi + 1], _positions[vi + 2]);
                fMin = Vector3.Min(fMin, p);
                fMax = Vector3.Max(fMax, p);
            }

            if (float.IsFinite(fMin.X))
            {
                // Pad slightly to avoid missing zero-thickness axis-aligned planar faces
                const float eps = 1e-4f;
                var pad = new Vector3(eps);
                faceEntries.Add(new FaceEntry(fr.FaceId, offset, count, fMin - pad, fMax + pad));
            }
        }

        _faces = faceEntries.ToArray();

        int groupCount = (_faces.Length + FacesPerGroup - 1) / FacesPerGroup;
        _groups = new GroupEntry[groupCount];
        for (int g = 0; g < groupCount; g++)
        {
            int start = g * FacesPerGroup;
            int end = Math.Min(start + FacesPerGroup, _faces.Length);
            var gMin = new Vector3(float.PositiveInfinity);
            var gMax = new Vector3(float.NegativeInfinity);
            for (int f = start; f < end; f++)
            {
                gMin = Vector3.Min(gMin, _faces[f].Min);
                gMax = Vector3.Max(gMax, _faces[f].Max);
            }
            _groups[g] = new GroupEntry(start, end, gMin, gMax);
        }
    }

    public bool RaycastBounds(Vector3 origin, Vector3 dir, out float tEnter, out float tExit)
    {
        return IntersectAabb(origin, dir, BoundsMin, BoundsMax, out tEnter, out tExit);
    }

    public bool RaycastMesh(
        Vector3 origin,
        Vector3 dir,
        HashSet<int>? hiddenFaceIds,
        float minT,
        out Vector3 hitPoint,
        out float hitT)
        => RaycastMeshWithFace(origin, dir, hiddenFaceIds, minT, out hitPoint, out hitT, out _);

    public bool RaycastMeshWithFace(
        Vector3 origin,
        Vector3 dir,
        HashSet<int>? hiddenFaceIds,
        float minT,
        out Vector3 hitPoint,
        out float hitT,
        out int hitFaceId)
    {
        hitPoint = default;
        hitT = float.PositiveInfinity;
        hitFaceId = 0;

        if (_faces.Length == 0)
            return false;

        if (!IntersectAabb(origin, dir, BoundsMin, BoundsMax, out float boxEnter, out float boxExit) || boxExit < minT)
            return false;

        float bestT = float.PositiveInfinity;
        int bestFaceId = 0;
        var invDir = SafeInverse(dir);

        for (int g = 0; g < _groups.Length; g++)
        {
            ref readonly var grp = ref _groups[g];
            if (!IntersectAabbFast(origin, dir, invDir, grp.Min, grp.Max, out float gEnter, out float gExit))
                continue;
            if (gExit < minT || gEnter > bestT)
                continue;

            for (int f = grp.StartFace; f < grp.EndFace; f++)
            {
                ref readonly var face = ref _faces[f];
                if (hiddenFaceIds != null && hiddenFaceIds.Count > 0 && hiddenFaceIds.Contains(face.FaceId))
                    continue;

                if (!IntersectAabbFast(origin, dir, invDir, face.Min, face.Max, out float fEnter, out float fExit))
                    continue;
                if (fExit < minT || fEnter > bestT)
                    continue;

                int end = face.IndexOffset + face.IndexCount - 2;
                for (int k = face.IndexOffset; k < end; k += 3)
                {
                    int i0 = (int)_indices[k] * 3;
                    int i1 = (int)_indices[k + 1] * 3;
                    int i2 = (int)_indices[k + 2] * 3;

                    var v0 = new Vector3(_positions[i0], _positions[i0 + 1], _positions[i0 + 2]);
                    var v1 = new Vector3(_positions[i1], _positions[i1 + 1], _positions[i1 + 2]);
                    var v2 = new Vector3(_positions[i2], _positions[i2 + 1], _positions[i2 + 2]);

                    if (IntersectTriangleTwoSided(origin, dir, v0, v1, v2, minT, bestT, out float t))
                    {
                        bestT = t;
                        bestFaceId = face.FaceId;
                    }
                }
            }
        }

        if (float.IsFinite(bestT))
        {
            hitT = bestT;
            hitFaceId = bestFaceId;
            hitPoint = origin + dir * bestT;
            return true;
        }

        return false;
    }

    private static bool IntersectAabb(Vector3 origin, Vector3 dir, Vector3 min, Vector3 max, out float tEnter, out float tExit)
    {
        return IntersectAabbFast(origin, dir, SafeInverse(dir), min, max, out tEnter, out tExit);
    }

    private static Vector3 SafeInverse(Vector3 d) => new(
        MathF.Abs(d.X) > 1e-12f ? 1f / d.X : 0f,
        MathF.Abs(d.Y) > 1e-12f ? 1f / d.Y : 0f,
        MathF.Abs(d.Z) > 1e-12f ? 1f / d.Z : 0f);

    private static bool IntersectAabbFast(
        Vector3 origin,
        Vector3 dir,
        Vector3 invDir,
        Vector3 min,
        Vector3 max,
        out float tEnter,
        out float tExit)
    {
        float tmin = float.NegativeInfinity;
        float tmax = float.PositiveInfinity;

        if (MathF.Abs(dir.X) <= 1e-12f)
        {
            if (origin.X < min.X || origin.X > max.X)
            {
                tEnter = tExit = 0f;
                return false;
            }
        }
        else
        {
            float tx1 = (min.X - origin.X) * invDir.X;
            float tx2 = (max.X - origin.X) * invDir.X;
            tmin = MathF.Max(tmin, MathF.Min(tx1, tx2));
            tmax = MathF.Min(tmax, MathF.Max(tx1, tx2));
        }

        if (MathF.Abs(dir.Y) <= 1e-12f)
        {
            if (origin.Y < min.Y || origin.Y > max.Y)
            {
                tEnter = tExit = 0f;
                return false;
            }
        }
        else
        {
            float ty1 = (min.Y - origin.Y) * invDir.Y;
            float ty2 = (max.Y - origin.Y) * invDir.Y;
            tmin = MathF.Max(tmin, MathF.Min(ty1, ty2));
            tmax = MathF.Min(tmax, MathF.Max(ty1, ty2));
        }

        if (MathF.Abs(dir.Z) <= 1e-12f)
        {
            if (origin.Z < min.Z || origin.Z > max.Z)
            {
                tEnter = tExit = 0f;
                return false;
            }
        }
        else
        {
            float tz1 = (min.Z - origin.Z) * invDir.Z;
            float tz2 = (max.Z - origin.Z) * invDir.Z;
            tmin = MathF.Max(tmin, MathF.Min(tz1, tz2));
            tmax = MathF.Min(tmax, MathF.Max(tz1, tz2));
        }

        tEnter = tmin;
        tExit = tmax;
        return tmax >= tmin;
    }

    private static bool IntersectTriangleTwoSided(
        Vector3 origin,
        Vector3 dir,
        Vector3 v0,
        Vector3 v1,
        Vector3 v2,
        float minT,
        float maxT,
        out float t)
    {
        t = 0f;
        var e1 = v1 - v0;
        var e2 = v2 - v0;
        var pvec = Vector3.Cross(dir, e2);
        float det = Vector3.Dot(e1, pvec);
        if (MathF.Abs(det) < 1e-10f)
            return false;

        float invDet = 1f / det;
        var tvec = origin - v0;
        float u = Vector3.Dot(tvec, pvec) * invDet;
        if (u < -1e-5f || u > 1f + 1e-5f)
            return false;

        var qvec = Vector3.Cross(tvec, e1);
        float v = Vector3.Dot(dir, qvec) * invDet;
        if (v < -1e-5f || u + v > 1f + 1e-5f)
            return false;

        float hit = Vector3.Dot(e2, qvec) * invDet;
        if (hit < minT || hit >= maxT)
            return false;

        t = hit;
        return true;
    }
}
