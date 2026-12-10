# CADViewer

跨平台（macOS ARM64 / Windows x64）STEP 数模查看器，基于 **.NET 10 + Avalonia UI + Silk.NET (OpenGL 3.3) + OpenCASCADE (OCCT C ABI)** 构建。

## 核心特性（规划）
- **STEP AP203 / AP214 / AP242 解析**：支持 XCAF 装配树、零件名称、原始颜色与单位换算。
- **精确 B-Rep 边面类型识别**：支持平面、圆柱面、圆锥面、球面、环面、B-Spline 曲面，以及直线、圆弧、椭圆、样条曲线的类型与参数检视；支持「按面类型着色」视图。
- **精密测量工具**：基于 OCCT `BRepExtrema` 与 `GProp` 的精确两点距离（含 $\Delta X / \Delta Y / \Delta Z$）、边长、半径/直径、两实体最短距离、夹角、表面积与体积计算。

## 快速构建

详见 [架构设计文档与双端工程规划](docs/PLAN.md)。

### macOS (Apple Silicon)
```bash
brew install opencascade cmake
cd native && cmake --preset macos-arm64 && cmake --build --preset macos-arm64 && cd ..
dotnet run --project tests/CADViewer.SmokeTest
dotnet run --project src/CADViewer.App

# 打包并安装为本地应用 /Applications/CADViewer.app
./scripts/package-macos-app.sh --install
```

### Windows (x64 / Visual Studio 2022)
```powershell
vcpkg install opencascade:x64-windows
cd native; cmake --preset win-x64; cmake --build --preset win-x64 --config Release; cd ..
# 直接用 Visual Studio 2022 打开 CADViewer.sln，或命令行发布：
dotnet publish src/CADViewer.App -c Release -r win-x64 --self-contained
```
