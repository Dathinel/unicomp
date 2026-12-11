// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Devices;
using Unicomp.Core.Simulation;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Cosim;

/// <summary>
/// Un micro como esclavo I²C (la TWI del AVR con TWAR): el bus le pasa lo que hace el maestro y él contesta con ACK o con el dato.
/// Mientras su programa no atiende el suceso anterior (TWINT a 1) estira SCL: <see cref="Busy"/>, y el maestro que sabe esperar (otro
/// AVR) espera.
/// </summary>
public interface II2cTarget
{
    /// <summary>Origen del reloj del esclavo en ns del mundo (lo fija el coordinador al unirlo).</summary>
    ulong TimeOriginNs { get; set; }

    /// <summary>Sello del siguiente suceso del bus: sus efectos no pueden aparecer antes en el esclavo.</summary>
    void At(ulong worldNs);

    /// <summary>Los pines de SDA y SCL del esclavo (números de la frontera).</summary>
    int SdaGpio { get; }

    int SclGpio { get; }

    /// <summary>SLA+R/W: true (ACK) si la dirección es la suya (TWAR, TWAMR, llamada general) con TWEN y TWEA.</summary>
    bool Address(int address, bool read);

    /// <summary>Si contestaría a esa dirección, sin cambiar nada (para las comprobaciones del bus).</summary>
    bool Answers(int address, bool read);

    /// <summary>Captura el reconocimiento en el sello de At: 0 ACK, 1 NACK, -1 mientras el esclavo no haya llegado.</summary>
    int PollAddress(int address, bool read) => Answers(address, read) ? 0 : 1;

    /// <summary>Estira SCL: su programa aún no ha atendido el suceso anterior.</summary>
    bool Busy { get; }

    /// <summary>Un byte del maestro: 0 ACK, 1 NACK, −1 si estira SCL. Con <paramref name="force"/> (un maestro que no sabe esperar) lo toma igual.</summary>
    int Write(byte value, bool force = false);

    /// <summary>Un byte que el maestro lee (con su ACK o NACK): el dato, o −1 si estira SCL; con <paramref name="force"/>, lo que haya en TWDR.</summary>
    int Read(bool masterAck, bool force = false);

    /// <summary>Parada o reinicio (repeated START) del maestro: el receptor ve 0xA0.</summary>
    void StopCondition();
}

/// <summary>
/// Los buses I²C de un micro emulado, por transacción y con comprobación eléctrica (§2.3, «Buses», y §2.4.6, «Llamadas
/// síncronas»). Cada evento que entrega lcgamboa (inicio, byte escrito, byte pedido, fin) llega como una llamada y se atiende
/// en el acto contra los dispositivos de descriptor que cuelgan de las mismas redes que SDA y SCL. En cada inicio se mira el
/// circuito: SDA y SCL en reposo por encima de 0,7·VDD (pull-up), no por encima de VDD (niveles de 5 V), el tiempo de subida
/// R·C por debajo de 1 µs a 100 kHz (300 ns a 400 kHz), el dispositivo alimentado dentro de su rango y una sola pieza por
/// dirección. Si algo falla, NACK (y 0xFF en las lecturas de esa transacción) y un aviso que nombra la causa.
/// Simplificaciones declaradas: la transacción dura 0 ns, el osciloscopio no ve SDA ni SCL, el estado del circuito es el del
/// final de la fase W y la capacidad del cable sale de un largo supuesto (<see cref="CableMeters"/>).
/// </summary>
public sealed class I2cBus
{
    /// <summary>I2CEXT0/1 del ESP32 (gpio_sig_map.h); 253/254 reservadas por la frontera para el tercer bus de otras familias.</summary>
    public static readonly (int Scl, int Sda)[] Signals = [(29, 30), (95, 96), (253, 254)];

    /// <summary>Los pines de <c>Wire</c> por omisión en el ESP32 (SDA 21, SCL 22), mientras el firmware no diga otros.</summary>
    public const int DefaultSda = 21, DefaultScl = 22;

    private const double PicofaradsPerDevice = 10, PicofaradsPerMeter = 50;
    private static readonly CultureInfo Es = Unicomp.Core.Mechanics.SpanishNumbers.Culture;

    private readonly Simulator _sim;
    private readonly CircuitNodes _nodes;
    private readonly McuPins _pins;
    private readonly string _micro;
    private readonly List<Attached> _devices = [];
    private readonly List<(string Name, int Low, int High, int Lv, int Hv, int Gnd)> _bridges = [];

