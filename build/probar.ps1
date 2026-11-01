# Compila y corre las pruebas con el SDK de .entorno\ (o UNICOMP_ENTORNO), con -warnaserror. Sale con 0 si todo pasó.
# Uso: powershell -NoProfile -ExecutionPolicy Bypass -File build\probar.ps1 [-Filtro "texto"]
param([string]$Filtro = '')

$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$Raiz = Split-Path -Parent $PSScriptRoot
$Dotnet = Join-Path $PSScriptRoot 'dotnet-local.cmd'
$Solucion = Join-Path $Raiz 'Unicomp.slnx'

Write-Host "[probar] Compilando $Solucion..."
& $Dotnet build $Solucion -c Debug --nologo -warnaserror
if ($LASTEXITCODE -ne 0) { Write-Host "[probar] No compila (o hay advertencias)."; exit 1 }

Write-Host "[probar] Corriendo las pruebas..."
$argumentos = @('test', $Solucion, '--no-build', '-c', 'Debug', '--nologo')
# dotnet-local.cmd reenvía %*: el filtro va entre comillas para que cmd.exe no lo parta.
if ($Filtro) { $argumentos += @('--filter', ('"FullyQualifiedName~' + $Filtro + '"')) }
& $Dotnet @argumentos
if ($LASTEXITCODE -ne 0) { Write-Host "[probar] Hay pruebas que fallan."; exit 1 }
Write-Host "[probar] Todo pasó."
exit 0
