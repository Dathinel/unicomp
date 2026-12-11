// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;
using Unicomp.Core.Radio;
using Unicomp.Core.Simulation;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Devices;

/// <summary>Una línea del registro de transacciones de un dispositivo: instante del mundo (s), bus y texto (<c>W 0x38 [AC 33 00]</c>).</summary>
public readonly record struct DeviceTransaction(double Time, string Bus, string Text);

/// <summary>Un modelo vivo en el montaje: la pieza, el modelo y su anfitrión.</summary>
public sealed class DeviceEntry
{
    internal DeviceEntry(string component, IDeviceModel model, DeviceHost host, Func<string, int> node) =>
        (Component, Model, Host, _node) = (component, model, host, node);

    private readonly Func<string, int> _node;

    public string Component { get; }

    public IDeviceModel Model { get; }

    internal DeviceHost Host { get; }

    public IReadOnlyList<DeviceTransaction> Transactions => Host.Transactions;

    /// <summary>Cuántas transacciones se han apuntado desde el principio (la pestaña refresca si sube).</summary>
    public long TransactionCount => Host.TransactionCount;

    public string? Fault => Host.Fault ?? Model.Fault;

    /// <summary>El nodo del MNA del pin del modelo con ese papel; -1 si no lo tiene.</summary>
    public int Node(DevicePinRole role) => Model.Info.Pin(role) is { } p ? _node(p.PartPin) : -1;

    public int Node(DevicePin pin)
    {
        ArgumentNullException.ThrowIfNull(pin);
        return _node(pin.PartPin);
    }
}

/// <summary>
/// Los modelos de dispositivo de una simulación (§4.2): los crea desde <see cref="DeviceRegistry"/> para cada pieza, pone su cara
/// eléctrica y sus salidas en el MNA y los llama siempre en el mismo orden (el del montaje y, dentro de una pieza, el del
/// registro) para que sea determinista. <see cref="Advance"/> lo llama la simulación tras cada paso: mira las entradas con
/// histéresis y dispara la agenda. Un modelo que falla al crearse queda en <see cref="Failures"/> y el resto sigue.
/// </summary>
public sealed class DeviceBank
{
    private const double High = 0.7, Low = 0.3;
    private readonly List<DeviceEntry> _entries = [];
    private readonly List<(DeviceEntry Entry, DevicePin Pin, int Node, int Vdd, int Gnd, bool Level)> _inputs = [];
    private readonly PriorityQueue<(DeviceEntry Entry, int Tag), (double Time, long Seq)> _timers = new();
    private readonly List<(string Component, string Device, string Message)> _failures = [];
    private readonly HashSet<int> _syncNodes = [];
    private Simulator? _sim;
    private long _seq;

    public static readonly DeviceBank Empty = new();

    /// <summary>El concentrador de radio del montaje (§2.5): los nRF24 y el Wi-Fi de los micros emulados hablan por él, en el tiempo de esta simulación.</summary>
    public RadioHub Radio { get; } = new();

    public IReadOnlyList<DeviceEntry> Entries => _entries;

    public IReadOnlyList<(string Component, string Device, string Message)> Failures => _failures;

    public IEnumerable<DeviceEntry> For(string component) => _entries.Where(e => e.Component == component);

