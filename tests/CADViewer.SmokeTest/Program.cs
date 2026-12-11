using CADViewer.Kernel;

unsafe
{
    Console.WriteLine($"[1] Native Kernel Version: {CadSession.KernelVersion}");

    var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
    var samplesDir = Path.Combine(repoRoot, "samples");
    Directory.CreateDirectory(samplesDir);
    var sampleStep = Path.Combine(samplesDir, "demo_block_with_hole.step");

    CadSession.GenerateSampleStep(sampleStep);
    Console.WriteLine($"[2] Generated STEP sample: {sampleStep} ({new FileInfo(sampleStep).Length} bytes)");

    using var session = new CadSession();
    session.LoadStep(sampleStep);

    var stats = session.GetModelStats();
    Console.WriteLine($"[3] Loaded Model Stats: Solids={stats.SolidCount}, Faces={stats.FaceCount}, Edges={stats.EdgeCount}, Vertices={stats.VertexCount}");
    Console.WriteLine($"    BBox: ({stats.BBoxMin[0]:F2}, {stats.BBoxMin[1]:F2}, {stats.BBoxMin[2]:F2}) -> ({stats.BBoxMax[0]:F2}, {stats.BBoxMax[1]:F2}, {stats.BBoxMax[2]:F2})");

    var treeJson = session.GetAssemblyTreeJson();
    Console.WriteLine($"[3b] XCAF Assembly Tree JSON: {treeJson}");

    session.Tessellate(linearDeflection: 0.1, angularDeflection: 0.5);
    var faceMesh = session.GetFaceMesh();
    var edgeLines = session.GetEdgeLines();
    var vertexPoints = session.GetVertexPoints();
    Console.WriteLine($"[4] Tessellated: {faceMesh.Positions.Length / 3} mesh verts, {faceMesh.Indices.Length / 3} triangles, {faceMesh.FaceRanges.Length} faces; {edgeLines.EdgeRanges.Length} edges; {vertexPoints.VertexIds.Length} B-Rep vertices");
    if (vertexPoints.VertexIds.Length != stats.VertexCount)
    {
        throw new Exception($"Vertex count mismatch: expected {stats.VertexCount}, got {vertexPoints.VertexIds.Length}");
    }
    var v1 = session.InspectVertex(1);
    Console.WriteLine($"[4b] Vertex #1: Pos=({v1.Position[0]:F2}, {v1.Position[1]:F2}, {v1.Position[2]:F2}), Tol={v1.Tolerance:G3}, Edges={v1.IncidentEdgeCount}, Faces={v1.IncidentFaceCount}");
    if (v1.IncidentEdgeCount <= 0 || v1.IncidentFaceCount <= 0)
    {
        throw new Exception($"Unexpected vertex adjacency: edges={v1.IncidentEdgeCount}, faces={v1.IncidentFaceCount}");
    }
    int boxCornersChecked = 0;
    for (int vid = 1; vid <= stats.VertexCount; vid++)
    {
        var vi = session.InspectVertex(vid);
        bool isBoxCorner =
            (Math.Abs(vi.Position[0]) < 1e-4 || Math.Abs(vi.Position[0] - 100.0) < 1e-4) &&
            (Math.Abs(vi.Position[1]) < 1e-4 || Math.Abs(vi.Position[1] - 60.0) < 1e-4) &&
            (Math.Abs(vi.Position[2]) < 1e-4 || Math.Abs(vi.Position[2] - 30.0) < 1e-4);
        if (isBoxCorner)
        {
            boxCornersChecked++;
            if (vi.IncidentEdgeCount != 3 || vi.IncidentFaceCount != 3)
            {
                throw new Exception($"Box corner Vertex #{vid} expected 3 edges & 3 faces (unique ancestors), got edges={vi.IncidentEdgeCount}, faces={vi.IncidentFaceCount}");
            }
        }
    }
    if (boxCornersChecked != 8)
    {
        throw new Exception($"Expected 8 box corner vertices, found {boxCornersChecked}");
    }
    var vDist = session.MeasureMinDistance(new EntityRef(EntityKind.Vertex, 1), new EntityRef(EntityKind.Vertex, 2));
    Console.WriteLine($"[4c] Vertex #1 <-> Vertex #2 MinDist={vDist.Distance:F4} mm");
    foreach (var fr in faceMesh.FaceRanges)
    {
        Console.WriteLine($"    FaceRange #{fr.FaceId} ({fr.SurfaceType}): RGBA=({fr.ColorRgba[0]:F2}, {fr.ColorRgba[1]:F2}, {fr.ColorRgba[2]:F2}, {fr.ColorRgba[3]:F2})");
    }

    int planeCount = 0, cylCount = 0;
    int firstPlaneId = -1, secondPlaneId = -1, cylFaceId = -1;
    Console.WriteLine("[5] Face Inspection:");
    for (int f = 1; f <= stats.FaceCount; f++)
    {
        var info = session.InspectFace(f);
        if (info.SurfaceType == SurfaceType.Plane)
        {
            planeCount++;
            if (firstPlaneId == -1) firstPlaneId = f;
            else if (secondPlaneId == -1) secondPlaneId = f;
        }
        else if (info.SurfaceType == SurfaceType.Cylinder)
        {
            cylCount++;
            cylFaceId = f;
        }
        Console.WriteLine($"    Face #{info.FaceId}: Type={info.SurfaceType}, Area={info.Area:F2} mm², Radius={info.Radius:F2}, Axis=({info.AxisDir[0]:F2},{info.AxisDir[1]:F2},{info.AxisDir[2]:F2})");
    }

    int lineCount = 0, circleCount = 0;
    Console.WriteLine("[6] Edge Inspection (summary):");
    for (int e = 1; e <= stats.EdgeCount; e++)
    {
        var einfo = session.InspectEdge(e);
        if (einfo.CurveType == CurveType.Line) lineCount++;
        else if (einfo.CurveType == CurveType.Circle) circleCount++;
    }
    Console.WriteLine($"    Lines={lineCount}, Circles={circleCount}, Other={stats.EdgeCount - lineCount - circleCount}");

    if (firstPlaneId > 0 && secondPlaneId > 0)
    {
        var dist = session.MeasureMinDistance(new EntityRef(EntityKind.Face, firstPlaneId), new EntityRef(EntityKind.Face, secondPlaneId));
        var angle = session.MeasureAngle(new EntityRef(EntityKind.Face, firstPlaneId), new EntityRef(EntityKind.Face, secondPlaneId));
        Console.WriteLine($"[7] Measure Face #{firstPlaneId} <-> Face #{secondPlaneId}: MinDist={dist.Distance:F4} mm, Angle={angle.Degrees:F2}°");
    }

    var mass = session.MeasureMassProps();
    // Expected volume: 100*60*30 - pi*10^2*30 = 180000 - 9424.778 = 170575.222 mm^3
    Console.WriteLine($"[8] Mass Props: Volume={mass.Volume:F3} mm³ (Expected ~170575.222), Area={mass.SurfaceArea:F3} mm², CoM=({mass.CenterOfMass[0]:F2}, {mass.CenterOfMass[1]:F2}, {mass.CenterOfMass[2]:F2})");

    if (planeCount != 6 || cylCount != 1 || circleCount != 2)
    {
        throw new Exception($"Unexpected topology counts: planes={planeCount}, cylinders={cylCount}, circles={circleCount}");
    }
    if (Math.Abs(mass.Volume - 170575.222) > 1.0)
    {
        throw new Exception($"Volume mismatch: got {mass.Volume}");
    }

    // Verify Unicode / CJK file path loading (critical for Windows double-click file association)
    var unicodeDir = Path.Combine(Path.GetTempPath(), "CADViewer_中文路径测试");
    Directory.CreateDirectory(unicodeDir);
    var unicodeStep = Path.Combine(unicodeDir, "测试零件 01.step");
    try
    {
        File.Copy(sampleStep, unicodeStep, overwrite: true);
        using var unicodeSession = new CadSession();
        unicodeSession.LoadStep(unicodeStep);
        var uStats = unicodeSession.GetModelStats();
        Console.WriteLine($"[9] Unicode Path Load OK: '{unicodeStep}' (Faces={uStats.FaceCount})");
        if (uStats.FaceCount != stats.FaceCount)
        {
            throw new Exception($"Unicode path face count mismatch: expected {stats.FaceCount}, got {uStats.FaceCount}");
        }
    }
    finally
    {
        try { Directory.Delete(unicodeDir, recursive: true); } catch { }
    }

    Console.WriteLine("ALL SMOKE CHECKS PASSED!");
}
