# No compila ni publica. Todos los temporales quedan dentro del worktree.
$ErrorActionPreference = 'Stop'
$utf8 = New-Object Text.UTF8Encoding $false
$raiz = Split-Path -Parent $PSScriptRoot
$temporal = Join-Path $raiz ('TestResults\avisos-prueba-' + [guid]::NewGuid().ToString('N'))
$script = Join-Path $PSScriptRoot 'avisos-terceros.ps1'
$powershell = Join-Path $PSHOME 'powershell.exe'
function Afirmar($condicion, $mensaje) { if (-not $condicion) { throw $mensaje } }
try {
    $null = New-Item -ItemType Directory -Path $temporal -Force
    $dist = Join-Path $temporal 'salida con espacios'
    $null = New-Item -ItemType Directory -Path $dist
    [IO.File]::WriteAllText((Join-Path $dist 'Propio.exe'), '', $utf8)
    [IO.File]::WriteAllText((Join-Path $dist 'Inventada.dll'), '', $utf8)
    $texto = Join-Path $temporal 'licencia.txt'
    [IO.File]::WriteAllText($texto, 'Licencia de prueba unica', $utf8)
    $tabla = Join-Path $temporal 'tabla.json'
    $datos = @{ cabecera='Cabecera de prueba'; propios=@('Propio.exe'); componentes=@() }
    function Guardar { [IO.File]::WriteAllText($tabla, ($datos | ConvertTo-Json -Depth 6), $utf8) }
    function Ejecutar { & $powershell -NoProfile -ExecutionPolicy Bypass -File $script -Dist $dist -Tabla $tabla }
    Guardar
    $salida = @(Ejecutar)
    Afirmar ($LASTEXITCODE -eq 1 -and ($salida -join "`n") -match 'Inventada.dll') 'No detecto Inventada.dll sin aviso.'
    Write-Output 'OK: Inventada.dll sin entrada sale 1 y la nombra.'
    $componente = @{ id='inventada'; nombre='Inventada'; version='1'; licencia='MIT'; copyright='Prueba'; dondeVa='raiz'; archivos=@('Inventada.dll'); textos=@($texto) }
    $datos.componentes = @($componente)
    Guardar
    $salida = @(Ejecutar)
    Afirmar ($LASTEXITCODE -eq 0) ($salida -join "`n")
    foreach ($nombre in 'AVISOS-TERCEROS.txt','LICENSE.txt') {
        $bytes = [IO.File]::ReadAllBytes((Join-Path $dist $nombre))
        Afirmar ($bytes.Length -gt 0 -and -not ($bytes.Length -ge 3 -and $bytes[0] -eq 239 -and $bytes[1] -eq 187 -and $bytes[2] -eq 191)) "Salida vacia o con BOM: $nombre"
    }
    Write-Output 'OK: al anadir la entrada sale 0 y genera ambos textos sin BOM.'
    $componente.archivos = @('Inventada.dll','NoExiste.dll')
    Guardar
    $salida = @(Ejecutar)
    Afirmar ($LASTEXITCODE -eq 1 -and ($salida -join "`n") -match 'NoExiste.dll') 'No rechaza un glob obsoleto.'
    $componente.archivos = @('Inventada.dll')
    $componente.textos = @((Join-Path $temporal 'falta.txt'))
    Guardar
    $salida = @(Ejecutar)
    Afirmar ($LASTEXITCODE -eq 1 -and ($salida -join "`n") -match 'falta.txt') 'No rechaza texto ausente.'
    [IO.File]::WriteAllText($texto, '', $utf8)
    $componente.textos = @($texto)
    Guardar
    $salida = @(Ejecutar)
    Afirmar ($LASTEXITCODE -eq 1 -and ($salida -join "`n") -match 'vacio') 'No rechaza texto vacio.'
    [IO.File]::WriteAllText($texto, 'Licencia de prueba unica', $utf8)
    $otro = $componente.Clone()
    $otro.id = 'opcional'; $otro.nombre = 'Opcional'; $otro.archivos = @('agx\agx-lut.bin'); $otro.opcional = $true
    $datos.componentes = @($componente, $otro)
    Guardar
    $salida = @(Ejecutar)
    Afirmar ($LASTEXITCODE -eq 0) ($salida -join "`n")
    $aviso = [IO.File]::ReadAllText((Join-Path $dist 'AVISOS-TERCEROS.txt'), [Text.Encoding]::UTF8)
    Afirmar ([regex]::Matches($aviso, 'Licencia de prueba unica').Count -eq 1) 'Repite un texto compartido.'
    Write-Output 'OK: glob obsoleto, texto ausente/vacio, componente opcional y deduplicacion.'
} finally {
    $resuelto = [IO.Path]::GetFullPath($temporal)
    if (-not $resuelto.StartsWith($raiz.TrimEnd('\') + '\TestResults\avisos-prueba-', [StringComparison]::OrdinalIgnoreCase)) { throw 'Temporal fuera del worktree.' }
    if (Test-Path -LiteralPath $resuelto) { Remove-Item -LiteralPath $resuelto -Recurse -Force }
}
exit 0