    /// <summary>Crea los modelos del montaje y añade al simulador sus caras eléctricas y sus salidas.</summary>
    internal static DeviceBank Build(Circuit.Circuit circuit, ComponentCatalog catalog, CircuitNodes nodes, Simulator sim)
    {
        var bank = new DeviceBank { _sim = sim };
        foreach (var c in circuit.Components)
        {
            var def = catalog.Get(c.DefinitionId);
            var factories = DeviceRegistry.For(def);
            if (factories.Count == 0) continue;
            int Node(string pin) => nodes.Node(new PinRef(c.Reference, pin));
            var quantities = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var f in factories)
            {
                try
                {
                    var host = new DeviceHost(bank, c.Reference, f.Id, def, quantities);
                    var model = f.Create(new DeviceCreate(c.Reference, def, c));
                    var entry = new DeviceEntry(c.Reference, model, host, Node);
                    host.Entry = entry;
                    var info = model.Info;
                    var outputs = info.Pins.Where(p => p.Role is DevicePinRole.Output or DevicePinRole.SpiMiso or DevicePinRole.UartTx).ToList();
                    if (outputs.Count > 0)
                    {
                        if (info.Pin(DevicePinRole.Power) is not { } vdd || info.Pin(DevicePinRole.Ground) is not { } gnd)
                            throw new InvalidDataException($"{info.Name} tiene salidas pero no dice sus pines de alimentación.");
                        host.Driver = sim.Add(new DevicePinDriver(Node(gnd.PartPin), Node(vdd.PartPin), [.. outputs.Select(o => Node(o.PartPin))]) { Name = $"{c.Reference}:{info.Id}" });
                        host.Outputs = [.. outputs.Select(o => o.Name)];
                    }
                    // Con las salidas ya armadas: un modelo puede fijar su nivel de reposo al unirse (ECHO bajo del HC-SR04).
                    model.Attach(host);
                    if (model.Electrical(new ElementContext(Node, def, c)) is { } element) sim.Add(element);
                    int v = entry.Node(DevicePinRole.Power), g = entry.Node(DevicePinRole.Ground);
                    foreach (var p in info.Pins.Where(p => p.Role is DevicePinRole.Input or DevicePinRole.SpiCs or DevicePinRole.SpiSck or DevicePinRole.SpiMosi or DevicePinRole.UartRx or DevicePinRole.OneWire))
                        bank._inputs.Add((entry, p, Node(p.PartPin), v, g, false));
                    bank._entries.Add(entry);
                    if (model is IRadioDevice radio) bank.Radio.Register(new DeviceRadioNode(entry, radio));
                }
                catch (Exception e) when (e is InvalidDataException or InvalidOperationException or IOException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
                {
                    bank._failures.Add((c.Reference, f.Id, e.Message));
                }
            }
        }
        return bank;
    }

    /// <summary>Tras un paso del MNA que llega a <paramref name="time"/> (s): flancos de las entradas y avisos agendados que vencen.</summary>
    public void Advance(double time)
    {
        if (_sim is null) return;
        for (int i = 0; i < _inputs.Count; i++)
        {
            var (entry, pin, node, vdd, gnd, level) = _inputs[i];
            if (_syncNodes.Contains(node)) continue;
            // Un modelo con alimentación y sin pin de masa (el ULN2003) mide contra la masa del circuito.
            double reference = vdd > 0 ? _sim.Voltage(vdd) - (gnd > 0 ? _sim.Voltage(gnd) : 0) : 3.3;
            double v = _sim.Voltage(node) - (gnd > 0 ? _sim.Voltage(gnd) : 0);
            bool now = v > High * reference || (v >= Low * reference && level);
            if (now == level) continue;
            _inputs[i] = (entry, pin, node, vdd, gnd, now);
            Call(entry, time, () => entry.Model.OnPin(new PinEvent(pin.Name, now, time)));
        }
        // Avisos agendados y tramas de radio, mezclados en orden de tiempo: un nRF24 tiene que ver el final de su transmisión antes que el ACK que llega después.
        while (true)
        {
            double? timer = _timers.TryPeek(out _, out var next) && next.Time <= time ? next.Time : null;
            double? radio = Radio.NextDelivery is double r && r <= time ? r : null;
            if (timer is null && radio is null) break;
            if (radio is null || timer is double t && t <= radio)
            {
                var item = _timers.Dequeue();
                double at = timer!.Value;
                Call(item.Entry, at, () => item.Entry.Model.OnTimer(item.Tag, at));
            }
            else Radio.DeliverNext(time);
        }
    }

    /// <summary>Un dispositivo de radio como nodo del concentrador: lo que recibe le llega con su instante y un fallo suyo queda en su pieza.</summary>
    private sealed class DeviceRadioNode(DeviceEntry entry, IRadioDevice device) : IRadioNode
    {
        public string Id => entry.Component;

