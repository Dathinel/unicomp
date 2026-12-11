# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot -Parent)
$env:UNICOMP_ENTORNO = 'C:\Programas de uso libre\Unicomp\.entorno'
$env:DOTNET_PROCESSOR_COUNT = '2'
$env:MSBUILDDISABLENODEREUSE = '1'
$env:DOTNET_CLI_USE_MSBUILD_SERVER = '0'
$env:TEMP = Join-Path (Get-Location) 'dist\uctex-temporales'
$env:TMP = $env:TEMP
New-Item -ItemType Directory -Force $env:TEMP | Out-Null
$filter = 'FullyQualifiedName~Assembly|FullyQualifiedName~Unicomp File|FullyQualifiedName~UnicompFile|FullyQualifiedName~ProjectFolder|FullyQualifiedName~Skeleton|FullyQualifiedName~ProjectMerge|FullyQualifiedName~GitMerge|FullyQualifiedName~Collab|FullyQualifiedName~Pbr|FullyQualifiedName~Surface|FullyQualifiedName~Lighting|FullyQualifiedName~BlenderBridge|FullyQualifiedName~OwnPart|FullyQualifiedName~Agent|FullyQualifiedName~Document|FullyQualifiedName~Texture|FullyQualifiedName~ProjectAssets'
$ErrorActionPreference = 'Continue'
& "$PSScriptRoot\dotnet-local.cmd" test Unicomp.slnx -warnaserror -p:UseSharedCompilation=false --filter ('"' + $filter + '"') --logger 'trx;LogFilePrefix=uctex' --results-directory 'TestResults\uctex' 2>&1 | Tee-Object -FilePath 'dist\uctex-pruebas.log'
exit $LASTEXITCODE
