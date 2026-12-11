# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

# unicomp_occt.dll: el envoltorio C de OCCT para Unicomp. Lo compila build\compilar-occt.ps1.
cmake_minimum_required(VERSION 3.21)
project(unicomp_occt LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreadedDLL")
# /EHa en vez del /EHsc de serie (si no, cl avisa D9025).
string(REPLACE "/EHsc" "" CMAKE_CXX_FLAGS "${CMAKE_CXX_FLAGS}")

find_package(OpenCASCADE REQUIRED CONFIG)

add_library(unicomp_occt SHARED unicomp_occt.cpp unicomp_occt.h)
# /EHa: los accesos indebidos (SEH) se pueden atrapar como excepciones de C++ (ScopedTranslator).
# Las cabeceras de OCCT van con <> y sin avisos; el código propio, con /W4 /WX.
target_compile_options(unicomp_occt PRIVATE /EHa /W4 /WX /utf-8 /permissive- /external:anglebrackets /external:W0)
target_include_directories(unicomp_occt SYSTEM PRIVATE ${OpenCASCADE_INCLUDE_DIR})
target_link_libraries(unicomp_occt PRIVATE
  TKernel TKMath TKG2d TKG3d TKGeomBase TKBRep TKGeomAlgo TKTopAlgo TKPrim TKBO TKBool
  TKFillet TKOffset TKFeat TKShHealing TKMesh TKHLR TKXSBase TKDE TKDESTEP TKCDF TKLCAF TKCAF TKXCAF)
