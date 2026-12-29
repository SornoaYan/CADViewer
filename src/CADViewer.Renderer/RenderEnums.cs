using System.Numerics;
using Avalonia;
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

public enum GizmoMode
{
    None,
    Scale,
    Translate
}

public enum PivotMode
{
    BottomCenter,
    BoundingBoxCenter,
    WorldOrigin
}

[Flags]
public enum SnapMask
{
    None = 0,
    Vertex = 1 << 0,
    EdgeMidpoint = 1 << 1,
    CircleCenter = 1 << 2,
    FaceCenter = 1 << 3,
    All = Vertex | EdgeMidpoint | CircleCenter | FaceCenter
}

public sealed record MeasurementOverlayLine(
    Vector3 PointA,
    Vector3 PointB,
    string Label);

public sealed record SnapHit(
    SnapPointData Point,
    Point ScreenPos,
    double DistanceDip,
    string DisplayLabel);

public sealed record AxisSnapGuide(
    Vector3 FromWorld,
    Vector3 ToWorld,
    SnapPointData TargetSnap,
    string Label);

public sealed record GizmoDragResult(
    int NodeId,
    GizmoMode Mode,
    Vector3 DeltaTranslation,
    Vector3 ScaleFactor,
    Vector3 PivotWorld,
    string? SnapNote);

public sealed record GhostPreviewSpec(
    PrimitiveKind Kind,
    float Dim0,
    float Dim1,
    float Dim2,
    Vector3 Origin,
    Vector3 AxisZ,
    AnchorMode AnchorMode,
    Vector4 ColorRgba);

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
        SurfaceType.Mesh => new Vector4(0.56f, 0.70f, 0.84f, 1.0f),        // Steel Mist
        _ => new Vector4(0.58f, 0.58f, 0.62f, 1.0f)
    };
}
