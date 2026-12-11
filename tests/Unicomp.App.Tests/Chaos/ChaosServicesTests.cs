// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using Rodaje.App.Tests.Support;
using Unicomp.App.Services.Chaos;
using Unicomp.Core.Catalog;
using Unicomp.Core.Serialization;

namespace Unicomp.App.Tests.Chaos;

/// <summary>Lo del modo caos que no necesita la ventana: opciones, avisos en inglés, corpus hostil y árbol de procesos.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class ChaosServicesTests
{
    private static readonly ComponentCatalog Catalog = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));

    [Fact]
    public void Options_read_seed_minutes_and_project()
    {
        var options = ChaosOptions.Parse(["--caos", "7", "2.5", "--proyecto", "estacion"], out string? error);
        Assert.Null(error);
        Assert.Equal(new ChaosOptions(7, 2.5, "estacion"), options);
        Assert.Null(ChaosOptions.Parse(["--autoprueba"], out error));
        Assert.Null(error);
        Assert.Null(ChaosOptions.Parse(["--caos", "siete", "1"], out error));
        Assert.NotNull(error);
        Assert.Null(ChaosOptions.Parse(["--caos", "1", "0"], out error));
        Assert.NotNull(error);
        Assert.Null(ChaosOptions.Parse(["--caos", "1", "1", "--proyecto"], out error));
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData("Could not find file 'C:\\x\\montaje.unicomp'.")]
    [InlineData("Access to the path is denied.")]
    [InlineData("'0x00' is an invalid start of a value. LineNumber: 0 | BytePositionInLine: 0.")]
    [InlineData("End of Central Directory record could not be found.")]
    [InlineData("The file is missing from the archive")]
    [InlineData("No se pudo abrir el montaje: The process cannot access the file because it is being used by another process.")]
    public void English_messages_are_caught(string text) => Assert.True(ChaosChecks.LooksEnglish(text));

    [Theory]
    [InlineData("No se pudo abrir el montaje")]
    [InlineData("«C:\\the path\\file.unicomp» no existe.")]
    [InlineData("montaje.json versión 95; esta app lee hasta la 5.")]
    [InlineData("Error: la pieza R1 no está en el catálogo (null).")]
    [InlineData("Guardado estacion.unicomp.")]
    [InlineData("")]
    public void Spanish_messages_pass(string text) => Assert.False(ChaosChecks.LooksEnglish(text));

    [Fact]
    public void Fingerprint_is_stable_and_tells_states_apart()
    {
        Assert.Equal(ChaosChecks.Fingerprint("{\"a\":1}"), ChaosChecks.Fingerprint("{\"a\":1}"));
        Assert.NotEqual(ChaosChecks.Fingerprint("{\"a\":1}"), ChaosChecks.Fingerprint("{\"a\":2}"));
        Assert.Equal(16, ChaosChecks.Fingerprint("").Length);
    }

    private static byte[] Template()
    {
        var assembly = new Assembly { Notes = "plantilla" };
        assembly.Circuit.Components.Add(new Unicomp.Core.Circuit.ComponentInstance("R1", Catalog.Components[0].Id));
        assembly.Circuit.Components.Add(new Unicomp.Core.Circuit.ComponentInstance("R2", Catalog.Components[0].Id));
        using var stream = new MemoryStream();
        UnicompFile.Save(stream, assembly, [1, 2, 3], new Dictionary<string, byte[]> { ["notas/extra.txt"] = [4, 5, 6] });
        return stream.ToArray();
    }

    [Fact]
    public void Corpus_is_the_same_for_the_same_seed_and_has_good_and_bad_projects()
    {
        using var a = new TempDirectory();
        using var b = new TempDirectory();
        var first = ChaosCorpus.Generate(a.Path, Template(), Catalog, 5);
        var second = ChaosCorpus.Generate(b.Path, Template(), Catalog, 5);
        Assert.Equal(first.Select(p => Path.GetRelativePath(a.Path, p)), second.Select(p => Path.GetRelativePath(b.Path, p)));
        foreach (string file in first.Where(File.Exists))
        {
            Assert.Equal(File.ReadAllBytes(file), File.ReadAllBytes(Path.Combine(b.Path, Path.GetRelativePath(a.Path, file))));
        }

        string Named(string name) => first.Single(p => Path.GetFileName(p) == name);
        foreach (string good in new[] { "plantilla.unicomp", "sin-piezas.unicomp", "version-vieja.unicomp", "cientos-de-piezas.unicomp", "enorme.unicomp", "proyecto en carpeta.unicompdir", "piezas-desconocidas.unicomp" })
        {
            Assert.NotEmpty(ChaosChecks.ReadProject(Named(good)));
        }

        foreach (string bad in new[] { "vacio.unicomp", "texto.unicomp", "danado.unicomp", "truncado.unicomp", "json-cortado.unicomp", "version-futura.unicomp", "json-null.unicomp" })
        {
            Assert.ThrowsAny<Exception>(() => ChaosChecks.ReadProject(Named(bad)));
        }

        Assert.Contains(first, p => p.Length > 260 && p.Contains('ñ') && p.Contains("🚀", StringComparison.Ordinal));
    }

    [Fact]
    public void Descendants_follow_children_and_grandchildren_only()
    {
        ProcessTree.Entry[] all = [new(1, 0, "raiz"), new(2, 1, "hijo"), new(3, 2, "nieto"), new(4, 9, "ajeno"), new(5, 5, "ciclo")];
        Assert.Equal([2, 3], ProcessTree.Descendants(all, 1).Select(e => e.Id));
        Assert.Empty(ProcessTree.Descendants(all, 4));
    }

    [Fact]
    public void Snapshot_sees_a_child_of_this_process()
    {
        using var child = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 3 127.0.0.1 > nul") { UseShellExecute = false, CreateNoWindow = true })!;
        try
        {
            Assert.Contains(ProcessTree.Descendants(Environment.ProcessId), e => e.Id == child.Id && e.Name.Equals("cmd.exe", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            child.Kill(entireProcessTree: true);
        }
    }

    /// <summary>Semilla 102: placa A, placa B y otra vez A mientras arrancaba; solo la última puesta en marcha sigue viva.</summary>
    [Fact]
    public void Only_the_latest_start_stays_alive()
    {
        var starting = new Unicomp.App.Views.Code.Logic.LatestStart();
        CancellationToken a = starting.Begin(), b = starting.Begin(), again = starting.Begin();
        Assert.True(a.IsCancellationRequested);
        Assert.True(b.IsCancellationRequested);
        Assert.False(again.IsCancellationRequested);
        starting.Cancel();
        Assert.True(again.IsCancellationRequested);
    }

    /// <summary>
    /// Semilla 103 (paso 1325): con el esquema sin tocar a mano, la app lo ordena sola al cambiar el circuito o lo que se enseña
    /// (D-012), sin paso de deshacer; «deshacerlo todo» no puede exigir ese orden. Con el esquema hecho a mano, sí cuenta.
    /// </summary>
    [Fact]
    public void El_esquema_ordenado_solo_no_cuenta_al_deshacerlo_todo()
    {
        string Json(string first, bool manual) => "{\"version\":5,\"schematic\":{\"manual\":" + (manual ? "true" : "false") + ",\"symbols\":[{\"reference\":\"" + first + "\"}],\"wires\":[]}}";
        Assert.Equal(ChaosChecks.Edited(Json("U1", false)), ChaosChecks.Edited(Json("RD1", false)));
        Assert.NotEqual(ChaosChecks.Edited(Json("U1", true)), ChaosChecks.Edited(Json("RD1", true)));
    }
}
