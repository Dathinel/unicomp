// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Avr;
using Unicomp.Core.Cosim;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests.Avr;

/// <summary>
/// Cada periférico del ATmega328P con un programa compilado por arduino-cli que lo usa por sus registros o por la biblioteca de Arduino,
/// contra lo que dice la hoja: ciclos, banderas, interrupciones y lo que sale por los pines (simavr no está en el equipo: el oráculo son
/// los valores calculados de la hoja, anotados en cada aserción).
/// </summary>
public sealed class AvrPeripheralTests(ITestOutputHelper output)
{
    private const ulong Ms = 16_000;

    private static List<string> Lines(TraceHost host) =>
        [.. host.Serial.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    [AvrFact]
    public void Timer1_en_CTC_conmuta_OC1A_cada_OCR1A_mas_uno_tics()
    {
        const string sketch = """
            void setup() {
              pinMode(9, OUTPUT);
              TCCR1A = _BV(COM1A0);                 // OC1A conmuta en cada comparación
              TCCR1B = _BV(WGM12) | _BV(CS11);      // CTC con TOP = OCR1A, /8
              OCR1A = 999;
              TCNT1 = 0;
            }
            void loop() {}
            """;
        var host = new TraceHost();
        host.Chip(AvrBench.Hex("Timer1Ctc", sketch)).Run(20 * Ms);
        var edges = host.Edges(9);
        Assert.True(edges.Count > 30, $"{edges.Count} flancos");
        // (OCR1A + 1) · 8 = 8000 ciclos entre flancos: 1 kHz.
        for (int i = 2; i < edges.Count; i++) Assert.Equal(8000ul, edges[i].Cycle - edges[i - 1].Cycle);
    }

    [AvrFact]
    public void AnalogWrite_publica_el_PWM_de_cada_temporizador_con_su_periodo_y_su_ancho()
    {
        const string sketch = """
            void setup() {
              pinMode(6, OUTPUT); pinMode(3, OUTPUT); pinMode(10, OUTPUT);
              analogWrite(6, 128);   // Timer0, PWM rápido, /64
              analogWrite(3, 64);    // Timer2, fase correcta, /64
              analogWrite(10, 200);  // Timer1, fase correcta de 8 bits, /64
            }
            void loop() {}
            """;
        var host = new TraceHost();
        host.Chip(AvrBench.Hex("AnalogWrite", sketch)).Run(10 * Ms);
        PwmDescriptor Last(int gpio) => host.Pwms.Last(p => p.Pwm.Gpio == gpio).Pwm;
        const ulong cyc = AvrChip.CyclePs;
        // PWM rápido: periodo (TOP+1)·N, alto (OCR+1)·N; fase correcta: 2·TOP·N y 2·OCR·N (hoja del ATmega328P, §15.7 y §15.7.4).
        Assert.Equal((256ul * 64 * cyc, 129ul * 64 * cyc), (Last(6).PeriodPs, Last(6).HighPs));
        Assert.Equal((510ul * 64 * cyc, 128ul * 64 * cyc), (Last(3).PeriodPs, Last(3).HighPs));
        Assert.Equal((510ul * 64 * cyc, 400ul * 64 * cyc), (Last(10).PeriodPs, Last(10).HighPs));
        Assert.All(new[] { 6, 3, 10 }, g => Assert.Equal(PinMode.PeripheralOutput, host.Pins.Last(p => p.State.Gpio == g).State.Mode));
    }

    [AvrFact]
    public void El_ADC_convierte_en_13_ciclos_de_su_reloj_y_da_V_por_1024_entre_Vref()
    {
        const string sketch = """
            void setup() {
              Serial.begin(115200);
              for (int ch = 0; ch < 4; ch++) {
                unsigned long t0 = micros();
                int v = analogRead(A0 + ch);
                unsigned long t1 = micros();
                Serial.print(v); Serial.print(' '); Serial.println(t1 - t0);
              }
              analogReference(INTERNAL);
              analogRead(A0);
              Serial.println(analogRead(A0));
            }
            void loop() {}
            """;
        var samples = new List<(int Channel, ulong Cycle)>();
        var host = new TraceHost
        {
            AnalogSource = (ch, cycle) =>
            {
                samples.Add((ch, cycle));
                return ch switch { 0 => 0.5, 1 => 2.5, 2 => 4.999, _ => 6.0 };
            },
        };
        host.Chip(AvrBench.Hex("AdcRead", sketch)).Run(30 * Ms);
        var lines = Lines(host);
        output.WriteLine(string.Join(" | ", lines));
        // ⌊0,5·1024/5⌋ = 102, ⌊2,5·1024/5⌋ = 512, ⌊4,999·1024/5⌋ = 1023 y por encima de Vref, 1023.
        Assert.Equal(["102", "512", "1023", "1023"], lines.Take(4).Select(l => l.Split(' ')[0]));
        // La primera tras ADEN: 25 ciclos del ADC a /128 = 200 µs; las demás 13 = 104 µs (micros() va de 4 en 4 µs y suma la llamada).
        int first = int.Parse(lines[0].Split(' ')[1], CultureInfo.InvariantCulture), next = int.Parse(lines[1].Split(' ')[1], CultureInfo.InvariantCulture);
        Assert.InRange(first, 200, 216);
        Assert.InRange(next, 104, 120);
        // Referencia interna de 1,1 V: ⌊0,5·1024/1,1⌋ = 465.
        Assert.Equal("465", lines[4]);
        Assert.True(samples.Count >= 6);
    }

    [AvrFact]
    public void La_USART_recibe_por_su_FIFO_y_contesta_con_el_baudio_de_UBRR()
    {
        const string sketch = """
            void setup() { Serial.begin(9600); }
            void loop() {
              while (Serial.available()) { char c = Serial.read(); Serial.write(c >= 'a' && c <= 'z' ? c - 32 : c); }
            }
            """;
        var host = new TraceHost();
        var chip = host.Chip(AvrBench.Hex("UsartEco", sketch));
        chip.Run(5 * Ms);
        chip.Usart0.Receive(chip.Core.Cycle, "hola, avr"u8);
        chip.Run(30 * Ms);
        Assert.Equal("HOLA, AVR", host.Serial);
        // 9600 con U2X: UBRR = 207, 8·208 = 1664 ciclos por bit y 16 640 por trama de 10 bits.
        Assert.All(host.Uart, u => Assert.Equal(9615u, u.Baud));
        for (int i = 1; i < host.Uart.Count; i++) Assert.Equal(16_640ul, host.Uart[i].Cycle - host.Uart[i - 1].Cycle);
        Assert.Equal(0, chip.Usart0.Dropped);
    }

    [AvrFact]
    public void Sin_leer_la_USART_se_pierden_los_bytes_detras_de_su_FIFO_de_dos()
    {
        const string sketch = """
            void setup() { UBRR0 = 103; UCSR0B = _BV(RXEN0); }       // 9600 sin U2X, sin interrupción, nadie lee
            void loop() {}
            """;
        var host = new TraceHost();
        var chip = host.Chip(AvrBench.Hex("UsartLlena", sketch));
        chip.Run(Ms);
        chip.Usart0.Receive(chip.Core.Cycle, "12345"u8);
        chip.Run(20 * Ms);
        Assert.Equal(2, chip.Usart0.Dropped); // 1 y 2 en FIFO; 5 espera en el desplazador. Los START de 4 y 5 destruyeron 3 y 4.
        // DOR (bit 3) y RXC (bit 7) de UCSR0A.
        Assert.Equal(0x88, chip.Core.ReadIo(0xC0) & 0x88);
    }

    [AvrFact]
    public void La_TWI_devuelve_NACK_de_la_direccion_sin_dispositivo()
    {
        const string sketch = """
            #include <Wire.h>
            void setup() {
              Serial.begin(115200);
              Wire.begin();
              Wire.beginTransmission(0x50); Wire.write(1); Serial.println(Wire.endTransmission());
              Wire.beginTransmission(0x38); Wire.write(1); Serial.println(Wire.endTransmission());
              Serial.println(Wire.requestFrom(0x38, 2));
              Serial.println(Wire.read());
            }
            void loop() {}
            """;
        var host = new TraceHost { CallHandler = (kind, a, b) => ((a >> 16) & 0xFF) switch { 0 or 1 => ((a >> 8) & 0x7F) == 0x38 ? 0u : 1u, 6 => 0x5A, _ => 0u } };
        var chip = host.Chip(AvrBench.Hex("TwiNack", sketch));
        chip.Run(20 * Ms);
        // endTransmission: 2 = NACK de la dirección, 0 = bien; requestFrom da los 2 bytes y el primero es 0x5A = 90.
        Assert.Equal(["2", "0", "2", "90"], Lines(host));
        Assert.Equal(3, chip.Twi.Starts);
        // SDA y SCL en drenador abierto con la señal de I2CEXT0 que entiende la frontera.
        var sda = host.Pins.Last(p => p.State.Gpio == AvrChip.Sda).State;
        Assert.True(sda.OpenDrain && sda.Signal == AvrTwi.SdaSignal);
    }

    [AvrFact]
    public void El_SPI_manda_cada_byte_con_su_CS_y_recibe_lo_que_contesta_el_dispositivo()
    {
        const string sketch = """
            #include <SPI.h>
            void setup() {
              Serial.begin(115200);
              digitalWrite(10, HIGH); pinMode(10, OUTPUT);
              SPI.begin();
              SPI.beginTransaction(SPISettings(1000000, MSBFIRST, SPI_MODE0));
              digitalWrite(10, LOW);
              byte a = SPI.transfer(0x9F);
              byte b = SPI.transfer(0x00);
              digitalWrite(10, HIGH);
              SPI.endTransaction();
              Serial.println(a); Serial.println(b);
            }
            void loop() {}
            """;
        var host = new TraceHost { CallHandler = (kind, a, b) => kind == CosimRecords.CallSpi && ((a >> 8) & 0xFF) == 0 ? (uint)(~b & 0xFF) : 0 };
        var chip = host.Chip(AvrBench.Hex("SpiEco", sketch));
        chip.Spi.CsMask = 1ul << 10;
        chip.Run(10 * Ms);
        Assert.Equal(["96", "255"], Lines(host));
        var spi = host.Calls.Where(c => c.Kind == CosimRecords.CallSpi).ToList();
        // CS bajo, dos bytes (MOSI 0x9F y 0x00, con SCK = D13, MOSI = D11 y MISO = D12 + 1 en los bits altos) y CS alto.
        spi = spi[^4..];
        Assert.Equal([1u << 8 | 10u << 16 | 1u << 24, 0, 0, 1u << 8 | 10u << 16], spi.Select(c => c.A));
        Assert.Equal(0x9Fu | 14u << 8 | 12u << 16 | 13u << 24, spi[1].B);
        // A 1 MHz (SPI_CLOCK_DIV16) cada byte dura 8·16 = 128 ciclos: el segundo empieza después.
        Assert.True(spi[2].Cycle - spi[1].Cycle >= 128);
        Assert.Equal(2, chip.Spi.Transfers);
    }

    [AvrFact]
    public void INT0_y_el_cambio_de_pin_entran_por_su_vector_con_el_flanco_que_toca()
    {
        const string sketch = """
            volatile unsigned int bajadas = 0, cambios = 0;
            void baja() { bajadas++; }
            ISR(PCINT0_vect) { cambios++; }
            void setup() {
              Serial.begin(115200);
              pinMode(2, INPUT_PULLUP);
              attachInterrupt(digitalPinToInterrupt(2), baja, FALLING);
              PCICR = _BV(PCIE0); PCMSK0 = _BV(PCINT0);    // D8
            }
            void loop() {
              delay(50);
              noInterrupts(); unsigned int b = bajadas, c = cambios; interrupts();
              Serial.print(b); Serial.print(' '); Serial.println(c);
              delay(1000);
            }
            """;
        var host = new TraceHost();
        var chip = host.Chip(AvrBench.Hex("Interrupciones", sketch));
        // Sin mundo detrás nadie dice que el pull-up deja D2 alto: se dice a mano, como lo haría la frontera en la corrida 1.
        chip.Ports.Input(0, 2, true);
        chip.Run(2 * Ms);
        // Tres pulsos bajos en D2 (tres bajadas) y cuatro cambios de D8.
        for (int i = 0; i < 3; i++)
        {
            chip.Ports.Input(chip.Core.Cycle + (ulong)(i * 2 + 1) * 1000, 2, false);
            chip.Ports.Input(chip.Core.Cycle + (ulong)(i * 2 + 2) * 1000, 2, true);
        }
        for (int i = 0; i < 4; i++) chip.Ports.Input(chip.Core.Cycle + 10_000 + (ulong)i * 500, 8, i % 2 == 0);
        chip.Run(60 * Ms);
        Assert.Equal("3 4", Lines(host).First());
    }

    [AvrFact]
    public void La_EEPROM_guarda_lo_escrito_y_cada_escritura_dura_3_4_ms()
    {
        const string sketch = """
            #include <EEPROM.h>
            void setup() {
              Serial.begin(115200);
              unsigned long t0 = micros();
              for (int i = 0; i < 4; i++) EEPROM.write(i, 0x40 + i);
              eeprom_busy_wait();
              unsigned long t1 = micros();
              Serial.println(t1 - t0);
              Serial.println(EEPROM.read(2));
            }
            void loop() {}
            """;
        var host = new TraceHost();
        var chip = host.Chip(AvrBench.Hex("Eeprom", sketch));
        chip.Run(30 * Ms);
        var lines = Lines(host);
        Assert.Equal([0x40, 0x41, 0x42, 0x43, 0xFF], chip.Core.Eeprom.Take(5).Select(b => (int)b));
        // La librería espera a la anterior antes de cada escritura: tres esperas completas y la última, 4 × 3,4 ms = 13,6 ms.
        Assert.InRange(int.Parse(lines[0], CultureInfo.InvariantCulture), 13_600, 13_700);
        Assert.Equal("66", lines[1]);
        Assert.Equal(4, chip.Eeprom.Writes);
    }
}
