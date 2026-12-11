// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Simulation;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Cosim;

/// <summary>
/// La frontera de pines de un ESP32 emulado contra el MNA (§2.4.7). Las salidas del firmware reestampan su <see cref="McuPins"/>;
/// las entradas pasan de tensión a nivel con histéresis (sube por encima de 0,75·VDD, baja por debajo de 0,25·VDD) y cada cambio
/// sale como flanco con el sello del cruce interpolado en el paso, o con el del dispositivo que lo conmutó si el nodo no tiene
/// condensadores (el comparador del KY-024). La pista analógica son las tensiones de las 18 entradas del ADC respecto a la masa
/// del micro. Las llamadas de bus van al <see cref="I2cBus"/>. Los avisos de la frontera quedan en <see cref="Warnings"/>.
/// </summary>
public sealed class CircuitMcuPort : IMcuPort
{
    private static readonly CultureInfo Es = Unicomp.Core.Mechanics.SpanishNumbers.Culture;
    private const double VihRatio = 0.75, VilRatio = 0.25;
    /// <summary>Detector de caída del IDF por omisión (nivel 0). (Verificar con el núcleo 3.3.12.)</summary>
    public const double BrownoutVolts = 2.43;

    private readonly Simulator _sim;
    private readonly Devices.DeviceBank _devices;
    private readonly McuPins _pins;
    private readonly string _reference;
    private readonly int _gnd, _vdd, _en;
    private readonly int[] _index;
    private readonly bool[] _level, _sent, _floating;
    private readonly double[] _prev;
    private readonly ulong?[] _pendingEnable;
    // Un aviso por causa (la clave no lleva cifras): una alimentación que oscila actualiza su texto en vez de sumar avisos.
    private readonly List<(string Key, string Text)> _warnings = [];
    private Dictionary<int, (List<ITimedSwitch> Devices, bool Capacitive)>? _timed;
    private readonly Dictionary<int, (double Seconds, int Age)> _deviceSwitch = [];
    // Las tres UART (U0, U1, U2): su señal en el GPIO matrix y el GPIO de su TX y de su RX según los PIN_STATE del micro.
    // La cuarta es la USART3 de la Mega 2560 (255: una señal que el ESP32 no usa).
    private static readonly int[] UartSignals = [14, 17, 198, 255];
    private readonly int[] _uartTx = [-1, -1, -1, -1], _uartRx = [-1, -1, -1, -1];
    private readonly List<(int Uart, byte[] Bytes)> _serialIn = [];
    private bool _primed, _busCalls;
    private bool _resetBrownout;
    private readonly string? _mac;
    private Radio.McuRadioNode? _radio;

