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
/// Octava revisión de lectura de F9 (Devin, `devin-ucrevf9h`, 23-nov) y estirar SCL entre micros: cada prueba se vio fallar antes del
/// arreglo.
/// </summary>
public sealed class AvrRevision9Tests(ITestOutputHelper output)
{
    private static PinRef Pin(string text) => GuideStep.ParsePin(text);

    // Dos Uno (o los que se pidan) unidos por A4/A5 y masa; con pull-ups de 4,7 kΩ a 5 V si se piden.
    private static Circuit.Circuit Unos(int count, bool pullUps = true)
    {
        var c = new Circuit.Circuit();
        for (int i = 1; i <= count; i++) c.Components.Add(new ComponentInstance($"U{i}", "Placa_Uno_R3"));
        for (int i = 2; i <= count; i++)
        {
            c.Connect(Pin("U1.GND"), Pin($"U{i}.GND"));
            c.Connect(Pin("U1.A4"), Pin($"U{i}.A4"));
            c.Connect(Pin("U1.A5"), Pin($"U{i}.A5"));
        }
        if (pullUps)
        {
            c.Components.Add(new ComponentInstance("R1", "Resistencia_10k", 4_700));
            c.Components.Add(new ComponentInstance("R2", "Resistencia_10k", 4_700));
            c.Connect(Pin("U1.5V"), Pin("R1.1"));
            c.Connect(Pin("R1.2"), Pin("U1.A4"));
            c.Connect(Pin("U1.5V"), Pin("R2.1"));
            c.Connect(Pin("R2.2"), Pin("U1.A5"));
        }
        return c;
    }

    private LiveSimulation Run(Circuit.Circuit c, AvrHost host, double seconds, Catalog.ComponentCatalog? catalog = null)
    {
        var live = new LiveSimulation(catalog ?? AvrCosimTests.Catalog.Value) { Micros = host };
        live.Set(c);
        var snap = live.Advance(seconds);
        output.WriteLine(string.Join(" | ", snap.Warnings.Select(w => w.Message)));
        return live;
    }

    /// <summary>
    /// Estirar SCL: los ejemplos «master_reader» y «slave_sender» de Wire. El esclavo carga TWDR en su onRequest (al atender 0xA8) y el
    /// maestro espera con SCL bajo: lee «hello » entero, primer byte incluido.
    /// </summary>
    [AvrFact]
    public void Dos_Uno_master_reader_y_slave_sender()
    {
        const string master = """
            #include <Wire.h>
            void setup() { Wire.begin(); Serial.begin(115200); }
            void loop() { Wire.requestFrom(8, 6); while (Wire.available()) Serial.print((char)Wire.read()); Serial.println(); delay(50); }
            """;
        const string slave = """
            #include <Wire.h>
            void requestEvent() { Wire.write("hello "); }
            void setup() { Wire.begin(8); Wire.onRequest(requestEvent); }
            void loop() { delay(100); }
            """;
        var host = new AvrHost().With("U1", AvrBench.Hex("WireLector", master)).With("U2", AvrBench.Hex("WireEmisor", slave));
        using var live = Run(Unos(2), host, 0.4);
        string serial = live.Serial("U1");
        output.WriteLine(serial);
        Assert.Contains("hello \r\nhello ", serial, StringComparison.Ordinal);
    }

    /// <summary>
    /// 1 (media): un reinicio (repeated START) entre micros no cerraba la recepción del esclavo: sin 0xA0, el onReceive de Wire no
    /// llegaba. Escribir un registro y leerlo con endTransmission(false).
    /// </summary>
    [AvrFact]
    public void El_reinicio_cierra_la_recepcion_del_esclavo()
    {
        const string master = """
            #include <Wire.h>
            void setup() { Wire.begin(); Serial.begin(115200); }
            void loop() { Wire.beginTransmission(8); Wire.write(0x42); Wire.endTransmission(false); Wire.requestFrom(8, 1); Serial.println(Wire.read()); delay(50); }
            """;
        const string slave = """
            #include <Wire.h>
            volatile byte reg = 0;
            void receiveEvent(int n) { reg = Wire.read(); Serial.print("rx "); Serial.println(reg); }
            void requestEvent() { Wire.write(reg + 1); }
            void setup() { Wire.begin(8); Wire.onReceive(receiveEvent); Wire.onRequest(requestEvent); Serial.begin(115200); }
            void loop() { }
            """;
        var host = new AvrHost().With("U1", AvrBench.Hex("WireReinicioM", master)).With("U2", AvrBench.Hex("WireReinicioE", slave));
        using var live = Run(Unos(2), host, 0.4);
        output.WriteLine(live.Serial("U1"));
        output.WriteLine(live.Serial("U2"));
        Assert.Contains("rx 66", live.Serial("U2"), StringComparison.Ordinal);
        Assert.Contains("67", live.Serial("U1"), StringComparison.Ordinal);
    }

