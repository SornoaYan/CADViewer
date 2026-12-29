#include "cadkernel_api.h"

#include <algorithm>
#include <array>
#include <cctype>
#include <cmath>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <sstream>
#include <string>
#include <unordered_map>
#include <vector>

#include <Bnd_Box.hxx>
#include <BRep_Builder.hxx>
#include <BRep_Tool.hxx>
#include <BRepAdaptor_Curve.hxx>
#include <BRepAdaptor_Surface.hxx>
#include <BRepAlgoAPI_Common.hxx>
#include <BRepAlgoAPI_Cut.hxx>
#include <BRepAlgoAPI_Fuse.hxx>
#include <BRepBndLib.hxx>
#include <BRepBuilderAPI_GTransform.hxx>
#include <BRepBuilderAPI_Transform.hxx>
#include <BRepExtrema_DistShapeShape.hxx>
#include <BRepGProp.hxx>
#include <BRepLProp_SLProps.hxx>
#include <BRepMesh_IncrementalMesh.hxx>
#include <BRepPrimAPI_MakeBox.hxx>
#include <BRepPrimAPI_MakeCone.hxx>
#include <BRepPrimAPI_MakeCylinder.hxx>
#include <BRepPrimAPI_MakeSphere.hxx>
#include <BRepPrimAPI_MakeTorus.hxx>
#include <BRepTools.hxx>
#include <GCPnts_AbscissaPoint.hxx>
#include <GCPnts_UniformDeflection.hxx>
#include <GProp_GProps.hxx>
#include <IGESCAFControl_Reader.hxx>
#include <IGESCAFControl_Writer.hxx>
#include <IGESControl_Controller.hxx>
#include <Message_ProgressRange.hxx>
#include <NCollection_Sequence.hxx>
#include <Poly_Triangulation.hxx>
#include <Quantity_Color.hxx>
#include <Quantity_ColorRGBA.hxx>
#include <RWMesh_CoordinateSystem.hxx>
#include <RWGltf_CafReader.hxx>
#include <RWGltf_CafWriter.hxx>
#include <RWObj_CafReader.hxx>
#include <RWObj_CafWriter.hxx>
#include <RWStl.hxx>
#include <STEPCAFControl_Reader.hxx>
#include <STEPCAFControl_Writer.hxx>
#include <STEPControl_Reader.hxx>
#include <ShapeAnalysis_Surface.hxx>
#include <ShapeFix_Shape.hxx>
#include <StlAPI_Writer.hxx>
#include <Standard_Failure.hxx>
#include <TColStd_IndexedDataMapOfStringString.hxx>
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
#include <TopTools_ListIteratorOfListOfShape.hxx>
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
#include <XCAFDoc_VisMaterial.hxx>
#include <XCAFDoc_VisMaterialTool.hxx>
#include <gp_Ax2.hxx>
#include <gp_Circ.hxx>
#include <gp_Cone.hxx>
#include <gp_Cylinder.hxx>
#include <gp_Dir.hxx>
#include <gp_Elips.hxx>
#include <gp_GTrsf.hxx>
#include <gp_Lin.hxx>
#include <gp_Mat.hxx>
#include <gp_Pln.hxx>
#include <gp_Pnt.hxx>
#include <gp_Quaternion.hxx>
#include <gp_Sphere.hxx>
#include <gp_Torus.hxx>
#include <gp_Trsf.hxx>
#include <gp_Vec.hxx>

namespace {

constexpr double kPi = 3.14159265358979323846;
constexpr double kMinScale = 1e-4;

struct RgbaColor {
    float r = 0.72f;
    float g = 0.76f;
    float b = 0.82f;
    float a = 1.0f;
    bool has_color = false;
};

ck_transform_t make_identity_transform() {
    ck_transform_t t{};
    t.translation[0] = 0.0; t.translation[1] = 0.0; t.translation[2] = 0.0;
    t.rotation_quat[0] = 0.0; t.rotation_quat[1] = 0.0; t.rotation_quat[2] = 0.0; t.rotation_quat[3] = 1.0;
    t.scale[0] = 1.0; t.scale[1] = 1.0; t.scale[2] = 1.0;
    t.pivot[0] = 0.0; t.pivot[1] = 0.0; t.pivot[2] = 0.0;
    return t;
}

bool is_identity_transform(const ck_transform_t& t) {
    const double eps = 1e-7;
    bool zero_t = std::abs(t.translation[0]) < eps && std::abs(t.translation[1]) < eps && std::abs(t.translation[2]) < eps;
    bool unit_s = std::abs(t.scale[0] - 1.0) < eps && std::abs(t.scale[1] - 1.0) < eps && std::abs(t.scale[2] - 1.0) < eps;
    double qx = t.rotation_quat[0], qy = t.rotation_quat[1], qz = t.rotation_quat[2], qw = t.rotation_quat[3];
    double qlen = std::sqrt(qx * qx + qy * qy + qz * qz + qw * qw);
    if (qlen < eps) return zero_t && unit_s;
    qx /= qlen; qy /= qlen; qz /= qlen; qw /= qlen;
    bool id_q = std::abs(qx) < eps && std::abs(qy) < eps && std::abs(qz) < eps && std::abs(std::abs(qw) - 1.0) < eps;
    return zero_t && unit_s && id_q;
}

bool is_identity_rotation(const ck_transform_t& t) {
    const double eps = 1e-7;
    double qx = t.rotation_quat[0], qy = t.rotation_quat[1], qz = t.rotation_quat[2], qw = t.rotation_quat[3];
    double qlen = std::sqrt(qx * qx + qy * qy + qz * qz + qw * qw);
    if (qlen < eps) return true;
    qx /= qlen; qy /= qlen; qz /= qlen; qw /= qlen;
    return std::abs(qx) < eps && std::abs(qy) < eps && std::abs(qz) < eps && std::abs(std::abs(qw) - 1.0) < eps;
}

bool is_uniform_scale(const ck_transform_t& t) {
    return std::abs(t.scale[0] - t.scale[1]) < 1e-6 && std::abs(t.scale[1] - t.scale[2]) < 1e-6;
}

bool validate_transform(const ck_transform_t& t, std::string& err) {
    for (int i = 0; i < 3; ++i) {
        if (!std::isfinite(t.scale[i]) || t.scale[i] <= kMinScale) {
            err = "Scale components must be finite and greater than 1e-4 to avoid OCCT degeneration.";
            return false;
        }
        if (!std::isfinite(t.translation[i]) || !std::isfinite(t.pivot[i])) {
            err = "Translation and pivot components must be finite.";
            return false;
        }
    }
    return true;
}

gp_Quaternion make_normalized_quat(const double q[4]) {
    double qx = q[0], qy = q[1], qz = q[2], qw = q[3];
    double len = std::sqrt(qx * qx + qy * qy + qz * qz + qw * qw);
    if (len < 1e-12) return gp_Quaternion(0.0, 0.0, 0.0, 1.0);
    return gp_Quaternion(qx / len, qy / len, qz / len, qw / len);
}

struct SceneNode {
    int32_t node_id = 0;
    std::string name;
    RgbaColor color;
    bool visible = true;
    bool is_mesh_only = false;
    bool is_parametric = false;

    ck_primitive_desc_t prim_desc{};
    ck_transform_t transform = make_identity_transform();

    TopoDS_Shape base_shape;
    TopoDS_Shape effective_shape;

    // 1-based face color overrides aligned to TopExp::MapShapes(base_shape, TopAbs_FACE)
    TopTools_IndexedMapOfShape base_faces;
    std::vector<RgbaColor> base_face_colors;

    // 1-based face color overrides aligned to TopExp::MapShapes(effective_shape, TopAbs_FACE)
    TopTools_IndexedMapOfShape effective_faces;
    std::vector<RgbaColor> effective_face_colors;

    double base_bbox_min[3] = {0, 0, 0};
    double base_bbox_max[3] = {0, 0, 0};
    double bbox_min[3] = {0, 0, 0};
    double bbox_max[3] = {0, 0, 0};
};

struct SessionImpl {
    std::vector<SceneNode> nodes;
    int32_t next_node_id = 1;

    TopoDS_Shape root_shape;
    Handle(TDocStd_Document) xcaf_doc;
    bool has_model = false;
    bool is_mesh_only = false;

    TopTools_IndexedMapOfShape solids;
    TopTools_IndexedMapOfShape faces;
    TopTools_IndexedMapOfShape edges;
    TopTools_IndexedMapOfShape vertices;
    TopTools_IndexedDataMapOfShapeListOfShape vertex_edges;
    TopTools_IndexedDataMapOfShapeListOfShape vertex_faces;
    TopTools_IndexedDataMapOfShapeListOfShape edge_faces;

    std::vector<RgbaColor> face_colors; // 1-based indexed by face_id
    std::vector<int32_t> face_node_ids; // 1-based indexed by face_id
    std::vector<int32_t> edge_node_ids; // 1-based indexed by edge_id
    std::vector<int32_t> vertex_node_ids; // 1-based indexed by vertex_id

    std::string last_error;
    std::string assembly_json;

    // Tessellation & OSNAP buffers owned by session
    std::vector<float> face_positions;
    std::vector<float> face_normals;
    std::vector<uint32_t> face_indices;
    std::vector<ck_face_range_t> face_ranges;

    std::vector<float> edge_positions;
    std::vector<ck_edge_range_t> edge_ranges;

    std::vector<float> vertex_positions;
    std::vector<int32_t> vertex_ids;
    std::vector<int32_t> vertex_out_node_ids;

    std::vector<ck_snap_point_t> snap_points;

    void clear_model() {
        nodes.clear();
        next_node_id = 1;
        root_shape.Nullify();
        if (!xcaf_doc.IsNull()) {
            xcaf_doc->Close();
            xcaf_doc.Nullify();
        }
        has_model = false;
        is_mesh_only = false;
        solids.Clear();
        faces.Clear();
        edges.Clear();
        vertices.Clear();
        vertex_edges.Clear();
        vertex_faces.Clear();
        edge_faces.Clear();
        face_colors.clear();
        face_node_ids.clear();
        edge_node_ids.clear();
        vertex_node_ids.clear();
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
        vertex_out_node_ids.clear();
        snap_points.clear();
    }

