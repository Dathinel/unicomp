// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Avr;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests.Avr;

/// <summary>
/// Séptima revisión de lectura de F9 (Devin, `devin-ucrevf9g`, 23-nov) y los dos atajos que quedaban (Timer2 asíncrono y TWI como
/// esclava): cada prueba se vio fallar antes del arreglo.
/// </summary>
public sealed class AvrRevision8Tests(ITestOutputHelper output)
{
    private const ulong Ms = 16_000;

    // SLEEP, RJMP −1.
    private static readonly byte[] Sleep = [0x88, 0x95, 0xFF, 0xCF];

    /// <summary>
    /// 1 (media): un flanco de INT0 con clkI/O parado se perdía para siempre. El detector de flanco muestrea el pin con clkI/O: al volver
    /// el reloj compara con la última muestra de antes de parar, y si el pin quedó en el nivel nuevo ve el flanco (INTF0 a 1).
    /// </summary>
    [Fact]
    public void El_flanco_de_INT0_dormido_se_reconoce_al_volver_el_reloj()
    {
        var chip = AvrChip.Atmega328P(new TraceHost());
        var c = chip.Core;
        c.LoadProgram(Sleep);
        chip.Ports.Input(c.Cycle, 2, true);          // D2 = INT0 alto
        c.WriteIo(0x69, 0x02);                       // INT0 por flanco de bajada
        c.WriteIo(0x3D, 0x01);
        c.WriteIo(0x68, 0x01);                       // PCINT0 (D8) para despertar
        c.WriteIo(0x6B, 0x01);
        c.WriteIo(0x53, 0x05);                       // Power-down
        c.Step();
        chip.Ports.Input(c.Cycle, 2, false);         // cae dormido: no despierta
        chip.Run(c.Cycle + 1_000);
        Assert.True(c.Sleeping);
        chip.Ports.Input(c.Cycle, 8, true);          // despierta por PCINT
        chip.Run(c.Cycle + 10);
        Assert.False(c.Sleeping);
        Assert.Equal(0x01, c.ReadIo(0x3C) & 0x01);   // INTF0: el flanco se vio al volver clkI/O
    }

    /// <summary>
    /// 2 (media): una interrupción llegada entre corridas con el micro despierto (una entrada con su ciclo ya pasado) se atendía al final
    /// de la corrida siguiente; entra en su vector al empezarla.
    /// </summary>
    [Fact]
    public void Una_interrupcion_entre_corridas_despierto_entra_al_empezar()
    {
        var host = new TraceHost();
        var chip = AvrChip.Atmega328P(host);
        var c = chip.Core;
        // 0: SEI; 1: RJMP −1; 2–5: NOP; 6 (vector PCINT0): SBI PORTB,5; 7: RJMP −1.
        c.LoadProgram([0x78, 0x94, 0xFF, 0xCF, 0, 0, 0, 0, 0, 0, 0, 0, 0x2D, 0x9A, 0xFF, 0xCF]);
        c.WriteIo(0x24, 0x20);                       // D13 salida
        c.WriteIo(0x68, 0x01);
        c.WriteIo(0x6B, 0x01);
        chip.Run(c.Cycle + 20);
        ulong start = c.Cycle;
        chip.Ports.Input(start - 1, 8, true);
        chip.Run(start + 10_000);
        var rise = host.Pins.First(p => p.State.Gpio == 13 && p.State.Level);
        Assert.InRange(rise.Cycle, start, start + 50);
    }

    /// <summary>
    /// 3 (baja): con la USART parada (micro dormido), un byte escrito en UDR por gdb salía al mundo con la marca del ciclo en que paró,
    /// en el pasado. La escritura espera al reloj: la trama empieza (y sale) al volver.
    /// </summary>
    [Fact]
    public void Lo_escrito_con_la_USART_parada_sale_al_volver_el_reloj()
    {
        var host = new TraceHost();
        var chip = AvrChip.Atmega328P(host);
        var c = chip.Core;
        c.LoadProgram([0xFF, 0xCF]);
        c.WriteIo(0xC1, 0x08);                       // TXEN0
        var u = chip.Usarts[0];
        u.Freeze();
        chip.Run(c.Cycle + 1_000);
        c.WriteIo(0xC6, (byte)'A');
        chip.Run(c.Cycle + 1_000);
        ulong thaw = c.Cycle;
        u.Thaw();
        chip.Run(c.Cycle + 10 * Ms);
        Assert.Single(host.Uart);
        Assert.True(host.Uart[0].Cycle >= thaw, $"salió en {host.Uart[0].Cycle}, antes de volver el reloj ({thaw})");
    }

