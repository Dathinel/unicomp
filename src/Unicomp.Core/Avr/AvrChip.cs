// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cosim;

namespace Unicomp.Core.Avr;

/// <summary>Lo que el chip necesita de fuera y lo que saca: pines, PWM, UART, avisos, llamadas de bus y la parte analógica.</summary>
public interface IAvrHost
{
    void PinChanged(ulong cycle, PinState state);

    void Pwm(ulong cycle, PwmDescriptor pwm);

    void UartByte(ulong cycle, int uart, uint baud, uint frameNs, byte value);

    void Notice(ulong cycle, string text);

    /// <summary>Una llamada síncrona de bus (I²C, SPI) en el ciclo dado; devuelve su valor.</summary>
    uint BusCall(ulong cycle, uint kind, uint a, uint b);

    /// <summary>La tensión (V, respecto a la masa del micro) del canal del ADC en ese ciclo; NaN si está al aire.</summary>
    double Analog(int channel, ulong cycle);

    /// <summary>AVcc: la tensión de la placa ahora.</summary>
    double Vcc { get; }
}

/// <summary>
/// Un megaAVR completo: la CPU y sus periféricos con el mapa del chip. Hoy, el ATmega328P (Uno y Nano) a 16 MHz; los pines de la
/// frontera son los números de Arduino (D0–D13 = 0–13, A0–A5 = 14–19, A6 y A7 del Nano = 20 y 21, solo analógicos).
/// shortcut: el reloj es de 16 MHz fijo (las placas Uno, Nano y Mega); otra frecuencia pide pasarla aquí y a los periféricos.
/// </summary>
public sealed class AvrChip
{
    public const double ClockHz = 16e6;

    /// <summary>Un ciclo en ps (62,5 ns).</summary>
    public const ulong CyclePs = 62_500;

    /// <summary>Instante de un ciclo en ns (hacia abajo).</summary>
    public static ulong CyclesToNs(ulong cycles) => cycles / 2 * 125 + cycles % 2 * 62;

    /// <summary>El primer ciclo en o después de <paramref name="ns"/>.</summary>
    public static ulong NsToCycles(ulong ns) => ns / 125 * 2 + (ns % 125 == 0 ? 0ul : ns % 125 <= 62 ? 1ul : 2ul);

    // Vectores del ATmega328P (número de vector, dirección en palabras = 2·n).
    public const int VInt0 = 1, VInt1 = 2, VPcint0 = 3, VPcint1 = 4, VPcint2 = 5, VWdt = 6, VT2CompA = 7, VT2CompB = 8, VT2Ovf = 9, VT1Capt = 10,
        VT1CompA = 11, VT1CompB = 12, VT1Ovf = 13, VT0CompA = 14, VT0CompB = 15, VT0Ovf = 16, VSpi = 17, VUsartRx = 18, VUsartUdre = 19,
        VUsartTx = 20, VAdc = 21, VEeReady = 22, VAnaComp = 23, VTwi = 24, VSpmReady = 25;

    /// <summary>Los pines del Uno y el Nano: el número de la frontera es el de Arduino.</summary>
    public const int Sda = 18, Scl = 19, Sck = 13, Mosi = 11, Miso = 12, Tx = 1, Rx = 0;

    private readonly IAvrHost _host;
    private readonly HashSet<string> _notices = [];

    private AvrChip(IAvrHost host, string name, AvrCore core)
    {
        (_host, Name, Core) = (host, name, core);
        Spm = new AvrSpm(core, core.Vectors == 26 ? VSpmReady : 40);
        core.SelfProgramming = Spm;
        core.Attach(Spm);
        core.MapIo(0x54, _ => _resetFlags, (_, v) => _resetFlags &= v);
    }

    private byte _resetFlags = 1; // PORF; las demás causas se acumulan hasta escribir cero.

    public string Name { get; }

    public AvrCore Core { get; }

    public AvrSpm Spm { get; }

    public AvrPorts Ports { get; private set; } = null!;

    public AvrTimer Timer0 { get; private set; } = null!;

    public AvrTimer Timer1 { get; private set; } = null!;

    public AvrTimer Timer2 { get; private set; } = null!;

    public AvrAdc Adc { get; private set; } = null!;

    public AvrUsart Usart0 { get; private set; } = null!;

    public AvrTwi Twi { get; private set; } = null!;

