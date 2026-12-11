// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;
using Unicomp.Core.Devices;
using Unicomp.Core.Sync;
using Unicomp.Core.Tests.Devices;

namespace Unicomp.Core.Tests.Cosim;

/// <summary>
/// La revisión ucrev1 (19-nov), hallazgo 6: un byte de SPI llega al dispositivo y su respuesta vuelve al micro según el bus que lo emite
/// (HSPI o VSPI) y las redes que de verdad unen SCK, MOSI y MISO del dispositivo con los pines que ese bus lleva, no solo por la red del CS.
/// </summary>
public sealed class SpiCableadoTests
{
    private const string PartId = "PRUEBA_SPI_CABLEADO";
    private const uint HspiId = 0, VspiId = 1;

    /// <summary>Contesta el byte de MOSI con su OR exclusivo con una máscara propia (la de cada dispositivo) y cuenta lo que recibe.</summary>
    private sealed class Xor(byte mask) : IDeviceModel
    {
        public int Received { get; private set; }

        public DeviceInfo Info { get; } = new("spi-xor", "SPI de prueba", 1, DeviceLevel.CSharp,
            [new("VCC", DevicePinRole.Power), new("GND", DevicePinRole.Ground), new("CS", DevicePinRole.SpiCs), new("SCK", DevicePinRole.SpiSck),
             new("MOSI", DevicePinRole.SpiMosi), new("MISO", DevicePinRole.SpiMiso)]);

        public void Attach(IDeviceHost host) { }

        public byte OnSpi(byte mosi, double time)
        {
            Received++;
            return (byte)(mosi ^ mask);
        }
    }

    private static readonly Dictionary<string, Xor> s_models = [];

    private static readonly Lazy<ComponentCatalog> s_catalog = new(() =>
    {
        DeviceRegistry.Register([new DeviceFactory("spi-xor", DeviceLevel.CSharp, PartId,
            c => s_models[c.Component] = new Xor(c.Component == "U1" ? (byte)0xFF : (byte)0x0F), "pruebas-spi-cableado")]);
        var baseline = F4Catalog.Catalog.Get("ULN2003");
        string[] names = ["VCC", "GND", "CS", "SCK", "MOSI", "MISO"];
        var part = baseline with
        {
            Id = PartId,
            Name = PartId,
            ReferencePrefix = "U",
            Pins = [.. baseline.Pins.Take(names.Length).Select((p, i) => p with { Name = names[i], Aliases = null, Role = i == 1 ? PinRole.Ground : i == 0 ? PinRole.PowerIn : PinRole.Bidirectional })],
            Electrical = new ElectricalSpec(ElectricalModel.Module, MaxVoltage: 5.5, MaxCurrent: 0.01),
            Symbol = new SymbolDefinition(SymbolKind.Module),
        };
        return F4Catalog.Catalog with { Components = [.. F4Catalog.Catalog.Components, part] };
    });

    private static PinRef Pin(string text) => new(text.Split('.')[0], text.Split('.')[1]);

