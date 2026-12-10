$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot -Parent)
$env:UNICOMP_ENTORNO = 'C:\Programas de uso libre\Unicomp\.entorno'
$env:DOTNET_PROCESSOR_COUNT = '2'
$env:UseSharedCompilation = 'false'
$env:UNICOMP_DATOS = Join-Path (Get-Location) 'dist\a4-datos'
$env:TEMP = $env:TMP = Join-Path (Get-Location) 'dist\a4-temp'
New-Item -ItemType Directory -Force $env:TEMP | Out-Null
& cmd.exe /d /c --% build\dotnet-local.cmd test Unicomp.slnx -c Debug --nologo -warnaserror -m:2 -nodeReuse:false --filter "FullyQualifiedName~AnimationRender|FullyQualifiedName~FinalRender|FullyQualifiedName~Animation" > docs\evidencias-a4\integracion-filtro-completo.log 2>&1
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& cmd.exe /d /c --% build\dotnet-local.cmd test tests\Unicomp.App.Tests -c Debug --no-build --nologo -warnaserror -m:2 -nodeReuse:false --filter FullyQualifiedName~FinalRenderMeasurementTests > docs\evidencias-a4\integracion-medicion.log 2>&1
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& cmd.exe /d /s /c --% ""C:\Program Files\Blender Foundation\Blender 5.1\blender.exe" --background --threads 2 --python build\comparar-a4.py -- docs\evidencias-a4 > docs\evidencias-a4\integracion-cycles.log 2>&1"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
@'
from pathlib import Path
from PIL import Image, ImageDraw
folder = Path('docs/evidencias-a4')
result = Image.new('RGB', (1600, 510), '#eeeeee')
draw = ImageDraw.Draw(result)
for x, filename, label in [(0, 'estacion-4k-64.png', 'Unicomp A4: 4K / 64 muestras'), (800, 'cycles-4k-64.png', 'Cycles: 4K / 64 muestras')]:
    image = Image.open(folder / filename).convert('RGBA').resize((800, 450), Image.Resampling.LANCZOS)
    result.paste(image, (x, 50), image)
    draw.text((x + 20, 18), label, fill='black')
result.save(folder / 'comparacion.png', optimize=True)
assert (folder / 'comparacion.png').stat().st_size < 1_000_000
'@ | python -
exit $LASTEXITCODE
