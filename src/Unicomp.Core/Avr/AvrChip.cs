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
    }

    public string Name { get; }

    public AvrCore Core { get; }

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

    /// <summary>Número de canales del ADC a pines de la frontera (canal → número de Arduino).</summary>
    public static int AdcGpio(int channel) => 14 + channel;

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
        Timer2 = new AvrTimer(c, new("Timer2", false, [0, 1, 8, 32, 64, 128, 256, 1024], 0xB0, 0xB1, 0xB2, 0xB3, 0xB4, 0x70, 0x37, VT2CompA, VT2CompB, VT2Ovf, 11, 3), Ports, _host.Pwm, Note);
        c.Attach(Timer0);
        c.Attach(Timer1);
        c.Attach(Timer2);
        Adc = new AvrAdc(c, VAdc, _host.Analog, () => _host.Vcc, Note);
        c.Attach(Adc);
        Usart0 = new AvrUsart(c, new(0xC6, 0xC0, 0xC1, 0xC2, 0xC4, 0xC5, VUsartRx, VUsartUdre, VUsartTx, Tx, Rx, 0), Ports,
            (cycle, baud, frame, b) => _host.UartByte(cycle, 0, baud, frame, b), Note);
        c.Attach(Usart0);
        Twi = new AvrTwi(c, VTwi, Ports, Sda, Scl, Call);
        c.Attach(Twi);
        Spi = new AvrSpi(c, VSpi, Ports, Sck, Mosi, Miso, Call);
        c.Attach(Spi);
        Eeprom = new AvrEeprom(c, VEeReady);
        c.Attach(Eeprom);
        c.SleepEnabled = () => (c.Data[0x53] & 1) != 0;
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

    /// <summary>El reinicio (encendido o RESET): CPU, periféricos y pines como los deja la hoja; la SRAM conserva lo que tenía.</summary>
    public void Reset()
    {
        Core.ResetCpu();
        Array.Clear(Core.Data, AvrCore.IoStart, AvrCore.ExtIoEnd - AvrCore.IoStart);
        Ports.Reset();
        Timer0.Reset();
        Timer1.Reset();
        Timer2.Reset();
        Adc.Reset();
        Usart0.Reset();
        Twi.Reset();
        Spi.Reset();
        Eeprom.Reset();
        Core.Reschedule();
    }

    /// <summary>El nivel del pin RESET de la placa: bajo para la CPU; al subir, el chip arranca de cero.</summary>
    public void SetResetPin(bool level)
    {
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
            if (until > Core.Cycle) Core.Cycle = until;
            return;
        }
        Core.Run(until);
    }

    /// <summary>Carga un programa en formato Intel HEX (el que deja arduino-cli).</summary>
    public void LoadHex(string text) => Core.LoadProgram(IntelHex.Parse(text));
}