    public CircuitMcuPort(CircuitSimulation simulation, string reference, I2cBus? i2c = null, string? board = null, string? mac = null, McuFamily? family = null,
        string? boardLed = null, bool boardLedActiveLow = false)
    {
        _ledActiveLow = boardLedActiveLow;
        Family = family ?? McuFamily.Esp32;
        _ledGpio = boardLed is null ? -1 : Family.Gpio(boardLed) ?? -1;
        board ??= Family.Name;
        int count = Family.PinCount;
        (_index, _level, _sent, _prev, _floating, _pendingEnable) = (new int[count], new bool[count + 1], new bool[count + 1], new double[count + 1], new bool[count], new ulong?[count]);
        ArgumentNullException.ThrowIfNull(simulation);
        ArgumentException.ThrowIfNullOrEmpty(reference);
        if (!simulation.Elements.TryGetValue(reference, out var e) || e is not McuPins pins)
            throw new ArgumentException($"{reference} no está emulado en esta simulación.", nameof(reference));
        (_sim, _pins, _reference, I2c, Board, _devices, _mac) = (simulation.Simulator, pins, reference, i2c, board, simulation.Devices, mac);
        (_gnd, _vdd, _en) = (pins.Nodes[0], pins.Nodes[1], pins.Nodes[2]);
        Array.Fill(_index, -1);
        for (int i = 0; i < pins.Gpios.Count; i++) _index[pins.Gpios[i]] = i;
        var touched = new Dictionary<int, int>();
        foreach (var el in _sim.Elements)
        {
            if (el == pins) continue;
            foreach (int n in el.Nodes.Distinct()) touched[n] = touched.GetValueOrDefault(n) + 1;
        }
        for (int g = 0; g < Pins; g++)
            _floating[g] = _index[g] < 0 || (pins.Nodes[3 + _index[g]] != 0 && !touched.ContainsKey(pins.Nodes[3 + _index[g]]));
        foreach (var (pin, gpio) in new[] { ("TX", Family.UsbTx), ("RX", Family.UsbRx) })
            if (gpio >= 0 && _index[gpio] >= 0 && !_floating[gpio])
                Warn($"{pin} ({Family.Label(gpio)}) de {reference} va al puente USB de la placa (UART0): conectarlo a otra cosa choca con el monitor serie");
        foreach (string flash in new[] { "CLK", "SD0", "SD1", "SD2", "SD3", "CMD" })
            if (simulation.Nodes.TryNode(new Circuit.PinRef(reference, flash), out int n) && touched.ContainsKey(n))
                Warn($"{flash} de {reference} es de la flash (G6–G11): no es del montaje y conectarlo deja al ESP32 sin arrancar");
        // La holgura de lazo rápido (§2.4.4) la declara el modelo que cuelga del GPIO; con varios, la más estricta.
        foreach (var d in _devices.Entries)
        {
            if (d.Model.Info.SlackMicros is not double slack) continue;
            foreach (var p in d.Model.Info.Pins)
                for (int i = 0; i < pins.Gpios.Count; i++)
                    if (pins.Nodes[3 + i] == d.Node(p) && pins.Nodes[3 + i] != 0)
                        Slack[pins.Gpios[i]] = Math.Min(Slack.GetValueOrDefault(pins.Gpios[i], slack), slack);
        }
        // Los pines de bus que el módulo atiende por llamadas (layout 1.2): la línea de 1-Wire y el CS de cada dispositivo SPI.
        foreach (var d in _devices.Entries)
            foreach (var p in d.Model.Info.Pins.Where(p => p.Role is Devices.DevicePinRole.OneWire or Devices.DevicePinRole.SpiCs))
                for (int i = 0; i < pins.Gpios.Count; i++)
                    if (pins.Nodes[3 + i] == d.Node(p) && pins.Nodes[3 + i] != 0 && pins.Gpios[i] < 128)
                    {
                        if (p.Role == Devices.DevicePinRole.OneWire) OneWirePins |= UInt128.One << pins.Gpios[i];
                        else SpiCsPins |= UInt128.One << pins.Gpios[i];
                    }
        _devices.UartSent += (node, _, bytes) =>
        {
            for (int u = 0; u < UartSignals.Length; u++)
                if (GpioNode(_uartRx[u]) is int rxNode and > 0 && rxNode == node) _serialIn.Add((u, bytes));
        };
    }

    /// <summary>Los de abajo de <see cref="OneWirePins"/> (el ESP32 no pasa del 39).</summary>
    public ulong OneWireMask => (ulong)OneWirePins;

    public UInt128 OneWirePins { get; }

    public ulong SpiCsMask => (ulong)SpiCsPins;

    public UInt128 SpiCsPins { get; private set; }

    /// <summary>
    /// Los micros del montaje que pueden ser esclavos SPI (también este mismo, con otro de sus SPI): su puerto y su esclavo. El maestro los
    /// encuentra por las redes de su CS, su SCK y su RX.
    /// </summary>
    public Func<IEnumerable<(CircuitMcuPort Port, ISpiTarget Target)>>? SpiMicros { get; set; }

    /// <summary>Los pines de este micro en esa red avisan de sus flancos por llamadas (el CS de un micro esclavo). Antes de la primera corrida.</summary>
    public void AddSpiCsNode(int node)
    {
        if (node <= 0) return;
        for (int i = 0; i < _pins.Gpios.Count; i++)
            if (_pins.Nodes[3 + i] == node && _pins.Gpios[i] < 128) SpiCsPins |= UInt128.One << _pins.Gpios[i];
    }

    public void UseBusCalls()
    {
        _busCalls = true;
        for (int g = 0; g < Pins; g++)
            if (g < 128 && (((OneWirePins | SpiCsPins) >> g) & UInt128.One) != 0) _devices.SetSync(GpioNode(g));
    }

