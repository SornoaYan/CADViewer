using System.Numerics;
using CADViewer.Kernel;

namespace CADViewer.Renderer;

internal static class GhostMeshBuilder
{
    public static (float[] Positions, float[] Normals, uint[] Indices) Build(GhostPreviewSpec spec)
    {
        var pos = new List<float>();
        var norm = new List<float>();
        var idx = new List<uint>();

        BuildBasis(spec.AxisZ, out var ax, out var ay, out var az);
        Vector3 ToWorld(Vector3 local) => spec.Origin + ax * local.X + ay * local.Y + az * local.Z;
        Vector3 DirToWorld(Vector3 localDir) => Vector3.Normalize(ax * localDir.X + ay * localDir.Y + az * localDir.Z);

        void AddTri(Vector3 a, Vector3 b, Vector3 c, Vector3 na, Vector3 nb, Vector3 nc)
        {
            uint baseIdx = (uint)(pos.Count / 3);
            var wa = ToWorld(a); var wb = ToWorld(b); var wc = ToWorld(c);
            var wna = DirToWorld(na); var wnb = DirToWorld(nb); var wnc = DirToWorld(nc);
            pos.AddRange([wa.X, wa.Y, wa.Z, wb.X, wb.Y, wb.Z, wc.X, wc.Y, wc.Z]);
            norm.AddRange([wna.X, wna.Y, wna.Z, wnb.X, wnb.Y, wnb.Z, wnc.X, wnc.Y, wnc.Z]);
            idx.AddRange([baseIdx, baseIdx + 1, baseIdx + 2]);
        }

        void AddQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 n)
        {
            AddTri(a, b, c, n, n, n);
            AddTri(a, c, d, n, n, n);
        }

        bool bodyCenter = spec.AnchorMode == AnchorMode.BodyCenter;

