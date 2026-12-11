# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

# Prueba de humo del módulo unicomp-mcu-esp32 (F1.2) con el mundo mínimo de mundo-prueba.exe, sin Unicomp:
#   1. vectores de conformidad del §2.4.6;
#   2. la estación (firmware real) arranca dentro del módulo y saca sus tramas CSV por el anillo UART, con el ADC, el
#      anemómetro (G27), el I2C por llamada, una orden por UART_RX (p0=…, guardada en NVS) y un reinicio por EN;
#   3. flancos.ino: los flancos con sello llegan exactos (dt = 20 000 µs a 50 Hz);
#   4. conmuta.ino: M2W se llena y el corte anticipado conserva el orden de los sellos;
#   5. wifi_ap.ino: TCP por el reenvío del 3333 (SLIRP);
#   6. matar el proceso: la espera de la barrera lo ve en el acto.
#   tools\qemu-anfitrion\humo.ps1 [-Entorno <.entorno>]
# Necesita build\compilar-qemu-esp32.ps1 hecho y la imagen de la estación de F0 en .entorno\qemu-esp32\firmware;
# las de flancos, conmuta y wifi_ap las compila con el arduino-cli del Arduino IDE si faltan.
param([string]$Entorno)
$ErrorActionPreference = 'Stop'
if (-not $Entorno) { $Entorno = if ($env:UNICOMP_ENTORNO) { $env:UNICOMP_ENTORNO } else { Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) '.entorno' } }
$q = Join-Path $Entorno 'qemu-esp32'
$mundo = Join-Path $q 'bin-rel\mundo-prueba.exe'
$modulo = Join-Path $q 'modulo\unicomp-mcu-esp32.exe'
$fw = Join-Path $q 'firmware'
$cli = "$env:ProgramFiles\Arduino IDE\resources\app\lib\backend\resources\arduino-cli.exe"
$tmp = Join-Path $env:TEMP "humo-mcu-$PID"
New-Item -ItemType Directory -Force $tmp | Out-Null
$fallos = 0

function Imagen([string]$nombre) {
    $bin = Join-Path $fw "$nombre\$nombre.ino.merged.bin"
    if (-not (Test-Path $bin)) {
        if (-not (Test-Path $cli)) { throw "falta $bin y no hay arduino-cli para compilarlo" }
        & $cli compile --fqbn esp32:esp32:nodemcu-32s --output-dir (Join-Path $fw $nombre) (Join-Path $PSScriptRoot $nombre) | Out-Null
        if ($LASTEXITCODE) { throw "arduino-cli no compiló $nombre" }
    }
    $bin
}
function Correr([string]$caso, [string[]]$args2) {
    $out = Join-Path $tmp "$caso.out"; $err = Join-Path $tmp "$caso.err"
    $p = Start-Process -FilePath $mundo -ArgumentList (@('--modulo', "`"$modulo`"") + $args2) -NoNewWindow -Wait -PassThru `
        -RedirectStandardOutput $out -RedirectStandardError $err
    [pscustomobject]@{ Codigo = $p.ExitCode; Uart = (Get-Content -Raw $out); Err = (Get-Content -Raw $err) }
}
function Comprobar([string]$que, [bool]$ok, $r) {
    if ($ok) { Write-Host "  bien: $que" } else { Write-Host "  MAL: $que"; if ($r) { Write-Host $r.Err }; $script:fallos++ }
}

Write-Host '1. vectores'
& $mundo --vectores | Out-Null
Comprobar 'cabecera, PIN_STATE, PIN_LEVEL, UART_TX y PAD' ($LASTEXITCODE -eq 0) $null

Write-Host '2. la estación'
$r = Correr 'estacion' @('--flash', "`"$(Imagen 'estacion_meteo')`"", '--segundos', '5.5', '--adc', '32=1350', '--adc', '33=1673',
    '--adc', '34=223', '--adc', '35=1650', '--pulsos', '27,50', '--i2c', '38,77', '--enviar', '1500:p0=1000.50', '--reiniciar', '2500')
Comprobar 'el mundo de prueba no vio nada inválido y el cierre fue limpio' ($r.Codigo -eq 0) $r
Comprobar 'arranca (cabecera de la estación) y vuelve a arrancar tras EN' (([regex]::Matches($r.Uart, 'Estacion meteorologica')).Count -eq 2) $r
Comprobar 'escaneo I2C por llamada: 0x38 y 0x77' ($r.Uart -match '# I2C: 0x38 0x77') $r
Comprobar 'UART_RX y NVS: p0 = 1000.50 tras el reinicio' ($r.Uart -match '# p0 = 1000\.50 hPa') $r
$tramas = [regex]::Matches($r.Uart, '(?m)^\d+,[^,]*,[^,]*,[^,]*,[^,]*,[^,]*,[^,]*,[^,]*,[^,]*,1350,1673,223,3300,(\d+\.\d+)\r?$')
Comprobar "tramas CSV con el ADC exacto (1350, 1673, 223 y 3300 mV): $($tramas.Count)" ($tramas.Count -ge 3) $r
Comprobar 'anemómetro a 50,00 Hz' (@($tramas | Where-Object { $_.Groups[1].Value -eq '50.00' }).Count -ge 1) $r
Comprobar 'RESET por EN (motivo 2)' ($r.Err -match 'RESET motivo 2') $r

Write-Host '3. flancos con sello'
$r = Correr 'flancos' @('--flash', "`"$(Imagen 'flancos')`"", '--segundos', '2.6', '--pulsos', '27,50')
Comprobar 'dt = 20 000 µs exactos' ($r.Codigo -eq 0 -and $r.Uart -match 'dt_min=20000 dt_max=20000') $r

Write-Host '4. corte anticipado'
$r = Correr 'conmuta' @('--flash', "`"$(Imagen 'conmuta')`"", '--segundos', '0.8', '--cuanto', '10000000')
Comprobar 'M2W lleno: cortes y sellos en orden' ($r.Codigo -eq 0 -and $r.Err -match 'cortes [1-9]') $r

Write-Host '5. Wi-Fi y reenvío'
$r = Correr 'wifi' @('--flash', "`"$(Imagen 'wifi_ap')`"", '--segundos', '6', '--reenvio', '13333:3333', '--tcp', '3000')
Comprobar 'TCP por 127.0.0.1:13333 hasta el 3333 del ESP32' ($r.Codigo -eq 0 -and $r.Err -match 'eco: hola') $r

Write-Host '6. proceso muerto'
$r = Correr 'tumbar' @('--flash', "`"$(Imagen 'estacion_meteo')`"", '--segundos', '2', '--tumbar', '1000')
Comprobar 'la barrera ve el proceso muerto' ($r.Codigo -eq 0 -and $r.Err -match 've el proceso muerto') $r

Remove-Item -Recurse -Force $tmp
if ($fallos) { Write-Host "MAL: $fallos comprobaciones fallaron"; exit 1 }
Write-Host 'BIEN'