    public AvrSpi Spi { get; private set; } = null!;

    public AvrEeprom Eeprom { get; private set; } = null!;

    /// <summary>El pin RESET está bajo: la CPU no corre (y los pines quedan como en el reinicio).</summary>
    public bool HeldInReset { get; private set; }

    /// <summary>Los registros de E/S con efectos al leerse o escribirse desde fuera (UDR de cada USART, SPDR, SPSR): gdb no los toca.</summary>
    public IReadOnlySet<int> SideEffectRegisters => _effects;

    private readonly HashSet<int> _effects = [0x4D, 0x4E];

    /// <summary>Todos los temporizadores (0, 1, 2 y, en el 2560, 3, 4 y 5).</summary>
    public IReadOnlyList<AvrTimer> Timers => _timers;

    /// <summary>Las USART (una en el 328P, cuatro en el 2560): el índice es el de la UART de la frontera.</summary>
    public IReadOnlyList<AvrUsart> Usarts => _usarts;

    private readonly List<AvrTimer> _timers = [];
    private readonly List<AvrUsart> _usarts = [];

    /// <summary>La fila de la pista analógica con AVcc (la siguiente a los canales del ADC: 8 en el 328P, 16 en el 2560).</summary>
    public int SupplyRow { get; private set; } = 8;

    /// <summary>El ATmega2560 (placa Mega 2560): 256 KiB de flash con PC de 17 bits, 8 KiB de SRAM, puertos A–L, seis temporizadores, cuatro USART, 16 canales del ADC.</summary>
    public static AvrChip Atmega2560(IAvrHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        var core = new AvrCore(256 * 1024, 0x2200, 57, 4096, 0x200);
        var chip = new AvrChip(host, "ATmega2560", core);
        chip.Build2560();
        chip.Reset();
        return chip;
    }

    public static AvrChip Atmega328P(IAvrHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        var core = new AvrCore(32 * 1024, 0x900, 26, 1024);
        var chip = new AvrChip(host, "ATmega328P", core);
        chip.Build328P();
        chip.Reset();
        return chip;
    }

    private void Note(string text)
    {
        if (_notices.Add(text)) _host.Notice(Core.Cycle, text);
    }

    private uint Call(uint kind, uint a, uint b) => _host.BusCall(Core.Cycle, kind, a, b);

