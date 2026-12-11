// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using Unicomp.Core.Code.MicroPython;
using Unicomp.Core.Cosim;
using Unicomp.Core.Rp2040;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests.Rp2040;

/// <summary>
/// MicroPython en el RP2040 propio con sus periféricos: el LED de GP25 con <c>machine.Pin</c>, el ADC (sensor de temperatura y GP26),
/// el I²C contra un dispositivo de las llamadas, el parpadeo por PIO del ejemplo de la documentación de MicroPython y los archivos del
/// micro por el REPL en crudo. Lo esperado sale de la hoja (§4.9 del ADC: V = 0,706 − (T − 27)·0,001721; §3 del PIO) y de los ciclos
/// del programa PIO.
/// </summary>
public sealed class Rp2040MicroPythonPerifericosTests(ITestOutputHelper output)
{
    private const ulong Ms = 1_000_000_000;

    /// <summary>El REPL del chip para el cliente en crudo de F7: avanza 5 ms de simulación cuando espera.</summary>
    private sealed class ChipLink(Rp2040Chip chip, RpTraceHost host) : IReplLink
    {
        private int _read;

        public double Now => chip.NowPs / 1e12;

        public void Write(ReadOnlySpan<byte> bytes) => chip.Usb.Send(bytes);

        public int Read(Span<byte> buffer)
        {
            int n = 0;
            var all = host.Uart;
            while (n < buffer.Length && _read < all.Count)
            {
                var u = all[_read++];
                if (u.Uart == 0) buffer[n++] = u.Value;
            }
            return n;
        }

        public void Idle() => chip.RunUntil(chip.NowPs + 5 * Ms);
    }

    private static string Run(Rp2040Chip chip, RpTraceHost host, string line) => Rp2040MicroPythonTests.Send(chip, host, line + "\r\n", "\r\n>>> ");

    [MicroPythonPicoFact]
    public void Pin_25_enciende_el_LED_de_la_placa()
    {
        var (chip, host) = Rp2040MicroPythonTests.Boot(output);
        Rp2040MicroPythonTests.Send(chip, host, "\r\n", ">>> ");
        Run(chip, host, "from machine import Pin");
        string reply = Run(chip, host, "led = Pin(25, Pin.OUT); led.value(1); print(led.value())");
        output.WriteLine(reply);
        Assert.Contains("\r\n1\r\n", reply);
        var last = host.Pins.Last(p => p.State.Gpio == 25).State;
        Assert.Equal(PinMode.GpioOutput, last.Mode);
        Assert.True(last.Level);
        Run(chip, host, "led.value(0)");
        Assert.False(host.Pins.Last(p => p.State.Gpio == 25).State.Level);
    }

    [MicroPythonPicoFact]
    public void El_ADC_lee_el_sensor_de_temperatura_y_GP26()
    {
        var (chip, host) = Rp2040MicroPythonTests.Boot(output);
        host.TemperatureC = 27;
        host.AnalogSource = (row, _) => row switch { 0 => 1.65, 4 => 3.3, _ => double.NaN };
        Rp2040MicroPythonTests.Send(chip, host, "\r\n", ">>> ");
        Run(chip, host, "import machine");
        string temp = Run(chip, host, "print(machine.ADC(4).read_u16())");
        string gp26 = Run(chip, host, "print(machine.ADC(26).read_u16())");
        output.WriteLine(temp + gp26);
        // 0,706 V de 3,3 V: ⌊0,706·4096/3,3⌉ = 876, que read_u16 lleva a 16 bits (876·16 + 876 >> 8 = 14019).
        Assert.Matches(@"\r\n1401[89]\r\n", temp);
        // 1,65 V: 2048 → 32776.
        Assert.Matches(@"\r\n3277[56]\r\n", gp26);
    }

    [MicroPythonPicoFact]
    public void El_I2C_encuentra_el_dispositivo_y_lee_sus_bytes()
    {
        var (chip, host) = Rp2040MicroPythonTests.Boot(output);
        int reads = 0;
        host.CallHandler = (kind, a, b) =>
        {
            if (kind != CosimRecords.CallI2c) return 0xFF;
            int address = (int)(a >> 8 & 0x7F), ev = (int)(a >> 16 & 0xFF);
            return ev switch
            {
                0 or 1 => address == 0x38 ? 0u : 1u,
                6 => (uint)(0x10 + reads++),
                _ => 0u,
            };
        };
        Rp2040MicroPythonTests.Send(chip, host, "\r\n", ">>> ");
        Run(chip, host, "from machine import I2C, Pin");
        Run(chip, host, "i2c = I2C(0, scl=Pin(1), sda=Pin(0), freq=100000)");
        string scan = Run(chip, host, "print(i2c.scan())");
        string read = Run(chip, host, "print(list(i2c.readfrom(0x38, 3)))");
        output.WriteLine(scan + read);
        Assert.Contains("[56]", scan);
        Assert.Contains("[16, 17, 18]", read);
        // Las transacciones van al bus 0 (I2C0) y SDA/SCL salen con las señales de I2CEXT0 en GP0/GP1.
        Assert.Contains(host.Calls, c => c.Kind == CosimRecords.CallI2c && (c.A & 0xFF) == 0 && (c.A >> 8 & 0x7F) == 0x38);
        Assert.Contains(host.Pins, p => p.State.Gpio == 0 && p.State.Signal == I2cBus.Signals[0].Sda);
        Assert.Contains(host.Pins, p => p.State.Gpio == 1 && p.State.Signal == I2cBus.Signals[0].Scl);
    }

