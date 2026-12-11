// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Guides;
using Unicomp.Core.Serialization;
using Unicomp.Core.Simulation;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests.Ngspice;

/// <summary>El texto del deck que escribe <see cref="SpiceExporter"/>: no necesita ngspice.</summary>
public class SpiceExportTests
{
    internal static readonly ComponentCatalog Catalog = Extras(EstacionMeteoTests.Catalog);

    private static PinDefinition P(string name, PinRole role = PinRole.Passive, double? nominal = null) =>
        new(name, PinKind.Leg, default, default, Role: role, NominalVoltage: nominal);

    /// <summary>El extracto de la estación más las piezas que le faltan para la batería de NgspiceBench (diodo, zener, MOSFET, bobina, LDO, buck, relé).</summary>
    private static ComponentCatalog Extras(ComponentCatalog catalog) => catalog with
    {
        Components =
        [
            .. catalog.Components,
            new("diodo", "Diodo", "discretos", "D", [P("A", PinRole.Anode), P("K", PinRole.Cathode)], new(ElectricalModel.Diode), new(SymbolKind.Diode)),
            new("zener_5v1", "Zener 5,1 V", "discretos", "DZ", [P("A", PinRole.Anode), P("K", PinRole.Cathode)], new(ElectricalModel.Diode, 5.1, Zener: true), new(SymbolKind.Diode)),
            new("nmos", "MOSFET N", "discretos", "M", [P("D"), P("G"), P("S")], new(ElectricalModel.Mosfet, 2), new(SymbolKind.Ic)),
            new("bobina_1H", "Bobina 1 H", "pasivos", "L", [P("1"), P("2")], new(ElectricalModel.Inductor, 1), new(SymbolKind.Resistor)),
            new("ldo_7805", "LDO 7805", "reguladores", "U", [P("IN", PinRole.PowerIn), P("GND", PinRole.Ground), P("OUT", PinRole.PowerOut, 5)],
                new(ElectricalModel.Module, 5, MaxCurrent: 1, Behavior: "ldo"), new(SymbolKind.Module)),
            new("buck", "Buck", "reguladores", "U", [P("IN+", PinRole.PowerIn), P("IN-", PinRole.Ground), P("OUT+", PinRole.PowerOut, 5), P("OUT-")],
                new(ElectricalModel.Module, 5, MaxCurrent: 3, Behavior: "buck"), new(SymbolKind.Module)),
            new("rele", "Relé", "modulos", "K", [P("IN", PinRole.Input), P("GND", PinRole.Ground), P("COM"), P("NO")], new(ElectricalModel.Relay), new(SymbolKind.Module)),
            new("interruptor", "Interruptor", "basicos", "S", [P("1"), P("2")], new(ElectricalModel.Switch), new(SymbolKind.Switch)),
        ],
    };

    /// <summary>Piezas «REF id [valor]» y redes «REF.PIN REF.PIN …».</summary>
    internal static Circuit.Circuit Montar(string[] piezas, params string[] redes)
    {
        var c = new Circuit.Circuit();
        foreach (string pieza in piezas)
        {
            string[] t = pieza.Split(' ');
            c.Components.Add(new ComponentInstance(t[0], t[1], t.Length > 2 ? double.Parse(t[2], CultureInfo.InvariantCulture) : null));
        }
        foreach (string red in redes)
        {
            string[] pins = red.Split(' ');
            foreach (string pin in pins.Skip(1)) c.Connect(GuideStep.ParsePin(pins[0]), GuideStep.ParsePin(pin));
        }
        return c;
    }

    /// <summary>Los nombres de red de ESPERADO.md para la estación de EstacionMeteoTests.</summary>
    internal static readonly Dictionary<PinRef, string> RedesEstacion = new()
    {
        [new("U1", "3")] = "NIN", [new("U1", "2")] = "INAN", [new("U1", "1")] = "OUTA", [new("U3", "G32")] = "GPIO32",
        [new("LDR1", "1")] = "L1", [new("U1", "5")] = "LNOD", [new("U1", "7")] = "OUTB", [new("U3", "G33")] = "GPIO33",
        [new("U3", "G35")] = "GPIO35", [new("HALL", "VCC")] = "H", [new("U3", "G34")] = "AO", [new("RV1", "2")] = "WIP",
        [new("U3", "G27")] = "DO", [new("LED2", "A")] = "LEDA",
    };