    /// <summary>
    /// El micro M1 con U1 en el bus de VSPI (CS G5, SCK G18, MOSI G23, MISO G19) y, si se pide, U2 en el de HSPI (CS G15, SCK G14,
    /// MOSI G13, MISO G12). <paramref name="loose"/> son los hilos de U1 que no se conectan.
    /// </summary>
    private static CircuitMcuPort Port(bool second = false, params string[] loose)
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("M1", "NodeMCU_32S"));
        string[] references = second ? ["U1", "U2"] : ["U1"];
        foreach (string u in references)
        {
            c.Components.Add(new ComponentInstance(u, PartId));
            c.Connect(Pin($"{u}.VCC"), Pin("M1.3V3"));
            c.Connect(Pin($"{u}.GND"), Pin("M1.GND"));
        }
        foreach (var (wire, gpio) in new[] { ("CS", "G5"), ("SCK", "G18"), ("MOSI", "G23"), ("MISO", "G19") })
            if (!loose.Contains(wire)) c.Connect(Pin($"U1.{wire}"), Pin($"M1.{gpio}"));
        if (second)
            foreach (var (wire, gpio) in new[] { ("CS", "G15"), ("SCK", "G14"), ("MOSI", "G13"), ("MISO", "G12") })
                c.Connect(Pin($"U2.{wire}"), Pin($"M1.{gpio}"));
        var sim = CircuitAnalysis.Simulation(c, s_catalog.Value, new HashSet<string> { "M1" });
        var port = new CircuitMcuPort(sim, "M1");
        port.UseBusCalls();
        return port;
    }

    private static void Select(CircuitMcuPort port, int cs, bool low) =>
        port.ServeCall(0, CosimRecords.CallSpi, 1u << 8 | (uint)cs << 16 | (low ? 1u : 0u) << 24, 0);

    /// <summary>Un byte de SPI como lo llama el módulo: el bus, el CS más bajo que está bajo y, con el byte, los pines que ese bus lleva.</summary>
    private static uint Byte(CircuitMcuPort port, uint bus, int cs, int sck, int mosi, int miso, byte data) =>
        port.ServeCall(1_000, CosimRecords.CallSpi, bus | (uint)(cs + 1) << 16, data | (uint)(sck + 1) << 8 | (uint)(mosi + 1) << 16 | (uint)(miso + 1) << 24).Value;

    [Fact]
    public void Con_dos_buses_y_dos_CS_bajos_cada_byte_va_al_dispositivo_de_su_bus()
    {
        var port = Port(second: true);
        Select(port, 5, true);
        Select(port, 15, true);
        // El módulo da siempre el CS más bajo (G5, el de VSPI): un byte de HSPI no es de ese dispositivo.
        Assert.Equal(0x41u ^ 0x0F, Byte(port, HspiId, 5, 14, 13, 12, 0x41));
        Assert.Equal(0x41u ^ 0xFF, Byte(port, VspiId, 5, 18, 23, 19, 0x41));
        Assert.Equal(1, s_models["U2"].Received);
        Assert.Equal(1, s_models["U1"].Received);
        // Con el CS de VSPI alto, el de HSPI sigue contestando por el suyo.
        Select(port, 5, false);
        Assert.Equal(0xFFu, Byte(port, VspiId, 15, 18, 23, 19, 0x41));
        Assert.Equal(0x42u ^ 0x0F, Byte(port, HspiId, 15, 14, 13, 12, 0x42));
    }

    [Fact]
    public void Con_todos_los_hilos_el_dispositivo_contesta_y_sin_CS_no()
    {
        var port = Port();
        Assert.Equal(0xFFu, Byte(port, VspiId, -1, 18, 23, 19, 0x41));
        Select(port, 5, true);
        Assert.Equal(0x41u ^ 0xFF, Byte(port, VspiId, 5, 18, 23, 19, 0x41));
    }

    [Theory]
    [InlineData("SCK")]
    [InlineData("MOSI")]
    public void Sin_el_SCK_o_el_MOSI_el_byte_no_llega_al_dispositivo(string loose)
    {
        var port = Port(false, loose);
        Select(port, 5, true);
        Assert.Equal(0xFFu, Byte(port, VspiId, 5, 18, 23, 19, 0x41));
        Assert.Equal(0, s_models["U1"].Received);
    }

    [Fact]
    public void Sin_el_MISO_el_dispositivo_recibe_el_byte_pero_su_respuesta_no_llega_al_micro()
    {
        var port = Port(false, "MISO");
        Select(port, 5, true);
        Assert.Equal(0xFFu, Byte(port, VspiId, 5, 18, 23, 19, 0x41));
        Assert.Equal(1, s_models["U1"].Received);
    }

    [Fact]
    public void Un_bus_que_lleva_otros_pines_que_los_del_dispositivo_no_lo_alcanza()
    {
        // VSPI remapeado a otros GPIO (SPI.begin(14, 12, 13, 5)): U1 sigue cableado a G18, G23 y G19.
        var port = Port();
        Select(port, 5, true);
        Assert.Equal(0xFFu, Byte(port, VspiId, 5, 14, 13, 12, 0x41));
        Assert.Equal(0, s_models["U1"].Received);
    }
}
