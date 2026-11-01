using Unicomp.App.Views.Inspector.Logic;
using Unicomp.Core.Catalog;
using Unicomp.Core.Geometry;

namespace Unicomp.App.Tests.Views;

/// <summary>Inspector (diseno.md §3.4): lo común de varias piezas, la edición directa por dígitos y los modelos intercambiables.</summary>
public sealed class InspectorFieldsTests
{
    [Fact]
    public void Common_value_or_dash_when_pieces_differ()
    {
        Assert.Equal("", InspectorFields.Common([]));
        Assert.Equal("4,7 kΩ", InspectorFields.Common(["4,7 kΩ"]));
        Assert.Equal("4,7 kΩ", InspectorFields.Common(["4,7 kΩ", "4,7 kΩ", "4,7 kΩ"]));
        Assert.Equal(InspectorFields.Mixed, InspectorFields.Common(["4,7 kΩ", "330 Ω"]));
        Assert.Equal("", InspectorFields.Common([null, ""]));
        Assert.Equal(InspectorFields.Mixed, InspectorFields.Common([null, "x"]));
    }

    [Fact]
    public void Digits_come_from_the_top_row_and_the_numeric_keypad()
    {
        Assert.Equal('0', InspectorFields.DigitOf(0x30));
        Assert.Equal('7', InspectorFields.DigitOf(0x37));
        Assert.Equal('9', InspectorFields.DigitOf(0x69));
        Assert.Null(InspectorFields.DigitOf(0x41));
        Assert.Null(InspectorFields.DigitOf(0x1B));
    }

    [Fact]
    public void Texts_describe_the_selection_and_the_wire_length()
    {
        Assert.Equal("R1", InspectorFields.Describe(["R1"]));
        Assert.Equal("3 piezas: R1, R2, LED1", InspectorFields.Describe(["R1", "R2", "LED1"]));
        Assert.Equal("4,2 cm", InspectorFields.Length(0.042f));
        Assert.Equal("8 mm", InspectorFields.Length(0.0081f));
    }

    [Fact]
    public void Models_share_prefix_electrical_model_and_pin_names()
    {
        var down = new Vector3(0, -1, 0);
        static PinDefinition Pin(string name, Vector3 dir) => new(name, PinKind.Leg, new Vector3(0, 0, 0), dir);
        var red = new ComponentDefinition("led_rojo", "LED rojo", "basicos", "LED", [Pin("A", down), Pin("K", down)], new(ElectricalModel.Led, 1.8), new(SymbolKind.Led));
        var green = new ComponentDefinition("led_verde", "LED verde", "basicos", "LED", [Pin("A", down), Pin("K", down)], new(ElectricalModel.Led, 2.1), new(SymbolKind.Led));
        var rgb = new ComponentDefinition("led_rgb", "LED RGB", "basicos", "LED", [Pin("R", down), Pin("G", down), Pin("B", down), Pin("K", down)], new(ElectricalModel.Led, 2), new(SymbolKind.Led));
        var resistor = new ComponentDefinition("r330", "Resistencia 330", "basicos", "R", [Pin("A", down), Pin("K", down)], new(ElectricalModel.Resistor, 330), new(SymbolKind.Resistor));
        var catalog = new ComponentCatalog(1, [rgb, resistor, green, red]);

        Assert.Equal(["led_rojo", "led_verde"], InspectorFields.Models(catalog, red).Select(m => m.Id));
        Assert.Equal(["led_rgb"], InspectorFields.Models(catalog, rgb).Select(m => m.Id));
    }
}
