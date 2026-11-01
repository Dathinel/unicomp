using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Warnings;

/// <summary>«Arreglar» de los avisos triviales (diseno.md §3.6): LED sin resistencia (220 Ω en serie con el ánodo) y pata fuera de hueco (separar las patas). Cada arreglo es un paso de deshacer.</summary>
public static class WarningFixes
{
    public const double SeriesResistance = 220;

    /// <summary>Si el aviso tiene arreglo automático para esa pieza.</summary>
    public static bool CanFix(CircuitViews views, CircuitWarning warning)
    {
        ArgumentNullException.ThrowIfNull(views);
        ArgumentNullException.ThrowIfNull(warning);
        return warning.Code switch
        {
            "LED_SIN_RESISTENCIA" => views.Circuit.Components.Any(c => c.Reference == warning.ComponentId),
            "PIN_A_MEDIAS" => views.Layout.PlacementOf(warning.ComponentId) is { Anchor: not null }
                && views.Circuit.Components.FirstOrDefault(c => c.Reference == warning.ComponentId) is { } c
                && AutoPlace3D.CanSpan(views.Catalog.Get(c.DefinitionId).Footprint),
            _ => false,
        };
    }

    /// <summary>Aplica el arreglo; null si quedó hecho, o el motivo por el que no se pudo (nada editado).</summary>
    public static string? Apply(CircuitViews views, CircuitWarning warning)
    {
        if (!CanFix(views, warning)) return "Este aviso no tiene arreglo automático.";
        return warning.Code == "LED_SIN_RESISTENCIA" ? InsertResistor(views, warning.ComponentId) : SpreadLegs(views, warning.ComponentId);
    }

    /// <summary>Los cables que llegan al ánodo (al pin o a su tira) pasan a una resistencia nueva y esta se une al ánodo; los cables lógicos del esquema igual.</summary>
    private static string? InsertResistor(CircuitViews views, string led)
    {
        var catalog = views.Catalog;
        var def = catalog.Get(views.Circuit.Component(led).DefinitionId);
        var anode = new PinRef(led, def.Pins.First(p => p.Role == PinRole.Anode).Name);
        var like = catalog.Components.FirstOrDefault(d => d.Electrical.Model == ElectricalModel.Resistor && d.Pins.Count == 2);
        if (like is null) return "El catálogo no tiene resistencias.";
        var resistor = catalog.FindByValue(like, SeriesResistance) ?? like;
        var board = views.Layout.NewBoard();
        int? strip = board is not null && views.Layout.PlacementOf(led) is { } p
            ? AutoPlace3D.PinHoles(board, p, views.Circuit, catalog).Where(x => x.Pin == anode.Pin && board.IsValid(x.Hole)).Select(x => (int?)board.NetOf(x.Hole)).FirstOrDefault()
            : null;
        bool InStrip(Terminal t) => t.Pin == anode || (strip is int s && t.Hole is { } h && board!.IsValid(h) && board.NetOf(h) == s);
        if (strip is int net && views.Layout.Placements.Where(x => x.Reference != led)
                .Any(x => AutoPlace3D.PinHoles(board, x, views.Circuit, catalog).Any(y => board!.IsValid(y.Hole) && board.NetOf(y.Hole) == net)))
            return "Otra pieza comparte la tira del ánodo: mueve el LED a una tira libre y vuelve a intentarlo.";

        views.Group($"resistencia para {led}", () =>
        {
            var r = views.AddComponent(resistor.Id, value: ComponentCatalog.HasValue(resistor, SeriesResistance) ? null : SeriesResistance);
            var r1 = new PinRef(r, resistor.Pins[0].Name);
            foreach (var w in views.Layout.Wires.Where(w => InStrip(w.A) || InStrip(w.B)).ToList())
            {
                views.Disconnect3D(w.Id);
                views.Connect3D(InStrip(w.A) ? w.B : w.A, AutoPlace3D.FreeTerminal(r1, views.Circuit, views.Layout, catalog, board), w.Color, w.Shape);
            }
            foreach (var w in views.Circuit.Wires.Where(w => w.A == anode || w.B == anode).ToList())
            {
                views.Disconnect(w.Id);
                views.Connect(w.A == anode ? w.B : w.A, r1, w.Color);
            }
            views.Connect(new PinRef(r, resistor.Pins[1].Name), anode);
        });
        return null;
    }

    /// <summary>La separación más cercana a la actual que deja todas las patas en huecos válidos, libres y de tiras distintas.</summary>
    private static string? SpreadLegs(CircuitViews views, string reference)
    {
        var board = views.Layout.NewBoard()!;
        var placement = views.Layout.PlacementOf(reference)!;
        var component = views.Circuit.Component(reference);
        var def = views.Catalog.Get(component.DefinitionId);
        var taken = AutoPlace3D.OccupiedHoles(views.Circuit, views.Layout, views.Catalog, reference);
        int current = AutoPlace3D.LegSpanOf(def, component.LegSpan)!.Value;
        foreach (int span in Enumerable.Range(1, 10).OrderBy(s => Math.Abs(s - current)))
        {
            if (span == current) continue;
            var holes = AutoPlace3D.PinHoles(board, placement, def, span).Select(x => x.Hole).ToList();
            if (holes.All(h => board.IsValid(h) && !taken.Contains(h)) && holes.Select(board.NetOf).Distinct().Count() == holes.Count)
            {
                views.SetLegSpan(reference, span);
                return null;
            }
        }
        return "Ninguna separación deja las patas en huecos libres: mueve la pieza.";
    }
}
