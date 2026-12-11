# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

# Solo archivos versionados de los directorios propios, mas este script.
# -Comprobar no escribe y devuelve 1 si falta una cabecera.
[CmdletBinding()]
param([switch]$Comprobar)

$ErrorActionPreference = 'Stop'
$raiz = Split-Path -Parent $PSScriptRoot
$utf8 = New-Object System.Text.UTF8Encoding($false, $true)
$licencia = @(
    'SPDX-License-Identifier: GPL-3.0-only',
    'Copyright (C) 2026 Dathinel',
    '',
    'This file is part of Unicomp, licensed under the GNU General Public',
    'License version 3 only, with an additional permission under section 7',
    'for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.'
)

Push-Location $raiz
try {
    $archivos = @(& git -c core.quotepath=false ls-files --cached)
    if ($LASTEXITCODE -ne 0) { throw 'No se pudo obtener el inventario de Git.' }
    $ignorados = @(& git -c core.quotepath=false ls-files --cached --ignored --exclude-standard)
    if ($LASTEXITCODE -ne 0) { throw 'No se pudo consultar .gitignore.' }
    $archivos = @($archivos + 'build/poner-cabeceras.ps1' | Sort-Object -Unique)
    $totales = @{}
    $excluidos = @{}
    $faltan = 0
    foreach ($archivo in $archivos) {
        $motivo = $null
        if ($archivo -match '^externo/') { $motivo = 'submodulo de terceros' }
        elseif ($archivo -match '/' -and $archivo -notmatch '^(src|tests|build|native|guias|tools)/') { $motivo = 'fuera del alcance' }
        elseif ($archivo -in $ignorados) { $motivo = 'ignorado por Git' }
        elseif ($archivo -match '^build/licencias/') { $motivo = 'textos de terceros' }
        elseif ($archivo -match '\.patch$') { $motivo = 'parche de otro proyecto' }
        elseif ($archivo -match '(^|/)(obj|bin)/|\.(g|Designer)\.cs$') { $motivo = 'generado' }

        $extension = [IO.Path]::GetExtension($archivo).ToLowerInvariant()
        $nombre = [IO.Path]::GetFileName($archivo)
        $prefijo = $null
        $xml = $false
        if (-not $motivo) {
            if ($extension -in @('.cs', '.hlsl', '.hlsli', '.c', '.cpp', '.h', '.hpp', '.rs', '.ino', '.mjs', '.repl')) { $prefijo = '//' }
            elseif ($extension -eq '.wat') { $prefijo = ';;' }
            elseif ($extension -in @('.ps1', '.py', '.pyi', '.psm1', '.sh', '.toml', '.cmake', '.rsp') -or
                $nombre -in @('CMakeLists.txt', '.editorconfig', '.gitattributes', '.gitignore', '.gitmodules')) { $prefijo = '#' }
            elseif ($extension -in @('.cmd', '.bat')) { $prefijo = 'rem' }
            elseif ($extension -in @('.xaml', '.csproj', '.props', '.targets', '.slnx', '.xml', '.manifest')) { $xml = $true }
            else { $motivo = 'documentacion, datos o recurso; sin cabecera' }
        }
        if ($motivo) {
            $excluidos[$motivo]++
            Write-Verbose "Excluido: $archivo ($motivo)"
            continue
        }

        $ruta = Join-Path $raiz $archivo
        $bytes = [IO.File]::ReadAllBytes($ruta)
        $bom = $bytes.Length -ge 3 -and $bytes[0] -eq 239 -and $bytes[1] -eq 187 -and $bytes[2] -eq 191
        $inicio = 0
        if ($bom) { $inicio = 3 }
        $texto = $utf8.GetString($bytes, $inicio, $bytes.Length - $inicio)
        $primero = [regex]::Match($texto, '\r\n|\n|\r')
        $salto = "`n"
        if ($primero.Success) { $salto = $primero.Value }
        if ($xml) { $cabecera = '<!--' + $salto + ($licencia -join $salto) + $salto + '-->' }
        else {
            $lineas = foreach ($linea in $licencia) {
                if ($linea) { $prefijo + ' ' + $linea } else { $prefijo }
            }
            $cabecera = $lineas -join $salto
        }

        # Una mencion en el cuerpo no es una cabecera: comprobar en su posicion real.
        $posicion = 0
        if ($xml) {
            $declaracion = [regex]::Match($texto, '\A<\?xml\b[^?]*\?>[^\S\r\n]*(?:\r\n|\n|\r)?')
            if ($declaracion.Success) { $posicion = $declaracion.Length }
        } elseif ($extension -in @('.py', '.pyi', '.sh', '.ps1', '.psm1', '.mjs')) {
            $shebang = [regex]::Match($texto, '\A#![^\r\n]*(?:\r\n|\n|\r|$)')
            if ($shebang.Success) { $posicion = $shebang.Length }
            if ($extension -in @('.py', '.pyi')) {
                # PEP 263: la declaracion puede estar en la primera o segunda linea.
                $codificacion = [regex]::Match($texto, '\A(?:[^\r\n]*(?:\r\n|\n|\r))?[^\S\r\n]*#.*?coding[:=][^\r\n]*(?:\r\n|\n|\r|$)')
                if ($codificacion.Success) { $posicion = $codificacion.Length }
            }
        } elseif ($extension -in @('.cmd', '.bat')) {
            $echo = [regex]::Match($texto, '(?i)\A@echo off[^\S\r\n]*(?:\r\n|\n|\r|$)')
            if ($echo.Success) { $posicion = $echo.Length }
        }

        $tieneCabecera = $texto.Substring($posicion).StartsWith($cabecera, [StringComparison]::Ordinal)
        if (-not $tieneCabecera) {
            $spdx = [regex]::Match($texto, '(?m)^\s*(?://|#|;;|/\*|\*)\s*SPDX-License-Identifier:\s*([^\r\n*]+)')
            $copyrightAjeno = [regex]::IsMatch($texto, '(?im)^\s*(?://|#|;;|/\*|\*|<!--)[^\r\n]*copyright\s*(?:\(c\)|\d{4})(?![^\r\n]*Dathinel)')
            if (($spdx.Success -and $spdx.Groups[1].Value.Trim() -ne 'GPL-3.0-only') -or $copyrightAjeno) {
                $excluidos['licencia o copyright ajeno']++
                Write-Host "Excluido: $archivo (licencia o copyright ajeno)"
                continue
            }
            if ($spdx.Success) { throw "Cabecera SPDX propia incompleta o fuera de posicion: $archivo; no se duplica." }
            $faltan++
            if ($Comprobar) { Write-Host "Falta cabecera: $archivo" }
            else {
                $separador = ''
                if ($posicion -gt 0 -and $texto[$posicion - 1] -notin @("`r", "`n")) { $separador = $salto }
                $nuevo = $texto.Insert($posicion, $separador + $cabecera + $salto + $salto)
                $contenido = $utf8.GetBytes($nuevo)
                if ($bom) { $contenido = [byte[]](@(239, 187, 191) + $contenido) }
                [IO.File]::WriteAllBytes($ruta, $contenido)
            }
        }
        $tipo = $extension
        if ($nombre -eq 'CMakeLists.txt' -or -not $extension) { $tipo = $nombre }
        $totales[$tipo]++
    }
    foreach ($tipo in ($totales.Keys | Sort-Object)) { Write-Host "$tipo : $($totales[$tipo])" }
    foreach ($motivo in ($excluidos.Keys | Sort-Object)) { Write-Host "Excluidos ($motivo): $($excluidos[$motivo])" }
    if ($Comprobar) {
        Write-Host "Cabeceras pendientes: $faltan"
        if ($faltan) { exit 1 }
    } else { Write-Host "Cabeceras anadidas: $faltan" }
    exit 0
} finally { Pop-Location }
