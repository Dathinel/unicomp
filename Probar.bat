@echo off
rem SPDX-License-Identifier: GPL-3.0-only
rem Copyright (C) 2026 Dathinel
rem
rem This file is part of Unicomp, licensed under the GNU General Public
rem License version 3 only, with an additional permission under section 7
rem for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

rem Prepara .entorno\ la primera vez (build\dotnet-local.cmd lo hace solo) y corre build\probar.ps1.
rem   Probar.bat                  compila con -warnaserror y corre todas las pruebas
rem   Probar.bat -Filtro Texto    solo las pruebas cuyo nombre contiene Texto
rem Variables: UNICOMP_ENTORNO (otro entorno), UNICOMP_SIN_PAUSA=1 (sin pausa final).
setlocal
chcp 65001 >nul
title Unicomp - pruebas del nucleo
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build\probar.ps1" %*
set "CODIGO=%errorlevel%"
if not "%UNICOMP_SIN_PAUSA%"=="1" pause
exit /b %CODIGO%
