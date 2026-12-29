using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

namespace CADViewer.Kernel;

public sealed record FaceMeshData(
    float[] Positions,
    float[] Normals,
    uint[] Indices,
    FaceRange[] FaceRanges);

public sealed record EdgeLinesData(
    float[] Positions,
    EdgeRange[] EdgeRanges);

public sealed record VertexPointsData(
    float[] Positions,
    int[] VertexIds,
    int[] NodeIds);

public sealed class CadKernelException : Exception
{
    public KernelStatus Status { get; }

    public CadKernelException(KernelStatus status, string message)
        : base($"{message} (Status: {status})")
    {
        Status = status;
    }
}

public sealed class CadSession : IDisposable
{
    private nint _handle;
    private bool _disposed;

    public CadSession()
    {
        _handle = NativeMethods.SessionCreate();
        if (_handle == nint.Zero)
        {
            throw new CadKernelException(KernelStatus.Internal, "Failed to create native CAD session.");
        }
    }

    public static string KernelVersion =>
        Marshal.PtrToStringUTF8(NativeMethods.GetVersionPtr()) ?? "unknown";

    public static void GenerateSampleStep(string outputPath) => GenerateSampleFile(outputPath);

    public static void GenerateSampleFile(string outputPath)
    {
        var status = NativeMethods.GenerateSampleFile(outputPath);
        if (status != KernelStatus.Ok)
        {
            throw new CadKernelException(status, $"Failed to generate sample file at '{outputPath}'.");
        }
    }

    public void NewEmpty()
    {
        EnsureNotDisposed();
        ThrowIfError(NativeMethods.SessionNewEmpty(_handle), "Failed to initialize empty CAD scene");
    }

    public void LoadStep(string path) => LoadModel(path);

    public void LoadModel(string path)
    {
        EnsureNotDisposed();
        ThrowIfError(NativeMethods.LoadModel(_handle, path), $"Failed to load 3D model '{path}'");
    }

    public ModelStats GetModelStats()
    {
        EnsureNotDisposed();
        ThrowIfError(NativeMethods.GetModelStats(_handle, out var stats), "Failed to read model stats");
        return stats;
    }

    public string GetAssemblyTreeJson()
    {
        EnsureNotDisposed();
        return Marshal.PtrToStringUTF8(NativeMethods.GetAssemblyTreeJsonPtr(_handle)) ?? "{}";
    }

    public void Tessellate(double linearDeflection = 0.1, double angularDeflection = 0.5)
    {
        EnsureNotDisposed();
        ThrowIfError(NativeMethods.Tessellate(_handle, linearDeflection, angularDeflection), "Failed to tessellate model");
    }

    public unsafe FaceMeshData GetFaceMesh()
    {
        EnsureNotDisposed();
        ThrowIfError(NativeMethods.GetFaceMesh(_handle, out var raw), "Failed to get face mesh");

        var positions = new float[raw.VertexCount * 3];
        var normals = new float[raw.VertexCount * 3];
        var indices = new uint[raw.IndexCount];
        var ranges = new FaceRange[raw.FaceRangeCount];

        if (raw.VertexCount > 0 && raw.Positions != null && raw.Normals != null)
        {
            new ReadOnlySpan<float>(raw.Positions, positions.Length).CopyTo(positions);
            new ReadOnlySpan<float>(raw.Normals, normals.Length).CopyTo(normals);
        }
        if (raw.IndexCount > 0 && raw.Indices != null)
        {
            new ReadOnlySpan<uint>(raw.Indices, indices.Length).CopyTo(indices);
        }
        if (raw.FaceRangeCount > 0 && raw.FaceRanges != null)
        {
            new ReadOnlySpan<FaceRange>(raw.FaceRanges, ranges.Length).CopyTo(ranges);
        }

        return new FaceMeshData(positions, normals, indices, ranges);
    }

