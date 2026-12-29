using System.Numerics;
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

    // [10] Multi-format tests: IGES, BREP, STL, OBJ, glTF
    var multiDir = Path.Combine(Path.GetTempPath(), "CADViewer_multiformat_test");
    Directory.CreateDirectory(multiDir);
    try
    {
        // 10a. IGES
        var igesPath = Path.Combine(multiDir, "demo_block.igs");
        CadSession.GenerateSampleFile(igesPath);
        using (var s = new CadSession())
        {
            s.LoadModel(igesPath);
            var st = s.GetModelStats();
            s.Tessellate();
            var m = s.GetFaceMesh();
            var mp = s.MeasureMassProps();
            int igPlanes = 0, igOther = 0;
            for (int f = 1; f <= st.FaceCount; f++)
            {
                var fi = s.InspectFace(f);
                if (fi.SurfaceType == SurfaceType.Plane) igPlanes++;
                else
                {
                    igOther++;
                    Console.WriteLine($"    IGES Face #{f}: Type={fi.SurfaceType}, Area={fi.Area:F2} mm²");
                }
            }
            Console.WriteLine($"[10a] IGES OK: Faces={st.FaceCount} (Planes={igPlanes}, Curved={igOther}), Tris={m.Indices.Length / 3}, Vol={mp.Volume:F2} mm³");
            if (st.FaceCount != 7 || igPlanes < 6 || igOther < 1 || Math.Abs(mp.Volume - 170575.222) > 1.0)
                throw new Exception($"IGES unexpected result: faces={st.FaceCount}, planes={igPlanes}, curved={igOther}, vol={mp.Volume}");
        }

        // 10b. BREP
        var brepPath = Path.Combine(multiDir, "demo_block.brep");
        CadSession.GenerateSampleFile(brepPath);
        using (var s = new CadSession())
        {
            s.LoadModel(brepPath);
            var st = s.GetModelStats();
            s.Tessellate();
            var mp = s.MeasureMassProps();
            Console.WriteLine($"[10b] BREP OK: Solids={st.SolidCount}, Faces={st.FaceCount}, Vol={mp.Volume:F2} mm³");
            if (st.FaceCount != 7 || Math.Abs(mp.Volume - 170575.222) > 1.0)
                throw new Exception($"BREP mismatch: faces={st.FaceCount}, vol={mp.Volume}");
        }

        // 10c. STL
        var stlPath = Path.Combine(multiDir, "demo_block.stl");
        CadSession.GenerateSampleFile(stlPath);
        using (var s = new CadSession())
        {
            s.LoadModel(stlPath);
            var st = s.GetModelStats();
            s.Tessellate();
            var m = s.GetFaceMesh();
            var fi = s.InspectFace(1);
            var mp = s.MeasureMassProps();
            Console.WriteLine($"[10c] STL OK: Faces={st.FaceCount}, Tris={m.Indices.Length / 3}, Type={fi.SurfaceType}, Area={mp.SurfaceArea:F1} mm², Vol={mp.Volume:F1} mm³");
            if (m.Indices.Length == 0 || fi.SurfaceType != SurfaceType.Mesh || Math.Abs(mp.Volume - 170575.222) > 4000.0)
                throw new Exception($"STL check failed: tris={m.Indices.Length / 3}, type={fi.SurfaceType}, vol={mp.Volume}");
        }

        // 10d. OBJ (20x20x20 mm closed cube)
        var objPath = Path.Combine(multiDir, "cube_20mm.obj");
        File.WriteAllText(objPath, """
            # 20mm cube
            v 0 0 0
            v 20 0 0
            v 20 20 0
            v 0 20 0
            v 0 0 20
            v 20 0 20
            v 20 20 20
            v 0 20 20
            f 1 3 2
            f 1 4 3
            f 5 6 7
            f 5 7 8
            f 1 2 6
            f 1 6 5
            f 2 3 7
            f 2 7 6
            f 3 4 8
            f 3 8 7
            f 4 1 5
            f 4 5 8
            """);
        using (var s = new CadSession())
        {
            s.LoadModel(objPath);
            var st = s.GetModelStats();
            s.Tessellate();
            var m = s.GetFaceMesh();
            var fi = s.InspectFace(1);
            var mp = s.MeasureMassProps();
            Console.WriteLine($"[10d] OBJ OK: Tris={m.Indices.Length / 3}, Type={fi.SurfaceType}, Area={mp.SurfaceArea:F1} mm², Vol={mp.Volume:F1} mm³");
            if (m.Indices.Length / 3 != 12 || fi.SurfaceType != SurfaceType.Mesh || Math.Abs(mp.SurfaceArea - 2400.0) > 1.0)
                throw new Exception($"OBJ check failed: tris={m.Indices.Length / 3}, area={mp.SurfaceArea}");
        }

        // 10e. glTF (embedded base64 10x10mm right triangle)
        var gltfPath = Path.Combine(multiDir, "tri_10mm.gltf");
        float[] triVerts = [0f, 0f, 0f, 10f, 0f, 0f, 0f, 10f, 0f];
        ushort[] triIdx = [0, 1, 2];
        byte[] bin = new byte[triVerts.Length * 4 + 8];
        Buffer.BlockCopy(triVerts, 0, bin, 0, triVerts.Length * 4);
        Buffer.BlockCopy(triIdx, 0, bin, triVerts.Length * 4, triIdx.Length * 2);
        string b64 = Convert.ToBase64String(bin);
        File.WriteAllText(gltfPath, $$"""
            {
              "asset": { "version": "2.0" },
              "scene": 0,
              "scenes": [{ "nodes": [0] }],
              "nodes": [{ "name": "TestTriangle", "mesh": 0 }],
              "meshes": [{ "name": "TriMesh", "primitives": [{ "attributes": { "POSITION": 0 }, "indices": 1 }] }],
              "buffers": [{ "uri": "data:application/octet-stream;base64,{{b64}}", "byteLength": {{bin.Length}} }],
              "bufferViews": [
                { "buffer": 0, "byteOffset": 0, "byteLength": 36, "target": 34962 },
                { "buffer": 0, "byteOffset": 36, "byteLength": 6, "target": 34963 }
              ],
              "accessors": [
                { "bufferView": 0, "componentType": 5126, "count": 3, "type": "VEC3", "min": [0,0,0], "max": [10,10,0] },
                { "bufferView": 1, "componentType": 5123, "count": 3, "type": "SCALAR" }
              ]
            }
            """);
        using (var s = new CadSession())
        {
            s.LoadModel(gltfPath);
            s.Tessellate();
            var m = s.GetFaceMesh();
            var fi = s.InspectFace(1);
            Console.WriteLine($"[10e] glTF OK: Tris={m.Indices.Length / 3}, Type={fi.SurfaceType}, Tree={s.GetAssemblyTreeJson()}");
            if (m.Indices.Length / 3 != 1 || fi.SurfaceType != SurfaceType.Mesh)
                throw new Exception($"glTF check failed: tris={m.Indices.Length / 3}, type={fi.SurfaceType}");
        }
    }
    finally
    {
        try { Directory.Delete(multiDir, recursive: true); } catch { }
    }

    // [11] Modeling, OSNAP, L1/L2 Scaling, Booleans, and Baked Multi-Format Export Roundtrip
    var modelDir = Path.Combine(Path.GetTempPath(), "CADViewer_modeling_roundtrip_test");
    Directory.CreateDirectory(modelDir);
    try
    {
        // [11a] Empty scene + all 5 primitives + OSNAP verification
        using (var s = new CadSession())
        {
            s.NewEmpty();
            int boxId = s.AddPrimitive(new PrimitiveSpec(PrimitiveKind.Box, 40, 30, 20, 0, Vector3.Zero, Vector3.UnitZ, Vector3.Zero, AnchorMode.BottomCenter, new Vector4(0.3f, 0.6f, 0.9f, 1f), "BaseBox"));
            int cylId = s.AddPrimitive(new PrimitiveSpec(PrimitiveKind.Cylinder, 10, 25, 0, 0, new Vector3(50, 0, 0), Vector3.UnitZ, Vector3.Zero, AnchorMode.BottomCenter, new Vector4(0.2f, 0.7f, 0.9f, 1f), "PinCyl"));
            int coneId = s.AddPrimitive(new PrimitiveSpec(PrimitiveKind.Cone, 12, 4, 22, 0, new Vector3(100, 0, 0), Vector3.UnitZ, Vector3.Zero, AnchorMode.BottomCenter, new Vector4(0.2f, 0.8f, 0.5f, 1f), "FrustumCone"));
            int sphId = s.AddPrimitive(new PrimitiveSpec(PrimitiveKind.Sphere, 12, 0, 0, 0, new Vector3(150, 0, 0), Vector3.UnitZ, Vector3.Zero, AnchorMode.BottomCenter, new Vector4(0.95f, 0.75f, 0.2f, 1f), "BallSphere"));
            int torId = s.AddPrimitive(new PrimitiveSpec(PrimitiveKind.Torus, 16, 4, 0, 0, new Vector3(210, 0, 0), Vector3.UnitZ, Vector3.Zero, AnchorMode.BottomCenter, new Vector4(0.75f, 0.45f, 0.95f, 1f), "RingTorus"));

            s.Tessellate();
            var mesh = s.GetFaceMesh();
            var snaps = s.GetSnapPoints();
            int vSnaps = snaps.Count(p => p.Kind == SnapKind.Vertex);
            int mSnaps = snaps.Count(p => p.Kind == SnapKind.EdgeMidpoint);
            int cSnaps = snaps.Count(p => p.Kind == SnapKind.CircleCenter);
            int fSnaps = snaps.Count(p => p.Kind == SnapKind.FaceCenter);

            // Verify BaseBox has exact top-right edge midpoint (20, 0, 20)
            bool foundTopRightMid = snaps.Any(p =>
                p.Kind == SnapKind.EdgeMidpoint &&
                p.NodeId == boxId &&
                Vector3.Distance(p.Position, new Vector3(20f, 0f, 20f)) < 1e-3f);
            bool foundCylTopCenter = snaps.Any(p =>
                p.Kind == SnapKind.CircleCenter &&
                p.NodeId == cylId &&
                Vector3.Distance(p.Position, new Vector3(50f, 0f, 25f)) < 1e-3f);

            Console.WriteLine($"[11a] 5 Primitives + OSNAP OK: Nodes=[{boxId},{cylId},{coneId},{sphId},{torId}], FaceRanges={mesh.FaceRanges.Length}, Snaps(V={vSnaps}, Mid={mSnaps}, Ctr={cSnaps}, Face={fSnaps})");
            if (!foundTopRightMid || !foundCylTopCenter || mesh.FaceRanges.Any(r => r.NodeId <= 0))
                throw new Exception($"OSNAP/NodeId verification failed: topRightMid={foundTopRightMid}, cylTopCenter={foundCylTopCenter}");

            // [11b] L1 Parametric Non-Uniform Box Scaling preserves 100% analytic Plane faces
            s.DeleteNode(cylId);
            s.DeleteNode(coneId);
            s.DeleteNode(sphId);
            s.DeleteNode(torId);
            s.SetNodeTransform(boxId, new TransformSpec(Vector3.Zero, Quaternion.Identity, new Vector3(1.5f, 2.0f, 0.5f), new Vector3(0, 0, 0)));
            s.Tessellate();
            var scaledBoxMesh = s.GetFaceMesh();
            var scaledBoxMass = s.MeasureMassProps();
            bool allPlanes = scaledBoxMesh.FaceRanges.All(r => r.SurfaceType == SurfaceType.Plane);
            Console.WriteLine($"[11b] L1 Parametric Box Non-Uniform Scale OK: Vol={scaledBoxMass.Volume:F2} mm³ (Expected 36000.00), AllAnalyticPlanes={allPlanes}");
            if (!allPlanes || Math.Abs(scaledBoxMass.Volume - 36000.0) > 1.0)
                throw new Exception($"L1 Box scale check failed: vol={scaledBoxMass.Volume}, allPlanes={allPlanes}");
        }

        // [11c] L2 Imported STEP Uniform vs Non-Uniform Scaling + Zero-Scale Guard
        using (var s = new CadSession())
        {
            s.LoadStep(sampleStep);
            var info = s.GetNodeInfo(1);
            // Uniform 2x scale => Cylinder preserved, volume x8
            s.SetNodeTransform(1, new TransformSpec(Vector3.Zero, Quaternion.Identity, new Vector3(2f, 2f, 2f), new Vector3(50, 30, 0)));
            s.Tessellate();
            var uniMesh = s.GetFaceMesh();
            var uniMass = s.MeasureMassProps();
            bool hasCylinderAfterUniform = uniMesh.FaceRanges.Any(r => r.SurfaceType == SurfaceType.Cylinder);
            Console.WriteLine($"[11c-1] L2 Uniform 2x Scale OK: Vol={uniMass.Volume:F2} mm³ (Expected ~1364601.78), PreservedCylinder={hasCylinderAfterUniform}");
            if (!hasCylinderAfterUniform || Math.Abs(uniMass.Volume - 170575.222 * 8.0) > 10.0)
                throw new Exception($"L2 Uniform scale check failed: vol={uniMass.Volume}, cyl={hasCylinderAfterUniform}");

            // Non-uniform 1.5x X scale (non-cumulative from base_shape!) => volume x1.5, valid NURBS
            s.SetNodeTransform(1, new TransformSpec(Vector3.Zero, Quaternion.Identity, new Vector3(1.5f, 1.0f, 1.0f), new Vector3(50, 30, 0)));
            s.Tessellate();
            var nonUniMesh = s.GetFaceMesh();
            var nonUniMass = s.MeasureMassProps();
            bool hasBspline = nonUniMesh.FaceRanges.Any(r => r.SurfaceType == SurfaceType.BSpline);
            Console.WriteLine($"[11c-2] L2 Non-Uniform 1.5x Scale OK (non-cumulative): Vol={nonUniMass.Volume:F2} mm³ (Expected ~255862.83), BSplineConverted={hasBspline}");
            if (!hasBspline || Math.Abs(nonUniMass.Volume - 170575.222 * 1.5) > 100.0)
                throw new Exception($"L2 Non-Uniform scale check failed: vol={nonUniMass.Volume}, bspline={hasBspline}");

            // Zero-scale safety guard
            bool rejectedZero = false;
            try
            {
                s.SetNodeTransform(1, new TransformSpec(Vector3.Zero, Quaternion.Identity, new Vector3(1f, 0f, 1f), Vector3.Zero));
            }
            catch (CadKernelException ex) when (ex.Status == KernelStatus.InvalidArg)
            {
                rejectedZero = true;
            }
            if (!rejectedZero) throw new Exception("Expected zero scale to be rejected with InvalidArg!");
            Console.WriteLine("[11c-3] Zero-Scale Guard OK: rejected with KernelStatus.InvalidArg");
        }

        // [11d] Boolean Cut (Box - Cylinder)
        using (var s = new CadSession())
        {
            s.NewEmpty();
            int b = s.AddPrimitive(new PrimitiveSpec(PrimitiveKind.Box, 60, 40, 20, 0, Vector3.Zero, Vector3.UnitZ, Vector3.Zero, AnchorMode.BottomCenter, new Vector4(0.4f, 0.6f, 0.8f, 1f), "Plate"));
            int c = s.AddPrimitive(new PrimitiveSpec(PrimitiveKind.Cylinder, 8, 30, 0, 0, new Vector3(0, 0, -5), Vector3.UnitZ, Vector3.Zero, AnchorMode.BottomCenter, new Vector4(0.9f, 0.4f, 0.3f, 1f), "HoleTool"));
            int cutId = s.BooleanOp(b, c, BooleanOpKind.Cut, keepTools: false);
            var cutMass = s.MeasureMassProps();
            double expected = 60.0 * 40.0 * 20.0 - Math.PI * 64.0 * 20.0; // 48000 - 4021.2386 = 43978.7614
            Console.WriteLine($"[11d] Boolean Cut OK: Node=#{cutId}, Vol={cutMass.Volume:F2} mm³ (Expected ~{expected:F2})");
            if (Math.Abs(cutMass.Volume - expected) > 1.5)
                throw new Exception($"Boolean Cut volume mismatch: got {cutMass.Volume}, expected {expected}");
        }

        // [11e] Baked Scaled Export + Visible-Only Filter + STEP Reload Roundtrip
        var expStep = Path.Combine(modelDir, "baked_assembly.step");
        var expIgs = Path.Combine(modelDir, "baked_assembly.igs");
        var expBrep = Path.Combine(modelDir, "baked_assembly.brep");
        var expStl = Path.Combine(modelDir, "baked_assembly.stl");
        var expGlb = Path.Combine(modelDir, "baked_assembly.glb");
        var expObj = Path.Combine(modelDir, "baked_assembly.obj");

        double expectedExportVol;
        using (var s = new CadSession())
        {
            s.NewEmpty();
            int b = s.AddPrimitive(new PrimitiveSpec(PrimitiveKind.Box, 40, 20, 10, 0, Vector3.Zero, Vector3.UnitZ, Vector3.Zero, AnchorMode.BottomCenter, new Vector4(0.3f, 0.6f, 0.9f, 1f), "ScaledBase"));
            s.SetNodeTransform(b, new TransformSpec(new Vector3(10, 0, 0), Quaternion.Identity, new Vector3(1.5f, 1.5f, 2.0f), Vector3.Zero));
            // Scaled box dims: 60 x 30 x 20 => vol = 36000
            int pin = s.AddPrimitive(new PrimitiveSpec(PrimitiveKind.Cylinder, 5, 20, 0, 0, new Vector3(40, 0, 20), Vector3.UnitZ, Vector3.Zero, AnchorMode.BottomCenter, new Vector4(0.9f, 0.6f, 0.2f, 1f), "SnappedPin"));
            // Pin vol = pi * 25 * 20 = 1570.796
            int hiddenCone = s.AddPrimitive(new PrimitiveSpec(PrimitiveKind.Cone, 15, 0, 30, 0, new Vector3(-80, 0, 0), Vector3.UnitZ, Vector3.Zero, AnchorMode.BottomCenter, new Vector4(0.3f, 0.8f, 0.5f, 1f), "HiddenCone"));
            s.SetNodeMeta(hiddenCone, visible: false);

            expectedExportVol = 36000.0 + Math.PI * 25.0 * 20.0;
            var opts = new ExportOptions { VisibleOnly = 1, SkipMeshNodes = 0, LinearDeflection = 0.1, AngularDeflection = 0.5 };
            s.ExportModel(expStep, opts);
            s.ExportModel(expIgs, opts);
            s.ExportModel(expBrep, opts);
            s.ExportModel(expStl, opts);
            s.ExportModel(expGlb, opts);
            s.ExportModel(expObj, opts);
        }

        foreach (var p in new[] { expStep, expIgs, expBrep, expStl, expGlb, expObj })
        {
            if (!File.Exists(p) || new FileInfo(p).Length == 0)
                throw new Exception($"Exported file missing or empty: {p}");
        }

        // Reload exported STEP and verify baked scale & visible-only filter
        using (var reload = new CadSession())
        {
            reload.LoadModel(expStep);
            var rst = reload.GetModelStats();
            var rmass = reload.MeasureMassProps();
            Console.WriteLine($"[11e] Baked Multi-Format Export + STEP Reload OK: Solids={rst.SolidCount} (Expected 2, hidden cone excluded), Vol={rmass.Volume:F2} mm³ (Expected ~{expectedExportVol:F2})");
            if (rst.SolidCount != 2 || Math.Abs(rmass.Volume - expectedExportVol) > 2.0)
                throw new Exception($"STEP reload mismatch: solids={rst.SolidCount}, vol={rmass.Volume}, expected={expectedExportVol}");
        }

        // [11f] Mixed Mesh + B-Rep STEP export safety guard
        using (var s = new CadSession())
        {
            s.LoadModel(expStl); // pure mesh node
            int addedCyl = s.AddPrimitive(new PrimitiveSpec(PrimitiveKind.Cylinder, 6, 15, 0, 0, Vector3.Zero, Vector3.UnitZ, Vector3.Zero, AnchorMode.BottomCenter, new Vector4(0.3f, 0.7f, 0.9f, 1f), "BrepPin"));
            var mixedStep = Path.Combine(modelDir, "mixed_test.step");
            bool blockedMixed = false;
            try
            {
                s.ExportModel(mixedStep, new ExportOptions { VisibleOnly = 1, SkipMeshNodes = 0, LinearDeflection = 0.1, AngularDeflection = 0.5 });
            }
            catch (CadKernelException ex) when (ex.Status == KernelStatus.Unsupported)
            {
                blockedMixed = true;
            }
            if (!blockedMixed) throw new Exception("Expected mixed Mesh+BRep STEP export without skip_mesh_nodes to throw Unsupported!");

            // With skip_mesh_nodes=1, exports only the B-Rep cylinder cleanly
            s.ExportModel(mixedStep, new ExportOptions { VisibleOnly = 1, SkipMeshNodes = 1, LinearDeflection = 0.1, AngularDeflection = 0.5 });
            using (var check = new CadSession())
            {
                check.LoadModel(mixedStep);
                var cMass = check.MeasureMassProps();
                double cylVol = Math.PI * 36.0 * 15.0;
                if (Math.Abs(cMass.Volume - cylVol) > 2.0)
                    throw new Exception($"Skipped-mesh STEP volume mismatch: got {cMass.Volume}, expected {cylVol}");
            }
            Console.WriteLine($"[11f] Mixed Mesh+BRep STEP Export Guard OK (blocked without skip_mesh_nodes, succeeded with skip_mesh_nodes=1 on Node #{addedCyl})");
        }
    }
    finally
    {
        try { Directory.Delete(modelDir, recursive: true); } catch { }
    }

    Console.WriteLine("ALL SMOKE CHECKS PASSED!");
}