    /// <summary>4 (baja): con RESET bajo (registros retenidos, sin clkI/O para la lógica) un flanco en INT0 no deja bandera.</summary>
    [Fact]
    public void Con_RESET_bajo_un_flanco_no_deja_bandera()
    {
        var chip = AvrChip.Atmega328P(new TraceHost());
        var c = chip.Core;
        c.LoadProgram([0xFF, 0xCF]);
        chip.SetResetPin(false);
        c.WriteIo(0x69, 0x02);                       // gdb arma INT0 con el chip en reset
        c.WriteIo(0x3D, 0x01);
        chip.Ports.Input(c.Cycle, 2, true);
        chip.Ports.Input(c.Cycle, 2, false);
        Assert.Equal(0, c.ReadIo(0x3C) & 0x01);
    }

    /// <summary>5 (baja): AwakeCycles contaba el tiempo en reset como despierto y hacía underflow si Cycle retrocedía.</summary>
    [Fact]
    public void AwakeCycles_no_cuenta_el_reset_ni_se_desborda()
    {
        var chip = AvrChip.Atmega328P(new TraceHost());
        var c = chip.Core;
        c.LoadProgram(Sleep);
        c.WriteIo(0x53, 0x05);
        c.WriteIo(0x68, 0x01);
        c.WriteIo(0x6B, 0x01);
        c.Step();
        chip.Run(c.Cycle + 5_000);
        chip.Ports.Input(c.Cycle, 8, true);
        chip.Run(c.Cycle + 10);
        ulong awake = c.AwakeCycles;
        ulong now = c.Cycle;
        c.Cycle = 100;                               // como Compare, que rebobina dentro de Events
        Assert.True(c.AwakeCycles <= awake, $"AwakeCycles = {c.AwakeCycles}");
        c.Cycle = now;
        chip.SetResetPin(false);
        chip.Run(c.Cycle + 10_000);
        chip.SetResetPin(true);
        Assert.True(c.AwakeCycles < awake + 100, $"contó el reset como despierto: {c.AwakeCycles - awake}");
    }

    /// <summary>6 (baja): la EEPROM programaba su fin en ciclos absolutos; parada (si se para) cuenta desde su tiempo como los demás.</summary>
    [Fact]
    public void La_EEPROM_parada_acaba_a_su_tiempo()
    {
        var chip = AvrChip.Atmega328P(new TraceHost());
        var c = chip.Core;
        c.LoadProgram([0xFF, 0xCF]);
        chip.Eeprom.Freeze();
        ulong frozen = c.Cycle;
        chip.Run(frozen + 1_000);
        c.WriteIo(0x3F, 0x04);
        c.WriteIo(0x3F, 0x02);                       // 3,4 ms = 54 400 ciclos de su tiempo
        chip.Run(c.Cycle + 100_000);
        ulong thaw = c.Cycle;
        chip.Eeprom.Thaw();
        chip.Run(thaw + 54_400 + 500);
        Assert.Equal(1, chip.Eeprom.Writes);
    }

    /// <summary>
    /// Atajo cerrado: el Timer2 asíncrono (AS2 en ASSR) cuenta con el cristal de 32,768 kHz de TOSC1/TOSC2 y sigue en Power-save:
    /// con /1, el desborde llega a los 256/32 768 s = 125 000 ciclos y despierta.
    /// </summary>
    [Fact]
    public void El_Timer2_asincrono_cuenta_32_kHz_y_despierta_de_Power_save()
    {
        var chip = AvrChip.Atmega328P(new TraceHost());
        var c = chip.Core;
        c.LoadProgram([0xFF, 0xCF, 0x88, 0x95, 0xFF, 0xCF]);   // 0: RJMP −1 (espera); 1: SLEEP; 2: RJMP −1
        c.WriteIo(0xB6, 0x20);                       // ASSR: AS2
        c.WriteIo(0xB1, 0x01);                       // TCCR2B: /1 (del cristal)
        Assert.NotEqual(0, c.ReadIo(0xB6) & 0x01);   // TCR2BUB: la escritura aún no ha pasado al dominio asíncrono
        chip.Run(c.Cycle + 2_000);
        Assert.Equal(0, c.ReadIo(0xB6) & 0x1F);
        c.WriteIo(0x70, 0x01);                       // TIMSK2: TOIE2
        ulong start = c.Cycle;
        int count = chip.Timer2.Count;
        c.WriteIo(0x53, 0x07);                       // Power-save
        c.Pc = 1;
        c.Step();
        Assert.True(c.Sleeping);
        while (c.Sleeping && c.Cycle < start + 200_000) chip.Run(c.Cycle + 100);
        Assert.False(c.Sleeping);
        // Desde la cuenta de partida hasta 256: (256 − cuenta) tics de 15 625/32 ciclos.
        ulong expected = start + (ulong)((256 - count) * 15_625 / 32);
        Assert.InRange(c.Cycle, expected - 600, expected + 1_000);
    }

