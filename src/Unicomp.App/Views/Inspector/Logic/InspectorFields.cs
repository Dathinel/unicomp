using System.Globalization;
using Unicomp.Core.Catalog;

namespace Unicomp.App.Views.Inspector.Logic;

/// <summary>Lo del inspector que no necesita WinUI: lo común de varias piezas, los dígitos de la edición directa, los modelos intercambiables y los textos.</summary>
public static class InspectorFields
{
    /// <summary>Lo que se muestra cuando las piezas seleccionadas no coinciden (diseno.md §3.4).</summary>
    public const string Mixed = "—";

    /// <summary>El valor si todas las piezas lo comparten (null cuenta como vacío), <see cref="Mixed"/> si difieren, vacío sin piezas.</summary>
    public static string Common(IEnumerable<string?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        string? first = null;
        foreach (string? value in values)
        {
            string text = value ?? "";
            if (first is null) first = text;
            else if (text != first) return Mixed;
        }

        return first ?? "";
    }

    /// <summary>El dígito de una tecla virtual (fila superior o teclado numérico), o null si no es un dígito.</summary>
    public static char? DigitOf(int virtualKey) => virtualKey switch
    {
        >= 0x30 and <= 0x39 => (char)('0' + virtualKey - 0x30),
        >= 0x60 and <= 0x69 => (char)('0' + virtualKey - 0x60),
        _ => null,
    };

    /// <summary>«R1» o «3 piezas: R1, R2, LED1».</summary>
    public static string Describe(IReadOnlyList<string> references)
    {
        ArgumentNullException.ThrowIfNull(references);
        return references.Count == 1 ? references[0] : $"{references.Count} piezas: {string.Join(", ", references)}";
    }

    /// <summary>Largo estimado de un cable: «4,2 cm» o «8 mm».</summary>
    public static string Length(float meters) =>
        (meters >= 0.01f ? (meters * 100).ToString("0.0", CultureInfo.InvariantCulture) + " cm" : (meters * 1000).ToString("0", CultureInfo.InvariantCulture) + " mm").Replace('.', ',');

    /// <summary>Modelos del catálogo por los que la pieza puede cambiarse sin perder sus cables (mismo prefijo, modelo eléctrico y nombres de pin: color del LED, valor modelado), por nombre; la propia incluida.</summary>
    public static IReadOnlyList<ComponentDefinition> Models(ComponentCatalog catalog, ComponentDefinition like)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(like);
        var pins = like.Pins.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        return catalog.Components
            .Where(c => c.ReferencePrefix == like.ReferencePrefix && c.Electrical.Model == like.Electrical.Model && pins.SetEquals(c.Pins.Select(p => p.Name)))
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