    private const string Writer = """
        #include <Wire.h>
        void setup() { Wire.begin(); Serial.begin(115200); }
        void loop() { Wire.beginTransmission(8); Wire.write(7); Serial.println(Wire.endTransmission()); delay(50); }
        """;

    private const string Receiver = """
        #include <Wire.h>
        void receiveEvent(int n) { Serial.print("rx "); Serial.println(Wire.read()); }
        void setup() { Wire.begin(8); Wire.onReceive(receiveEvent); Serial.begin(115200); }
        void loop() { }
        """;

    /// <summary>
    /// 2 (media): sin pull-ups el micro esclavo contestaba igual; la comprobación eléctrica del bus vale también para él. Wire enciende
    /// los pull-ups internos de SDA y SCL (con dos Uno juntos el bus funciona a 100 kHz, y así lo da también la simulación): aquí los
    /// dos programas los apagan, como cuando se cuelga un módulo de 3,3 V, y sin resistencias externas el bus no sube.
    /// </summary>
    [AvrFact]
    public void Sin_pull_ups_el_micro_esclavo_no_contesta_y_avisa()
    {
        const string off = "digitalWrite(SDA, LOW); digitalWrite(SCL, LOW); ";
        string writer = Writer.Replace("Wire.begin(); ", "Wire.begin(); " + off, StringComparison.Ordinal);
        string receiver = Receiver.Replace("Wire.begin(8); ", "Wire.begin(8); " + off, StringComparison.Ordinal);
        Assert.NotEqual(Writer, writer);
        Assert.NotEqual(Receiver, receiver);
        var host = new AvrHost().With("U1", AvrBench.Hex("WireEscritorSinPu", writer)).With("U2", AvrBench.Hex("WireReceptorSinPu", receiver));
        using var live = Run(Unos(2, pullUps: false), host, 0.3);
        Assert.DoesNotContain("rx 7", live.Serial("U2"), StringComparison.Ordinal);
        Assert.Contains(live.Snapshot!.Warnings, w => w.Message.Contains("pull-up", StringComparison.Ordinal));
    }

    /// <summary>2 (media): un micro y un sensor con la misma dirección (0x38) no daban aviso de dirección repetida.</summary>
    [AvrFact]
    public void Un_micro_y_un_sensor_con_la_misma_direccion_avisan()
    {
        const string writer38 = """
            #include <Wire.h>
            void setup() { Wire.begin(); }
            void loop() { Wire.beginTransmission(0x38); Wire.write(7); Wire.endTransmission(); delay(50); }
            """;
        const string slave38 = """
            #include <Wire.h>
            void setup() { Wire.begin(0x38); }
            void loop() { }
            """;
        var c = Unos(2);
        c.Components.Add(new ComponentInstance("U3", "AHT20_BMP280"));
        c.Connect(Pin("U1.3V3"), Pin("U3.VDD"));
        c.Connect(Pin("U1.GND"), Pin("U3.GND"));
        c.Connect(Pin("U1.A4"), Pin("U3.SDA"));
        c.Connect(Pin("U1.A5"), Pin("U3.SCL"));
        var host = new AvrHost().With("U1", AvrBench.Hex("Wire38M", writer38)).With("U2", AvrBench.Hex("Wire38E", slave38));
        using var live = Run(c, host, 0.3);
        Assert.Contains(live.Snapshot!.Warnings, w => w.Message.Contains("0x38", StringComparison.Ordinal) && w.Message.Contains("U2", StringComparison.Ordinal));
    }

