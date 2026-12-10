# CADViewer 架构设计文档与双端工程规划

> 跨平台（macOS ARM64 / Windows x64）STEP 数模查看器，支持 XCAF 装配树、精确 B-Rep 边面类型识别、精密几何测量与 3D 视口交互标注。

## 1. 核心架构与技术栈

为了在保持现代跨平台 UI 开发效率的同时，具备工业级 B-Rep 精确几何识别与测量能力，项目采用 **“C++ 原生几何内核 + 纯 C ABI 桥接 + .NET Avalonia 跨平台界面 + OpenGL 3.3 渲染”** 的分层架构：

| 层级 | 技术选型 | 职责与选型理由 |
| :--- | :--- | :--- |
| **桌面应用层** | `.NET 10` + `Avalonia UI 11` + `CommunityToolkit.Mvvm` | 原生跨平台（macOS / Windows / Linux），XAML + MVVM 体验接近 WPF，支持 Retina DPI；`.sln`/`.csproj` 原生兼容 Visual Studio 2022 与 JetBrains Rider |
| **3D 视口渲染层** | Avalonia `OpenGlControlBase` + `Silk.NET.OpenGL` | 统一使用 **OpenGL 3.3 Core Profile**（完美兼容 macOS OpenGL 4.1 上限及 Windows 显卡），避免将 OCCT 原生窗口硬嵌入 Avalonia 带来的跨平台 DPI 与合成层冲突 |
| **互操作桥接层** | C# `[LibraryImport]` (Source-Generated P/Invoke) + `SafeHandle` | 替代 Windows 专属的 C++/CLI，零额外托管桥接成本，通过 `runtimes/<rid>/native/` 自动按平台加载动态库 |
| **B-Rep 几何内核层** | `C++17` + `OpenCASCADE (OCCT)` | 负责 STEP (AP203/214/242) 解析、XCAF 装配树提取、带拓扑 ID 的三角网格离散化、`BRepAdaptor` 边面类型识别、`BRepExtrema` / `GProp` 精确测量 |

### 关键设计原则：拓扑 ID 双向映射

仅依靠三角网格（Mesh）无法完成精确的 CAD 边面识别和测量。本系统在 OCCT 离散化阶段为每个 `TopoDS_Face` 和 `TopoDS_Edge` 分配稳定的整型索引（`face_id`, `edge_id`），并随顶点缓冲一同输出：
- **面拾取**：GPU Color-ID 离屏拾取缓冲（或射线-BVH 拾取）直接返回命中的 `face_id`；
- **边拾取**：将每条 `TopoDS_Edge` 离散为带 `edge_id` 的 3D 折线段渲染，拾取时优先判定边线（带屏幕像素容差）；
- **精确查询**：C# 拿着 `face_id` / `edge_id` 调用 C ABI，内核直接从 `TopTools_IndexedMapOfShape` 中 O(1) 取回原始 B-Rep 拓扑对象执行解析几何计算。

---

## 2. 跨平台仓库目录结构

```text
CADViewer/
├── CADViewer.sln                        # VS 2022 / Rider / dotnet CLI 统一解决方案
├── README.md                            # 项目说明与双端构建指南
├── .gitignore
├── .github/
│   └── workflows/
│       └── build.yml                    # GitHub Actions (macos-latest + windows-latest)
├── docs/
│   └── PLAN.md                          # 本文档：架构设计、C ABI 规范与开发计划
├── native/                              # C++ OCCT 几何内核封装 (产出 libcadkernel.dylib / cadkernel.dll)
│   ├── CMakeLists.txt
│   ├── CMakePresets.json                # macos-arm64 / win-x64 双端构建预设
│   ├── include/
│   │   └── cadkernel_api.h              # 纯 C 导出接口头文件 (C ABI 契约)
│   └── src/
│       ├── session.hpp / session.cpp    # 会话管理、拓扑索引表与错误处理
│       ├── step_loader.cpp              # STEPCAFControl_Reader & XCAF 装配树
│       ├── tessellator.cpp              # BRepMesh + FaceID/EdgeID 缓冲生成
│       ├── inspector.cpp                # BRepAdaptor_Surface / BRepAdaptor_Curve 类型分析
│       └── measurer.cpp                 # BRepExtrema_DistShapeShape / GProp_GProps 测量
├── src/
│   ├── CADViewer.Kernel/                # C# P/Invoke 封装、SafeHandle 与领域数据结构
│   │   └── runtimes/
│   │       ├── osx-arm64/native/        # macOS 本地编译产物 (git ignored)
│   │       └── win-x64/native/          # Windows 本地编译产物 (git ignored)
│   ├── CADViewer.Renderer/              # Silk.NET OpenGL 3.3 视口、相机、着色器、拾取与 3D 标注
│   └── CADViewer.App/                   # Avalonia 桌面主程序 (Views / ViewModels / Styles)
├── tests/
│   └── CADViewer.Kernel.Tests/          # xUnit 单元测试（加载、边面识别、测量精度回归）
└── samples/                             # 轻量级测试用 .step 模型（基本体、圆角、孔、简单装配）
```