        switch (spec.Kind)
        {
            case PrimitiveKind.Box:
            {
                float hx = MathF.Max(0.1f, spec.Dim0) * 0.5f;
                float hy = MathF.Max(0.1f, spec.Dim1) * 0.5f;
                float h = MathF.Max(0.1f, spec.Dim2);
                float z0 = bodyCenter ? -h * 0.5f : 0f;
                float z1 = bodyCenter ? h * 0.5f : h;

                var p0 = new Vector3(-hx, -hy, z0); var p1 = new Vector3(hx, -hy, z0);
                var p2 = new Vector3(hx, hy, z0);   var p3 = new Vector3(-hx, hy, z0);
                var p4 = new Vector3(-hx, -hy, z1); var p5 = new Vector3(hx, -hy, z1);
                var p6 = new Vector3(hx, hy, z1);   var p7 = new Vector3(-hx, hy, z1);

                AddQuad(p0, p3, p2, p1, -Vector3.UnitZ);
                AddQuad(p4, p5, p6, p7, Vector3.UnitZ);
                AddQuad(p0, p1, p5, p4, -Vector3.UnitY);
                AddQuad(p1, p2, p6, p5, Vector3.UnitX);
                AddQuad(p2, p3, p7, p6, Vector3.UnitY);
                AddQuad(p3, p0, p4, p7, -Vector3.UnitX);
                break;
            }
            case PrimitiveKind.Cylinder:
            case PrimitiveKind.Cone:
            {
                float r1 = MathF.Max(0.0f, spec.Dim0);
                float r2 = spec.Kind == PrimitiveKind.Cylinder ? r1 : MathF.Max(0.0f, spec.Dim1);
                float h = MathF.Max(0.1f, spec.Kind == PrimitiveKind.Cylinder ? spec.Dim1 : spec.Dim2);
                if (r1 < 0.05f && r2 < 0.05f) r1 = 5f;
                float z0 = bodyCenter ? -h * 0.5f : 0f;
                float z1 = bodyCenter ? h * 0.5f : h;
                const int segs = 28;
                float slopeZ = (r1 - r2) / MathF.Max(h, 1e-4f);

                for (int i = 0; i < segs; i++)
                {
                    float a0 = i * MathF.Tau / segs;
                    float a1 = (i + 1) * MathF.Tau / segs;
                    float c0 = MathF.Cos(a0), s0 = MathF.Sin(a0);
                    float c1 = MathF.Cos(a1), s1 = MathF.Sin(a1);

                    var b0 = new Vector3(c0 * r1, s0 * r1, z0);
                    var b1 = new Vector3(c1 * r1, s1 * r1, z0);
                    var t0 = new Vector3(c0 * r2, s0 * r2, z1);
                    var t1 = new Vector3(c1 * r2, s1 * r2, z1);
                    var n0 = Vector3.Normalize(new Vector3(c0, s0, slopeZ));
                    var n1 = Vector3.Normalize(new Vector3(c1, s1, slopeZ));

                    if (r1 > 1e-3f) AddTri(b0, b1, t1, n0, n1, n1);
                    if (r2 > 1e-3f) AddTri(b0, t1, t0, n0, n1, n0);

                    if (r2 > 1e-3f) AddTri(new Vector3(0, 0, z1), t0, t1, Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ);
                    if (r1 > 1e-3f) AddTri(new Vector3(0, 0, z0), b1, b0, -Vector3.UnitZ, -Vector3.UnitZ, -Vector3.UnitZ);
                }
                break;
            }
            case PrimitiveKind.Sphere:
            {
                float r = MathF.Max(0.1f, spec.Dim0);
                float cz = bodyCenter ? 0f : r;
                const int lat = 14, lon = 24;
                for (int i = 0; i < lat; i++)
                {
                    float p0 = -MathF.PI * 0.5f + i * MathF.PI / lat;
                    float p1 = -MathF.PI * 0.5f + (i + 1) * MathF.PI / lat;
                    for (int j = 0; j < lon; j++)
                    {
                        float t0 = j * MathF.Tau / lon;
                        float t1 = (j + 1) * MathF.Tau / lon;
                        Vector3 N(float p, float t) => new(MathF.Cos(p) * MathF.Cos(t), MathF.Cos(p) * MathF.Sin(t), MathF.Sin(p));
                        var n00 = N(p0, t0); var n01 = N(p0, t1); var n11 = N(p1, t1); var n10 = N(p1, t0);
                        var c = new Vector3(0, 0, cz);
                        AddTri(c + n00 * r, c + n01 * r, c + n11 * r, n00, n01, n11);
                        AddTri(c + n00 * r, c + n11 * r, c + n10 * r, n00, n11, n10);
                    }
                }
                break;
            }
            case PrimitiveKind.Torus:
            {
                float rMaj = MathF.Max(1f, spec.Dim0);
                float rMin = Math.Clamp(spec.Dim1, 0.1f, rMaj * 0.9f);
                float cz = bodyCenter ? 0f : rMin;
                const int segU = 28, segV = 16;
                for (int i = 0; i < segU; i++)
                {
                    float u0 = i * MathF.Tau / segU;
                    float u1 = (i + 1) * MathF.Tau / segU;
                    for (int j = 0; j < segV; j++)
                    {
                        float v0 = j * MathF.Tau / segV;
                        float v1 = (j + 1) * MathF.Tau / segV;
                        Vector3 Pt(float u, float v) => new(
                            (rMaj + rMin * MathF.Cos(v)) * MathF.Cos(u),
                            (rMaj + rMin * MathF.Cos(v)) * MathF.Sin(u),
                            rMin * MathF.Sin(v) + cz);
                        Vector3 Nrm(float u, float v) => new(
                            MathF.Cos(v) * MathF.Cos(u),
                            MathF.Cos(v) * MathF.Sin(u),
                            MathF.Sin(v));
                        AddTri(Pt(u0, v0), Pt(u1, v0), Pt(u1, v1), Nrm(u0, v0), Nrm(u1, v0), Nrm(u1, v1));
                        AddTri(Pt(u0, v0), Pt(u1, v1), Pt(u0, v1), Nrm(u0, v0), Nrm(u1, v1), Nrm(u0, v1));
                    }
                }
                break;
            }
        }

        return (pos.ToArray(), norm.ToArray(), idx.ToArray());
    }

    public static void BuildBasis(Vector3 axisZ, out Vector3 x, out Vector3 y, out Vector3 z)
    {
        float len = axisZ.Length();
        z = len > 1e-6f ? axisZ / len : Vector3.UnitZ;
        if (z.Z > 0.9999f)
        {
            x = Vector3.UnitX; y = Vector3.UnitY; z = Vector3.UnitZ;
            return;
        }
        if (z.Z < -0.9999f)
        {
            x = Vector3.UnitX; y = -Vector3.UnitY; z = -Vector3.UnitZ;
            return;
        }
        x = Vector3.Normalize(Vector3.Cross(Vector3.UnitZ, z));
        y = Vector3.Normalize(Vector3.Cross(z, x));
    }
}
