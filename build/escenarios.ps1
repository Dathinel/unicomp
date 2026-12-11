# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

param(
    [string]$Filtro = '',
    [ValidateRange(1, 32)][int]$Paralelo = 2,
    [string]$Exe,
    [switch]$Puerta
)

$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$outputRoot = Join-Path (Join-Path $root 'dist\escenarios') ([Guid]::NewGuid().ToString('N'))
$running = New-Object System.Collections.ArrayList
$gates = New-Object System.Collections.ArrayList
$failed = $false
$previous = @{}
foreach ($name in @('UNICOMP_DATOS', 'UNICOMP_AGENTE_TOKEN', 'TEMP', 'TMP', 'DOTNET_PROCESSOR_COUNT')) {
    $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
}

function Hash([string]$Text) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { ([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($Text)))).Replace('-', '').ToLowerInvariant() }
    finally { $sha.Dispose() }
}

function Close-Gate($Gate) {
    try {
        if (-not $Gate.Process.HasExited) {
            [void]$Gate.Event.Set()
            if (-not $Gate.Process.WaitForExit(15000)) {
                $Gate.Process.Kill()
                $Gate.Process.WaitForExit()
                throw 'La app no respondió al evento de cierre en 15 s.'
            }
        }
        if ($Gate.Process.ExitCode -ne 0) { throw "La app terminó con salida $($Gate.Process.ExitCode)." }
    }
    finally {
        $Gate.Event.Dispose()
        $Gate.Process.Dispose()
        [void]$gates.Remove($Gate)
    }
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
            if (Test-Path -LiteralPath $output) { throw "La salida ya existe: $output. Usa una carpeta de salida nueva." }
            New-Item -ItemType Directory -Path $output | Out-Null
            $data = Join-Path $temporary $scenario.Name
            New-Item -ItemType Directory -Path $data | Out-Null
            $env:UNICOMP_DATOS = $data
            $gate = $null
            if ($Puerta) {
                # Datos efímeros por app: no se leen las preferencias de la persona.
                $env:UNICOMP_AGENTE_TOKEN = [Guid]::NewGuid().ToString('N') + [Guid]::NewGuid().ToString('N')
                # Claves en camelCase: la app distingue mayúsculas y descartaría las otras.
                $settings = @{
                    agentGate = $true
                    agentTokenHash = Hash $env:UNICOMP_AGENTE_TOKEN
                    agentFolders = @($output)
                } | ConvertTo-Json
                [IO.File]::WriteAllText((Join-Path $data 'ajustes.json'), $settings, (New-Object Text.UTF8Encoding $false))
                $hash = (Hash ([IO.Path]::GetFullPath($data).ToUpperInvariant())).Substring(0, 16)
                $close = New-Object Threading.EventWaitHandle($false, [Threading.EventResetMode]::AutoReset, "Local\unicomp-cerrar-$hash")
                try {
                    $app = Start-Process -FilePath $Exe -ArgumentList '--fondo' -WorkingDirectory $root -WindowStyle Hidden -PassThru
                }
                catch { $close.Dispose(); throw }
                $gate = [pscustomobject]@{ Process = $app; Event = $close }
                [void]$gates.Add($gate)
                $ready = [DateTime]::UtcNow.AddSeconds(60)
                while ([IO.Directory]::GetFiles('\\.\pipe\') -notcontains "\\.\pipe\unicomp-agente-$hash") {
                    if ($app.HasExited) { throw "La app de $($scenario.Name) terminó antes de abrir la puerta." }
                    if ([DateTime]::UtcNow -gt $ready) { throw "La puerta de $($scenario.Name) no abrió en 60 s." }
                    Start-Sleep -Milliseconds 100
                }
            }
            $result = Join-Path $output 'resultado.json'
            $arguments = '--cli --escenario "{0}" --carpeta "{1}" --salida "{2}"' -f $scenario.FullName, $output, $result
            if ($Puerta) { $arguments += ' --conectar' }
            $process = Start-Process -FilePath $Exe -ArgumentList $arguments -WorkingDirectory $root -WindowStyle Hidden -PassThru
            [void]$running.Add([pscustomobject]@{ Name = $scenario.Name; Process = $process; Result = $result; Started = [DateTime]::UtcNow; Gate = $gate })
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
            if ($job.Gate) { Close-Gate $job.Gate }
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
    foreach ($gate in @($gates.ToArray())) {
        try { Close-Gate $gate }
        catch { $failed = $true; Write-Error -Message $_.Exception.Message -ErrorAction Continue }
    }
    foreach ($name in $previous.Keys) { [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process') }
}
if ($failed) { exit 1 }
exit 0
