// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;
using Unicomp.Core.Editor;
using Unicomp.Core.Stm32;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests.Stm32;

public sealed class Stm32OneWireTests(ITestOutputHelper output)
{
    [Stm32Fact]
    public void DallasTemperature_lee_25_grados_y_la_primera_presencia_en_la_Blue_Pill()
    {
        var basic = Stm32Bench.Catalog.Value;
        var devices = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo-f4.json"));
        var ids = devices.Components.Select(c => c.Id).ToHashSet();
        var catalog = basic with { Components = [.. basic.Components.Where(c => !ids.Contains(c.Id)), .. devices.Components] };
        var circuit = new Circuit.Circuit();
        circuit.Components.Add(new ComponentInstance("U1", "Placa_Blue_Pill"));
        circuit.Components.Add(new ComponentInstance("U2", "DS18B20"));
        circuit.Components.Add(new ComponentInstance("R1", "Resistencia_10k", 4_700));
        circuit.Connect(new("U1", "3V3"), new("U2", "VDD"));
        circuit.Connect(new("U1", "GND"), new("U2", "GND"));
        circuit.Connect(new("U1", "PB12"), new("U2", "DQ"));
        circuit.Connect(new("U1", "3V3"), new("R1", "1"));
        circuit.Connect(new("R1", "2"), new("U2", "DQ"));
        using var host = new Stm32Host().With("U1", Stm32Bench.Example("f11_onewire_ds18b20"));
        using var live = new LiveSimulation(catalog) { Micros = host };
        live.Set(circuit);
        var snap = live.Advance(2.0);
        string serial = live.Serial("U1");
        output.WriteLine(serial);
        Assert.Null(host.Opened[0].Fault);
        Assert.Contains("presencia: 1\r\n", serial, StringComparison.Ordinal);
        Assert.Contains("sensores: 1\r\n", serial, StringComparison.Ordinal);
        Assert.Contains("25.0000\r\n", serial, StringComparison.Ordinal);
        Assert.Empty(snap.Warnings);
    }

    [Stm32Fact]
    public void Presencia_y_bits_se_leen_en_su_microsegundo_dentro_de_una_corrida() =>
        CheckTiming(McuFamily.Stm32F1, Stm32Bench.BluePill, openDrain: false);

    [Stm32Fact]
    public void Nucleo_lee_presencia_y_bits_dentro_de_la_corrida() =>
        CheckTiming(McuFamily.Stm32F4, Stm32Bench.Nucleo, openDrain: false);

    [Stm32Fact]
    public void Drenador_abierto_libera_por_BSRR_sin_perder_el_cero_del_sensor() =>
        CheckTiming(McuFamily.Stm32F1, Stm32Bench.BluePill, openDrain: true);

