param(
    [string]$Filtro = '',
    [ValidateRange(1, 32)][int]$Paralelo = 2,
    [string]$Exe
)

$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$outputRoot = Join-Path $root 'dist\escenarios'
$running = New-Object System.Collections.ArrayList
$failed = $false
$previous = @{}
foreach ($name in @('UNICOMP_DATOS', 'TEMP', 'TMP', 'DOTNET_PROCESSOR_COUNT')) {
    $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
}

try {
    if (-not $Exe) {
        $Exe = Join-Path $root 'dist\Unicomp\Unicomp.exe'
        if (-not (Test-Path -LiteralPath $Exe -PathType Leaf)) {
            throw 'No existe dist\Unicomp\Unicomp.exe. Indica un ejecutable propio con -Exe <ruta>.'
        }
    }
    $Exe = (Resolve-Path -LiteralPath $Exe).ProviderPath
    $scenarios = @(Get-ChildItem -LiteralPath (Join-Path $root 'tests\escenarios') -Directory |
        Where-Object { $_.Name.IndexOf($Filtro, [StringComparison]::OrdinalIgnoreCase) -ge 0 -and
            (Test-Path -LiteralPath (Join-Path $_.FullName 'pasos.jsonl') -PathType Leaf) } | Sort-Object Name)
    if ($scenarios.Count -eq 0) { throw "No hay escenarios para el filtro '$Filtro'." }
    $temporary = Join-Path $outputRoot 'tmp'
    New-Item -ItemType Directory -Force -Path $temporary | Out-Null
    $env:TEMP = $temporary
    $env:TMP = $temporary
    $env:DOTNET_PROCESSOR_COUNT = '2'
    $next = 0
    while ($next -lt $scenarios.Count -or $running.Count -gt 0) {
        while ($next -lt $scenarios.Count -and $running.Count -lt $Paralelo) {
            $scenario = $scenarios[$next++]
            $output = [IO.Path]::GetFullPath((Join-Path $outputRoot $scenario.Name))
            if (-not $output.StartsWith($outputRoot + '\', [StringComparison]::OrdinalIgnoreCase) -or $output -eq $temporary) {
                throw "Salida de escenario no válida: $output"
            }
            # No borrar a través de una unión ni de un enlace.
            for ($current = $output; $current; $current = Split-Path -Parent $current) {
                if ((Test-Path -LiteralPath $current) -and ((Get-Item -LiteralPath $current -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                    throw "La salida atraviesa un enlace: $current"
                }
            }
            if (Test-Path -LiteralPath $output) { Remove-Item -LiteralPath $output -Recurse -Force }
            New-Item -ItemType Directory -Path $output | Out-Null
            $data = Join-Path $root ('dist\escenarios-datos\' + $scenario.Name)
            New-Item -ItemType Directory -Force -Path $data | Out-Null
            $env:UNICOMP_DATOS = $data
            $result = Join-Path $output 'resultado.json'
            $arguments = '--cli --escenario "{0}" --carpeta "{1}" --salida "{2}"' -f $scenario.FullName, $output, $result
            $process = Start-Process -FilePath $Exe -ArgumentList $arguments -WorkingDirectory $root -WindowStyle Hidden -PassThru
            [void]$running.Add([pscustomobject]@{ Name = $scenario.Name; Process = $process; Result = $result; Started = [DateTime]::UtcNow })
        }
        foreach ($job in @($running.ToArray())) {
            $process = $job.Process
            if (-not $process.HasExited -and ([DateTime]::UtcNow - $job.Started).TotalSeconds -gt 300) {
                $process.Kill()
                $process.WaitForExit()
            }
            if (-not $process.HasExited) { continue }
            $process.WaitForExit()
            try {
                $result = Get-Content -LiteralPath $job.Result -Raw -Encoding UTF8 | ConvertFrom-Json
                $ok = $process.ExitCode -eq 0 -and $result.ok -eq $true -and $null -ne $result.steps -and $null -ne $result.differences -and @($result.differences).Count -eq 0
                if ($ok) { Write-Host ("{0}: PASA ({1} pasos)" -f $job.Name, $result.steps) }
                else {
                    $failed = $true
                    Write-Host ("{0}: FALLA (salida {1}, {2} pasos)" -f $job.Name, $process.ExitCode, $result.steps)
                    foreach ($difference in $result.differences) { Write-Host "  $difference" }
                    if ($result.error) { Write-Host ('  ' + $result.error.message) }
                }
            }
            catch {
                $failed = $true
                Write-Host ("{0}: FALLA (salida {1}): {2}" -f $job.Name, $process.ExitCode, $_.Exception.Message)
            }
            $process.Dispose()
            [void]$running.Remove($job)
        }
        if ($running.Count -gt 0) { Start-Sleep -Milliseconds 100 }
    }
}
catch {
    $failed = $true
    Write-Error -Message $_.Exception.Message -ErrorAction Continue
}
finally {
    foreach ($job in $running) {
        if (-not $job.Process.HasExited) { $job.Process.Kill(); $job.Process.WaitForExit() }
        $job.Process.Dispose()
    }
    foreach ($name in $previous.Keys) { [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process') }
}
if ($failed) { exit 1 }
exit 0
