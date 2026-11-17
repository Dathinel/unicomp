using System.Text.Json;
using Unicomp.App.Views.Canvas.Logic;
using Unicomp.Core.Circuit;
using Unicomp.Core.Devices;
using Unicomp.Core.Geometry;
using Unicomp.Core.Sync;
using Vector3 = System.Numerics.Vector3;

namespace Unicomp.App.Tests.Views;

/// <summary>Lo que el 3D toma de los modelos de dispositivo: qué parte gira, cuánto, y dónde va la pantalla.</summary>
public class DeviceSceneTests
{
    private static GlbNode Node(string name, params int[] children) => new(name, 0, children, default, [0, 0, 0, 1], new(1, 1, 1), (JsonElement?)null);

    [Fact]
    public void Gira_el_cuerno_con_todo_lo_que_cuelga_de_el_y_no_el_ancla_del_eje()
    {
        var glb = new GlbModel([Node("ancla_eje"), Node("Servo_SG90_cuerno", 2, 3), Node("Servo_SG90_malla.010"), Node("ancla_cuerno_punta"), Node("Servo_SG90_cuerpo")], [], [], [0, 1, 4]);
        Assert.Equal(["Servo_SG90_cuerno", "Servo_SG90_malla.010", "ancla_cuerno_punta"], DeviceScene.MovingNodes(glb).Order(StringComparer.Ordinal));
        var motor = new GlbModel([Node("ancla_eje"), Node("NEMA17_eje", 2), Node("NEMA17_malla.001")], [], [], [0, 1]);
        Assert.Equal(["NEMA17_eje", "NEMA17_malla.001"], DeviceScene.MovingNodes(motor).Order(StringComparer.Ordinal));
        Assert.Equal("LCD_1602_Azul_Area", DeviceScene.ScreenNode(new GlbModel([Node("ancla_pantalla"), Node("LCD_1602_Azul_Area")], [], [], [0, 1])));
    }

    [Fact]
    public void La_pantalla_va_sobre_la_cara_de_arriba_con_el_norte_hacia_menos_z()
    {
        var mesh = new TriangleMesh([new(-0.03f, 0.008f, -0.01f), new(0.03f, 0.008f, 0.01f), new(0, 0.008f, 0)], [Vector3.UnitY, Vector3.UnitY, Vector3.UnitY], [System.Numerics.Vector4.One, System.Numerics.Vector4.One, System.Numerics.Vector4.One], [0, 1, 2]);
        var (tl, tr, br, bl) = DeviceScene.Corners(mesh, 0.002f)!.Value;
        Assert.Equal(new Vector3(-0.03f, 0.008f + 0.002f, -0.01f), tl);
        Assert.Equal(new Vector3(0.03f, 0.008f + 0.002f, -0.01f), tr);
        Assert.Equal(new Vector3(0.03f, 0.008f + 0.002f, 0.01f), br);
        Assert.Equal(new Vector3(-0.03f, 0.008f + 0.002f, 0.01f), bl);
    }

    [Fact]
    public void El_servo_gira_desde_el_centro_y_el_driver_mueve_el_motor_de_su_salida()
    {
        var catalog = Unicomp.Core.Catalog.CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));
        var c = new Circuit();
        c.Components.Add(new ComponentInstance("R1", "Resistencia_4k7", 4700));
        c.Components.Add(new ComponentInstance("R2", "Resistencia_4k7", 4700));
        c.Components.Add(new ComponentInstance("R3", "Resistencia_4k7", 4700));
        c.Connect(new PinRef("R1", "2"), new PinRef("R2", "1"));
        var nodes = CircuitAnalysis.Nodes(c, catalog);
        var visuals = new List<(string, string, DeviceVisual)>
        {
            ("M1", "servo-sg90", new DeviceVisual(new Dictionary<string, double> { ["angle"] = 120 })),
            ("R1", "a4988", new DeviceVisual(new Dictionary<string, double> { ["angle@2"] = 45 })),
        };
        // R2 hace de motor (tiene parte móvil); R3 no está conectado a la salida.
        var angles = DeviceScene.Angles(visuals, nodes, c, id => id == "Resistencia_4k7" ? ["1", "2"] : null);
        Assert.Equal(30, angles["M1"]);
        Assert.Equal(45, angles["R2"]);
        Assert.False(angles.ContainsKey("R3"));
        Assert.False(angles.ContainsKey("R1"));
    }
}
