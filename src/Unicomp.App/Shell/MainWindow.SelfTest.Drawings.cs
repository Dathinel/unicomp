// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Cad;
using Unicomp.Core.Drawings;
using Unicomp.Core.Mechanics;
using Unicomp.App.Views.Mechanics;

namespace Unicomp.App.Shell;

/// <summary>
/// Autoprueba de los planos (ronda M3): el plano de un muro de la estación (lámina), el de un nodo de las monedas (malla con ocultas en
/// cuatro vistas) y el de una pieza modelada (vistas exactas de HLRBRep y la cota de su boceto). En cada uno comprueba que sin los datos
/// del cajetín no se exporta, que quitar el material lo pide, responde el diálogo, exporta PDF y DXF a dist\autoprueba-planos\ y pinta
/// cada PDF a PNG con el lector de Windows (<c>autoprueba-planos-muro.png</c>, <c>-nodo.png</c>, <c>-pieza.png</c>); deja además la
/// ventana con la subvista abierta en <c>autoprueba-planos.png</c>. M3.6: el plano de conjunto de la estación (con los pasos de su
/// explosionado) y el del subconjunto Carro de las monedas (explosionado derivado), pintados en <c>autoprueba-planos-conjunto-estacion.png</c>
/// y <c>-conjunto-carro.png</c>, y la ventana con el de la estación en <c>autoprueba-planos-conjunto.png</c>.
/// </summary>
internal sealed partial class MainWindow
{
    private async Task<string> SelfTestDrawingsAsync(string dist)
    {
        var session = Session!;
        var view = Canvas.Drawing;
        string output = Path.Combine(dist, "autoprueba-planos");
        if (Directory.Exists(output)) Directory.Delete(output, true);
        Directory.CreateDirectory(output);
        var (materials, commercials, error) = Views.Mechanics.Logic.MechanicsPanel.Load(EditorServices.LibraryDirectory);
        if (materials is null || commercials is null) throw new InvalidDataException("Autoprueba (planos): " + error);

        void Need(bool ok, string what)
        {
            if (!ok) throw new InvalidDataException($"Autoprueba (planos): {what}. Bloquea: {string.Join("; ", view.Blocked())}");
        }

        async Task<(DrawingPage Page, string Png, int Asked)> Drawing(string partId, string name, string number)
        {
            Invoke("view.drawing");
            int sheetsBefore = session.Views.Assembly.Mechanics.Sheets.Count;
            string? undoBefore = session.Views.History.UndoLabel;
            view.Open(partId);
            await view.Ready;
            Need(Canvas.DrawingOpen && view.Page is not null && view.Current, $"no se compuso el plano de {partId}");
            // Mirar el plano no lo crea ni deja un paso de deshacer (como en SolidWorks u Onshape).
            Need(session.Views.Assembly.Mechanics.Sheets.Count == sheetsBefore && session.Views.History.UndoLabel == undoBefore, "abrir el plano creó un plano o un paso de deshacer");
            var sheet = view.CurrentSheet!;
            var asked = DrawingQuestions.Missing(session.Views.Assembly.Mechanics, sheet, materials, commercials);
            Need(asked.Any(q => q.Field == DrawingQuestions.Author) && view.Blocked().Count > 0, "un plano sin alias del autor no pide nada");
            bool refused = false;
            try
            {
                await view.WriteAsync(Path.Combine(output, "no-debe.pdf"));
            }
            catch (InvalidOperationException)
            {
                refused = true;
            }
            Need(refused && !File.Exists(Path.Combine(output, "no-debe.pdf")), "se exportó un plano con campos vacíos");
            var answers = asked.ToDictionary(q => q.Field, q => q.Proposed, StringComparer.Ordinal);
            answers[DrawingQuestions.Author] = "autoprueba";
            answers[DrawingQuestions.Number] = number;
            if (answers.TryGetValue(DrawingQuestions.Finish, out var f) && f.Length == 0) answers[DrawingQuestions.Finish] = "Sin rebabas";
            var errors = view.Answer(answers);
            await view.EnsureCurrentAsync();
            Need(errors.Count == 0 && view.Blocked().Count == 0, $"con todo respondido aún bloquea: {string.Join("; ", errors.Concat(view.Blocked()))}");
            Need(session.Views.Assembly.Mechanics.Sheets.Count == sheetsBefore + 1, "responder no guardó el plano en el montaje");

            // Mover una cota, deshacer con Ctrl+Z y exportar: sale el plano sin mover, el del montaje (D-001).
            var moved = view.Page!.Dimensions.First(d => d.Kind is DimensionKind.Horizontal && !d.Orphan);
            session.Views.EditMechanics("mover una cota (autoprueba)", m =>
            {
                int i = m.Sheets.FindIndex(s => s.PartId == partId);
                m.Sheets[i] = AutoDimensions.Move(m.Sheets[i], moved, 40, "above");
            });
            Refresh();
            await view.EnsureCurrentAsync();
            Need(view.Page!.Dimensions.Single(d => d.Id == moved.Id).Side == "above", "la cota movida no subió");
            Invoke("edit.undo");
            string pdf = Path.Combine(output, name + ".pdf");
            var files = await view.WriteAsync(pdf);
            var page = view.Page!;
            var back = page.Dimensions.Single(d => d.AutoKey == moved.AutoKey);
            Need(!back.Manual && back.Side == moved.Side, "tras Ctrl+Z se exportó la cota movida");
            Need(files.All(File.Exists), "no quedaron el PDF y el DXF");
            Need(view.CurrentSheet!.Fields.Date.Length == 10, "exportar no fijó la fecha de emisión");
            byte[] bytes = File.ReadAllBytes(pdf);
            string text = System.Text.Encoding.Latin1.GetString(bytes);
            var (w, h) = page.Size;
            string box = string.Create(CultureInfo.InvariantCulture, $"/MediaBox [0 0 {Math.Round(w * 72 / 25.4, 4)} {Math.Round(h * 72 / 25.4, 4)}]");
            Need(text.Contains(box, StringComparison.Ordinal), $"el PDF no mide {w} × {h} mm");
            // Ni en el PDF ni en el DXF el usuario de Windows: en bruto si es largo, y como palabra en los textos del plano siempre.
            string dxfText = File.ReadAllText(files[1]);
            string user = Environment.UserName;
            Need(user.Length < 3 || (!text.Contains(user, StringComparison.OrdinalIgnoreCase) && !dxfText.Contains(user, StringComparison.OrdinalIgnoreCase)), "el PDF o el DXF llevan el nombre del usuario de Windows");
            var word = new System.Text.RegularExpressions.Regex($@"(?<!\w){System.Text.RegularExpressions.Regex.Escape(user)}(?!\w)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            Need(!page.Content.Texts.Any(t => word.IsMatch(t.Value)), "un texto del plano lleva el nombre del usuario de Windows");
            string png = Path.Combine(dist, $"autoprueba-planos-{name}.png");
            File.WriteAllBytes(png, await PdfRaster.RenderPngAsync(bytes, (uint)Math.Round(w / 25.4 * 150)));
            return (page, Path.GetFileName(png), asked.Count);
        }

        // Plano de conjunto (M3.6): todo el montaje o un subconjunto, explosionado con el explosionado de C4, con sus marcas y su lista de
        // piezas; mirarlo no lo crea, sin alias no se exporta y tras responder sale el PDF con el MediaBox de su formato.
        async Task<(DrawingPage Page, string Png)> AssemblySheet(string? group, string name, string number)
        {
            Invoke("view.drawing");
            int sheetsBefore = session.Views.Assembly.Mechanics.Sheets.Count;
            string? undoBefore = session.Views.History.UndoLabel;
            view.OpenAssembly(group);
            await view.Ready;
            Need(Canvas.DrawingOpen && view.Page is not null && view.Current && view.CurrentSheet is { PartId: null } s0 && s0.Group == group, $"no se compuso el plano de conjunto {group ?? "del montaje"}");
            Need(session.Views.Assembly.Mechanics.Sheets.Count == sheetsBefore && session.Views.History.UndoLabel == undoBefore, "abrir el plano de conjunto creó un plano o un paso de deshacer");
            var asked = DrawingQuestions.Missing(session.Views.Assembly.Mechanics, view.CurrentSheet!, materials, commercials);
            Need(asked.Any(q => q.Field == DrawingQuestions.Author) && asked.All(q => q.Field is not (DrawingQuestions.Material or DrawingQuestions.Thickness)), "el de conjunto pregunta lo de una pieza o no pide el alias");
            var answers = asked.ToDictionary(q => q.Field, q => q.Proposed, StringComparer.Ordinal);
            answers[DrawingQuestions.Author] = "autoprueba";
            answers[DrawingQuestions.Number] = number;
            var errors = view.Answer(answers);
            await view.EnsureCurrentAsync();
            Need(errors.Count == 0 && view.Blocked().Count == 0, $"el de conjunto aún bloquea: {string.Join("; ", errors.Concat(view.Blocked()))}");
            Need(session.Views.Assembly.Mechanics.Sheets.Count(x => x.PartId is null && x.Group == group) == 1, "responder no guardó el plano de conjunto");
            string pdf = Path.Combine(output, name + ".pdf");
            var files = await view.WriteAsync(pdf);
            var page = view.Page!;
            Need(files.All(File.Exists) && page.Title.DocumentType == "Plano de conjunto", "no quedaron el PDF y el DXF del conjunto");
            byte[] bytes = File.ReadAllBytes(pdf);
            var (w, h) = page.Size;
            string box = string.Create(CultureInfo.InvariantCulture, $"/MediaBox [0 0 {Math.Round(w * 72 / 25.4, 4)} {Math.Round(h * 72 / 25.4, 4)}]");
            Need(System.Text.Encoding.Latin1.GetString(bytes).Contains(box, StringComparison.Ordinal), $"el PDF del conjunto no mide {w} × {h} mm");
            int balloons = page.Content.Circles.Count(c => c.Layer == Core.Fabrication.Layer.Thin && Math.Abs(c.R - AssemblyDrawing.BalloonRadius) < 1e-9);
            int rows = AssemblyDrawing.PartsList(new DrawingContext { Model = session.Views.Assembly.Mechanics, Materials = materials, Commercials = commercials }, group).Count;
            Need(balloons > 0 && balloons <= rows, $"el conjunto tiene {balloons} marcas para {rows} filas");
            string png = Path.Combine(dist, $"autoprueba-planos-{name}.png");
            File.WriteAllBytes(png, await PdfRaster.RenderPngAsync(bytes, (uint)Math.Round(w / 25.4 * 100)));
            return (page, Path.GetFileName(png));
        }

        // 1. Un muro de la estación (lámina de MDF), con la prueba de «exportar sin material lo pide».
        string guide = Path.Combine(EditorServices.GuidesDirectory, "estacion-mecanica.unicomp");
        using (var stream = File.OpenRead(guide)) session.Load(stream);
        Invoke("view.mechanics");
        await Canvas.Mechanics.Ready;
        var wall = session.Views.Assembly.Mechanics.Parts.First(p => p.Kind == PartKind.Sheet && p.Name.StartsWith("Muro largo", StringComparison.Ordinal));
        Invoke("view.drawing");
        view.Open(wall.Id);
        await view.Ready;
        session.Views.EditMechanics("quitar el material (autoprueba)", m => m.Parts[m.Parts.FindIndex(p => p.Id == wall.Id)] = wall with { MaterialId = null });
        Refresh();
        await view.EnsureCurrentAsync();
        var sheet0 = view.CurrentSheet!;
        bool asksMaterial = DrawingQuestions.Missing(session.Views.Assembly.Mechanics, sheet0, materials, commercials).Any(q => q.Field == DrawingQuestions.Material) && view.Page!.Title.Material.Length == 0;
        Invoke("edit.undo");
        await view.EnsureCurrentAsync();
        // Deshacer lo devuelve en el montaje y también en la página que se exportaría (el cajetín vuelve a decir MDF).
        bool backMaterial = DrawingQuestions.Missing(session.Views.Assembly.Mechanics, view.CurrentSheet!, materials, commercials).All(q => q.Field != DrawingQuestions.Material)
            && view.Current && view.Page!.Title.Material.StartsWith("MDF", StringComparison.Ordinal);
        Need(asksMaterial && backMaterial, $"sin material el plano no lo pidió ({asksMaterial}) o deshacer no lo devolvió ({backMaterial})");
        var (wallPage, wallPng, wallAsked) = await Drawing(wall.Id, "muro", "UC-E-01");
        Need(wallPage.Views.Any(v => v.Name == "front") && wallPage.Dimensions.Any(d => d.AutoKey == "front:W") && wallPage.Dimensions.Any(d => d.AutoKey == "top:T"), "al muro le faltan el alzado o sus cotas");
        await Task.Delay(300);
        byte[] pixels = CaptureWindow(out int cw, out int ch);
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-planos.png"), await Views.Canvas.PngImage.EncodeAsync(pixels, cw, ch));

        // 1b. El conjunto de la estación, con los pasos de su explosionado (C4).
        var (stationPage, stationPng) = await AssemblySheet(null, "conjunto-estacion", "UC-E-00");
        Need(stationPage.Explosion.StartsWith("explosionado del montaje", StringComparison.Ordinal), $"la estación no usó su explosionado: {stationPage.Explosion}");
        Need(stationPage.Warnings.All(w => w.Contains("tapada del todo", StringComparison.Ordinal)), $"marcas sin sitio en la estación: {string.Join(" ", stationPage.Warnings)}");
        await Task.Delay(300);
        pixels = CaptureWindow(out int aw, out int ah);
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-planos-conjunto.png"), await Views.Canvas.PngImage.EncodeAsync(pixels, aw, ah));

        // 2. Un nodo de las monedas (malla importada: z-buffer en cuatro vistas).
        using (var stream = File.OpenRead(Path.Combine(EditorServices.GuidesDirectory, "monedas-mecanica.unicomp"))) session.Load(stream);
        var node = session.Views.Assembly.Mechanics.Parts.First(p => p.Kind == PartKind.Imported && p.Group == "Estructura: nodos");
        var (nodePage, nodePng, _) = await Drawing(node.Id, "nodo", "UC-M-01");
        Need(nodePage.Views.Count == 4, $"el nodo tiene {nodePage.Views.Count} vistas");

        // 2b. El subconjunto Carro de las monedas: sin pasos en el montaje, explosionado derivado.
        Need(AssemblyDrawing.Subassemblies(session.Views.Assembly.Mechanics).Contains("Carro"), "las monedas no tienen el subconjunto Carro");
        var (carPage, carPng) = await AssemblySheet("Carro", "conjunto-carro", "UC-M-00");
        Need(carPage.Explosion.StartsWith("explosionado derivado", StringComparison.Ordinal) && carPage.Title.Title.Length > 0, $"el carro no se explosionó: {carPage.Explosion}");
        Need(carPage.Warnings.Count == 0, $"avisos en el carro: {string.Join(" ", carPage.Warnings)}");

        // 3. Una pieza modelada: placa de 40 × 30 × 6 con un agujero Ø10 acotado en su boceto.
        session.Clear();
        string piece = "sin kernel";
        if (session.Part.Service.Kernel is not null)
        {
            string defId = session.Part.NewPart("Placa del plano", "al-6061-t6", 0);
            var sk = new Sketch { Id = "S1", Name = "Boceto 1" };
            string L(double x1, double y1, double x2, double y2)
            {
                string id = sk.NewId("L");
                sk.Entities.Add(new SketchEntity(id, SketchEntityKind.Line));
                string a = sk.NewId("P");
                sk.Entities.Add(new SketchEntity(a, SketchEntityKind.Point) { X = x1, Y = y1, Owner = id });
                string b = sk.NewId("P");
                sk.Entities.Add(new SketchEntity(b, SketchEntityKind.Point) { X = x2, Y = y2, Owner = id });
                sk.Entities[sk.Entities.FindIndex(e => e.Id == id)] = sk.Entities.First(e => e.Id == id) with { A = a, B = b };
                return id;
            }
            L(0, 0, 40, 0);
            L(40, 0, 40, 30);
            L(40, 30, 0, 30);
            L(0, 30, 0, 0);
            string circle = sk.NewId("C");
            sk.Entities.Add(new SketchEntity(circle, SketchEntityKind.Circle) { Radius = 5 });
            string center = sk.NewId("P");
            sk.Entities.Add(new SketchEntity(center, SketchEntityKind.Point) { X = 20, Y = 15, Owner = circle });
            sk.Entities[sk.Entities.FindIndex(e => e.Id == circle)] = sk.Entities.First(e => e.Id == circle) with { A = center };
            sk.Constraints.Add(new SketchConstraint("K1", ConstraintKind.Diameter, [circle]) { Expr = "10" });
            string sid = session.Part.Add(new Feature("", FeatureKinds.Sketch) { Sketch = sk }.WithRefs("plane", TopoRef.Origin("xy")));
            session.Part.Add(new Feature("", FeatureKinds.Extrude).With("sketch", sid).With("distance", "6"));
            var def = session.Views.Assembly.Mechanics.FindDefinition(defId)!;
            var instance = session.Views.Assembly.Mechanics.Parts.First(p => p.DefinitionId == defId);
            var result = await session.Part.RegenerateAsync(def, instance);
            Need(result.Body is not null && !result.Blocks, "la placa modelada no regeneró");
            Invoke("view.mechanics");
            var (piecePage, piecePng, _) = await Drawing(instance.Id, "pieza", "UC-C-01");
            Need(piecePage.Dimensions.Any(d => d.Kind == DimensionKind.Diameter && d.Text() == "Ø10"), "la placa modelada no lleva la cota Ø10 de su boceto");
            piece = $"pieza modelada {piecePage.Paper} a {DrawingPage.ScaleText(piecePage.Scale)} con Ø10 del boceto ({piecePng})";
        }

        session.Clear();
        Invoke("view.assembly");
        Refresh();
        return $"planos: muro {wall.Name} {wallPage.Paper} a {DrawingPage.ScaleText(wallPage.Scale)} ({wallPage.Views.Count} vistas, {wallPage.Dimensions.Count} cotas; pidió {wallAsked} datos y sin material pidió el material); "
            + $"nodo {node.Name} {nodePage.Paper} a {DrawingPage.ScaleText(nodePage.Scale)} en 4 vistas con {nodePage.Dimensions.Count} cotas; {piece}; "
            + $"conjunto de la estación {stationPage.Paper} a {DrawingPage.ScaleText(stationPage.Scale)} ({stationPage.Explosion}); carro {carPage.Paper} a {DrawingPage.ScaleText(carPage.Scale)} ({carPage.Explosion}); "
            + $"PDF + DXF en autoprueba-planos; capturas {wallPng}, {nodePng}, {stationPng}, {carPng}, autoprueba-planos.png {cw}x{ch} y autoprueba-planos-conjunto.png\n";
    }
}