    private static string[] Lines(SpiceDeck deck) => deck.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    [Fact]
    public void La_estacion_sale_con_un_elemento_por_pieza_su_referencia_y_las_redes_con_nombre()
    {
        var deck = SpiceExporter.Export(EstacionMeteoTests.Estacion(), Catalog, new SpiceOptions { Title = "Estación meteorológica", NetNames = RedesEstacion });
        string[] lines = Lines(deck);
        Assert.Equal("* Estación meteorológica", lines[0]);
        Assert.Equal(".end", lines[^1]);
        Assert.Equal(".op", lines[^2]);
        // Las fuentes del ESP32 (D-003) llevan el nombre de su red; la masa es 0.
        Assert.Contains("V_N5V N5V 0 DC 5", lines);
        Assert.Contains("V_N3V3 N3V3 0 DC 3.3", lines);
        Assert.Contains("V_HALL H 0 DC 1.65", lines);
        Assert.Contains("RT1 NIN 0 5600", lines);
        Assert.Contains("R_NTC1 N3V3 NIN 12540", lines);
        Assert.Contains("CF1 GPIO32 0 1E-07", lines);
        Assert.Contains("R_RV1_A N3V3 WIP 51442.168682681964", lines);
        Assert.Contains("Q5 DO Q1_C 0 QNPN_B20000", lines);
        Assert.Contains("Q1 Q1_C WIP RTAIL_2 QPNP_B2000", lines);
        Assert.Contains(".model QPNP_B2000 PNP(IS=1e-14 BF=2000 BR=1)", lines);
        Assert.Contains("D_LED2 LEDA DO LED_1V8", lines);
        // El micro no tiene modelo: queda como comentario y en la lista.
        Assert.Contains("* SIN MODELO: U3 (ESP32_DevKit_38P), solo sus salidas de alimentación", lines);
        Assert.Equal(["U3"], deck.Unmodeled);
        // Cada pieza con modelo sale una vez con su referencia.
        foreach (var c in EstacionMeteoTests.Estacion().Components.Where(c => c.Reference != "U3"))
            Assert.Contains(lines, l => l.Split(' ')[0].Contains(c.Reference, StringComparison.Ordinal));
        var nodes = CircuitAnalysis.Nodes(EstacionMeteoTests.Estacion(), Catalog);
        Assert.Equal("OUTA", deck.NodeOf(nodes, new("RD1", "1")));
        Assert.Equal("0", deck.NodeOf(nodes, new("U1", "4")));
        // Un GPIO sin cablear no sale en el deck.
        Assert.Null(deck.NodeOf(nodes, new("U3", "G36")));
    }

    [Fact]
    public void El_LED_lleva_la_tarjeta_con_el_IS_que_calcula_el_motor_desde_el_Vf_del_catalogo()
    {
        var deck = SpiceExporter.Export(EstacionMeteoTests.Estacion(), Catalog);
        var led = Diode.Led(1, 0, 1.8);
        string card = Lines(deck).Single(l => l.StartsWith(".model LED_1V8", StringComparison.Ordinal));
        Assert.Contains($"IS={led.SaturationAmps.ToString("R", CultureInfo.InvariantCulture)} N=2", card, StringComparison.Ordinal);
        Assert.Contains("Vf = 1.8 V", card, StringComparison.Ordinal);
    }

