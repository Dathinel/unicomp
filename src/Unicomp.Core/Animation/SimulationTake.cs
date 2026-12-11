// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Devices;
using Unicomp.Core.Editor;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Sync;
using Unicomp.Core.Warnings;

namespace Unicomp.Core.Animation;

/// <summary>
/// Una toma de la simulación (diseno-equipo-animacion-plataformas.md §4.4): los estados de cada instante en tiempo virtual (tensiones de
/// los nodos, corrientes, LED, resistencias al rojo, avisos, lo que pintan los dispositivos de F4 —el ángulo de los servos y motores, las
/// pantallas— y, con F5, los marcos de las piezas de la física). Reproducirla no vuelve a simular: <see cref="SnapshotAt(double, CircuitNodes)"/>,
/// <see cref="VisualsAt"/> y <see cref="FramesAt"/> devuelven lo guardado en el instante pedido (el último estado en o antes de él), así
/// que dos reproducciones dan exactamente lo mismo. Se guarda en <c>anim/&lt;id&gt;.bin</c> dentro del proyecto (<see cref="Write"/>).
/// </summary>
public sealed class SimulationTake
{
    /// <summary>Cada cuánto (s de simulación) se guarda un estado: 60 por segundo, como el 3D.</summary>
    public const double DefaultInterval = 1.0 / 60;
    private const string Magic = "UCTK";
    // 3: con el LED de la placa de los micros en cada estado. La 2 (sin él) se sigue leyendo.
    private const int FormatVersion = 3, OldestVersion = 2;
    // Separa pieza y pin en las corrientes por pin: una referencia o un pin con «.» no se parte mal.
    private const char PinSeparator = '\u001F';