    public unsafe EdgeLinesData GetEdgeLines()
    {
        EnsureNotDisposed();
        ThrowIfError(NativeMethods.GetEdgeLines(_handle, out var raw), "Failed to get edge lines");

        var positions = new float[raw.VertexCount * 3];
        var ranges = new EdgeRange[raw.EdgeRangeCount];

        if (raw.VertexCount > 0 && raw.Positions != null)
        {
            new ReadOnlySpan<float>(raw.Positions, positions.Length).CopyTo(positions);
        }
        if (raw.EdgeRangeCount > 0 && raw.EdgeRanges != null)
        {
            new ReadOnlySpan<EdgeRange>(raw.EdgeRanges, ranges.Length).CopyTo(ranges);
        }

        return new EdgeLinesData(positions, ranges);
    }

    public unsafe VertexPointsData GetVertexPoints()
    {
        EnsureNotDisposed();
        ThrowIfError(NativeMethods.GetVertexPoints(_handle, out var raw), "Failed to get vertex points");

        var positions = new float[raw.VertexCount * 3];
        var ids = new int[raw.VertexCount];
        var nodeIds = new int[raw.VertexCount];

        if (raw.VertexCount > 0 && raw.Positions != null && raw.VertexIds != null)
        {
            new ReadOnlySpan<float>(raw.Positions, positions.Length).CopyTo(positions);
            new ReadOnlySpan<int>(raw.VertexIds, ids.Length).CopyTo(ids);
            if (raw.NodeIds != null)
            {
                new ReadOnlySpan<int>(raw.NodeIds, nodeIds.Length).CopyTo(nodeIds);
            }
        }

        return new VertexPointsData(positions, ids, nodeIds);
    }

    public unsafe SnapPointData[] GetSnapPoints()
    {
        EnsureNotDisposed();
        ThrowIfError(NativeMethods.GetSnapPoints(_handle, out var raw), "Failed to get snap points");

        if (raw.Count == 0 || raw.Points == null)
        {
            return [];
        }

        var result = new SnapPointData[raw.Count];
        for (int i = 0; i < raw.Count; i++)
        {
            var sp = raw.Points[i];
            result[i] = new SnapPointData(
                sp.Kind,
                sp.NodeId,
                sp.EntityId,
                new Vector3((float)sp.Position[0], (float)sp.Position[1], (float)sp.Position[2]),
                new Vector3((float)sp.Normal[0], (float)sp.Normal[1], (float)sp.Normal[2]));
        }
        return result;
    }

    public unsafe int AddPrimitive(PrimitiveSpec spec)
    {
        EnsureNotDisposed();
        byte[]? nameBytes = string.IsNullOrEmpty(spec.Name) ? null : Encoding.UTF8.GetBytes(spec.Name + "\0");
        fixed (byte* namePtr = nameBytes)
        {
            var raw = BuildRawPrimitiveDesc(spec, namePtr);
            ThrowIfError(NativeMethods.AddPrimitive(_handle, in raw, out int nodeId), "Failed to add primitive");
            return nodeId;
        }
    }

    public unsafe void UpdatePrimitive(int nodeId, PrimitiveSpec spec)
    {
        EnsureNotDisposed();
        byte[]? nameBytes = string.IsNullOrEmpty(spec.Name) ? null : Encoding.UTF8.GetBytes(spec.Name + "\0");
        fixed (byte* namePtr = nameBytes)
        {
            var raw = BuildRawPrimitiveDesc(spec, namePtr);
            ThrowIfError(NativeMethods.UpdatePrimitive(_handle, nodeId, in raw), $"Failed to update primitive node #{nodeId}");
        }
    }

    public unsafe void SetNodeTransform(int nodeId, TransformSpec transform)
    {
        EnsureNotDisposed();
        var raw = ToNativeTransform(transform);
        ThrowIfError(NativeMethods.SetNodeTransform(_handle, nodeId, in raw), $"Failed to transform node #{nodeId}");
    }

