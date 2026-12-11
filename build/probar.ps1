# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

# Compila y corre las pruebas con el SDK de .entorno\ (o UNICOMP_ENTORNO), con -warnaserror. Sale con 0 si todo pasó.
# Uso: powershell -NoProfile -ExecutionPolicy Bypass -File build\probar.ps1 [-Filtro "texto"] [-Procesos 2]
param([string]$Filtro = '', [int]$Procesos = 2)

$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$Raiz = Split-Path -Parent $PSScriptRoot
$Dotnet = Join-Path $PSScriptRoot 'dotnet-local.cmd'
$Solucion = Join-Path $Raiz 'Unicomp.slnx'

Write-Host "[probar] Restaurando con los lockfiles..."
& $Dotnet restore $Solucion --locked-mode --nologo "-m:$Procesos" -nodeReuse:false
if ($LASTEXITCODE -ne 0) { Write-Host "[probar] No se pudo restaurar con los lockfiles."; exit 1 }

Write-Host "[probar] Compilando $Solucion..."
& $Dotnet build $Solucion -c Debug --no-restore --nologo -warnaserror "-m:$Procesos" -nodeReuse:false -p:UseSharedCompilation=false
if ($LASTEXITCODE -ne 0) { Write-Host "[probar] No compila (o hay advertencias)."; exit 1 }

Write-Host "[probar] Corriendo las pruebas..."
$argumentos = @('test', $Solucion, '--no-build', '-c', 'Debug', '--nologo', "-m:$Procesos", '-nodeReuse:false')
$resultados = Join-Path $Raiz ('dist\pruebas\' + [guid]::NewGuid().ToString('N'))
$argumentos += @('--logger', 'trx', '--results-directory', $resultados)
# dotnet-local.cmd reenvía %*: el filtro va entre comillas para que cmd.exe no lo parta.
if ($Filtro) { $argumentos += @('--filter', ('"FullyQualifiedName~' + $Filtro + '"')) }
# Las pruebas con QEMU (EstacionFirmwareTests) se omiten sin el módulo, arduino-cli o el sketch: se cuentan para que no pase
# desapercibido un verde sin ellas.
$agxSkipped = 0
$qemuOmitidas = 0
$resumenes = 0
& $Dotnet @argumentos | ForEach-Object {
    Write-Host $_
    if ($_ -match '^\s*(Omitido|Skipped)\s+\S*Agx') { $agxSkipped++ }
    if ($_ -match '^\s*(Omitido|Skipped)\s+\S*EstacionFirmwareTests') { $qemuOmitidas++ }
    if ($_ -match '(Superado|Passed):\s+\d+') { $resumenes++ }
}
$codigo = $LASTEXITCODE
$agxOmitidas = 0
foreach ($archivo in Get-ChildItem -LiteralPath $resultados -Filter '*.trx' -ErrorAction SilentlyContinue) {
    [xml]$informe = Get-Content -LiteralPath $archivo.FullName -Raw -Encoding UTF8
    foreach ($prueba in $informe.SelectNodes("//*[local-name()='UnitTestResult' and @outcome='NotExecuted']")) {
        if ($prueba.InnerText -like '*Falta la LUT de AgX*') { $agxOmitidas++ }
    }
}
Remove-Item -LiteralPath $resultados -Recurse -Force -ErrorAction SilentlyContinue
if ($agxOmitidas -gt 0) {
    Write-Host "[probar] Omitidas por falta de la LUT de AgX: $agxOmitidas; corre build\obtener-agx.ps1"
}
# Un filtro que no coincide con nada sale con 0 sin correr ninguna prueba: eso no es un verde.
if ($codigo -eq 0 -and $resumenes -eq 0) { Write-Host "[probar] No corrió ninguna prueba (¿el filtro no coincide con nada?)."; exit 1 }
if ($agxSkipped -gt 0) {
    Write-Host "[probar] $agxSkipped pruebas de AgX omitidas: falta agx\AgX_Base_sRGB.cube; corre build\obtener-agx.ps1."
}
if ($qemuOmitidas -gt 0) {
    Write-Host "[probar] $qemuOmitidas pruebas con QEMU omitidas: falta el módulo (build\compilar-qemu-esp32.ps1), arduino-cli o el sketch de la estación (UNICOMP_ESTACION_FIRMWARE o .entorno\estacion\estacion_meteo)."
}
if ($codigo -ne 0) { Write-Host "[probar] Hay pruebas que fallan."; exit 1 }
Write-Host "[probar] Todo pasó."
exit 0
