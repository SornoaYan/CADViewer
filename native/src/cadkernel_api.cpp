#include "cadkernel_api.h"

#include <cmath>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <sstream>
#include <string>
#include <unordered_map>
#include <vector>

#include <Bnd_Box.hxx>
#include <BRep_Tool.hxx>
#include <BRepAdaptor_Curve.hxx>
#include <BRepAdaptor_Surface.hxx>
#include <BRepAlgoAPI_Cut.hxx>
#include <BRepBndLib.hxx>
#include <BRepExtrema_DistShapeShape.hxx>
#include <BRepGProp.hxx>
#include <BRepMesh_IncrementalMesh.hxx>
#include <BRepPrimAPI_MakeBox.hxx>
#include <BRepPrimAPI_MakeCylinder.hxx>
#include <GCPnts_UniformDeflection.hxx>
#include <GProp_GProps.hxx>
#include <Poly_Triangulation.hxx>
#include <Quantity_Color.hxx>
#include <STEPCAFControl_Reader.hxx>
#include <STEPCAFControl_Writer.hxx>
#include <STEPControl_Reader.hxx>
#include <TCollection_AsciiString.hxx>
#include <TCollection_ExtendedString.hxx>
#include <TDF_ChildIterator.hxx>
#include <TDF_Label.hxx>
#include <TDF_LabelSequence.hxx>
#include <TDataStd_Name.hxx>
#include <TDocStd_Document.hxx>
#include <TopExp.hxx>
#include <TopExp_Explorer.hxx>
#include <TopLoc_Location.hxx>
#include <TopTools_IndexedDataMapOfShapeListOfShape.hxx>
#include <TopTools_IndexedMapOfShape.hxx>
#include <TopoDS.hxx>
#include <TopoDS_Builder.hxx>
#include <TopoDS_Compound.hxx>
#include <TopoDS_Edge.hxx>
#include <TopoDS_Face.hxx>
#include <TopoDS_Shape.hxx>
#include <TopoDS_Vertex.hxx>
#include <XCAFApp_Application.hxx>
#include <XCAFDoc_ColorTool.hxx>
#include <XCAFDoc_DocumentTool.hxx>
#include <XCAFDoc_ShapeTool.hxx>
#include <gp_Ax2.hxx>
#include <gp_Circ.hxx>
#include <gp_Cone.hxx>
#include <gp_Cylinder.hxx>
#include <gp_Dir.hxx>
#include <gp_Elips.hxx>
#include <gp_Lin.hxx>
#include <gp_Pln.hxx>
#include <gp_Pnt.hxx>
#include <gp_Sphere.hxx>
#include <gp_Torus.hxx>

namespace {

constexpr double kPi = 3.14159265358979323846;

struct RgbaColor {
    float r = 0.72f;
    float g = 0.76f;
    float b = 0.82f;
    float a = 1.0f;
    bool has_color = false;
};

struct SessionImpl {
    TopoDS_Shape root_shape;
    Handle(TDocStd_Document) xcaf_doc;
    bool has_model = false;

    TopTools_IndexedMapOfShape solids;
    TopTools_IndexedMapOfShape faces;
    TopTools_IndexedMapOfShape edges;
    TopTools_IndexedMapOfShape vertices;
    TopTools_IndexedDataMapOfShapeListOfShape vertex_edges;
    TopTools_IndexedDataMapOfShapeListOfShape vertex_faces;

    std::vector<RgbaColor> face_colors; // 1-based indexed by face_id (size = faces.Extent() + 1)
    std::string last_error;
    std::string assembly_json;

    // Tessellation buffers owned by session
    std::vector<float> face_positions;
    std::vector<float> face_normals;
    std::vector<uint32_t> face_indices;
    std::vector<ck_face_range_t> face_ranges;

    std::vector<float> edge_positions;
    std::vector<ck_edge_range_t> edge_ranges;

    std::vector<float> vertex_positions;
    std::vector<int32_t> vertex_ids;

    void clear_model() {
        root_shape.Nullify();
        if (!xcaf_doc.IsNull()) {
            xcaf_doc->Close();
            xcaf_doc.Nullify();
        }
        has_model = false;
        solids.Clear();
        faces.Clear();
        edges.Clear();
        vertices.Clear();
        vertex_edges.Clear();
        vertex_faces.Clear();
        face_colors.clear();
        assembly_json.clear();
        clear_mesh();
    }

