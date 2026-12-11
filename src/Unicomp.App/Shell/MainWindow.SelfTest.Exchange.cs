// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Views.Canvas;
using Unicomp.Core.Cad;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Mechanics;

namespace Unicomp.App.Shell;

/// <summary>
/// Autoprueba de importar y exportar (ronda C8, diseno-cad.md §7): el NEMA 17 de prueba (STEP con subensamblaje, nombres y colores)
/// entra por el mismo camino que Archivo › Importar como subensamble de cinco piezas modeladas con su volumen exacto; sale a STEP AP214
/// y AP242 y vuelve a entrar igual; sale a OBJ; y una pieza de un .scad cambia de medida desde sus variables (con OpenSCAD si está
/// instalado o, si no, con el OpenSCAD falso de las pruebas) y Ctrl+Z la devuelve. Deja <c>autoprueba-intercambio-3d.png</c>.
/// </summary>
internal sealed partial class MainWindow
{
    private async Task<string> SelfTestExchangeAsync(string dist)
    {
        var session = Session!;
        void Need(bool ok, string what)
        {
            if (!ok) throw new InvalidDataException("Autoprueba (intercambio): " + what);
        }

        session.Clear();
        Invoke("view.mechanics");
        Refresh();
        var view = Canvas.Mechanics;
        await view.Ready;
        var kernel = session.Part.Service.Kernel ?? throw new InvalidDataException("Autoprueba (intercambio): falta el kernel: " + session.Part.Service.KernelMissing);

        // C8.1: el NEMA 17 entra como subensamble.
        string nema = Path.Combine(dist, "autoprueba-nema17.step");
        Nema17Sample.Write(kernel, nema);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        string imported = await view.ImportAsync(nema);
        double importMs = clock.Elapsed.TotalMilliseconds;
        var model = session.Views.Assembly.Mechanics;
        Need(model.Parts.Count == 5 && model.Parts.All(p => p.Group == Nema17Sample.Name && p.Kind == PartKind.Modeled), imported);
        await view.Ready;
        if (view.RegeneratingModeled is { } regenerating) await regenerating;
        await session.Part.RegenerateStaleAsync();
        foreach (var p in model.Parts)
        {
            var r = session.Part.ResultOf(p);
            Need(r?.Body is not null && !r.Blocks, $"«{p.Name}» no se regeneró: {r?.FirstError?.Message}");
            double v = session.Part.Service.Use(p.DefinitionId!, k => k.MassProperties(r!.Body!.Shape).Volume);
            Need(Math.Abs(v - Nema17Sample.Volumes[p.Name]) < 1e-3 * Nema17Sample.Volumes[p.Name], $"«{p.Name}» tiene {v:0.###} mm³ y no {Nema17Sample.Volumes[p.Name]:0.###}");
        }
        session.Undo();
        Need(session.Views.Assembly.Mechanics.Parts.Count == 0, "deshacer no quitó el STEP importado");
        session.Redo();
        model = session.Views.Assembly.Mechanics;
        view.Refresh();
        await view.Ready;
        await session.Part.RegenerateStaleAsync();
        // Sin la pieza elegida: su resaltado taparía los colores del STEP en la captura.
        view.Select(null);
        await view.Ready;

        Canvas.Assembly.Invalidate();
        await Task.Delay(300);
        var scene = Canvas.ModeledItems();
        Need(scene.Count == 5, $"la escena tiene {scene.Count} piezas modeladas y no 5");
        var camera = Services.Capture.CaptureCamera.Perspective(Views.Mechanics.Logic.MechanicsPanel.Bounds(scene), 1920f / 1080f, 35, 25);
        byte[] render = Canvas.Assembly.RenderScene(1920, 1080, camera);
        await File.WriteAllBytesAsync(Path.Combine(dist, "autoprueba-intercambio-3d.png"), await PngImage.EncodeAsync(render, 1920, 1080));

        // C8.2: sale a STEP (AP214 y AP242) y vuelve igual.
        var counts = new List<string>();
        foreach (var schema in new[] { StepSchema.Ap214, StepSchema.Ap242 })
        {
            string step = Path.Combine(dist, schema == StepSchema.Ap242 ? "autoprueba-intercambio-ap242.step" : "autoprueba-intercambio.step");
            clock.Restart();
            string exported = await view.ExportStepAsync(step, schema);
            double ms = clock.Elapsed.TotalMilliseconds;
            Need(exported.StartsWith("STEP", StringComparison.Ordinal), exported);
            var back = StepExchange.Read(kernel, step);
            Need(back.Parts.Select(p => p.Name).Order(StringComparer.Ordinal).SequenceEqual(Nema17Sample.Volumes.Keys.Order(StringComparer.Ordinal)), $"el {schema} volvió con {string.Join(", ", back.Parts.Select(p => p.Name))}");
            Need(back.Parts.Single(p => p.Name == "Estator").Color == Nema17Sample.Black, "el estator volvió sin su color");
            counts.Add($"{(schema == StepSchema.Ap242 ? "AP242" : "AP214")} {new FileInfo(step).Length / 1024} KB en {ms:0} ms");
        }

        // C8.4: OBJ.
        string obj = Path.Combine(dist, "autoprueba-intercambio.obj");
        string objText = await view.ExportObjAsync(obj);
        var objects = ObjFile.Read(await File.ReadAllTextAsync(obj), "obj");
        Need(objects.Count == 5 && File.Exists(Path.ChangeExtension(obj, ".mtl")), objText);

        // C8.4: .scad con sus variables en el inspector.
        string scad = Path.Combine(dist, "autoprueba-soporte.scad");
        await File.WriteAllTextAsync(scad, "/* [Medidas] */\n// largo del soporte\nL = 40; // [10:200]\n// ancho\nW = 20;\nH = 5;\ncube([L, W, H]);\n");
        string? real = OpenScad.Find(_settings.Current.OpenScad);
        string fake = Path.Combine(dist, "..", "tests", "Unicomp.FakeOpenScad", "bin", "Debug", "net10.0", OpenScad.Executable);
        string scadLine;
        if (real is null && !File.Exists(fake)) scadLine = "scad: sin OpenSCAD ni el falso de las pruebas, omitido";
        else
        {
            var preference = view.OpenScadPreference;
            view.OpenScadPreference = () => real ?? fake;
            // El falso es un exe de .NET dependiente del runtime: el del entorno de compilación (dotnet-local.cmd), si no hay uno instalado.
            if (real is null && Environment.GetEnvironmentVariable("DOTNET_ROOT") is null)
            {
                string entorno = Environment.GetEnvironmentVariable("UNICOMP_ENTORNO") is { Length: > 0 } e ? e : Path.Combine(dist, "..", ".entorno");
                if (Directory.Exists(Path.Combine(entorno, "dotnet"))) Environment.SetEnvironmentVariable("DOTNET_ROOT", Path.Combine(entorno, "dotnet"));
            }
            try
            {
                session.Clear();
                await view.Ready;
                string added = await view.ImportAsync(scad);
                var part = session.Views.Assembly.Mechanics.Parts.SingleOrDefault() ?? throw new InvalidDataException("Autoprueba (intercambio): " + added);
                Need(part.Scad is not null, added);
                double before = session.Views.Assembly.Mechanics.MeshOf(part)!.Size.Y;
                string changed = await view.ApplyScadAsync(part.Id, new Dictionary<string, string> { ["W"] = "30" });
                part = session.Views.Assembly.Mechanics.Parts.Single();
                double after = session.Views.Assembly.Mechanics.MeshOf(part)!.Size.Y;
                Need(Math.Abs(after - before - 10) < 0.01, $"{changed} (de {before} a {after})");
                session.Undo();
                double undone = session.Views.Assembly.Mechanics.MeshOf(session.Views.Assembly.Mechanics.Parts.Single())!.Size.Y;
                Need(Math.Abs(undone - before) < 0.01, "Ctrl+Z no devolvió la medida");
                scadLine = $"scad: {(real is null ? "OpenSCAD falso" : "OpenSCAD")} W 20 → 30 mm cambió el ancho de {before:0.#} a {after:0.#} mm y Ctrl+Z lo devolvió";
            }
            finally
            {
                view.OpenScadPreference = preference;
            }
        }

        session.Clear();
        Invoke("view.assembly");
        Refresh();
        return string.Create(SpanishNumbers.Culture,
            $"intercambio: NEMA 17 de prueba importado en {importMs:0} ms como subensamble de 5 piezas con su volumen exacto; STEP {string.Join(" y ", counts)} de ida y vuelta con nombres y colores; OBJ de {objects.Count} objetos; {scadLine}; captura autoprueba-intercambio-3d.png\n");
    }
}
