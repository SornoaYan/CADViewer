using System.Numerics;
using CADViewer.Kernel;

namespace CADViewer.Renderer;

public enum ShadingMode
{
    Shaded,
    Wireframe,
    ColorByFaceType
}

public enum SelectionFilter
{
    Free,
    Vertex,
    Edge,
    Face,
    Solid
}

public sealed record MeasurementOverlayLine(
    Vector3 PointA,
    Vector3 PointB,
    string Label);

public static class SurfaceTypePalette
{
    public static Vector4 GetColor(SurfaceType type) => type switch
    {
        SurfaceType.Plane => new Vector4(0.68f, 0.72f, 0.78f, 1.0f),       // Cool Slate
        SurfaceType.Cylinder => new Vector4(0.22f, 0.64f, 0.94f, 1.0f),    // Sky Blue
        SurfaceType.Cone => new Vector4(0.20f, 0.78f, 0.56f, 1.0f),        // Emerald
        SurfaceType.Sphere => new Vector4(0.95f, 0.74f, 0.22f, 1.0f),      // Amber
        SurfaceType.Torus => new Vector4(0.74f, 0.44f, 0.94f, 1.0f),       // Violet
        SurfaceType.BSpline => new Vector4(0.94f, 0.44f, 0.28f, 1.0f),     // Coral Orange
        SurfaceType.Bezier => new Vector4(0.94f, 0.34f, 0.54f, 1.0f),      // Rose
        SurfaceType.Revolution => new Vector4(0.32f, 0.76f, 0.80f, 1.0f),  // Teal
        SurfaceType.Extrusion => new Vector4(0.56f, 0.78f, 0.32f, 1.0f),   // Lime
        _ => new Vector4(0.58f, 0.58f, 0.62f, 1.0f)
    };
}
