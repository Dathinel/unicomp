// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Nets;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Guides;

/// <summary>
/// Rejuega una guía haciendo solo lo que el panel ofrece: «Colocar» con su fantasma, cablear los dos extremos que el paso nombra (la
/// referencia del alumno, o el hueco) con el color exigido, «Ajustar» y «Medir», y «Siguiente» cuando el paso se cumple. La autoprueba,
/// la captura y las pruebas demuestran con esto que cada guía de serie se puede terminar siguiendo solo el panel.
/// </summary>
public static class GuideReplay
{
    /// <summary>Coloca, cablea, ajusta, mide y avanza hasta donde llegue; devuelve el paso en el que se quedó (<c>Steps.Count - 1</c> = terminada). <paramref name="after"/> corre tras cada paso.</summary>
    public static int Run(EditorSession session, Guide guide, Action<int>? after = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(guide);
        session.OpenGuide(guide);
        while (session.GuideStep < guide.Steps.Count)
        {
            int step = session.GuideStep;
            session.Analysis.Wait();
            switch (guide.Steps[step].Kind)
            {
                case GuideStepKind.Place:
                    session.GuidePlace();
                    if (session.Mode == EditorMode.Place && session.Ghost?.Anchor is { } hole)
                    {
                        session.Click(new Ray(session.Board.Position(hole).ToNumerics() + Vec3.UnitY * 0.1f, -Vec3.UnitY));
                    }

                    break;
                case GuideStepKind.Connect:
                    Connect(session, guide.Steps[step]);
                    break;
                case GuideStepKind.Set:
                    session.GuideSet();
                    break;
                case GuideStepKind.Measure:
                    session.Analysis.Wait();
                    session.GuideMeasure();
                    session.Cancel();
                    break;
            }

            session.Analysis.Wait();
            after?.Invoke(step);
            if (step == guide.Steps.Count - 1 || !session.GuideNext())
            {
                return step;
            }
        }

        return guide.Steps.Count - 1;
    }

    /// <summary>El cable del paso: entre los extremos que el panel muestra (pin con la referencia del alumno, o hueco), con el color pedido (null = cualquiera).</summary>
    private static void Connect(EditorSession session, GuideStep step)
    {
        var progress = session.GuideProgress ?? throw new InvalidDataException("Sin progreso de guía tras el análisis.");
        session.Views.Connect3D(Mapped(step.From!), Mapped(step.To!), step.Color);
        session.ViewsChanged();

        Terminal Mapped(string text)
        {
            var end = GuideStep.ParseEnd(text);
            return end.Pin is { } pin && progress.Mapping.TryGetValue(pin.Component, out var reference) ? Terminal.Of(pin with { Component = reference }) : end;
        }
    }
}