    public unsafe NodeSnapshot GetNodeInfo(int nodeId)
    {
        EnsureNotDisposed();
        ThrowIfError(NativeMethods.GetNodeInfo(_handle, nodeId, out var raw), $"Failed to inspect node #{nodeId}");

        var trsf = new TransformSpec(
            new Vector3((float)raw.Transform.Translation[0], (float)raw.Transform.Translation[1], (float)raw.Transform.Translation[2]),
            new Quaternion((float)raw.Transform.RotationQuat[0], (float)raw.Transform.RotationQuat[1], (float)raw.Transform.RotationQuat[2], (float)raw.Transform.RotationQuat[3]),
            new Vector3((float)raw.Transform.Scale[0], (float)raw.Transform.Scale[1], (float)raw.Transform.Scale[2]),
            new Vector3((float)raw.Transform.Pivot[0], (float)raw.Transform.Pivot[1], (float)raw.Transform.Pivot[2]));

        return new NodeSnapshot(
            raw.NodeId,
            raw.IsParametric != 0,
            raw.IsMeshOnly != 0,
            raw.Visible != 0,
            raw.PrimitiveKind,
            raw.AnchorMode,
            [raw.Dims[0], raw.Dims[1], raw.Dims[2], raw.Dims[3]],
            new Vector3((float)raw.Origin[0], (float)raw.Origin[1], (float)raw.Origin[2]),
            new Vector3((float)raw.AxisZ[0], (float)raw.AxisZ[1], (float)raw.AxisZ[2]),
            trsf,
            new Vector3((float)raw.BaseBBoxMin[0], (float)raw.BaseBBoxMin[1], (float)raw.BaseBBoxMin[2]),
            new Vector3((float)raw.BaseBBoxMax[0], (float)raw.BaseBBoxMax[1], (float)raw.BaseBBoxMax[2]),
            new Vector3((float)raw.BBoxMin[0], (float)raw.BBoxMin[1], (float)raw.BBoxMin[2]),
            new Vector3((float)raw.BBoxMax[0], (float)raw.BBoxMax[1], (float)raw.BBoxMax[2]),
            new Vector4(raw.ColorRgba[0], raw.ColorRgba[1], raw.ColorRgba[2], raw.ColorRgba[3]));
    }

    public void DeleteNode(int nodeId)
    {
        EnsureNotDisposed();
        ThrowIfError(NativeMethods.DeleteNode(_handle, nodeId), $"Failed to delete node #{nodeId}");
    }

    public int DuplicateNode(int nodeId)
    {
        EnsureNotDisposed();
        ThrowIfError(NativeMethods.DuplicateNode(_handle, nodeId, out int newId), $"Failed to duplicate node #{nodeId}");
        return newId;
    }

    public unsafe void SetNodeMeta(int nodeId, string? name = null, bool? visible = null, Vector4? colorRgba = null)
    {
        EnsureNotDisposed();
        int visFlag = visible.HasValue ? (visible.Value ? 1 : 0) : -1;
        if (colorRgba.HasValue)
        {
            float* col = stackalloc float[4];
            col[0] = colorRgba.Value.X;
            col[1] = colorRgba.Value.Y;
            col[2] = colorRgba.Value.Z;
            col[3] = colorRgba.Value.W;
            ThrowIfError(NativeMethods.SetNodeMeta(_handle, nodeId, name, visFlag, col), $"Failed to update metadata for node #{nodeId}");
        }
        else
        {
            ThrowIfError(NativeMethods.SetNodeMeta(_handle, nodeId, name, visFlag, null), $"Failed to update metadata for node #{nodeId}");
        }
    }

    public int BooleanOp(int targetNodeId, int toolNodeId, BooleanOpKind op, bool keepTools = false)
    {
        EnsureNotDisposed();
        ThrowIfError(
            NativeMethods.BooleanOp(_handle, targetNodeId, toolNodeId, op, keepTools ? 1 : 0, out int outNodeId),
            $"Boolean {op} failed between nodes #{targetNodeId} and #{toolNodeId}");
        return outNodeId;
    }

    public void ExportModel(string path, ExportOptions? options = null)
    {
        EnsureNotDisposed();
        var opts = options ?? ExportOptions.Default;
        ThrowIfError(NativeMethods.ExportModel(_handle, path, in opts), $"Failed to export model to '{path}'");
    }

    public FaceInfo InspectFace(int faceId)
    {
        EnsureNotDisposed();
        ThrowIfError(NativeMethods.InspectFace(_handle, faceId, out var info), $"Failed to inspect face {faceId}");
        return info;
    }