    /// <summary>
    /// Atajo cerrado: la TWI como esclava. Con TWAR = 8, TWEN y TWEA, el SLA+W del maestro se reconoce de forma asíncrona y despierta de
    /// Power-down (0x60); cada byte llega a TWDR cuando el programa borra TWINT (0x80) y la parada da 0xA0. Otra dirección: NACK.
    /// </summary>
    [Fact]
    public void La_TWI_esclava_reconoce_su_direccion_y_despierta_de_Power_down()
    {
        var chip = AvrChip.Atmega328P(new TraceHost());
        var c = chip.Core;
        c.LoadProgram(Sleep);
        c.WriteIo(0xBA, 8 << 1);                     // TWAR: dirección 8
        c.WriteIo(0xBC, 0x45);                       // TWCR: TWEA, TWEN, TWIE
        c.WriteIo(0x53, 0x05);                       // Power-down
        c.Step();
        Assert.False(chip.Twi.Address(9, false));
        Assert.True(chip.Twi.Address(8, false));
        chip.Run(c.Cycle + 100);
        Assert.False(c.Sleeping);
        Assert.Equal(0x60, c.ReadIo(0xB9) & 0xF8);
        // (Novena tanda: mientras TWINT está a 1 la esclava estira SCL y el byte espera.)
        Assert.Equal(-1, chip.Twi.Write(0x42));
        c.WriteIo(0xBC, 0xC5);                       // borra TWINT: el siguiente
        Assert.Equal(0, chip.Twi.Write(0x42));
        Assert.Equal(0x80, c.ReadIo(0xB9) & 0xF8);
        Assert.Equal(0x42, c.ReadIo(0xBB));
        c.WriteIo(0xBC, 0xC5);
        chip.Twi.StopCondition();
        Assert.Equal(0xA0, c.ReadIo(0xB9) & 0xF8);
        // Como transmisor: SLA+R (0xA8); el programa carga TWDR, borra TWINT y el maestro lo lee.
        c.WriteIo(0xBC, 0xC5);
        Assert.True(chip.Twi.Address(8, true));
        Assert.Equal(0xA8, c.ReadIo(0xB9) & 0xF8);
        c.WriteIo(0xBB, 0x5A);
        c.WriteIo(0xBC, 0xC5);
        Assert.Equal(0x5A, chip.Twi.Read(true));
    }

    /// <summary>
    /// Atajo cerrado, de punta a punta: el ejemplo «master_writer» de Wire en un Uno y «slave_receiver» en otro, unidos por A4/A5 con
    /// sus pull-ups: lo que el maestro manda a la dirección 8 sale por el monitor del esclavo.
    /// </summary>
    [AvrFact]
    public void Dos_Uno_por_I2C_maestro_y_esclavo()
    {
        const string master = """
            #include <Wire.h>
            byte x = 0;
            void setup() { Wire.begin(); }
            void loop() { Wire.beginTransmission(8); Wire.write("x is "); Wire.write(x); Wire.endTransmission(); x++; delay(50); }
            """;
        const string slave = """
            #include <Wire.h>
            void receiveEvent(int n) { while (Wire.available() > 1) Serial.print((char)Wire.read()); Serial.println((int)Wire.read()); }
            void setup() { Wire.begin(8); Wire.onReceive(receiveEvent); Serial.begin(115200); }
            void loop() { delay(100); }
            """;
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("U1", "Placa_Uno_R3"));
        c.Components.Add(new ComponentInstance("U2", "Placa_Uno_R3"));
        c.Components.Add(new ComponentInstance("R1", "Resistencia_10k", 4_700));
        c.Components.Add(new ComponentInstance("R2", "Resistencia_10k", 4_700));
        c.Connect(GuideStep.ParsePin("U1.GND"), GuideStep.ParsePin("U2.GND"));
        c.Connect(GuideStep.ParsePin("U1.A4"), GuideStep.ParsePin("U2.A4"));
        c.Connect(GuideStep.ParsePin("U1.A5"), GuideStep.ParsePin("U2.A5"));
        c.Connect(GuideStep.ParsePin("U1.5V"), GuideStep.ParsePin("R1.1"));
        c.Connect(GuideStep.ParsePin("R1.2"), GuideStep.ParsePin("U1.A4"));
        c.Connect(GuideStep.ParsePin("U1.5V"), GuideStep.ParsePin("R2.1"));
        c.Connect(GuideStep.ParsePin("R2.2"), GuideStep.ParsePin("U1.A5"));
        var host = new AvrHost().With("U1", AvrBench.Hex("WireMaestro", master)).With("U2", AvrBench.Hex("WireEsclavo", slave));
        using var live = new LiveSimulation(AvrCosimTests.Catalog.Value) { Micros = host };
        live.Set(c);
        var snap = live.Advance(0.5);
        output.WriteLine(string.Join(" | ", snap.Warnings.Select(w => w.Message)));
        string serial = live.Serial("U2");
        output.WriteLine(serial);
        Assert.Contains("x is 2", serial, StringComparison.Ordinal);
    }
}
