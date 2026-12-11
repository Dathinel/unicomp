// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Views.Canvas;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Printing;

namespace Unicomp.App.Shell;

/// <summary>
/// Autoprueba de la impresión 3D (ronda C7): en las monedas, un nodo da la orientación que eligió Daniel y un panel impreso de pie
/// dice en la interfaz por qué otra; el mapa de voladizos se pinta (<c>autoprueba-impresion-3d.png</c>); en un montaje vacío se añade
/// la probeta de calibración, se regenera, entra con su malla en la lista y en la impresión, y su guía tiene sus seis zonas
/// (<c>autoprueba-impresion.png</c>).
/// </summary>
internal sealed partial class MainWindow
{
    private async Task<string> SelfTestPrintingAsync(string dist)
    {
        var session = Session!;
        using (var stream = File.OpenRead(Path.Combine(EditorServices.GuidesDirectory, "monedas-mecanica.unicomp"))) session.Load(stream);
        Invoke("view.mechanics");
        Refresh();
        var view = Canvas.Mechanics;
        await view.Ready;
        var model = session.Views.Assembly.Mechanics;
        string node = model.Parts.Single(p => p.Name == "F3").Id, panelPart = model.Parts.Single(p => p.Name == "vas_panel_a").Id;

        view.Select(node);
        await view.Ready;
        var nodeInfo = view.Panel!.Printing(node) ?? throw new InvalidDataException("Autoprueba: el nodo F3 no tiene análisis de impresión.");
        // La maqueta se diseñó con 50° y puentes de 12 mm (su CONVENCIONES.md); con 45° el nodo igual sale sin soporte de pie.
        if (!nodeInfo.Orientation.CurrentIsBest) throw new InvalidDataException($"Autoprueba: el nodo F3 no da la orientación de Daniel: {nodeInfo.Orientation.Verdict}");

        view.Select(panelPart);
        await view.Ready;
        var panelInfo = view.Panel!.Printing(panelPart) ?? throw new InvalidDataException("Autoprueba: el panel no tiene análisis.");
        string verdict = panelInfo.Orientation.Verdict;
        if (panelInfo.Orientation.CurrentIsBest || !verdict.StartsWith("Mejor «", StringComparison.Ordinal) || !view.PrintVerdictText.Contains(verdict, StringComparison.Ordinal))
            throw new InvalidDataException($"Autoprueba: el panel impreso de pie no explica en la interfaz otra orientación: «{view.PrintVerdictText}».");

        // El mapa, en el nodo (puentes en azul y voladizos cortos en ámbar).
        view.Select(node);
        await view.Ready;
        view.SetOverhangs(true);
        await Task.Delay(300);
        var item = Canvas.Assembly.MechanicsItems?.FirstOrDefault(i => i.PartId == node);
        if (item is null || !ReferenceEquals(item.Mesh, nodeInfo.Map)) throw new InvalidDataException("Autoprueba: el mapa de voladizos no se pintó en el 3D.");
        // Desde abajo de la dirección de impresión (y un poco de lado): ahí están la cara en la cama (verde) y los voladizos.
        var buildUp = System.Numerics.Vector3.Normalize(System.Numerics.Vector3.TransformNormal(nodeInfo.Orientation.Current.Up, item.World));
        var side = MathF.Abs(buildUp.Y) < 0.9f ? System.Numerics.Vector3.UnitY : System.Numerics.Vector3.UnitX;
        var look = System.Numerics.Vector3.Normalize(-buildUp + 0.6f * System.Numerics.Vector3.Normalize(System.Numerics.Vector3.Cross(buildUp, side)));
        var camera = Services.Capture.CaptureCamera.Perspective(Views.Mechanics.Logic.MechanicsPanel.Bounds([item]), 1920f / 1080f,
            MathF.Atan2(look.X, look.Z) * 180 / MathF.PI, MathF.Asin(Math.Clamp(look.Y, -1f, 1f)) * 180 / MathF.PI);
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-impresion-3d.png"), await PngImage.EncodeAsync(Canvas.Assembly.RenderScene(1920, 1080, camera), 1920, 1080));
        view.SetOverhangs(false);

        // La probeta en un montaje vacío.
        session.Clear();
        Refresh();
        await view.Ready;
        string coupon = view.AddCoupon() ?? throw new InvalidDataException("Autoprueba: no se añadió la probeta.");
        await view.Ready;
        if (view.RegeneratingModeled is { } regenerating) await regenerating;
        Refresh();
        await view.Ready;
        var printed = view.Panel!.Model;
        var mesh = printed.MeshOf(printed.Parts.Single(p => p.Id == coupon)) ?? throw new InvalidDataException("Autoprueba: la probeta no tiene malla tras regenerarse.");
        var couponInfo = view.Panel.Printing(coupon) ?? throw new InvalidDataException("Autoprueba: la probeta no tiene análisis de impresión.");
        var batches = Core.Fabrication.PrintBatches.Build(printed);
        if (!mesh.IsClosed || batches.Count != 1 || CalibrationCoupon.Guide.Count != 6 || !view.Panel.Bom().Any(l => l.Name == CalibrationCoupon.Name && l.MassGrams > 0))
            throw new InvalidDataException($"Autoprueba: probeta estanca {mesh.IsClosed}, {batches.Count} tandas, sin masa en la lista.");
        Canvas.Assembly.Invalidate();
        await Task.Delay(400);
        byte[] pixels = CaptureWindow(out int w, out int h);
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-impresion.png"), await PngImage.EncodeAsync(pixels, w, h));

        session.Clear();
        Invoke("view.assembly");
        Refresh();
        return string.Create(SpanishNumbers.Culture,
            $"impresion: el nodo F3 de las monedas da la orientación de Daniel (su mapa de voladizos pintado); vas_panel_a dice «{verdict[..Math.Min(80, verdict.Length)]}…»; probeta regenerada ({mesh.TriangleCount} triángulos, {couponInfo.Report.Issues.Count} avisos, {view.Panel.Bom().Single(l => l.Name == CalibrationCoupon.Name).MassGrams:0.#} g en la lista, 1 tanda); capturas autoprueba-impresion.png {w}x{h} y autoprueba-impresion-3d.png\n");
    }
}
