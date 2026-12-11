// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Services.Micros;
using Unicomp.Core.Progress;

namespace Unicomp.App.Tests.Micros;

public sealed partial class CompilacionRapidaRevisionTests
{
    [Theory]
    [InlineData("Downloading packages...", "gestor.descargar", null)]
    [InlineData("esp32:esp32@3.3.12 downloading 45.20 MiB / 321.75 MiB 14.05%", "gestor.descargar", 0.1405)]
    [InlineData("  120 KiB / 480 KiB", null, 0.25)]
    [InlineData("Installing esp32:esp32@3.3.12", "gestor.instalar", null)]
    [InlineData("Tool esp32:esptool_py@5.0.0 installed", "gestor.instalar", 1.0)]
    [InlineData("Plataforma descargada", "gestor.descargar", 1.0)]
    [InlineData("Updating index: package_index.json 37,5%", null, 0.375)]
    [InlineData("nada que ver", null, null)]
    public void The_manager_lines_tell_the_phase_and_the_fraction(string line, string? phase, double? fraction)
    {
        var (p, f) = ArduinoCli.ParseInstallLine(line);
        Assert.Equal(phase, p);
        if (fraction is null) Assert.Null(f);
        else Assert.Equal(fraction.Value, f!.Value, 4);
    }

    /// <summary>
    /// Instalar con la barra del gestor (diseno-progreso.md): arduino-cli (el falso) va diciendo descargas con porcentaje y luego
    /// instala; la barra pasa por las fases con porcentajes crecientes (al menos 4 valores distintos) y acaba en 100 %.
    /// </summary>
    [Fact]
    public async Task Installing_reports_the_download_percentages_and_ends_in_one_hundred()
    {
        using var f = new FakeCli("gestor", 1, script: me =>
        [
            "@echo off",
            "echo Downloading packages...",
            "ping -n 2 127.0.0.1 >nul",
            "echo esp32:esp32@3.3.12 downloading 25.00%%",
            "ping -n 2 127.0.0.1 >nul",
            "echo esp32:esp32@3.3.12 downloading 70.00%%",
            "ping -n 2 127.0.0.1 >nul",
            "echo esp32:esp32@3.3.12 downloaded",
            "echo Installing esp32:esp32@3.3.12",
            "ping -n 2 127.0.0.1 >nul",
            "echo Platform esp32:esp32@3.3.12 installed",
            "exit /b 0",
        ]);
        using var progress = new OperationProgress("Instalando", ManagerPlans.Install);
        var fractions = new List<double>();
        progress.Changed += () => { lock (fractions) fractions.Add(progress.Snapshot().Fraction!.Value); };
        var outcome = await f.Cli.InstallPlatformAsync("esp32:esp32", "3.3.12", progress, progress.Cancellation);
        Assert.True(outcome.Ok, outcome.Message);
        progress.Finish(true);
        double[] seen;
        lock (fractions) seen = [.. fractions];
        output.WriteLine(string.Join(" ", seen.Select(x => $"{x:P0}")));
        Assert.Equal(seen.Order(), seen);
        Assert.True(seen.Distinct().Count() >= 4, "la barra tomó menos de 4 valores distintos");
        Assert.Equal(1.0, seen[^1]);
    }

    /// <summary>
    /// Revisión ucrev4: «core install esp32» baja varias herramientas seguidas, cada una de 0 a 100 %. La primera (pequeña) no puede llenar
    /// la fase de descarga: la barra sigue subiendo con las siguientes y no llega al 100 % de la fase hasta acabar.
    /// </summary>
    [Fact]
    public void Several_packages_in_a_row_do_not_fill_the_download_phase_with_the_first()
    {
        var seen = new Recorder();
        var follower = new ArduinoCli.InstallFollower(seen);
        foreach (string line in new[]
        {
            "Downloading packages...",
            "esp32:esptool_py@5.0.0 downloading 50.00%",
            "esp32:esptool_py@5.0.0 downloaded",
            "esp32:esp-x32@2511 downloading 10.00%",
            "esp32:esp-x32@2511 downloading 90.00%",
            "esp32:esp32-arduino-libs@5.5 downloading 5.00%",
            "esp32:esp32-arduino-libs@5.5 downloaded",
            "Installing esp32:esptool_py@5.0.0",
            "Tool esp32:esptool_py@5.0.0 installed",
        })
        {
            follower.Line(line);
        }

        var download = seen.Advances.Where(a => a.Phase == "gestor.descargar").Select(a => a.Fraction).ToList();
        Assert.Equal(download.Order(), download);
        Assert.True(download.Count == 6 && download.All(f => f < 1), string.Join(" ", download));
        Assert.Equal(0.5, download[1], 6);
        Assert.True(download[^1] > 0.85, string.Join(" ", download));
        Assert.Equal(["gestor.descargar", "gestor.instalar"], seen.Phases);
    }

    private sealed class Recorder : IOperationReporter
    {
        public List<string> Phases { get; } = [];

        public List<(string? Phase, double Fraction)> Advances { get; } = [];

        public CancellationToken Cancellation => CancellationToken.None;

        public void Phase(string key) => Phases.Add(key);

        public void Advance(double fractionInPhase) => Advances.Add((Phases.LastOrDefault(), fractionInPhase));

        public void Activity() { }

        public void Detail(string text) { }

        public void Replan(string group, IReadOnlyList<ProgressPhase> phases) { }
    }

    [Fact]
    public async Task Cancelling_an_install_stops_it()
    {
        using var f = new FakeCli("gestor_cancela", seconds: 20);
        using var progress = new OperationProgress("Instalando", ManagerPlans.Install);
        var running = f.Cli.InstallLibraryAsync("X", null, progress, progress.Cancellation);
        await Task.Delay(1000);
        progress.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
    }
}
