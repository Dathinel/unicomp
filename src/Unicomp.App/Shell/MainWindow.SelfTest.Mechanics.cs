// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Views.Canvas;

namespace Unicomp.App.Shell;

/// <summary>
/// Autoprueba de la pestaña Mecánica (ronda M1.8): abre guias\estacion-mecanica.unicomp, pasa a Mecánica (Ctrl+4), comprueba que
/// todo pasa, exporta a dist\autoprueba-mecanica\ (2 SVG y 2 DXF de 600 × 400 y la plantilla PDF del faldón), cambia el MDF por
/// cartón de 3,3 mm en cadena (la base de una capa se aplasta: queda en rojo y Fabricar no exporta), lo deshace y deja
/// <c>autoprueba-mecanica.png</c> (la ventana) y <c>autoprueba-mecanica-3d.png</c> (la escena a 1920 × 1080).
/// </summary>
internal sealed partial class MainWindow
{
    private async Task<string> SelfTestMechanicsAsync(string dist)
    {
        var session = Session!;
        string path = Path.Combine(EditorServices.GuidesDirectory, "estacion-mecanica.unicomp");
        using (var stream = File.OpenRead(path)) session.Load(stream);
        Invoke("view.mechanics");
        Refresh();
        var view = Canvas.Mechanics;
        await view.Ready;
        var panel = view.Panel ?? throw new InvalidDataException("Autoprueba: la pestaña Mecánica no cargó materiales.json y comerciales.json de la biblioteca.");
        var failing = panel.Checks.Where(c => c.Blocks).Select(c => c.Summary).ToList();
        if (failing.Count > 0) throw new InvalidDataException($"Autoprueba: la estación en MDF tiene comprobaciones en rojo: {string.Join("; ", failing)}.");

        string output = Path.Combine(dist, "autoprueba-mecanica");
        if (Directory.Exists(output)) Directory.Delete(output, true);
        var (files, blocked) = await view.ExportToAsync(output);
        int svgs = files.Count(f => f.Path.EndsWith(".svg", StringComparison.Ordinal)), dxfs = files.Count(f => f.Path.EndsWith(".dxf", StringComparison.Ordinal));
        if (blocked.Count > 0 || svgs != 2 || dxfs != 2 || !File.Exists(Path.Combine(output, "plantillas.pdf")))
            throw new InvalidDataException($"Autoprueba: Fabricar dejó {svgs} SVG y {dxfs} DXF ({string.Join("; ", blocked)}).");

        Canvas.Assembly.Invalidate();
        await Task.Delay(400);
        byte[] pixels = CaptureWindow(out int w, out int h);
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-mecanica.png"), await PngImage.EncodeAsync(pixels, w, h));
        var scene = panel.Scene();
        var camera = Services.Capture.CaptureCamera.Perspective(Views.Mechanics.Logic.MechanicsPanel.FocusBounds(scene), 1920f / 1080f, 35, 25);
        byte[] render = Canvas.Assembly.RenderScene(1920, 1080, camera);
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-mecanica-3d.png"), await PngImage.EncodeAsync(render, 1920, 1080));

        int changed = view.ChangeInChain("mdf", 3, "carton-corrugado-c", 3.3);
        await view.Ready;
        var chained = view.Panel!;
        bool crushes = chained.Checks.Any(c => c.Id == "C5" && c.Blocks && c.Unit == "N/mm");
        var (none, reasons) = await view.ExportToAsync(Path.Combine(dist, "autoprueba-mecanica-bloqueada"));
        session.Undo();
        Refresh();
        await view.Ready;
        bool back = view.Panel!.Checks.All(c => !c.Blocks) && session.Views.Assembly.Mechanics.Parts.Any(p => p.MaterialId == "mdf");
        if (changed == 0 || !crushes || none.Count > 0 || reasons.Count == 0 || !back)
            throw new InvalidDataException($"Autoprueba: el cambio en cadena tocó {changed} láminas; aplastamiento de la base {crushes}; bloqueó {reasons.Count > 0}; deshacer volvió {back}.");

        session.Clear();
        Invoke("view.assembly");
        Refresh();
        return $"mecánica: estación en MDF con {panel.Model.Parts.Count} piezas, {panel.Checks.Count} comprobaciones sin ninguna en rojo, {svgs} SVG + {dxfs} DXF + plantillas.pdf; MDF → cartón 3,3 cambió {changed} láminas y bloqueó «{reasons[0][..Math.Min(90, reasons[0].Length)]}…»; Ctrl+Z volvió; capturas autoprueba-mecanica.png {w}x{h} y autoprueba-mecanica-3d.png\n";
    }
}
