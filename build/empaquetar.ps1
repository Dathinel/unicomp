param([string]$Origen = "$PSScriptRoot\..\dist\biblioteca", [string]$Salida = "$PSScriptRoot\..\dist\paquetes", [string]$Version = '1.0.0')
$ErrorActionPreference = 'Stop'
python "$PSScriptRoot\empaquetar.py" --origen $Origen --salida $Salida --version $Version
exit $LASTEXITCODE