    private void Build328P()
    {
        var c = Core;
        Ports = new AvrPorts(c,
        [
            new('B', 0x23, [8, 9, 10, 11, 12, 13, -1, -1], 0, 0x6B),
            new('C', 0x26, [14, 15, 16, 17, 18, 19, -1, -1], 1, 0x6C),
            new('D', 0x29, [0, 1, 2, 3, 4, 5, 6, 7], 2, 0x6D),
        ], 22, [(2, VInt0), (3, VInt1)], [VPcint0, VPcint1, VPcint2], _host.PinChanged);
        c.Attach(Ports);
        int[] p01 = [0, 1, 8, 64, 256, 1024, 0, 0];
        Timer0 = new AvrTimer(c, new("Timer0", false, p01, 0x44, 0x45, 0x46, 0x47, 0x48, 0x6E, 0x35, VT0CompA, VT0CompB, VT0Ovf, 6, 5), Ports, _host.Pwm, Note);
        Timer1 = new AvrTimer(c, new("Timer1", true, p01, 0x80, 0x81, 0x84, 0x88, 0x8A, 0x6F, 0x36, VT1CompA, VT1CompB, VT1Ovf, 9, 10, 0x86, 0x82, VT1Capt), Ports, _host.Pwm, Note);
        Timer2 = new AvrTimer(c, new("Timer2", false, [0, 1, 8, 32, 64, 128, 256, 1024], 0xB0, 0xB1, 0xB2, 0xB3, 0xB4, 0x70, 0x37, VT2CompA, VT2CompB, VT2Ovf, 11, 3, Assr: 0xB6), Ports, _host.Pwm, Note);
        c.Attach(Timer0);
        c.Attach(Timer1);
        c.Attach(Timer2);
        _timers.AddRange([Timer0, Timer1, Timer2]);
        Adc = new AvrAdc(c, VAdc, _host.Analog, () => _host.Vcc, Note);
        c.Attach(Adc);
        Usart0 = new AvrUsart(c, new(0xC6, 0xC0, 0xC1, 0xC2, 0xC4, 0xC5, VUsartRx, VUsartUdre, VUsartTx, Tx, Rx, 0), Ports,
            (cycle, baud, frame, b) => _host.UartByte(cycle, 0, baud, frame, b), Note);
        c.Attach(Usart0);
        _usarts.Add(Usart0);
        _effects.Add(0xC6);
        Twi = new AvrTwi(c, VTwi, Ports, Sda, Scl, Call);
        c.Attach(Twi);
        Spi = new AvrSpi(c, VSpi, Ports, Sck, Mosi, Miso, Call);
        c.Attach(Spi);
        Eeprom = new AvrEeprom(c, VEeReady);
        c.Attach(Eeprom);
        c.SleepEnabled = () => (c.Data[0x53] & 1) != 0;
        FreezeTimersAsleep();
        // Tabla 9-1 de la hoja: en Power-down y Standby solo despiertan INT0/1, PCINT, TWI y WDT; en Power-save y Extended Standby, además el Timer2.
        // shortcut: los relojes de los temporizadores siguen contando dormidos (en el chip se paran) y no se suman los 4 ciclos de despertar.
        const ulong Async = 1ul << VInt0 | 1ul << VInt1 | 1ul << VPcint0 | 1ul << VPcint1 | 1ul << VPcint2 | 1ul << VWdt | 1ul << VTwi;
        const ulong T2 = 1ul << VT2CompA | 1ul << VT2CompB | 1ul << VT2Ovf;
        // En ADC Noise Reduction, además el Timer2, el ADC, EE_READY y SPM_READY (ni Timer0/1 ni la USART ni el SPI).
        const ulong Adcnr = Async | T2 | 1ul << VAdc | 1ul << VEeReady | 1ul << VSpmReady;
        c.WakeMask = () => ((c.Data[0x53] >> 1) & 7) switch { 1 => Adcnr, 2 or 6 => Async, 3 or 7 => Async | T2, _ => ulong.MaxValue };
        // Reservados del mapa de E/S del 328P: leen 0 y no guardan lo escrito.
        foreach (int a in (int[])[0x51, 0x52, 0x56, 0x58, 0x59, 0x5A, 0x5B, 0x5C, 0x62, 0x63, 0x65, 0x67, 0x6A, 0x71, 0x72, 0x73, 0x74, 0x75, 0x76, 0x77, 0x7D, 0x83, 0x8C, 0x8D, 0x8E, 0x8F, 0xB5, 0xB7, 0xBE, 0xBF, 0xC3, 0xC7])
            c.MapIo(a, _ => 0, (_, _) => { });
        c.MapIo(0x64, a => c.Data[a], (a, v) =>
        {
            c.Data[a] = v;
            if (v != 0) Note("PRR: apagar periféricos para ahorrar no está emulado; siguen funcionando");
        });
        c.MapIo(0x60, a => c.Data[a], (a, v) =>
        {
            c.Data[a] = (byte)(v & ~0x80);
            if ((v & 0x48) != 0) Note("El perro guardián (WDT) no está emulado: el programa sigue sin reiniciarse ni interrumpirse");
        });
        c.MapIo(0x61, a => c.Data[a], (a, v) =>
        {
            if ((v & 0x80) == 0 && (v & 0x0F) != 0) Note("CLKPR: dividir el reloj no está emulado; el micro sigue a 16 MHz");
        });
    }