    /// <summary>Layout 1.3: el Wi-Fi del micro entra en el concentrador del montaje con la MAC de su eFuse.</summary>
    public void UseNet()
    {
        if (_radio is null && _mac is not null) _radio = new Radio.McuRadioNode(_devices.Radio, _reference, _mac);
    }

    public void NetTx(ulong emittedNs, ReadOnlySpan<byte> frame) => _radio?.Transmit(emittedNs, frame);

    public void CollectNet(List<Radio.McuNetFrame> into) => _radio?.Take(into);

    /// <summary>Los pines que el micro tiene ahora como TX y RX de la UART <paramref name="uart"/> (−1 si ninguno).</summary>
    public (int Tx, int Rx) UartPins(int uart) => uart >= 0 && uart < _uartTx.Length ? (_uartTx[uart], _uartRx[uart]) : (-1, -1);

    public IReadOnlyList<(int Uart, byte[] Bytes)> TakeSerialIn()
    {
        if (_serialIn.Count == 0) return [];
        var taken = _serialIn.ToArray();
        _serialIn.Clear();
        return taken;
    }

    public string Board { get; }

    /// <summary>La familia del micro: nombres de pines, alimentación, pista analógica.</summary>
    public McuFamily Family { get; }

    public int Uarts => Family.Uarts;

    /// <summary>Cuántos números de pin tiene el micro.</summary>
    public int PinCount => Family.PinCount;

    private int Pins => Family.PinCount;

    /// <summary>En el ESP32, los GPIO que existen; en el AVR, los que saca la placa.</summary>
    public bool HasPin(int gpio) => Family == McuFamily.Esp32 ? CosimLayout.Exists(gpio) : gpio >= 0 && gpio < Pins && _index[gpio] >= 0;

    /// <summary>El micro del montaje (U1).</summary>
    public string Reference => _reference;

    public I2cBus? I2c { get; }

    /// <summary>Holguras de lazos rápidos por GPIO (µs): las ponen los modelos con 1-Wire o DHT (F4) o la red (por omisión 20 µs).</summary>
    public Dictionary<int, double> Slack { get; } = [];

    public IReadOnlyList<string> Warnings => [.. _warnings.Select(w => w.Text)];

    /// <summary>Lo que el micro escribió por UART, en orden (uart, bytes) con el instante del mundo.</summary>
    public event Action<ulong, int, uint, ReadOnlyMemory<byte>>? Serial;

    private void Warn(string text) => Warn(text, text);

    private void Warn(string key, string text)
    {
        int i = _warnings.FindIndex(w => w.Key == key);
        if (i >= 0) _warnings[i] = (key, text);
        else _warnings.Add((key, text));
    }

    private double Vdd => _sim.Voltage(_vdd) - _sim.Voltage(_gnd);

    /// <summary>RX0 (G3) sin nada del montaje lo lleva el puente USB de la placa, en reposo alto: no está al aire.</summary>
    private bool UsbRx(int gpio) => gpio == Family.UsbRx && _floating[gpio];

    private double PinVolts(int gpio) => _sim.Voltage(_pins.Nodes[3 + _index[gpio]]) - _sim.Voltage(_gnd);

    private void Prime()
    {
        if (_primed) return;
        _primed = true;
        double vdd = Vdd;
        for (int g = 0; g < Pins; g++)
        {
            if (_index[g] < 0) continue;
            double v = PinVolts(g);
            (_prev[g], _level[g]) = (v, v >= 0.5 * vdd || UsbRx(g));
            _sent[g] = _level[g];
        }
        double en = _sim.Voltage(_en) - _sim.Voltage(_gnd);
        (_prev[Pins], _level[Pins]) = (en, en >= 0.5 * vdd);
        _sent[Pins] = _level[Pins];
        _resetBrownout = vdd < Family.BrownoutVolts;
    }

    public bool Level(int gpio)
    {
        Prime();
        return gpio == McuEdge.En ? _level[Pins] : gpio >= 0 && gpio < Pins && _index[gpio] >= 0 && _level[gpio];
    }

    /// <summary>Solo en el ESP32 los números 6–11 son de la flash; en el AVR son D6–D11 y valen lo que dé el circuito.</summary>
    public bool InitialLevel(int gpio) => Family == McuFamily.Esp32 ? CosimLayout.IsFlash(gpio) || Level(gpio) : Level(gpio);

    private readonly int _ledGpio;
    private readonly bool _ledActiveLow;

