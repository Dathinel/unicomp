# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

param([string]$Origen = "$PSScriptRoot\..\dist\biblioteca", [string]$Salida = "$PSScriptRoot\..\dist\paquetes", [string]$Version = '1.0.0')
$ErrorActionPreference = 'Stop'
python "$PSScriptRoot\empaquetar.py" --origen $Origen --salida $Salida --version $Version
exit $LASTEXITCODE
