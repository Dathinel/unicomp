param([string]$Proyecto = 'tests\Unicomp.Core.Tests\Unicomp.Core.Tests.csproj', [string]$Filtro = 'FullyQualifiedName~LibrarySetTests', [switch]$Compilar)
$ErrorActionPreference = 'Stop'
$env:UNICOMP_ENTORNO = 'D:\Proyectos\Programas de uso libre\Unicomp\.entorno'
$env:UNICOMP_MODELADO = 'D:\cosas uni\Modelado 3D\componentes'
$env:TEMP = 'D:\tmp-integracion\codex-p0'
$env:TMP = $env:TEMP
$env:DOTNET_PROCESSOR_COUNT = '2'
$env:DOTNET_CLI_HOME = $env:TEMP
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:NUGET_PACKAGES = Join-Path $env:UNICOMP_ENTORNO 'nuget'
$env:MSBUILDDISABLENODEREUSE = '1'
New-Item -ItemType Directory -Force -Path $env:TEMP | Out-Null
$dotnet = Join-Path $env:UNICOMP_ENTORNO 'dotnet\dotnet.exe'
$common = @('-m:2', '-warnaserror', '-p:NuGetAudit=false', "-p:RestoreSources=$env:NUGET_PACKAGES", '-p:UseSharedCompilation=false', '-nodeReuse:false')
$ErrorActionPreference = 'Continue'
if ($Compilar) { & $dotnet build $Proyecto @common }
else { & $dotnet test $Proyecto --filter $Filtro @common }
exit $LASTEXITCODE
