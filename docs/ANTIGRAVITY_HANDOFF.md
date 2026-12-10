# Antigravity 执行交接文档 — CADViewer

## 1. 当前项目状态

仓库路径：`/Volumes/SolidigmExternalSSD/CodingProjects/CADViewer`
架构：`.NET 10` + `Avalonia UI 11` + `Silk.NET.OpenGL` (OpenGL 3.3 Core) + `OpenCASCADE 7.9.3` (C++17 C ABI 动态库)。

### 已完成并验证通过
- **架构规划与 CI**：`docs/PLAN.md`、`README.md`、`.github/workflows/build.yml`（macOS ARM64 + Windows x64 双端）、`.gitignore`。
- **C++ OCCT XCAF 内核 (`native/`)**：
  - `native/include/cadkernel_api.h` + `native/src/cadkernel_api.cpp`（版本 `0.2.0-occt-xcaf`）
  - 已通过 `cmake --preset macos-arm64 && cmake --build --preset macos-arm64` 编译为 `src/CADViewer.Kernel/runtimes/osx-arm64/native/libcadkernel.dylib`（149 KB）。
- **C# 内核绑定与端到端冒烟测试**：
  - `src/CADViewer.Kernel/`（P/Invoke + 跨平台 `NativeLibrary.SetDllImportResolver`）
  - `tests/CADViewer.SmokeTest/` 已全部通过：成功生成并加载 `samples/demo_block_with_hole.step`，完整读取 XCAF 装配树与零件/面级原始颜色，准确识别 6 个 Plane + 1 个 Cylinder、13 条 Line + 2 条 Circle，体积 `170575.222 mm³`、夹角 `90.00°` 均与解析解完全吻合。

### 已编写代码、待本机构建与运行验证
- `src/CADViewer.Renderer/`：`OrbitCamera.cs`、`RenderEnums.cs`、`CadViewportControl.cs`（OpenGL 3.3 Core 三点光照着色 + B-Rep 边线 + GPU Color-ID 离屏拾取 + 测量线段）。
- `src/CADViewer.App/`：`MainWindow.axaml`、`MainWindow.axaml.cs`、`ViewModels/MainViewModel.cs`（深色工业风三栏界面、XCAF 装配树显隐/高亮、边面检视面板、最短距/夹角/体积测量与 CSV 导出）。

---

## 2. 立即执行任务清单

1. **修复 `NETSDK1064: 未找到版本为 11.2.5 的包 Avalonia`**：
   - 检查 `/Users/sornoayan/.nuget/packages/avalonia/11.2.5` 是否存在损坏或解压不完整（建议清除 `rm -rf ~/.nuget/packages/avalonia/11.2.5` 或将 `CADViewer.App.csproj` 与 `CADViewer.Renderer.csproj` 中的 `Avalonia*` 升级到最新稳定版如 `11.3.*`，同时一并消除 `Tmds.DBus.Protocol` `NU1903` 警告）。
   - 执行 `dotnet restore --no-cache CADViewer.sln && dotnet build CADViewer.sln`。
2. **启动并验证 `CADViewer.App`**：
   - 运行 `dotnet run --project src/CADViewer.App`。
   - 验证启动后自动加载 `samples/demo_block_with_hole.step`：
     - 3D 视口正确显示钢蓝色主体 + 橙色圆柱孔 + 深色 B-Rep 边线与地面网格；
     - 鼠标左键轨道旋转、右键平移、滚轮缩放流畅；
     - 单击面/边可正确高亮并在右侧「边面检视」面板显示 `Cylinder` / `Plane` / `Circle` / `Line` 参数；
     - 切换「按面类型着色」「线框」以及「最短距」「夹角」「体积/面积」功能正常；
     - 若 macOS OpenGL 4.1 Core Profile 下 `glLineWidth > 1.0f` 引起渲染异常或拾取偏差，请一并修复。
3. **Git 提交与 GitHub 推送（按用户确认）**：
   - 检查 `git status`，在用户配置好 Git 身份与 GitHub 远端后提交初始版本并推送。
