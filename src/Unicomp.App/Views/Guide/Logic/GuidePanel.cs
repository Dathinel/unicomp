using Unicomp.Core.Catalog;
using Unicomp.Core.Guides;

namespace Unicomp.App.Views.Guide.Logic;

/// <summary>Textos y cifras del panel Guía (diseno.md §3.5), sin WinUI para poder probarlos.</summary>
public static class GuidePanel
{
    public const string Completed = "Lab completado";

    public static string Counter(int step, int count) => $"Paso {step + 1} de {count}";

    /// <summary>Pasos cumplidos sobre el total, para la barra.</summary>
    public static double Fraction(GuideProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        return progress.Done.Count == 0 ? 0 : progress.Done.Count(d => d) / (double)progress.Done.Count;
    }

    /// <summary>«Une V1.+V1 con R1.1», con la referencia del alumno (y la de la guía entre paréntesis) cuando la pieza ya está y se llama distinto.</summary>
    public static string ConnectText(GuideStep step, GuideProgress progress)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(progress);
        return $"Une {Pin(step.From!)} con {Pin(step.To!)}.";

        string Pin(string text)
        {
            var p = GuideStep.ParsePin(text);
            return progress.Mapping.TryGetValue(p.Component, out var r) && r != p.Component ? $"{r}.{p.Pin} ({p.Component})" : text;
        }
    }

    public static string ColorText(GuideStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        return step.Color is { } c ? $"Cable {c}: la guía lo exige." : "Cualquier color.";
    }

    /// <summary>Pista de la barra de estado al pulsar «Colocar».</summary>
    public static string PlaceHint(GuideStep step, ComponentDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(definition);
        if (step.SuggestedHole is { } hole) return $"{definition.Name} como fantasma en {hole}: clic para clavarlo, R gira, Esc cancela.";
        // Sin hueco sugerido, lo que tiene huella se clava en el primer sitio libre de la placa; solo lo demás va a la mesa.
        return definition.Footprint is null ? $"{definition.Name} colocado en la mesa, junto a la protoboard." : $"{definition.Name} colocado en un sitio libre de la protoboard: arrástralo si lo quieres en otro sitio o fuera de ella.";
    }

    /// <summary>Encabezado de la lista de avisos del paso «comprobar»: con errores no se termina.</summary>
    public static string CheckText(int warnings, int errors) =>
        warnings == 0 ? "Sin avisos: el montaje está bien."
        : errors > 0 ? $"{Plural(errors, "error", "errores")} por arreglar: con errores no se puede terminar."
        : $"{Plural(warnings, "aviso", "avisos")} sin errores: se puede terminar.";

    public static string StatusText(GuideProgress progress, int step)
    {
        ArgumentNullException.ThrowIfNull(progress);
        return progress.Extra.Count > 0 ? string.Join(Environment.NewLine, progress.Extra)
            : progress.Done[step] ? "Paso cumplido: pulsa Siguiente (Ctrl+→)."
            : "Pendiente: lo marcado en magenta en el 3D y en el esquema.";
    }

    private static string Plural(int count, string singular, string plural) => $"{count} {(count == 1 ? singular : plural)}";
}
