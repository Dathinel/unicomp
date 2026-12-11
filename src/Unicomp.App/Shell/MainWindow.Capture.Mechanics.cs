// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Services.Capture;
using Unicomp.App.Views.Mechanics.Logic;

namespace Unicomp.App.Shell;

/// <summary>
/// La captura de un montaje con mecánica deja además <c>mecanica.png</c> (perspectiva), <c>mecanica-frente.png</c> (de frente,
/// como el alzado de mecanica.py) y <c>mecanica-estacion.png</c> (solo lo armado) de la escena de Mechanics, y <c>comprobaciones.txt</c> con el nivel 1.
/// </summary>
internal sealed partial class MainWindow
{
    private void CaptureMechanics(CaptureOptions options)
    {
        var model = Session!.Views.Assembly.Mechanics;
        if (model.Parts.Count == 0) return;
        var (materials, commercials, error) = MechanicsPanel.Load(EditorServices.LibraryDirectory);
        if (materials is null || commercials is null)
        {
            File.WriteAllText(Path.Combine(options.Output, "comprobaciones.txt"), error);
            return;
        }

        var panel = new MechanicsPanel(model, materials, commercials);
        var scene = panel.Scene();
        var box = MechanicsPanel.Bounds(scene);
        Canvas.Assembly.ShowMechanics(scene);
        const float aspect = (float)CaptureWidth / CaptureHeight;
        WriteCapture(options, "mecanica.png", CaptureCamera.Perspective(box, aspect, options.Azimuth ?? 35, options.Elevation ?? 25));
        WriteCapture(options, "mecanica-frente.png", CaptureCamera.Perspective(box, aspect, 0, 0));
        // De cerca: lo que está armado (lo que se levanta más de 15 mm de la mesa y la base sobre la que va); lo que queda plano al lado, fuera.
        WriteCapture(options, "mecanica-estacion.png", CaptureCamera.Perspective(MechanicsPanel.FocusBounds(scene), aspect, options.Azimuth ?? 35, options.Elevation ?? 20));
        Canvas.Assembly.ShowMechanics(null);
        File.WriteAllLines(Path.Combine(options.Output, "comprobaciones.txt"), panel.OrderedChecks().Select(c => $"{c.Status}\t{c.Summary}"));
    }
}
