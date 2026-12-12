# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

# Rehace build\licencias\THIRD-PARTY-wasmtime.txt: avisos de los crates de Rust que van dentro de wasmtime.dll
# (API C oficial de Wasmtime). Rust y cargo-about quedan en .entorno\rust; nada global.
param([string]$Version = 'v50.0.1', [string]$CargoAbout = '0.9.3')
$ErrorActionPreference = 'Stop'
$raiz = Split-Path $PSScriptRoot -Parent
$rust = Join-Path $raiz '.entorno\rust'
$env:RUSTUP_HOME = Join-Path $rust 'rustup'
$env:CARGO_HOME = Join-Path $rust 'cargo'
$env:CARGO_NET_RETRY = '10'; $env:CARGO_HTTP_MULTIPLEXING = 'false'
$cargo = Join-Path $env:CARGO_HOME 'bin\cargo.exe'
if (-not (Test-Path $cargo)) {
    $init = Join-Path $rust 'rustup-init.exe'
    New-Item -ItemType Directory -Force $rust | Out-Null
    Invoke-WebRequest https://win.rustup.rs/x86_64 -OutFile $init
    & $init -y --no-modify-path --profile minimal --default-toolchain stable | Out-Host
}
$env:PATH = (Join-Path $env:CARGO_HOME 'bin') + ';' + $env:PATH
if (-not (Test-Path (Join-Path $env:CARGO_HOME 'bin\cargo-about.exe'))) { & $cargo install cargo-about --version $CargoAbout --locked --features cli | Out-Host }
$fuente = Join-Path $rust "fuentes\wasmtime-$Version"
if (-not (Test-Path $fuente)) { git clone -q --depth 1 --branch $Version https://github.com/bytecodealliance/wasmtime $fuente }
Push-Location (Join-Path $fuente 'crates\c-api')
try {
    & (Join-Path $env:CARGO_HOME 'bin\cargo-about.exe') generate -c (Join-Path $PSScriptRoot 'licencias\about-wasmtime.toml') (Join-Path $PSScriptRoot 'licencias\about-wasmtime.hbs') -o (Join-Path $PSScriptRoot 'licencias\THIRD-PARTY-wasmtime.txt')
    if ($LASTEXITCODE -ne 0) { throw "cargo about falló ($LASTEXITCODE)" }
} finally { Pop-Location }
$destino = Join-Path $raiz 'native\bin\wasmtime'
if (Test-Path $destino) { Copy-Item (Join-Path $PSScriptRoot 'licencias\THIRD-PARTY-wasmtime.txt') $destino -Force }
