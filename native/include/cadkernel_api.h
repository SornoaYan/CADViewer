#ifndef CADKERNEL_API_H
#define CADKERNEL_API_H

#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#if defined(_WIN32) || defined(_WIN64)
  #ifdef CADKERNEL_EXPORTS
    #define CK_API __declspec(dllexport)
  #else
    #define CK_API __declspec(dllimport)
  #endif
#else
  #define CK_API __attribute__((visibility("default")))
#endif

typedef void* ck_session_t;

typedef enum ck_status_t {
    CK_OK = 0,
    CK_ERR_INVALID_ARG = -1,
    CK_ERR_FILE_NOT_FOUND = -2,
    CK_ERR_LOAD_FAILED = -3,
    CK_ERR_NO_MODEL = -4,
    CK_ERR_INVALID_ENTITY = -5,
    CK_ERR_MEASURE_FAILED = -6,
    CK_ERR_EXPORT_FAILED = -7,
    CK_ERR_BOOLEAN_FAILED = -8,
    CK_ERR_UNSUPPORTED = -9,
    CK_ERR_INTERNAL = -99
} ck_status_t;

typedef enum ck_surface_type_t {
    CK_SURF_OTHER = 0,
    CK_SURF_PLANE = 1,
    CK_SURF_CYLINDER = 2,
    CK_SURF_CONE = 3,
    CK_SURF_SPHERE = 4,
    CK_SURF_TORUS = 5,
    CK_SURF_BEZIER = 6,
    CK_SURF_BSPLINE = 7,
    CK_SURF_REVOLUTION = 8,
    CK_SURF_EXTRUSION = 9,
    CK_SURF_OFFSET = 10,
    CK_SURF_MESH = 11
} ck_surface_type_t;

typedef enum ck_curve_type_t {
    CK_CURVE_OTHER = 0,
    CK_CURVE_LINE = 1,
    CK_CURVE_CIRCLE = 2,
    CK_CURVE_ELLIPSE = 3,
    CK_CURVE_HYPERBOLA = 4,
    CK_CURVE_PARABOLA = 5,
    CK_CURVE_BEZIER = 6,
    CK_CURVE_BSPLINE = 7,
    CK_CURVE_OFFSET = 8
} ck_curve_type_t;

typedef enum ck_entity_kind_t {
    CK_ENTITY_NONE = 0,
    CK_ENTITY_VERTEX = 1,
    CK_ENTITY_EDGE = 2,
    CK_ENTITY_FACE = 3,
    CK_ENTITY_SOLID = 4
} ck_entity_kind_t;

typedef struct ck_entity_ref_t {
    int32_t kind; /* ck_entity_kind_t */
    int32_t id;   /* 1-based OCCT indexed map ID */
} ck_entity_ref_t;

typedef struct ck_model_stats_t {
    int32_t solid_count;
    int32_t face_count;
    int32_t edge_count;
    int32_t vertex_count;
    double bbox_min[3];
    double bbox_max[3];
} ck_model_stats_t;

typedef struct ck_face_range_t {
    int32_t face_id;
    int32_t node_id;      /* Owning SceneNode ID */
    int32_t surface_type; /* ck_surface_type_t */
    uint32_t index_offset;
    uint32_t index_count;
    float color_rgba[4];
} ck_face_range_t;

typedef struct ck_face_mesh_t {
    const float* positions; /* 3 * vertex_count */
    const float* normals;   /* 3 * vertex_count */
    uint32_t vertex_count;
    const uint32_t* indices; /* 3 * triangle_count */
    uint32_t index_count;
    const ck_face_range_t* face_ranges;
    uint32_t face_range_count;
} ck_face_mesh_t;

typedef struct ck_edge_range_t {
    int32_t edge_id;
    int32_t node_id;    /* Owning SceneNode ID */
    int32_t curve_type; /* ck_curve_type_t */
    uint32_t vertex_offset;
    uint32_t vertex_count;
} ck_edge_range_t;

typedef struct ck_edge_lines_t {
    const float* positions; /* 3 * vertex_count */
    uint32_t vertex_count;
    const ck_edge_range_t* edge_ranges;
    uint32_t edge_range_count;
} ck_edge_lines_t;