        public RadioTech Tech => device.Tech;

        public double SensitivityDbm => device.SensitivityDbm;

        public bool Wants(RadioPacket packet) => entry.Fault is null && device.Wants(packet);

        public void Receive(in RadioDelivery delivery)
        {
            var d = delivery;
            Call(entry, d.Time, () => device.OnRadio(d));
        }
    }

    /// <summary>Un PWM del micro (o de otro modelo) en el nodo <paramref name="node"/>: lo reciben los pines PWM o de entrada de los modelos en ese nodo.</summary>
    public void DeliverPwm(int node, double time, in PwmDescriptor pwm) => DeliverPwm(node, time, pwm, null);

    internal void DeliverPwm(int node, double time, in PwmDescriptor pwm, DeviceEntry? from)
    {
        if (node <= 0) return;
        var copy = pwm;
        foreach (var e in _entries)
            foreach (var p in e.Model.Info.Pins)
                if (e != from && p.Role is DevicePinRole.Pwm or DevicePinRole.Input && e.Node(p) == node)
                    Call(e, time, () => e.Model.OnPwm(p.Name, copy));
    }

    /// <summary>
    /// El micro pone el nodo a un nivel con su salida en el instante exacto <paramref name="time"/>: las entradas de los modelos en
    /// ese nodo reciben el flanco con su sello aunque el pulso dure menos que un paso del MNA (el disparo de 10 µs del HC-SR04,
    /// la franja de 1-Wire, el pulso E del LCD). La tensión del paso siguiente ya no repite el flanco.
    /// </summary>
    public void DeliverDrive(int node, double time, bool level)
    {
        if (node <= 0) return;
        for (int i = 0; i < _inputs.Count; i++)
        {
            var (entry, pin, n, vdd, gnd, old) = _inputs[i];
            if (n != node || old == level || _syncNodes.Contains(n)) continue;
            _inputs[i] = (entry, pin, n, vdd, gnd, level);
            Call(entry, time, () => entry.Model.OnPin(new PinEvent(pin.Name, level, time)));
        }
    }

