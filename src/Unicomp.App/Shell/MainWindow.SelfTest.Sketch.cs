// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Globalization;
using Unicomp.App.Services.Settings;
using Unicomp.App.Views.Canvas;
using Unicomp.Core.Cad;

namespace Unicomp.App.Shell;

/// <summary>
/// Autoprueba del CAD, ronda C1 (diseno-cad.md §10, C1.5): en la pestaña Mecánica dibuja el perfil de un muro de la caseta de
/// la estación —rectángulo, ranura de ventilación y agujero del cable— con las herramientas y las restricciones automáticas,
/// lo acota con expresiones sobre variables del montaje hasta dejarlo totalmente definido, comprueba que una cota de más
/// sale como redundante, que cambiar una variable regenera en cadena y que arrastrar un punto definido no lo mueve. Deja
/// <c>autoprueba-boceto.png</c> y deshace todo hasta dejar el montaje sin sección CAD.
/// </summary>
internal sealed partial class MainWindow
{
    private async Task<string> SelfTestSketchAsync(string dist)
    {
        var session = Session!;
        var sketch = session.Sketch;
        // El muro es una pieza de MDF de 3: su T es la del material (D-018), no una variable del montaje.
        session.Part.NewPart("Muro", "mdf", 3);
        Invoke("view.sketch");
        await Task.Delay(100);
        if (Canvas.View != CanvasView.Mechanics || !Canvas.SketchOpen || Canvas.Assembly.Active || Toolbar.Visibility == Microsoft.UI.Xaml.Visibility.Visible)
            throw new InvalidDataException("Autoprueba: Mecánica no tapó el 3D o no cambió la barra de herramientas.");

        void Need(bool ok, string what)
        {
            if (!ok) throw new InvalidDataException($"Autoprueba (boceto): {what}. Estado: {sketch.Status}. Aviso: {sketch.Notice}");
        }

        Need(sketch.SetVariable("ancho_muro", "150", "mm", "muro largo de la caseta"), "variable ancho_muro");
        Need(sketch.SetVariable("alto_muro", "90"), "variable alto_muro");
        Need(!sketch.SetVariable("T", "3", "mm", "espesor del MDF"), "T del montaje no debía dejarse crear (D-018)");

        // Rectángulo del muro, algo torcido a propósito: las horizontales y verticales del rectángulo lo enderezan.
        Invoke("sketch.rectangle");
        sketch.Click(0, 0);
        sketch.Click(148, 87);
        Need(sketch.Result.Dof == 4, $"el rectángulo deja {sketch.Result.Dof} grados de libertad (4 esperados)");
        var s = sketch.Sketch!;
        var lines = s.Entities.Where(e => e.Kind == SketchEntityKind.Line).ToList();
        string corner = lines[0].A!;
        sketch.SelectOnly(corner);
        Invoke("sketch.fixed");
        string Dim(string[] refs, string expr, ConstraintKind? kind = null)
        {
            sketch.SelectOnly(refs);
            string id = sketch.AddDimension(kind) ?? throw new InvalidDataException($"Autoprueba (boceto): no se pudo acotar {string.Join(",", refs)}: {sketch.Notice}");
            sketch.EditingDimension = null;
            Need(sketch.SetExpression(id, expr), $"cota «{expr}»");
            return id;
        }
        Dim([lines[0].Id], "ancho_muro");
        Dim([lines[1].Id], "alto_muro");

        // Ranura de ventilación con la horizontal inferida al dibujar.
        Invoke("sketch.slot");
        sketch.Click(52, 60);
        sketch.Click(93, 60.4);
        sketch.Click(72, 64.5);
        s = sketch.Sketch!;
        var arcs = s.Entities.Where(e => e.Kind == SketchEntityKind.Arc).ToList();
        Need(arcs.Count == 2 && s.Constraints.Any(c => c.Kind == ConstraintKind.Horizontal && c.Refs.Contains(arcs[0].A!)), "la ranura no salió con dos arcos y su horizontal inferida");
        Dim([arcs[0].A!, arcs[1].A!], "ancho_muro/4");
        Dim([arcs[0].Id], "T + 1");
        Dim([corner, arcs[0].A!], "(ancho_muro - ancho_muro/4)/2", ConstraintKind.HorizontalDistance);
        Dim([corner, arcs[0].A!], "alto_muro*2/3", ConstraintKind.VerticalDistance);

        // Agujero del cable del mástil.
        Invoke("sketch.circle");
        sketch.Click(31, 24);
        sketch.Click(36, 24);
        s = sketch.Sketch!;
        var hole = s.Entities.Last(e => e.Kind == SketchEntityKind.Circle);
        Dim([hole.Id], "2*T + 4");
        Dim([corner, hole.A!], "30", ConstraintKind.HorizontalDistance);
        Dim([corner, hole.A!], "25", ConstraintKind.VerticalDistance);
        Invoke("sketch.select");

        var watch = Stopwatch.StartNew();
        var result = SketchSolver.Solve(sketch.Sketch!.Clone(), sketch.Lookup);
        double solveMs = watch.Elapsed.TotalMilliseconds;
        Need(result.FullyConstrained, "el muro no quedó totalmente definido");
        Need(sketch.Status.EndsWith("Totalmente definido", StringComparison.Ordinal), "la barra de estado no dice «Totalmente definido»");
        s = sketch.Sketch!;
        double width = Length(s, lines[0].Id);
        Need(Math.Abs(width - 150) < 1e-6, $"el ancho mide {width} (150 esperado)");
        Need(Math.Abs(s.RadiusOf(s.Find(arcs[1].Id)!) - 4) < 1e-6, "el radio de la ranura no es T + 1");

        Canvas.Sketch.Fit();
        Refresh();
        await CaptureXamlAsync(Path.Combine(dist, "autoprueba-boceto.png"));

        // Una cota de más sobra: sale en rojo con su grupo y no mueve nada.
        Dim([lines[2].Id], "ancho_muro");
        int problems = sketch.Result.Problems.Count;
        Need(problems > 0 && sketch.Status.Contains("Sobredefinido", StringComparison.Ordinal), "la cota redundante no se detectó");
        Refresh();
        await CaptureXamlAsync(Path.Combine(dist, "autoprueba-boceto-redundante.png"));
        // Dos pasos: poner la cota y escribir su expresión.
        Invoke("edit.undo");
        Invoke("edit.undo");
        Need(sketch.Result.Problems.Count == 0, "deshacer no quitó la cota redundante");

        // Cambiar la variable regenera en cadena.
        Need(sketch.SetVariable("ancho_muro", "160"), "cambiar ancho_muro");
        s = sketch.Sketch!;
        Need(Math.Abs(Length(s, lines[0].Id) - 160) < 1e-6 && Math.Abs(Distance(s, arcs[0].A!, arcs[1].A!) - 40) < 1e-6, "el muro no siguió a ancho_muro = 160");

        // Arrastrar una esquina definida: no se mueve (vuelve a su sitio).
        var far = s.Find(lines[1].B!)!;
        sketch.SelectOnly();
        sketch.Press(far.X, far.Y, 0.5);
        sketch.DragTo(far.X + 20, far.Y + 10);
        sketch.Release();
        var after = sketch.Sketch!.Find(far.Id)!;
        Need(Math.Abs(after.X - far.X) < 1e-6 && Math.Abs(after.Y - far.Y) < 1e-6, "una esquina totalmente definida se movió al arrastrarla");

        // Deshacer todo: el montaje vuelve sin bocetos ni variables.
        int undos = 0;
        while (HasCad(session.Views.Assembly) && session.Views.History.CanUndo && undos < 200)
        {
            Invoke("edit.undo");
            undos++;
        }
        Need(!HasCad(session.Views.Assembly), "deshacer todo no dejó el montaje sin bocetos");
        Invoke("view.assembly");
        return string.Create(CultureInfo.InvariantCulture,
            $"boceto: muro de {s.Entities.Count(e => e.Owner is null)} entidades y {s.Constraints.Count} restricciones totalmente definido con variables (ancho_muro, alto_muro y la T del MDF de la pieza); resuelto en {solveMs:0.0} ms; cota de más detectada ({problems} grupo); ancho_muro = 160 en cadena; esquina definida no se mueve al arrastrar; {undos} deshacer lo dejan sin bocetos ni variables; capturas autoprueba-boceto.png y autoprueba-boceto-redundante.png\n");
    }

