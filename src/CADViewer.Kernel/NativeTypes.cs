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
    Offset = 10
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
    public uint VertexCount;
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