    [Fact]
    public void El_LM358_sale_con_su_macromodelo_si_esta_en_la_carpeta_y_con_fuentes_B_si_no()
    {
        string dir = Path.Combine(Path.GetTempPath(), "unicomp-ngspice", "modelos-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string lib = Path.Combine(dir, "LM358_NS.lib");
            File.WriteAllText(lib, "* comentario\n.SUBCKT LM358    1   2  99  50  28\nR1 1 2 1MEG\n.ENDS\n");
            // Un .lib que no trae un subcircuito de 5 nodos no vale.
            File.WriteAllText(Path.Combine(dir, "LM358_A.lib"), ".SUBCKT LM358X 1 2 3\n.ENDS\n");
            string[] macro = Lines(SpiceExporter.Export(EstacionMeteoTests.Estacion(), Catalog, new SpiceOptions { ModelsDirectory = dir, NetNames = RedesEstacion }));
            Assert.Contains($".include \"{lib}\"", macro);
            Assert.Contains("X_U1A NIN INAN N5V 0 OUTA LM358", macro);
            Assert.Contains("X_U1B LNOD OUTB N5V 0 OUTB LM358", macro);
            Assert.DoesNotContain(macro, l => l.StartsWith(".subckt", StringComparison.Ordinal));
        }
        finally { Directory.Delete(dir, true); }

        string[] own = Lines(SpiceExporter.Export(EstacionMeteoTests.Estacion(), Catalog, new SpiceOptions { NetNames = RedesEstacion }));
        Assert.DoesNotContain(own, l => l.StartsWith(".include", StringComparison.Ordinal));
        Assert.Contains(".subckt OPAMP_U1 inp inn out vcc com", own);
        Assert.Contains("X_U1A NIN INAN OUTA N5V 0 OPAMP_U1", own);
        Assert.Contains("X_U1B LNOD OUTB OUTB N5V 0 OPAMP_U1", own);
        // Los parámetros del LM358 del catálogo: par con Vos de 2 mV, sujeciones con rodilla de una unión y salida clase AB de 38,4 µA.
        Assert.Contains(own, l => l.StartsWith("BG com n0 I = ", StringComparison.Ordinal) && l.Contains("tanh((v(inp)+0.002-v(inn))/0.05165)", StringComparison.Ordinal));
        Assert.Contains("BH n0 com I = 0.0001*exp(min(((v(n0)-v(com))-max(v(vcc)-v(com)-0.9755,-0.0197))/0.02585,30))", own);
        Assert.Contains(own, l => l.StartsWith(".model DAB_OPAMP_U1 D(IS=3.84E-05 ", StringComparison.Ordinal));
        Assert.Contains(own, l => l.StartsWith("BO vcc out I = u(v(vcc)-v(com)-0.995", StringComparison.Ordinal) && l.EndsWith(")*min(i(VSA),0.04)", StringComparison.Ordinal));
        Assert.Contains(own, l => l.StartsWith("B_U1_IQ N5V 0 I = 0.0007*", StringComparison.Ordinal));
    }

    [Fact]
    public void Las_fuentes_con_senal_salen_como_SIN_PULSE_y_PWL_y_el_transitorio_como_tran()
    {
        var c = Montar(["V1 Bateria_9V_clip 5", "V2 Bateria_9V_clip 5", "V3 Bateria_9V_clip 5", "R1 Resistencia_1k", "R2 Resistencia_1k", "R3 Resistencia_1k"],
            "V1.GND V2.GND V3.GND R1.2 R2.2 R3.2", "V1.VCC R1.1", "V2.VCC R2.1", "V3.VCC R3.1");
        c.Components[0] = c.Components[0] with { Signal = new SignalSpec(SignalShape.Sine, 2, 2.5, 1000) };
        c.Components[1] = c.Components[1] with { Signal = new SignalSpec(SignalShape.Square, 1, 0, 100, Duty: 0.25) };
        c.Components[2] = c.Components[2] with { Signal = new SignalSpec(SignalShape.File, Table: "0 1\n1e-3 2\n2e-3 0\n3e-3 4\n4e-3 5\n") };
        string text = SpiceExporter.Export(c, Catalog, new SpiceOptions { TranStep = 1e-5, TranStop = 0.01, FromZero = true }).Text;
        string[] lines = text.Split('\n', StringSplitOptions.TrimEntries);
        Assert.Contains("V1 V1_VCC 0 SIN(2.5 2 1000 0 0 0)", lines);
        Assert.Contains("V2 V2_VCC 0 PULSE(-1 1 0 1E-09 1E-09 0.0025 0.01)", lines);
        Assert.Contains("V3 V3_VCC 0 PWL(", lines);
        Assert.Contains("+ 0 1 0.001 2 0.002 0 0.003 4", lines);
        Assert.Contains("+ 0.004 5)", lines);
        Assert.Contains(".tran 1E-05 0.01 0 1E-05 uic", lines);
    }