---

## 3. C ABI 核心接口契约 (`native/include/cadkernel_api.h`)

所有跨边界函数均采用 `extern "C"` 与 POD 结构体，内存释放由内核提供对应 `ck_free_*` 函数，避免跨 CRT 堆释放崩溃：

### 3.1 会话与加载
- `ck_session_t ck_session_create(void)` / `void ck_session_destroy(ck_session_t session)`
- `const char* ck_get_last_error(ck_session_t session)`
- `int32_t ck_load_step(ck_session_t session, const char* utf8_path)`
- `int32_t ck_get_model_stats(ck_session_t session, ck_model_stats_t* out_stats)`（返回零件数、面数、边数、顶点数、包围盒、模型单位）
- `const char* ck_get_assembly_tree_json(ck_session_t session)`（返回 XCAF 装配层级、零件名称、颜色、关联 `face_id` 范围）

### 3.2 离散化与渲染缓冲
- `int32_t ck_tessellate(ck_session_t session, double linear_deflection, double angular_deflection)`
- `int32_t ck_get_face_mesh(ck_session_t session, ck_face_mesh_t* out_mesh)`
  - 顶点位置 `float* positions` (`3 * vertex_count`)
  - 顶点法线 `float* normals` (`3 * vertex_count`)
  - 三角索引 `uint32_t* indices` (`3 * triangle_count`)
  - 每面元数据 `ck_face_range_t* face_ranges`（`face_id`, `index_offset`, `index_count`, `surface_type`, `rgba_color`）
- `int32_t ck_get_edge_lines(ck_session_t session, ck_edge_lines_t* out_lines)`
  - 折线点集 `float* positions` + 每边元数据 `ck_edge_range_t* edge_ranges`（`edge_id`, `vertex_offset`, `vertex_count`, `curve_type`）

### 3.3 边面类型检视 (`inspector.cpp`)
- `int32_t ck_inspect_face(ck_session_t session, int32_t face_id, ck_face_info_t* out_info)`
  - `surface_type`: `Plane(1)`, `Cylinder(2)`, `Cone(3)`, `Sphere(4)`, `Torus(5)`, `Bezier(6)`, `BSpline(7)`, `Revolution(8)`, `Extrusion(9)`, `Offset(10)`, `Other(0)`
  - 几何参数：`area`、平面/轴线法向 `axis_dir[3]`、中心/原点 `location[3]`、主半径 `radius`、次半径 `minor_radius`、半顶角 `semi_angle`、包围盒与 UV 范围
- `int32_t ck_inspect_edge(ck_session_t session, int32_t edge_id, ck_edge_info_t* out_info)`
  - `curve_type`: `Line(1)`, `Circle(2)`, `Ellipse(3)`, `Hyperbola(4)`, `Parabola(5)`, `Bezier(6)`, `BSpline(7)`, `Offset(8)`, `Other(0)`
  - 几何参数：`length`、起止点 `start_pt[3]` / `end_pt[3]`、圆心/原点 `center[3]`、轴向 `axis_dir[3]`、半径 `radius`、是否闭合 `is_closed`

### 3.4 精密测量引擎 (`measurer.cpp`)
- `int32_t ck_measure_min_distance(ck_session_t session, ck_entity_ref_t a, ck_entity_ref_t b, ck_distance_result_t* out_res)`
  - 基于 `BRepExtrema_DistShapeShape`，返回最短距离、`pt_a[3]`、`pt_b[3]` 及 `dx, dy, dz` 分量