    /// <summary>La ventana tal como la pinta XAML ahora mismo (en Mecánica no hay 3D): la captura de Windows de una ventana de fondo puede llegar con un cuadro viejo.</summary>
    private async Task CaptureXamlAsync(string path)
    {
        Root.UpdateLayout();
        await Task.Delay(50);
        var bitmap = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
        await bitmap.RenderAsync(Root);
        var pixels = await bitmap.GetPixelsAsync();
        using var reader = Windows.Storage.Streams.DataReader.FromBuffer(pixels);
        byte[] bgra = new byte[pixels.Length];
        reader.ReadBytes(bgra);
        for (int i = 3; i < bgra.Length; i += 4) bgra[i] = 255;
        File.WriteAllBytes(path, await PngImage.EncodeAsync(bgra, bitmap.PixelWidth, bitmap.PixelHeight));
    }

    private static bool HasCad(Unicomp.Core.Serialization.Assembly a) => a.Mechanics.PartDefinitions.Count > 0 || a.Mechanics.Variables.Count > 0;

    private static double Length(Sketch s, string line)
    {
        var l = s.Find(line)!;
        return Distance(s, l.A!, l.B!);
    }

    private static double Distance(Sketch s, string a, string b)
    {
        var (p, q) = (s.PointOf(a), s.PointOf(b));
        return Math.Sqrt((p.X - q.X) * (p.X - q.X) + (p.Y - q.Y) * (p.Y - q.Y));
    }
}
