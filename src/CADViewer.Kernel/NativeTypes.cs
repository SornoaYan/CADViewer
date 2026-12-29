using System.Numerics;
using System.Runtime.InteropServices;

namespace CADViewer.Kernel;

public enum KernelStatus : int
{
    Ok = 0,
    InvalidArg = -1,
    FileNotFound = -2,
    LoadFailed = -3,
    NoModel = -4,
    InvalidEntity = -5,
    MeasureFailed = -6,
    ExportFailed = -7,
    BooleanFailed = -8,
    Unsupported = -9,
    Internal = -99
}

public enum SurfaceType : int
{
    Other = 0,
    Plane = 1,
    Cylinder = 2,
    Cone = 3,
    Sphere = 4,
    Torus = 5,
    Bezier = 6,
    BSpline = 7,
    Revolution = 8,
    Extrusion = 9,
    Offset = 10,
    Mesh = 11
}

public enum CurveType : int
{
    Other = 0,
    Line = 1,
    Circle = 2,
    Ellipse = 3,
    Hyperbola = 4,
    Parabola = 5,
    Bezier = 6,
    BSpline = 7,
    Offset = 8
}

public enum EntityKind : int
{
    None = 0,
    Vertex = 1,
    Edge = 2,
    Face = 3,
    Solid = 4
}

public enum PrimitiveKind : int
{
    Box = 1,
    Cylinder = 2,
    Cone = 3,
    Sphere = 4,
    Torus = 5
}

public enum AnchorMode : int
{
    BottomCenter = 0,
    BodyCenter = 1
}

public enum BooleanOpKind : int
{
    Fuse = 1,
    Cut = 2,
    Common = 3
}

public enum SnapKind : int
{
    Vertex = 1,
    EdgeMidpoint = 2,
    CircleCenter = 3,
    FaceCenter = 4
}

[StructLayout(LayoutKind.Sequential)]
public struct EntityRef
{
    public EntityKind Kind;
    public int Id;

