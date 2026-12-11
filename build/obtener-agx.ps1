# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

param([string]$Blender = 'C:\Program Files\Blender Foundation\Blender 5.1')

$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $Blender -PathType Leaf) { $Blender = Split-Path -Parent $Blender }
$source = Join-Path $Blender '5.1\datafiles\colormanagement\luts\AgX_Base_sRGB.cube'
if (-not (Test-Path -LiteralPath $source)) { throw "No se encuentra la LUT de Blender 5.1: $source" }
$hash = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash.ToLowerInvariant()
if ($hash -notin @('e707a36f3e90ee79bc342332febf91334c02ce3974cac700ece00ca9d4507491', '02f4d185608daa67fda01a1a48529bbc1533c8afdc826cde5c78f2eb5bb1b839')) {
    throw "SHA-256 de AgX no reconocido: $hash. Se requiere el archivo original de Blender 5.1.0."
}
$destination = Join-Path (Split-Path -Parent $PSScriptRoot) 'native\bin\agx'
[IO.Directory]::CreateDirectory($destination) | Out-Null
$path = Join-Path $destination 'AgX_Base_sRGB.cube'
Copy-Item -LiteralPath $source -Destination $path -Force
$notice = @"
AgX_Base_sRGB.cube

Source: Blender 5.1.0,
        release/datafiles/colormanagement/luts/AgX_Base_sRGB.cube

SHA-256 with LF line endings, as in the Blender source tree:
  e707a36f3e90ee79bc342332febf91334c02ce3974cac700ece00ca9d4507491
SHA-256 with CRLF line endings, as in a Windows copy:
  02f4d185608daa67fda01a1a48529bbc1533c8afdc826cde5c78f2eb5bb1b839

The values in this file are unmodified. Only the line endings may
differ from the copy in the Blender source tree.

AgX was created by Troy Sobotka and further developed by Zijun Eary
Zhou, Mark Faderbauer and Sakari Kapanen, as credited in the Blender
OpenColorIO configuration. Blender is distributed under the GNU General
Public License, version 3 or later, and this file is redistributed here
under those terms. It is a separate data file and is not covered by the
additional permission in LICENSE-EXCEPTION.
"@
[IO.File]::WriteAllText("$path.txt", $notice + "`n", [Text.UTF8Encoding]::new($false))
foreach ($oldName in 'agx-lut.bin', 'agx-lut.bin.sha256') {
    $oldPath = Join-Path $destination $oldName
    if (Test-Path -LiteralPath $oldPath) { Remove-Item -LiteralPath $oldPath -Force }
}
Write-Host "AgX original de Blender 5.1.0: $((Get-Item -LiteralPath $path).Length) bytes; SHA-256 $hash"
