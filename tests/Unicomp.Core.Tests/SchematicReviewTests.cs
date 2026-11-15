using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Schematic;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

/// <summary>Regresiones de la revisión de la rama del esquema: el dibujo no afirma conexiones que el Circuit no tiene y la edición desde el esquema no deja estados a medias.</summary>
public class SchematicReviewTests
{
    private static readonly Vector3 Down = new(0, -1, 0);

    private static PinRef P(string reference, string pin) => new(reference, pin);

    private static ComponentCatalog WithFan()
    {
        var exported = StudentTestSupport.ExportedCatalog();
        var fan = new ComponentDefinition("Ventilador", "Ventilador", "actuadores", "M",
            [new("+5V", PinKind.Leg, default, Down, Role: PinRole.Positive), new("GND", PinKind.Leg, default, Down, Role: PinRole.Negative)],
            new(ElectricalModel.Motor), new(SymbolKind.Module));
        return exported with { Components = [.. exported.Components, fan] };
    }

    private static (Circuit.Circuit Circuit, Schematic.Schematic Schematic, SchematicNets Nets) Laid(ComponentCatalog catalog, Action<Circuit.Circuit> build)
    {
        var circuit = new Circuit.Circuit();
        build(circuit);
        var schematic = new Schematic.Schematic();
        AutoLayoutSchematic.Fill(circuit, schematic, catalog);
        return (circuit, schematic, new SchematicNets(circuit, catalog));
    }

    private static void Star(Circuit.Circuit circuit, params PinRef[] pins)
    {
        for (var i = 1; i < pins.Length; i++) circuit.Connect(pins[0], pins[i]);
    }

    [Fact]
    public void A_switched_node_with_a_pin_called_gnd_is_drawn_with_wires_not_as_ground()
    {
        // Ventilador conmutado por abajo: su pin «GND» va al nudo conmutado, que no es la masa.
        var (circuit, schematic, nets) = Laid(WithFan(), c =>
        {
            c.Components.Add(new("V1", "Fuente_12V_5A", 5));
            c.Components.Add(new("M1", "Ventilador"));
            foreach (var r in new[] { "R1", "R2", "R3" }) c.Components.Add(new(r, "Resistencia_1k"));
            c.Connect(P("V1", "+V1"), P("M1", "+5V"));
            Star(c, P("M1", "GND"), P("R1", "1"), P("R2", "1"));
            Star(c, P("V1", "-V1"), P("R1", "2"), P("R2", "2"), P("R3", "2"));
        });
        Assert.Null(nets.PortOf(P("M1", "GND")));
        Assert.False(nets.IsGround(nets.NetOf(P("M1", "GND"))));
        Assert.Equal(PortKind.Ground, nets.PortOf(P("R1", "2"))!.Value.Kind);
        var switched = circuit.Wires.Where(w => nets.NetOf(w.A) == nets.NetOf(P("M1", "GND"))).Select(w => w.Id).ToList();
        Assert.All(switched, id => Assert.Contains(schematic.Wires, w => w.WireId == id));
    }

    [Fact]
    public void Two_grounds_that_are_not_joined_do_not_share_the_ground_symbol_or_the_name()
    {
        var (circuit, schematic, nets) = Laid(StudentTestSupport.ExportedCatalog(), c =>
        {
            foreach (var v in new[] { "V1", "V2" }) c.Components.Add(new(v, "Fuente_12V_5A", 9));
            foreach (var r in new[] { "R1", "R2", "R3", "R4" }) c.Components.Add(new(r, "Resistencia_1k"));
            Star(c, P("V1", "-V1"), P("R1", "2"), P("R2", "2"));
            Star(c, P("V2", "-V1"), P("R3", "2"), P("R4", "2"));
            Star(c, P("V1", "+V1"), P("R1", "1"), P("R2", "1"));
            Star(c, P("V2", "+V1"), P("R3", "1"), P("R4", "1"));
        });
        var (first, second) = (nets.NetOf(P("V1", "-V1")), nets.NetOf(P("V2", "-V1")));
        Assert.True(nets.IsGround(first));
        Assert.False(nets.IsGround(second));
        Assert.Null(nets.PortOf(P("V2", "-V1")));
        Assert.NotEqual(nets.NameOf(first), nets.NameOf(second));
        // Los dos rieles de 9 V tampoco se llaman igual.
        var rails = schematic.Symbols.SelectMany(nets.Ports).Where(p => p.Kind == PortKind.Power).ToList();
        Assert.NotEqual(rails.First(p => p.Pin.Component == "R1").Label, rails.First(p => p.Pin.Component == "R3").Label);
        Assert.Equal(nets.Nets.Count, nets.Nets.Select(n => nets.NameOf(n.Id)).Distinct().Count());
    }

    [Fact]
    public void The_cut_wire_of_one_net_never_ends_on_the_label_of_another_net_with_the_same_rail()
    {
        var views = new CircuitViews(StudentTestSupport.ExportedCatalog());
        var v1 = views.AddComponent("Fuente_12V_5A", new Point2(0, 0), value: 9);
        var r1 = views.AddComponent("Resistencia_1k", new Point2(16, 0));
        var v2 = views.AddComponent("Fuente_12V_5A", new Point2(0, 6), value: 9);
        var r2 = views.AddComponent("Resistencia_1k", new Point2(16, 6));
        views.Connect(P(v1, "+V1"), P(r1, "1"));
        views.Connect(P(v2, "+V1"), P(r2, "1"));
        Assert.All(views.Schematic.Wires, w => Assert.True(w.Gap > 0));
        Assert.Equal(0, SchematicMetrics.Wires(views.Circuit, views.Schematic).Crossings);
        var flags = new SchematicNets(views.Circuit, views.Catalog).Flags(views.Schematic);
        Assert.Equal(2, flags.GroupBy(f => f.Net).Count());
        Assert.All(flags.GroupBy(f => f.Text), g => Assert.Single(g.Select(f => f.Net).Distinct()));
    }

    [Fact]
    public void Two_supplies_joined_by_a_mains_pin_the_symbol_does_not_draw_still_lay_out()
    {
        // L, N y PE no salen en el símbolo de la fuente, pero se cablean en el 3D: colocar la segunda fuente anclada por «L» lanzaba.
        var views = new CircuitViews(StudentTestSupport.ExportedCatalog());
        var v1 = views.AddComponent("Fuente_12V_5A");
        var v2 = views.AddComponent("Fuente_12V_5A");
        views.Connect(P(v1, "L"), P(v2, "L"));
        Assert.Equal(2, views.Schematic.Symbols.Count);
        Assert.False(views.Schematic.Manual);
    }
}
