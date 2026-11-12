using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Warnings;

/// <summary>«Arreglar» de los avisos triviales (diseno.md §3.6): LED sin resistencia (la mínima calculada en serie con el ánodo, C3) y pata fuera de hueco (separar las patas). Cada arreglo es un paso de deshacer.</summary>
public static class WarningFixes
{
    private static readonly double[] E12 = [1, 1.2, 1.5, 1.8, 2.2, 2.7, 3.3, 3.9, 4.7, 5.6, 6.8, 8.2];

    /// <summary>Resistencia mínima en serie para que el LED no pase de su corriente máxima: (Vfuente − Vf) / Imax subida al E12 siguiente; con una fuente que no llega a Vf, el E12 más bajo (1 Ω).</summary>
    public static double MinimumSeriesOhms(double supplyVolts, double forwardVolts, double maxAmps)
    {
        double ohms = (supplyVolts - forwardVolts) / Math.Max(maxAmps, 1e-6);
        if (!(ohms >= 1)) return 1;
        double decade = Math.Pow(10, Math.Floor(Math.Log10(ohms)));
        foreach (double step in E12)
            if (step * decade >= ohms * (1 - 1e-9)) return Math.Round(step * decade, 6);
        return 10 * decade;
    }

    /// <summary>La tensión que alimenta el circuito: la mayor fuente, o la mayor salida de alimentación de un módulo (3,3 V del ESP32); 5 V si no hay ninguna.</summary>
    public static double SupplyVolts(Circuit.Circuit circuit, ComponentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(catalog);
        double best = 0;
        foreach (var c in circuit.Components)
        {
            var def = catalog.Get(c.DefinitionId);
            if (def.Electrical.Model == ElectricalModel.Supply) best = Math.Max(best, c.Value ?? def.Electrical.Value);
            foreach (var p in def.Pins)
                if (p.Role == PinRole.PowerOut && p.NominalVoltage is double v) best = Math.Max(best, v);
        }
        return best > 0 ? best : 5;
    }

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
        // shortcut: las resistencias fijas se reconocen por ser la familia más numerosa de la misma huella (el LDR y el termistor también son Resistor); si el catálogo gana un campo de familia, usarlo.
        var like = catalog.Components.Where(d => d.Electrical.Model == ElectricalModel.Resistor && d.Pins.Count == 2)
            .GroupBy(d => string.Join(' ', (d.Footprint?.Pins ?? []).Select(p => $"{p.ColumnOffset},{p.RowOffset}")))
            .MaxBy(g => g.Count())?.First();
        if (like is null) return "El catálogo no tiene resistencias.";
        var instance = views.Circuit.Component(led);
        double ohms = MinimumSeriesOhms(SupplyVolts(views.Circuit, catalog), instance.Value ?? def.Electrical.Value, def.Electrical.MaxCurrent > 0 ? def.Electrical.MaxCurrent : 0.02);
        var resistor = catalog.FindByValue(like, ohms) ?? like;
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
            var r = views.AddComponent(resistor.Id, value: ComponentCatalog.HasValue(resistor, ohms) ? null : ohms);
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