    /// <summary>La red del dispositivo es la del micro, directamente o por un canal de un conversor de nivel.</summary>
    private bool Same(int device, int micro, bool powered = true) => device == micro
        || _bridges.Exists(b => ((b.Low == device && b.High == micro) || (b.High == device && b.Low == micro)) && (!powered || Powered(b)));

    /// <summary>
    /// El conversor solo pasa la señal con su LV alimentado (la puerta de los BSS138, por encima de su umbral de 1,5 V como mucho) y
    /// con HV al menos igual que LV; sin eso los MOSFET no conducen y el bus no cruza.
    /// </summary>
    private bool Powered((string Name, int Low, int High, int Lv, int Hv, int Gnd) b)
    {
        double g = _sim.Voltage(b.Gnd), lv = _sim.Voltage(b.Lv) - g, hv = _sim.Voltage(b.Hv) - g;
        return lv >= 1.5 && hv >= lv - 0.2;
    }
    // Un aviso por causa (la clave no lleva cifras): una tensión que cambia actualiza el texto en vez de sumar avisos.
    private readonly List<(string Key, string Text)> _warnings = [];
    private readonly List<string> _log = [];
    private sealed class BusState
    {
        public StringBuilder Pending { get; } = new();
        public Attached? Target;
        public bool Failed;
        public (ulong At, uint Command)? AddressWait;
        public uint Route;
        public double StartTime;
        public List<II2cTarget> Slaves { get; } = [];
    }

    private readonly BusState[] _buses = [new(), new(), new()];

    private sealed record Attached(DeviceEntry Device, int Vdd, int Gnd, int Sda, int Scl)
    {
        public string Name => Device.Model.Info.Name;

        public int? Address => Device.Model.CurrentAddress;
    }

