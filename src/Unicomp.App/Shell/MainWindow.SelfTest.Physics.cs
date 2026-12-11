// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.App.Services;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Physics;

namespace Unicomp.App.Shell;

/// <summary>
/// Autoprueba de la física (ronda F5): la estación con «Física al simular»; al correr la simulación se arma Jolt (el rotor gira en su
/// bisagra), su reloj va con el de la simulación y arrastrar el rotor con el muelle lo hace girar. Sin unicomp_jolt.dll, la línea lo dice.
/// </summary>
internal sealed partial class MainWindow
{
    private async Task<string> SelfTestPhysicsAsync()
    {
        if (PhysicsScene.Missing is { } missing) return $"fisica: omitida ({missing})\n";
        var session = Session!;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        using (var stream = File.OpenRead(Path.Combine(EditorServices.GuidesDirectory, "estacion-mecanica.unicomp"))) session.Load(stream);
        void Need(bool ok, string what)
        {
            if (!ok) throw new InvalidDataException("Autoprueba (física): " + what);
        }

        Invoke("view.mechanics");
        Refresh();
        var view = Canvas.Mechanics;
        await view.Ready;
        session.Views.EditMechanics("física al simular", m => m.Physics = true);
        Refresh();
        await view.Ready;
        session.Live.Run();
        for (int i = 0; i < 200 && view.Physics is null; i++) await Task.Delay(50);
        var scene = view.Physics ?? throw new InvalidDataException("Autoprueba (física): la escena no se armó al simular.");
        var model = session.Views.Assembly.Mechanics;
        var rotorPart = model.Parts.First(p => p.Group == "Rotor");
        var rotor = scene.BodyOf(rotorPart.Id);
        Need(rotor is { Motion: BodyMotion.Dynamic }, "el rotor no es un cuerpo que se mueve");
        Need(scene.Joints.Any(j => j.Kind == SceneJointKind.Hinge && (j.BodyA == rotor!.Key || j.BodyB == rotor.Key)), "el rotor no gira en una bisagra");
        Need(session.Live.Physics?.Stepper == scene, "la física no va con el reloj de la simulación");
        await Task.Delay(500);
        long before = scene.Steps;
        Need(before > 100, $"la física dio {before} pasos en medio segundo de marcha");
        var start = scene.Frames()[rotorPart.Id];

        // Tirar del rotor 40 mm por fuera de su eje, de lado: gira.
        var grab = Vec.Add(start.T, new Point3d(40, 0, 0));
        Need(view.PhysicsDrag(rotorPart.Id, grab, Vec.Add(grab, new Point3d(0, 0, 30))), "no se pudo agarrar el rotor con la física");
        for (int i = 0; i < 20; i++)
        {
            view.PhysicsDrag(rotorPart.Id, grab, Vec.Add(grab, new Point3d(0, 0, 30)));
            await Task.Delay(25);
        }
        view.PhysicsDrag(rotorPart.Id, grab, null);
        var after = scene.Frames()[rotorPart.Id];
        var rel = start.Inverse().Then(after);
        double turned = Math.Acos(Math.Clamp((rel[0, 0] + rel[1, 1] + rel[2, 2] - 1) / 2, -1, 1)) * 180 / Math.PI;
        Need(turned > 5, $"arrastrado medio segundo, el rotor giró {turned:0.#}°");
        session.Live.Pause();
        double us = scene.StepWall.TotalMilliseconds * 1000 / Math.Max(1, scene.Steps);
        string line = string.Create(CultureInfo.InvariantCulture,
            $"fisica: {scene}; {scene.Steps} pasos ({us:0} µs/paso), el rotor giró {turned:0}° arrastrado ({clock.ElapsedMilliseconds} ms)\n");
        session.Undo();
        return line;
    }
}
