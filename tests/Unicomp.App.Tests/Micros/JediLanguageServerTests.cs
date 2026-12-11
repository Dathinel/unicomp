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

/// <summary>Se omite sin Python o sin jedi-language-server y los stubs (<c>.entorno\python-lsp</c>, <c>pip install --target</c>).</summary>
public sealed class JediFactAttribute : FactAttribute
{
    public static readonly PythonToolchain? Toolchain = PythonToolchain.Detect();

    public JediFactAttribute() =>
        Skip = Toolchain is null ? "sin Python o sin jedi-language-server en .entorno\\python-lsp (pip install --target .entorno\\python-lsp jedi-language-server micropython-esp32-stubs)" : null;
}

/// <summary>F7: <c>jedi-language-server</c> con los stubs de MicroPython sobre el <c>main.py</c> del canal de temperatura.</summary>
[SupportedOSPlatform("windows")]
public sealed class JediLanguageServerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "unicomp-jedi-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }

    private static async Task<IReadOnlyList<CompletionItem>> Complete(LspClient client, CodeDocument doc, string file, TextPosition at, Func<IReadOnlyList<CompletionItem>, bool> ok)
    {
        IReadOnlyList<CompletionItem> items = [];
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(60) && !ok(items))
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            try { items = await client.CompleteAsync(doc, file, at, cts.Token); }
            catch (OperationCanceledException) { }
            if (!ok(items)) await Task.Delay(300);
        }

        return items;
    }

    [JediFact]
    public async Task Completa_machine_Pin_con_los_stubs_y_subraya_el_error_de_sintaxis_al_escribir()
    {
        Directory.CreateDirectory(_root);
        string main = Path.Combine(_root, "main.py");
        File.WriteAllText(main, "import machine\nimport onewire\n\np = machine.Pin(4)\nq = onewire.OneWire(p)\n");
        var doc = CodeDocument.FromBytes(File.ReadAllBytes(main));
        await using var server = await JediLanguageServer.StartAsync(JediFactAttribute.Toolchain!, _root);
        IReadOnlyList<CodeDiagnostic>? last = null;
        int published = 0;
        server.Client.Diagnostics += (file, list) =>
        {
            if (!string.Equals(file, main, StringComparison.OrdinalIgnoreCase)) return;
            last = list;
            published++;
        };
        server.Client.Open(main, doc);

        // «machine.» propone Pin, ADC y PWM de los stubs (Jedi sin ellos no sabría de qué módulo se habla).
        doc.Insert(doc.LineEnd(4), "\nmachine.");
        var items = await Complete(server.Client, doc, main, new TextPosition(5, "machine.".Length), l => l.Any(i => i.Label == "Pin"));
        Assert.Contains(items, i => i.Label == "Pin");
        Assert.Contains(items, i => i.Label == "ADC");
        Assert.Contains(items, i => i.Label == "I2C");

        // Los métodos de una instancia: «p.» da value, on, off, irq y init de Pin.
        doc.Replace(doc.LineStart(5), doc.LineLength(5), "p.");
        items = await Complete(server.Client, doc, main, new TextPosition(5, 2), l => l.Any(i => i.Label == "value"));
        Assert.Contains(items, i => i.Label == "value");
        Assert.Contains(items, i => i.Label == "irq");

        // Y el módulo del DS18B20: «import ds18x20; ds18x20.» da la clase.
        doc.Replace(doc.LineStart(5), doc.LineLength(5), "import ds18x20\nds18x20.");
        items = await Complete(server.Client, doc, main, new TextPosition(6, "ds18x20.".Length), l => l.Any(i => i.Label == "DS18X20"));
        Assert.Contains(items, i => i.Label == "DS18X20");

        // Un error de sintaxis sale subrayado sin ejecutar nada, y se va al borrarlo.
        doc.Replace(doc.LineStart(5), doc.Text.Length - doc.LineStart(5), "print(");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(30) && (last is null || last.Count == 0)) await Task.Delay(200);
        Assert.NotNull(last);
        Assert.NotEmpty(last!);
        Assert.Contains(last!, d => d.Start.Line >= 4 && d.Severity == DiagnosticSeverity.Error);
        int before = published;
        doc.Replace(doc.LineStart(5), doc.Text.Length - doc.LineStart(5), "print(1)");
        clock.Restart();
        while (clock.Elapsed < TimeSpan.FromSeconds(30) && (published == before || last!.Count > 0)) await Task.Delay(200);
        Assert.Empty(last!);
    }

    /// <summary>F10: los stubs escritos a mano del puerto rp2 (rp2.PIO, StateMachine, asm_pio) para la Pico.</summary>
    [JediFact]
    public async Task Completa_rp2_PIO_y_StateMachine_con_los_stubs_del_puerto_rp2()
    {
        Assert.True(File.Exists(Path.Combine(JediLanguageServer.Rp2StubsFolder, "rp2.pyi")));
        Directory.CreateDirectory(_root);
        string main = Path.Combine(_root, "main.py");
        File.WriteAllText(main, "import rp2\nfrom machine import Pin\n\nsm = rp2.StateMachine(0)\n");
        var doc = CodeDocument.FromBytes(File.ReadAllBytes(main));
        await using var server = await JediLanguageServer.StartAsync(JediFactAttribute.Toolchain!, _root);
        server.Client.Open(main, doc);
        doc.Insert(doc.LineEnd(3), "\nrp2.");
        var items = await Complete(server.Client, doc, main, new TextPosition(4, "rp2.".Length), l => l.Any(i => i.Label == "PIO"));
        Assert.Contains(items, i => i.Label == "PIO");
        Assert.Contains(items, i => i.Label == "StateMachine");
        Assert.Contains(items, i => i.Label == "asm_pio");
        doc.Replace(doc.LineStart(4), doc.LineLength(4), "rp2.PIO.");
        items = await Complete(server.Client, doc, main, new TextPosition(4, "rp2.PIO.".Length), l => l.Any(i => i.Label == "OUT_LOW"));
        Assert.Contains(items, i => i.Label == "OUT_LOW");
        Assert.Contains(items, i => i.Label == "SHIFT_LEFT");
        doc.Replace(doc.LineStart(4), doc.LineLength(4), "sm.");
        items = await Complete(server.Client, doc, main, new TextPosition(4, "sm.".Length), l => l.Any(i => i.Label == "put"));
        Assert.Contains(items, i => i.Label == "active");
        Assert.Contains(items, i => i.Label == "put");
    }
}