    private void Build2560()
    {
        var c = Core;
        c.MapIo(0x5B, a => c.Data[a], (a, v) => c.Data[a] = (byte)(v & 3));
        SupplyRow = 16;
        // Los pines de la placa Mega 2560 (variants/mega/pins_arduino.h): D0–D53 y A0–A15 = 54–69, por puerto y bit.
        static int[] P(params int[] gpios) => gpios;
        Ports = new AvrPorts(c,
        [
            new('A', 0x20, P(22, 23, 24, 25, 26, 27, 28, 29)),
            new('B', 0x23, P(53, 52, 51, 50, 10, 11, 12, 13), 0, 0x6B),
            new('C', 0x26, P(37, 36, 35, 34, 33, 32, 31, 30)),
            new('D', 0x29, P(21, 20, 19, 18, -1, -1, -1, 38)),
            new('E', 0x2C, P(0, 1, -1, 5, 2, 3, -1, -1), 1, 0x6C, [0, -1, -1, -1, -1, -1, -1, -1]),
            new('F', 0x2F, P(54, 55, 56, 57, 58, 59, 60, 61)),
            new('G', 0x32, P(41, 40, 39, -1, -1, 4, -1, -1)),
            new('H', 0x100, P(17, 16, -1, 6, 7, 8, 9, -1)),
            new('J', 0x103, P(15, 14, -1, -1, -1, -1, -1, -1), 1, 0x6C, [1, 2, 3, 4, 5, 6, 7, -1]),
            new('K', 0x106, P(62, 63, 64, 65, 66, 67, 68, 69), 2, 0x6D),
            new('L', 0x109, P(49, 48, 47, 46, 45, 44, 43, 42)),
        ], 70, [(21, 1), (20, 2), (19, 3), (18, 4), (2, 5), (3, 6)], [9, 10, 11], _host.PinChanged, eicrb: 0x6A);
        c.Attach(Ports);
        int[] p = [0, 1, 8, 64, 256, 1024, 0, 0];
        AvrTimer T(AvrTimer.Spec spec)
        {
            var t = new AvrTimer(c, spec, Ports, _host.Pwm, Note);
            c.Attach(t);
            _timers.Add(t);
            return t;
        }
        // Vectores del ATmega2560 (tabla 14-1): T2 13–15, T1 16–20, T0 21–23, T3 31–35, T4 41–45, T5 46–50; OCnA/B/C en sus pines.
        Timer0 = T(new("Timer0", false, p, 0x44, 0x45, 0x46, 0x47, 0x48, 0x6E, 0x35, 21, 22, 23, 13, 4));
        Timer1 = T(new("Timer1", true, p, 0x80, 0x81, 0x84, 0x88, 0x8A, 0x6F, 0x36, 17, 18, 20, 11, 12, 0x86, 0x82, 16, 0x8C, 19, 13));
        Timer2 = T(new("Timer2", false, [0, 1, 8, 32, 64, 128, 256, 1024], 0xB0, 0xB1, 0xB2, 0xB3, 0xB4, 0x70, 0x37, 13, 14, 15, 10, 9, Assr: 0xB6));
        T(new("Timer3", true, p, 0x90, 0x91, 0x94, 0x98, 0x9A, 0x71, 0x38, 32, 33, 35, 5, 2, 0x96, 0x92, 31, 0x9C, 34, 3));
        T(new("Timer4", true, p, 0xA0, 0xA1, 0xA4, 0xA8, 0xAA, 0x72, 0x39, 42, 43, 45, 6, 7, 0xA6, 0xA2, 41, 0xAC, 44, 8));
        T(new("Timer5", true, p, 0x120, 0x121, 0x124, 0x128, 0x12A, 0x73, 0x3A, 47, 48, 50, 46, 45, 0x126, 0x122, 46, 0x12C, 49, 44));
        Adc = new AvrAdc(c, 29, _host.Analog, () => _host.Vcc, Note, mega: true);
        c.Attach(Adc);
        // USART0–3: registros, vectores (RX, UDRE = RX + 1, TX) y pines TX/RX.
        (int Base, int Rx, int Tx, int TxPin, int RxPin)[] usarts = [(0xC0, 25, 27, 1, 0), (0xC8, 36, 38, 18, 19), (0xD0, 51, 53, 16, 17), (0x130, 54, 56, 14, 15)];
        for (int i = 0; i < usarts.Length; i++)
        {
            var (b, rx, tx, txPin, rxPin) = usarts[i];
            int index = i;
            var u = new AvrUsart(c, new(b + 6, b, b + 1, b + 2, b + 4, b + 5, rx, rx + 1, tx, txPin, rxPin, i), Ports,
                (cycle, baud, frame, v) => _host.UartByte(cycle, index, baud, frame, v), Note);
            c.Attach(u);
            _usarts.Add(u);
            _effects.Add(b + 6);
        }
        Usart0 = _usarts[0];
        Twi = new AvrTwi(c, 39, Ports, 20, 21, Call);
        c.Attach(Twi);
        Spi = new AvrSpi(c, 24, Ports, 52, 51, 50, Call);
        c.Attach(Spi);
        Eeprom = new AvrEeprom(c, 30);
        c.Attach(Eeprom);
        c.SleepEnabled = () => (c.Data[0x53] & 1) != 0;
        Ports.AsyncEdgeInts = 4;
        FreezeTimersAsleep();
        // Despertar como en el 328P (tabla 11-1 del 2560): INT0–7, PCINT, WDT y TWI; Timer2 en Power-save; ADC y EEPROM en ADCNR.
        const ulong Async = 0x1FEul | 1ul << 9 | 1ul << 10 | 1ul << 11 | 1ul << 12 | 1ul << 39;
        const ulong T2m = 1ul << 13 | 1ul << 14 | 1ul << 15;
        const ulong Adcnr = Async | T2m | 1ul << 29 | 1ul << 30 | 1ul << 40;
        c.WakeMask = () => ((c.Data[0x53] >> 1) & 7) switch { 1 => Adcnr, 2 or 6 => Async, 3 or 7 => Async | T2m, _ => ulong.MaxValue };
        foreach (int a in (int[])[0x64, 0x65])
            c.MapIo(a, x => c.Data[x], (x, v) =>
            {
                c.Data[x] = v;
                if (v != 0) Note("PRR: apagar periféricos para ahorrar no está emulado; siguen funcionando");
            });
        c.MapIo(0x60, a => c.Data[a], (a, v) =>
        {
            c.Data[a] = (byte)(v & ~0x80);
            if ((v & 0x48) != 0) Note("El perro guardián (WDT) no está emulado: el programa sigue sin reiniciarse ni interrumpirse");
        });
        c.MapIo(0x61, a => c.Data[a], (a, v) =>
        {
            if ((v & 0x80) == 0 && (v & 0x0F) != 0) Note("CLKPR: dividir el reloj no está emulado; el micro sigue a 16 MHz");
        });
    }