typedef struct ck_vertex_points_t {
    const float* positions;    /* 3 * vertex_count */
    const int32_t* vertex_ids; /* vertex_count (1-based OCCT map ID) */
    const int32_t* node_ids;   /* vertex_count (owning SceneNode ID) */
    uint32_t vertex_count;
} ck_vertex_points_t;

typedef enum ck_primitive_kind_t {
    CK_PRIM_BOX = 1,
    CK_PRIM_CYLINDER = 2,
    CK_PRIM_CONE = 3,
    CK_PRIM_SPHERE = 4,
    CK_PRIM_TORUS = 5
} ck_primitive_kind_t;

typedef enum ck_anchor_mode_t {
    CK_ANCHOR_BOTTOM_CENTER = 0,
    CK_ANCHOR_BODY_CENTER = 1
} ck_anchor_mode_t;

typedef enum ck_boolean_op_t {
    CK_BOOL_FUSE = 1,
    CK_BOOL_CUT = 2,
    CK_BOOL_COMMON = 3
} ck_boolean_op_t;

typedef enum ck_snap_kind_t {
    CK_SNAP_VERTEX = 1,
    CK_SNAP_EDGE_MIDPOINT = 2,
    CK_SNAP_CIRCLE_CENTER = 3,
    CK_SNAP_FACE_CENTER = 4
} ck_snap_kind_t;

typedef struct ck_primitive_desc_t {
    int32_t kind;        /* ck_primitive_kind_t */
    int32_t anchor_mode; /* ck_anchor_mode_t */
    double dims[4];      /* Box: L,W,H | Cyl: R,H | Cone: R1,R2,H | Sphere: R | Torus: Rmaj,Rmin */
    double origin[3];    /* Local coordinate frame origin */
    double axis_z[3];    /* Local Z direction (aligned to plane normal / cylinder axis) */
    double axis_x[3];    /* Optional reference X direction (zero => auto orthonormal) */
    float color_rgba[4];
    const char* name_utf8;
} ck_primitive_desc_t;

typedef struct ck_transform_t {
    double translation[3];
    double rotation_quat[4]; /* x, y, z, w */
    double scale[3];         /* Must satisfy s > 1e-4 */
    double pivot[3];         /* Scale & rotation pivot in world space */
} ck_transform_t;

typedef struct ck_node_info_t {
    int32_t node_id;
    int32_t is_parametric;
    int32_t is_mesh_only;
    int32_t visible;
    int32_t primitive_kind;
    int32_t anchor_mode;
    double dims[4];
    double origin[3];
    double axis_z[3];
    ck_transform_t transform;
    double base_bbox_min[3];
    double base_bbox_max[3];
    double bbox_min[3];
    double bbox_max[3];
    float color_rgba[4];
} ck_node_info_t;

typedef struct ck_snap_point_t {
    int32_t kind;      /* ck_snap_kind_t */
    int32_t node_id;   /* Owning SceneNode ID */
    int32_t entity_id; /* 1-based vertex/edge/face ID */
    double position[3];
    double normal[3];
} ck_snap_point_t;

typedef struct ck_snap_points_t {
    const ck_snap_point_t* points;
    uint32_t count;
} ck_snap_points_t;

typedef struct ck_export_options_t {
    int32_t visible_only;
    int32_t skip_mesh_nodes;
    double linear_deflection;
    double angular_deflection;
} ck_export_options_t;

typedef struct ck_vertex_info_t {
    int32_t vertex_id;
    double position[3];
    double tolerance;
    int32_t incident_edge_count;
    int32_t incident_face_count;
} ck_vertex_info_t;

typedef struct ck_face_info_t {
    int32_t face_id;
    int32_t surface_type; /* ck_surface_type_t */
    double area;
    double location[3];   /* Plane origin / cylinder axis point / sphere center */
    double axis_dir[3];   /* Plane normal / cylinder or cone axis */
    double radius;        /* Major radius (cylinder/sphere/torus/cone ref) */
    double minor_radius;  /* Torus minor radius */
    double semi_angle;    /* Cone half-angle (radians) */
    double u_min, u_max;
    double v_min, v_max;
    double bbox_min[3];
    double bbox_max[3];
} ck_face_info_t;

typedef struct ck_edge_info_t {
    int32_t edge_id;
    int32_t curve_type; /* ck_curve_type_t */
    int32_t is_closed;
    double length;
    double start_pt[3];
    double end_pt[3];
    double center[3];   /* Circle / ellipse center */
    double axis_dir[3]; /* Line direction / circle plane normal */
    double radius;      /* Circle radius / ellipse major radius */
    double minor_radius;/* Ellipse minor radius */
} ck_edge_info_t;