    /// <summary>6 (baja): la llamada general (dirección 0, TWGCE) llegaba a un solo micro; la reciben todos los que la tienen.</summary>
    [AvrFact]
    public void La_llamada_general_llega_a_todos_los_micros()
    {
        const string broadcaster = """
            #include <Wire.h>
            void setup() { Wire.begin(); }
            void loop() { Wire.beginTransmission(0); Wire.write(5); Wire.endTransmission(); delay(50); }
            """;
        const string listener = """
            #include <Wire.h>
            void receiveEvent(int n) { Serial.print("gc "); Serial.println(Wire.read()); }
            void setup() { Wire.begin(9); TWAR |= 1; Wire.onReceive(receiveEvent); Serial.begin(115200); }
            void loop() { }
            """;
        var host = new AvrHost().With("U1", AvrBench.Hex("WireGc", broadcaster)).With("U2", AvrBench.Hex("WireGcE", listener)).With("U3", AvrBench.Hex("WireGcE", listener));
        using var live = Run(Unos(3), host, 0.3);
        Assert.Contains("gc 5", live.Serial("U2"), StringComparison.Ordinal);
        Assert.Contains("gc 5", live.Serial("U3"), StringComparison.Ordinal);
    }

    /// <summary>
    /// 5 (baja): la esclava transmisora daba 0xB8 también en el último byte. La hoja (Slave Transmitter Mode): el byte que el maestro
    /// NACKea da 0xC0, uno con ACK 0xB8; y estira SCL mientras su TWINT esté a 1 (Read = −1).
    /// </summary>
    [Fact]
    public void La_esclava_transmisora_da_C0_en_el_ultimo_byte_y_estira_SCL()
    {
        var chip = AvrChip.Atmega328P(new TraceHost());
        var c = chip.Core;
        c.LoadProgram([0xFF, 0xCF]);
        c.WriteIo(0xBA, 8 << 1);
        c.WriteIo(0xBC, 0x44);                       // TWEA, TWEN
        Assert.True(chip.Twi.Address(8, true));
        Assert.Equal(0xA8, c.ReadIo(0xB9) & 0xF8);
        Assert.Equal(-1, chip.Twi.Read(true));       // TWINT a 1: el esclavo estira SCL
        c.WriteIo(0xBB, 0x11);
        c.WriteIo(0xBC, 0xC4);
        Assert.Equal(0x11, chip.Twi.Read(true));
        Assert.Equal(0xB8, c.ReadIo(0xB9) & 0xF8);
        c.WriteIo(0xBB, 0x22);
        c.WriteIo(0xBC, 0xC4);
        Assert.Equal(0x22, chip.Twi.Read(false));    // el último, con NACK
        Assert.Equal(0xC0, c.ReadIo(0xB9) & 0xF8);
        c.WriteIo(0xBC, 0xC4);
        chip.Twi.StopCondition();
        Assert.Equal(0, c.ReadIo(0xBC) & 0x80);      // tras 0xC0 no queda nada que atender
    }

    /// <summary>9 y 10 (bajas): TWSTO como esclava vuelve a «no direccionada» (hoja: «can be used to recover from an error condition»); escribir TWDR con TWINT a 0 da TWWC.</summary>
    [Fact]
    public void TWSTO_recupera_la_esclava_y_TWDR_con_TWINT_a_0_da_TWWC()
    {
        var chip = AvrChip.Atmega328P(new TraceHost());
        var c = chip.Core;
        c.LoadProgram([0xFF, 0xCF]);
        c.WriteIo(0xBA, 8 << 1);
        c.WriteIo(0xBC, 0x44);
        Assert.True(chip.Twi.Address(8, false));
        c.WriteIo(0xBC, 0xC4);                       // atiende 0x60
        c.WriteIo(0xBB, 0x55);                       // TWINT a 0, direccionada: colisión
        Assert.Equal(0x08, c.ReadIo(0xBC) & 0x08);
        c.WriteIo(0xBC, 0xD4);                       // TWINT, TWEA, TWSTO, TWEN: recuperarse
        Assert.Equal(0, c.ReadIo(0xBC) & 0x10);      // TWSTO baja solo
        Assert.Equal(0xF8, c.ReadIo(0xB9) & 0xF8);
        Assert.Equal(1, chip.Twi.Write(0x01));       // ya no está direccionada: NACK
    }