    /// <summary>El LED de la placa (D13, GP25, G2) encendido: su pin en salida a 1 o con PWM. GP25 no sale a la placa y no tiene nodo.</summary>
    public bool BoardLedOn { get; private set; }

    public void ApplyPinState(ulong worldNs, PinState state)
    {
        if (_ledGpio >= 0 && state.Gpio == _ledGpio) BoardLedOn = state.Mode is PinMode.GpioOutput or PinMode.PeripheralOutput && state.Level != _ledActiveLow;
        // Lo que no es un pin del micro (el WL_GPIO0 de la radio de la Pico W) solo cuenta para el LED de la placa.
        if (state.Gpio >= Pins) return;
        int g = state.Gpio, i = _index[g];
        if (i < 0) return;
        var before = _pins.State(i);
        _pins.SetState(i, state);
        // Solo las UART de la familia: la señal 255 (la cuarta del 2560) en un ESP32 no es una UART.
        int uart = Array.IndexOf(UartSignals, state.Signal, 0, Family.Uarts);
        for (int u = 0; u < UartSignals.Length; u++)
        {
            if (_uartTx[u] == g) _uartTx[u] = -1;
            if (_uartRx[u] == g) _uartRx[u] = -1;
        }
        if (uart >= 0 && state.Mode == PinMode.PeripheralOutput) _uartTx[uart] = g;
        else if (uart >= 0 && state.Mode == PinMode.Input) _uartRx[uart] = g;
        if ((state.PullUp || state.PullDown) && Family.InputOnly(g))
            Warn($"{Family.Label(g)} de {_reference} no tiene pull-up ni pull-down internos: el que pone el programa no hace nada");
        if (state.Mode is PinMode.GpioOutput or PinMode.PeripheralOutput && Family.InputOnly(g))
            Warn($"{Family.Label(g)} de {_reference} es solo de entrada: el programa la pone como salida y en la placa real no saca nada");
        // En salida el micro lee su propio nivel; el mundo solo dice algo si el pin real no lo sigue.
        if (state.Mode is PinMode.GpioOutput or PinMode.PeripheralOutput) _sent[g] = state.Level;
        // Los modelos que escuchan este pin ven el flanco con su instante, aunque el pulso sea más corto que el paso del MNA.
        if (state.Mode == PinMode.GpioOutput && !(state.OpenDrain && state.Level)) _devices.DeliverDrive(_pins.Nodes[3 + i], worldNs * 1e-9, state.Level);
        if (state.InputEnabled && !before.InputEnabled) _pendingEnable[g] = worldNs;
        if (state.InputEnabled && _floating[g] && !UsbRx(g) && !state.PullUp && !state.PullDown && state.Mode == PinMode.Input && !Family.InputsAlwaysOn)
            Warn($"{Family.Label(g)} de {_reference} está al aire: lee 0");
    }

    public void ApplyPwm(ulong worldNs, in PwmDescriptor pwm)
    {
        if (_ledGpio >= 0 && pwm.Gpio == _ledGpio) BoardLedOn = _ledActiveLow ? pwm.Duty < 1 : pwm.Duty > 0;
        int i = pwm.Gpio >= 0 && pwm.Gpio < Pins ? _index[pwm.Gpio] : -1;
        if (i < 0) return;
        _pins.SetPwm(i, pwm.Active ? pwm.Duty : null);
        // Retirar el PWM no cambia el reposo de una UART o un I²C que ya se haya quedado con el pin.
        if (!pwm.Active && _pins.State(i) is { Mode: PinMode.PeripheralOutput } state
            && (state.Signal == PinState.SimpleGpio || (Family == McuFamily.Esp32 && state.Signal is >= 71 and <= 86)))
            _pins.SetState(i, new PinState((state.Raw & ~(1u << 11)) | (pwm.IdleLevel ? 1u << 11 : 0)));
        _devices.DeliverPwm(_pins.Nodes[3 + i], worldNs * 1e-9, pwm);
    }

    public void UartTx(ulong worldNs, int uart, uint baud, uint frameNs, ReadOnlySpan<byte> bytes)
    {
        var copy = bytes.ToArray();
        Serial?.Invoke(worldNs, uart, baud, copy);
        // Lo que sale por el TX de una UART lo reciben los RX de los dispositivos de esa red (la UART0 va además al monitor serie).
        if (uart >= 0 && uart < UartSignals.Length) _devices.DeliverUart(GpioNode(_uartTx[uart]), worldNs * 1e-9, copy);
    }

