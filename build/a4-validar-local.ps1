$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot -Parent)
$env:UNICOMP_ENTORNO = 'C:\Programas de uso libre\Unicomp\.entorno'
$env:DOTNET_PROCESSOR_COUNT = '2'
$env:UseSharedCompilation = 'false'
$env:UNICOMP_DATOS = Join-Path (Get-Location) 'dist\a4-datos'
$env:TEMP = $env:TMP = Join-Path (Get-Location) 'dist\a4-temp'
New-Item -ItemType Directory -Force $env:TEMP | Out-Null
& cmd.exe /d /c --% build\dotnet-local.cmd build Unicomp.slnx -c Debug --nologo -warnaserror -m:2 -nodeReuse:false > docs\evidencias-a4\integracion-build.log 2>&1
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& cmd.exe /d /c --% build\dotnet-local.cmd test Unicomp.slnx -c Debug --nologo -warnaserror -m:2 -nodeReuse:false --filter "(FullyQualifiedName~AnimationRender|FullyQualifiedName~FinalRender|FullyQualifiedName~Animation)&FullyQualifiedName!~FinalRenderMeasurementTests" > docs\evidencias-a4\integracion-pruebas.log 2>&1
exit $LASTEXITCODE
