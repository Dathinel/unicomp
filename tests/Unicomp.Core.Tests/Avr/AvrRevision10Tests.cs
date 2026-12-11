// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Net.Sockets;
using Unicomp.Core.Avr;
using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;
using Unicomp.Core.Simulation;

namespace Unicomp.Core.Tests.Avr;

/// <summary>Revisión F9 del 23-nov: regresiones contra las hojas 7810D y 2549Q de Microchip.</summary>
public sealed class AvrRevision10Tests
{
    private static AvrChip Chip(bool mega = false, TraceHost? host = null)
    {
        var chip = mega ? AvrChip.Atmega2560(host ?? new TraceHost()) : AvrChip.Atmega328P(host ?? new TraceHost());
        chip.Core.LoadProgram([0xFF, 0xCF]);
        return chip;
    }

    private static Circuit.Circuit Pair()
    {
        var circuit = new Circuit.Circuit();
        foreach (string id in new[] { "U1", "U2" }) circuit.Components.Add(new ComponentInstance(id, "Placa_Uno_R3"));
        void Connect(string a, string b) => circuit.Connect(GuideStep.ParsePin(a), GuideStep.ParsePin(b));
        Connect("U1.GND", "U2.GND");
        foreach (string pin in new[] { "A4", "A5" })
        {
            Connect($"U1.{pin}", $"U2.{pin}");
            circuit.Components.Add(new ComponentInstance(pin, "Resistencia_10k", 4_700));
            Connect($"{pin}.1", "U1.5V");
            Connect($"{pin}.2", $"U1.{pin}");
        }
        return circuit;
    }

