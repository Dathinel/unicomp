# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

# unicomp_jolt.dll: el envoltorio C de Jolt Physics para Unicomp (diseno-micros-fisica.md §5.1). Lo compila build\compilar-jolt.ps1
# con -DJOLT_PHYSICS_ROOT=<fuente de Jolt 5.7.0>; Jolt entra estático y con el runtime de C++ estático (solo pide KERNEL32).
cmake_minimum_required(VERSION 3.21)
project(unicomp_jolt LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded")

if(NOT DEFINED JOLT_PHYSICS_ROOT OR NOT EXISTS "${JOLT_PHYSICS_ROOT}/Build/CMakeLists.txt")
  message(FATAL_ERROR "JOLT_PHYSICS_ROOT tiene que apuntar a la fuente de Jolt 5.7.0 (build\\compilar-jolt.ps1 lo pone).")
endif()

# Jolt como biblioteca estática dentro de la DLL: precisión simple, determinista entre plataformas, sin GPU, sin depuración visual
# ni perfilador, y el mismo runtime estático que el envoltorio.
set(JPH_BUILD_SHARED OFF CACHE BOOL "" FORCE)
set(DOUBLE_PRECISION OFF CACHE BOOL "" FORCE)
set(CROSS_PLATFORM_DETERMINISTIC ON CACHE BOOL "" FORCE)
set(OBJECT_LAYER_BITS 16 CACHE STRING "" FORCE)
set(USE_STATIC_MSVC_RUNTIME_LIBRARY ON CACHE BOOL "" FORCE)
set(INTERPROCEDURAL_OPTIMIZATION OFF CACHE BOOL "" FORCE)
set(DEBUG_RENDERER_IN_DEBUG_AND_RELEASE OFF CACHE BOOL "" FORCE)
set(PROFILER_IN_DEBUG_AND_RELEASE OFF CACHE BOOL "" FORCE)
set(ENABLE_OBJECT_STREAM OFF CACHE BOOL "" FORCE)
set(GENERATE_DEBUG_SYMBOLS OFF CACHE BOOL "" FORCE)
set(ENABLE_ALL_WARNINGS OFF CACHE BOOL "" FORCE)
set(JPH_USE_DX12 OFF CACHE BOOL "" FORCE)
set(JPH_USE_VK OFF CACHE BOOL "" FORCE)
set(JPH_USE_MTL OFF CACHE BOOL "" FORCE)
set(TARGET_UNIT_TESTS OFF CACHE BOOL "" FORCE)
set(TARGET_HELLO_WORLD OFF CACHE BOOL "" FORCE)
set(TARGET_PERFORMANCE_TEST OFF CACHE BOOL "" FORCE)
set(TARGET_SAMPLES OFF CACHE BOOL "" FORCE)
set(TARGET_VIEWER OFF CACHE BOOL "" FORCE)
add_subdirectory("${JOLT_PHYSICS_ROOT}/Build" jolt EXCLUDE_FROM_ALL)

add_library(unicomp_jolt SHARED unicomp_jolt.cpp unicomp_jolt.h)
# El código propio con /W4 /WX; las cabeceras de Jolt, sin avisos. /fp:precise como Jolt determinista.
target_compile_options(unicomp_jolt PRIVATE /W4 /WX /utf-8 /permissive- /fp:precise /external:anglebrackets /external:W0
  "/external:I${JOLT_PHYSICS_ROOT}")
target_link_libraries(unicomp_jolt PRIVATE Jolt)
