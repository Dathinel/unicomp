// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;
using Unicomp.Core.Editor;
using Unicomp.Core.Simulation;
using Unicomp.Core.Stm32;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests.Stm32;

public sealed class Stm32RevisionTests
{
    [Stm32Fact]
    public void N1_El_secreto_no_aparece_en_argumentos_ni_archivos()
    {
        using var engine = new RenodeMcu("U1", Options());
        var start = engine.Process!.StartInfo;
        Assert.DoesNotContain(start.ArgumentList, a => a.Contains("unicompSession", StringComparison.Ordinal));
        string secret = start.Environment["UNICOMP_SESSION"]!;
        Assert.Equal(64, secret.Length);
        Assert.DoesNotContain(start.ArgumentList, a => a.Contains(secret, StringComparison.Ordinal));
        foreach (string file in Directory.GetFiles(start.WorkingDirectory))
            Assert.DoesNotContain(secret, File.ReadAllText(file), StringComparison.Ordinal);
        Assert.True(engine.WaitReady(), engine.Fault?.ToString());
    }

    [Stm32Fact]
    public void N2_UART_conserva_el_orden_entre_bloques_sin_TX_previo()
    {
        const string source = """
            char received[257]; int count = 0;
            void setup(){Serial.begin(9600);}
            void loop(){
              if(count < 257 && Serial.available()) received[count++] = Serial.read();
              if(count == 257){Serial.write((uint8_t*)received,257);count++;}
            }
            """;
        using var engine = new RenodeMcu("U1", new(Stm32Bench.Elf("RxBlocks", source), McuFamily.Stm32F1));
        var sink = new Sink();
        sink.Run(engine, 100_000_000);
        Assert.Empty(sink.Serial.ToString());
        engine.PostUartRx(110_000_000, 0, Enumerable.Repeat((byte)'A', 256).ToArray());
        sink.Run(engine, 133_000_000);
        engine.PostUartRx(134_000_000, 0, "Z"u8);
        sink.Run(engine, 750_000_000);
        Assert.Equal(new string('A', 256) + "Z", sink.Serial.ToString());
    }

    [Stm32Fact]
    public void N5_Stm32_envia_NACK_al_Avr_en_el_ultimo_byte()
    {
        var fixture = new F11BusFixture();
        var avr = Unicomp.Core.Avr.AvrChip.Atmega328P(new Avr.TraceHost());
        avr.Core.WriteIo(0xBA, 8 << 1);
        avr.Core.WriteIo(0xBC, 0x45);
        fixture.Attach(avr.Twi);
        var statuses = new List<int>();
        var sink = new Sink { Call = (t, kind, a, b) =>
        {
            if (kind != CosimRecords.CallI2c) return (0, 0);
            avr.Twi.TimeOriginNs = t;
            uint value = fixture.Bus.Event(t, a, b);
            if (((a >> 16) & 255) == 0)
            {
                avr.Core.WriteIo(0xBB, 0x5A);
                avr.Core.WriteIo(0xBC, 0xC5);
            }
            if (((a >> 16) & 255) == 6)
            {
                statuses.Add(avr.Core.ReadIo(0xB9) & 0xF8);
                avr.Core.WriteIo(0xBC, 0xC5);
            }
            return (0, value);
        }};
        const string source = """
            #include <Wire.h>
            void setup(){
              Serial.begin(115200); Wire.begin();
              RCC->APB1ENR |= RCC_APB1ENR_I2C1EN;
              I2C1->CR1=1; I2C1->CR1=0x101; I2C1->DR=17;
              volatile uint32_t sr=I2C1->SR1; sr=I2C1->SR2;
              Serial.println(I2C1->DR,HEX); I2C1->CR1=0x201;
              I2C1->CR1=0x901; I2C1->DR=17;
              sr=I2C1->SR1; sr=I2C1->SR2;
              Serial.println(I2C1->DR,HEX); Serial.println(I2C1->DR,HEX); I2C1->CR1=0x201;
            } void loop(){}
            """;
        using var engine = new RenodeMcu("U1", new(Stm32Bench.Elf("ReadNack", source), McuFamily.Stm32F1));
        sink.Run(engine, 100_000_000);
        Assert.Equal("5A\r\n5A\r\n5A\r\n", sink.Serial.ToString());
        Assert.Equal(new[] { 0xC0, 0xB8, 0xC0 }, statuses);
    }
    [Theory]
    [InlineData(2, 0, 0, 1, 2, 3)]
    [InlineData(2, 1, 15, 19, 2, 3)]
    [InlineData(2, 2, 0, 1, 26, 27)]
    [InlineData(2, 3, 15, 19, 26, 27)]
    [InlineData(3, 0, 6, 7, 16, 17)]
    [InlineData(3, 2, 20, 21, 16, 17)]
    [InlineData(3, 3, 38, 39, 40, 41)]
    [InlineData(4, 0, 22, 23, 24, 25)]
    [InlineData(4, 1, 60, 61, 62, 63)]
    public void H06_Todos_los_canales_siguen_el_MAPR(int timer, int remap, int a, int b, int c, int d)
    {
        var p = new Stm32Pins(McuFamily.Stm32F1);
        uint mapr = (uint)remap << (timer == 2 ? 8 : timer == 3 ? 10 : 12);
        for (int port = 0; port < 4; port++) p.Port(port, [0xBBBBBBBB, 0xBBBBBBBB, 0, 0, mapr]);
        p.Timer(timer - 1, [1, 0x6060, 0x6060, 0x1111, 71, 999, 250, 250, 250, 250, 0]);
        int[] gpios = [a, b, c, d];
        for (int ch = 0; ch < 4; ch++)
        {
            Assert.Equal(new Stm32Pins.PinFunction(Stm32Pins.Role.Timer, timer, ch), p.FunctionOf(gpios[ch]));
            Assert.Equal(0.25, p.Pwm(gpios[ch])!.Value.Duty);
        }
    }