    /// <summary>
    /// La cara física (§4.2) de los modelos de la pieza <paramref name="component"/>, tras un paso de física de <paramref name="dt"/>:
    /// la escena la llama desde el hilo del mundo, en el orden de sus dispositivos, con el instante del MNA en que empezó el paso.
    /// </summary>
    public void Physics(string component, IPhysicsContext ctx, double dt)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        foreach (var e in _entries)
            if (e.Component == component) Call(e, ctx.Time, () => e.Model.Physics(ctx, dt));
    }

    /// <summary>La física dejó la pieza <paramref name="component"/> en el instante <paramref name="time"/> (s): sus modelos vuelven a su modo autónomo.</summary>
    public void PhysicsDetached(string component, double time)
    {
        foreach (var e in _entries)
            if (e.Component == component) Call(e, time, e.Model.PhysicsDetached);
    }

    /// <summary>Un evento I²C hacia un modelo, con su instante; un modelo en fallo contesta NACK.</summary>
    public static I2cResponse I2c(DeviceEntry entry, I2cTransaction t)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Fault is not null) return I2cResponse.Nack;
        var response = I2cResponse.Nack;
        entry.Host.Time = t.Time;
        Guard(entry, () => response = entry.Model.OnI2c(t));
        return entry.Fault is not null ? I2cResponse.Nack : response;
    }

    /// <summary>
    /// Un nodo cuyas entradas ya no salen del MNA (que va un retraso L por detrás del micro) sino de las llamadas del micro, en su
    /// instante (layout 1.2): el CS de un dispositivo SPI por <see cref="DeliverSync"/> y la línea de 1-Wire por <see cref="OneWire"/>.
    /// </summary>
    public void SetSync(int node)
    {
        if (node > 0) _syncNodes.Add(node);
    }

    /// <summary>El micro pone un nodo síncrono a un nivel en <paramref name="time"/> (s): los modelos lo ven en el acto.</summary>
    public void DeliverSync(int node, double time, bool level)
    {
        if (node <= 0) return;
        for (int i = 0; i < _inputs.Count; i++)
        {
            var (entry, pin, n, vdd, gnd, old) = _inputs[i];
            if (n != node || old == level) continue;
            _inputs[i] = (entry, pin, n, vdd, gnd, level);
            Call(entry, time, () => entry.Model.OnPin(new PinEvent(pin.Name, level, time)));
        }
    }

    /// <summary>Lo que el micro manda por una UART cuyo TX va al nodo <paramref name="node"/>: lo reciben los RX de los modelos de ese nodo.</summary>
    public void DeliverUart(int node, double time, ReadOnlyMemory<byte> bytes)
    {
        if (node <= 0) return;
        foreach (var e in _entries)
            foreach (var p in e.Model.Info.Pins)
                if (p.Role == DevicePinRole.UartRx && e.Node(p) == node)
                    Call(e, time, () => e.Model.OnUart(bytes.Span, time));
    }

    /// <summary>Un modelo mandó bytes por su TX (nodo, instante en s, bytes): el micro cuya RX lee ese nodo los recibe.</summary>
    public event Action<int, double, byte[]>? UartSent;

    internal void SendUart(int node, double time, byte[] bytes) => UartSent?.Invoke(node, time, bytes);

    /// <summary>Una franja de 1-Wire hacia un modelo, con su instante; uno en fallo no contesta.</summary>
    public static OneWireResponse OneWire(DeviceEntry entry, OneWireSlot slot)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Fault is not null) return default;
        var response = default(OneWireResponse);
        entry.Host.Time = slot.Time;
        Guard(entry, () => response = entry.Model.OnOneWire(slot));
        return entry.Fault is not null ? default : response;
    }

    /// <summary>Un byte de SPI hacia un modelo, con su instante; devuelve el de MISO (0xFF si falla).</summary>
    public static byte Spi(DeviceEntry entry, byte mosi, double time)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Fault is not null) return 0xFF;
        byte miso = 0xFF;
        entry.Host.Time = time;
        Guard(entry, () => miso = entry.Model.OnSpi(mosi, time));
        return entry.Fault is not null ? (byte)0xFF : miso;
    }

    internal void Schedule(DeviceEntry entry, double time, int tag) => _timers.Enqueue((entry, tag), (time, _seq++));

    private static void Call(DeviceEntry entry, double time, Action call)
    {
        if (entry.Fault is not null) return;
        entry.Host.Time = time;
        Guard(entry, call);
    }

    /// <summary>Un modelo de terceros que lanza queda en rojo con el motivo; la simulación sigue.</summary>
    private static void Guard(DeviceEntry entry, Action call)
    {
        try { call(); }
        catch (Exception e) when (e is InvalidOperationException or InvalidDataException or ArgumentException or ArithmeticException or IndexOutOfRangeException or KeyNotFoundException)
        {
            entry.Host.Fault = $"{entry.Model.Info.Name} de {entry.Component} falló: {e.Message}";
        }
    }
}

/// <summary>El anfitrión de un modelo: agenda, salidas, registro y magnitudes de su pieza.</summary>
internal sealed class DeviceHost(DeviceBank bank, string component, string id, ComponentDefinition definition, IDictionary<string, double> quantities) : IDeviceHost
{
    public const int MaxTransactions = 2000;
    private readonly Queue<DeviceTransaction> _log = new();
    private DeviceTransaction[]? _view;

    public DeviceEntry? Entry { get; set; }

    public DevicePinDriver? Driver { get; set; }

    public string[] Outputs { get; set; } = [];

    public string? Fault { get; set; }

    public string Component => component;

    public double Time { get; set; }

    public RadioHub Radio => bank.Radio;

    public ulong Seed { get; } = Fnv(component + "/" + id);

    public IDictionary<string, double> Quantities => quantities;

    public long TransactionCount { get; private set; }

    public IReadOnlyList<DeviceTransaction> Transactions => _view ??= [.. _log];