    public void Reset(ulong worldNs, int reason) { }

    public void Notice(ulong worldNs, int code, string text) => Warn($"{_reference}: {text}");

    public void CollectEdges(ulong fromNs, ulong toNs, List<McuEdge> into)
    {
        ArgumentNullException.ThrowIfNull(into);
        Prime();
        _timed ??= TimedNodes();
        foreach (var (node, (devices, _)) in _timed)
            foreach (var d in devices)
                if (d.TryGetSwitch(node, out double sec)) _deviceSwitch[node] = (sec, 0);
        double vdd = Vdd;
        if (vdd < Family.MinVdd && vdd > 0.5) Warn("vdd", string.Create(Es, $"{_reference} funciona con {vdd:0.00} V: por debajo de {Family.MinVdd:0.0} V queda fuera de la hoja del {Family.Name}"));
        int start = into.Count;
        for (int g = 0; g < Pins; g++)
        {
            int i = _index[g];
            if (i < 0 || UsbRx(g)) continue;
            Edge(g, _pins.Nodes[3 + i], PinVolts(g), vdd, fromNs, toNs, _pins.State(i).InputEnabled, into);
        }
        // EN: su nivel lógico, y la caída de tensión lo baja como el detector del IDF.
        double en = _sim.Voltage(_en) - _sim.Voltage(_gnd);
        if (vdd < Family.BrownoutVolts) en = 0;
        Edge(Pins, _en, en, Math.Max(vdd, Family.BrownoutVolts), fromNs, toNs, true, into, brownout: vdd < Family.BrownoutVolts);
        // El cambio del dispositivo se ve en la tensión un paso después; pasado eso, ya no es de ningún flanco.
        if (_deviceSwitch.Count > 0)
            foreach (int key in _deviceSwitch.Keys.ToArray())
            {
                var (sec, age) = _deviceSwitch[key];
                if (age >= 2) _deviceSwitch.Remove(key);
                else _deviceSwitch[key] = (sec, age + 1);
            }
        into.Sort(start, into.Count - start, Comparer<McuEdge>.Create((a, b) => a.WorldNs.CompareTo(b.WorldNs)));
    }


    private void Edge(int g, int node, double v, double vdd, ulong from, ulong to, bool inputEnabled, List<McuEdge> into, bool brownout = false)
    {
        double before = _prev[g];
        _prev[g] = v;
        bool level = v > VihRatio * vdd || (v >= VilRatio * vdd && _level[g]);
        ulong at = from;
        if (level != _level[g])
        {
            _level[g] = level;
            double threshold = (level ? VihRatio : VilRatio) * vdd;
            double f = v != before ? Math.Clamp((threshold - before) / (v - before), 0, 1) : 1;
            at = from + (ulong)Math.Floor(f * (to - from));
            if (_timed is { } t && t.TryGetValue(node, out var dev) && !dev.Capacitive && _deviceSwitch.Remove(node, out var sw))
                at = (ulong)Math.Max(0, Math.Floor(sw.Seconds * 1e9));
        }
        else if (g < Pins && _pendingEnable[g] is ulong enabled) at = Math.Max(from, enabled);
        if (g < Pins) _pendingEnable[g] = null;
        bool causeChanged = g == Pins && !_level[g] && brownout != _resetBrownout;
        if (g == Pins) _resetBrownout = brownout;
        if (!inputEnabled || (_sent[g] == _level[g] && !causeChanged)) return;
        _sent[g] = _level[g];
        into.Add(new McuEdge(Math.Min(at, to - 1), g == Pins ? McuEdge.En : g, _level[g], brownout));
    }

    /// <summary>Los nodos de pines con un dispositivo de salida temporizada y si además cuelga un condensador.</summary>
    private Dictionary<int, (List<ITimedSwitch>, bool)> TimedNodes()
    {
        var all = Flatten(_sim.Elements).ToList();
        var map = new Dictionary<int, (List<ITimedSwitch>, bool)>();
        var nodes = _pins.Nodes.Skip(2).Where(n => n != 0).ToHashSet();
        foreach (int node in nodes)
        {
            var devices = all.OfType<ITimedSwitch>().Where(d => ((Element)d).Nodes.Contains(node)).ToList();
            if (devices.Count == 0) continue;
            map[node] = (devices, all.Any(e => e is Capacitor && e.Nodes.Contains(node)));
        }
        return map;
    }

