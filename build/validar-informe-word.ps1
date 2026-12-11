# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

# Abre un informe de ejemplo sin interfaz, cuenta páginas y lo guarda como PDF.
param([string]$Document = 'TestResults\informe-ieee\estacion-ieee.docx')

$ErrorActionPreference = 'Stop'
$RootPath = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$DocumentPath = [IO.Path]::GetFullPath((Join-Path $RootPath $Document))
if (-not $DocumentPath.StartsWith($RootPath + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'El documento debe estar dentro del worktree.'
}
if (-not (Test-Path -LiteralPath $DocumentPath -PathType Leaf)) { throw "No existe $DocumentPath" }
$PdfPath = [IO.Path]::ChangeExtension($DocumentPath, '.pdf')
$Word = $null
$Report = $null
$DoNotSave = 0
try {
    $Word = New-Object -ComObject Word.Application
    $Word.Visible = $false
    $Word.DisplayAlerts = 0
    $Report = $Word.Documents.Open($DocumentPath, $false, $true, $false)
    $Report.Repaginate()
    $PageCount = $Report.ComputeStatistics(2)
    if ($PageCount -lt 2) { throw "Se esperaban al menos dos páginas: $PageCount" }
    $Format = 17
    $Report.SaveAs([ref]$PdfPath, [ref]$Format)
    Write-Host "Word abrió el informe: $PageCount páginas. PDF: $PdfPath"
}
finally {
    try {
        if ($null -ne $Report) {
            try { $Report.Close([ref]$DoNotSave) }
            finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($Report) }
        }
    }
    finally {
        if ($null -ne $Word) {
            try { $Word.Quit([ref]$DoNotSave) }
            finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($Word) }
        }
    }
}