    /// <summary>
    /// El único punto que para y reanuda los relojes al dormir: todos los periféricos con reloj se paran salvo los que la tabla 9-1 del
    /// 328P (11-1 del 2560) deja correr en ese modo (<see cref="Runs"/>), y al despertar (o con un reset dormido) vuelven todos.
    /// </summary>
    private void FreezeTimersAsleep()
    {
        var c = Core;
        // La hoja (External Interrupts): «recognition of falling or rising edge interrupts on INT0 or INT1 requires the presence of an
        // I/O clock» (328P; en el 2560 lo mismo para INT7:4, e INT3:0 se registran de forma asíncrona).
        // Con RESET bajo la lógica está retenida: tampoco se registra ningún flanco.
        Ports.IoClock = () => !HeldInReset && (!c.Sleeping || ((c.Data[0x53] >> 1) & 7) is 0 or 4 or 5);
        Ports.InReset = () => HeldInReset;
        MapGtccr();
        c.SleepChanged = asleep =>
        {
            int sm = (c.Data[0x53] >> 1) & 7;
            foreach (var p in c.Peripherals)
            {
                if (!asleep) p.Thaw();
                else if (!Runs(p, sm)) p.Freeze();
            }
            // El detector de flanco de INT vuelve a muestrear con clkI/O: un flanco que pasó parado se ve ahora.
            if (!asleep)
            {
                Ports.IoClockResumed();
                Spm.CpuResumed();
            }
            if (asleep && sm is 4 or 5) Note($"SMCR: el modo de reposo SM = {sm} está reservado en la hoja; se trata como Idle");
            // «If the ADC is enabled, a conversion starts automatically when this mode is entered» (ADC Noise Reduction Mode); con una
            // fuente de despertar ya pendiente el SLEEP no llega a dormir y no entra en el modo.
            if (asleep && sm == 1 && (c.PendingIrqs & c.WakeMask()) == 0) Adc.StartOnNoiseReduction();
        };
    }

    /// <summary>
    /// Si el periférico sigue en el modo de reposo SM (tabla 9-1 / 11-1). Idle (0) y los reservados (4 y 5, como Idle también para
    /// despertar): todo. ADC Noise Reduction (1): clkI/O parado, sigue clkADC: el ADC. Power-down, Power-save, Standby y Extended Standby:
    /// nada con reloj de la tabla. Siempre: los puertos (INT y PCINT no tienen reloj) y la EEPROM, que se temporiza con su oscilador
    /// («When entering Power-down sleep mode while an EEPROM write operation is active, the EEPROM write operation will continue, and
    /// will complete before the Write Access time has passed»), y el Timer2 asíncrono (AS2) donde corre clkASY: ADC Noise Reduction,
    /// Power-save y Extended Standby. La cola de entrada de la TWI esclava también corre sin clkI/O: presenta la dirección en su sello.
    /// </summary>
    private static bool Runs(AvrPeripheral p, int sm) => sm is 0 or 4 or 5 || p is AvrPorts or AvrEeprom or AvrSpm or AvrTwi.SlaveInput || (sm == 1 && p is AvrAdc)
        || (sm is 1 or 3 or 7 && p is AvrTimer { Asynchronous: true });