    private static IEnumerable<Element> Flatten(IEnumerable<Element> elements)
    {
        foreach (var e in elements)
        {
            if (e is Composite c)
                foreach (var p in Flatten(c.Parts)) yield return p;
            else yield return e;
        }
    }

    public void SampleAnalog(Span<int> microvolts)
    {
        for (int row = 0; row < CosimLayout.AnalogPins; row++)
        {
            if (row >= Family.AnalogGpios.Count)
            {
                microvolts[row] = int.MinValue;
                continue;
            }
            int g = Family.AnalogGpios[row];
            if (g == McuFamily.Supply)
            {
                microvolts[row] = (int)Math.Clamp(Math.Round(Vdd * 1e6), int.MinValue + 1, int.MaxValue);
                continue;
            }
            int i = _index[g];
            if (i < 0 || (_floating[g] && !_pins.State(i).PullUp && !_pins.State(i).PullDown))
            {
                microvolts[row] = int.MinValue;
                continue;
            }
            microvolts[row] = (int)Math.Clamp(Math.Round(PinVolts(g) * 1e6), int.MinValue + 1, int.MaxValue);
        }
    }

    /// <summary>Con el 1-Wire por llamadas su red ya no pide modo fino: el módulo contesta en el instante exacto.</summary>
    public double? SlackMicros(int gpio) =>
        _busCalls && gpio is >= 0 and < 128 && ((OneWirePins >> gpio) & UInt128.One) != 0 ? null : Slack.TryGetValue(gpio, out double h) ? h : null;

    public (uint Status, uint Value) ServeCall(ulong worldNs, uint kind, uint a, uint b) => kind switch
    {
        CosimRecords.CallI2c when I2c is not null => (0u, I2c.Event(worldNs, a, b)),
        CosimRecords.CallSpi => (0u, Spi(worldNs * 1e-9, a, b)),
        CosimRecords.CallOneWire => (0u, OneWire(worldNs * 1e-9, a, b)),
        _ => (1u, 0u),
    };

    /// <summary>Las redes de alimentación y masa del micro.</summary>
    public int VddNode => _pins.Nodes[1];

    public int GndNode => _pins.Nodes[0];

    /// <summary>La red del pin <paramref name="gpio"/> de este micro (−1 si no está en la frontera).</summary>
    public int NodeOf(int gpio) => GpioNode(gpio);

    private int GpioNode(int g) => g >= 0 && g < Pins && _index[g] >= 0 ? _pins.Nodes[3 + _index[g]] : -1;

    // Los GPIO de dispositivos SPI con el CS bajo ahora (por los eventos 1 de Spi: un bit por GPIO).
    private ulong _spiLow;