    // 1: el sello de la dirección debe llegar al esclavo, también con el orden de micros invertido.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TWI_no_interrumpe_antes_del_sello_del_maestro(bool reverse)
    {
        string hex = File.ReadAllText(AvrRevision3Tests.HexOf(0xCFFF));
        var host = new AvrHost().With("U1", hex).With("U2", hex);
        using var live = new LiveSimulation(AvrCosimTests.Catalog.Value) { Micros = host };
        live.Set(Pair());
        live.Advance(0.001);
        string master = reverse ? "U2" : "U1", slave = reverse ? "U1" : "U2";
        var chip = host.Opened.Single(m => m.Reference == slave).Chip;
        foreach (var m in host.Opened) m.Chip.Core.WriteIo(AvrTwi.Twcr, 0x44);
        chip.Core.WriteIo(AvrTwi.Twar, 16);
        live.Advance(0.001);
        var c = chip.Core;
        var program = new byte[102];
        program[0] = 0xFF; program[1] = 0xCF; // RJMP .
        program[96] = 0x2D; program[97] = 0x9A; // vector TWI: SBI PORTB,5
        program[98] = 0xFF; program[99] = 0xCF;
        c.LoadProgram(program);
        c.WriteIo(0x24, 0x20);
        c.WriteIo(AvrTwi.Twcr, 0x45);
        c.Sreg = AvrCore.FlagI;
        ulong at = c.Cycle + 12_800;
        Assert.Equal(I2cBus.StretchWrite, live.Bus(master)!.Event(chip.Twi.TimeOriginNs + AvrChip.CyclesToNs(at), 8u << 8 | 1u << 16, 0));
        Assert.False(c.IrqPending(AvrChip.VTwi));
        chip.Run(at - 10);
        Assert.False(chip.Ports.Level(13));
        chip.Run(at + 2);
        Assert.Equal(0u, live.Bus(master)!.Event(chip.Twi.TimeOriginNs + AvrChip.CyclesToNs(at + 2), 8u << 8 | 1u << 16, 0));
        chip.Run(at + 20);
        Assert.True(chip.Ports.Level(13));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void El_coordinador_no_adelanta_el_GPIO_de_la_ISR_TWI(bool reverse)
    {
        string hex = File.ReadAllText(AvrRevision3Tests.HexOf(0xCFFF));
        var host = new AvrHost().With("U1", hex).With("U2", hex);
        using var live = new LiveSimulation(AvrCosimTests.Catalog.Value) { Micros = host };
        live.Set(Pair()); live.Advance(0.001);
        var master = host.Opened.Single(m => m.Reference == (reverse ? "U2" : "U1")).Chip;
        var slave = host.Opened.Single(m => m.Reference == (reverse ? "U1" : "U2")).Chip;
        master.Core.WriteIo(AvrTwi.Twcr, 0x44);
        slave.Core.WriteIo(AvrTwi.Twar, 16); slave.Core.WriteIo(AvrTwi.Twcr, 0x45);
        live.Advance(0.001); // El circuito ya recibió los pines del bus.
        var words = Enumerable.Repeat((ushort)0, 12_000).ToList();
        words.AddRange([0xEA04, 0x9300, 0x00BC, // LDI r16,A4; STS TWCR,r16: START
            0x9110, 0x00BC, 0xFF17, 0xCFFC,  // LDS r17,TWCR; SBRS r17,7; RJMP al LDS
            0xE100, 0x9300, 0x00BB,          // SLA+W = 0x10
            0xE804, 0x9A2C, 0x9300, 0x00BC, 0xCFFF]); // marcador PB4; TWINT=1; espera
        master.Core.LoadProgram([.. words.SelectMany(w => new[] { (byte)w, (byte)(w >> 8) })]);
        master.Core.Pc = 0; master.Core.WriteIo(0x24, 0x10);
        var isr = new ushort[51]; isr[0] = 0xCFFF; isr[48] = 0x9A2D; isr[49] = 0xCFFF;
        slave.Core.LoadProgram([.. isr.SelectMany(w => new[] { (byte)w, (byte)(w >> 8) })]);
        slave.Core.Pc = 0; slave.Core.WriteIo(0x24, 0x20); slave.Core.Sreg = AvrCore.FlagI;
        ulong? request = null, response = null;
        master.Ports.OutputChanged += (at, gpio, high) => { if (gpio == 12 && high) request ??= at; };
        slave.Ports.OutputChanged += (at, gpio, high) => { if (gpio == 13 && high) response ??= at; };
        live.Advance(0.003);
        Assert.All(host.Opened, m => Assert.Null(m.Fault));
        Assert.NotNull(request); Assert.NotNull(response);
        // El marcador precede en dos ciclos a la petición; la ISR solo puede ocurrir después, con hasta un cuanto de espera.
        Assert.InRange(response.Value, request.Value + 2, request.Value + 16_020);
    }

    // 2: PB7 es compartido por OC0A y OC1C (2549Q, Output Compare Modulator).
    [Fact]
    public void Configurar_Timer1_no_desconecta_OC0A_de_la_Mega()
    {
        var chip = Chip(mega: true);
        var c = chip.Core;
        c.WriteIo(0x24, 0x80);
        c.WriteIo(0x44, 0x83); c.WriteIo(0x47, 127); c.WriteIo(0x45, 3);
        chip.Run(20_000);
        Assert.Equal(PinMode.PeripheralOutput, chip.Ports.Emitted(13)!.Value.Mode);
        c.WriteIo(0x81, 1);
        Assert.Equal(PinMode.PeripheralOutput, chip.Ports.Emitted(13)!.Value.Mode);
    }

    // 3: la salida deja de ser una media PWM al pararse clkI/O, y vuelve al despertar.
    [Theory]
    [InlineData(17_000ul, true)]
    [InlineData(26_000ul, false)]
    public void Power_down_retira_PWM_y_conserva_el_nivel_de_su_fase(ulong at, bool high)
    {
        var host = new TraceHost();
        var chip = Chip(host: host);
        var c = chip.Core;
        c.WriteIo(0x2A, 0x40);
        c.WriteIo(0x44, 0x83); c.WriteIo(0x47, 127); c.WriteIo(0x45, 3);
        chip.Run(at);
        c.LoadProgram([0x88, 0x95, 0xFF, 0xCF]); c.Pc = 0; c.WriteIo(0x53, 5); c.Step();
        Assert.True(c.Sleeping);
        Assert.False(host.Pwms.Last(p => p.Pwm.Gpio == 6).Pwm.Active);
        Assert.Equal(PinMode.GpioOutput, chip.Ports.Emitted(6)!.Value.Mode);
        Assert.Equal(high, chip.Ports.Level(6));
        var sim = new Simulator(4);
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        var pins = sim.Add(new McuPins(0, 1, 3, [2], [6], family: McuFamily.Avr));
        pins.SetState(0, chip.Ports.Emitted(6)!.Value);
        var pwm = host.Pwms.Last(p => p.Pwm.Gpio == 6).Pwm;
        pins.SetPwm(0, pwm.Active ? pwm.Duty : null);
        sim.Step(1e-4);
        Assert.InRange(sim.Voltage(2), high ? 4.99 : -0.001, high ? 5.001 : 0.001);
        int count = chip.Timer0.Count;
        chip.Run(c.Cycle + 10_000);
        Assert.Equal(count, chip.Timer0.Count);
        c.SetIrq(AvrChip.VPcint0, true);
        chip.Run(c.Cycle + 2);
        Assert.True(host.Pwms.Last(p => p.Pwm.Gpio == 6).Pwm.Active);
    }

    // 4: OCR no usa TEMP para sus lecturas (7810D, 15.3).
    [Theory]
    [InlineData(0x88)]
    [InlineData(0x8A)]
    [InlineData(0x8C)]
    public void Leer_OCR_no_modifica_TEMP_y_su_alto_es_independiente(int low)
    {
        var chip = Chip(mega: true);
        var c = chip.Core;
        c.WriteIo(low + 1, 0x12); c.WriteIo(low, 0x34);
        c.WriteIo(0x85, 0xAB);
        Assert.Equal(0x34, c.ReadIo(low));
        c.WriteIo(0x84, 0xCD);
        Assert.Equal(0xABCD, chip.Timer1.Count);
        c.ReadIo(0x84);
        Assert.Equal(0x12, c.ReadIo(low + 1));
    }

    // 5: el paquete RSP real debe preservar la escritura alta pendiente.
    [Fact]
    public void Gdb_lee_TCNT_sin_corromper_TEMP()
    {
        using var mcu = new AvrMcu("U1", new AvrMcuOptions(AvrRevision3Tests.HexOf(0xCFFF)) { Debug = true });
        var c = mcu.Chip.Core;
        c.WriteIo(0x85, 0x12);
        using var client = new TcpClient("127.0.0.1", mcu.GdbPort) { ReceiveTimeout = 10_000 };
        Assert.Equal("0000", AvrRevision3Tests.Ask(client.GetStream(), "m800084,2"));
        c.WriteIo(0x84, 0x34);
        Assert.Equal(0x1234, mcu.Chip.Timer1.Count);
    }

    // 6: selección latcheada al iniciar, para MUX, REFS y MUX5.
    [Theory]
    [InlineData(false, 0x41, 0, 512)]
    [InlineData(false, 0xC0, 0, 465)]
    [InlineData(true, 0x40, 8, 512)]
    public void ADC_conserva_la_seleccion_de_la_conversion_en_curso(bool mega, byte admux, byte adcsrb, int next)
    {
        var chip = Chip(mega, new TraceHost { AnalogSource = (ch, _) => ch == 0 ? 0.5 : 2.5 });
        var c = chip.Core;
        c.WriteIo(AvrAdc.Admux, 0x40); c.WriteIo(AvrAdc.Adcsra, 0xC7);
        chip.Run(256);
        c.WriteIo(AvrAdc.Admux, admux); c.WriteIo(AvrAdc.Adcsrb, adcsrb);
        chip.Run(3_202);
        Assert.Equal(102, c.ReadIo(AvrAdc.Adcl) | c.ReadIo(AvrAdc.Adch) << 8);
        c.WriteIo(AvrAdc.Adcsra, 0xC7); chip.Run(c.Cycle + 1_666);
        Assert.Equal(next, c.ReadIo(AvrAdc.Adcl) | c.ReadIo(AvrAdc.Adch) << 8);
    }

    // 7: dos entradas de FIFO y el registro de desplazamiento; DOR solo con otro START.
    [Fact]
    public void USART_conserva_el_tercer_byte_hasta_otro_arranque()
    {
        var chip = Chip(); var c = chip.Core;
        c.WriteIo(0xC1, 0x10);
        chip.Usart0.Receive(0, "ABC"u8); chip.Run(500);
        Assert.Equal(0, chip.Usart0.Dropped);
        Assert.Equal(0, c.ReadIo(0xC0) & 8);
        Assert.Equal((byte)'A', c.ReadIo(0xC6));
        Assert.Equal((byte)'B', c.ReadIo(0xC6));
        Assert.Equal((byte)'C', c.ReadIo(0xC6));
        Assert.Equal(0, c.ReadIo(0xC0) & 0x80);
    }

    [Fact]
    public void USART_DOR_aparece_en_el_arranque_siguiente_y_conserva_el_ultimo_byte()
    {
        var chip = Chip(); var c = chip.Core;
        c.WriteIo(0xC1, 0x10);
        chip.Usart0.Receive(0, "ABC"u8); chip.Run(500);
        chip.Usart0.Receive(1_000, "D"u8); chip.Run(998);
        Assert.Equal(0, chip.Usart0.Dropped);
        Assert.Equal(0, c.ReadIo(0xC0) & 8);
        chip.Run(1_002);
        Assert.Equal(1, chip.Usart0.Dropped);
        Assert.Equal(8, c.ReadIo(0xC0) & 8);
        chip.Run(1_200);
        Assert.Equal((byte)'A', c.ReadIo(0xC6));
        Assert.Equal((byte)'B', c.ReadIo(0xC6));
        Assert.Equal((byte)'D', c.ReadIo(0xC6));
    }

    // 8: bits no transmitidos a cero, tanto TX como RX.
    [Theory]
    [InlineData(5, false)] [InlineData(6, false)] [InlineData(7, false)]
    [InlineData(5, true)] [InlineData(6, true)] [InlineData(7, true)]
    public void USART_limita_el_dato_a_los_bits_de_trama(int bits, bool receive)
    {
        var host = new TraceHost(); var chip = Chip(host: host); var c = chip.Core;
        c.WriteIo(0xC2, (byte)((bits - 5) << 1)); c.WriteIo(0xC1, 0x18);
        byte expected = (byte)((1 << bits) - 1);
        if (receive)
        {
            chip.Usart0.Receive(0, [0xFF]); chip.Run(200);
            Assert.Equal(expected, c.ReadIo(0xC6));
        }
        else { c.WriteIo(0xC6, 0xFF); Assert.Equal(expected, Assert.Single(host.Uart).Value); }
    }

    // 9: RESET no corta el oscilador de programación de EEPROM.
    [Fact]
    public void EEPROM_acaba_mientras_RESET_sigue_bajo()
    {
        var chip = Chip(); var c = chip.Core;
        c.WriteIo(AvrEeprom.Eedr, 0x5A); c.WriteIo(AvrEeprom.Eecr, 4); c.WriteIo(AvrEeprom.Eecr, 2);
        chip.Run(16_000); chip.SetResetPin(false); chip.Run(80_000);
        Assert.Equal(0x5A, c.Eeprom[0]);
        Assert.Equal(0, c.ReadIo(AvrEeprom.Eecr) & 2);
        chip.SetResetPin(true); Assert.Equal(0x5A, c.Eeprom[0]);
    }

    // 10: causa acumulada, con borrado escribiendo cero; un uno no fabrica causas.
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void MCUSR_informa_encendido_y_RESET_y_solo_se_borra(bool mega)
    {
        var chip = Chip(mega); var c = chip.Core;
        Assert.Equal(1, c.ReadIo(0x54));
        c.WriteIo(0x54, 0xFF); Assert.Equal(1, c.ReadIo(0x54));
        chip.SetResetPin(false); chip.Run(100); chip.SetResetPin(true);
        Assert.Equal(3, c.ReadIo(0x54));
        c.WriteIo(0x54, 0xFE); Assert.Equal(2, c.ReadIo(0x54));
        c.WriteIo(0x54, 0); Assert.Equal(0, c.ReadIo(0x54));
    }

    [Fact]
    public void MCUSR_distingue_la_caida_de_alimentacion_del_boton()
    {
        using var mcu = new AvrMcu("U1", new AvrMcuOptions(AvrRevision3Tests.HexOf(0xCFFF)));
        var c = mcu.Chip.Core;
        c.WriteIo(0x54, 0);
        // La causa viaja con el flanco: no se infiere de una pista analógica interpolada en otro instante.
        Assert.True(((IMcuEngine)mcu).PostResetLevel(0, false, brownout: true));
        Assert.Equal(4, c.ReadIo(0x54));
        Assert.True(mcu.PostResetLevel(0, true, brownout: false));
        Assert.Equal(4, c.ReadIo(0x54));
        Assert.True(mcu.PostResetLevel(0, false, brownout: false));
        Assert.Equal(6, c.ReadIo(0x54));
    }

    [Theory]
    [InlineData(100ul)] [InlineData(20_000ul)]
    public void RESET_no_reinicia_el_plazo_de_EEPROM(ulong held)
    {
        var chip = Chip(); var c = chip.Core;
        c.WriteIo(AvrEeprom.Eedr, 0x5A); c.WriteIo(AvrEeprom.Eecr, 4); c.WriteIo(AvrEeprom.Eecr, 2);
        ulong due = chip.Eeprom.Next;
        chip.Run(1_000); chip.SetResetPin(false); chip.Run(c.Cycle + held); chip.SetResetPin(true);
        Assert.Equal(due, chip.Eeprom.Next);
        Assert.Equal(2, c.ReadIo(AvrEeprom.Eecr) & 2);
        chip.Run(due + 2);
        Assert.Equal(0x5A, c.Eeprom[0]);
        Assert.Equal(1, chip.Eeprom.Writes);
    }

    // 11: los dos flancos TOSC transfieren el valor, además de bajar busy.
    [Fact]
    public void ASSR_difiere_TCNT2_hasta_el_segundo_flanco()
    {
        var chip = Chip(); var c = chip.Core;
        c.WriteIo(0xB6, 0x20); c.WriteIo(0xB1, 1); chip.Run(2_000);
        int before = chip.Timer2.Count;
        c.WriteIo(0xB2, 255);
        Assert.Equal(0x10, c.ReadIo(0xB6) & 0x10);
        Assert.Equal(before, c.ReadIo(0xB2));
        chip.Run(2_442); // segundo flanco TOSC después de 2000 aún no llega (2930).
        Assert.Equal(before + 1, c.ReadIo(0xB2));
        Assert.Equal(0, c.ReadIo(0x37) & 1);
        chip.Run(2_930);
        Assert.Equal(0, c.ReadIo(0xB6) & 0x10);
        Assert.Equal(255, c.ReadIo(0xB2));
    }

    [Theory]
    [InlineData(0xB0, 1, 0x80)] [InlineData(0xB1, 0, 1)]
    [InlineData(0xB2, 4, 17)] [InlineData(0xB3, 3, 25)] [InlineData(0xB4, 2, 33)]
    public void ASSR_congela_tambien_la_transferencia_pendiente(int register, int bit, byte value)
    {
        var chip = Chip(); var c = chip.Core;
        c.WriteIo(0xB6, 0x20);
        c.WriteIo(register, value);
        chip.Timer2.Freeze(); chip.Run(5_000);
        Assert.Equal(0, c.ReadIo(register));
        Assert.NotEqual(0, c.ReadIo(0xB6) & (1 << bit));
        chip.Timer2.Thaw(); chip.Run(6_000);
        Assert.Equal(value, c.ReadIo(register));
        Assert.Equal(0, c.ReadIo(0xB6) & 31);
    }

    [Fact]
    public void TWI_dormida_respeta_los_sellos_de_direccion_dato_y_STOP()
    {
        var chip = Chip(); var c = chip.Core;
        chip.Twi.TimeOriginNs = 1_000_000;
        c.LoadProgram([0x88, 0x95, 0xFF, 0xCF]);
        c.WriteIo(AvrTwi.Twar, 16); c.WriteIo(AvrTwi.Twcr, 0x45); c.WriteIo(0x53, 5); c.Step();
        chip.Twi.At(2_000_000); Assert.True(chip.Twi.Address(8, false));
        chip.Run(15_999); Assert.True(c.Sleeping); Assert.Equal(0, c.ReadIo(AvrTwi.Twcr) & 0x80);
        chip.Run(16_010); Assert.False(c.Sleeping); Assert.Equal(0x60, c.ReadIo(AvrTwi.Twsr) & 0xF8);
        c.WriteIo(AvrTwi.Twcr, 0xC5);
        chip.Twi.At(3_000_000); Assert.Equal(0, chip.Twi.Write(0x42));
        Assert.Equal(0xFF, c.ReadIo(AvrTwi.Twdr));
        chip.Run(32_010); Assert.Equal(0x42, c.ReadIo(AvrTwi.Twdr));
        c.WriteIo(AvrTwi.Twcr, 0xC5);
        chip.Twi.At(4_000_000); chip.Twi.StopCondition();
        Assert.Equal(0, c.ReadIo(AvrTwi.Twcr) & 0x80);
        chip.Run(48_010); Assert.Equal(0xA0, c.ReadIo(AvrTwi.Twsr) & 0xF8);
    }

    // 12: RAMPZ1:0 implementados, también al incrementar ELPM.
    [Fact]
    public void ELPM_al_final_de_flash_vuelve_a_cero()
    {
        var chip = Chip(mega: true); var c = chip.Core;
        c.LoadProgram([0x5A, 0x00, 0x07, 0x91, 0x16, 0x91]); // ELPM r16,Z+; ELPM r17,Z
        c.Pc = 1; c.WriteIo(0x5B, 3); c.Data[30] = c.Data[31] = 255;
        c.Step(); Assert.Equal(0, c.ReadIo(0x5B));
        c.Step(); Assert.Equal(0x5A, c.Data[17]);
        c.WriteIo(0x5B, 255); Assert.Equal(3, c.ReadIo(0x5B));
    }

    // 13: WCOL no depende de SPIF para su secuencia de borrado.
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void SPI_conserva_WCOL_hasta_SPSR_y_SPDR(bool acknowledge)
    {
        var chip = Chip(); var c = chip.Core;
        c.WriteIo(0x24, 4); c.WriteIo(0x25, 4); c.WriteIo(AvrSpi.Spcr, 0x50);
        c.WriteIo(AvrSpi.Spdr, 1); c.WriteIo(AvrSpi.Spdr, 2);
        Assert.Equal(0x40, c.ReadIo(AvrSpi.Spsr) & 0xC0);
        if (acknowledge) { c.ReadIo(AvrSpi.Spdr); Assert.Equal(0, c.ReadIo(AvrSpi.Spsr) & 0x40); }
        else { chip.Run(32); Assert.Equal(0xC0, c.ReadIo(AvrSpi.Spsr) & 0xC0); }
    }

    // 14: TWDR con TWINT alto limpia TWWC en modo esclavo.
    [Fact]
    public void TWI_una_escritura_valida_limpia_TWWC()
    {
        var chip = Chip(); var c = chip.Core;
        c.WriteIo(AvrTwi.Twar, 16); c.WriteIo(AvrTwi.Twcr, 0x44);
        Assert.True(chip.Twi.Address(8, false)); c.WriteIo(AvrTwi.Twcr, 0xC4);
        c.WriteIo(AvrTwi.Twdr, 0x55); Assert.Equal(8, c.ReadIo(AvrTwi.Twcr) & 8);
        Assert.Equal(0, chip.Twi.Write(0x11)); c.WriteIo(AvrTwi.Twdr, 0x22);
        Assert.Equal(0, c.ReadIo(AvrTwi.Twcr) & 8); Assert.Equal(0x22, c.ReadIo(AvrTwi.Twdr));
    }

    // 15: SPM inicia ahora el borrado real desde la sección de arranque.
    [Fact]
    public void SPM_inicia_borrado_desde_boot()
    {
        var chip = Chip(mega: true); var c = chip.Core;
        byte[] program = new byte[0x3FE02]; program[^2] = 0xE8; program[^1] = 0x95;
        c.LoadProgram(program); c.Pc = 0x3FE00 / 2; c.WriteIo(0x57, 3);
        c.Step();
        Assert.Equal(0x43, c.ReadIo(0x57));
    }
}