    void clear_mesh() {
        face_positions.clear();
        face_normals.clear();
        face_indices.clear();
        face_ranges.clear();
        edge_positions.clear();
        edge_ranges.clear();
        vertex_positions.clear();
        vertex_ids.clear();
    }
};

std::string json_escape(const std::string& input) {
    std::ostringstream oss;
    for (unsigned char c : input) {
        switch (c) {
            case '\"': oss << "\\\""; break;
            case '\\': oss << "\\\\"; break;
            case '\b': oss << "\\b"; break;
            case '\f': oss << "\\f"; break;
            case '\n': oss << "\\n"; break;
            case '\r': oss << "\\r"; break;
            case '\t': oss << "\\t"; break;
            default:
                if (c < 0x20) {
                    oss << " ";
                } else {
                    oss << static_cast<char>(c);
                }
                break;
        }
    }
    return oss.str();
}

std::string get_label_name(const TDF_Label& label) {
    Handle(TDataStd_Name) name_attr;
    if (label.FindAttribute(TDataStd_Name::GetID(), name_attr)) {
        TCollection_AsciiString utf8(name_attr->Get());
        return std::string(utf8.ToCString());
    }
    return "";
}

bool try_get_label_color(const Handle(XCAFDoc_ColorTool)& color_tool, const TDF_Label& label, RgbaColor& out_color) {
    Quantity_Color c;
    if (color_tool->GetColor(label, XCAFDoc_ColorSurf, c) ||
        color_tool->GetColor(label, XCAFDoc_ColorGen, c) ||
        color_tool->GetColor(label, XCAFDoc_ColorCurv, c)) {
        out_color.r = static_cast<float>(c.Red());
        out_color.g = static_cast<float>(c.Green());
        out_color.b = static_cast<float>(c.Blue());
        out_color.a = 1.0f;
        out_color.has_color = true;
        return true;
    }
    return false;
}

bool try_get_shape_color(const Handle(XCAFDoc_ColorTool)& color_tool, const TopoDS_Shape& shape, RgbaColor& out_color) {
    Quantity_Color c;
    if (color_tool->GetColor(shape, XCAFDoc_ColorSurf, c) ||
        color_tool->GetColor(shape, XCAFDoc_ColorGen, c) ||
        color_tool->GetColor(shape, XCAFDoc_ColorCurv, c)) {
        out_color.r = static_cast<float>(c.Red());
        out_color.g = static_cast<float>(c.Green());
        out_color.b = static_cast<float>(c.Blue());
        out_color.a = 1.0f;
        out_color.has_color = true;
        return true;
    }
    return false;
}

void build_xcaf_node_json(
    SessionImpl* s,
    const Handle(XCAFDoc_ShapeTool)& shape_tool,
    const Handle(XCAFDoc_ColorTool)& color_tool,
    const TDF_Label& label,
    const TopLoc_Location& parent_loc,
    const RgbaColor& inherited_color,
    std::ostringstream& oss) {

    TDF_Label target_label = label;
    TopLoc_Location local_loc = shape_tool->GetLocation(label);
    TopLoc_Location world_loc = parent_loc * local_loc;

    std::string node_name = get_label_name(label);

    if (shape_tool->IsReference(label)) {
        TDF_Label ref_label;
        if (shape_tool->GetReferredShape(label, ref_label)) {
            target_label = ref_label;
            if (node_name.empty()) {
                node_name = get_label_name(ref_label);
            }
        }
    }

    if (node_name.empty()) {
        node_name = shape_tool->IsAssembly(target_label) ? "Assembly" : "Part";
    }

    RgbaColor node_color = inherited_color;
    RgbaColor own_color;
    if (try_get_label_color(color_tool, label, own_color) ||
        try_get_label_color(color_tool, target_label, own_color)) {
        node_color = own_color;
    }

    const bool is_assembly = shape_tool->IsAssembly(target_label);

    oss << "{\"name\":\"" << json_escape(node_name) << "\"";
    oss << ",\"kind\":\"" << (is_assembly ? "assembly" : "part") << "\"";
    oss << ",\"color\":[" << node_color.r << "," << node_color.g << "," << node_color.b << "," << node_color.a << "]";

    if (is_assembly) {
        oss << ",\"children\":[";
        TDF_LabelSequence comps;
        shape_tool->GetComponents(target_label, comps);
        for (Standard_Integer i = 1; i <= comps.Length(); ++i) {
            if (i > 1) oss << ",";
            build_xcaf_node_json(s, shape_tool, color_tool, comps.Value(i), world_loc, node_color, oss);
        }
        oss << "]";
    } else {
        // Map located faces to global 1-based face_id and propagate colors
        TopoDS_Shape part_shape = shape_tool->GetShape(target_label);
        if (!part_shape.IsNull()) {
            TopoDS_Shape located_shape = part_shape.Moved(world_loc);
            oss << ",\"faceIds\":[";
            bool first_face = true;
            for (TopExp_Explorer exp(located_shape, TopAbs_FACE); exp.More(); exp.Next()) {
                const TopoDS_Shape& f_world = exp.Current();
                int fid = s->faces.FindIndex(f_world);
                if (fid > 0 && fid < static_cast<int>(s->face_colors.size())) {
                    if (!first_face) oss << ",";
                    oss << fid;
                    first_face = false;

                    // Check face-specific color override on unlocated or located face
                    RgbaColor fcolor;
                    TopoDS_Shape f_unlocated = f_world.Moved(world_loc.Inverted());
                    if (try_get_shape_color(color_tool, f_unlocated, fcolor) ||
                        try_get_shape_color(color_tool, f_world, fcolor)) {
                        s->face_colors[fid] = fcolor;
                    } else if (node_color.has_color && !s->face_colors[fid].has_color) {
                        s->face_colors[fid] = node_color;
                    }
                }
            }
            oss << "]";
        }
        oss << ",\"children\":[]";
    }

    oss << "}";
}

ck_surface_type_t map_surface_type(GeomAbs_SurfaceType t) {
    switch (t) {
        case GeomAbs_Plane: return CK_SURF_PLANE;
        case GeomAbs_Cylinder: return CK_SURF_CYLINDER;
        case GeomAbs_Cone: return CK_SURF_CONE;
        case GeomAbs_Sphere: return CK_SURF_SPHERE;
        case GeomAbs_Torus: return CK_SURF_TORUS;
        case GeomAbs_BezierSurface: return CK_SURF_BEZIER;
        case GeomAbs_BSplineSurface: return CK_SURF_BSPLINE;
        case GeomAbs_SurfaceOfRevolution: return CK_SURF_REVOLUTION;
        case GeomAbs_SurfaceOfExtrusion: return CK_SURF_EXTRUSION;
        case GeomAbs_OffsetSurface: return CK_SURF_OFFSET;
        default: return CK_SURF_OTHER;
    }
}

ck_curve_type_t map_curve_type(GeomAbs_CurveType t) {
    switch (t) {
        case GeomAbs_Line: return CK_CURVE_LINE;
        case GeomAbs_Circle: return CK_CURVE_CIRCLE;
        case GeomAbs_Ellipse: return CK_CURVE_ELLIPSE;
        case GeomAbs_Hyperbola: return CK_CURVE_HYPERBOLA;
        case GeomAbs_Parabola: return CK_CURVE_PARABOLA;
        case GeomAbs_BezierCurve: return CK_CURVE_BEZIER;
        case GeomAbs_BSplineCurve: return CK_CURVE_BSPLINE;
        case GeomAbs_OffsetCurve: return CK_CURVE_OFFSET;
        default: return CK_CURVE_OTHER;
    }
}

bool resolve_entity(const SessionImpl* s, ck_entity_ref_t ref, TopoDS_Shape& out_shape) {
    if (!s || !s->has_model || ref.id <= 0) return false;
    switch (ref.kind) {
        case CK_ENTITY_VERTEX:
            if (ref.id > s->vertices.Extent()) return false;
            out_shape = s->vertices.FindKey(ref.id);
            return true;
        case CK_ENTITY_EDGE:
            if (ref.id > s->edges.Extent()) return false;
            out_shape = s->edges.FindKey(ref.id);
            return true;
        case CK_ENTITY_FACE:
            if (ref.id > s->faces.Extent()) return false;
            out_shape = s->faces.FindKey(ref.id);
            return true;
        case CK_ENTITY_SOLID:
            if (ref.id > s->solids.Extent()) return false;
            out_shape = s->solids.FindKey(ref.id);
            return true;
        default:
            return false;
    }
}

bool extract_direction(const SessionImpl* s, ck_entity_ref_t ref, gp_Dir& out_dir) {
    TopoDS_Shape shape;
    if (!resolve_entity(s, ref, shape)) return false;

    if (ref.kind == CK_ENTITY_FACE) {
        BRepAdaptor_Surface surf(TopoDS::Face(shape));
        switch (surf.GetType()) {
            case GeomAbs_Plane:
                out_dir = surf.Plane().Axis().Direction();
                return true;
            case GeomAbs_Cylinder:
                out_dir = surf.Cylinder().Axis().Direction();
                return true;
            case GeomAbs_Cone:
                out_dir = surf.Cone().Axis().Direction();
                return true;
            case GeomAbs_Torus:
                out_dir = surf.Torus().Axis().Direction();
                return true;
            default:
                return false;
        }
    } else if (ref.kind == CK_ENTITY_EDGE) {
        BRepAdaptor_Curve curve(TopoDS::Edge(shape));
        switch (curve.GetType()) {
            case GeomAbs_Line:
                out_dir = curve.Line().Direction();
                return true;
            case GeomAbs_Circle:
                out_dir = curve.Circle().Axis().Direction();
                return true;
            case GeomAbs_Ellipse:
                out_dir = curve.Ellipse().Axis().Direction();
                return true;
            default:
                return false;
        }
    }
    return false;
}

} // namespace