    [Fact]
    public void La_triangular_y_el_ciclo_cero_no_salen_con_ancho_0_que_ngspice_cambia_por_el_tiempo_final()
    {
        var c = Montar(["V1 Bateria_9V_clip 5", "V2 Bateria_9V_clip 5", "R1 Resistencia_1k", "R2 Resistencia_1k"],
            "V1.GND V2.GND R1.2 R2.2", "V1.VCC R1.1", "V2.VCC R2.1");
        c.Components[0] = c.Components[0] with { Signal = new SignalSpec(SignalShape.Triangle, 1, 0, 1000) };
        c.Components[1] = c.Components[1] with { Signal = new SignalSpec(SignalShape.Square, 1, 0, 100, Duty: 0) };
        string[] lines = Lines(SpiceExporter.Export(c, Catalog, new SpiceOptions { TranStop = 0.002 }));
        Assert.Contains("V1 V1_VCC 0 PULSE(-1 1 0 0.0005 0.0005 1E-12 0.001)", lines);
        Assert.Contains("V2 V2_VCC 0 PULSE(-1 1 0 1E-09 1E-09 1E-12 0.01)", lines);
    }

    [Fact]
    public void Una_senal_de_archivo_sin_puntos_sale_como_continua_de_0_V_y_no_como_un_PWL_vacio()
    {
        // El motor la simula a 0 V; «PWL()» hace que ngspice rechace el deck entero.
        var c = Montar(["V1 Bateria_9V_clip 5", "R1 Resistencia_1k"], "V1.VCC R1.1", "R1.2 V1.GND");
        c.Components[0] = c.Components[0] with { Signal = new SignalSpec(SignalShape.File, Table: "t v\n") };
        string[] lines = Lines(SpiceExporter.Export(c, Catalog));
        Assert.Contains("V1 V1_VCC 0 DC 0", lines);
        Assert.DoesNotContain(lines, l => l.Contains("PWL", StringComparison.Ordinal));
    }