typedef struct ck_distance_result_t {
    double distance;
    double pt_a[3];
    double pt_b[3];
    double delta[3];
} ck_distance_result_t;

typedef struct ck_angle_result_t {
    double radians;
    double degrees;
} ck_angle_result_t;

typedef struct ck_mass_props_t {
    double surface_area;
    double volume;
    double center_of_mass[3];
} ck_mass_props_t;

/* Lifecycle & Diagnostics */
CK_API const char* ck_get_version(void);
CK_API ck_session_t ck_session_create(void);
CK_API void ck_session_destroy(ck_session_t session);
CK_API const char* ck_get_last_error(ck_session_t session);

/* Loading & Assembly */
CK_API int32_t ck_load_step(ck_session_t session, const char* utf8_path);
CK_API int32_t ck_load_model(ck_session_t session, const char* utf8_path);
CK_API int32_t ck_get_model_stats(ck_session_t session, ck_model_stats_t* out_stats);
CK_API const char* ck_get_assembly_tree_json(ck_session_t session);

/* Tessellation & OSNAP (buffers owned by session until next tessellate/load/destroy) */
CK_API int32_t ck_tessellate(ck_session_t session, double linear_deflection, double angular_deflection);
CK_API int32_t ck_get_face_mesh(ck_session_t session, ck_face_mesh_t* out_mesh);
CK_API int32_t ck_get_edge_lines(ck_session_t session, ck_edge_lines_t* out_lines);
CK_API int32_t ck_get_vertex_points(ck_session_t session, ck_vertex_points_t* out_points);
CK_API int32_t ck_get_snap_points(ck_session_t session, ck_snap_points_t* out_snaps);

/* Scene Modeling, Node Transform, Booleans & Export */
CK_API int32_t ck_session_new_empty(ck_session_t session);
CK_API int32_t ck_add_primitive(ck_session_t session, const ck_primitive_desc_t* desc, int32_t* out_node_id);
CK_API int32_t ck_update_primitive(ck_session_t session, int32_t node_id, const ck_primitive_desc_t* desc);
CK_API int32_t ck_set_node_transform(ck_session_t session, int32_t node_id, const ck_transform_t* trsf);
CK_API int32_t ck_get_node_info(ck_session_t session, int32_t node_id, ck_node_info_t* out_info);
CK_API int32_t ck_delete_node(ck_session_t session, int32_t node_id);
CK_API int32_t ck_duplicate_node(ck_session_t session, int32_t node_id, int32_t* out_new_node_id);
CK_API int32_t ck_set_node_meta(ck_session_t session, int32_t node_id, const char* name_utf8, int32_t visible, const float* color_rgba_opt);
CK_API int32_t ck_boolean_op(ck_session_t session, int32_t target_node_id, int32_t tool_node_id, int32_t op, int32_t keep_tools, int32_t* out_node_id);
CK_API int32_t ck_export_model(ck_session_t session, const char* utf8_path, const ck_export_options_t* opts);

/* B-Rep Inspection */
CK_API int32_t ck_inspect_face(ck_session_t session, int32_t face_id, ck_face_info_t* out_info);
CK_API int32_t ck_inspect_edge(ck_session_t session, int32_t edge_id, ck_edge_info_t* out_info);
CK_API int32_t ck_inspect_vertex(ck_session_t session, int32_t vertex_id, ck_vertex_info_t* out_info);

/* Precision Measurement */
CK_API int32_t ck_measure_min_distance(ck_session_t session, ck_entity_ref_t a, ck_entity_ref_t b, ck_distance_result_t* out_res);
CK_API int32_t ck_measure_angle(ck_session_t session, ck_entity_ref_t a, ck_entity_ref_t b, ck_angle_result_t* out_res);
CK_API int32_t ck_measure_mass_props(ck_session_t session, ck_mass_props_t* out_res);

/* Built-in Test Sample Generator (creates a STEP/IGES/BREP/STL file with plane, cylinder, etc.) */
CK_API int32_t ck_generate_sample_step(const char* utf8_output_path);
CK_API int32_t ck_generate_sample_file(const char* utf8_output_path);

#ifdef __cplusplus
}
#endif

#endif /* CADKERNEL_API_H */