extern "C" {

CK_API const char* ck_get_version(void) {
    return "0.3.0-occt-xcaf";
}

CK_API ck_session_t ck_session_create(void) {
    return new SessionImpl();
}

CK_API void ck_session_destroy(ck_session_t session) {
    delete static_cast<SessionImpl*>(session);
}

CK_API const char* ck_get_last_error(ck_session_t session) {
    auto* s = static_cast<SessionImpl*>(session);
    return s ? s->last_error.c_str() : "Invalid session";
}

CK_API int32_t ck_load_step(ck_session_t session, const char* utf8_path) {
    auto* s = static_cast<SessionImpl*>(session);
    if (!s || !utf8_path || utf8_path[0] == '\0') {
        return CK_ERR_INVALID_ARG;
    }

    const auto fs_path = std::filesystem::u8path(utf8_path);
    std::ifstream probe(fs_path, std::ios::binary);
    if (!probe.good()) {
        s->last_error = std::string("STEP file not found: ") + utf8_path;
        return CK_ERR_FILE_NOT_FOUND;
    }
    probe.close();

    s->clear_model();

    Handle(XCAFApp_Application) app = XCAFApp_Application::GetApplication();
    Handle(TDocStd_Document) doc;
    app->NewDocument("MDTV-XCAF", doc);

    STEPCAFControl_Reader reader;
    reader.SetColorMode(Standard_True);
    reader.SetNameMode(Standard_True);
    reader.SetLayerMode(Standard_True);

    IFSelect_ReturnStatus status = reader.ReadFile(utf8_path);
    if (status != IFSelect_RetDone) {
        doc->Close();
        s->last_error = "Failed to read STEP file via STEPCAFControl_Reader.";
        return CK_ERR_LOAD_FAILED;
    }

    if (!reader.Transfer(doc)) {
        doc->Close();
        s->last_error = "Failed to transfer STEP document to XCAF.";
        return CK_ERR_LOAD_FAILED;
    }

    Handle(XCAFDoc_ShapeTool) shape_tool = XCAFDoc_DocumentTool::ShapeTool(doc->Main());
    Handle(XCAFDoc_ColorTool) color_tool = XCAFDoc_DocumentTool::ColorTool(doc->Main());

    TDF_LabelSequence free_shapes;
    shape_tool->GetFreeShapes(free_shapes);
    if (free_shapes.IsEmpty()) {
        doc->Close();
        s->last_error = "STEP file contained no transferable shapes.";
        return CK_ERR_LOAD_FAILED;
    }

    TopoDS_Compound root_compound;
    TopoDS_Builder builder;
    builder.MakeCompound(root_compound);
    for (Standard_Integer i = 1; i <= free_shapes.Length(); ++i) {
        TopoDS_Shape sh = shape_tool->GetShape(free_shapes.Value(i));
        if (!sh.IsNull()) {
            builder.Add(root_compound, sh);
        }
    }

    s->xcaf_doc = doc;
    s->root_shape = root_compound;
    s->has_model = true;

    TopExp::MapShapes(s->root_shape, TopAbs_SOLID, s->solids);
    TopExp::MapShapes(s->root_shape, TopAbs_FACE, s->faces);
    TopExp::MapShapes(s->root_shape, TopAbs_EDGE, s->edges);
    TopExp::MapShapes(s->root_shape, TopAbs_VERTEX, s->vertices);
    TopExp::MapShapesAndUniqueAncestors(s->root_shape, TopAbs_VERTEX, TopAbs_EDGE, s->vertex_edges, Standard_False);
    TopExp::MapShapesAndUniqueAncestors(s->root_shape, TopAbs_VERTEX, TopAbs_FACE, s->vertex_faces, Standard_False);

    s->face_colors.assign(static_cast<size_t>(s->faces.Extent() + 1), RgbaColor{});

    // Build full XCAF assembly tree JSON & populate per-face colors
    std::ostringstream oss;
    oss << "{\"name\":\"Root\",\"kind\":\"root\",\"children\":[";
    RgbaColor default_color;
    for (Standard_Integer i = 1; i <= free_shapes.Length(); ++i) {
        if (i > 1) oss << ",";
        build_xcaf_node_json(s, shape_tool, color_tool, free_shapes.Value(i), TopLoc_Location(), default_color, oss);
    }
    oss << "]}";
    s->assembly_json = oss.str();

    s->last_error.clear();
    return CK_OK;
}

CK_API int32_t ck_get_model_stats(ck_session_t session, ck_model_stats_t* out_stats) {
    auto* s = static_cast<SessionImpl*>(session);
    if (!s || !out_stats) return CK_ERR_INVALID_ARG;
    if (!s->has_model) return CK_ERR_NO_MODEL;

    std::memset(out_stats, 0, sizeof(*out_stats));
    out_stats->solid_count = s->solids.Extent();
    out_stats->face_count = s->faces.Extent();
    out_stats->edge_count = s->edges.Extent();
    out_stats->vertex_count = s->vertices.Extent();

    Bnd_Box box;
    BRepBndLib::Add(s->root_shape, box);
    if (!box.IsVoid()) {
        box.Get(
            out_stats->bbox_min[0], out_stats->bbox_min[1], out_stats->bbox_min[2],
            out_stats->bbox_max[0], out_stats->bbox_max[1], out_stats->bbox_max[2]);
    }
    return CK_OK;
}

CK_API const char* ck_get_assembly_tree_json(ck_session_t session) {
    auto* s = static_cast<SessionImpl*>(session);
    if (!s || !s->has_model) return "{}";
    return s->assembly_json.c_str();
}

CK_API int32_t ck_tessellate(ck_session_t session, double linear_deflection, double angular_deflection) {
    auto* s = static_cast<SessionImpl*>(session);
    if (!s) return CK_ERR_INVALID_ARG;
    if (!s->has_model) return CK_ERR_NO_MODEL;

    double lin_def = linear_deflection > 0.0 ? linear_deflection : 0.1;
    double ang_def = angular_deflection > 0.0 ? angular_deflection : 0.5;

    s->clear_mesh();

    BRepMesh_IncrementalMesh mesher(s->root_shape, lin_def, Standard_False, ang_def, Standard_True);
    mesher.Perform();

    for (int i = 1; i <= s->faces.Extent(); ++i) {
        const TopoDS_Face& face = TopoDS::Face(s->faces.FindKey(i));
        TopLoc_Location loc;
        Handle(Poly_Triangulation) tri = BRep_Tool::Triangulation(face, loc);
        if (tri.IsNull()) continue;

        BRepAdaptor_Surface surf(face, Standard_False);
        ck_surface_type_t stype = map_surface_type(surf.GetType());

        const gp_Trsf trsf = loc.Transformation();
        const bool reversed = (face.Orientation() == TopAbs_REVERSED);
        const uint32_t base_vertex = static_cast<uint32_t>(s->face_positions.size() / 3);
        const uint32_t index_offset = static_cast<uint32_t>(s->face_indices.size());

        const int nb_nodes = tri->NbNodes();
        const bool has_normals = tri->HasNormals();

        for (int n = 1; n <= nb_nodes; ++n) {
            gp_Pnt p = tri->Node(n).Transformed(trsf);
            s->face_positions.push_back(static_cast<float>(p.X()));
            s->face_positions.push_back(static_cast<float>(p.Y()));
            s->face_positions.push_back(static_cast<float>(p.Z()));

            if (has_normals) {
                gp_Dir dir = tri->Normal(n);
                dir.Transform(trsf);
                if (reversed) dir.Reverse();
                s->face_normals.push_back(static_cast<float>(dir.X()));
                s->face_normals.push_back(static_cast<float>(dir.Y()));
                s->face_normals.push_back(static_cast<float>(dir.Z()));
            } else {
                s->face_normals.push_back(0.0f);
                s->face_normals.push_back(0.0f);
                s->face_normals.push_back(1.0f);
            }
        }

        const int nb_tris = tri->NbTriangles();
        for (int t = 1; t <= nb_tris; ++t) {
            int n1, n2, n3;
            tri->Triangle(t).Get(n1, n2, n3);
            if (reversed) std::swap(n2, n3);
            s->face_indices.push_back(base_vertex + static_cast<uint32_t>(n1 - 1));
            s->face_indices.push_back(base_vertex + static_cast<uint32_t>(n2 - 1));
            s->face_indices.push_back(base_vertex + static_cast<uint32_t>(n3 - 1));
        }

        ck_face_range_t range{};
        range.face_id = i;
        range.surface_type = static_cast<int32_t>(stype);
        range.index_offset = index_offset;
        range.index_count = static_cast<uint32_t>(nb_tris * 3);

        const RgbaColor& col = (i < static_cast<int>(s->face_colors.size())) ? s->face_colors[i] : RgbaColor{};
        range.color_rgba[0] = col.r;
        range.color_rgba[1] = col.g;
        range.color_rgba[2] = col.b;
        range.color_rgba[3] = col.a;
        s->face_ranges.push_back(range);
    }

    for (int i = 1; i <= s->edges.Extent(); ++i) {
        const TopoDS_Edge& edge = TopoDS::Edge(s->edges.FindKey(i));
        if (BRep_Tool::Degenerated(edge)) continue;

        BRepAdaptor_Curve curve(edge);
        ck_curve_type_t ctype = map_curve_type(curve.GetType());

        GCPnts_UniformDeflection discretizer(curve, lin_def);
        if (!discretizer.IsDone() || discretizer.NbPoints() < 2) continue;

        const uint32_t vtx_offset = static_cast<uint32_t>(s->edge_positions.size() / 3);
        const int nb_pts = discretizer.NbPoints();
        for (int p_idx = 1; p_idx <= nb_pts; ++p_idx) {
            gp_Pnt pt = discretizer.Value(p_idx);
            s->edge_positions.push_back(static_cast<float>(pt.X()));
            s->edge_positions.push_back(static_cast<float>(pt.Y()));
            s->edge_positions.push_back(static_cast<float>(pt.Z()));
        }

        ck_edge_range_t erange{};
        erange.edge_id = i;
        erange.curve_type = static_cast<int32_t>(ctype);
        erange.vertex_offset = vtx_offset;
        erange.vertex_count = static_cast<uint32_t>(nb_pts);
        s->edge_ranges.push_back(erange);
    }

    s->vertex_positions.reserve(static_cast<size_t>(s->vertices.Extent()) * 3);
    s->vertex_ids.reserve(static_cast<size_t>(s->vertices.Extent()));
    for (int i = 1; i <= s->vertices.Extent(); ++i) {
        const TopoDS_Vertex& v = TopoDS::Vertex(s->vertices.FindKey(i));
        gp_Pnt p = BRep_Tool::Pnt(v);
        s->vertex_positions.push_back(static_cast<float>(p.X()));
        s->vertex_positions.push_back(static_cast<float>(p.Y()));
        s->vertex_positions.push_back(static_cast<float>(p.Z()));
        s->vertex_ids.push_back(i);
    }

    return CK_OK;
}

CK_API int32_t ck_get_face_mesh(ck_session_t session, ck_face_mesh_t* out_mesh) {
    auto* s = static_cast<SessionImpl*>(session);
    if (!s || !out_mesh) return CK_ERR_INVALID_ARG;
    if (!s->has_model) return CK_ERR_NO_MODEL;

    out_mesh->positions = s->face_positions.empty() ? nullptr : s->face_positions.data();
    out_mesh->normals = s->face_normals.empty() ? nullptr : s->face_normals.data();
    out_mesh->vertex_count = static_cast<uint32_t>(s->face_positions.size() / 3);
    out_mesh->indices = s->face_indices.empty() ? nullptr : s->face_indices.data();
    out_mesh->index_count = static_cast<uint32_t>(s->face_indices.size());
    out_mesh->face_ranges = s->face_ranges.empty() ? nullptr : s->face_ranges.data();
    out_mesh->face_range_count = static_cast<uint32_t>(s->face_ranges.size());
    return CK_OK;
}

CK_API int32_t ck_get_edge_lines(ck_session_t session, ck_edge_lines_t* out_lines) {
    auto* s = static_cast<SessionImpl*>(session);
    if (!s || !out_lines) return CK_ERR_INVALID_ARG;
    if (!s->has_model) return CK_ERR_NO_MODEL;

    out_lines->positions = s->edge_positions.empty() ? nullptr : s->edge_positions.data();
    out_lines->vertex_count = static_cast<uint32_t>(s->edge_positions.size() / 3);
    out_lines->edge_ranges = s->edge_ranges.empty() ? nullptr : s->edge_ranges.data();
    out_lines->edge_range_count = static_cast<uint32_t>(s->edge_ranges.size());
    return CK_OK;
}

CK_API int32_t ck_get_vertex_points(ck_session_t session, ck_vertex_points_t* out_points) {
    auto* s = static_cast<SessionImpl*>(session);
    if (!s || !out_points) return CK_ERR_INVALID_ARG;
    if (!s->has_model) return CK_ERR_NO_MODEL;

    out_points->positions = s->vertex_positions.empty() ? nullptr : s->vertex_positions.data();
    out_points->vertex_ids = s->vertex_ids.empty() ? nullptr : s->vertex_ids.data();
    out_points->vertex_count = static_cast<uint32_t>(s->vertex_ids.size());
    return CK_OK;
}

CK_API int32_t ck_inspect_face(ck_session_t session, int32_t face_id, ck_face_info_t* out_info) {
    auto* s = static_cast<SessionImpl*>(session);
    if (!s || !out_info) return CK_ERR_INVALID_ARG;
    if (!s->has_model) return CK_ERR_NO_MODEL;
    if (face_id <= 0 || face_id > s->faces.Extent()) return CK_ERR_INVALID_ENTITY;

    std::memset(out_info, 0, sizeof(*out_info));
    const TopoDS_Face& face = TopoDS::Face(s->faces.FindKey(face_id));
    BRepAdaptor_Surface surf(face);

    out_info->face_id = face_id;
    out_info->surface_type = static_cast<int32_t>(map_surface_type(surf.GetType()));
    out_info->u_min = surf.FirstUParameter();
    out_info->u_max = surf.LastUParameter();
    out_info->v_min = surf.FirstVParameter();
    out_info->v_max = surf.LastVParameter();

    GProp_GProps props;
    BRepGProp::SurfaceProperties(face, props);
    out_info->area = props.Mass();

    Bnd_Box box;
    BRepBndLib::Add(face, box);
    if (!box.IsVoid()) {
        box.Get(
            out_info->bbox_min[0], out_info->bbox_min[1], out_info->bbox_min[2],
            out_info->bbox_max[0], out_info->bbox_max[1], out_info->bbox_max[2]);
    }

    switch (surf.GetType()) {
        case GeomAbs_Plane: {
            gp_Pln pln = surf.Plane();
            gp_Pnt loc = pln.Location();
            gp_Dir dir = pln.Axis().Direction();
            out_info->location[0] = loc.X(); out_info->location[1] = loc.Y(); out_info->location[2] = loc.Z();
            out_info->axis_dir[0] = dir.X(); out_info->axis_dir[1] = dir.Y(); out_info->axis_dir[2] = dir.Z();
            break;
        }
        case GeomAbs_Cylinder: {
            gp_Cylinder cyl = surf.Cylinder();
            gp_Pnt loc = cyl.Location();
            gp_Dir dir = cyl.Axis().Direction();
            out_info->location[0] = loc.X(); out_info->location[1] = loc.Y(); out_info->location[2] = loc.Z();
            out_info->axis_dir[0] = dir.X(); out_info->axis_dir[1] = dir.Y(); out_info->axis_dir[2] = dir.Z();
            out_info->radius = cyl.Radius();
            break;
        }
        case GeomAbs_Cone: {
            gp_Cone cone = surf.Cone();
            gp_Pnt loc = cone.Location();
            gp_Dir dir = cone.Axis().Direction();
            out_info->location[0] = loc.X(); out_info->location[1] = loc.Y(); out_info->location[2] = loc.Z();
            out_info->axis_dir[0] = dir.X(); out_info->axis_dir[1] = dir.Y(); out_info->axis_dir[2] = dir.Z();
            out_info->radius = cone.RefRadius();
            out_info->semi_angle = cone.SemiAngle();
            break;
        }
        case GeomAbs_Sphere: {
            gp_Sphere sph = surf.Sphere();
            gp_Pnt loc = sph.Location();
            out_info->location[0] = loc.X(); out_info->location[1] = loc.Y(); out_info->location[2] = loc.Z();
            out_info->radius = sph.Radius();
            break;
        }
        case GeomAbs_Torus: {
            gp_Torus tor = surf.Torus();
            gp_Pnt loc = tor.Location();
            gp_Dir dir = tor.Axis().Direction();
            out_info->location[0] = loc.X(); out_info->location[1] = loc.Y(); out_info->location[2] = loc.Z();
            out_info->axis_dir[0] = dir.X(); out_info->axis_dir[1] = dir.Y(); out_info->axis_dir[2] = dir.Z();
            out_info->radius = tor.MajorRadius();
            out_info->minor_radius = tor.MinorRadius();
            break;
        }
        default:
            break;
    }

    return CK_OK;
}

CK_API int32_t ck_inspect_edge(ck_session_t session, int32_t edge_id, ck_edge_info_t* out_info) {
    auto* s = static_cast<SessionImpl*>(session);
    if (!s || !out_info) return CK_ERR_INVALID_ARG;
    if (!s->has_model) return CK_ERR_NO_MODEL;
    if (edge_id <= 0 || edge_id > s->edges.Extent()) return CK_ERR_INVALID_ENTITY;

    std::memset(out_info, 0, sizeof(*out_info));
    const TopoDS_Edge& edge = TopoDS::Edge(s->edges.FindKey(edge_id));
    BRepAdaptor_Curve curve(edge);

    out_info->edge_id = edge_id;
    out_info->curve_type = static_cast<int32_t>(map_curve_type(curve.GetType()));
    out_info->is_closed = BRep_Tool::IsClosed(edge) ? 1 : 0;

    GProp_GProps props;
    BRepGProp::LinearProperties(edge, props);
    out_info->length = props.Mass();

    gp_Pnt p_start = curve.Value(curve.FirstParameter());
    gp_Pnt p_end = curve.Value(curve.LastParameter());
    out_info->start_pt[0] = p_start.X(); out_info->start_pt[1] = p_start.Y(); out_info->start_pt[2] = p_start.Z();
    out_info->end_pt[0] = p_end.X(); out_info->end_pt[1] = p_end.Y(); out_info->end_pt[2] = p_end.Z();

    switch (curve.GetType()) {
        case GeomAbs_Line: {
            gp_Dir dir = curve.Line().Direction();
            out_info->axis_dir[0] = dir.X(); out_info->axis_dir[1] = dir.Y(); out_info->axis_dir[2] = dir.Z();
            break;
        }
        case GeomAbs_Circle: {
            gp_Circ circ = curve.Circle();
            gp_Pnt c = circ.Location();
            gp_Dir dir = circ.Axis().Direction();
            out_info->center[0] = c.X(); out_info->center[1] = c.Y(); out_info->center[2] = c.Z();
            out_info->axis_dir[0] = dir.X(); out_info->axis_dir[1] = dir.Y(); out_info->axis_dir[2] = dir.Z();
            out_info->radius = circ.Radius();
            break;
        }
        case GeomAbs_Ellipse: {
            gp_Elips el = curve.Ellipse();
            gp_Pnt c = el.Location();
            gp_Dir dir = el.Axis().Direction();
            out_info->center[0] = c.X(); out_info->center[1] = c.Y(); out_info->center[2] = c.Z();
            out_info->axis_dir[0] = dir.X(); out_info->axis_dir[1] = dir.Y(); out_info->axis_dir[2] = dir.Z();
            out_info->radius = el.MajorRadius();
            out_info->minor_radius = el.MinorRadius();
            break;
        }
        default:
            break;
    }

    return CK_OK;
}

CK_API int32_t ck_inspect_vertex(ck_session_t session, int32_t vertex_id, ck_vertex_info_t* out_info) {
    auto* s = static_cast<SessionImpl*>(session);
    if (!s || !out_info) return CK_ERR_INVALID_ARG;
    if (!s->has_model) return CK_ERR_NO_MODEL;
    if (vertex_id <= 0 || vertex_id > s->vertices.Extent()) return CK_ERR_INVALID_ENTITY;

    std::memset(out_info, 0, sizeof(*out_info));
    const TopoDS_Vertex& v = TopoDS::Vertex(s->vertices.FindKey(vertex_id));
    gp_Pnt p = BRep_Tool::Pnt(v);

    out_info->vertex_id = vertex_id;
    out_info->position[0] = p.X();
    out_info->position[1] = p.Y();
    out_info->position[2] = p.Z();
    out_info->tolerance = BRep_Tool::Tolerance(v);
    out_info->incident_edge_count = s->vertex_edges.Contains(v) ? s->vertex_edges.FindFromKey(v).Extent() : 0;
    out_info->incident_face_count = s->vertex_faces.Contains(v) ? s->vertex_faces.FindFromKey(v).Extent() : 0;
    return CK_OK;
}

CK_API int32_t ck_measure_min_distance(ck_session_t session, ck_entity_ref_t a, ck_entity_ref_t b, ck_distance_result_t* out_res) {
    auto* s = static_cast<SessionImpl*>(session);
    if (!s || !out_res) return CK_ERR_INVALID_ARG;
    if (!s->has_model) return CK_ERR_NO_MODEL;

    TopoDS_Shape shape_a, shape_b;
    if (!resolve_entity(s, a, shape_a) || !resolve_entity(s, b, shape_b)) {
        return CK_ERR_INVALID_ENTITY;
    }

    BRepExtrema_DistShapeShape dist_calc(shape_a, shape_b);
    if (!dist_calc.IsDone() || dist_calc.NbSolution() == 0) {
        s->last_error = "BRepExtrema_DistShapeShape found no solution.";
        return CK_ERR_MEASURE_FAILED;
    }

    gp_Pnt pa = dist_calc.PointOnShape1(1);
    gp_Pnt pb = dist_calc.PointOnShape2(1);
    out_res->distance = dist_calc.Value();
    out_res->pt_a[0] = pa.X(); out_res->pt_a[1] = pa.Y(); out_res->pt_a[2] = pa.Z();
    out_res->pt_b[0] = pb.X(); out_res->pt_b[1] = pb.Y(); out_res->pt_b[2] = pb.Z();
    out_res->delta[0] = pb.X() - pa.X();
    out_res->delta[1] = pb.Y() - pa.Y();
    out_res->delta[2] = pb.Z() - pa.Z();
    return CK_OK;
}

CK_API int32_t ck_measure_angle(ck_session_t session, ck_entity_ref_t a, ck_entity_ref_t b, ck_angle_result_t* out_res) {
    auto* s = static_cast<SessionImpl*>(session);
    if (!s || !out_res) return CK_ERR_INVALID_ARG;
    if (!s->has_model) return CK_ERR_NO_MODEL;

    gp_Dir dir_a, dir_b;
    if (!extract_direction(s, a, dir_a) || !extract_direction(s, b, dir_b)) {
        s->last_error = "Angle measurement requires planar/axial faces or linear/circular edges.";
        return CK_ERR_MEASURE_FAILED;
    }

    double rad = dir_a.Angle(dir_b);
    out_res->radians = rad;
    out_res->degrees = rad * (180.0 / kPi);
    return CK_OK;
}

CK_API int32_t ck_measure_mass_props(ck_session_t session, ck_mass_props_t* out_res) {
    auto* s = static_cast<SessionImpl*>(session);
    if (!s || !out_res) return CK_ERR_INVALID_ARG;
    if (!s->has_model) return CK_ERR_NO_MODEL;

    std::memset(out_res, 0, sizeof(*out_res));

    GProp_GProps surf_props;
    BRepGProp::SurfaceProperties(s->root_shape, surf_props);
    out_res->surface_area = surf_props.Mass();

    GProp_GProps vol_props;
    BRepGProp::VolumeProperties(s->root_shape, vol_props);
    out_res->volume = vol_props.Mass();
    gp_Pnt com = vol_props.CentreOfMass();
    out_res->center_of_mass[0] = com.X();
    out_res->center_of_mass[1] = com.Y();
    out_res->center_of_mass[2] = com.Z();
    return CK_OK;
}

CK_API int32_t ck_generate_sample_step(const char* utf8_output_path) {
    if (!utf8_output_path || utf8_output_path[0] == '\0') return CK_ERR_INVALID_ARG;

    // 100 x 60 x 30 mm mounting block with a central Ø20 mm through-hole, saved with XCAF name & colors
    TopoDS_Shape box = BRepPrimAPI_MakeBox(100.0, 60.0, 30.0).Shape();
    gp_Ax2 hole_axis(gp_Pnt(50.0, 30.0, -5.0), gp_Dir(0.0, 0.0, 1.0));
    TopoDS_Shape hole = BRepPrimAPI_MakeCylinder(hole_axis, 10.0, 40.0).Shape();
    TopoDS_Shape part = BRepAlgoAPI_Cut(box, hole).Shape();

    Handle(XCAFApp_Application) app = XCAFApp_Application::GetApplication();
    Handle(TDocStd_Document) doc;
    app->NewDocument("MDTV-XCAF", doc);

    Handle(XCAFDoc_ShapeTool) shape_tool = XCAFDoc_DocumentTool::ShapeTool(doc->Main());
    Handle(XCAFDoc_ColorTool) color_tool = XCAFDoc_DocumentTool::ColorTool(doc->Main());

    TDF_Label part_label = shape_tool->AddShape(part, Standard_False);
    TDataStd_Name::Set(part_label, TCollection_ExtendedString("MountingBlock_100x60x30"));

    // Steel blue body color
    color_tool->SetColor(part_label, Quantity_Color(0.24, 0.52, 0.78, Quantity_TOC_RGB), XCAFDoc_ColorGen);

    // Highlight the inner cylindrical hole face in anodized orange
    for (TopExp_Explorer exp(part, TopAbs_FACE); exp.More(); exp.Next()) {
        TopoDS_Face face = TopoDS::Face(exp.Current());
        BRepAdaptor_Surface surf(face);
        if (surf.GetType() == GeomAbs_Cylinder) {
            TDF_Label face_label = shape_tool->AddSubShape(part_label, face);
            if (!face_label.IsNull()) {
                color_tool->SetColor(face_label, Quantity_Color(0.92, 0.56, 0.18, Quantity_TOC_RGB), XCAFDoc_ColorSurf);
            }
        }
    }

    STEPCAFControl_Writer writer;
    writer.SetColorMode(Standard_True);
    writer.SetNameMode(Standard_True);
    if (!writer.Transfer(doc, STEPControl_AsIs)) {
        doc->Close();
        return CK_ERR_INTERNAL;
    }

    IFSelect_ReturnStatus status = writer.Write(utf8_output_path);
    doc->Close();
    return (status == IFSelect_RetDone) ? CK_OK : CK_ERR_INTERNAL;
}

} // extern "C"
