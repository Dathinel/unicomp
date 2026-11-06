using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Guides;
using Unicomp.Core.Nets;
using GuideDoc = Unicomp.Core.Guides.Guide;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.App.Views.Guide.Logic;

/// <summary>
/// Rejuega una guía haciendo solo lo que el panel ofrece: «Colocar» con su fantasma, cablear los dos pines que el paso
/// nombra (la referencia del alumno, como enseña <see cref="GuidePanel.ConnectText"/>) con el color exigido, y «Siguiente»
/// cuando el paso se cumple. La autoprueba y las pruebas demuestran con esto que cada guía de serie se puede terminar
/// siguiendo solo el panel, sin conocer el montaje de antemano.
/// </summary>
public static class GuideReplay
{
    /// <summary>Coloca, cablea y avanza hasta donde llegue; devuelve el paso en el que se quedó (<c>Steps.Count - 1</c> = terminada).</summary>
    public static int Run(EditorSession session, GuideDoc guide)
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
            }

            session.Analysis.Wait();
            if (step == guide.Steps.Count - 1 || !session.GuideNext())
            {
                return step;
            }
        }

        return guide.Steps.Count - 1;
    }

    /// <summary>El cable del paso: pin a pin entre las referencias del alumno que el panel muestra, con el color pedido (null = cualquiera).</summary>
    private static void Connect(EditorSession session, GuideStep step)
    {
        var progress = session.GuideProgress ?? throw new InvalidDataException("Sin progreso de guía tras el análisis.");
        session.Views.Connect3D(Terminal.Of(Mapped(step.From!)), Terminal.Of(Mapped(step.To!)), step.Color);
        session.ViewsChanged();

        PinRef Mapped(string text)
        {
            var pin = GuideStep.ParsePin(text);
            return new PinRef(progress.Mapping.TryGetValue(pin.Component, out var reference) ? reference : pin.Component, pin.Pin);
        }
    }
}