- `int32_t ck_measure_angle(ck_session_t session, ck_entity_ref_t a, ck_entity_ref_t b, ck_angle_result_t* out_res)`
  - 支持平面-平面、直线-直线、圆柱轴线-平面/轴线夹角（返回角度与弧度）
- `int32_t ck_measure_mass_props(ck_session_t session, int32_t solid_or_all_id, ck_mass_props_t* out_res)`
  - 基于 `BRepGProp::SurfaceProperties` / `VolumeProperties`，返回表面积、体积、重心坐标

---

## 4. 双端构建与 GitHub 协作规范

### 4.1 macOS ARM64 本地开发流
```bash
# 1. 安装依赖 (一次性)
brew install opencascade cmake

# 2. 编译 C++ OCCT 内核动态库并复制到 runtimes/osx-arm64/native/
cmake --preset macos-arm64
cmake --build --preset macos-arm64

# 3. 运行测试与启动 Avalonia 桌面程序
dotnet test
dotnet run --project src/CADViewer.App
```

### 4.2 Windows x64 (Visual Studio 2022) 编译流
```powershell
# 1. 安装依赖 (推荐使用 vcpkg，或下载官方 OCCT Windows 预编译包)
vcpkg install opencascade:x64-windows

# 2. 生成 VS 2022 x64 工程或直接命令行编译 cadkernel.dll
cmake --preset win-x64
cmake --build --preset win-x64 --config Release

# 3. 用 Visual Studio 2022 打开 CADViewer.sln，选择 Release | x64 发布
dotnet publish src/CADViewer.App -c Release -r win-x64 --self-contained
```

### 4.3 GitHub 管理与 CI/CD 策略
- **分支模型**：`main` 为稳定主干；按阶段创建 `feat/phase1-kernel`、`feat/phase2-viewport` 等特性分支，测试通过后合并回 `main`。
- **双端 CI (`.github/workflows/build.yml`)**：每次 push / PR 自动在 `macos-latest` 与 `windows-latest` 上编译 C++ 内核、运行 `CADViewer.Kernel.Tests` 单元测试，打 Tag (`v*`) 时自动打包双端发行压缩包。

---

## 5. 分阶段开发里程碑

- [x] **Phase 0：环境准备、仓库初始化与双端工程脚手架**
  - 完成 Git 仓库初始化、`docs/PLAN.md`、`.gitignore`、`CADViewer.sln`、`CMakePresets.json` 与 GitHub Actions 配置
  - 跑通 `libcadkernel.dylib` (OCCT 7.9.3) 编译与 `.NET 10` P/Invoke 端到端冒烟测试
- [x] **Phase 1：STEP 解析、拓扑索引与冒烟验证**
  - 实现 `STEPControl_Reader` 加载、带 `FaceID`/`EdgeID` 的网格与边线离散化、`BRepAdaptor` 边面识别、`BRepExtrema`/`GProp` 测量与 `samples/demo_block_with_hole.step` 端到端回归验证（后续迭代补充完整 XCAF 装配树）
- [x] **Phase 2：OpenGL 3.3 视口与基础交互**
  - 实现 Avalonia `OpenGlControlBase` + Silk.NET 渲染管线（三点光照金属着色 + B-Rep 边线渲染 + 地面网格）、Z-Up 轨道/缩放/平移相机、等轴测/三视图/正交透视切换、左侧 XCAF 装配树显隐与高亮联动
- [x] **Phase 3：拓扑拾取与边面类型检视**
  - 实现 GPU Color-ID 离屏拾取（支持面/边过滤模式）、选中高亮、右侧边面检视面板（完整展示曲面/曲线类型与精确几何参数）以及「按面类型着色」视图与图例
- [x] **Phase 4：精密测量工具与 3D 标注**
  - 实现两实体最短距离（含 ΔX/ΔY/ΔZ）、夹角与模型体积/面积/重心计算；在 3D 视口叠加测量线段与 Avalonia 矢量悬浮标签，支持测量历史记录与 CSV 导出
- [ ] **Phase 5：大模型性能优化与双端打包发布**
  - 后台异步加载与进度反馈、按面合并绘制批处理、剖切面工具、macOS `.app`/`.dmg` 与 Windows `win-x64` 发布验证