    public I2cBus(CircuitSimulation simulation, Circuit.Circuit circuit, ComponentCatalog catalog, string micro)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(catalog);
        if (!simulation.Elements.TryGetValue(micro, out var e) || e is not McuPins pins) throw new ArgumentException($"{micro} no está emulado.", nameof(micro));
        (_sim, _nodes, _pins, _micro) = (simulation.Simulator, simulation.Nodes, pins, micro);
        // Los modelos de la simulación (DeviceBank) que cuelgan de un I²C: los de descriptor, los propios y los de Wasm por igual.
        foreach (var d in simulation.Devices.Entries)
        {
            if (d.Model.Info.I2cAddress is null || d.Node(DevicePinRole.I2cSda) < 0 || d.Node(DevicePinRole.I2cScl) < 0) continue;
            _devices.Add(new Attached(d, d.Node(DevicePinRole.Power), d.Node(DevicePinRole.Ground), d.Node(DevicePinRole.I2cSda), d.Node(DevicePinRole.I2cScl)));
        }
        // Un conversor de nivel (BSS138) une el bus de un lado con el del otro: LVk y HVk son la misma línea para la transacción.
        foreach (var c in circuit.Components)
        {
            if (catalog.Find(c.DefinitionId) is not { Electrical.Behavior: "level-shifter" }) continue;
            for (int k = 1; k <= 4; k++)
                if (simulation.Nodes.TryNode(new PinRef(c.Reference, $"LV{k}"), out int low) && simulation.Nodes.TryNode(new PinRef(c.Reference, $"HV{k}"), out int high)
                    && simulation.Nodes.TryNode(new PinRef(c.Reference, "LV"), out int lv) && simulation.Nodes.TryNode(new PinRef(c.Reference, "HV"), out int hv)
                    && simulation.Nodes.TryNode(new PinRef(c.Reference, "GND"), out int g))
                    _bridges.Add((c.Reference, low, high, lv, hv, g));
        }
    }

    /// <summary>Frecuencia del bus para el límite del tiempo de subida (100 kHz de <c>Wire.begin(…, 100000)</c>).</summary>
    public double ClockHz { get; set; } = 100_000;

    /// <summary>Largo supuesto de los cables del bus (m), a 50 pF/m. shortcut: sin el largo real del 3D; leerlo del montaje cuando la frontera lo reciba.</summary>
    public double CableMeters { get; set; } = 0.3;

    public IReadOnlyList<string> Warnings => [.. _warnings.Select(w => w.Text)];

    /// <summary>Las últimas transacciones, como las enseñará la pestaña del componente (§4.4): «W 0x38 [AC 33 00]», «R 0x38 → 1C 6B …».</summary>
    public IReadOnlyList<string> Log => _log;

    public IEnumerable<DeviceEntry> Devices => _devices.Select(d => d.Device);

    /// <summary>Cambia una magnitud de la pieza (la temperatura del módulo la ven sus dos chips); false si ningún chip la mide.</summary>
    public bool SetQuantity(string component, string name, double value)
    {
        if (Quantities(component) is not { } q || !q.ContainsKey(name)) return false;
        q[name] = value;
        return true;
    }

    public double? Quantity(string component, string name) => Quantities(component) is { } q && q.TryGetValue(name, out double v) ? v : null;

    private IDictionary<string, double>? Quantities(string component) => _devices.FirstOrDefault(d => d.Device.Component == component)?.Device.Host.Quantities;

    /// <summary>
    /// Un evento de QEMU (§2.4.6): <paramref name="a"/> trae bus, dirección y evento; <paramref name="b"/>, el byte escrito. En el inicio, un
    /// maestro que sabe sus pines los manda en <paramref name="b"/>: con <see cref="CosimRecords.I2cExplicitPins"/> (el STM32), la ruta
    /// manda (SDA + 1 en el byte 1 y SCL + 1 en el 2); sin él (el RP2040), son una pista para cuando aún no hay PIN_STATE (SDA + 1 en el
    /// byte bajo y SCL + 1 en el siguiente).
    /// </summary>
    public uint Event(ulong worldNs, uint a, uint b)
    {
        int bus = (int)(a & 0xFF), address = (int)((a >> 8) & 0x7F), ev = (int)((a >> 16) & 0xFF);
        if ((uint)bus >= _buses.Length)
        {
            Fail($"pines {bus}", $"El bus I²C {bus} de {_micro} no existe");
            return ev == 6 ? 0xFFu : ev is 0 or 1 or 5 ? 1u : 0u;
        }
        var state = _buses[bus];
        double t = worldNs * 1e-9;
        switch (ev)
        {
            case 0 or 1:
                uint route = b & CosimRecords.I2cExplicitPins;
                if (route != 0) route = b;
                else if (b != 0) _pinsOf[bus] = ((int)(b & 0xFF) - 1, (int)(b >> 8 & 0xFF) - 1);
                state.Route = route;
                HashSet<II2cTarget>? matches = null;
                if (MasterWaits && BusNodes(bus, route) is { } lines)
                {
                    ulong at = state.AddressWait is { } wait && wait.Command == a ? wait.At : worldNs;
                    matches = [];
                    bool pending = false;
                    foreach (var m in Micros?.Invoke() ?? [])
                    {
                        if (m.Sda <= 0 || m.Scl <= 0 || !Same(m.Sda, lines.Sda) || !Same(m.Scl, lines.Scl)) continue;
                        m.Target.At(at);
                        int result = m.Target.PollAddress(address, ev == 0);
                        pending |= result < 0;
                        if (result == 0) matches.Add(m.Target);
                    }
                    if (pending) { state.AddressWait = (at, a); return StretchWrite; }
                    worldNs = at;
                    t = at * 1e-9;
                }
                state.AddressWait = null;
                Flush(state);
                bool read = ev == 0;
                state.Target = null;
                // Un inicio sin parada antes es un reinicio: el esclavo que estaba direccionado lo ve (0xA0) antes de lo siguiente.
                foreach (var s in state.Slaves) { s.At(worldNs); s.StopCondition(); }
                state.Slaves.Clear();
                state.StartTime = t;
                state.Failed = !Check(bus, state, address, read, route, out state.Target, matches);
                if (state.Slaves.Count > 0)
                {
                    state.Pending.Append(string.Create(CultureInfo.InvariantCulture, $"{(read ? "R" : "W")} 0x{address:X2}"));
                    if (state.Failed) { state.Slaves.Clear(); state.Pending.Append(" NACK"); return 1; }
                    foreach (var s in state.Slaves) { s.At(worldNs); s.Address(address, read); }
                    return 0;
                }
                state.Pending.Append(string.Create(CultureInfo.InvariantCulture, $"{(read ? "R" : "W")} 0x{address:X2}"));
                if (!state.Failed && !DeviceBank.I2c(state.Target!.Device, new I2cTransaction(I2cEventKind.Start, read, 0, t)).Ack)
                {
                    state.Failed = true;
                    Faulted(state.Target);
                }
                if (state.Failed) { state.Pending.Append(" NACK"); return 1; }
                if (read) state.Pending.Append(" →");
                return 0;
            case 5:
                if (state.Slaves.Count > 0)
                {
                    // Uno que estira SCL detiene el byte para todos (la llamada general llega a la vez).
                    if (MasterWaits && state.Slaves.Exists(s => s.Busy)) return StretchWrite;
                    bool mack = false;
                    foreach (var s in state.Slaves) { s.At(worldNs); mack |= s.Write((byte)b, force: true) == 0; }
                    state.Pending.Append(string.Create(CultureInfo.InvariantCulture, $" {(byte)b:X2}{(mack ? "" : " NACK")}"));
                    return mack ? 0u : 1u;
                }
                if (state.Failed || state.Target is null) return 1;
                bool ack = DeviceBank.I2c(state.Target.Device, new I2cTransaction(I2cEventKind.Write, false, (byte)b, t)).Ack;
                state.Pending.Append(string.Create(CultureInfo.InvariantCulture, $" {(byte)b:X2}{(ack ? "" : " NACK")}"));
                return ack ? 0u : 1u;
            case 6:
                if (state.Slaves.Count > 0)
                {
                    state.Slaves[0].At(worldNs);
                    int mv = state.Slaves[0].Read(masterAck: (b & 255) == 0, force: !MasterWaits);
                    if (mv < 0) return StretchRead;
                    state.Pending.Append(string.Create(CultureInfo.InvariantCulture, $" {mv:X2}"));
                    return (uint)mv;
                }
                if (state.Failed || state.Target is null) return 0xFF;
                var r = DeviceBank.I2c(state.Target.Device, new I2cTransaction(I2cEventKind.Read, true, 0, t));
                byte value = r.Ack ? r.Data : (byte)0xFF;
                state.Pending.Append(string.Create(CultureInfo.InvariantCulture, $" {value:X2}"));
                return value;
            case 3:
                state.AddressWait = null;
                foreach (var s in state.Slaves) { s.At(worldNs); s.StopCondition(); }
                state.Slaves.Clear();
                if (state.Target is not null && !state.Failed) DeviceBank.I2c(state.Target.Device, new I2cTransaction(I2cEventKind.Stop, false, 0, t));
                Flush(state);
                (state.Target, state.Failed) = (null, false);
                return 0;
            default:
                return 0;
        }
    }

    /// <summary>
    /// Los otros micros del montaje que pueden ser esclavos I²C: las redes de su SDA y su SCL, su alimentación (VDD, GND) y la tensión
    /// mínima de su chip.
    /// </summary>
    public Func<IEnumerable<(string Reference, int Sda, int Scl, int Vdd, int Gnd, double MinVdd, II2cTarget Target)>>? Micros { get; set; }

    /// <summary>
    /// El maestro de este bus sabe esperar a un esclavo que estira SCL (un AVR: su TWI reintenta). El ESP32 de QEMU no: con él, el
    /// esclavo toma el byte aunque no haya atendido el anterior y la lectura se lleva lo que haya en su TWDR (shortcut: el módulo no
    /// tiene cómo esperar a mitad de una llamada de I²C).
    /// </summary>
    private bool _masterWaits;
    public bool MasterWaits { get => _masterWaits || (MasterCanWait?.Invoke() ?? false); set => _masterWaits = value; }

    /// <summary>Capacidad negociada después de abrir el proceso del micro.</summary>
    public Func<bool>? MasterCanWait { get; set; }

    /// <summary>Lo que el bus devuelve a un maestro que sabe esperar cuando el esclavo estira SCL (escritura y lectura).</summary>
    public const uint StretchWrite = 2, StretchRead = 0x100;

    // Los pines que el maestro dijo en el último inicio de cada bus.
    private readonly (int Sda, int Scl)?[] _pinsOf = new (int, int)?[3];

    private void Flush(BusState state)
    {
        if (state.Pending.Length == 0) return;
        if (_log.Count == 1000) _log.RemoveAt(0);
        string text = state.Pending.ToString();
        _log.Add(text);
        state.Target?.Device.Host.Log("I²C", text, state.StartTime);
        state.Pending.Clear();
    }

    /// <summary>Un modelo en rojo (sin combustible, trampa): NACK y el motivo como aviso del bus.</summary>
    private void Faulted(Attached device)
    {
        if (device.Device.Fault is { } fault) Fail($"fallo {device.Device.Component} {device.Name}", fault);
    }

    /// <summary>Las redes de SDA y SCL: la ruta explícita del maestro, las señales del último PIN_STATE, la pista del inicio o 21/22 en el ESP32.</summary>
    private (int Sda, int Scl, int SdaGpio, int SclGpio)? BusNodes(int bus, uint route)
    {
        if (bus < 0 || bus >= Signals.Length) return null;
        int sda = -1, scl = -1;
        if ((route & CosimRecords.I2cExplicitPins) != 0)
        {
            sda = _pins.IndexOf((int)((route >> 8) & 255) - 1);
            scl = _pins.IndexOf((int)((route >> 16) & 255) - 1);
            return sda < 0 || scl < 0 ? null : (_pins.Nodes[3 + sda], _pins.Nodes[3 + scl], _pins.Gpios[sda], _pins.Gpios[scl]);
        }
        for (int i = 0; i < _pins.Gpios.Count; i++)
        {
            var s = _pins.State(i);
            if (s.Mode != PinMode.PeripheralOutput) continue;
            if (s.Signal == Signals[bus].Sda) sda = i;
            if (s.Signal == Signals[bus].Scl) scl = i;
        }
        // Sin PIN_STATE todavía (la primera transacción llega antes que las salidas de la corrida): los pines que dijo el maestro al
        // empezar; si no dijo nada, los de siempre del ESP32 en el bus 0 (solo en el ESP32).
        if (sda < 0 && scl < 0 && _pinsOf[bus] is var (hs, hc)) (sda, scl) = (_pins.IndexOf(hs), _pins.IndexOf(hc));
        else if (_pins.Family == McuFamily.Esp32 && bus == 0 && sda < 0 && scl < 0) (sda, scl) = (_pins.IndexOf(DefaultSda), _pins.IndexOf(DefaultScl));
        if (sda < 0 || scl < 0) return null;
        return (_pins.Nodes[3 + sda], _pins.Nodes[3 + scl], _pins.Gpios[sda], _pins.Gpios[scl]);
    }

    private bool Check(int bus, BusState state, int address, bool read, uint route, out Attached? device, HashSet<II2cTarget>? matches = null)
    {
        device = null;
        if (BusNodes(bus, route) is not { } lines)
            return Fail($"pines {bus}", $"El bus I²C {bus} de {_micro} no tiene sus pines SDA y SCL en ningún GPIO");
        var (sda, scl, sdaGpio, sclGpio) = lines;
        int gnd = _pins.Nodes[0];
        double vdd = _sim.Voltage(_pins.Nodes[1]) - _sim.Voltage(gnd);
        var onBus = _devices.Where(d => Same(d.Sda, sda) && Same(d.Scl, scl)).ToList();
        var same = onBus.Where(d => d.Address == address).ToList();
        // Los micros que contestan a esa dirección (su TWAR) cuentan como uno más: la dirección repetida, su alimentación y las líneas.
        var micros = (Micros?.Invoke() ?? []).Where(m => m.Sda > 0 && m.Scl > 0 && Same(m.Sda, sda) && Same(m.Scl, scl)
            && (matches?.Contains(m.Target) ?? m.Target.Answers(address, read))).ToList();
        if (micros.Count > 0)
        {
            // La llamada general (dirección 0) la reciben todos a la vez; otra dirección, uno solo.
            if (address != 0 && micros.Count + same.Count > 1)
                return Fail($"dirección {address}", string.Create(CultureInfo.InvariantCulture, $"Hay {micros.Count + same.Count} dispositivos con la dirección 0x{address:X2} en el bus I²C de {_micro} ({string.Join(", ", same.Select(d => $"{d.Name} de {d.Device.Component}").Concat(micros.Select(m => $"el micro {m.Reference}")))}): ninguno contesta bien"));
            foreach (var m in micros)
            {
                double mv = _sim.Voltage(m.Vdd) - _sim.Voltage(m.Gnd);
                if (mv < m.MinVdd)
                    return Fail($"sin alimentación {m.Reference}", string.Create(Es, $"El micro {m.Reference} no tiene alimentación ({mv:0.00} V, pide {m.MinVdd:0.#} V): no contesta en el bus I²C (NACK)"));
            }
            state.Slaves.AddRange(micros.Select(m => m.Target));
            return LinesOk();
        }
        // Sin nadie en esa dirección es un NACK normal (el escaneo); el bus se mira igual para avisar de lo que haya.
        if (same.Count == 0)
        {
            // Pero si está detrás de un conversor de nivel sin alimentar, se dice por qué no contesta.
            if (_devices.FirstOrDefault(d => d.Address == address && Same(d.Sda, sda, powered: false) && Same(d.Scl, scl, powered: false)) is { } behind
                && _bridges.FirstOrDefault(b => !Powered(b) && (b.Low == behind.Sda || b.High == behind.Sda || b.Low == behind.Scl || b.High == behind.Scl)) is { Name: { } shifter } dead)
            {
                double g = _sim.Voltage(dead.Gnd);
                return Fail($"conversor {shifter}", string.Create(Es, $"El conversor de nivel {shifter} no tiene alimentación (LV {_sim.Voltage(dead.Lv) - g:0.00} V, HV {_sim.Voltage(dead.Hv) - g:0.00} V): el I²C no lo cruza y {behind.Name} de {behind.Device.Component} no contesta. LV va a la tensión del módulo (3V3) y HV a la del micro (5V)"));
            }
            LinesOk();
            return false;
        }
        if (same.Count > 1)
            return Fail($"dirección {address}", string.Create(CultureInfo.InvariantCulture, $"Hay {same.Count} dispositivos con la dirección 0x{address:X2} en el bus I²C de {_micro} ({string.Join(", ", same.Select(d => $"{d.Name} de {d.Device.Component}"))}): ninguno contesta bien"));
        var target = same[0];
        var supply = target.Device.Model.Info.Supply ?? new DeviceSupply(0, double.PositiveInfinity);
        double dv = _sim.Voltage(target.Vdd) - _sim.Voltage(target.Gnd);
        string name = $"El {target.Name} de {target.Device.Component}";
        if (dv < supply.Min)
            return Fail($"sin alimentación {target.Device.Component}", string.Create(Es, $"{name} no tiene alimentación ({dv:0.00} V; funciona de {supply.Min:0.##} a {supply.Max:0.##} V): no contesta (NACK)"));
        if (dv > supply.Max)
            return Fail($"sobretensión {target.Device.Component}", string.Create(Es, $"{name} recibe {dv:0.00} V y admite como mucho {supply.Max:0.##} V"));
        if (!LinesOk()) return false;
        if (target.Device.Fault is not null)
        {
            Faulted(target);
            return false;
        }
        device = target;
        return true;

        // SDA y SCL en reposo: pull-up, niveles y tiempo de subida (no dependen de la dirección).
        bool LinesOk()
        {
            foreach (var (line, node, gpio) in new[] { ("SDA", sda, sdaGpio), ("SCL", scl, sclGpio) })
            {
                double v = _sim.Voltage(node) - _sim.Voltage(gnd);
                string pin = _pins.Family.Label(gpio), rail = _pins.Family.SupplyPin;
                if (v > vdd + 0.3)
                    return Fail($"5 V {line}", string.Create(Es, $"{line} ({pin}) de {_micro} está a {v:0.0} V y el {_pins.Family.Name} admite {vdd:0.0} V: los pull-ups del bus I²C deben ir a {rail}, no a 5 V"));
                if (v < 0.7 * vdd)
                    return Fail($"pull-up {line}", string.Create(Es, $"{line} ({pin}) de {_micro} está a {v:0.00} V en reposo y debe pasar de {0.7 * vdd:0.00} V: falta la resistencia de pull-up de {line} a {rail} (4,7 kΩ), y sin ella los dispositivos no contestan (NACK)"));
                double ohms = _sim.MeasureResistance(node, gnd, shortSources: true);
                double farads = ((onBus.Count + 1) * PicofaradsPerDevice + PicofaradsPerMeter * CableMeters) * 1e-12;
                double rise = ohms * farads, limit = ClockHz <= 100_000 ? 1e-6 : 300e-9;
                if (double.IsFinite(rise) && rise > limit)
                    return Fail($"subida {line}", string.Create(Es, $"El tiempo de subida de {line} ({pin}) de {_micro} es {rise * 1e6:0.00} µs ({ohms / 1000:0.#} kΩ con {farads * 1e12:0} pF) y a {ClockHz / 1000:0} kHz debe ser menor de {limit * 1e6:0.##} µs: el pull-up es débil (pon 4,7 kΩ a {rail}) y los dispositivos no contestan (NACK)"));
            }

            return true;
        }
    }

    private bool Fail(string key, string cause)
    {
        int i = _warnings.FindIndex(w => w.Key == key);
        if (i >= 0) _warnings[i] = (key, cause);
        else _warnings.Add((key, cause));
        return false;
    }
}
