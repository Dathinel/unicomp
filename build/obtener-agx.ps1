param([string]$Blender = 'C:\Program Files\Blender Foundation\Blender 5.1')

$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $Blender -PathType Leaf) { $Blender = Split-Path -Parent $Blender }
$source = Join-Path $Blender '5.1\datafiles\colormanagement\luts\AgX_Base_sRGB.cube'
if (-not (Test-Path -LiteralPath $source)) { throw "No se encuentra la LUT de Blender 5.1: $source" }
$destination = Join-Path (Split-Path -Parent $PSScriptRoot) 'native\bin\agx'
[IO.Directory]::CreateDirectory($destination) | Out-Null
$path = Join-Path $destination 'agx-lut.bin'
$temporary = "$path.tmp"
$writer = [IO.BinaryWriter]::new([IO.File]::Create($temporary))
try {
    $writer.Write([int]57)
    $count = 0
    $sizeFound = $false
    foreach ($line in [IO.File]::ReadLines($source)) {
        $line = $line.Trim()
        if ($line -match '^LUT_3D_SIZE\s+(\d+)$') {
            if ([int]$Matches[1] -ne 57) { throw 'La LUT debe tener 57 puntos por eje.' }
            $sizeFound = $true
        } elseif ($line -match '^[-+\d.]') {
            $values = $line -split '\s+'
            if ($values.Count -ne 3) { throw "Fila de LUT no válida: $line" }
            foreach ($value in $values) {
                $number = [float]::Parse($value, [Globalization.CultureInfo]::InvariantCulture)
                if ([float]::IsNaN($number) -or [float]::IsInfinity($number)) { throw 'La LUT contiene un valor no finito.' }
                $writer.Write($number)
            }
            $count++
        }
    }
    if (-not $sizeFound -or $count -ne 57*57*57) { throw "LUT incompleta: $count filas." }
} finally { $writer.Dispose() }
Move-Item -LiteralPath $temporary -Destination $path -Force
$hash = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$path.sha256", "$hash  agx-lut.bin`n", [Text.UTF8Encoding]::new($false))
Write-Host "AgX de Blender 5.1: $count entradas float32, $((Get-Item -LiteralPath $path).Length) bytes; SHA-256 $hash"