    [Fact]
    public void Una_red_que_no_es_la_masa_no_sale_llamada_GND_que_ngspice_une_con_el_nodo_0()
    {
        // Batería y ESP32 sin masa común: la masa es la de la batería y el pin GND del micro es otra red, que Unicomp simula flotante.
        var c = Montar(["V1 Bateria_9V_clip", "U3 ESP32_DevKit_38P", "R1 Resistencia_1k", "R2 Resistencia_1k"],
            "V1.VCC R1.1", "R1.2 V1.GND", "U3.3V3 R2.1", "R2.2 V1.GND");
        var nodes = CircuitAnalysis.Nodes(c, Catalog);
        Assert.NotEqual(0, nodes.Node(new("U3", "GND")));
        var deck = SpiceExporter.Export(c, Catalog);
        string[] lines = Lines(deck);
        Assert.DoesNotContain(lines, l => l.Split(' ').Contains("GND", StringComparer.OrdinalIgnoreCase));
        Assert.Contains(lines, l => l.StartsWith("V_N3V3 N3V3 GND_", StringComparison.Ordinal));
        Assert.NotEqual("GND", deck.NodeOf(nodes, new("U3", "GND")), StringComparer.OrdinalIgnoreCase);
        // Lo mismo con un rótulo dado a mano.
        var named = SpiceExporter.Export(c, Catalog, new SpiceOptions { NetNames = new Dictionary<PinRef, string> { [new("R1", "1")] = "gnd" } });
        Assert.NotEqual("gnd", named.NodeOf(nodes, new("R1", "1")), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Dos_redes_no_comparten_nombre_aunque_el_de_reserva_ya_este_tomado()
    {
        // Cadena de cuatro resistencias: tres redes intermedias. La más alta repite el rótulo de la más baja y su nombre de reserva (OUT_<n>) es el rótulo de la del medio.
        var c = Montar(["V1 Bateria_9V_clip 5", "R1 Resistencia_1k", "R2 Resistencia_1k", "R3 Resistencia_1k", "R4 Resistencia_1k"],
            "V1.VCC R1.1", "R1.2 R2.1", "R2.2 R3.1", "R3.2 R4.1", "R4.2 V1.GND");
        var nodes = CircuitAnalysis.Nodes(c, Catalog);
        var pins = new PinRef[] { new("R1", "2"), new("R2", "2"), new("R3", "2") }.OrderBy(nodes.Node).ToArray();
        var deck = SpiceExporter.Export(c, Catalog, new SpiceOptions
        {
            NetNames = new Dictionary<PinRef, string> { [pins[0]] = "OUT", [pins[1]] = $"OUT_{nodes.Node(pins[2])}", [pins[2]] = "out" },
        });
        var names = deck.NodeNames.Where(n => n is not null).ToList();
        Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal("OUT", deck.NodeOf(nodes, pins[0]));
    }

    [Fact]
    public void Sin_ngspice_o_sin_el_macromodelo_las_comparaciones_figuran_omitidas_no_superadas()
    {
        Assert.Equal(NgspiceBench.Available, new NgspiceFactAttribute().Skip is null);
        Assert.Equal(NgspiceBench.Available, new NgspiceTheoryAttribute().Skip is null);
        Assert.Equal(NgspiceBench.Available && NgspiceBench.HasLm358, new NgspiceTheoryAttribute { Macromodel = true }.Skip is null);
    }

    [Fact]
    public void Diodo_zener_MOSFET_bobina_interruptor_y_reguladores_tienen_su_linea_y_el_rele_queda_sin_modelo()
    {
        var c = Montar(["V1 Bateria_9V_clip 12", "D1 diodo", "DZ1 zener_5v1", "M1 nmos", "L1 bobina_1H", "S1 interruptor", "U1 ldo_7805", "U2 buck", "K1 rele", "R1 Resistencia_1k"],
            "V1.VCC D1.A U1.IN U2.IN+ K1.IN", "V1.GND DZ1.A M1.S U1.GND U2.IN- U2.OUT- K1.GND R1.2", "D1.K DZ1.K M1.G L1.1", "L1.2 S1.1", "S1.2 M1.D", "U1.OUT R1.1");
        c.Components[5] = c.Components[5] with { Closed = true };
        var deck = SpiceExporter.Export(c, Catalog);
        string[] lines = Lines(deck);
        Assert.Contains("D1 V1_VCC D1_K DUNI", lines);
        Assert.Contains(".model DUNI D(IS=1E-14 N=1)", lines);
        Assert.Contains("D_DZ1_K D1_K DZ1_z DUNI", lines);
        Assert.Contains("V_DZ1_Z DZ1_z 0 DC 4.3999999999999995", lines);
        Assert.Contains("D_DZ1_F 0 D1_K DUNI", lines);
        Assert.Contains("M1 M1_D D1_K 0 0 MNMOS_VT2 W=1 L=1", lines);
        Assert.Contains(".model MNMOS_VT2 NMOS(LEVEL=1 VTO=2 KP=0.1 LAMBDA=0.01)", lines);
        Assert.Contains("L1 D1_K L1_2 1", lines);
        Assert.Contains("R_S1 L1_2 M1_D 1e-3 ; interruptor cerrado", lines);
        Assert.Contains("X_U1 V1_VCC 0 OUT LDO_U1", lines);
        Assert.Contains(".subckt LDO_U1 vin com vout", lines);
        Assert.Contains("X_U2 V1_VCC 0 OUT_ 0 BUCK_U2", lines);
        Assert.Contains("* SIN MODELO: K1 (rele)", lines);
        Assert.Equal(["K1"], deck.Unmodeled);
    }
}
