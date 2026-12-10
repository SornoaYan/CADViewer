using System.Runtime.InteropServices;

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
    int[] VertexIds);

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

    public static void GenerateSampleStep(string outputPath)
    {
        var status = NativeMethods.GenerateSampleStep(outputPath);
        if (status != KernelStatus.Ok)
        {
            throw new CadKernelException(status, $"Failed to generate sample STEP at '{outputPath}'.");
        }
    }

    public void LoadStep(string path)
    {
        EnsureNotDisposed();
        ThrowIfError(NativeMethods.LoadStep(_handle, path), $"Failed to load STEP '{path}'");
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

        if (raw.VertexCount > 0 && raw.Positions != null && raw.VertexIds != null)
        {
            new ReadOnlySpan<float>(raw.Positions, positions.Length).CopyTo(positions);
            new ReadOnlySpan<int>(raw.VertexIds, ids.Length).CopyTo(ids);
        }

        return new VertexPointsData(positions, ids);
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
