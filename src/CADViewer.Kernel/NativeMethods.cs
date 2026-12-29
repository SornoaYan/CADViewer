using System.Reflection;
using System.Runtime.InteropServices;

namespace CADViewer.Kernel;

internal static partial class NativeMethods
{
    private const string LibName = "cadkernel";

    static NativeMethods()
    {
        NativeLibrary.SetDllImportResolver(typeof(NativeMethods).Assembly, ResolveNativeLibrary);
    }

    private static nint ResolveNativeLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!string.Equals(libraryName, LibName, StringComparison.Ordinal))
        {
            return nint.Zero;
        }

        string rid;
        string fileName;
        if (OperatingSystem.IsMacOS())
        {
            rid = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "osx-arm64" : "osx-x64";
            fileName = "libcadkernel.dylib";
        }
        else if (OperatingSystem.IsWindows())
        {
            rid = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "win-arm64" : "win-x64";
            fileName = "cadkernel.dll";
        }
        else
        {
            rid = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "linux-arm64" : "linux-x64";
            fileName = "libcadkernel.so";
        }

        var baseDir = AppContext.BaseDirectory;
        string[] candidates =
        [
            Path.Combine(baseDir, "runtimes", rid, "native", fileName),
            Path.Combine(baseDir, fileName)
        ];

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out var handle))
            {
                return handle;
            }
        }

        return nint.Zero;
    }

    [LibraryImport(LibName, EntryPoint = "ck_get_version")]
    internal static partial nint GetVersionPtr();

    [LibraryImport(LibName, EntryPoint = "ck_session_create")]
    internal static partial nint SessionCreate();

    [LibraryImport(LibName, EntryPoint = "ck_session_destroy")]
    internal static partial void SessionDestroy(nint session);

    [LibraryImport(LibName, EntryPoint = "ck_get_last_error")]
    internal static partial nint GetLastErrorPtr(nint session);

    [LibraryImport(LibName, EntryPoint = "ck_session_new_empty")]
    internal static partial KernelStatus SessionNewEmpty(nint session);

    [LibraryImport(LibName, EntryPoint = "ck_load_step", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial KernelStatus LoadStep(nint session, string utf8Path);

    [LibraryImport(LibName, EntryPoint = "ck_load_model", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial KernelStatus LoadModel(nint session, string utf8Path);

    [LibraryImport(LibName, EntryPoint = "ck_get_model_stats")]
    internal static partial KernelStatus GetModelStats(nint session, out ModelStats stats);

    [LibraryImport(LibName, EntryPoint = "ck_get_assembly_tree_json")]
    internal static partial nint GetAssemblyTreeJsonPtr(nint session);

    [LibraryImport(LibName, EntryPoint = "ck_tessellate")]
    internal static partial KernelStatus Tessellate(nint session, double linearDeflection, double angularDeflection);

    [LibraryImport(LibName, EntryPoint = "ck_get_face_mesh")]
    internal static partial KernelStatus GetFaceMesh(nint session, out RawFaceMesh mesh);

    [LibraryImport(LibName, EntryPoint = "ck_get_edge_lines")]
    internal static partial KernelStatus GetEdgeLines(nint session, out RawEdgeLines lines);

    [LibraryImport(LibName, EntryPoint = "ck_get_vertex_points")]
    internal static partial KernelStatus GetVertexPoints(nint session, out RawVertexPoints points);

    [LibraryImport(LibName, EntryPoint = "ck_get_snap_points")]
    internal static partial KernelStatus GetSnapPoints(nint session, out RawSnapPoints snaps);

    [LibraryImport(LibName, EntryPoint = "ck_add_primitive")]
    internal static partial KernelStatus AddPrimitive(nint session, in RawPrimitiveDesc desc, out int outNodeId);

    [LibraryImport(LibName, EntryPoint = "ck_update_primitive")]
    internal static partial KernelStatus UpdatePrimitive(nint session, int nodeId, in RawPrimitiveDesc desc);

    [LibraryImport(LibName, EntryPoint = "ck_set_node_transform")]
    internal static partial KernelStatus SetNodeTransform(nint session, int nodeId, in NodeTransform transform);

    [LibraryImport(LibName, EntryPoint = "ck_get_node_info")]
    internal static partial KernelStatus GetNodeInfo(nint session, int nodeId, out NodeInfo info);

    [LibraryImport(LibName, EntryPoint = "ck_delete_node")]
    internal static partial KernelStatus DeleteNode(nint session, int nodeId);

    [LibraryImport(LibName, EntryPoint = "ck_duplicate_node")]
    internal static partial KernelStatus DuplicateNode(nint session, int nodeId, out int outNewNodeId);

    [LibraryImport(LibName, EntryPoint = "ck_set_node_meta", StringMarshalling = StringMarshalling.Utf8)]
    internal static unsafe partial KernelStatus SetNodeMeta(nint session, int nodeId, string? nameUtf8, int visible, float* colorRgbaOpt);

    [LibraryImport(LibName, EntryPoint = "ck_boolean_op")]
    internal static partial KernelStatus BooleanOp(nint session, int targetNodeId, int toolNodeId, BooleanOpKind op, int keepTools, out int outNodeId);

    [LibraryImport(LibName, EntryPoint = "ck_export_model", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial KernelStatus ExportModel(nint session, string utf8Path, in ExportOptions opts);

    [LibraryImport(LibName, EntryPoint = "ck_inspect_face")]
    internal static partial KernelStatus InspectFace(nint session, int faceId, out FaceInfo info);

    [LibraryImport(LibName, EntryPoint = "ck_inspect_edge")]
    internal static partial KernelStatus InspectEdge(nint session, int edgeId, out EdgeInfo info);

    [LibraryImport(LibName, EntryPoint = "ck_inspect_vertex")]
    internal static partial KernelStatus InspectVertex(nint session, int vertexId, out VertexInfo info);

    [LibraryImport(LibName, EntryPoint = "ck_measure_min_distance")]
    internal static partial KernelStatus MeasureMinDistance(nint session, EntityRef a, EntityRef b, out DistanceResult result);

    [LibraryImport(LibName, EntryPoint = "ck_measure_angle")]
    internal static partial KernelStatus MeasureAngle(nint session, EntityRef a, EntityRef b, out AngleResult result);

    [LibraryImport(LibName, EntryPoint = "ck_measure_mass_props")]
    internal static partial KernelStatus MeasureMassProps(nint session, out MassPropsResult result);

    [LibraryImport(LibName, EntryPoint = "ck_generate_sample_step", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial KernelStatus GenerateSampleStep(string utf8OutputPath);

    [LibraryImport(LibName, EntryPoint = "ck_generate_sample_file", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial KernelStatus GenerateSampleFile(string utf8OutputPath);
}