    public const string PioBlink = """
        import rp2
        from machine import Pin
        @rp2.asm_pio(set_init=rp2.PIO.OUT_LOW)
        def blink():
            wrap_target()
            set(pins, 1)   [31]
            nop()          [31]
            nop()          [31]
            nop()          [31]
            nop()          [31]
            set(pins, 0)   [31]
            nop()          [31]
            nop()          [31]
            nop()          [31]
            nop()          [31]
            wrap()
        sm = rp2.StateMachine(0, blink, freq=2000, set_base=Pin(25))
        sm.active(1)
        """;

    [MicroPythonPicoFact]
    public void El_parpadeo_por_PIO_cambia_el_LED_cada_80_ms()
    {
        var (chip, host) = Rp2040MicroPythonTests.Boot(output);
        Rp2040MicroPythonTests.Send(chip, host, "\r\n", ">>> ");
        var repl = new RawRepl(new ChipLink(chip, host));
        repl.Enter();
        var result = repl.Execute(PioBlink);
        Assert.True(result.Ok, result.Error);
        repl.Leave();
        ulong from = chip.NowNs;
        chip.RunUntil(chip.NowPs + 1000 * Ms);
        var edges = host.Edges(25).Where(e => e.Ns >= from).ToList();
        output.WriteLine(string.Join(" ", edges.Select(e => $"{e.Ns / 1e6:0.000}{(e.Level ? "↑" : "↓")}")));
        // 5 instrucciones de 32 ciclos a 2000 Hz: 80 ms en alto y 80 en bajo (el divisor 125 MHz / 2000 = 62500 es exacto).
        Assert.True(edges.Count >= 10, $"GP25 cambió {edges.Count} veces en 1 s");
        for (int i = 1; i < edges.Count; i++)
            Assert.Equal(80_000_000ul, edges[i].Ns - edges[i - 1].Ns);
        Assert.Equal(PinMode.GpioOutput, host.Pins.Last(p => p.State.Gpio == 25).State.Mode);
    }

    [MicroPythonPicoFact]
    public void Los_archivos_del_micro_se_listan_suben_y_bajan()
    {
        var (chip, host) = Rp2040MicroPythonTests.Boot(output);
        Rp2040MicroPythonTests.Send(chip, host, "\r\n", ">>> ");
        var repl = new RawRepl(new ChipLink(chip, host));
        repl.Enter();
        var files = new ReplFiles(repl);
        string text = string.Concat(Enumerable.Range(0, 200).Select(i => $"línea {i}\n"));
        files.Put("/hola.txt", text);
        var list = files.List("/");
        output.WriteLine(string.Join(", ", list.Select(f => $"{f.Name} ({f.Size} B)")));
        Assert.Contains(list, f => f.Name == "hola.txt" && f.Size == Encoding.UTF8.GetByteCount(text));
        Assert.Equal(text, files.GetText("/hola.txt"));
        files.Delete("/hola.txt");
        Assert.DoesNotContain(files.List("/"), f => f.Name == "hola.txt");
        repl.Leave();
    }

    [MicroPythonPicoFact]
    public void PWM_Timer_hilo_en_el_segundo_nucleo_y_UART_responden()
    {
        var (chip, host) = Rp2040MicroPythonTests.Boot(output);
        Rp2040MicroPythonTests.Send(chip, host, "\r\n", ">>> ");
        var repl = new RawRepl(new ChipLink(chip, host));
        repl.Enter();
        var r =repl.Execute("""
            from machine import Pin, PWM, Timer, UART
            import _thread, time
            pwm = PWM(Pin(16), freq=1000, duty_u16=16384)
            n = [0]
            def tic(t): n[0] += 1
            tim = Timer(period=10, mode=Timer.PERIODIC, callback=tic)
            otro = [0]
            def hilo():
                for i in range(5):
                    otro[0] += 1
                    time.sleep_ms(10)
            _thread.start_new_thread(hilo, ())
            uart = UART(0, baudrate=9600, tx=Pin(0), rx=Pin(1))
            uart.write(b"hola")
            time.sleep_ms(200)
            tim.deinit()
            print(n[0], otro[0])
            """);
        Assert.True(r.Ok, r.Error);
        output.WriteLine(r.Output);
        var parts = r.Output.Trim().Split(' ');
        Assert.InRange(int.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture), 18, 22);
        Assert.Equal("5", parts[1]);
        Assert.True(chip.Core1.Instructions > 0, "el segundo núcleo no corrió");
        var pwm = host.Pwms.Last(p => p.Pwm.Gpio == 16).Pwm;
        Assert.True(pwm.Active);
        Assert.InRange(pwm.PeriodPs, 999_000_000ul, 1_001_000_000ul);
        Assert.InRange(pwm.Duty, 0.24, 0.26);
        // UART0 es la «UART 1» del monitor, a 9600 baudios.
        Assert.Equal("hola", host.Serial(1));
        Assert.Contains(host.Pins, p => p.State.Gpio == 0 && p.State.Signal == 17);
    }
}