    public EdgeInfo InspectEdge(int edgeId)
    {
        EnsureNotDisposed();
        ThrowIfError(NativeMethods.InspectEdge(_handle, edgeId, out var info), $"Failed to inspect edge {edgeId}");
        return info;
    }

    public VertexInfo InspectVertex(int vertexId)
    {
        EnsureNotDisposed();
        ThrowIfError(NativeMethods.InspectVertex(_handle, vertexId, out var info), $"Failed to inspect vertex {vertexId}");
        return info;
    }

    public DistanceResult MeasureMinDistance(EntityRef a, EntityRef b)
    {
        EnsureNotDisposed();
        ThrowIfError(NativeMethods.MeasureMinDistance(_handle, a, b, out var res), "Failed to measure minimum distance");
        return res;
    }

    public AngleResult MeasureAngle(EntityRef a, EntityRef b)
    {
        EnsureNotDisposed();
        ThrowIfError(NativeMethods.MeasureAngle(_handle, a, b, out var res), "Failed to measure angle");
        return res;
    }

    public MassPropsResult MeasureMassProps()
    {
        EnsureNotDisposed();
        ThrowIfError(NativeMethods.MeasureMassProps(_handle, out var res), "Failed to measure mass properties");
        return res;
    }

    private static unsafe RawPrimitiveDesc BuildRawPrimitiveDesc(PrimitiveSpec spec, byte* namePtr)
    {
        var raw = new RawPrimitiveDesc
        {
            Kind = spec.Kind,
            AnchorMode = spec.AnchorMode,
            NameUtf8 = namePtr
        };
        raw.Dims[0] = spec.Dim0;
        raw.Dims[1] = spec.Dim1;
        raw.Dims[2] = spec.Dim2;
        raw.Dims[3] = spec.Dim3;
        raw.Origin[0] = spec.Origin.X;
        raw.Origin[1] = spec.Origin.Y;
        raw.Origin[2] = spec.Origin.Z;
        raw.AxisZ[0] = spec.AxisZ.X;
        raw.AxisZ[1] = spec.AxisZ.Y;
        raw.AxisZ[2] = spec.AxisZ.Z;
        raw.AxisX[0] = spec.AxisX.X;
        raw.AxisX[1] = spec.AxisX.Y;
        raw.AxisX[2] = spec.AxisX.Z;
        raw.ColorRgba[0] = spec.ColorRgba.X;
        raw.ColorRgba[1] = spec.ColorRgba.Y;
        raw.ColorRgba[2] = spec.ColorRgba.Z;
        raw.ColorRgba[3] = spec.ColorRgba.W;
        return raw;
    }

    private static unsafe NodeTransform ToNativeTransform(TransformSpec t)
    {
        var raw = NodeTransform.Identity;
        raw.Translation[0] = t.Translation.X;
        raw.Translation[1] = t.Translation.Y;
        raw.Translation[2] = t.Translation.Z;
        raw.RotationQuat[0] = t.Rotation.X;
        raw.RotationQuat[1] = t.Rotation.Y;
        raw.RotationQuat[2] = t.Rotation.Z;
        raw.RotationQuat[3] = t.Rotation.W;
        raw.Scale[0] = t.Scale.X;
        raw.Scale[1] = t.Scale.Y;
        raw.Scale[2] = t.Scale.Z;
        raw.Pivot[0] = t.Pivot.X;
        raw.Pivot[1] = t.Pivot.Y;
        raw.Pivot[2] = t.Pivot.Z;
        return raw;
    }

    private void ThrowIfError(KernelStatus status, string fallbackMessage)
    {
        if (status == KernelStatus.Ok) return;
        var nativeErr = Marshal.PtrToStringUTF8(NativeMethods.GetLastErrorPtr(_handle));
        var msg = string.IsNullOrWhiteSpace(nativeErr) ? fallbackMessage : $"{fallbackMessage}: {nativeErr}";
        throw new CadKernelException(status, msg);
    }

    private void EnsureNotDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed || _handle == nint.Zero, this);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_handle != nint.Zero)
        {
            NativeMethods.SessionDestroy(_handle);
            _handle = nint.Zero;
        }
    }
}