    /// <summary>
    /// SPI (layout 1.2): el evento 1 es el CS de un dispositivo (bits 16–23 GPIO, bit 24 bajo), que le llega en el acto; el 0, un
    /// byte del bus de a (bits 0–7: 0 HSPI, 1 VSPI): b lleva el de MOSI (bits 0–7) y los GPIO que ese bus tiene en SCK, MOSI y MISO
    /// (más uno, en los bits 8–15, 16–23 y 24–31). Lo recibe el dispositivo con el CS bajo cuyo SCK y MOSI están en la red de esos
    /// pines, y su respuesta solo llega al micro si el MISO del dispositivo está en la red del pin MISO del bus; si no, la línea
    /// queda alta (0xFF). Un módulo que no da los pines (b &gt;&gt; 8 = 0) elige solo por el CS más bajo, el de los bits 16–23 de a.
    /// </summary>
    private uint Spi(double time, uint a, uint b)
    {
        uint ev = (a >> 8) & 0xFF;
        int gpio = (int)((a >> 16) & 0xFF);
        if (ev == 1)
        {
            bool low = ((a >> 24) & 1) != 0;
            if (gpio < 64) _spiLow = low ? _spiLow | 1ul << gpio : _spiLow & ~(1ul << gpio);
            _devices.DeliverSync(GpioNode(gpio), time, !low);
            return 0;
        }
        if ((b >> 8) == 0)
        {
            int selected = GpioNode(gpio - 1);
            if (selected <= 0) return 0xFF;
            foreach (var e in _devices.Entries)
                if (e.Node(Devices.DevicePinRole.SpiCs) == selected) return Devices.DeviceBank.Spi(e, (byte)b, time);
            return 0xFF;
        }
        int sck = (int)((b >> 8) & 0xFF) - 1, mosi = (int)((b >> 16) & 0xFF) - 1, miso = (int)((b >> 24) & 0xFF) - 1;
        // El CSn del propio SPI del maestro (RP2040) viene en la llamada: está bajo durante la trama.
        int hwCs = gpio - 1;
        bool Selected(int node) => node > 0 && ((hwCs >= 0 && GpioNode(hwCs) == node)
            || Enumerable.Range(0, Math.Min(Pins, 64)).Any(g => ((_spiLow >> g) & 1) != 0 && GpioNode(g) == node));
        // Un dispositivo que no tiene ese pin en su modelo no se puede comprobar: vale.
        bool Wired(Devices.DeviceEntry e, Devices.DevicePinRole role, int g) =>
            e.Model.Info.Pin(role) is null || (GpioNode(g) is var node and > 0 && e.Node(role) == node);
        // Otro micro (o este, con su otro SPI) en modo esclavo con su CS bajo y SCK y RX en las redes del maestro.
        foreach (var (port, target) in SpiMicros?.Invoke() ?? [])
        {
            if (!Selected(port.NodeOf(target.CsGpio))) continue;
            // Sin el pin (−1 a los dos lados) no hay conexión: SCK y el dato tienen que estar en la misma red de verdad.
            int sckNode = GpioNode(sck), rxNode = GpioNode(mosi);
            if (sckNode <= 0 || rxNode <= 0 || port.NodeOf(target.SckGpio) != sckNode || port.NodeOf(target.RxGpio) != rxNode) continue;
            byte answer = target.Exchange((byte)b);
            return GpioNode(miso) is var mn and > 0 && port.NodeOf(target.TxGpio) == mn ? answer : 0xFFu;
        }
        foreach (var e in _devices.Entries)
        {
            int cs = e.Node(Devices.DevicePinRole.SpiCs);
            if (!Selected(cs)) continue;
            if (!Wired(e, Devices.DevicePinRole.SpiSck, sck) || !Wired(e, Devices.DevicePinRole.SpiMosi, mosi)) continue;
            byte reply = Devices.DeviceBank.Spi(e, (byte)b, time);
            return Wired(e, Devices.DevicePinRole.SpiMiso, miso) ? reply : 0xFFu;
        }
        return 0xFF;
    }

    /// <summary>
    /// 1-Wire (layout 1.2): evento 0, el maestro baja la línea (una lectura para quien tenga un bit que mandar); evento 1, la suelta
    /// tras b ns (reinicio desde 300 µs; si no, escritura, y menos de 30 µs es un 1). Contesta si algún dispositivo baja la línea: bit
    /// 0, y en los bits 8–19 desde cuándo (µs) y en los 20–31 cuánto: la presencia a los 30 µs durante 120; un 0 leído, 30 µs desde el flanco.
    /// </summary>
    private uint OneWire(double time, uint a, uint b)
    {
        int node = GpioNode((int)(a & 0xFF));
        bool release = ((a >> 8) & 0xFF) == 1;
        var slot = !release ? new Devices.OneWireSlot(Devices.OneWireSlotKind.Read, false, time)
            : b >= 300_000 ? new Devices.OneWireSlot(Devices.OneWireSlotKind.Reset, false, time)
            : new Devices.OneWireSlot(Devices.OneWireSlotKind.Write, b < 30_000, time);
        bool pull = false;
        if (node > 0)
            foreach (var e in _devices.Entries)
                if (e.Node(Devices.DevicePinRole.OneWire) == node) pull |= Devices.DeviceBank.OneWire(e, slot).Pull;
        if (!pull || slot.Kind == Devices.OneWireSlotKind.Write) return 0;
        return slot.Kind == Devices.OneWireSlotKind.Reset ? 1u | 30u << 8 | 120u << 20 : 1u | 30u << 20;
    }

    public void Detach() => _pins.ResetAll();
}