    private void CheckTiming(McuFamily family, string fqbn, bool openDrain)
    {
        string source = "#define DRENADOR " + (openDrain ? "1\n" : "0\n") + """
            // PC13 comprueba también la mitad alta de la máscara de 64 pines.
            void setup() {
              Serial.begin(115200);
              const uint32_t mhz = SystemCoreClock / 1000000;
              pinMode(PC13, DRENADOR ? OUTPUT_OPEN_DRAIN : OUTPUT);
              digitalWrite(PC13, LOW); delayMicroseconds(500);
              // Medir desde la escritura de liberación, sin incluir el retorno de pinMode.
              #if DRENADOR
              GPIOC->BSRR = 1 << 13;
              #elif defined(STM32F1xx)
              GPIOC->CRH = (GPIOC->CRH & ~(15u << 20)) | (4u << 20);
              #else
              GPIOC->MODER &= ~(3u << 26);
              #endif
              uint32_t base = DWT->CYCCNT;
              uint32_t times[4]; unsigned n = 0; bool last = true;
              while ((uint32_t)(DWT->CYCCNT - base) < 180 * mhz) {
                bool level = (GPIOC->IDR & (1 << 13)) != 0;
                if (level != last && n < 4) { times[n++] = DWT->CYCCNT - base; last = level; }
              }
              Serial.print("flancos: "); Serial.println(n);
              for (unsigned i = 0; i < n; ++i) Serial.println(times[i] / (double)mhz, 2);
              // El dispositivo responde cero al primer slot, uno al segundo.
              for (unsigned i = 0; i < 2; ++i) {
                GPIOC->BSRR = 1u << 29;
                #if !DRENADOR && defined(STM32F1xx)
                GPIOC->CRH = (GPIOC->CRH & ~(15u << 20)) | (2u << 20);
                #elif !DRENADOR
                GPIOC->MODER = (GPIOC->MODER & ~(3u << 26)) | (1u << 26);
                #endif
                uint32_t bitBase = DWT->CYCCNT;
                delayMicroseconds(3);
                #if DRENADOR
                GPIOC->BSRR = 1u << 13;
                #elif defined(STM32F1xx)
                GPIOC->CRH = (GPIOC->CRH & ~(15u << 20)) | (4u << 20);
                #else
                GPIOC->MODER &= ~(3u << 26);
                #endif
                delayMicroseconds(10);
                unsigned bit = (GPIOC->IDR >> 13) & 1;
                uint32_t bitEnd = 0;
                if (i == 0) {
                  while ((uint32_t)(DWT->CYCCNT - bitBase) < 45 * mhz) {
                    if (GPIOC->IDR & (1 << 13)) { bitEnd = DWT->CYCCNT - bitBase; break; }
                  }
                }
                Serial.print("bit: "); Serial.println(bit);
                if (i == 0) { Serial.print("fin: "); Serial.println(bitEnd / (double)mhz, 2); }
                if (DRENADOR && !(GPIOC->ODR & (1 << 13))) Serial.println("ODR alterado");
                delayMicroseconds(60);
              }
            }
            void loop() {}
            """;
        using var engine = new RenodeMcu("U1", new(Stm32Bench.Elf("OneWireTiempo", source, fqbn), family));
        engine.PostBusPinsWide(0, CosimRecords.BusOneWire, UInt128.One << 45);
        var sink = new Sink();
        engine.Release(50_000_000, CosimLayout.WorldBits.None);
        Assert.NotNull(engine.Await(sink));
        engine.ReadOutputs(sink);
        Assert.Null(engine.Fault);
        string serial = sink.Serial.ToString();
        output.WriteLine(serial);
        Assert.Contains("flancos: 2\r\n", serial, StringComparison.Ordinal);
        Assert.Contains("bit: 0\r\n", serial, StringComparison.Ordinal);
        Assert.Contains("bit: 1\r\n", serial, StringComparison.Ordinal);
        string[] lines = serial.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.InRange(double.Parse(lines[1], System.Globalization.CultureInfo.InvariantCulture), 29, 31);
        Assert.InRange(double.Parse(lines[2], System.Globalization.CultureInfo.InvariantCulture), 149, 151);
        Assert.InRange(double.Parse(lines.Single(l => l.StartsWith("fin: ", StringComparison.Ordinal))[5..], System.Globalization.CultureInfo.InvariantCulture), 29, 31);
        Assert.DoesNotContain("ODR alterado", serial, StringComparison.Ordinal);
        Assert.Equal(6, sink.Calls.Count);
        Assert.All(sink.Calls, c => Assert.Equal(45u, c.A & 255));
        // El bajo incluye el retorno de pinMode/digitalWrite además de los 500 µs (14 µs extra en el F401).
        Assert.InRange(sink.Calls[1].B, 500_000u, 550_000u);
        Assert.Equal(sink.Calls[1].T - sink.Calls[0].T, sink.Calls[1].B);
    }

    [Stm32Fact]
    public void La_mascara_respeta_su_instante_y_deja_libres_los_otros_GPIO()
    {
        const string source = """
            void setup() {
              Serial.begin(115200); pinMode(PC13, INPUT); pinMode(PC14, INPUT);
              delay(5);
              Serial.println((GPIOC->IDR >> 13) & 3);
              delay(20);
              Serial.println((GPIOC->IDR >> 13) & 3);
              pinMode(PC13, OUTPUT); digitalWrite(PC13, LOW); delayMicroseconds(500);
              pinMode(PC13, INPUT);
            }
            void loop() {}
            """;
        using var engine = new RenodeMcu("U1", new(Stm32Bench.Elf("OneWireMascara", source), McuFamily.Stm32F1));
        engine.PostPinLevel(0, 45, false);
        engine.PostPinLevel(0, 46, false);
        engine.PostBusPinsWide(0, CosimRecords.BusOneWire, UInt128.One << 45);
        engine.PostBusPinsWide(20_000_000, CosimRecords.BusOneWire, 0);
        var sink = new Sink();
        engine.Release(50_000_000, CosimLayout.WorldBits.None);
        Assert.NotNull(engine.Await(sink));
        engine.ReadOutputs(sink);
        Assert.Null(engine.Fault);
        Assert.Equal("1\r\n0\r\n", sink.Serial.ToString());
        Assert.Empty(sink.Calls);
    }