    public double Param(string name, double fallback) => definition.Electrical.Param(name, fallback);

    public void Schedule(double time, int tag) => bank.Schedule(Entry!, Math.Max(time, Time), tag);

    public void SetPin(string pin, bool? level) => Driver!.Set(Output(pin), level, Time);

    public void SendUart(string pin, ReadOnlySpan<byte> bytes)
    {
        if (Entry!.Model.Info.Pins.FirstOrDefault(p => p.Name == pin && p.Role == DevicePinRole.UartTx) is not { } tx)
            throw new ArgumentException($"«{pin}» no es el TX de una UART del dispositivo.", nameof(pin));
        bank.SendUart(Entry.Node(tx), Time, bytes.ToArray());
    }

    public void SetPwm(string pin, PwmDescriptor? pwm)
    {
        int i = Output(pin);
        Driver!.SetDuty(i, pwm is { Active: true } p ? p.Duty : null, Time);
        var off = new PwmDescriptor(-1, i, false, 0, 0, 0, 0, 0);
        bank.DeliverPwm(Driver.Nodes[2 + i], Time, pwm ?? off, Entry);
    }

    private int Output(string pin)
    {
        int i = Array.IndexOf(Outputs, pin);
        if (i < 0 || Driver is null) throw new ArgumentException($"«{pin}» no es una salida del dispositivo.", nameof(pin));
        return i;
    }

    public void Log(string bus, string text) => Log(bus, text, Time);

    public void Log(string bus, string text, double time)
    {
        if (_log.Count == MaxTransactions) _log.Dequeue();
        _log.Enqueue(new DeviceTransaction(time, bus, text));
        TransactionCount++;
        _view = null;
    }

    private static ulong Fnv(string text)
    {
        ulong h = 14695981039346656037;
        foreach (char ch in text) h = (h ^ ch) * 1099511628211;
        return h;
    }
}

/// <summary>
/// Las salidas de un dispositivo: cada una, a VDD o a GND por su resistencia de salida, al aire (alta impedancia) o, con PWM, su
/// valor medio (el ciclo útil reparte la conductancia entre VDD y GND: la tensión media con la misma resistencia de Thevenin).
/// Da al micro el instante exacto de cada cambio (<see cref="ITimedSwitch"/>), como el comparador del KY-024.
/// </summary>
public sealed class DevicePinDriver : Element, ITimedSwitch
{
    private readonly double?[] _duty;
    private readonly Dictionary<int, double> _switched = [];

    public DevicePinDriver(int gnd, int vdd, int[] outputs, double ohms = 50) : base([gnd, vdd, .. outputs])
    {
        _duty = new double?[outputs.Length];
        Ohms = ohms;
    }

    public double Ohms { get; }

    /// <summary>Nivel de la salida: alto, bajo o al aire; con PWM, alto si su ciclo útil pasa de la mitad.</summary>
    public bool? Level(int output) => _duty[output] is double d ? d > 0.5 : null;

    public double? Duty(int output) => _duty[output];

    public void Set(int output, bool? level, double time = double.NaN) => SetDuty(output, level is bool b ? (b ? 1 : 0) : null, time);

    public void SetDuty(int output, double? duty, double time = double.NaN)
    {
        if (_duty[output] == duty) return;
        _duty[output] = duty;
        if (!double.IsNaN(time)) _switched[Nodes[2 + output]] = time;
        Invalidate();
    }

    /// <summary>El sello del último cambio de la salida de ese nodo, una sola vez.</summary>
    public bool TryGetSwitch(int node, out double seconds) => _switched.Remove(node, out seconds);

    internal override void StampMatrix(Stamper s)
    {
        for (int i = 0; i < _duty.Length; i++)
        {
            if (_duty[i] is not double d) continue;
            if (d > 0) s.Conductance(Nodes[2 + i], Nodes[1], d / Ohms);
            if (d < 1) s.Conductance(Nodes[2 + i], Nodes[0], (1 - d) / Ohms);
        }
    }
}
