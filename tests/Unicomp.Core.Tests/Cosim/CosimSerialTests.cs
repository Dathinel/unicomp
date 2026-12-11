// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;

namespace Unicomp.Core.Tests.Cosim;

/// <summary>
/// F1.6 y la unión con el módulo real: el monitor serie manda bytes al micro (a la velocidad de la línea), el texto de la UART
/// se lee sin esperar al hilo de la simulación, los pines de arranque llegan con sus pulls de la hoja y RX0 sin conectar está en
/// reposo alto (el puente USB), y ningún sello de W2M queda antes de donde paró el micro.
/// </summary>
public class CosimSerialTests
{
    private static PinRef Pin(string text) => GuideStep.ParsePin(text);

    private sealed class Echo : FakeFirmware
    {
        public List<(ulong T, byte B)> Received { get; } = [];

        public override void OnUartRx(FakeMicro mcu, int uart, byte value)
        {
            Received.Add((mcu.Now, value));
            mcu.Print(((char)value).ToString().ToUpperInvariant(), uart);
        }
    }

    [Fact]
    public void El_monitor_manda_texto_al_micro_y_vuelve_su_respuesta()
    {
        var echo = new Echo();
        using var live = new LiveSimulation(EstacionMeteoTests.Catalog) { Micros = new FakeHost().With("U3", () => echo) };
        live.Set(EstacionMeteoTests.Estacion());
        Assert.False(live.SendSerial("U3", "antes de armar"));
        live.Advance(0.002);
        long version = live.SerialVersion;
        Assert.True(live.SendSerial("U3", "cal?\n"));
        Assert.False(live.SendSerial("U9", "x"));
        live.Advance(0.01);
        Assert.Equal("CAL?\n", live.Serial("U3"));
        Assert.NotEqual(version, live.SerialVersion);
        // Un byte por trama de 10 bits a 115 200 baudios, desde el principio de la corrida siguiente.
        uint frame = CosimRecords.FrameNs(115_200);
        // (el micro falso redondea cada byte a su granularidad de 4 ns)
        for (int i = 1; i < echo.Received.Count; i++) Assert.InRange(echo.Received[i].T - echo.Received[i - 1].T, frame - 4, frame + 4);
        Assert.Equal("cal?\n"u8.ToArray(), echo.Received.Select(r => r.B).ToArray());

        // Rearmar vacía el monitor (el micro vuelve a arrancar).
        live.Reset();
        live.Advance(0.001);
        Assert.Equal("", live.Serial("U3"));
    }

    [Fact]
    public void Lo_que_no_cabe_en_la_linea_espera_a_la_siguiente_corrida()
    {
        var echo = new Echo();
        using var live = new LiveSimulation(EstacionMeteoTests.Catalog) { Micros = new FakeHost().With("U3", () => echo) };
        live.Set(EstacionMeteoTests.Estacion());
        live.Advance(0.002);
        string text = new('a', 600);
        Assert.True(live.SendSerial("U3", text));
        live.Advance(0.1);
        Assert.Equal(600, echo.Received.Count);
        // Nunca dos bytes a la vez: la línea no recibe más deprisa de lo que da 115 200 baudios.
        uint frame = CosimRecords.FrameNs(115_200);
        for (int i = 1; i < echo.Received.Count; i++) Assert.True(echo.Received[i].T - echo.Received[i - 1].T >= frame / 2);
        Assert.True((echo.Received[^1].T - echo.Received[0].T) / 599.0 >= frame - 4);
        Assert.Equal(text.ToUpperInvariant(), live.Serial("U3"));
    }

    [Fact]
    public void Los_pines_de_arranque_llevan_sus_pulls_y_RX0_al_aire_esta_alto()
    {
        var reads = new Dictionary<int, bool>();
        var fw = new LambdaFirmware(start: m =>
        {
            foreach (int g in new[] { 0, 2, 3, 4, 5, 12, 15 }) reads[g] = m.DigitalRead(g);
        });
        using var live = new LiveSimulation(EstacionMeteoTests.Catalog) { Micros = new FakeHost().With("U3", () => fw) };
        live.Set(EstacionMeteoTests.Estacion());
        var snap = live.Advance(0.005);
        // Como la placa real: G0, G5 y G15 con pull-up; G2, G4 y G12 con pull-down (registro de arranque 0x13).
        Assert.Equal(new Dictionary<int, bool> { [0] = true, [2] = false, [3] = true, [4] = false, [5] = true, [12] = false, [15] = true }, reads);
        Assert.InRange(snap.Voltage(Pin("U3.G0"))!.Value, 3.2, 3.31);
        Assert.InRange(snap.Voltage(Pin("U3.G2"))!.Value, -0.01, 0.01);
        Assert.Equal(PinState.Create(0, PinMode.Input, pullUp: true), PinState.Reset(0));
        Assert.Equal(PinState.Create(12, PinMode.Input, pullDown: true), PinState.Reset(12));
        Assert.Equal(PinState.Create(13, PinMode.Input), PinState.Reset(13));
    }

    [Fact]
    public void El_monitor_serie_guarda_solo_la_cola()
    {
        var fw = new LambdaFirmware(start: m =>
        {
            for (int i = 0; i < 40; i++) m.At((ulong)i * 1_000_000 + 1000, x => x.Print(new string((char)('a' + (int)(x.Now / 1_000_000 % 26)), 4000)));
        });
        using var live = new LiveSimulation(EstacionMeteoTests.Catalog) { Micros = new FakeHost().With("U3", () => fw) };
        live.Set(EstacionMeteoTests.Estacion());
        live.Advance(0.05);
        string serial = live.Serial("U3");
        Assert.InRange(serial.Length, CosimCoordinator.SerialKeep, 2 * CosimCoordinator.SerialKeep);
        Assert.EndsWith(new string((char)('a' + 39 % 26), 4000), serial, StringComparison.Ordinal);
    }

    [Fact]
    public void Ningun_texto_pide_una_cultura_que_el_exe_AOT_no_tiene()
    {
        // El exe Native AOT corre con InvariantGlobalization: GetCultureInfo("es-ES") lanza y tumbaba el hilo de la simulación
        // al publicar la velocidad del primer micro emulado. Los números en español van con SpanishNumbers.Culture.
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Unicomp.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var offenders = Directory.EnumerateFiles(Path.Combine(root.FullName, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && File.ReadAllText(f).Contains("GetCultureInfo(", StringComparison.Ordinal))
            .Select(Path.GetFileName).ToList();
        Assert.Empty(offenders);
        Assert.Equal("0,15", 0.15.ToString("0.00", Unicomp.Core.Mechanics.SpanishNumbers.Culture));
    }
}