    SceneNode* find_node(int32_t node_id) {
        for (auto& n : nodes) {
            if (n.node_id == node_id) return &n;
        }
        return nullptr;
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
                if (c < 0x20) oss << " ";
                else oss << static_cast<char>(c);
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

std::string to_lower_ext(const std::filesystem::path& p) {
    std::string ext = p.extension().u8string();
    std::transform(ext.begin(), ext.end(), ext.begin(), [](unsigned char c) {
        return static_cast<char>(std::tolower(c));
    });
    return ext;
}

bool face_has_analytical_surface(const TopoDS_Face& face) {
    TopLoc_Location loc;
    return !BRep_Tool::Surface(face, loc).IsNull();
}

bool shape_is_mesh_only(const TopoDS_Shape& shape) {
    if (shape.IsNull()) return false;
    bool has_face = false;
    for (TopExp_Explorer exp(shape, TopAbs_FACE); exp.More(); exp.Next()) {
        has_face = true;
        if (face_has_analytical_surface(TopoDS::Face(exp.Current()))) {
            return false;
        }
    }
    return has_face;
}

void compute_shape_bbox(const TopoDS_Shape& shape, bool use_triangulation, double bmin[3], double bmax[3]) {
    bmin[0] = bmin[1] = bmin[2] = 0.0;
    bmax[0] = bmax[1] = bmax[2] = 0.0;
    if (shape.IsNull()) return;
    Bnd_Box box;
    BRepBndLib::Add(shape, box, use_triangulation ? Standard_True : Standard_False);
    if (!box.IsVoid()) {
        box.Get(bmin[0], bmin[1], bmin[2], bmax[0], bmax[1], bmax[2]);
    }
}

bool try_get_label_color(
    const Handle(XCAFDoc_ColorTool)& color_tool,
    const Handle(XCAFDoc_VisMaterialTool)& vis_mat_tool,
    const TDF_Label& label,
    RgbaColor& out_color) {
    Quantity_Color c;
    if (!color_tool.IsNull() &&
        (color_tool->GetColor(label, XCAFDoc_ColorSurf, c) ||
         color_tool->GetColor(label, XCAFDoc_ColorGen, c) ||
         color_tool->GetColor(label, XCAFDoc_ColorCurv, c))) {
        out_color.r = static_cast<float>(c.Red());
        out_color.g = static_cast<float>(c.Green());
        out_color.b = static_cast<float>(c.Blue());
        out_color.a = 1.0f;
        out_color.has_color = true;
        return true;
    }
    if (!vis_mat_tool.IsNull()) {
        Handle(XCAFDoc_VisMaterial) mat = XCAFDoc_VisMaterialTool::GetShapeMaterial(label);
        if (!mat.IsNull() && !mat->IsEmpty()) {
            Quantity_ColorRGBA rgba = mat->BaseColor();
            out_color.r = static_cast<float>(rgba.GetRGB().Red());
            out_color.g = static_cast<float>(rgba.GetRGB().Green());
            out_color.b = static_cast<float>(rgba.GetRGB().Blue());
            out_color.a = static_cast<float>(rgba.Alpha());
            out_color.has_color = true;
            return true;
        }
    }
    return false;
}

bool try_get_shape_color(
    const Handle(XCAFDoc_ColorTool)& color_tool,
    const Handle(XCAFDoc_VisMaterialTool)& vis_mat_tool,
    const TopoDS_Shape& shape,
    RgbaColor& out_color) {
    Quantity_Color c;
    if (!color_tool.IsNull() &&
        (color_tool->GetColor(shape, XCAFDoc_ColorSurf, c) ||
         color_tool->GetColor(shape, XCAFDoc_ColorGen, c) ||
         color_tool->GetColor(shape, XCAFDoc_ColorCurv, c))) {
        out_color.r = static_cast<float>(c.Red());
        out_color.g = static_cast<float>(c.Green());
        out_color.b = static_cast<float>(c.Blue());
        out_color.a = 1.0f;
        out_color.has_color = true;
        return true;
    }
    if (!vis_mat_tool.IsNull()) {
        Handle(XCAFDoc_VisMaterial) mat = vis_mat_tool->GetShapeMaterial(shape);
        if (!mat.IsNull() && !mat->IsEmpty()) {
            Quantity_ColorRGBA rgba = mat->BaseColor();
            out_color.r = static_cast<float>(rgba.GetRGB().Red());
            out_color.g = static_cast<float>(rgba.GetRGB().Green());
            out_color.b = static_cast<float>(rgba.GetRGB().Blue());
            out_color.a = static_cast<float>(rgba.Alpha());
            out_color.has_color = true;
            return true;
        }
    }
    return false;
}

gp_Ax2 build_ax2_from_desc(const double origin[3], const double axis_z_in[3], const double axis_x_in[3]) {
    gp_Pnt p0(origin[0], origin[1], origin[2]);
    gp_Vec vz(axis_z_in[0], axis_z_in[1], axis_z_in[2]);
    if (vz.Magnitude() < 1e-9) {
        vz = gp_Vec(0.0, 0.0, 1.0);
    }
    gp_Dir dz(vz);

    gp_Vec vx(axis_x_in[0], axis_x_in[1], axis_x_in[2]);
    // Remove component parallel to dz
    vx = vx - gp_Vec(dz) * vx.Dot(gp_Vec(dz));
    if (vx.Magnitude() < 1e-9) {
        if (std::abs(dz.Z()) > 0.9999) {
            vx = gp_Vec(1.0, 0.0, 0.0);
        } else {
            vx = gp_Vec(0.0, 0.0, 1.0).Crossed(gp_Vec(dz));
        }
    }
    return gp_Ax2(p0, dz, gp_Dir(vx));
}

bool make_primitive_shape(const ck_primitive_desc_t& desc, TopoDS_Shape& out_shape, std::string& err) {
    try {
        gp_Ax2 ax2 = build_ax2_from_desc(desc.origin, desc.axis_z, desc.axis_x);
        const bool body_center = (desc.anchor_mode == CK_ANCHOR_BODY_CENTER);
        const gp_Vec z_dir(ax2.Direction());
        const gp_Vec x_dir(ax2.XDirection());
        const gp_Vec y_dir(ax2.YDirection());

        switch (desc.kind) {
            case CK_PRIM_BOX: {
                double L = desc.dims[0], W = desc.dims[1], H = desc.dims[2];
                if (L <= 1e-4 || W <= 1e-4 || H <= 1e-4) {
                    err = "Box dimensions L, W, H must be > 1e-4.";
                    return false;
                }
                double z0 = body_center ? -0.5 * H : 0.0;
                gp_Pnt corner = ax2.Location().Translated(x_dir * (-0.5 * L) + y_dir * (-0.5 * W) + z_dir * z0);
                gp_Ax2 box_ax2(corner, ax2.Direction(), ax2.XDirection());
                out_shape = BRepPrimAPI_MakeBox(box_ax2, L, W, H).Shape();
                return !out_shape.IsNull();
            }
            case CK_PRIM_CYLINDER: {
                double R = desc.dims[0], H = desc.dims[1];
                if (R <= 1e-4 || H <= 1e-4) {
                    err = "Cylinder dimensions R, H must be > 1e-4.";
                    return false;
                }
                gp_Ax2 cyl_ax2 = ax2;
                if (body_center) {
                    cyl_ax2.SetLocation(ax2.Location().Translated(z_dir * (-0.5 * H)));
                }
                out_shape = BRepPrimAPI_MakeCylinder(cyl_ax2, R, H).Shape();
                return !out_shape.IsNull();
            }
            case CK_PRIM_CONE: {
                double R1 = desc.dims[0], R2 = desc.dims[1], H = desc.dims[2];
                if (R1 < 0.0 || R2 < 0.0 || (R1 <= 1e-4 && R2 <= 1e-4) || std::abs(R1 - R2) < 1e-6 && R1 <= 1e-4 || H <= 1e-4) {
                    err = "Cone requires H > 1e-4 and at least one radius > 1e-4.";
                    return false;
                }
                gp_Ax2 cone_ax2 = ax2;
                if (body_center) {
                    cone_ax2.SetLocation(ax2.Location().Translated(z_dir * (-0.5 * H)));
                }
                if (std::abs(R1 - R2) < 1e-6) {
                    out_shape = BRepPrimAPI_MakeCylinder(cone_ax2, R1, H).Shape();
                } else {
                    out_shape = BRepPrimAPI_MakeCone(cone_ax2, R1, R2, H).Shape();
                }
                return !out_shape.IsNull();
            }
            case CK_PRIM_SPHERE: {
                double R = desc.dims[0];
                if (R <= 1e-4) {
                    err = "Sphere radius R must be > 1e-4.";
                    return false;
                }
                gp_Ax2 sph_ax2 = ax2;
                if (!body_center) {
                    sph_ax2.SetLocation(ax2.Location().Translated(z_dir * R));
                }
                out_shape = BRepPrimAPI_MakeSphere(sph_ax2, R).Shape();
                return !out_shape.IsNull();
            }
            case CK_PRIM_TORUS: {
                double Rmaj = desc.dims[0], Rmin = desc.dims[1];
                if (Rmaj <= 1e-4 || Rmin <= 1e-4 || Rmin >= Rmaj) {
                    err = "Torus requires Rmaj > Rmin > 1e-4.";
                    return false;
                }
                gp_Ax2 tor_ax2 = ax2;
                if (!body_center) {
                    tor_ax2.SetLocation(ax2.Location().Translated(z_dir * Rmin));
                }
                out_shape = BRepPrimAPI_MakeTorus(tor_ax2, Rmaj, Rmin).Shape();
                return !out_shape.IsNull();
            }
            default:
                err = "Unsupported primitive kind.";
                return false;
        }
    } catch (const Standard_Failure& ex) {
        err = std::string("OCCT exception creating primitive: ") +
              (ex.GetMessageString() ? ex.GetMessageString() : "unknown");
        return false;
    }
}

TopoDS_Shape transform_mesh_only_shape(const TopoDS_Shape& base_shape, const ck_transform_t& trsf) {
    gp_Quaternion q = make_normalized_quat(trsf.rotation_quat);
    gp_Mat rot_mat = q.GetMatrix();
    gp_Mat scale_mat;
    scale_mat.SetDiagonal(trsf.scale[0], trsf.scale[1], trsf.scale[2]);
    gp_Mat linear = rot_mat * scale_mat;

    gp_Mat inv_scale;
    inv_scale.SetDiagonal(1.0 / trsf.scale[0], 1.0 / trsf.scale[1], 1.0 / trsf.scale[2]);
    gp_Mat normal_mat = rot_mat * inv_scale;

    gp_XYZ pivot(trsf.pivot[0], trsf.pivot[1], trsf.pivot[2]);
    gp_XYZ trans(trsf.translation[0], trsf.translation[1], trsf.translation[2]);

    BRep_Builder builder;
    TopoDS_Compound out_comp;
    builder.MakeCompound(out_comp);

    for (TopExp_Explorer exp(base_shape, TopAbs_FACE); exp.More(); exp.Next()) {
        const TopoDS_Face& face = TopoDS::Face(exp.Current());
        TopLoc_Location loc;
        Handle(Poly_Triangulation) src = BRep_Tool::Triangulation(face, loc);
        if (src.IsNull() || src->NbTriangles() == 0) continue;

        gp_Trsf loc_trsf = loc.Transformation();
        Handle(Poly_Triangulation) dst = new Poly_Triangulation(
            src->NbNodes(), src->NbTriangles(), Standard_False, src->HasNormals());

        for (int i = 1; i <= src->NbNodes(); ++i) {
            gp_Pnt p = src->Node(i).Transformed(loc_trsf);
            gp_XYZ rel = p.XYZ() - pivot;
            gp_XYZ out_p = pivot + linear * rel + trans;
            dst->SetNode(i, gp_Pnt(out_p));

            if (src->HasNormals()) {
                gp_Dir nd = src->Normal(i);
                nd.Transform(loc_trsf);
                gp_XYZ nv = normal_mat * nd.XYZ();
                double nlen = nv.Modulus();
                if (nlen > 1e-12) {
                    dst->SetNormal(i, gp_Dir(nv / nlen));
                } else {
                    dst->SetNormal(i, gp_Dir(0.0, 0.0, 1.0));
                }
            }
        }

        for (int t = 1; t <= src->NbTriangles(); ++t) {
            dst->SetTriangle(t, src->Triangle(t));
        }

        TopoDS_Face new_face;
        builder.MakeFace(new_face, dst);
        if (face.Orientation() == TopAbs_REVERSED) {
            new_face.Reverse();
        }
        builder.Add(out_comp, new_face);
    }

    return out_comp;
}

bool rebuild_node_effective_shape(SceneNode& node, std::string& err) {
    if (!validate_transform(node.transform, err)) return false;

    if (node.base_shape.IsNull()) {
        err = "Node has null base_shape.";
        return false;
    }

    if (node.base_faces.IsEmpty()) {
        TopExp::MapShapes(node.base_shape, TopAbs_FACE, node.base_faces);
    }
    if (node.base_face_colors.size() != static_cast<size_t>(node.base_faces.Extent() + 1)) {
        node.base_face_colors.assign(static_cast<size_t>(node.base_faces.Extent() + 1), node.color);
    }

    compute_shape_bbox(node.base_shape, node.is_mesh_only, node.base_bbox_min, node.base_bbox_max);

    try {
        if (is_identity_transform(node.transform)) {
            node.effective_shape = node.base_shape;
            node.effective_faces.Clear();
            TopExp::MapShapes(node.effective_shape, TopAbs_FACE, node.effective_faces);
            node.effective_face_colors = node.base_face_colors;
            compute_shape_bbox(node.effective_shape, node.is_mesh_only, node.bbox_min, node.bbox_max);
            return true;
        }

        // L1 Parametric Folding: keep 100% analytic surfaces for axis-aligned Box / Cylinder / Sphere scaling!
        if (node.is_parametric && !node.is_mesh_only && is_identity_rotation(node.transform)) {
            const auto& d = node.prim_desc;
            const auto& t = node.transform;
            bool z_up_aligned = std::abs(d.axis_z[0]) < 1e-6 && std::abs(d.axis_z[1]) < 1e-6 && std::abs(std::abs(d.axis_z[2]) - 1.0) < 1e-6;
            bool x_aligned = (std::abs(d.axis_x[0]) < 1e-6 && std::abs(d.axis_x[1]) < 1e-6 && std::abs(d.axis_x[2]) < 1e-6) ||
                             (std::abs(std::abs(d.axis_x[0]) - 1.0) < 1e-6 && std::abs(d.axis_x[1]) < 1e-6 && std::abs(d.axis_x[2]) < 1e-6);

            bool can_fold = false;
            ck_primitive_desc_t folded = d;

            if (d.kind == CK_PRIM_BOX && z_up_aligned && x_aligned) {
                folded.dims[0] = d.dims[0] * t.scale[0];
                folded.dims[1] = d.dims[1] * t.scale[1];
                folded.dims[2] = d.dims[2] * t.scale[2];
                can_fold = true;
            } else if (d.kind == CK_PRIM_CYLINDER && z_up_aligned && std::abs(t.scale[0] - t.scale[1]) < 1e-6) {
                folded.dims[0] = d.dims[0] * t.scale[0];
                folded.dims[1] = d.dims[1] * t.scale[2];
                can_fold = true;
            } else if (d.kind == CK_PRIM_SPHERE && is_uniform_scale(t)) {
                folded.dims[0] = d.dims[0] * t.scale[0];
                can_fold = true;
            }

            if (can_fold) {
                for (int i = 0; i < 3; ++i) {
                    folded.origin[i] = t.pivot[i] + (d.origin[i] - t.pivot[i]) * t.scale[i] + t.translation[i];
                }
                TopoDS_Shape rebuilt;
                if (make_primitive_shape(folded, rebuilt, err)) {
                    node.effective_shape = rebuilt;
                    node.effective_faces.Clear();
                    TopExp::MapShapes(node.effective_shape, TopAbs_FACE, node.effective_faces);
                    node.effective_face_colors.assign(static_cast<size_t>(node.effective_faces.Extent() + 1), node.color);
                    compute_shape_bbox(node.effective_shape, false, node.bbox_min, node.bbox_max);
                    return true;
                }
            }
        }

        // Mesh-only path (STL / OBJ / glTF)
        if (node.is_mesh_only) {
            node.effective_shape = transform_mesh_only_shape(node.base_shape, node.transform);
            node.effective_faces.Clear();
            TopExp::MapShapes(node.effective_shape, TopAbs_FACE, node.effective_faces);
            node.effective_face_colors.assign(static_cast<size_t>(node.effective_faces.Extent() + 1), node.color);
            for (int i = 1; i <= node.effective_faces.Extent() && i <= node.base_faces.Extent(); ++i) {
                node.effective_face_colors[i] = node.base_face_colors[i];
            }
            compute_shape_bbox(node.effective_shape, true, node.bbox_min, node.bbox_max);
            return true;
        }

        // L2 General B-Rep Transform: Uniform => gp_Trsf (100% analytic), Non-Uniform => gp_GTrsf + ShapeFix
        const auto& t = node.transform;
        gp_Pnt pivot_pt(t.pivot[0], t.pivot[1], t.pivot[2]);
        gp_Quaternion q = make_normalized_quat(t.rotation_quat);

        if (is_uniform_scale(t)) {
            gp_Trsf t_to_origin;
            t_to_origin.SetTranslation(gp_Vec(-t.pivot[0], -t.pivot[1], -t.pivot[2]));

            gp_Trsf t_scale;
            t_scale.SetScale(gp_Pnt(0.0, 0.0, 0.0), t.scale[0]);

            gp_Trsf t_rot;
            t_rot.SetRotation(q);

            gp_Trsf t_back;
            t_back.SetTranslation(gp_Vec(t.pivot[0] + t.translation[0], t.pivot[1] + t.translation[1], t.pivot[2] + t.translation[2]));

            gp_Trsf combined = t_back * t_rot * t_scale * t_to_origin;
            // Always Copy = Standard_True so scaling is baked directly into B-Rep geometry (safe for STEP export!)
            BRepBuilderAPI_Transform xform(node.base_shape, combined, Standard_True);
            if (!xform.IsDone()) {
                err = "BRepBuilderAPI_Transform failed.";
                return false;
            }
            node.effective_shape = xform.Shape();
            node.effective_faces.Clear();
            TopExp::MapShapes(node.effective_shape, TopAbs_FACE, node.effective_faces);
            node.effective_face_colors.assign(static_cast<size_t>(node.effective_faces.Extent() + 1), node.color);

            for (int i = 1; i <= node.base_faces.Extent(); ++i) {
                const TopoDS_Shape& bf = node.base_faces.FindKey(i);
                const TopTools_ListOfShape& mod = xform.Modified(bf);
                for (TopTools_ListIteratorOfListOfShape it(mod); it.More(); it.Next()) {
                    int ef_id = node.effective_faces.FindIndex(it.Value());
                    if (ef_id > 0 && ef_id < static_cast<int>(node.effective_face_colors.size())) {
                        node.effective_face_colors[ef_id] = node.base_face_colors[i];
                    }
                }
            }
        } else {
            gp_Mat rot_mat = q.GetMatrix();
            gp_Mat scale_mat;
            scale_mat.SetDiagonal(t.scale[0], t.scale[1], t.scale[2]);
            gp_Mat linear = rot_mat * scale_mat;

            gp_XYZ piv(t.pivot[0], t.pivot[1], t.pivot[2]);
            gp_XYZ tr(t.translation[0], t.translation[1], t.translation[2]);
            gp_XYZ vec = piv + tr - linear * piv;

            gp_GTrsf gtrsf;
            gtrsf.SetVectorialPart(linear);
            gtrsf.SetTranslationPart(vec);

            BRepBuilderAPI_GTransform gxform(node.base_shape, gtrsf, Standard_True);
            if (!gxform.IsDone()) {
                err = "BRepBuilderAPI_GTransform failed.";
                return false;
            }

            TopoDS_Shape raw_shape = gxform.Shape();
            ShapeFix_Shape fixer(raw_shape);
            fixer.Perform();
            node.effective_shape = fixer.Shape();

            node.effective_faces.Clear();
            TopExp::MapShapes(node.effective_shape, TopAbs_FACE, node.effective_faces);
            node.effective_face_colors.assign(static_cast<size_t>(node.effective_faces.Extent() + 1), node.color);
            // Best-effort color preservation for non-uniform faces
            for (int i = 1; i <= node.effective_faces.Extent() && i <= node.base_faces.Extent(); ++i) {
                if (node.base_face_colors[i].has_color) {
                    node.effective_face_colors[i] = node.base_face_colors[i];
                }
            }
        }

        compute_shape_bbox(node.effective_shape, false, node.bbox_min, node.bbox_max);
        return true;
    } catch (const Standard_Failure& ex) {
        err = std::string("OCCT transform exception: ") +
              (ex.GetMessageString() ? ex.GetMessageString() : "unknown");
        return false;
    }
}

void rebuild_scene_index(SessionImpl* s) {
    s->solids.Clear();
    s->faces.Clear();
    s->edges.Clear();
    s->vertices.Clear();
    s->vertex_edges.Clear();
    s->vertex_faces.Clear();
    s->edge_faces.Clear();

    TopoDS_Compound root_compound;
    TopoDS_Builder builder;
    builder.MakeCompound(root_compound);

    bool any_mesh = false;
    bool any_brep = false;

    for (auto& node : s->nodes) {
        if (!node.effective_shape.IsNull()) {
            builder.Add(root_compound, node.effective_shape);
            if (node.is_mesh_only) any_mesh = true;
            else any_brep = true;
        }
    }

    s->root_shape = root_compound;
    s->is_mesh_only = (any_mesh && !any_brep);

    if (!s->nodes.empty()) {
        TopExp::MapShapes(s->root_shape, TopAbs_SOLID, s->solids);
        TopExp::MapShapes(s->root_shape, TopAbs_FACE, s->faces);
        TopExp::MapShapes(s->root_shape, TopAbs_EDGE, s->edges);
        TopExp::MapShapes(s->root_shape, TopAbs_VERTEX, s->vertices);
        TopExp::MapShapesAndUniqueAncestors(s->root_shape, TopAbs_VERTEX, TopAbs_EDGE, s->vertex_edges, Standard_False);
        TopExp::MapShapesAndUniqueAncestors(s->root_shape, TopAbs_VERTEX, TopAbs_FACE, s->vertex_faces, Standard_False);
        TopExp::MapShapesAndUniqueAncestors(s->root_shape, TopAbs_EDGE, TopAbs_FACE, s->edge_faces, Standard_False);
    }

    s->face_colors.assign(static_cast<size_t>(s->faces.Extent() + 1), RgbaColor{});
    s->face_node_ids.assign(static_cast<size_t>(s->faces.Extent() + 1), 0);
    s->edge_node_ids.assign(static_cast<size_t>(s->edges.Extent() + 1), 0);
    s->vertex_node_ids.assign(static_cast<size_t>(s->vertices.Extent() + 1), 0);

    // Build assembly JSON with nodeId, visibility, kind, color, bbox, faceIds
    std::ostringstream oss;
    oss << "{\"name\":\"Root\",\"kind\":\"root\",\"children\":[";

    for (size_t ni = 0; ni < s->nodes.size(); ++ni) {
        auto& node = s->nodes[ni];
        if (ni > 0) oss << ",";

        if (node.effective_faces.IsEmpty() && !node.effective_shape.IsNull()) {
            TopExp::MapShapes(node.effective_shape, TopAbs_FACE, node.effective_faces);
        }

        // Map node's faces, edges, vertices to global IDs & propagate per-face colors
        std::vector<int32_t> node_face_ids;
        for (int fi = 1; fi <= node.effective_faces.Extent(); ++fi) {
            int gfid = s->faces.FindIndex(node.effective_faces.FindKey(fi));
            if (gfid > 0 && gfid < static_cast<int>(s->face_node_ids.size())) {
                s->face_node_ids[gfid] = node.node_id;
                node_face_ids.push_back(gfid);
                if (fi < static_cast<int>(node.effective_face_colors.size()) && node.effective_face_colors[fi].has_color) {
                    s->face_colors[gfid] = node.effective_face_colors[fi];
                } else {
                    s->face_colors[gfid] = node.color;
                }
            }
        }
        if (!node.effective_shape.IsNull()) {
            for (TopExp_Explorer exp(node.effective_shape, TopAbs_EDGE); exp.More(); exp.Next()) {
                int geid = s->edges.FindIndex(exp.Current());
                if (geid > 0 && geid < static_cast<int>(s->edge_node_ids.size())) {
                    s->edge_node_ids[geid] = node.node_id;
                }
            }
            for (TopExp_Explorer exp(node.effective_shape, TopAbs_VERTEX); exp.More(); exp.Next()) {
                int gvid = s->vertices.FindIndex(exp.Current());
                if (gvid > 0 && gvid < static_cast<int>(s->vertex_node_ids.size())) {
                    s->vertex_node_ids[gvid] = node.node_id;
                }
            }
        }

        const char* kind_str = node.is_mesh_only ? "mesh" : (node.is_parametric ? "primitive" : "part");
        oss << "{\"nodeId\":" << node.node_id
            << ",\"name\":\"" << json_escape(node.name) << "\""
            << ",\"kind\":\"" << kind_str << "\""
            << ",\"visible\":" << (node.visible ? "true" : "false")
            << ",\"isParametric\":" << (node.is_parametric ? "true" : "false")
            << ",\"isMeshOnly\":" << (node.is_mesh_only ? "true" : "false")
            << ",\"color\":[" << node.color.r << "," << node.color.g << "," << node.color.b << "," << node.color.a << "]"
            << ",\"bbox\":[[" << node.bbox_min[0] << "," << node.bbox_min[1] << "," << node.bbox_min[2] << "],["
                              << node.bbox_max[0] << "," << node.bbox_max[1] << "," << node.bbox_max[2] << "]]"
            << ",\"faceIds\":[";
        for (size_t k = 0; k < node_face_ids.size(); ++k) {
            if (k > 0) oss << ",";
            oss << node_face_ids[k];
        }
        oss << "],\"children\":[]}";
    }

    oss << "]}";
    s->assembly_json = oss.str();
}

void collect_xcaf_nodes(
    SessionImpl* s,
    const Handle(XCAFDoc_ShapeTool)& shape_tool,
    const Handle(XCAFDoc_ColorTool)& color_tool,
    const Handle(XCAFDoc_VisMaterialTool)& vis_mat_tool,
    const TDF_Label& label,
    const TopLoc_Location& parent_loc,
    const RgbaColor& inherited_color,
    bool mesh_only_hint) {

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

    RgbaColor node_color = inherited_color;
    RgbaColor own_color;
    if (try_get_label_color(color_tool, vis_mat_tool, label, own_color) ||
        try_get_label_color(color_tool, vis_mat_tool, target_label, own_color)) {
        node_color = own_color;
    }

    if (shape_tool->IsAssembly(target_label)) {
        TDF_LabelSequence comps;
        shape_tool->GetComponents(target_label, comps);
        for (Standard_Integer i = 1; i <= comps.Length(); ++i) {
            collect_xcaf_nodes(s, shape_tool, color_tool, vis_mat_tool, comps.Value(i), world_loc, node_color, mesh_only_hint);
        }
        return;
    }

    TopoDS_Shape part_shape = shape_tool->GetShape(target_label);
    if (part_shape.IsNull()) return;
    TopoDS_Shape located_shape = part_shape.Moved(world_loc);

    SceneNode node;
    node.node_id = s->next_node_id++;
    node.name = node_name.empty() ? ("Part_" + std::to_string(node.node_id)) : node_name;
    node.color = node_color;
    node.visible = true;
    node.is_parametric = false;
    node.is_mesh_only = mesh_only_hint || shape_is_mesh_only(located_shape);
    node.base_shape = located_shape;
    node.effective_shape = located_shape;
    node.transform = make_identity_transform();

    TopExp::MapShapes(node.base_shape, TopAbs_FACE, node.base_faces);
    node.base_face_colors.assign(static_cast<size_t>(node.base_faces.Extent() + 1), node.color);

    for (int fi = 1; fi <= node.base_faces.Extent(); ++fi) {
        const TopoDS_Shape& f_world = node.base_faces.FindKey(fi);
        TopoDS_Shape f_unlocated = f_world.Moved(world_loc.Inverted());
        RgbaColor fcolor;
        if (try_get_shape_color(color_tool, vis_mat_tool, f_unlocated, fcolor) ||
            try_get_shape_color(color_tool, vis_mat_tool, f_world, fcolor)) {
            node.base_face_colors[fi] = fcolor;
        }
    }

    node.effective_faces = node.base_faces;
    node.effective_face_colors = node.base_face_colors;
    compute_shape_bbox(node.base_shape, node.is_mesh_only, node.base_bbox_min, node.base_bbox_max);
    std::memcpy(node.bbox_min, node.base_bbox_min, sizeof(node.bbox_min));
    std::memcpy(node.bbox_max, node.base_bbox_max, sizeof(node.bbox_max));

    s->nodes.push_back(std::move(node));
}

int32_t finalize_xcaf_document(SessionImpl* s, const Handle(TDocStd_Document)& doc, bool mesh_only_hint) {
    Handle(XCAFDoc_ShapeTool) shape_tool = XCAFDoc_DocumentTool::ShapeTool(doc->Main());
    Handle(XCAFDoc_ColorTool) color_tool = XCAFDoc_DocumentTool::ColorTool(doc->Main());
    Handle(XCAFDoc_VisMaterialTool) vis_mat_tool = XCAFDoc_DocumentTool::VisMaterialTool(doc->Main());

    TDF_LabelSequence free_shapes;
    shape_tool->GetFreeShapes(free_shapes);
    if (free_shapes.IsEmpty()) {
        doc->Close();
        s->last_error = "Model file contained no transferable shapes.";
        return CK_ERR_LOAD_FAILED;
    }

    s->xcaf_doc = doc;
    s->nodes.clear();
    s->next_node_id = 1;

    RgbaColor default_color;
    for (Standard_Integer i = 1; i <= free_shapes.Length(); ++i) {
        collect_xcaf_nodes(s, shape_tool, color_tool, vis_mat_tool, free_shapes.Value(i), TopLoc_Location(), default_color, mesh_only_hint);
    }

    if (s->nodes.empty()) {
        doc->Close();
        s->xcaf_doc.Nullify();
        s->last_error = "Model file contained no solid/face geometry.";
        return CK_ERR_LOAD_FAILED;
    }

    s->has_model = true;
    rebuild_scene_index(s);
    s->last_error.clear();
    return CK_OK;
}

bool compute_face_outward_normal_at(const TopoDS_Face& face, const gp_Pnt& pt, gp_Dir& out_dir) {
    if (!face_has_analytical_surface(face)) return false;
    try {
        BRepAdaptor_Surface surf(face, Standard_False);
        if (surf.GetType() == GeomAbs_Plane) {
            gp_Dir d = surf.Plane().Axis().Direction();
            if (face.Orientation() == TopAbs_REVERSED) d.Reverse();
            out_dir = d;
            return true;
        }
        TopLoc_Location loc;
        Handle(Geom_Surface) gs = BRep_Tool::Surface(face, loc);
        if (gs.IsNull()) return false;
        ShapeAnalysis_Surface sas(gs);
        gp_Pnt local_pt = pt.Transformed(loc.Inverted().Transformation());
        gp_Pnt2d uv = sas.ValueOfUV(local_pt, 1e-4);
        BRepLProp_SLProps props(surf, uv.X(), uv.Y(), 1, 1e-6);
        if (props.IsNormalDefined()) {
            gp_Dir d = props.Normal();
            if (face.Orientation() == TopAbs_REVERSED) d.Reverse();
            out_dir = d;
            return true;
        }
    } catch (const Standard_Failure&) {
    }
    return false;
}

gp_Dir dominant_normal_for_faces(const TopTools_ListOfShape& flist, const gp_Pnt& ref_pt) {
    gp_Dir best(0.0, 0.0, 1.0);
    double best_score = -1e9;
    for (TopTools_ListIteratorOfListOfShape it(flist); it.More(); it.Next()) {
        const TopoDS_Face& f = TopoDS::Face(it.Value());
        gp_Dir n;
        if (!compute_face_outward_normal_at(f, ref_pt, n)) continue;
        // Prefer upward (+Z) planar faces when choosing a placement normal on an edge/corner
        double score = n.Z() * 2.0;
        if (BRepAdaptor_Surface(f, Standard_False).GetType() == GeomAbs_Plane) score += 3.0;
        if (score > best_score) {
            best_score = score;
            best = n;
        }
    }
    return best;
}

void build_snap_points(SessionImpl* s) {
    s->snap_points.clear();
    if (s->nodes.empty()) return;

    auto push_snap = [&](ck_snap_kind_t kind, int32_t node_id, int32_t entity_id, const gp_Pnt& p, const gp_Dir& n) {
        // Deduplicate identical kind+node+position within 1e-3 mm
        for (const auto& ex : s->snap_points) {
            if (ex.kind == static_cast<int32_t>(kind) && ex.node_id == node_id) {
                double dx = ex.position[0] - p.X();
                double dy = ex.position[1] - p.Y();
                double dz = ex.position[2] - p.Z();
                if (dx * dx + dy * dy + dz * dz < 1e-6) return;
            }
        }
        ck_snap_point_t sp{};
        sp.kind = static_cast<int32_t>(kind);
        sp.node_id = node_id;
        sp.entity_id = entity_id;
        sp.position[0] = p.X(); sp.position[1] = p.Y(); sp.position[2] = p.Z();
        sp.normal[0] = n.X();   sp.normal[1] = n.Y();   sp.normal[2] = n.Z();
        s->snap_points.push_back(sp);
    };

    // 1. Vertices
    for (int i = 1; i <= s->vertices.Extent(); ++i) {
        const TopoDS_Vertex& v = TopoDS::Vertex(s->vertices.FindKey(i));
        gp_Pnt p = BRep_Tool::Pnt(v);
        gp_Dir n(0.0, 0.0, 1.0);
        if (s->vertex_faces.Contains(v)) {
            n = dominant_normal_for_faces(s->vertex_faces.FindFromKey(v), p);
        }
        int32_t nid = (i < static_cast<int>(s->vertex_node_ids.size())) ? s->vertex_node_ids[i] : 0;
        push_snap(CK_SNAP_VERTEX, nid, i, p, n);
    }

    // 2. Edge midpoints (true arc-length midpoint) & Circle centers
    for (int i = 1; i <= s->edges.Extent(); ++i) {
        const TopoDS_Edge& edge = TopoDS::Edge(s->edges.FindKey(i));
        if (BRep_Tool::Degenerated(edge)) continue;
        Standard_Real cf = 0.0, cl = 0.0;
        if (BRep_Tool::Curve(edge, cf, cl).IsNull()) continue;

        int32_t nid = (i < static_cast<int>(s->edge_node_ids.size())) ? s->edge_node_ids[i] : 0;
        try {
            BRepAdaptor_Curve curve(edge);
            GProp_GProps lp;
            BRepGProp::LinearProperties(edge, lp);
            double len = lp.Mass();

            if (curve.GetType() == GeomAbs_Circle) {
                gp_Circ c = curve.Circle();
                push_snap(CK_SNAP_CIRCLE_CENTER, nid, i, c.Location(), c.Axis().Direction());
            } else if (curve.GetType() == GeomAbs_Ellipse) {
                gp_Elips el = curve.Ellipse();
                push_snap(CK_SNAP_CIRCLE_CENTER, nid, i, el.Location(), el.Axis().Direction());
            }

            if (len > 1e-4) {
                gp_Pnt mid;
                bool ok = false;
                GCPnts_AbscissaPoint mid_algo(curve, len * 0.5, curve.FirstParameter());
                if (mid_algo.IsDone()) {
                    mid = curve.Value(mid_algo.Parameter());
                    ok = true;
                } else {
                    mid = curve.Value(0.5 * (curve.FirstParameter() + curve.LastParameter()));
                    ok = true;
                }
                if (ok) {
                    gp_Dir n(0.0, 0.0, 1.0);
                    if (s->edge_faces.Contains(edge)) {
                        n = dominant_normal_for_faces(s->edge_faces.FindFromKey(edge), mid);
                    }
                    push_snap(CK_SNAP_EDGE_MIDPOINT, nid, i, mid, n);
                }
            }
        } catch (const Standard_Failure&) {
        }
    }

    // 3. Face centers & Sphere/Torus centers
    for (int i = 1; i <= s->faces.Extent(); ++i) {
        const TopoDS_Face& face = TopoDS::Face(s->faces.FindKey(i));
        int32_t nid = (i < static_cast<int>(s->face_node_ids.size())) ? s->face_node_ids[i] : 0;
        try {
            if (!face_has_analytical_surface(face)) {
                double mn[3], mx[3];
                compute_shape_bbox(face, true, mn, mx);
                gp_Pnt c(0.5 * (mn[0] + mx[0]), 0.5 * (mn[1] + mx[1]), 0.5 * (mn[2] + mx[2]));
                push_snap(CK_SNAP_FACE_CENTER, nid, i, c, gp_Dir(0.0, 0.0, 1.0));
                continue;
            }

            BRepAdaptor_Surface surf(face, Standard_False);
            if (surf.GetType() == GeomAbs_Sphere) {
                push_snap(CK_SNAP_CIRCLE_CENTER, nid, i, surf.Sphere().Location(), gp_Dir(0.0, 0.0, 1.0));
            } else if (surf.GetType() == GeomAbs_Torus) {
                push_snap(CK_SNAP_CIRCLE_CENTER, nid, i, surf.Torus().Location(), surf.Torus().Axis().Direction());
            }

            GProp_GProps sp;
            BRepGProp::SurfaceProperties(face, sp);
            if (sp.Mass() > 1e-6) {
                gp_Pnt com = sp.CentreOfMass();
                gp_Dir n(0.0, 0.0, 1.0);
                compute_face_outward_normal_at(face, com, n);
                push_snap(CK_SNAP_FACE_CENTER, nid, i, com, n);
            }
        } catch (const Standard_Failure&) {
        }
    }
}

TopoDS_Shape build_sample_shape_and_doc(Handle(TDocStd_Document)& out_doc) {
    // 100 x 60 x 30 mm mounting block with a central Ø20 mm through-hole, saved with XCAF name & colors
    TopoDS_Shape box = BRepPrimAPI_MakeBox(100.0, 60.0, 30.0).Shape();
    gp_Ax2 hole_axis(gp_Pnt(50.0, 30.0, -5.0), gp_Dir(0.0, 0.0, 1.0));
    TopoDS_Shape hole = BRepPrimAPI_MakeCylinder(hole_axis, 10.0, 40.0).Shape();
    TopoDS_Shape part = BRepAlgoAPI_Cut(box, hole).Shape();

    Handle(XCAFApp_Application) app = XCAFApp_Application::GetApplication();
    app->NewDocument("MDTV-XCAF", out_doc);

    Handle(XCAFDoc_ShapeTool) shape_tool = XCAFDoc_DocumentTool::ShapeTool(out_doc->Main());
    Handle(XCAFDoc_ColorTool) color_tool = XCAFDoc_DocumentTool::ColorTool(out_doc->Main());

    TDF_Label part_label = shape_tool->AddShape(part, Standard_False);
    TDataStd_Name::Set(part_label, TCollection_ExtendedString("MountingBlock_100x60x30"));

    color_tool->SetColor(part_label, Quantity_Color(0.24, 0.52, 0.78, Quantity_TOC_RGB), XCAFDoc_ColorGen);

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

    return part;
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
        const TopoDS_Face face = TopoDS::Face(shape);
        if (!face_has_analytical_surface(face)) return false;
        BRepAdaptor_Surface surf(face);
        switch (surf.GetType()) {
            case GeomAbs_Plane: out_dir = surf.Plane().Axis().Direction(); return true;
            case GeomAbs_Cylinder: out_dir = surf.Cylinder().Axis().Direction(); return true;
            case GeomAbs_Cone: out_dir = surf.Cone().Axis().Direction(); return true;
            case GeomAbs_Torus: out_dir = surf.Torus().Axis().Direction(); return true;
            default: return false;
        }
    } else if (ref.kind == CK_ENTITY_EDGE) {
        BRepAdaptor_Curve curve(TopoDS::Edge(shape));
        switch (curve.GetType()) {
            case GeomAbs_Line: out_dir = curve.Line().Direction(); return true;
            case GeomAbs_Circle: out_dir = curve.Circle().Axis().Direction(); return true;
            case GeomAbs_Ellipse: out_dir = curve.Ellipse().Axis().Direction(); return true;
            default: return false;
        }
    }
    return false;
}

} // namespace

extern "C" {

CK_API const char* ck_get_version(void) {
    return "0.6.0-occt-modeling-osnap";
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

CK_API int32_t ck_session_new_empty(ck_session_t session) {
    auto* s = static_cast<SessionImpl*>(session);
    if (!s) return CK_ERR_INVALID_ARG;
    s->clear_model();
    s->has_model = true;
    rebuild_scene_index(s);
    s->last_error.clear();
    return CK_OK;
}

CK_API int32_t ck_load_model(ck_session_t session, const char* utf8_path) {
    auto* s = static_cast<SessionImpl*>(session);
    if (!s || !utf8_path || utf8_path[0] == '\0') {
        return CK_ERR_INVALID_ARG;
    }

    const auto fs_path = std::filesystem::u8path(utf8_path);
    std::ifstream probe(fs_path, std::ios::binary);
    if (!probe.good()) {
        s->last_error = std::string("Model file not found: ") + utf8_path;
        return CK_ERR_FILE_NOT_FOUND;
    }
    probe.close();

    const std::string ext = to_lower_ext(fs_path);
    s->clear_model();

    Handle(XCAFApp_Application) app = XCAFApp_Application::GetApplication();
    Handle(TDocStd_Document) doc;
    app->NewDocument("MDTV-XCAF", doc);

    try {
        if (ext == ".step" || ext == ".stp") {
            STEPCAFControl_Reader reader;
            reader.SetColorMode(Standard_True);
            reader.SetNameMode(Standard_True);
            reader.SetLayerMode(Standard_True);

            if (reader.ReadFile(utf8_path) != IFSelect_RetDone) {
                doc->Close();
                s->last_error = "Failed to read STEP file via STEPCAFControl_Reader.";
                return CK_ERR_LOAD_FAILED;
            }
            if (!reader.Transfer(doc)) {
                doc->Close();
                s->last_error = "Failed to transfer STEP document to XCAF.";
                return CK_ERR_LOAD_FAILED;
            }
            return finalize_xcaf_document(s, doc, false);
        }

        if (ext == ".igs" || ext == ".iges") {
            IGESCAFControl_Reader reader;
            reader.SetColorMode(Standard_True);
            reader.SetNameMode(Standard_True);
            reader.SetLayerMode(Standard_True);

            if (reader.ReadFile(utf8_path) != IFSelect_RetDone) {
                doc->Close();
                s->last_error = "Failed to read IGES file via IGESCAFControl_Reader.";
                return CK_ERR_LOAD_FAILED;
            }
            if (!reader.Transfer(doc)) {
                doc->Close();
                s->last_error = "Failed to transfer IGES document to XCAF.";
                return CK_ERR_LOAD_FAILED;
            }
            return finalize_xcaf_document(s, doc, false);
        }

        if (ext == ".brep" || ext == ".brp") {
            std::ifstream brep_stream(fs_path, std::ios::binary);
            TopoDS_Shape shape;
            BRep_Builder brep_builder;
            BRepTools::Read(shape, brep_stream, brep_builder);
            if (shape.IsNull()) {
                doc->Close();
                s->last_error = "Failed to read OCCT B-Rep file.";
                return CK_ERR_LOAD_FAILED;
            }

            Handle(XCAFDoc_ShapeTool) shape_tool = XCAFDoc_DocumentTool::ShapeTool(doc->Main());
            TDF_Label label = shape_tool->AddShape(shape, Standard_True);
            std::string stem = fs_path.stem().u8string();
            if (!stem.empty()) {
                TDataStd_Name::Set(label, TCollection_ExtendedString(stem.c_str(), Standard_True));
            }
            return finalize_xcaf_document(s, doc, false);
        }

        if (ext == ".stl") {
            NCollection_Sequence<Handle(Poly_Triangulation)> tris;
            RWStl::ReadFile(utf8_path, kPi / 2.0, tris);
            if (tris.IsEmpty()) {
                Handle(Poly_Triangulation) single = RWStl::ReadFile(utf8_path);
                if (!single.IsNull() && single->NbTriangles() > 0) {
                    tris.Append(single);
                }
            }
            if (tris.IsEmpty()) {
                doc->Close();
                s->last_error = "Failed to read STL mesh file (empty or invalid format).";
                return CK_ERR_LOAD_FAILED;
            }

            BRep_Builder brep_builder;
            TopoDS_Shape stl_shape;
            if (tris.Length() == 1) {
                TopoDS_Face face;
                brep_builder.MakeFace(face, tris.Value(1));
                stl_shape = face;
            } else {
                TopoDS_Compound comp;
                brep_builder.MakeCompound(comp);
                for (Standard_Integer i = 1; i <= tris.Length(); ++i) {
                    if (tris.Value(i).IsNull() || tris.Value(i)->NbTriangles() == 0) continue;
                    TopoDS_Face face;
                    brep_builder.MakeFace(face, tris.Value(i));
                    brep_builder.Add(comp, face);
                }
                stl_shape = comp;
            }

            Handle(XCAFDoc_ShapeTool) shape_tool = XCAFDoc_DocumentTool::ShapeTool(doc->Main());
            TDF_Label label = shape_tool->AddShape(stl_shape, Standard_False);
            std::string stem = fs_path.stem().u8string();
            if (!stem.empty()) {
                TDataStd_Name::Set(label, TCollection_ExtendedString(stem.c_str(), Standard_True));
            }
            return finalize_xcaf_document(s, doc, true);
        }

        if (ext == ".obj") {
            RWObj_CafReader reader;
            reader.SetDocument(doc);
            std::string stem = fs_path.stem().u8string();
            if (!stem.empty()) {
                reader.SetRootPrefix(TCollection_AsciiString(stem.c_str()));
            }
            if (!reader.Perform(TCollection_AsciiString(utf8_path), Message_ProgressRange())) {
                doc->Close();
                s->last_error = "Failed to read OBJ mesh file via RWObj_CafReader.";
                return CK_ERR_LOAD_FAILED;
            }
            return finalize_xcaf_document(s, doc, true);
        }

        if (ext == ".gltf" || ext == ".glb") {
            RWGltf_CafReader reader;
            reader.SetDocument(doc);
            reader.SetSystemCoordinateSystem(RWMesh_CoordinateSystem_Zup);
            reader.SetToSkipLateDataLoading(false);
            reader.SetToKeepLateData(false);
            if (!reader.Perform(TCollection_AsciiString(utf8_path), Message_ProgressRange())) {
                doc->Close();
                s->last_error = "Failed to read glTF/GLB mesh file via RWGltf_CafReader.";
                return CK_ERR_LOAD_FAILED;
            }
            return finalize_xcaf_document(s, doc, true);
        }

        doc->Close();
        s->last_error = std::string("Unsupported 3D model format: ") + (ext.empty() ? "(no extension)" : ext);
        return CK_ERR_LOAD_FAILED;
    } catch (const Standard_Failure& ex) {
        doc->Close();
        s->last_error = std::string("OCCT exception while loading model: ") +
                        (ex.GetMessageString() ? ex.GetMessageString() : "unknown error");
        return CK_ERR_LOAD_FAILED;
    }
}

CK_API int32_t ck_load_step(ck_session_t session, const char* utf8_path) {
    return ck_load_model(session, utf8_path);
}

CK_API int32_t ck_add_primitive(ck_session_t session, const ck_primitive_desc_t* desc, int32_t* out_node_id) {
    auto* s = static_cast<SessionImpl*>(session);
    if (!s || !desc || !out_node_id) return CK_ERR_INVALID_ARG;

    TopoDS_Shape shape;
    if (!make_primitive_shape(*desc, shape, s->last_error)) {
        return CK_ERR_INVALID_ARG;
    }

    SceneNode node;
    node.node_id = s->next_node_id++;
    if (desc->name_utf8 && desc->name_utf8[0] != '\0') {
        node.name = desc->name_utf8;
    } else {
        const char* prefix = "Primitive";
        switch (desc->kind) {
            case CK_PRIM_BOX: prefix = "Box"; break;
            case CK_PRIM_CYLINDER: prefix = "Cylinder"; break;
            case CK_PRIM_CONE: prefix = "Cone"; break;
            case CK_PRIM_SPHERE: prefix = "Sphere"; break;
            case CK_PRIM_TORUS: prefix = "Torus"; break;
            default: break;
        }
        node.name = std::string(prefix) + "_" + std::to_string(node.node_id);
    }

    node.color.r = desc->color_rgba[3] > 0.0f ? desc->color_rgba[0] : 0.36f;
    node.color.g = desc->color_rgba[3] > 0.0f ? desc->color_rgba[1] : 0.65f;
    node.color.b = desc->color_rgba[3] > 0.0f ? desc->color_rgba[2] : 0.94f;
    node.color.a = desc->color_rgba[3] > 0.0f ? desc->color_rgba[3] : 1.0f;
    node.color.has_color = true;
    node.visible = true;
    node.is_mesh_only = false;
    node.is_parametric = true;
    node.prim_desc = *desc;
    node.prim_desc.name_utf8 = nullptr;
    node.transform = make_identity_transform();
    node.base_shape = shape;
    node.effective_shape = shape;

    TopExp::MapShapes(node.base_shape, TopAbs_FACE, node.base_faces);
    node.base_face_colors.assign(static_cast<size_t>(node.base_faces.Extent() + 1), node.color);
    node.effective_faces = node.base_faces;
    node.effective_face_colors = node.base_face_colors;
    compute_shape_bbox(node.base_shape, false, node.base_bbox_min, node.base_bbox_max);
    std::memcpy(node.bbox_min, node.base_bbox_min, sizeof(node.bbox_min));
    std::memcpy(node.bbox_max, node.base_bbox_max, sizeof(node.bbox_max));

    int32_t created_id = node.node_id;
    s->nodes.push_back(std::move(node));
    s->has_model = true;
    rebuild_scene_index(s);

    *out_node_id = created_id;
    s->last_error.clear();
    return CK_OK;
}

CK_API int32_t ck_update_primitive(ck_session_t session, int32_t node_id, const ck_primitive_desc_t* desc) {
    auto* s = static_cast<SessionImpl*>(session);
    if (!s || !desc) return CK_ERR_INVALID_ARG;
    auto* node = s->find_node(node_id);
    if (!node) return CK_ERR_INVALID_ENTITY;
    if (!node->is_parametric) {
        s->last_error = "Target node is not a parametric primitive.";
        return CK_ERR_INVALID_ARG;
    }

    TopoDS_Shape shape;
    if (!make_primitive_shape(*desc, shape, s->last_error)) {
        return CK_ERR_INVALID_ARG;
    }

    node->prim_desc = *desc;
    node->prim_desc.name_utf8 = nullptr;
    if (desc->name_utf8 && desc->name_utf8[0] != '\0') {
        node->name = desc->name_utf8;
    }
    if (desc->color_rgba[3] > 0.0f) {
        node->color.r = desc->color_rgba[0];
        node->color.g = desc->color_rgba[1];
        node->color.b = desc->color_rgba[2];
        node->color.a = desc->color_rgba[3];
        node->color.has_color = true;
    }

    node->base_shape = shape;
    node->base_faces.Clear();
    TopExp::MapShapes(node->base_shape, TopAbs_FACE, node->base_faces);
    node->base_face_colors.assign(static_cast<size_t>(node->base_faces.Extent() + 1), node->color);

    if (!rebuild_node_effective_shape(*node, s->last_error)) {
        return CK_ERR_INTERNAL;
    }

    rebuild_scene_index(s);
    s->last_error.clear();
    return CK_OK;
}

CK_API int32_t ck_set_node_transform(ck_session_t session, int32_t node_id, const ck_transform_t* trsf) {
    auto* s = static_cast<SessionImpl*>(session);
    if (!s || !trsf) return CK_ERR_INVALID_ARG;
    auto* node = s->find_node(node_id);
    if (!node) return CK_ERR_INVALID_ENTITY;

    std::string err;
    if (!validate_transform(*trsf, err)) {
        s->last_error = err;
        return CK_ERR_INVALID_ARG;
    }

    ck_transform_t old_trsf = node->transform;
    node->transform = *trsf;
    if (!rebuild_node_effective_shape(*node, s->last_error)) {
        node->transform = old_trsf;
        return CK_ERR_INTERNAL;
    }

    rebuild_scene_index(s);
    s->last_error.clear();
    return CK_OK;
}

CK_API int32_t ck_get_node_info(ck_session_t session, int32_t node_id, ck_node_info_t* out_info) {
    auto* s = static_cast<SessionImpl*>(session);
    if (!s || !out_info) return CK_ERR_INVALID_ARG;
    auto* node = s->find_node(node_id);
    if (!node) return CK_ERR_INVALID_ENTITY;

    std::memset(out_info, 0, sizeof(*out_info));
    out_info->node_id = node->node_id;
    out_info->is_parametric = node->is_parametric ? 1 : 0;
    out_info->is_mesh_only = node->is_mesh_only ? 1 : 0;
    out_info->visible = node->visible ? 1 : 0;
    out_info->primitive_kind = node->is_parametric ? node->prim_desc.kind : 0;
    out_info->anchor_mode = node->is_parametric ? node->prim_desc.anchor_mode : 0;
    std::memcpy(out_info->dims, node->prim_desc.dims, sizeof(out_info->dims));
    std::memcpy(out_info->origin, node->prim_desc.origin, sizeof(out_info->origin));
    std::memcpy(out_info->axis_z, node->prim_desc.axis_z, sizeof(out_info->axis_z));
    out_info->transform = node->transform;
    std::memcpy(out_info->base_bbox_min, node->base_bbox_min, sizeof(out_info->base_bbox_min));
    std::memcpy(out_info->base_bbox_max, node->base_bbox_max, sizeof(out_info->base_bbox_max));
    std::memcpy(out_info->bbox_min, node->bbox_min, sizeof(out_info->bbox_min));
    std::memcpy(out_info->bbox_max, node->bbox_max, sizeof(out_info->bbox_max));
    out_info->color_rgba[0] = node->color.r;
    out_info->color_rgba[1] = node->color.g;
    out_info->color_rgba[2] = node->color.b;
    out_info->color_rgba[3] = node->color.a;
    return CK_OK;
}

CK_API int32_t ck_delete_node(ck_session_t session, int32_t node_id) {
    auto* s = static_cast<SessionImpl*>(session);
    if (!s) return CK_ERR_INVALID_ARG;
    auto it = std::find_if(s->nodes.begin(), s->nodes.end(), [node_id](const SceneNode& n) { return n.node_id == node_id; });
    if (it == s->nodes.end()) return CK_ERR_INVALID_ENTITY;
    s->nodes.erase(it);
    rebuild_scene_index(s);
    s->last_error.clear();
    return CK_OK;
}

CK_API int32_t ck_duplicate_node(ck_session_t session, int32_t node_id, int32_t* out_new_node_id) {
    auto* s = static_cast<SessionImpl*>(session);
    if (!s || !out_new_node_id) return CK_ERR_INVALID_ARG;
    auto* src = s->find_node(node_id);
    if (!src) return CK_ERR_INVALID_ENTITY;

    SceneNode copy = *src;
    copy.node_id = s->next_node_id++;
    copy.name = src->name + "_Copy";
    // Deep copy base_shape so edits remain independent
    if (!src->is_mesh_only) {
        BRepBuilderAPI_Transform copier(src->base_shape, gp_Trsf(), Standard_True);
        if (copier.IsDone()) {
            copy.base_shape = copier.Shape();
            copy.base_faces.Clear();
            TopExp::MapShapes(copy.base_shape, TopAbs_FACE, copy.base_faces);
        }
    }
    if (!rebuild_node_effective_shape(copy, s->last_error)) {
        return CK_ERR_INTERNAL;
    }

    int32_t new_id = copy.node_id;
    s->nodes.push_back(std::move(copy));
    rebuild_scene_index(s);
    *out_new_node_id = new_id;
    s->last_error.clear();
    return CK_OK;
}

CK_API int32_t ck_set_node_meta(ck_session_t session, int32_t node_id, const char* name_utf8, int32_t visible, const float* color_rgba_opt) {
    auto* s = static_cast<SessionImpl*>(session);
    if (!s) return CK_ERR_INVALID_ARG;
    auto* node = s->find_node(node_id);
    if (!node) return CK_ERR_INVALID_ENTITY;

    if (name_utf8 && name_utf8[0] != '\0') {
        node->name = name_utf8;
    }
    if (visible >= 0) {
        node->visible = (visible != 0);
    }
    if (color_rgba_opt) {
        node->color.r = color_rgba_opt[0];
        node->color.g = color_rgba_opt[1];
        node->color.b = color_rgba_opt[2];
        node->color.a = color_rgba_opt[3];
        node->color.has_color = true;
        node->base_face_colors.assign(node->base_face_colors.size(), node->color);
        node->effective_face_colors.assign(node->effective_face_colors.size(), node->color);
    }

    rebuild_scene_index(s);
    s->last_error.clear();
    return CK_OK;
}

CK_API int32_t ck_boolean_op(ck_session_t session, int32_t target_node_id, int32_t tool_node_id, int32_t op, int32_t keep_tools, int32_t* out_node_id) {
    auto* s = static_cast<SessionImpl*>(session);
    if (!s || !out_node_id || target_node_id == tool_node_id) return CK_ERR_INVALID_ARG;

    auto* target = s->find_node(target_node_id);
    auto* tool = s->find_node(tool_node_id);
    if (!target || !tool) return CK_ERR_INVALID_ENTITY;
    if (target->is_mesh_only || tool->is_mesh_only) {
        s->last_error = "Boolean operations require analytical B-Rep nodes (mesh-only STL/OBJ/glTF is not supported).";
        return CK_ERR_UNSUPPORTED;
    }

    try {
        TopoDS_Shape result;
        const char* op_name = "Bool";
        if (op == CK_BOOL_FUSE) {
            op_name = "Fuse";
            BRepAlgoAPI_Fuse algo(target->effective_shape, tool->effective_shape);
            algo.Build();
            if (!algo.IsDone()) {
                s->last_error = "BRepAlgoAPI_Fuse failed.";
                return CK_ERR_BOOLEAN_FAILED;
            }
            result = algo.Shape();
        } else if (op == CK_BOOL_CUT) {
            op_name = "Cut";
            BRepAlgoAPI_Cut algo(target->effective_shape, tool->effective_shape);
            algo.Build();
            if (!algo.IsDone()) {
                s->last_error = "BRepAlgoAPI_Cut failed.";
                return CK_ERR_BOOLEAN_FAILED;
            }
            result = algo.Shape();
        } else if (op == CK_BOOL_COMMON) {
            op_name = "Common";
            BRepAlgoAPI_Common algo(target->effective_shape, tool->effective_shape);
            algo.Build();
            if (!algo.IsDone()) {
                s->last_error = "BRepAlgoAPI_Common failed.";
                return CK_ERR_BOOLEAN_FAILED;
            }
            result = algo.Shape();
        } else {
            s->last_error = "Invalid boolean operation enum.";
            return CK_ERR_INVALID_ARG;
        }

        if (result.IsNull()) {
            s->last_error = "Boolean operation produced an empty shape.";
            return CK_ERR_BOOLEAN_FAILED;
        }

        ShapeFix_Shape fixer(result);
        fixer.Perform();
        TopoDS_Shape healed = fixer.Shape();

        SceneNode out_node;
        out_node.node_id = s->next_node_id++;
        out_node.name = target->name + "_" + op_name;
        out_node.color = target->color;
        out_node.visible = true;
        out_node.is_parametric = false;
        out_node.is_mesh_only = false;
        out_node.transform = make_identity_transform();
        out_node.base_shape = healed;
        out_node.effective_shape = healed;

        TopExp::MapShapes(out_node.base_shape, TopAbs_FACE, out_node.base_faces);
        out_node.base_face_colors.assign(static_cast<size_t>(out_node.base_faces.Extent() + 1), out_node.color);
        out_node.effective_faces = out_node.base_faces;
        out_node.effective_face_colors = out_node.base_face_colors;
        compute_shape_bbox(out_node.base_shape, false, out_node.base_bbox_min, out_node.base_bbox_max);
        std::memcpy(out_node.bbox_min, out_node.base_bbox_min, sizeof(out_node.bbox_min));
        std::memcpy(out_node.bbox_max, out_node.base_bbox_max, sizeof(out_node.bbox_max));

        int32_t new_id = out_node.node_id;
        if (!keep_tools) {
            s->nodes.erase(
                std::remove_if(s->nodes.begin(), s->nodes.end(), [&](const SceneNode& n) {
                    return n.node_id == target_node_id || n.node_id == tool_node_id;
                }),
                s->nodes.end());
        }
        s->nodes.push_back(std::move(out_node));
        rebuild_scene_index(s);

        *out_node_id = new_id;
        s->last_error.clear();
        return CK_OK;
    } catch (const Standard_Failure& ex) {
        s->last_error = std::string("OCCT boolean exception: ") +
                        (ex.GetMessageString() ? ex.GetMessageString() : "unknown");
        return CK_ERR_BOOLEAN_FAILED;
    }
}

CK_API int32_t ck_export_model(ck_session_t session, const char* utf8_path, const ck_export_options_t* opts) {
    auto* s = static_cast<SessionImpl*>(session);
    if (!s || !utf8_path || utf8_path[0] == '\0') return CK_ERR_INVALID_ARG;
    if (!s->has_model) return CK_ERR_NO_MODEL;

    const bool visible_only = opts ? (opts->visible_only != 0) : true;
    const bool skip_mesh_nodes = opts ? (opts->skip_mesh_nodes != 0) : false;
    const double lin_def = (opts && opts->linear_deflection > 0.0) ? opts->linear_deflection : 0.1;
    const double ang_def = (opts && opts->angular_deflection > 0.0) ? opts->angular_deflection : 0.5;

    const auto fs_path = std::filesystem::u8path(utf8_path);
    const std::string ext = to_lower_ext(fs_path);
    const bool is_cad_fmt = (ext == ".step" || ext == ".stp" || ext == ".igs" || ext == ".iges" || ext == ".brep" || ext == ".brp");
    const bool is_mesh_fmt = (ext == ".stl" || ext == ".obj" || ext == ".gltf" || ext == ".glb");
    if (!is_cad_fmt && !is_mesh_fmt) {
        s->last_error = std::string("Unsupported export format: ") + ext;
        return CK_ERR_INVALID_ARG;
    }

    std::vector<const SceneNode*> selected;
    int mesh_count = 0;
    int brep_count = 0;
    for (const auto& n : s->nodes) {
        if (visible_only && !n.visible) continue;
        if (n.effective_shape.IsNull()) continue;
        if (n.is_mesh_only) {
            mesh_count++;
            if (is_cad_fmt && skip_mesh_nodes) continue;
        } else {
            brep_count++;
        }
        selected.push_back(&n);
    }

    if (is_cad_fmt && mesh_count > 0 && !skip_mesh_nodes) {
        s->last_error = "Scene contains mesh-only nodes (STL/OBJ/glTF) which cannot be exported as analytical STEP/IGES/B-Rep. Set skip_mesh_nodes=1 or export as STL/GLB/OBJ.";
        return CK_ERR_UNSUPPORTED;
    }
    if (selected.empty()) {
        s->last_error = "No exportable geometry nodes match the current export options.";
        return CK_ERR_EXPORT_FAILED;
    }

    Handle(XCAFApp_Application) app = XCAFApp_Application::GetApplication();
    Handle(TDocStd_Document) doc;
    app->NewDocument("MDTV-XCAF", doc);

    try {
        Handle(XCAFDoc_ShapeTool) shape_tool = XCAFDoc_DocumentTool::ShapeTool(doc->Main());
        Handle(XCAFDoc_ColorTool) color_tool = XCAFDoc_DocumentTool::ColorTool(doc->Main());

        TopoDS_Compound flat_compound;
        TopoDS_Builder builder;
        builder.MakeCompound(flat_compound);

        for (const SceneNode* n : selected) {
            // effective_shape already has all scales baked via Copy=True (no non-rigid TopLoc_Location!)
            TopoDS_Shape shape_to_write = n->effective_shape;
            if (is_mesh_fmt && !n->is_mesh_only) {
                BRepMesh_IncrementalMesh mesher(shape_to_write, lin_def, Standard_False, ang_def, Standard_True);
                mesher.Perform();
            }

            builder.Add(flat_compound, shape_to_write);

            TDF_Label part_label = shape_tool->AddShape(shape_to_write, Standard_False);
            if (!part_label.IsNull()) {
                TDataStd_Name::Set(part_label, TCollection_ExtendedString(n->name.c_str(), Standard_True));
                color_tool->SetColor(part_label, Quantity_Color(n->color.r, n->color.g, n->color.b, Quantity_TOC_RGB), XCAFDoc_ColorGen);

                // Preserve per-face color overrides
                for (int fi = 1; fi <= n->effective_faces.Extent() && fi < static_cast<int>(n->effective_face_colors.size()); ++fi) {
                    const RgbaColor& fc = n->effective_face_colors[fi];
                    if (!fc.has_color) continue;
                    bool differs = std::abs(fc.r - n->color.r) > 0.01f || std::abs(fc.g - n->color.g) > 0.01f || std::abs(fc.b - n->color.b) > 0.01f;
                    if (differs) {
                        TDF_Label flab = shape_tool->AddSubShape(part_label, n->effective_faces.FindKey(fi));
                        if (!flab.IsNull()) {
                            color_tool->SetColor(flab, Quantity_Color(fc.r, fc.g, fc.b, Quantity_TOC_RGB), XCAFDoc_ColorSurf);
                        }
                    }
                }
            }
        }

        if (ext == ".step" || ext == ".stp") {
            STEPCAFControl_Writer writer;
            writer.SetColorMode(Standard_True);
            writer.SetNameMode(Standard_True);
            if (!writer.Transfer(doc, STEPControl_AsIs)) {
                doc->Close();
                s->last_error = "STEPCAFControl_Writer::Transfer failed.";
                return CK_ERR_EXPORT_FAILED;
            }
            IFSelect_ReturnStatus status = writer.Write(utf8_path);
            doc->Close();
            if (status != IFSelect_RetDone) {
                s->last_error = "STEPCAFControl_Writer::Write failed.";
                return CK_ERR_EXPORT_FAILED;
            }
            s->last_error.clear();
            return CK_OK;
        }

        if (ext == ".igs" || ext == ".iges") {
            IGESControl_Controller::Init();
            IGESCAFControl_Writer writer;
            writer.SetColorMode(Standard_True);
            writer.SetNameMode(Standard_True);
            if (!writer.Transfer(doc)) {
                doc->Close();
                s->last_error = "IGESCAFControl_Writer::Transfer failed.";
                return CK_ERR_EXPORT_FAILED;
            }
            Standard_Boolean ok = writer.Write(utf8_path);
            doc->Close();
            if (!ok) {
                s->last_error = "IGESCAFControl_Writer::Write failed.";
                return CK_ERR_EXPORT_FAILED;
            }
            s->last_error.clear();
            return CK_OK;
        }

        if (ext == ".brep" || ext == ".brp") {
            std::ofstream out(fs_path, std::ios::binary);
            if (!out.good()) {
                doc->Close();
                s->last_error = "Failed to open output file for B-Rep export.";
                return CK_ERR_EXPORT_FAILED;
            }
            BRepTools::Write(flat_compound, out);
            out.close();
            doc->Close();
            if (out.fail()) {
                s->last_error = "BRepTools::Write failed.";
                return CK_ERR_EXPORT_FAILED;
            }
            s->last_error.clear();
            return CK_OK;
        }

        if (ext == ".stl") {
            StlAPI_Writer writer;
            writer.ASCIIMode() = Standard_False;
            Standard_Boolean ok = writer.Write(flat_compound, utf8_path);
            doc->Close();
            if (!ok) {
                s->last_error = "StlAPI_Writer::Write failed.";
                return CK_ERR_EXPORT_FAILED;
            }
            s->last_error.clear();
            return CK_OK;
        }

        if (ext == ".gltf" || ext == ".glb") {
            RWGltf_CafWriter writer(TCollection_AsciiString(utf8_path), ext == ".glb");
            TColStd_IndexedDataMapOfStringString file_info;
            bool ok = writer.Perform(doc, file_info, Message_ProgressRange());
            doc->Close();
            if (!ok) {
                s->last_error = "RWGltf_CafWriter::Perform failed.";
                return CK_ERR_EXPORT_FAILED;
            }
            s->last_error.clear();
            return CK_OK;
        }

        if (ext == ".obj") {
            RWObj_CafWriter writer{TCollection_AsciiString(utf8_path)};
            TColStd_IndexedDataMapOfStringString file_info;
            bool ok = writer.Perform(doc, file_info, Message_ProgressRange());
            doc->Close();
            if (!ok) {
                s->last_error = "RWObj_CafWriter::Perform failed.";
                return CK_ERR_EXPORT_FAILED;
            }
            s->last_error.clear();
            return CK_OK;
        }

        doc->Close();
        return CK_ERR_INVALID_ARG;
    } catch (const Standard_Failure& ex) {
        doc->Close();
        s->last_error = std::string("OCCT exception during export: ") +
                        (ex.GetMessageString() ? ex.GetMessageString() : "unknown");
        return CK_ERR_EXPORT_FAILED;
    }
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

    if (!s->nodes.empty()) {
        Bnd_Box box;
        for (const auto& n : s->nodes) {
            if (!n.effective_shape.IsNull()) {
                BRepBndLib::Add(n.effective_shape, box, n.is_mesh_only ? Standard_True : Standard_False);
            }
        }
        if (!box.IsVoid()) {
            box.Get(
                out_stats->bbox_min[0], out_stats->bbox_min[1], out_stats->bbox_min[2],
                out_stats->bbox_max[0], out_stats->bbox_max[1], out_stats->bbox_max[2]);
        }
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
    if (s->nodes.empty()) return CK_OK;

    // Tessellate analytical B-Rep nodes individually (skipping pure mesh nodes)
    for (auto& n : s->nodes) {
        if (!n.is_mesh_only && !n.effective_shape.IsNull()) {
            BRepMesh_IncrementalMesh mesher(n.effective_shape, lin_def, Standard_False, ang_def, Standard_True);
            mesher.Perform();
        }
    }

    for (int i = 1; i <= s->faces.Extent(); ++i) {
        const TopoDS_Face& face = TopoDS::Face(s->faces.FindKey(i));
        TopLoc_Location loc;
        Handle(Poly_Triangulation) tri = BRep_Tool::Triangulation(face, loc);
        if (tri.IsNull() || tri->NbTriangles() <= 0) continue;

        const bool has_surf = face_has_analytical_surface(face);
        ck_surface_type_t stype = has_surf
            ? map_surface_type(BRepAdaptor_Surface(face, Standard_False).GetType())
            : CK_SURF_MESH;

        const gp_Trsf trsf = loc.Transformation();
        const bool reversed = (face.Orientation() == TopAbs_REVERSED);
        const uint32_t base_vertex = static_cast<uint32_t>(s->face_positions.size() / 3);
        const uint32_t index_offset = static_cast<uint32_t>(s->face_indices.size());

        const int nb_tris = tri->NbTriangles();
        const bool has_normals = tri->HasNormals();

        if (has_normals) {
            const int nb_nodes = tri->NbNodes();
            for (int n = 1; n <= nb_nodes; ++n) {
                gp_Pnt p = tri->Node(n).Transformed(trsf);
                s->face_positions.push_back(static_cast<float>(p.X()));
                s->face_positions.push_back(static_cast<float>(p.Y()));
                s->face_positions.push_back(static_cast<float>(p.Z()));

                gp_Dir dir = tri->Normal(n);
                dir.Transform(trsf);
                if (reversed) dir.Reverse();
                s->face_normals.push_back(static_cast<float>(dir.X()));
                s->face_normals.push_back(static_cast<float>(dir.Y()));
                s->face_normals.push_back(static_cast<float>(dir.Z()));
            }

            for (int t = 1; t <= nb_tris; ++t) {
                int n1, n2, n3;
                tri->Triangle(t).Get(n1, n2, n3);
                if (reversed) std::swap(n2, n3);
                s->face_indices.push_back(base_vertex + static_cast<uint32_t>(n1 - 1));
                s->face_indices.push_back(base_vertex + static_cast<uint32_t>(n2 - 1));
                s->face_indices.push_back(base_vertex + static_cast<uint32_t>(n3 - 1));
            }
        } else {
            uint32_t v_cursor = base_vertex;
            for (int t = 1; t <= nb_tris; ++t) {
                int n1, n2, n3;
                tri->Triangle(t).Get(n1, n2, n3);
                if (reversed) std::swap(n2, n3);

                gp_Pnt p1 = tri->Node(n1).Transformed(trsf);
                gp_Pnt p2 = tri->Node(n2).Transformed(trsf);
                gp_Pnt p3 = tri->Node(n3).Transformed(trsf);

                const double ux = p2.X() - p1.X(), uy = p2.Y() - p1.Y(), uz = p2.Z() - p1.Z();
                const double vx = p3.X() - p1.X(), vy = p3.Y() - p1.Y(), vz = p3.Z() - p1.Z();
                double nx = uy * vz - uz * vy;
                double ny = uz * vx - ux * vz;
                double nz = ux * vy - uy * vx;
                const double len = std::sqrt(nx * nx + ny * ny + nz * nz);
                if (len > 1e-12) {
                    nx /= len; ny /= len; nz /= len;
                } else {
                    nx = 0.0; ny = 0.0; nz = 1.0;
                }

                const gp_Pnt pts[3] = {p1, p2, p3};
                for (int k = 0; k < 3; ++k) {
                    s->face_positions.push_back(static_cast<float>(pts[k].X()));
                    s->face_positions.push_back(static_cast<float>(pts[k].Y()));
                    s->face_positions.push_back(static_cast<float>(pts[k].Z()));
                    s->face_normals.push_back(static_cast<float>(nx));
                    s->face_normals.push_back(static_cast<float>(ny));
                    s->face_normals.push_back(static_cast<float>(nz));
                    s->face_indices.push_back(v_cursor++);
                }
            }
        }

        ck_face_range_t range{};
        range.face_id = i;
        range.node_id = (i < static_cast<int>(s->face_node_ids.size())) ? s->face_node_ids[i] : 0;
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

        Standard_Real cf = 0.0, cl = 0.0;
        if (BRep_Tool::Curve(edge, cf, cl).IsNull()) continue;

        try {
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
            erange.node_id = (i < static_cast<int>(s->edge_node_ids.size())) ? s->edge_node_ids[i] : 0;
            erange.curve_type = static_cast<int32_t>(ctype);
            erange.vertex_offset = vtx_offset;
            erange.vertex_count = static_cast<uint32_t>(nb_pts);
            s->edge_ranges.push_back(erange);
        } catch (const Standard_Failure&) {
            continue;
        }
    }

    s->vertex_positions.reserve(static_cast<size_t>(s->vertices.Extent()) * 3);
    s->vertex_ids.reserve(static_cast<size_t>(s->vertices.Extent()));
    s->vertex_out_node_ids.reserve(static_cast<size_t>(s->vertices.Extent()));
    for (int i = 1; i <= s->vertices.Extent(); ++i) {
        const TopoDS_Vertex& v = TopoDS::Vertex(s->vertices.FindKey(i));
        gp_Pnt p = BRep_Tool::Pnt(v);
        s->vertex_positions.push_back(static_cast<float>(p.X()));
        s->vertex_positions.push_back(static_cast<float>(p.Y()));
        s->vertex_positions.push_back(static_cast<float>(p.Z()));
        s->vertex_ids.push_back(i);
        s->vertex_out_node_ids.push_back((i < static_cast<int>(s->vertex_node_ids.size())) ? s->vertex_node_ids[i] : 0);
    }

    build_snap_points(s);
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
    out_points->node_ids = s->vertex_out_node_ids.empty() ? nullptr : s->vertex_out_node_ids.data();
    out_points->vertex_count = static_cast<uint32_t>(s->vertex_ids.size());
    return CK_OK;
}

CK_API int32_t ck_get_snap_points(ck_session_t session, ck_snap_points_t* out_snaps) {
    auto* s = static_cast<SessionImpl*>(session);
    if (!s || !out_snaps) return CK_ERR_INVALID_ARG;
    if (!s->has_model) return CK_ERR_NO_MODEL;

    out_snaps->points = s->snap_points.empty() ? nullptr : s->snap_points.data();
    out_snaps->count = static_cast<uint32_t>(s->snap_points.size());
    return CK_OK;
}

CK_API int32_t ck_inspect_face(ck_session_t session, int32_t face_id, ck_face_info_t* out_info) {
    auto* s = static_cast<SessionImpl*>(session);
    if (!s || !out_info) return CK_ERR_INVALID_ARG;
    if (!s->has_model) return CK_ERR_NO_MODEL;
    if (face_id <= 0 || face_id > s->faces.Extent()) return CK_ERR_INVALID_ENTITY;

    std::memset(out_info, 0, sizeof(*out_info));
    const TopoDS_Face& face = TopoDS::Face(s->faces.FindKey(face_id));
    out_info->face_id = face_id;

    if (!face_has_analytical_surface(face)) {
        out_info->surface_type = static_cast<int32_t>(CK_SURF_MESH);

        GProp_GProps props;
        BRepGProp::SurfaceProperties(face, props, Standard_False, Standard_True);
        out_info->area = props.Mass();

        Bnd_Box box;
        BRepBndLib::Add(face, box, Standard_True);
        if (!box.IsVoid()) {
            box.Get(
                out_info->bbox_min[0], out_info->bbox_min[1], out_info->bbox_min[2],
                out_info->bbox_max[0], out_info->bbox_max[1], out_info->bbox_max[2]);
            out_info->location[0] = 0.5 * (out_info->bbox_min[0] + out_info->bbox_max[0]);
            out_info->location[1] = 0.5 * (out_info->bbox_min[1] + out_info->bbox_max[1]);
            out_info->location[2] = 0.5 * (out_info->bbox_min[2] + out_info->bbox_max[2]);
        }
        return CK_OK;
    }

    BRepAdaptor_Surface surf(face);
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

    if ((a.kind == CK_ENTITY_FACE && !face_has_analytical_surface(TopoDS::Face(shape_a))) ||
        (b.kind == CK_ENTITY_FACE && !face_has_analytical_surface(TopoDS::Face(shape_b)))) {
        s->last_error = "Minimum distance requires analytical B-Rep geometry (STEP/IGES/BREP).";
        return CK_ERR_MEASURE_FAILED;
    }

    try {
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
    } catch (const Standard_Failure& ex) {
        s->last_error = std::string("Distance measurement failed: ") +
                        (ex.GetMessageString() ? ex.GetMessageString() : "unknown error");
        return CK_ERR_MEASURE_FAILED;
    }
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
    if (s->nodes.empty()) return CK_OK;

    const Standard_Boolean use_tri = s->is_mesh_only ? Standard_True : Standard_False;

    GProp_GProps surf_props;
    BRepGProp::SurfaceProperties(s->root_shape, surf_props, Standard_False, use_tri);
    out_res->surface_area = surf_props.Mass();

    GProp_GProps vol_props;
    BRepGProp::VolumeProperties(s->root_shape, vol_props, Standard_False, Standard_False, use_tri);
    out_res->volume = vol_props.Mass();
    gp_Pnt com = vol_props.CentreOfMass();
    out_res->center_of_mass[0] = com.X();
    out_res->center_of_mass[1] = com.Y();
    out_res->center_of_mass[2] = com.Z();
    return CK_OK;
}

CK_API int32_t ck_generate_sample_file(const char* utf8_output_path) {
    if (!utf8_output_path || utf8_output_path[0] == '\0') return CK_ERR_INVALID_ARG;

    const auto fs_path = std::filesystem::u8path(utf8_output_path);
    const std::string ext = to_lower_ext(fs_path);

    Handle(TDocStd_Document) doc;
    TopoDS_Shape part = build_sample_shape_and_doc(doc);

    if (ext == ".step" || ext == ".stp") {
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

    if (ext == ".igs" || ext == ".iges") {
        IGESControl_Controller::Init();
        IGESCAFControl_Writer writer;
        writer.SetColorMode(Standard_True);
        writer.SetNameMode(Standard_True);
        if (!writer.Transfer(doc)) {
            doc->Close();
            return CK_ERR_INTERNAL;
        }
        Standard_Boolean ok = writer.Write(utf8_output_path);
        doc->Close();
        return ok ? CK_OK : CK_ERR_INTERNAL;
    }

    if (ext == ".brep" || ext == ".brp") {
        std::ofstream out(fs_path, std::ios::binary);
        if (!out.good()) {
            doc->Close();
            return CK_ERR_INTERNAL;
        }
        BRepTools::Write(part, out);
        out.close();
        doc->Close();
        return out.fail() ? CK_ERR_INTERNAL : CK_OK;
    }

    if (ext == ".stl") {
        BRepMesh_IncrementalMesh mesher(part, 0.1, Standard_False, 0.5, Standard_True);
        mesher.Perform();
        StlAPI_Writer writer;
        writer.ASCIIMode() = Standard_False;
        Standard_Boolean ok = writer.Write(part, utf8_output_path);
        doc->Close();
        return ok ? CK_OK : CK_ERR_INTERNAL;
    }

    doc->Close();
    return CK_ERR_INVALID_ARG;
}

CK_API int32_t ck_generate_sample_step(const char* utf8_output_path) {
    return ck_generate_sample_file(utf8_output_path);
}

} // extern "C"
