// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.Versioning;
using Unicomp.App.Services.Micros;
using Unicomp.Core.Code;
using Unicomp.Core.Code.Lsp;

namespace Unicomp.App.Tests.Micros;

/// <summary>Se omite si no hay cadena de Arduino con servidor de lenguaje o falta el sketch de la estación.</summary>
public sealed class ArduinoLspFactAttribute : FactAttribute
{
    public static readonly ArduinoToolchain? Toolchain = ArduinoToolchain.Detect();

    public ArduinoLspFactAttribute() =>
        Skip = Toolchain is not { HasLanguageServer: true } ? "sin arduino-language-server y clangd (Arduino IDE 2 o el paquete unicomp-cadena-arduino)"
            : McuModuleLocator.StationSketch() is null ? "sin el sketch de la estación (UNICOMP_ESTACION_FIRMWARE o .entorno\\estacion)" : null;
}

/// <summary>
/// F2.3 contra el arduino-language-server y el clangd de verdad, sobre una copia del firmware de la estación: autocompletado de
/// <c>Wire.</c> y de los pines de la placa, y el error que sale al escribir sin compilar (sin los errores falsos de clangd con el
/// núcleo ESP32, que se quedan en la base de lo que compila).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ArduinoLanguageServerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "unicomp-lsp-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private string CopyStation()
    {
        string folder = Path.Combine(_root, "estacion_meteo");
        Directory.CreateDirectory(folder);
        string source = McuModuleLocator.StationSketch()!;
        foreach (string f in Directory.EnumerateFiles(source).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".ino" or ".h" or ".cpp"))
            File.Copy(f, Path.Combine(folder, Path.GetFileName(f)));
        return folder;
    }

    private static async Task<(IReadOnlyList<CodeDiagnostic> List, int Version)> Until(Func<(IReadOnlyList<CodeDiagnostic>?, int)> read,
        Func<IReadOnlyList<CodeDiagnostic>, bool> ok, int after, TimeSpan limit)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed < limit)
        {
            var (list, version) = read();
            if (list is not null && version > after && ok(list)) return (list, version);
            await Task.Delay(200);
        }

        var (l, v) = read();
        return (l ?? [], v);
    }

    private static string Show(IEnumerable<CodeDiagnostic> list) => string.Join(" | ", list.Select(d => $"{d.Start.Line}:{d.Start.Column} {d.Message}"));

    /// <summary>
    /// Modo caos, semilla 102: cambiar de placa varias veces seguidas dejaba un arduino-language-server arrancando por cada cambio
    /// (hasta 21 a la vez y 5 min cada uno). La puesta en marcha superada se cancela y su proceso se cierra.
    /// </summary>
    [ArduinoLspFact]
    public async Task Cambiar_de_placa_enseguida_cierra_el_servidor_anterior()
    {
        string folder = CopyStation();
        int before = Servers();
        for (int i = 0; i < 3; i++)
        {
            var server = await ArduinoLanguageServer.StartAsync(ArduinoLspFactAttribute.Toolchain!, folder, i % 2 == 0 ? "esp32:esp32:nodemcu-32s" : "esp32:esp32:esp32");
            foreach (string f in Directory.EnumerateFiles(folder)) server.Client.Open(f, CodeDocument.FromBytes(File.ReadAllBytes(f)));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var closing = server.DisposeAsync().AsTask();
            Assert.True(await Task.WhenAny(closing, Task.Delay(TimeSpan.FromSeconds(20))) == closing, $"cerrar el servidor {i} no terminó en 20 s");
        }

        await Task.Delay(1000);
        Assert.Equal(before, Servers());
    }

    /// <summary>
    /// Modo caos, semilla 101 (tercera pasada): cada arduino-language-server cerrado dejaba su carpeta «arduino-language-serverNNN» en
    /// %TEMP%. Ahora trabaja en una carpeta temporal propia que se borra al cerrarlo.
    /// </summary>
    [ArduinoLspFact]
    public async Task Cerrar_el_servidor_no_deja_nada_en_TEMP()
    {
        string folder = CopyStation();
        string[] Leftovers() => [.. Directory.EnumerateDirectories(Path.GetTempPath(), "arduino-language-server*")];
        var before = Leftovers().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var server = await ArduinoLanguageServer.StartAsync(ArduinoLspFactAttribute.Toolchain!, folder, "esp32:esp32:nodemcu-32s");
        foreach (string f in Directory.EnumerateFiles(folder)) server.Client.Open(f, CodeDocument.FromBytes(File.ReadAllBytes(f)));
        await Task.Delay(3000);
        await server.DisposeAsync();
        await Task.Delay(500);
        Assert.Equal([], Leftovers().Where(d => !before.Contains(d)).ToArray());
        Assert.False(Directory.Exists(server.TempFolder), server.TempFolder);
    }

    private static int Servers() => Unicomp.App.Services.Chaos.ProcessTree.Descendants(Environment.ProcessId).Count(p => p.Name.StartsWith("arduino-language-server", StringComparison.OrdinalIgnoreCase));

    [ArduinoLspFact]
    public async Task Completa_Wire_y_los_pines_y_subraya_el_error_al_escribir()
    {
        string folder = CopyStation();
        string ino = Path.Combine(folder, "estacion_meteo.ino");
        var doc = CodeDocument.FromBytes(File.ReadAllBytes(ino));
        await using var server = await ArduinoLanguageServer.StartAsync(ArduinoLspFactAttribute.Toolchain!, folder, "esp32:esp32:nodemcu-32s");
        IReadOnlyList<CodeDiagnostic>? last = null;
        int published = 0;
        server.Client.Diagnostics += (file, list) =>
        {
            if (!string.Equals(file, ino, StringComparison.OrdinalIgnoreCase)) return;
            last = list;
            published++;
        };
        server.Client.Open(ino, doc);

        // Una línea nueva al principio de setup(): «Wire.» y pedir propuestas.
        int setup = Enumerable.Range(0, doc.LineCount).First(l => doc.GetLine(l).StartsWith("void setup()", StringComparison.Ordinal));
        doc.Insert(doc.LineEnd(setup), "\n  Wire.");
        var at = new TextPosition(setup + 1, "  Wire.".Length);
        IReadOnlyList<CompletionItem> items = [];
        var clock = System.Diagnostics.Stopwatch.StartNew();
        // Mientras clangd prepara las cabeceras del ESP32 contesta con las palabras del archivo (todas de tipo texto): se espera a
        // las de verdad, los métodos de TwoWire.
        static bool Real(IReadOnlyList<CompletionItem> list) => list.Any(i => i.Label == "requestFrom" && i.Kind == CompletionKind.Method);
        while (clock.Elapsed < TimeSpan.FromSeconds(300) && !Real(items))
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            try { items = await server.Client.CompleteAsync(doc, ino, at, cts.Token); }
            catch (OperationCanceledException) { }
            if (!Real(items)) await Task.Delay(1000);
        }

        Assert.True(items.Any(i => i.Label == "begin" && i.Kind == CompletionKind.Method), string.Join(", ", items.Take(60).Select(i => $"{i.Label}/{i.Kind}/{i.InsertText}")));
        Assert.Contains(items, i => i.Label == "requestFrom" && i.Kind == CompletionKind.Method);
        Assert.All(items, i => Assert.DoesNotContain("•", i.Label, StringComparison.Ordinal));

        // Los pines: tras «digitalRead(A» salen los nombres de la variante de la placa (A0…, de pins_arduino.h).
        doc.Replace(doc.LineStart(setup + 1), doc.LineLength(setup + 1), "  digitalRead(A");
        var pinAt = new TextPosition(setup + 1, "  digitalRead(A".Length);
        // clangd da las 100 mejores y avisa de que la lista está recortada: con «A6» escrito ya sale la macro de la variante.
        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60)))
            items = await server.Client.CompleteAsync(doc, ino, pinAt, cts.Token);
        // Con «A» solo, A0 puede quedar fuera de las 100 (el orden de clangd varía): entonces la lista viene marcada como recortada.
        Assert.True(items.Any(i => i.Label == "A0") || server.Client.CompletionIncomplete);
        doc.Insert(doc.OffsetOf(pinAt), "6");
        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60)))
            items = await server.Client.CompleteAsync(doc, ino, pinAt with { Column = pinAt.Column + 1 }, cts.Token);
        Assert.Contains(items, i => i.Label == "A6");
        // Lo que ve el editor: el LSP y, delante, los pines de la tarjeta de la placa con lo que tiene cada uno.
        var card = Unicomp.Core.Catalog.CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json")).Get("NodeMCU_32S").Electrical.Mcu;
        var hub = new Unicomp.App.Views.Code.Logic.CodeIntelligenceHub { Lsp = server.Client, Card = card };
        doc.Replace(doc.LineStart(setup + 1), doc.LineLength(setup + 1), "  analogRead(");
        var seen = await hub.CompleteAsync(doc, ino, new TextPosition(setup + 1, "  analogRead(".Length), CancellationToken.None);
        Assert.Equal("0", seen[0].Label);
        Assert.Contains(seen, i => i.Label == "32" && i.Detail == "G32 · ADC1_CH4 · T9");
        Assert.Contains(seen, i => i.Label == "A6" && i.Detail!.Contains("ADC1_CH6", StringComparison.Ordinal));
        Assert.Contains(seen, i => i.Kind is CompletionKind.Function or CompletionKind.Variable or CompletionKind.Constant && i.Label != "32" && !char.IsDigit(i.Label[0]) && !i.Label.StartsWith('A'));

        // La base: el sketch tal como está compila con GCC, así que lo que clangd marque ahí es falso.
        doc.Replace(doc.LineStart(setup + 1), doc.LineLength(setup + 1), "");
        var (good, version) = await Until(() => (last, published), _ => true, published, TimeSpan.FromSeconds(60));
        var baseline = new DiagnosticBaseline();
        baseline.Accept(ino, good, doc);

        // Error al escribir, sin compilar: una llamada a una función que no existe, y solo esa.
        doc.Replace(doc.LineStart(setup + 1), doc.LineLength(setup + 1), "  funcionQueNoExiste(3);");
        var (bad, seenBad) = await Until(() => (last, published), d => d.Any(x => x.Message.Contains("funcionQueNoExiste", StringComparison.Ordinal)), version, TimeSpan.FromSeconds(90));
        var shown = baseline.Filter(ino, bad, doc);
        Assert.True(shown.Count == 1 && shown[0].Severity == DiagnosticSeverity.Error && shown[0].Start.Line == setup + 1, Show(shown) + " || todo: " + Show(bad));

        // Al quitarlo, el error se va.
        doc.Replace(doc.LineStart(setup + 1), doc.LineLength(setup + 1), "");
        var (after, _) = await Until(() => (last, published), d => !d.Any(x => x.Message.Contains("funcionQueNoExiste", StringComparison.Ordinal)), seenBad, TimeSpan.FromSeconds(90));
        Assert.Empty(baseline.Filter(ino, after, doc));
    }
}