    [Fact]
    public void H06_TIM2_remapeado_publica_PWM_en_PA15_y_PB3()
    {
        var p = new Stm32Pins(McuFamily.Stm32F1);
        p.Port(0, [0x44444444, 0xB4444444, 0, 0, 1u << 8]);
        p.Port(1, [0x4444B444, 0x44444444, 0, 0, 1u << 8]);
        p.Timer(1, [1, 0x6060, 0, 0x11, 71, 999, 250, 750, 0, 0, 0]);
        Assert.Equal(0.25, p.Pwm(15)?.Duty);
        Assert.Equal(0.75, p.Pwm(19)?.Duty);
        Assert.Null(p.Pwm(0));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void H07_PWM_centrado_cuenta_la_subida_y_la_bajada(int cms)
    {
        var p = new Stm32Pins(McuFamily.Stm32F1);
        p.Port(0, [0x44444444, 0x4444444B, 0, 0, 0]);
        p.Timer(0, [(uint)(1 | cms << 5), 0x60, 0, 1, 71, 999, 250, 0, 0, 0, 0x8000]);
        Assert.Equal(1_998_000_000ul, p.Pwm(8)!.Value.PeriodPs);
        Assert.Equal(500_000_000ul, p.Pwm(8)!.Value.HighPs);
    }

    [Fact]
    public void H08_Forzado_alto_llega_al_estado_electrico()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("U1", "Placa_Blue_Pill"));
        var sim = CircuitAnalysis.Simulation(c, Stm32Bench.Catalog.Value, new HashSet<string> { "U1" });
        var port = new CircuitMcuPort(sim, "U1", family: McuFamily.Stm32F1);
        var p = new Stm32Pins(McuFamily.Stm32F1);
        p.Port(0, [0x44444444, 0x4444444B, 0, 0, 0]);
        p.Timer(0, [1, 0x50, 0, 1, 71, 999, 0, 0, 0, 0, 0x8000]);
        port.ApplyPinState(0, p.State(8));
        port.ApplyPwm(0, p.Pwm(8)!.Value);
        var pins = Assert.IsType<McuPins>(sim.Elements["U1"]);
        Assert.True(pins.State(pins.IndexOf(8)).Level);
    }

    [Stm32Fact]
    public void H01_Un_cliente_sin_secreto_no_es_el_puente()
    {
        using var stranger = new TcpClient();
        using var engine = new RenodeMcu("U1", Options() with
        {
            Started = p =>
            {
                string script = File.ReadAllText(Path.Combine(p.StartInfo.WorkingDirectory, "arranque.resc"));
                string command = script.Split('\n').Single(l => l.StartsWith("sysbus.unicomp Conectar ", StringComparison.Ordinal));
                stranger.Connect("127.0.0.1", int.Parse(command.Split(' ')[2], System.Globalization.CultureInfo.InvariantCulture));
                byte[] hello = new byte[13];
                hello[0] = (byte)'H';
                BinaryPrimitives.WriteInt32LittleEndian(hello.AsSpan(1), 8);
                BinaryPrimitives.WriteInt32LittleEndian(hello.AsSpan(5), 1);
                BinaryPrimitives.WriteInt32LittleEndian(hello.AsSpan(9), 1);
                stranger.GetStream().Write(hello);
            },
        });
        Assert.False(engine.WaitReady());
        Assert.NotNull(engine.Fault);
    }

    [Stm32Fact]
    public void H02_El_timeout_termina_el_hijo_antes_de_Dispose()
    {
        using var engine = new RenodeMcu("U1", Options() with { StartTimeout = TimeSpan.Zero });
        var child = engine.Process!;
        Assert.False(engine.WaitReady());
        Assert.True(child.WaitForExit(500), "Renode sigue vivo después del fallo de arranque");
    }

    [Stm32Fact]
    public void H01_Valida_secreto_familia_y_version_del_saludo_completo()
    {
        foreach (int invalid in new[] { 0, 1, 2 })
        {
            using var stranger = new TcpClient();
            using var engine = new RenodeMcu("U1", Options() with
            {
                Started = p =>
                {
                    string script = File.ReadAllText(Path.Combine(p.StartInfo.WorkingDirectory, "arranque.resc"));
                    string command = script.Split('\n').Single(l => l.StartsWith("sysbus.unicomp Conectar ", StringComparison.Ordinal));
                    stranger.Connect("127.0.0.1", int.Parse(command.Split(' ')[2], System.Globalization.CultureInfo.InvariantCulture));
                    byte[] hello = new byte[45];
                    hello[0] = (byte)'H';
                    BinaryPrimitives.WriteInt32LittleEndian(hello.AsSpan(1), 40);
                    BinaryPrimitives.WriteInt32LittleEndian(hello.AsSpan(5), invalid == 2 ? RenodeMcu.BridgeVersion - 1 : RenodeMcu.BridgeVersion);
                    BinaryPrimitives.WriteInt32LittleEndian(hello.AsSpan(9), invalid == 1 ? 4 : 1);
                    if (invalid != 0) Convert.FromHexString(p.StartInfo.Environment["UNICOMP_SESSION"]!).CopyTo(hello, 13);
                    stranger.GetStream().Write(hello);
                },
            });
            Assert.False(engine.WaitReady());
            Assert.False(engine.Ready);
        }
    }

    [Stm32Fact]
    public async Task H01_Un_saludo_incompleto_tambien_tiene_plazo()
    {
        using var stranger = new TcpClient();
        using var engine = new RenodeMcu("U1", Options() with
        {
            StartTimeout = TimeSpan.FromMilliseconds(300),
            Started = p =>
            {
                string script = File.ReadAllText(Path.Combine(p.StartInfo.WorkingDirectory, "arranque.resc"));
                string command = script.Split('\n').Single(l => l.StartsWith("sysbus.unicomp Conectar ", StringComparison.Ordinal));
                stranger.Connect("127.0.0.1", int.Parse(command.Split(' ')[2], System.Globalization.CultureInfo.InvariantCulture));
                stranger.GetStream().WriteByte((byte)'H');
            },
        });
        var wait = Task.Run(engine.WaitReady);
        try
        {
            Assert.Same(wait, await Task.WhenAny(wait, Task.Delay(1500)));
            Assert.False(await wait);
        }
        finally
        {
            stranger.Dispose();
            await wait;
        }
    }

    private static RenodeMcuOptions Options() => new(Stm32Bench.Elf("RevisionEmpty", "void setup(){} void loop(){}"), McuFamily.Stm32F1);

    [Stm32Fact]
    public void Nucleo_ATEMP_convierte_el_sensor_interno()
    {
        const string source = "void setup(){Serial.begin(115200);analogReadResolution(12);Serial.print(\"temp=\");Serial.println(analogRead(ATEMP));}void loop(){}";
        using var engine = new RenodeMcu("U1", new(Stm32Bench.Elf("InternalTemp", source, Stm32Bench.Nucleo), McuFamily.Stm32F4));
        var sink = new Sink();
        sink.Run(engine, 100_000_000);
        Assert.True(sink.Serial.ToString().Contains("temp=943", StringComparison.Ordinal), $"{sink.Serial}\n{string.Join("\n", sink.Notices)}");
    }

    [Stm32Fact]
    public void H05_RCC_reinicia_I2C_con_START_pendiente()
    {
        var sink = Run("RccReset", """
            void setup() {
              Serial.begin(115200);
              RCC->APB1ENR |= RCC_APB1ENR_I2C1EN;
              I2C1->CR1 = 1; I2C1->CR1 = 0x101;
              RCC->APB1RSTR |= RCC_APB1RSTR_I2C1RST;
              RCC->APB1RSTR &= ~RCC_APB1RSTR_I2C1RST;
              Serial.print("reset="); Serial.print(I2C1->CR1); Serial.print(','); Serial.println(I2C1->SR1);
            }
            void loop() {}
            """);
        Assert.Contains("reset=0,0", sink.Serial.ToString(), StringComparison.Ordinal);
    }

    [Stm32Fact]
    public void H09_SPI_16_LSBFIRST_ordena_los_bytes_y_la_respuesta()
    {
        var sink = Run("Spi16", """
            void setup() {
              Serial.begin(115200);
              RCC->APB2ENR |= RCC_APB2ENR_SPI1EN;
              SPI1->CR1 = 0x8C4;
              SPI1->DR = 0x1234;
              Serial.print("spi="); Serial.println(SPI1->DR, HEX);
            }
            void loop() {}
            """);
        Assert.Equal(new uint[] { 0x34, 0x12 }, sink.Spi);
        Assert.Contains("spi=3412", sink.Serial.ToString(), StringComparison.Ordinal);
    }

    [Stm32Fact]
    public void H10_La_segunda_escritura_ADON_inicia_conversion()
    {
        var sink = Run("Adon", """
            void setup() {
              Serial.begin(115200);
              RCC->APB2ENR |= RCC_APB2ENR_ADC1EN;
              ADC1->CR2 = 0; ADC1->SQR3 = 16;
              ADC1->CR2 = 0x800001; delayMicroseconds(10);
              ADC1->CR2 = 0x800001;
              Serial.print("eoc="); Serial.println(ADC1->SR & 2);
            }
            void loop() {}
            """);
        Assert.Contains("eoc=2", sink.Serial.ToString(), StringComparison.Ordinal);
    }

    [Stm32Fact]
    public void H03_UART_respeta_un_GPIO_entre_dos_bytes()
    {
        const string source = "void setup(){Serial.begin(9600);pinMode(PA0,INPUT);} void loop(){if(Serial.available()){char c=Serial.read();Serial.print(c);Serial.println(digitalRead(PA0));}}";
        using var engine = new RenodeMcu("U1", new(Stm32Bench.Elf("RxOrder", source), McuFamily.Stm32F1));
        var sink = new Sink();
        sink.Run(engine, 100_000_000);
        engine.PostPinLevel(100_000_000, 0, false);
        engine.PostUartRx(110_000_000, 0, "ab"u8);
        engine.PostPinLevel(111_500_000, 0, true);
        sink.Run(engine, 130_000_000);
        Assert.True(sink.Serial.ToString().Contains("a0\r\nb1", StringComparison.Ordinal), $"{sink.Serial} ({string.Join(", ", sink.Times)})");
    }

    [Stm32Fact]
    public void H03_UART_no_anticipa_bytes_con_el_receptor_desactivado()
    {
        const string source = """
            bool disabled = false;
            void setup() { Serial.begin(9600); pinMode(PA0, INPUT); }
            void loop() {
              bool next = digitalRead(PA0);
              if (next != disabled) {
                disabled = next;
                if (disabled) USART1->CR1 &= ~USART_CR1_RE;
                else USART1->CR1 |= USART_CR1_RE;
                Serial.print(disabled ? "off" : "on");
              }
              if (Serial.available()) Serial.write(Serial.read());
            }
            """;
        using var engine = new RenodeMcu("U1", new(Stm32Bench.Elf("RxDisabled", source), McuFamily.Stm32F1));
        var sink = new Sink();
        sink.Run(engine, 100_000_000);
        engine.PostPinLevel(100_000_000, 0, false);
        engine.PostUartRx(110_000_000, 0, "ab"u8);
        // RE está apagado al comenzar el segundo byte; reabrirlo no debe rescatar un byte anticipado.
        engine.PostPinLevel(110_500_000, 0, true);
        engine.PostPinLevel(111_500_000, 0, false);
        sink.Run(engine, 130_000_000);
        Assert.Equal("offon", sink.Serial.ToString());
    }

    [Stm32Fact]
    public void H04_Wire_inmediato_usa_los_pines_que_acaba_de_configurar() => WireImmediate(false);

    [Stm32Fact]
    public void Nucleo_I2C3_llega_al_AHT20_del_circuito() => WireImmediate(true);

    private static void WireImmediate(bool nucleo)
    {
        string source = "#include <Wire.h>\n" + (nucleo ? "TwoWire bus(PC9,PA8);\n" : "#define bus Wire\n")
            + "void setup(){Serial.begin(115200);delay(100);bus.begin();bus.beginTransmission(0x38);Serial.println(bus.endTransmission());}void loop(){}";
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("U1", nucleo ? "Placa_Nucleo_F401RE" : "Placa_Blue_Pill"));
        c.Components.Add(new ComponentInstance("U2", "AHT20_BMP280"));
        foreach (var (a, b) in new[] { ("3V3", "VDD"), ("GND", "GND"), (nucleo ? "PC9" : "PB7", "SDA"), (nucleo ? "PA8" : "PB6", "SCL") })
            c.Connect(new PinRef("U1", a), new PinRef("U2", b));
        using var host = new Stm32Host().With("U1", Stm32Bench.Elf("WireImmediate", source, nucleo ? Stm32Bench.Nucleo : Stm32Bench.BluePill));
        using var live = new LiveSimulation(Stm32Bench.Catalog.Value) { Micros = host };
        live.Set(c);
        while ((live.Snapshot?.Time ?? 0) < 0.2) live.Advance(0.002);
        Assert.Null(host.Opened[0].Fault);
        Assert.Contains("0\r\n", live.Serial("U1"), StringComparison.Ordinal);
    }

    private static Sink Run(string name, string source)
    {
        using var engine = new RenodeMcu("U1", new(Stm32Bench.Elf(name, source), McuFamily.Stm32F1));
        var sink = new Sink();
        sink.Run(engine, 100_000_000);
        return sink;
    }

    private sealed class Sink : IMcuOutputSink, IMcuCallHandler
    {
        public Func<ulong, uint, uint, uint, (uint Status, uint Value)>? Call { get; init; }
        public StringBuilder Serial { get; } = new();
        public List<uint> Spi { get; } = [];
        public List<ulong> Times { get; } = [];
        public List<string> Notices { get; } = [];
        public void OnPinState(ulong t, PinState state) { }
        public void OnPwm(ulong t, in PwmDescriptor pwm) { }
        public void OnUartTx(ulong t, int uart, uint baud, uint frameNs, ReadOnlySpan<byte> bytes)
        {
            Times.Add(t);
            Serial.Append(Encoding.ASCII.GetString(bytes));
        }
        public void OnAdcConversion(ulong t, int row, int atten, int count, int microvolts) { }
        public void OnReset(ulong t, int reason) { }
        public void OnNotice(ulong t, int code, string text) => Notices.Add(text);
        public void OnUnknown(ulong t, ushort kind) { }
        public (uint Status, uint Value) OnCall(ulong t, uint kind, uint a, uint b)
        {
            if (Call is not null) return Call(t, kind, a, b);
            if (kind != CosimRecords.CallSpi) return (0, 0);
            Spi.Add(b & 255);
            return (0, Spi.Count == 1 ? 0x12u : 0x34u);
        }
        public void Run(RenodeMcu engine, ulong until)
        {
            for (ulong t = engine.ReachedNs + 1_000_000; t <= until; t += 1_000_000)
            {
                engine.Release(t, CosimLayout.WorldBits.None);
                Assert.NotNull(engine.Await(this));
                engine.ReadOutputs(this);
            }
            Assert.Null(engine.Fault);
        }
    }
}
