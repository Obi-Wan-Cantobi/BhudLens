cmake_minimum_required(VERSION 3.20)

project(BhudLens VERSION 0.1.2 LANGUAGES CXX RC)

if (NOT CMAKE_SIZEOF_VOID_P EQUAL 8)
    message(FATAL_ERROR "BhudLens must be built for x64.")
endif ()

set(CMAKE_CXX_STANDARD          20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_MSVC_RUNTIME_LIBRARY  "MultiThreaded$<$<CONFIG:Debug>:Debug>")

file(GLOB _FXC_CANDIDATES "$ENV{ProgramFiles\(x86\)}/Windows Kits/10/bin/*/x64/fxc.exe")
list(SORT _FXC_CANDIDATES ORDER DESCENDING)
find_program(FXC_EXECUTABLE NAMES fxc HINTS ${_FXC_CANDIDATES})
if (NOT FXC_EXECUTABLE)
    list(GET _FXC_CANDIDATES 0 FXC_EXECUTABLE)
endif ()
if (NOT FXC_EXECUTABLE)
    message(FATAL_ERROR "fxc.exe was not found. Install the Windows 10/11 SDK.")
endif ()

set(GENERATED_DIR ${CMAKE_CURRENT_BINARY_DIR}/generated)
file(MAKE_DIRECTORY ${GENERATED_DIR})

set(SHADER_SOURCE ${CMAKE_CURRENT_SOURCE_DIR}/shaders/Composite.hlsl)

add_custom_command(
    OUTPUT  ${GENERATED_DIR}/CompositeVS.h
    COMMAND ${FXC_EXECUTABLE} /nologo /O3 /T vs_5_0 /E VSMain /Vn g_CompositeVS /Fh ${GENERATED_DIR}/CompositeVS.h ${SHADER_SOURCE}
    DEPENDS ${SHADER_SOURCE}
    VERBATIM)

add_custom_command(
    OUTPUT  ${GENERATED_DIR}/CompositePS.h
    COMMAND ${FXC_EXECUTABLE} /nologo /O3 /T ps_5_0 /E PSMain /Vn g_CompositePS /Fh ${GENERATED_DIR}/CompositePS.h ${SHADER_SOURCE}
    DEPENDS ${SHADER_SOURCE}
    VERBATIM)

add_custom_command(
    OUTPUT  ${GENERATED_DIR}/CompositeVSWarp.h
    COMMAND ${FXC_EXECUTABLE} /nologo /O3 /T vs_5_0 /E VSWarp /Vn g_CompositeVSWarp /Fh ${GENERATED_DIR}/CompositeVSWarp.h ${SHADER_SOURCE}
    DEPENDS ${SHADER_SOURCE}
    VERBATIM)

foreach (_ENTRY PSNearestBlock PSNearestSpread PSWarp)
    add_custom_command(
        OUTPUT  ${GENERATED_DIR}/Composite${_ENTRY}.h
        COMMAND ${FXC_EXECUTABLE} /nologo /O3 /T ps_5_0 /E ${_ENTRY} /Vn g_Composite${_ENTRY} /Fh ${GENERATED_DIR}/Composite${_ENTRY}.h ${SHADER_SOURCE}
        DEPENDS ${SHADER_SOURCE}
        VERBATIM)
endforeach ()

# The addon's version resource carries the IPC version, so a protocol change has to re-configure.
set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS include/bhudlens_ipc.h)

file(STRINGS include/bhudlens_ipc.h _IPC_VERSION_LINE REGEX "IPC_VERSION +=")
string(REGEX REPLACE ".*IPC_VERSION += ([0-9]+).*" "\\1" BHUDLENS_IPC_VERSION "${_IPC_VERSION_LINE}")

configure_file(src/Version.h.in  ${GENERATED_DIR}/Version.h @ONLY)
configure_file(src/Version.rc.in ${GENERATED_DIR}/Version.rc @ONLY)

add_library(BhudLens SHARED
    src/Addon.cpp
    src/Compositor.cpp
    src/EntryArcdps.cpp
    src/EntryNexus.cpp
    src/IpcClient.cpp
    src/StateBackup.cpp
    ${GENERATED_DIR}/CompositeVS.h
    ${GENERATED_DIR}/CompositePS.h
    ${GENERATED_DIR}/CompositePSNearestBlock.h
    ${GENERATED_DIR}/CompositePSNearestSpread.h
    ${GENERATED_DIR}/CompositeVSWarp.h
    ${GENERATED_DIR}/CompositePSWarp.h
    ${GENERATED_DIR}/Version.rc)

target_include_directories(BhudLens PRIVATE include src ${GENERATED_DIR})
target_compile_definitions(BhudLens PRIVATE WIN32_LEAN_AND_MEAN NOMINMAX UNICODE _UNICODE)
target_compile_options(BhudLens PRIVATE /W4 /permissive- /utf-8 /wd4100)
target_link_libraries(BhudLens PRIVATE d3d11 dxgi)