    public EntityRef(EntityKind kind, int id)
    {
        Kind = kind;
        Id = id;
    }
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ModelStats
{
    public int SolidCount;
    public int FaceCount;
    public int EdgeCount;
    public int VertexCount;
    public fixed double BBoxMin[3];
    public fixed double BBoxMax[3];
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct FaceRange
{
    public int FaceId;
    public int NodeId;
    public SurfaceType SurfaceType;
    public uint IndexOffset;
    public uint IndexCount;
    public fixed float ColorRgba[4];
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct RawFaceMesh
{
    public float* Positions;
    public float* Normals;
    public uint VertexCount;
    public uint* Indices;
    public uint IndexCount;
    public FaceRange* FaceRanges;
    public uint FaceRangeCount;
}

[StructLayout(LayoutKind.Sequential)]
public struct EdgeRange
{
    public int EdgeId;
    public int NodeId;
    public CurveType CurveType;
    public uint VertexOffset;
    public uint VertexCount;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct RawEdgeLines
{
    public float* Positions;
    public uint VertexCount;
    public EdgeRange* EdgeRanges;
    public uint EdgeRangeCount;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct RawVertexPoints
{
    public float* Positions;
    public int* VertexIds;
    public int* NodeIds;
    public uint VertexCount;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct RawPrimitiveDesc
{
    public PrimitiveKind Kind;
    public AnchorMode AnchorMode;
    public fixed double Dims[4];
    public fixed double Origin[3];
    public fixed double AxisZ[3];
    public fixed double AxisX[3];
    public fixed float ColorRgba[4];
    public byte* NameUtf8;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct NodeTransform
{
    public fixed double Translation[3];
    public fixed double RotationQuat[4];
    public fixed double Scale[3];
    public fixed double Pivot[3];

    public static NodeTransform Identity
    {
        get
        {
            var t = new NodeTransform();
            t.RotationQuat[3] = 1.0;
            t.Scale[0] = 1.0;
            t.Scale[1] = 1.0;
            t.Scale[2] = 1.0;
            return t;
        }
    }
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct NodeInfo
{
    public int NodeId;
    public int IsParametric;
    public int IsMeshOnly;
    public int Visible;
    public PrimitiveKind PrimitiveKind;
    public AnchorMode AnchorMode;
    public fixed double Dims[4];
    public fixed double Origin[3];
    public fixed double AxisZ[3];
    public NodeTransform Transform;
    public fixed double BaseBBoxMin[3];
    public fixed double BaseBBoxMax[3];
    public fixed double BBoxMin[3];
    public fixed double BBoxMax[3];
    public fixed float ColorRgba[4];
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct RawSnapPoint
{
    public SnapKind Kind;
    public int NodeId;
    public int EntityId;
    public fixed double Position[3];
    public fixed double Normal[3];
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct RawSnapPoints
{
    public RawSnapPoint* Points;
    public uint Count;
}

[StructLayout(LayoutKind.Sequential)]
public struct ExportOptions
{
    public int VisibleOnly;
    public int SkipMeshNodes;
    public double LinearDeflection;
    public double AngularDeflection;

    public static ExportOptions Default => new()
    {
        VisibleOnly = 1,
        SkipMeshNodes = 0,
        LinearDeflection = 0.1,
        AngularDeflection = 0.5
    };
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VertexInfo
{
    public int VertexId;
    public fixed double Position[3];
    public double Tolerance;
    public int IncidentEdgeCount;
    public int IncidentFaceCount;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct FaceInfo
{
    public int FaceId;
    public SurfaceType SurfaceType;
    public double Area;
    public fixed double Location[3];
    public fixed double AxisDir[3];
    public double Radius;
    public double MinorRadius;
    public double SemiAngle;
    public double UMin;
    public double UMax;
    public double VMin;
    public double VMax;
    public fixed double BBoxMin[3];
    public fixed double BBoxMax[3];
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct EdgeInfo
{
    public int EdgeId;
    public CurveType CurveType;
    public int IsClosed;
    public double Length;
    public fixed double StartPt[3];
    public fixed double EndPt[3];
    public fixed double Center[3];
    public fixed double AxisDir[3];
    public double Radius;
    public double MinorRadius;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct DistanceResult
{
    public double Distance;
    public fixed double PointA[3];
    public fixed double PointB[3];
    public fixed double Delta[3];
}

[StructLayout(LayoutKind.Sequential)]
public struct AngleResult
{
    public double Radians;
    public double Degrees;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct MassPropsResult
{
    public double SurfaceArea;
    public double Volume;
    public fixed double CenterOfMass[3];
}

public sealed record PrimitiveSpec(
    PrimitiveKind Kind,
    double Dim0,
    double Dim1,
    double Dim2,
    double Dim3,
    Vector3 Origin,
    Vector3 AxisZ,
    Vector3 AxisX,
    AnchorMode AnchorMode,
    Vector4 ColorRgba,
    string? Name = null);

public sealed record TransformSpec(
    Vector3 Translation,
    Quaternion Rotation,
    Vector3 Scale,
    Vector3 Pivot)
{
    public static TransformSpec Identity => new(Vector3.Zero, Quaternion.Identity, Vector3.One, Vector3.Zero);
}

public readonly record struct SnapPointData(
    SnapKind Kind,
    int NodeId,
    int EntityId,
    Vector3 Position,
    Vector3 Normal);

public sealed record NodeSnapshot(
    int NodeId,
    bool IsParametric,
    bool IsMeshOnly,
    bool Visible,
    PrimitiveKind PrimitiveKind,
    AnchorMode AnchorMode,
    double[] Dims,
    Vector3 Origin,
    Vector3 AxisZ,
    TransformSpec Transform,
    Vector3 BaseBBoxMin,
    Vector3 BaseBBoxMax,
    Vector3 BBoxMin,
    Vector3 BBoxMax,
    Vector4 ColorRgba);