    [Stm32Fact]
    public void N7_RCC_libera_OneWire_del_puerto_reiniciado_y_conserva_el_otro()
    {
        const string source = """
            void setup() {
              Serial.begin(115200);
              pinMode(PC13, OUTPUT); digitalWrite(PC13, LOW);
              pinMode(PB12, OUTPUT); digitalWrite(PB12, LOW);
              delayMicroseconds(500);
              RCC->APB2RSTR |= RCC_APB2RSTR_IOPBRST;
              RCC->APB2RSTR &= ~RCC_APB2RSTR_IOPBRST;
              const uint32_t mhz = SystemCoreClock / 1000000;
              uint32_t base = DWT->CYCCNT;
              uint32_t times[4]; unsigned n = 0; bool last = true;
              while ((uint32_t)(DWT->CYCCNT - base) < 220 * mhz) {
                bool level = (GPIOB->IDR & (1 << 12)) != 0;
                if (level != last && n < 4) { times[n++] = DWT->CYCCNT - base; last = level; }
              }
              Serial.print("libre: "); Serial.println((GPIOB->IDR >> 12) & 1);
              Serial.print("otro: "); Serial.println((GPIOC->IDR >> 13) & 1);
              Serial.print("flancos: "); Serial.println(n);
              for (unsigned i = 0; i < n; ++i) Serial.println(times[i] / (double)mhz, 2);
              GPIOC->CRH = (GPIOC->CRH & ~(15u << 20)) | (4u << 20);
            }
            void loop() {}
            """;
        using var engine = new RenodeMcu("U1", new(Stm32Bench.Elf("OneWireRcc", source), McuFamily.Stm32F1));
        engine.PostBusPinsWide(0, CosimRecords.BusOneWire, (UInt128.One << 28) | (UInt128.One << 45));
        var sink = new Sink();
        engine.Release(50_000_000, CosimLayout.WorldBits.None);
        Assert.NotNull(engine.Await(sink));
        engine.ReadOutputs(sink);
        Assert.Null(engine.Fault);
        string serial = sink.Serial.ToString();
        output.WriteLine(serial);
        Assert.Contains("libre: 1\r\n", serial, StringComparison.Ordinal);
        Assert.Contains("otro: 0\r\n", serial, StringComparison.Ordinal);
        Assert.Contains("flancos: 2\r\n", serial, StringComparison.Ordinal);
        string[] lines = serial.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.InRange(double.Parse(lines[3], System.Globalization.CultureInfo.InvariantCulture), 27, 31);
        Assert.InRange(double.Parse(lines[4], System.Globalization.CultureInfo.InvariantCulture), 147, 151);
        Assert.Equal(new uint[] { 45, 28, 28 | 256, 45 | 256 }, sink.Calls.Select(c => c.A));
        Assert.InRange(sink.Calls[2].B, 500_000u, 550_000u);
        Assert.Equal(sink.Calls[2].T - sink.Calls[1].T, sink.Calls[2].B);
        Assert.Equal(sink.Calls[3].T - sink.Calls[0].T, sink.Calls[3].B);
    }

    private sealed class Sink : IMcuOutputSink, IMcuCallHandler
    {
        public StringBuilder Serial { get; } = new();
        public List<(ulong T, uint A, uint B)> Calls { get; } = [];
        private bool _reset;
        private int _bits;
        public (uint Status, uint Value) OnCall(ulong t, uint kind, uint a, uint b)
        {
            if (kind != CosimRecords.CallOneWire) return (0, 0);
            Calls.Add((t, a, b));
            if ((a & 256) != 0 && b >= 300_000) { _reset = true; return (0, 1u | 30u << 8 | 120u << 20); }
            if ((a & 256) == 0 && _reset && _bits++ == 0) return (0, 1u | 30u << 20);
            return (0, 0);
        }
        public void OnPinState(ulong t, PinState state) { }
        public void OnPwm(ulong t, in PwmDescriptor pwm) { }
        public void OnUartTx(ulong t, int uart, uint baud, uint frameNs, ReadOnlySpan<byte> bytes) => Serial.Append(Encoding.ASCII.GetString(bytes));
        public void OnAdcConversion(ulong t, int row, int atten, int count, int microvolts) { }
        public void OnReset(ulong t, int reason) { }
        public void OnNotice(ulong t, int code, string text) { }
        public void OnUnknown(ulong t, ushort kind) { }
    }
}