    /// <summary>4 (baja): lo escrito con el periférico parado (gdb dormido) no se veía en el registro hasta volver el reloj.</summary>
    [Fact]
    public void Lo_escrito_parado_se_ve_en_el_registro()
    {
        var chip = AvrChip.Atmega328P(new TraceHost());
        var c = chip.Core;
        c.LoadProgram([0xFF, 0xCF]);
        c.WriteIo(0xC1, 0x08);                       // TXEN0
        chip.Twi.Freeze();
        chip.Usarts[0].Freeze();
        c.WriteIo(0xBC, 0x24);                       // TWSTA, TWEN
        Assert.Equal(0x24, c.ReadIo(0xBC) & 0x24);
        c.WriteIo(0xC6, (byte)'A');
        Assert.Equal(0, c.ReadIo(0xC0) & 0x20);      // UDRE0 a 0: el byte está en el búfer
    }

    /// <summary>
    /// 3 (media): con RESET bajo, una entrada encolada se aplicaba de golpe al soltarlo y, en el 2560, INT0–3 (asíncronos) registraban
    /// flancos durante el reset. En reset el pin sigue al mundo en su ciclo, sin banderas.
    /// </summary>
    [Fact]
    public void Con_RESET_bajo_las_entradas_siguen_su_ciclo_sin_banderas()
    {
        var chip = AvrChip.Atmega2560(new TraceHost());
        var c = chip.Core;
        c.LoadProgram([0xFF, 0xCF]);
        chip.SetResetPin(false);
        c.WriteIo(0x69, 0x02);                       // gdb: INT0 por flanco de bajada
        c.WriteIo(0x3D, 0x01);
        chip.Ports.Input(c.Cycle, 21, true);         // D21 = PD0 = INT0
        chip.Ports.Input(c.Cycle, 21, false);
        Assert.Equal(0, c.ReadIo(0x3C) & 0x01);
        chip.Ports.Input(c.Cycle + 500, 21, true);   // encolada, dentro del reset
        chip.Run(c.Cycle + 1_000);
        Assert.Equal(0x01, c.ReadIo(0x29) & 0x01);   // PIND0 ya en alto
        Assert.Equal(0, c.ReadIo(0x3C) & 0x01);
    }

    /// <summary>7 (baja): los bits de ocupado de ASSR corrían a tiempo de CPU; con el Timer2 parado (Power-down) no caducan.</summary>
    [Fact]
    public void El_ocupado_de_ASSR_no_caduca_con_el_Timer2_parado()
    {
        var chip = AvrChip.Atmega328P(new TraceHost());
        var c = chip.Core;
        c.LoadProgram([0xFF, 0xCF]);
        c.WriteIo(0xB6, 0x20);
        chip.Run(c.Cycle + 2_000);
        c.WriteIo(0xB2, 0x10);                       // TCNT2: TCN2UB a 1
        chip.Timer2.Freeze();
        chip.Run(c.Cycle + 5_000);
        Assert.Equal(0x10, c.ReadIo(0xB6) & 0x10);
        chip.Timer2.Thaw();
        chip.Run(c.Cycle + 2_000);
        Assert.Equal(0, c.ReadIo(0xB6) & 0x10);
    }

    /// <summary>
    /// 8 (baja): TSM no es de ASSR (en el 328P su bit 7 está reservado) sino de GTCCR, que no estaba: TSM con PSRSYNC para el
    /// preescalador de los temporizadores 0 y 1 hasta que TSM vuelve a 0 (hoja, «General Timer/Counter Control Register»).
    /// </summary>
    [Fact]
    public void GTCCR_con_TSM_para_el_preescalador()
    {
        var chip = AvrChip.Atmega328P(new TraceHost());
        var c = chip.Core;
        c.LoadProgram([0xFF, 0xCF]);
        c.WriteIo(0x45, 0x02);                       // Timer0 /8
        c.WriteIo(0x43, 0x81);                       // GTCCR: TSM, PSRSYNC
        int start = chip.Timer0.Count;
        chip.Run(c.Cycle + 1_000);
        Assert.Equal(start, chip.Timer0.Count);
        Assert.Equal(0x81, c.ReadIo(0x43));
        c.WriteIo(0x43, 0x00);                       // TSM a 0: PSRSYNC baja y cuentan
        Assert.Equal(0, c.ReadIo(0x43));
        chip.Run(c.Cycle + 800);
        Assert.Equal(start + 100, chip.Timer0.Count);
    }
}
