# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

# La tabla del ADC del ESP32 emulado (diseno-micros-fisica.md §2.4.7, «La tabla»): compila tools\qemu-anfitrion\barrido_adc con el
# arduino-cli del Arduino IDE, lo corre en el módulo (mundo-prueba) y deja native\unicomp-mcu-esp32\adc-esp32-vref1100.csv: para cada
# cuenta 0-4095, los mV que da la calibración del núcleo (la de analogReadMilliVolts) en ADC1 y ADC2 con las cuatro atenuaciones.
# Comprueba los cuatro puntos medidos en F0 (ADC1 a 11 dB). Se vuelve a correr al cambiar de núcleo esp32.
#   build\medir-tabla-adc.ps1 [-Modulo <carpeta del módulo>]
param([string]$Modulo)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$entorno = if ($env:UNICOMP_ENTORNO) { $env:UNICOMP_ENTORNO } else { Join-Path $repo '.entorno' }
$q = Join-Path $entorno 'qemu-esp32'
if (-not $Modulo) { $Modulo = if ($env:UNICOMP_MODULO_ESP32) { $env:UNICOMP_MODULO_ESP32 } else { Join-Path $q 'modulo' } }
$mundo = Join-Path $q 'bin-rel\mundo-prueba.exe'
$cli = "$env:ProgramFiles\Arduino IDE\resources\app\lib\backend\resources\arduino-cli.exe"
$fw = Join-Path $q 'firmware\barrido_adc'
$bin = Join-Path $fw 'barrido_adc.ino.merged.bin'
& $cli compile --fqbn esp32:esp32:nodemcu-32s --output-dir $fw (Join-Path $repo 'tools\qemu-anfitrion\barrido_adc') | Out-Null
if ($LASTEXITCODE) { throw 'arduino-cli no compiló barrido_adc' }
$tmp = Join-Path $env:TEMP "tabla-adc-$PID"
New-Item -ItemType Directory -Force $tmp | Out-Null
Copy-Item $bin "$tmp\flash.bin"
$p = Start-Process -FilePath $mundo -ArgumentList @('--modulo', "`"$(Join-Path $Modulo 'unicomp-mcu-esp32.exe')`"", '--flash', "`"$tmp\flash.bin`"", '--segundos', '6') `
    -NoNewWindow -Wait -PassThru -RedirectStandardOutput "$tmp\uart.txt" -RedirectStandardError "$tmp\err.txt"
# La tabla sale por la UART: lo que cuenta es que esté entera (un cierre lento del módulo no la invalida).
if ($p.ExitCode) { Get-Content "$tmp\err.txt" | Select-Object -Last 4 | Write-Host }
# mundo-prueba escribe la UART tal cual: el \r\n del firmware deja líneas vacías entre medias.
$lineas = @(Get-Content "$tmp\uart.txt" | Where-Object { $_ -ne '' })
$i = [Array]::IndexOf($lineas, 'raw,adc1_a0,adc1_a1,adc1_a2,adc1_a3,adc2_a0,adc2_a1,adc2_a2,adc2_a3')
$fin = [Array]::IndexOf($lineas, '# fin')
if ($i -lt 0 -or $fin -ne $i + 4097) { throw "La salida de barrido_adc no trae las 4096 filas (cabecera en $i, fin en $fin)." }
$version = ($lineas | Where-Object { $_ -like '# arduino-esp32*' } | Select-Object -First 1)
$avisos = $lineas | Where-Object { $_ -like '# ADC*' }
$tabla = $lineas[$i..($fin - 1)]
$a3 = @{}; foreach ($l in $tabla[1..4096]) { $c = $l.Split(','); $a3[[int]$c[0]] = [int]$c[4] }
$f0 = @{ 100 = 223; 1500 = 1350; 1900 = 1673; 2000 = 1753 }
foreach ($raw in $f0.Keys) { if ([Math]::Abs($a3[$raw] - $f0[$raw]) -gt 1) { throw "ADC1 a 11 dB: la cuenta $raw da $($a3[$raw]) mV y en F0 dio $($f0[$raw])." } }
$salida = Join-Path $repo 'native\unicomp-mcu-esp32\adc-esp32-vref1100.csv'
$cabecera = @("$version (medida con tools\qemu-anfitrion\barrido_adc, build\medir-tabla-adc.ps1)", '# vref 1100 mV (eFuse del módulo); -1 = sin calibración para esa unidad y atenuación') + $avisos
[IO.File]::WriteAllLines($salida, [string[]]($cabecera + $tabla), (New-Object Text.UTF8Encoding $false))
Remove-Item -Recurse -Force $tmp
Write-Host "Tabla en $salida ($($tabla.Count - 1) cuentas; F0 a 11 dB: 100 -> $($a3[100]), 1500 -> $($a3[1500]), 1900 -> $($a3[1900]), 2000 -> $($a3[2000]) mV)."
