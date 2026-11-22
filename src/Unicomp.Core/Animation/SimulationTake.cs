using System.Text;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Animation;

/// <summary>
/// Una toma de la simulación (diseno-equipo-animacion-plataformas.md §4.4): los estados de cada instante en tiempo virtual (tensiones de
/// los nodos, corrientes, LED, resistencias al rojo y, con F5, los marcos de las piezas de la física). Reproducirla no vuelve a simular:
/// <see cref="SnapshotAt"/> y <see cref="FramesAt"/> devuelven lo guardado en el instante pedido (el último estado en o antes de él), así
/// que dos reproducciones dan exactamente lo mismo. Se guarda en <c>anim/&lt;id&gt;.bin</c> dentro del proyecto (<see cref="Write"/>).
/// </summary>
public sealed class SimulationTake
{
    /// <summary>Cada cuánto (s de simulación) se guarda un estado: 60 por segundo, como el 3D.</summary>
    public const double DefaultInterval = 1.0 / 60;
    private const string Magic = "UCTK";
    private const int FormatVersion = 1;

    private readonly List<string> _currents = [], _pins = [], _leds = [], _hot = [], _parts = [];
    private readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);
    private readonly List<Frame> _frames = [];

    private sealed record Frame(double Time, bool Converged, float[] Volts, float[] Amps, float[] PinAmps, byte[] LedState, float[] LedGlow, int[] Hot, float[] Poses);

    public SimulationTake(double interval = DefaultInterval)
    {
        Interval = interval > 0 && double.IsFinite(interval) ? interval : throw new ArgumentOutOfRangeException(nameof(interval));
    }

    public double Interval { get; }

    /// <summary>Cuántos nodos tenía el circuito al grabar: si el circuito cambió, la toma ya no encaja y no se reproduce.</summary>
    public int NodeCount { get; private set; } = -1;

    /// <summary>A qué velocidad iba la simulación respecto al tiempo real (media de la grabación), por si el alumno quiere enseñarlo.</summary>
    public double Speed { get; set; } = 1;

    public int Count => _frames.Count;

    /// <summary>El instante (s de simulación) del último estado guardado, o null si no hay ninguno.</summary>
    public double? LastTime => _frames.Count == 0 ? null : _frames[^1].Time;

    /// <summary>Lo que dura (s de simulación) del primer estado al último.</summary>
    public double Duration => _frames.Count < 2 ? 0 : _frames[^1].Time - _frames[0].Time;

    /// <summary>Las piezas de la física que trae.</summary>
    public IReadOnlyList<string> Parts => _parts;

    /// <summary>
    /// Guarda el estado si toca (ha pasado <see cref="Interval"/> de tiempo virtual desde el último). Devuelve si lo guardó. Una instantánea
    /// de otro circuito (otro número de nodos) o de un instante anterior no entra.
    /// </summary>
    public bool Add(SimulationSnapshot snapshot, IReadOnlyDictionary<string, Rigid>? frames = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (NodeCount >= 0 && snapshot.Nodes.Count != NodeCount || snapshot.NodeVoltages.Count != snapshot.Nodes.Count) return false;
        if (_frames.Count > 0 && snapshot.Time < _frames[^1].Time + Interval * (1 - 1e-9)) return false;
        NodeCount = snapshot.Nodes.Count;
        var volts = new float[snapshot.NodeVoltages.Count];
        for (int i = 0; i < volts.Length; i++) volts[i] = (float)snapshot.NodeVoltages[i];
        var amps = Values(_currents, "i:", snapshot.Currents.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => (kv.Key, kv.Value)));
        var pinAmps = Values(_pins, "p:", snapshot.PinCurrents.OrderBy(kv => kv.Key.Component, StringComparer.Ordinal).ThenBy(kv => kv.Key.Pin, StringComparer.Ordinal)
            .Select(kv => (kv.Key.Component + "." + kv.Key.Pin, kv.Value)));
        var ledState = new byte[_leds.Count + snapshot.Leds.Keys.Count(k => !_index.ContainsKey("l:" + k))];
        var ledGlow = new float[ledState.Length];
        foreach (var (reference, status) in snapshot.Leds.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            int at = Slot(_leds, "l:", reference);
            ledState[at] = (byte)(status.State + 1);
            ledGlow[at] = status.Brightness;
        }
        var hot = snapshot.Overheated.Order(StringComparer.Ordinal).Select(r => Slot(_hot, "h:", r)).ToArray();
        float[] poses = [];
        if (frames is { Count: > 0 })
        {
            foreach (var id in frames.Keys.Order(StringComparer.Ordinal)) Slot(_parts, "f:", id);
            poses = new float[_parts.Count * 12];
            Array.Fill(poses, float.NaN);
            foreach (var (id, frame) in frames)
            {
                var m = frame.ToMatrix12();
                int at = _index["f:" + id] * 12;
                for (int k = 0; k < 12; k++) poses[at + k] = (float)m[k];
            }
        }
        _frames.Add(new Frame(snapshot.Time, snapshot.Converged, volts, amps, pinAmps, ledState, ledGlow, hot, poses));
        return true;
    }

    private float[] Values(List<string> names, string kind, IEnumerable<(string Name, double Value)> values)
    {
        var list = values.ToList();
        foreach (var (name, _) in list) Slot(names, kind, name);
        var result = new float[names.Count];
        foreach (var (name, value) in list) result[_index[kind + name]] = (float)value;
        return result;
    }

    private int Slot(List<string> names, string kind, string name)
    {
        if (_index.TryGetValue(kind + name, out int at)) return at;
        _index[kind + name] = names.Count;
        names.Add(name);
        return names.Count - 1;
    }

    private Frame? FrameAt(double seconds)
    {
        if (_frames.Count == 0) return null;
        double t = _frames[0].Time + seconds;
        int lo = 0, hi = _frames.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (_frames[mid].Time <= t + 1e-12) lo = mid;
            else hi = mid - 1;
        }
        return _frames[lo];
    }

    /// <summary>
    /// El estado guardado <paramref name="seconds"/> después del primero (antes del principio, el primero; después del final, el último),
    /// como instantánea de la simulación del circuito <paramref name="circuit"/>. Null si la toma está vacía o el circuito ya no tiene los nodos de entonces.
    /// </summary>
    public SimulationSnapshot? SnapshotAt(double seconds, Circuit.Circuit circuit, ComponentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(catalog);
        if (FrameAt(seconds) is not { } f) return null;
        var nodes = new CircuitNodes(circuit, catalog);
        if (nodes.Count != NodeCount) return null;
        var currents = new Dictionary<string, double>(StringComparer.Ordinal);
        for (int i = 0; i < f.Amps.Length; i++) currents[_currents[i]] = f.Amps[i];
        var pins = new Dictionary<PinRef, double>();
        for (int i = 0; i < f.PinAmps.Length; i++)
        {
            int dot = _pins[i].IndexOf('.', StringComparison.Ordinal);
            pins[new PinRef(_pins[i][..dot], _pins[i][(dot + 1)..])] = f.PinAmps[i];
        }
        var leds = new Dictionary<string, LedStatus>(StringComparer.Ordinal);
        for (int i = 0; i < f.LedState.Length; i++)
            if (f.LedState[i] > 0) leds[_leds[i]] = new LedStatus((LedState)(f.LedState[i] - 1), f.LedGlow[i]);
        var hot = f.Hot.Select(i => _hot[i]).ToHashSet(StringComparer.Ordinal);
        return new SimulationSnapshot(f.Time, f.Converged, nodes, f.Volts.Select(v => (double)v).ToArray(), currents, leds, new Dictionary<string, LedBurn>(), hot)
        {
            PinCurrents = pins,
        };
    }

    /// <summary>Los marcos de las piezas de la física en ese instante (mm, ensamble), o null si la toma no trae física.</summary>
    public IReadOnlyDictionary<string, Rigid>? FramesAt(double seconds)
    {
        if (FrameAt(seconds) is not { Poses.Length: > 0 } f) return null;
        var frames = new Dictionary<string, Rigid>(StringComparer.Ordinal);
        for (int p = 0; p < f.Poses.Length / 12; p++)
        {
            if (float.IsNaN(f.Poses[p * 12])) continue;
            var m = f.Poses.AsSpan(p * 12, 12);
            frames[_parts[p]] = new Rigid([m[0], m[1], m[2], m[4], m[5], m[6], m[8], m[9], m[10]], new Cad.Kernel.Point3d(m[3], m[7], m[11]));
        }
        return frames;
    }

    /// <summary>La toma en binario (lo que va a <c>anim/&lt;id&gt;.bin</c>; el zip del proyecto lo comprime). Misma toma, mismos bytes.</summary>
    public byte[] Write()
    {
        using var memory = new MemoryStream();
        using (var w = new BinaryWriter(memory, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(Encoding.ASCII.GetBytes(Magic));
            w.Write(FormatVersion);
            w.Write(Interval);
            w.Write(Speed);
            w.Write(NodeCount);
            foreach (var names in new[] { _currents, _pins, _leds, _hot, _parts })
            {
                w.Write(names.Count);
                foreach (var n in names) w.Write(n);
            }
            w.Write(_frames.Count);
            foreach (var f in _frames)
            {
                w.Write(f.Time);
                w.Write(f.Converged);
                Floats(w, f.Volts);
                Floats(w, f.Amps);
                Floats(w, f.PinAmps);
                w.Write(f.LedState.Length);
                w.Write(f.LedState);
                Floats(w, f.LedGlow);
                w.Write(f.Hot.Length);
                foreach (int h in f.Hot) w.Write(h);
                Floats(w, f.Poses);
            }
        }
        return memory.ToArray();
    }

    private static void Floats(BinaryWriter w, float[] values)
    {
        w.Write(values.Length);
        foreach (var v in values) w.Write(v);
    }

    /// <summary>Lee una toma de <see cref="Write"/>. Un archivo dañado o de otra versión da <see cref="InvalidDataException"/>.</summary>
    public static SimulationTake Read(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        try
        {
            using var r = new BinaryReader(new MemoryStream(data), Encoding.UTF8);
            if (Encoding.ASCII.GetString(r.ReadBytes(4)) != Magic) throw new InvalidDataException("No es una toma de Unicomp.");
            if (r.ReadInt32() is var version && version != FormatVersion) throw new InvalidDataException($"Toma de la versión {version}; esta lee la {FormatVersion}.");
            double interval = r.ReadDouble();
            if (!(interval > 0) || !double.IsFinite(interval)) throw new InvalidDataException("La toma está dañada.");
            var take = new SimulationTake(interval) { Speed = r.ReadDouble() };
            take.NodeCount = r.ReadInt32();
            foreach (var (names, kind) in new[] { (take._currents, "i:"), (take._pins, "p:"), (take._leds, "l:"), (take._hot, "h:"), (take._parts, "f:") })
            {
                int n = ReadCount(r, data.Length);
                for (int i = 0; i < n; i++) take.Slot(names, kind, r.ReadString());
            }
            if (take._pins.Any(p => p.IndexOf('.', StringComparison.Ordinal) < 1)) throw new InvalidDataException("La toma está dañada.");
            int frames = ReadCount(r, data.Length);
            for (int i = 0; i < frames; i++)
            {
                double time = r.ReadDouble();
                bool converged = r.ReadBoolean();
                float[] volts = ReadFloats(r, data.Length), amps = ReadFloats(r, data.Length), pinAmps = ReadFloats(r, data.Length);
                var ledState = r.ReadBytes(ReadCount(r, data.Length));
                var ledGlow = ReadFloats(r, data.Length);
                var hot = new int[ReadCount(r, data.Length)];
                for (int k = 0; k < hot.Length; k++) hot[k] = r.ReadInt32();
                var poses = ReadFloats(r, data.Length);
                if (amps.Length > take._currents.Count || pinAmps.Length > take._pins.Count || ledState.Length > take._leds.Count || ledGlow.Length != ledState.Length
                    || hot.Any(h => (uint)h >= take._hot.Count) || poses.Length > take._parts.Count * 12 || poses.Length % 12 != 0 || volts.Length != take.NodeCount
                    || !double.IsFinite(time) || i > 0 && time < take._frames[^1].Time)
                    throw new InvalidDataException("La toma está dañada.");
                take._frames.Add(new Frame(time, converged, volts, amps, pinAmps, ledState, ledGlow, hot, poses));
            }
            return take;
        }
        catch (Exception e) when (e is EndOfStreamException or IOException or FormatException or ArgumentException or OverflowException)
        {
            throw new InvalidDataException("La toma está dañada o cortada.", e);
        }
    }

    // Ninguna cuenta del archivo puede pedir más elementos que bytes tiene: un archivo ajeno no reserva gigas.
    private static int ReadCount(BinaryReader r, int limit) => r.ReadInt32() is var n && n >= 0 && n <= limit ? n : throw new InvalidDataException("La toma está dañada.");

    private static float[] ReadFloats(BinaryReader r, int limit)
    {
        var values = new float[ReadCount(r, limit)];
        for (int i = 0; i < values.Length; i++) values[i] = r.ReadSingle();
        return values;
    }
}