    private readonly List<string> _currents = [], _pins = [], _leds = [], _hot = [], _parts = [], _strings = [], _boards = [];
    private readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);
    private readonly List<CircuitWarning> _warnings = [];
    private readonly Dictionary<CircuitWarning, int> _warningIndex = [];
    private readonly List<DeviceFramebuffer> _screens = [];
    private readonly Dictionary<string, int> _lastScreen = new(StringComparer.Ordinal);
    private readonly List<Frame> _frames = [];

    /// <summary>Lo que pinta un dispositivo: pieza y modelo (en <c>_strings</c>), valores con nombre, texto y pantalla (en <c>_screens</c>, −1 sin ella).</summary>
    private sealed record Visual(int Component, int Device, int[] Names, double[] Values, int Text, int Screen);

    private sealed record Frame(double Time, bool Converged, float[] Volts, float[] Amps, float[] PinAmps, byte[] LedState, float[] LedGlow, int[] Hot, float[] Poses, int[] Warnings, Visual[] Visuals,
        int[] BoardLeds);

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

    /// <summary>Lo que ocupa más o menos en memoria y en el archivo (bytes): el tope de una grabación olvidada.</summary>
    public long ApproxBytes { get; private set; }

    /// <summary>El instante (s de simulación) del último estado guardado, o null si no hay ninguno.</summary>
    public double? LastTime => _frames.Count == 0 ? null : _frames[^1].Time;

    /// <summary>Lo que dura (s de simulación) del primer estado al último.</summary>
    public double Duration => _frames.Count < 2 ? 0 : _frames[^1].Time - _frames[0].Time;

    /// <summary>Las piezas de la física que trae.</summary>
    public IReadOnlyList<string> Parts => _parts;

    /// <summary>Los nodos del circuito tal como los numera la simulación: con ellos <see cref="SnapshotAt(double, CircuitNodes)"/> no los rehace en cada cuadro.</summary>
    public static CircuitNodes NodesOf(Circuit.Circuit circuit, ComponentCatalog catalog) => new(circuit, catalog);

    /// <summary>
    /// Guarda el estado si toca (ha pasado <see cref="Interval"/> de tiempo virtual desde el último). Devuelve si lo guardó. Una instantánea
    /// de otro circuito (otro número de nodos) o de un instante anterior no entra. <paramref name="frames"/>: las piezas de la física (las que
    /// falten se quedan donde estaban en el estado anterior); <paramref name="visuals"/>: lo que pintan los dispositivos (<c>LiveSimulation.DeviceVisuals</c>).
    /// </summary>
    public bool Add(SimulationSnapshot snapshot, IReadOnlyDictionary<string, Rigid>? frames = null, IReadOnlyList<(string Component, string Device, DeviceVisual Visual)>? visuals = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (NodeCount >= 0 && snapshot.Nodes.Count != NodeCount || snapshot.NodeVoltages.Count != snapshot.Nodes.Count) return false;
        if (_frames.Count > 0 && snapshot.Time < _frames[^1].Time + Interval * (1 - 1e-9)) return false;
        NodeCount = snapshot.Nodes.Count;
        var volts = new float[snapshot.NodeVoltages.Count];
        for (int i = 0; i < volts.Length; i++) volts[i] = (float)snapshot.NodeVoltages[i];
        var amps = Values(_currents, "i:", snapshot.Currents.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => (kv.Key, kv.Value)));
        var pinAmps = Values(_pins, "p:", snapshot.PinCurrents.OrderBy(kv => kv.Key.Component, StringComparer.Ordinal).ThenBy(kv => kv.Key.Pin, StringComparer.Ordinal)
            .Select(kv => (kv.Key.Component + PinSeparator + kv.Key.Pin, kv.Value)));
        var ledState = new byte[_leds.Count + snapshot.Leds.Keys.Count(k => !_index.ContainsKey("l:" + k))];
        var ledGlow = new float[ledState.Length];
        foreach (var (reference, status) in snapshot.Leds.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            int at = Slot(_leds, "l:", reference);
            ledState[at] = (byte)(status.State + 1);
            ledGlow[at] = status.Brightness;
        }
        var hot = snapshot.Overheated.Order(StringComparer.Ordinal).Select(r => Slot(_hot, "h:", r)).ToArray();
        var boards = snapshot.BoardLeds.Order(StringComparer.Ordinal).Select(r => Slot(_boards, "b:", r)).ToArray();
        // La física se retiene: sin marcos nuevos (o sin los de una pieza), la pieza sigue donde estaba.
        float[] poses = _frames.Count > 0 ? _frames[^1].Poses : [];
        if (frames is { Count: > 0 })
        {
            foreach (var id in frames.Keys.Order(StringComparer.Ordinal)) Slot(_parts, "f:", id);
            var previous = poses;
            poses = new float[_parts.Count * 12];
            Array.Fill(poses, float.NaN);
            previous.CopyTo(poses, 0);
            foreach (var (id, frame) in frames)
            {
                var m = frame.ToMatrix12();
                int at = _index["f:" + id] * 12;
                for (int k = 0; k < 12; k++) poses[at + k] = (float)m[k];
            }
        }
        var warnings = snapshot.Warnings.Select(w =>
        {
            if (_warningIndex.TryGetValue(w, out int at)) return at;
            _warnings.Add(w);
            return _warningIndex[w] = _warnings.Count - 1;
        }).ToArray();
        var shown = (visuals ?? []).OrderBy(v => v.Component, StringComparer.Ordinal).ThenBy(v => v.Device, StringComparer.Ordinal).Select(v =>
        {
            var values = v.Visual.Values.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToList();
            int screen = -1;
            if (v.Visual.Framebuffer is { } fb)
            {
                string key = v.Component + PinSeparator + v.Device;
                // Una pantalla que no cambió se guarda una vez: un OLED quieto no llena la toma.
                if (_lastScreen.TryGetValue(key, out int last) && _screens[last] is var old && old.Width == fb.Width && old.Height == fb.Height && old.Rgba.AsSpan().SequenceEqual(fb.Rgba)) screen = last;
                else
                {
                    _screens.Add(fb with { Rgba = (byte[])fb.Rgba.Clone() });
                    screen = _lastScreen[key] = _screens.Count - 1;
                    ApproxBytes += fb.Rgba.Length;
                }
            }
            return new Visual(String(v.Component), String(v.Device), [.. values.Select(kv => String(kv.Key))], [.. values.Select(kv => kv.Value)], v.Visual.Text is { } t ? String(t) : -1, screen);
        }).ToArray();
        _frames.Add(new Frame(snapshot.Time, snapshot.Converged, volts, amps, pinAmps, ledState, ledGlow, hot, poses, warnings, shown, boards));
        ApproxBytes += 32 + 4L * (volts.Length + amps.Length + pinAmps.Length + ledGlow.Length + hot.Length + warnings.Length + boards.Length) + ledState.Length
            + (ReferenceEquals(poses, _frames.Count > 1 ? _frames[^2].Poses : null) ? 0 : 4L * poses.Length) + shown.Sum(v => 24 + 12L * v.Values.Length);
        return true;
    }

    private int String(string text) => Slot(_strings, "s:", text);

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
        return _frames.Count == 0 ? null : SnapshotAt(seconds, NodesOf(circuit, catalog));
    }

    /// <summary>Como la otra, con los nodos ya hechos (<see cref="NodesOf"/>).</summary>
    public SimulationSnapshot? SnapshotAt(double seconds, CircuitNodes nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        if (FrameAt(seconds) is not { } f || nodes.Count != NodeCount) return null;
        var currents = new Dictionary<string, double>(StringComparer.Ordinal);
        for (int i = 0; i < f.Amps.Length; i++) currents[_currents[i]] = f.Amps[i];
        var pins = new Dictionary<PinRef, double>();
        for (int i = 0; i < f.PinAmps.Length; i++)
        {
            int cut = _pins[i].IndexOf(PinSeparator, StringComparison.Ordinal);
            pins[new PinRef(_pins[i][..cut], _pins[i][(cut + 1)..])] = f.PinAmps[i];
        }
        var leds = new Dictionary<string, LedStatus>(StringComparer.Ordinal);
        for (int i = 0; i < f.LedState.Length; i++)
            if (f.LedState[i] > 0) leds[_leds[i]] = new LedStatus((LedState)(f.LedState[i] - 1), f.LedGlow[i]);
        var hot = f.Hot.Select(i => _hot[i]).ToHashSet(StringComparer.Ordinal);
        var boards = f.BoardLeds.Select(i => _boards[i]).ToHashSet(StringComparer.Ordinal);
        return new SimulationSnapshot(f.Time, f.Converged, nodes, f.Volts.Select(v => (double)v).ToArray(), currents, leds, new Dictionary<string, LedBurn>(), hot)
        {
            PinCurrents = pins,
            Warnings = [.. f.Warnings.Select(i => _warnings[i])],
            BoardLeds = boards,
        };
    }

    /// <summary>Lo que pintaban los dispositivos en ese instante (el ángulo de los servos, las pantallas), como <c>LiveSimulation.DeviceVisuals</c>; vacío si la toma no trae.</summary>
    public IReadOnlyList<(string Component, string Device, DeviceVisual Visual)> VisualsAt(double seconds)
    {
        if (FrameAt(seconds) is not { } f) return [];
        return [.. f.Visuals.Select(v => (_strings[v.Component], _strings[v.Device], new DeviceVisual(
            v.Names.Select((n, i) => (Name: _strings[n], Value: v.Values[i])).ToDictionary(x => x.Name, x => x.Value, StringComparer.Ordinal),
            v.Text >= 0 ? _strings[v.Text] : null, v.Screen >= 0 ? _screens[v.Screen] : null)))];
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
            foreach (var names in new[] { _currents, _pins, _leds, _hot, _parts, _strings })
            {
                w.Write(names.Count);
                foreach (var n in names) Text(w, n);
            }
            w.Write(_boards.Count);
            foreach (var b in _boards) Text(w, b);
            w.Write(_warnings.Count);
            foreach (var x in _warnings)
            {
                Text(w, x.Code);
                Text(w, x.ComponentId);
                Text(w, x.Message);
                w.Write((int)x.Severity);
                w.Write(x.PinId is not null);
                if (x.PinId is not null) Text(w, x.PinId);
            }
            w.Write(_screens.Count);
            foreach (var s in _screens)
            {
                w.Write(s.Width);
                w.Write(s.Height);
                w.Write(s.Rgba.Length);
                w.Write(s.Rgba);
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
                Ints(w, f.Hot);
                Floats(w, f.Poses);
                Ints(w, f.Warnings);
                w.Write(f.Visuals.Length);
                foreach (var v in f.Visuals)
                {
                    w.Write(v.Component);
                    w.Write(v.Device);
                    Ints(w, v.Names);
                    foreach (var x in v.Values) w.Write(x);
                    w.Write(v.Text);
                    w.Write(v.Screen);
                }
                Ints(w, f.BoardLeds);
            }
        }
        return memory.ToArray();
    }

    private static void Text(BinaryWriter w, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        w.Write(bytes.Length);
        w.Write(bytes);
    }

    private static void Floats(BinaryWriter w, float[] values)
    {
        w.Write(values.Length);
        foreach (var v in values) w.Write(v);
    }

    private static void Ints(BinaryWriter w, int[] values)
    {
        w.Write(values.Length);
        foreach (var v in values) w.Write(v);
    }

    /// <summary>Lee una toma de <see cref="Write"/>. Un archivo dañado, hostil o de otra versión da <see cref="InvalidDataException"/>.</summary>
    public static SimulationTake Read(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        try
        {
            using var r = new BinaryReader(new MemoryStream(data), Encoding.UTF8);
            if (Encoding.ASCII.GetString(r.ReadBytes(4)) != Magic) throw new InvalidDataException("No es una toma de Unicomp.");
            int version = r.ReadInt32();
            if (version < OldestVersion || version > FormatVersion)
                throw new InvalidDataException($"Toma de la versión {version}; esta lee de la {OldestVersion} a la {FormatVersion}.");
            double interval = r.ReadDouble();
            if (!(interval > 0) || !double.IsFinite(interval)) throw Damaged();
            var take = new SimulationTake(interval) { Speed = r.ReadDouble() };
            take.NodeCount = r.ReadInt32();
            foreach (var (names, kind) in new[] { (take._currents, "i:"), (take._pins, "p:"), (take._leds, "l:"), (take._hot, "h:"), (take._parts, "f:"), (take._strings, "s:") })
            {
                int n = ReadCount(r);
                for (int i = 0; i < n; i++) take.Slot(names, kind, ReadText(r));
                if (names.Count != n) throw Damaged();
            }
            if (take._pins.Any(p => p.IndexOf(PinSeparator, StringComparison.Ordinal) < 1)) throw Damaged();
            if (version >= 3)
            {
                int n = ReadCount(r);
                for (int i = 0; i < n; i++) take.Slot(take._boards, "b:", ReadText(r));
                if (take._boards.Count != n) throw Damaged();
            }
            int warnings = ReadCount(r);
            for (int i = 0; i < warnings; i++)
            {
                var x = new CircuitWarning(ReadText(r), ReadText(r), ReadText(r), (Severity)r.ReadInt32(), r.ReadBoolean() ? ReadText(r) : null);
                if (!Enum.IsDefined(x.Severity) || !take._warningIndex.TryAdd(x, take._warnings.Count)) throw Damaged();
                take._warnings.Add(x);
            }
            int screens = ReadCount(r);
            for (int i = 0; i < screens; i++)
            {
                int width = r.ReadInt32(), height = r.ReadInt32();
                var rgba = Bytes(r, ReadCount(r));
                if (width <= 0 || height <= 0 || (long)width * height * 4 != rgba.Length) throw Damaged();
                take._screens.Add(new DeviceFramebuffer(width, height, rgba));
            }
            int frames = ReadCount(r);
            for (int i = 0; i < frames; i++)
            {
                double time = r.ReadDouble();
                bool converged = r.ReadBoolean();
                float[] volts = ReadFloats(r), amps = ReadFloats(r), pinAmps = ReadFloats(r);
                var ledState = Bytes(r, ReadCount(r));
                var ledGlow = ReadFloats(r);
                var hot = ReadInts(r);
                var poses = ReadFloats(r);
                var frameWarnings = ReadInts(r);
                var visuals = new Visual[ReadCount(r)];
                for (int k = 0; k < visuals.Length; k++)
                {
                    int component = r.ReadInt32(), device = r.ReadInt32();
                    var names = ReadInts(r);
                    var values = new double[names.Length];
                    for (int j = 0; j < values.Length; j++) values[j] = r.ReadDouble();
                    visuals[k] = new Visual(component, device, names, values, r.ReadInt32(), r.ReadInt32());
                    bool String(int s) => (uint)s < take._strings.Count;
                    if (!String(component) || !String(device) || !names.All(String) || visuals[k].Text != -1 && !String(visuals[k].Text) || visuals[k].Screen < -1 || visuals[k].Screen >= take._screens.Count)
                        throw Damaged();
                }
                int[] boardLeds = version >= 3 ? ReadInts(r) : [];
                if (boardLeds.Any(b => (uint)b >= take._boards.Count)) throw Damaged();
                if (amps.Length > take._currents.Count || pinAmps.Length > take._pins.Count || ledState.Length > take._leds.Count || ledGlow.Length != ledState.Length
                    || ledState.Any(s => s > (byte)LedState.Burnt + 1)
                    || hot.Any(h => (uint)h >= take._hot.Count) || frameWarnings.Any(h => (uint)h >= take._warnings.Count)
                    || poses.Length > take._parts.Count * 12 || poses.Length % 12 != 0 || volts.Length != take.NodeCount
                    || !double.IsFinite(time) || i > 0 && time < take._frames[^1].Time)
                    throw Damaged();
                // La física retenida comparte el array con el estado anterior, como al grabar.
                if (i > 0 && take._frames[^1].Poses.AsSpan().SequenceEqual(poses)) poses = take._frames[^1].Poses;
                take._frames.Add(new Frame(time, converged, volts, amps, pinAmps, ledState, ledGlow, hot, poses, frameWarnings, visuals, boardLeds));
            }
            if (r.BaseStream.Position != data.Length) throw Damaged();
            return take;
        }
        catch (Exception e) when (e is EndOfStreamException or IOException or FormatException or ArgumentException or OverflowException or DecoderFallbackException)
        {
            throw new InvalidDataException("La toma está dañada o cortada.", e);
        }
    }

    private static InvalidDataException Damaged() => new("La toma está dañada.");

    // Ninguna cuenta del archivo puede pedir más de lo que le queda por leer: un archivo ajeno no reserva gigas.
    private static int ReadCount(BinaryReader r) =>
        r.ReadInt32() is var n && n >= 0 && n <= r.BaseStream.Length - r.BaseStream.Position ? n : throw Damaged();

    private static byte[] Bytes(BinaryReader r, int count) => r.ReadBytes(count) is { } bytes && bytes.Length == count ? bytes : throw new EndOfStreamException();

    private static string ReadText(BinaryReader r) => new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(Bytes(r, ReadCount(r)));

    private static float[] ReadFloats(BinaryReader r)
    {
        var values = new float[ReadCount(r)];
        for (int i = 0; i < values.Length; i++) values[i] = r.ReadSingle();
        return values;
    }

    private static int[] ReadInts(BinaryReader r)
    {
        var values = new int[ReadCount(r)];
        for (int i = 0; i < values.Length; i++) values[i] = r.ReadInt32();
        return values;
    }
}
