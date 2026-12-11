@echo off
rem SPDX-License-Identifier: GPL-3.0-only
rem Copyright (C) 2026 Dathinel
rem
rem This file is part of Unicomp, licensed under the GNU General Public
rem License version 3 only, with an additional permission under section 7
rem for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

rem Ejecuta el SDK de .NET del entorno propio (.entorno\dotnet) con la cache NuGet local.
setlocal
set "RAIZ=%~dp0.."
set "ENTORNO=%RAIZ%\.entorno"
if defined UNICOMP_ENTORNO set "ENTORNO=%UNICOMP_ENTORNO%"
set "DOTNET_ROOT=%ENTORNO%\dotnet"
set "NUGET_PACKAGES=%ENTORNO%\nuget"
set "DOTNET_CLI_HOME=%ENTORNO%"
set "DOTNET_CLI_FORCE_UTF8_ENCODING=1"
set "DOTNET_MULTILEVEL_LOOKUP=0"
set "DOTNET_CLI_TELEMETRY_OPTOUT=1"
set "DOTNET_NOLOGO=1"
set "DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1"
set "PATH=%DOTNET_ROOT%;%PATH%"
rem Listo = existe la marca .sdk-<version> (de global.json); dotnet.exe no basta tras un apagon.
set "SDKVER="
for /f "usebackq tokens=2 delims=:, " %%v in (`findstr /i /c:"\"version\"" "%RAIZ%\global.json"`) do if not defined SDKVER set "SDKVER=%%~v"
if not exist "%DOTNET_ROOT%\.sdk-%SDKVER%" goto preparar
if not exist "%DOTNET_ROOT%\dotnet.exe" goto preparar
goto ejecutar
:preparar
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0preparar-entorno.ps1" || exit /b 1
:ejecutar
"%DOTNET_ROOT%\dotnet.exe" %*
exit /b %errorlevel%