    private byte _gtccr;

    /// <summary>
    /// GTCCR (hoja, «General Timer/Counter Control Register»): PSRSYNC reinicia el preescalador de los temporizadores síncronos (0 y 1;
    /// en el 2560 también 3, 4 y 5) y PSRASY el del Timer2; con TSM a 1 los bits PSR se quedan y su preescalador queda parado en reinicio
    /// hasta que TSM vuelve a 0, cuando bajan y los temporizadores empiezan a la vez.
    /// </summary>
    private void MapGtccr()
    {
        Core.MapIo(0x43, _ => _gtccr, (_, v) =>
        {
            bool tsm = (v & 0x80) != 0;
            foreach (var t in _timers)
                if ((t == Timer2 ? v & 2 : v & 1) != 0) t.ResetPrescaler(tsm);
            if (!tsm)
            {
                foreach (var t in _timers) t.ReleasePrescaler();
                _gtccr = 0;
            }
            else _gtccr = (byte)(0x80 | (_gtccr & 3) | (v & 3));
        });
    }

    /// <summary>El reinicio (encendido o RESET): CPU, periféricos y pines como los deja la hoja; la SRAM conserva lo que tenía.</summary>
    public void Reset()
    {
        // Un reset dormido despierta los relojes: nada queda parado a medias.
        foreach (var p in Core.Peripherals) p.Thaw();
        Core.ResetCpu();
        _gtccr = 0;
        Array.Clear(Core.Data, AvrCore.IoStart, Core.IoEnd - AvrCore.IoStart);
        Ports.Reset();
        foreach (var t in _timers) t.Reset();
        Adc.Reset();
        foreach (var u in _usarts) u.Reset();
        Twi.Reset();
        Spi.Reset();
        Eeprom.Reset(_host.Vcc >= 2.7);
        Spm.Reset(_host.Vcc >= 2.7);
        Core.Reschedule();
    }

    /// <summary>El nivel del pin RESET de la placa: bajo para la CPU; al subir, el chip arranca de cero.</summary>
    public void SetResetPin(bool level, bool? brownout = null)
    {
        if (!level)
        {
            bool powerLost = brownout ?? _host.Vcc < 2.7;
            _resetFlags |= powerLost ? (byte)4 : (byte)2;
            if (powerLost)
            {
                Eeprom.Reset(powered: false);
                Spm.Reset(powered: false);
            }
        }
        if (!level && !HeldInReset)
        {
            HeldInReset = true;
            Reset();
        }
        else if (level && HeldInReset)
        {
            HeldInReset = false;
            Reset();
        }
    }

    /// <summary>Corre hasta el ciclo <paramref name="until"/> (los periféricos siguen aunque RESET esté bajo, que no tienen nada que hacer).</summary>
    public void Run(ulong until)
    {
        if (HeldInReset)
        {
            if (_host.Vcc < 2.7)
            {
                Eeprom.Reset(powered: false);
                Spm.Reset(powered: false);
            }
            // Con RESET bajo el pin sigue al mundo en su ciclo (sin banderas: IoClock y InReset lo impiden), no de golpe al soltarlo.
            Ports.ApplyInputs(until);
            if (Eeprom.Next <= until)
            {
                Core.Hold(Eeprom.Next);
                Eeprom.OnEvent(Eeprom.Next);
                Core.Reschedule();
            }
            if (Spm.Next <= until)
            {
                Core.Hold(Spm.Next);
                Spm.OnEvent(Spm.Next);
                Core.Reschedule();
            }
            Core.Hold(until);
            return;
        }
        Core.Run(until);
    }

    /// <summary>Carga un programa en formato Intel HEX (el que deja arduino-cli).</summary>
    public void LoadHex(string text) => Core.LoadProgram(IntelHex.Parse(text));
}
