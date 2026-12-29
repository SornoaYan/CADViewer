cmake_minimum_required(VERSION 3.24)
project(cadkernel VERSION 0.1.0 LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

# Help CMake locate Homebrew OpenCASCADE on macOS automatically
if(APPLE)
    list(APPEND CMAKE_PREFIX_PATH "/opt/homebrew/opt/opencascade" "/usr/local/opt/opencascade")
endif()

find_package(OpenCASCADE REQUIRED)

add_library(cadkernel SHARED
    src/cadkernel_api.cpp
)

target_include_directories(cadkernel
    PUBLIC
        $<BUILD_INTERFACE:${CMAKE_CURRENT_SOURCE_DIR}/include>
    PRIVATE
        ${OpenCASCADE_INCLUDE_DIR}
)

target_compile_definitions(cadkernel PRIVATE CADKERNEL_EXPORTS)
if(WIN32)
    target_compile_definitions(cadkernel PRIVATE NOMINMAX _CRT_SECURE_NO_WARNINGS)
endif()

# Core OCCT libraries
set(CK_OCCT_LIBS
    TKernel
    TKMath
    TKG2d
    TKG3d
    TKGeomBase
    TKBRep
    TKGeomAlgo
    TKTopAlgo
    TKPrim
    TKBO
    TKFillet
    TKShHealing
    TKMesh
    TKXSBase
    TKLCAF
    TKCAF
    TKXCAF
)

# OCCT 7.8+ consolidated STEP libraries into TKDESTEP; OCCT 7.7 uses TKXDESTEP/TKSTEP
if(TARGET TKDESTEP)
    list(APPEND CK_OCCT_LIBS TKDESTEP)
elseif(TARGET TKXDESTEP)
    list(APPEND CK_OCCT_LIBS TKXDESTEP TKSTEP TKSTEPAttr TKSTEPBase TKSTEP209)
else()
    list(APPEND CK_OCCT_LIBS TKDESTEP)
endif()

# Multi-format Data Exchange modules (IGES, STL, OBJ, glTF + RWMesh)
foreach(_de_lib TKDEIGES TKDESTL TKDEOBJ TKDEGLTF TKRWMesh)
    if(TARGET ${_de_lib})
        list(APPEND CK_OCCT_LIBS ${_de_lib})
    endif()
endforeach()

target_link_libraries(cadkernel PRIVATE ${CK_OCCT_LIBS})

# Copy compiled shared library to .NET runtimes/<rid>/native/ automatically
if(NOT DEFINED CADKERNEL_RID)
    if(APPLE)
        set(CADKERNEL_RID "osx-arm64")
    elseif(WIN32)
        set(CADKERNEL_RID "win-x64")
    else()
        set(CADKERNEL_RID "linux-x64")
    endif()
endif()

set(DOTNET_NATIVE_OUT "${CMAKE_CURRENT_SOURCE_DIR}/../src/CADViewer.Kernel/runtimes/${CADKERNEL_RID}/native")

add_custom_command(TARGET cadkernel POST_BUILD
    COMMAND ${CMAKE_COMMAND} -E make_directory "${DOTNET_NATIVE_OUT}"
    COMMAND ${CMAKE_COMMAND} -E copy_if_different "$<TARGET_FILE:cadkernel>" "${DOTNET_NATIVE_OUT}/"
    COMMENT "Copying $<TARGET_FILE_NAME:cadkernel> to ${DOTNET_NATIVE_OUT}"
)
