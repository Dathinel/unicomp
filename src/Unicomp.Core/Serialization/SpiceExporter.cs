// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Simulation;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Serialization;

/// <summary>Opciones de la exportación SPICE. TranStop null pide <c>.op</c>; con valor, <c>.tran TranStep TranStop</c>.
/// ModelsDirectory: carpeta con los macromodelos de los integrados (<c>&lt;Id&gt;*.lib</c> con un <c>.SUBCKT</c> de 5 nodos
/// IN+ IN− V+ V− OUT, como LM358_NS.lib y LM393_TI.lib); sin ella el op-amp sale con el equivalente de fuentes B del motor.
/// NetNames: nombre de la red de un pin (rótulos del esquema); las demás se nombran solas.</summary>
public sealed record SpiceOptions
{
    public string? Title { get; init; }
    public string? ModelsDirectory { get; init; }
    public double? TranStep { get; init; }
    public double? TranStop { get; init; }
    /// <summary>El transitorio arranca con todo descargado (<c>uic</c>), como la simulación en vivo desde t = 0; false, desde el punto de reposo.</summary>
    public bool FromZero { get; init; }
    public IReadOnlyDictionary<PinRef, string>? NetNames { get; init; }
}

/// <summary>Deck exportado: el texto, las referencias que quedaron sin modelo (van como comentario <c>* SIN MODELO</c>) y el nombre SPICE de cada nodo de <see cref="CircuitNodes"/> (el 0 es la masa; null si el nodo no sale en el deck).</summary>
public sealed record SpiceDeck(string Text, IReadOnlyList<string> Unmodeled, IReadOnlyList<string?> NodeNames)
{
    /// <summary>Nombre SPICE de la red del pin, o null si no sale en el deck.</summary>
    public string? NodeOf(CircuitNodes nodes, PinRef pin) => nodes.TryNode(pin, out int n) ? NodeNames[n] : null;
}

/// <summary>
/// Netlist de ngspice de un montaje (Archivo › Exportar): un elemento por pieza con su referencia, los nodos con el nombre de su red,
/// las tarjetas de modelo del motor propio (docs/validacion-ngspice.md) y los macromodelos de los integrados cuando están a mano.
/// Sale del mismo <see cref="CircuitAnalysis.Simulation"/> que simula la app, así que el deck describe lo que Unicomp calcula.
/// </summary>
public static partial class SpiceExporter
{
    [GeneratedRegex(@"^\s*\.subckt\s+(\S+)((?:[ \t]+\S+)+)", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex Subckt();

    private static string F(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    private static string Clean(string s)
    {
        var sb = new StringBuilder(s.Length + 1);
        foreach (char ch in s) sb.Append(char.IsAsciiLetterOrDigit(ch) ? ch : '_');
        return sb.ToString();
    }

    /// <summary>Nombre de elemento SPICE: la referencia si ya empieza por la letra de su tipo (R1, CF1); si no, con ella delante (D_LED2).</summary>
    private static string Name(char letter, string reference) =>
        reference.Length > 0 && char.ToUpperInvariant(reference[0]) == letter ? Clean(reference) : $"{letter}_{Clean(reference)}";

    public static SpiceDeck Export(Circuit.Circuit circuit, ComponentCatalog catalog, SpiceOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(catalog);
        options ??= new SpiceOptions();
        var sim = CircuitAnalysis.Simulation(circuit, catalog);
        var names = NodeNames(circuit, catalog, sim.Nodes, options.NetNames);
        var used = new bool[names.Length];
        string N(int node) { used[node] = true; return names[node]; }

        var body = new List<string>();
        var models = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var includes = new List<string>();
        var subckts = new List<string>();
        var unmodeled = new List<string>();
        var byElement = sim.Elements.ToDictionary(kv => kv.Value, kv => kv.Key);

        body.Add("* Fuentes");
        foreach (var source in sim.Simulator.Elements.OfType<VoltageSource>())
        {
            string name = byElement.TryGetValue(source, out var reference) ? Name('V', reference) : "V_" + N(source.Nodes[0]);
            body.Add($"{name} {N(source.Nodes[0])} {N(source.Nodes[1])} {Source(source.Waveform)}");
        }

        body.Add("* Piezas");
        foreach (var c in circuit.Components)
        {
            var def = catalog.Get(c.DefinitionId);
            int Pin(string pin) => sim.Nodes.Node(new(c.Reference, def.Pin(pin).Name));
            sim.Elements.TryGetValue(c.Reference, out var element);
            switch (element)
            {
                case VoltageSource: break;
                case Resistor r: body.Add($"{Name('R', c.Reference)} {N(r.Nodes[0])} {N(r.Nodes[1])} {F(r.Ohms)}"); break;
                case Capacitor cap: body.Add($"{Name('C', c.Reference)} {N(cap.Nodes[0])} {N(cap.Nodes[1])} {F(cap.Farads)}"); break;
                case Inductor l: body.Add($"{Name('L', c.Reference)} {N(l.Nodes[0])} {N(l.Nodes[1])} {F(l.Henries)}"); break;
                case Diode d: body.Add($"{Name('D', c.Reference)} {N(d.Nodes[0])} {N(d.Nodes[1])} {DiodeModel(d, models)}"); break;
                case Zener z:
                {
                    // Como lo arma el motor: rodilla K→interno con fuente Vz−0,7 y diodo directo A→K.
                    string inner = Clean(c.Reference) + "_z", dz = DiodeModel(new Diode(0, 0), models);
                    double volts = Math.Max(def.Electrical.MaxVoltage > 0 ? def.Electrical.MaxVoltage : c.Value ?? def.Electrical.Value, 0.5);
                    body.Add($"D_{Clean(c.Reference)}_K {N(z.Nodes[0])} {inner} {dz}");
                    body.Add($"V_{Clean(c.Reference)}_Z {inner} {N(z.Nodes[1])} DC {F(Math.Max(volts - 0.7, 0))}");
                    body.Add($"D_{Clean(c.Reference)}_F {N(z.Nodes[1])} {N(z.Nodes[0])} {dz}");
                    break;
                }
                case Bjt q:
                {
                    string type = def.Electrical.Pnp ? "PNP" : "NPN", model = $"Q{type}_B{Clean(F(q.Beta))}";
                    models[model] = $".model {model} {type}(IS=1e-14 BF={F(q.Beta)} BR=1)";
                    body.Add($"{Name('Q', c.Reference)} {N(q.Nodes[0])} {N(q.Nodes[1])} {N(q.Nodes[2])} {model}");
                    break;
                }
                case Mosfet m:
                {
                    double threshold = (c.Value ?? def.Electrical.Value) is > 0 and var v ? v : 2;
                    string type = def.Electrical.Pnp ? "PMOS" : "NMOS", model = $"M{type}_VT{Clean(F(threshold))}";
                    models[model] = $".model {model} {type}(LEVEL=1 VTO={(def.Electrical.Pnp ? "-" : "")}{F(threshold)} KP=0.1 LAMBDA=0.01)";
                    body.Add($"{Name('M', c.Reference)} {N(m.Nodes[0])} {N(m.Nodes[1])} {N(m.Nodes[2])} {N(m.Nodes[2])} {model} W=1 L=1");
                    break;
                }
                case Potentiometer p:
                    body.Add($"R_{Clean(c.Reference)}_A {N(p.Nodes[0])} {N(p.Nodes[1])} {F(Math.Max(p.Ohms * p.Position, 1e-3))}");
                    body.Add($"R_{Clean(c.Reference)}_B {N(p.Nodes[1])} {N(p.Nodes[2])} {F(Math.Max(p.Ohms * (1 - p.Position), 1e-3))}");
                    break;
                case Switch s:
                    body.Add($"{Name('R', c.Reference)} {N(s.Nodes[0])} {N(s.Nodes[1])} {Contact(s.Closed)} ; interruptor {(s.Closed ? "cerrado" : "abierto")}");
                    break;
                case ChangeoverSwitch spdt:
                    body.Add($"R_{Clean(c.Reference)}_A {N(spdt.Nodes[0])} {N(spdt.Nodes[1])} {Contact(!spdt.Closed)} ; conmutador en {(spdt.Closed ? "B" : "A")}");
                    body.Add($"R_{Clean(c.Reference)}_B {N(spdt.Nodes[0])} {N(spdt.Nodes[2])} {Contact(spdt.Closed)}");
                    break;
                case Fuse f:
                    body.Add($"{Name('R', c.Reference)} {N(f.Nodes[0])} {N(f.Nodes[1])} {(f.Blown ? "1e9" : "0.01")} ; fusible de {F(f.RatedAmps)} A");
                    break;
                case Ldo ldo:
                {
                    double nominal = def.Electrical.Value > 0 ? def.Electrical.Value : 5, limit = def.Electrical.MaxCurrent > 0 ? def.Electrical.MaxCurrent : 1;
                    string block = "LDO_" + Clean(c.Reference), i = $"min(max({F(1 / 0.2)}*(min(max(v(vin)-v(com)-2,0),{F(nominal)})-v(vout)+v(com)),-{F(limit)}),{F(limit)})";
                    subckts.AddRange([$".subckt {block} vin com vout", $"BD com vout I = {i}", $"BF vin com I = {i}", "BQ vin com I = 0.005*min(max(v(vin)-v(com),0),0.5)/0.5", ".ends"]);
                    body.Add($"{Name('X', c.Reference)} {N(ldo.Nodes[0])} {N(ldo.Nodes[1])} {N(ldo.Nodes[2])} {block}");
                    break;
                }
                case Buck buck:
                {
                    double vset = (c.Value ?? def.Electrical.Value) is > 0 and var v ? v : 5, limit = def.Electrical.MaxCurrent;
                    string block = "BUCK_" + Clean(c.Reference), e = $"min(max(v(vin)-v(vinl)-1.2,0),{F(vset)})";
                    string i = $"min(max({F(1 / 0.1)}*({e}-v(vout)+v(voutl)),-{F(limit)}),{F(limit)})";
                    subckts.AddRange([$".subckt {block} vin vinl vout voutl", $"BD voutl vout I = {i}", $"BI vin vinl I = max({e}*({i}),0)/(0.9*max(v(vin)-v(vinl),1))", ".ends"]);
                    body.Add($"{Name('X', c.Reference)} {N(buck.Nodes[0])} {N(buck.Nodes[1])} {N(buck.Nodes[2])} {N(buck.Nodes[3])} {block}");
                    break;
                }
                default:
                    if (Dual(def) && Macromodel(def, options.ModelsDirectory) is var (lib, subckt))
                    {
                        if (!includes.Contains(lib)) includes.Add(lib);
                        body.Add($"{Name('X', c.Reference)}A {N(Pin("3"))} {N(Pin("2"))} {N(Pin("8"))} {N(Pin("4"))} {N(Pin("1"))} {subckt}");
                        body.Add($"{Name('X', c.Reference)}B {N(Pin("5"))} {N(Pin("6"))} {N(Pin("8"))} {N(Pin("4"))} {N(Pin("7"))} {subckt}");
                    }
                    else if (element is OpAmp amp)
                    {
                        string name = "OPAMP_" + Clean(c.Reference);
                        subckts.AddRange(OpAmpSubckt(name, amp));
                        body.Add($"{Name('X', c.Reference)}A {N(amp.Nodes[0])} {N(amp.Nodes[1])} {N(amp.Nodes[2])} {N(amp.Nodes[6])} {N(amp.Nodes[7])} {name}");
                        body.Add($"{Name('X', c.Reference)}B {N(amp.Nodes[3])} {N(amp.Nodes[4])} {N(amp.Nodes[5])} {N(amp.Nodes[6])} {N(amp.Nodes[7])} {name}");
                        // El consumo en reposo es del integrado, no de cada canal: como QuiescentLoad, constante desde 0,5 V.
                        if (amp.Model.QuiescentAmps > 0)
                            body.Add($"B_{Clean(c.Reference)}_IQ {N(amp.Nodes[6])} {N(amp.Nodes[7])} I = {F(amp.Model.QuiescentAmps)}*min((v({N(amp.Nodes[6])})-v({N(amp.Nodes[7])}))/0.5,1)");
                    }
                    else if (def.Electrical.Model == ElectricalModel.Wire)
                    {
                        body.Add($"* {c.Reference} ({def.Id}): conductor, sus pines son el mismo nodo");
                    }
                    else
                    {
                        bool feeds = def.Pins.Any(p => p is { Role: PinRole.PowerOut, NominalVoltage: not null });
                        body.Add($"* SIN MODELO: {c.Reference} ({def.Id}){(feeds ? ", solo sus salidas de alimentación" : "")}");
                        unmodeled.Add(c.Reference);
                    }
                    break;
            }
        }

        var deck = new List<string>();
        deck.Add($"* {options.Title ?? (circuit.Name.Length > 0 ? circuit.Name : "Montaje de Unicomp")}");
        deck.Add("* Exportado por Unicomp. Vt = 25,85 mV (300 K) y 1e-12 S de cada nodo a masa, como el motor propio.");
        // Tolerancias más finas que las de fábrica (docs/validacion-ngspice.md): además, con las de fábrica y rshunt las fuentes B recortadas no pasan del .op.
        deck.Add(".options temp=26.85 tnom=26.85 gmin=1e-12 rshunt=1e12 reltol=1e-6 abstol=1e-12 vntol=1e-9");
        foreach (string path in includes) deck.Add($".include \"{path}\"");
        deck.AddRange(body);
        if (models.Count > 0) deck.Add("* Modelos");
        deck.AddRange(models.Values);
        deck.AddRange(subckts);
        // El paso máximo interno igual al de impresión: ngspice no pasa de él, como el paso fijo de la simulación en vivo.
        double step = options.TranStep ?? (options.TranStop ?? 0) / 1000;
        deck.Add(options.TranStop is { } stop
            ? $".tran {F(step)} {F(stop)} 0 {F(step)}{(options.FromZero ? " uic" : "")}"
            : ".op");
        deck.Add(".end");
        return new SpiceDeck(string.Join(Environment.NewLine, deck) + Environment.NewLine, unmodeled, names.Select((n, i) => i == 0 || used[i] ? n : null).ToList());
    }

    private static string Contact(bool closed) => closed ? "1e-3" : "1e9";

    private static bool Dual(ComponentDefinition def) => Enumerable.Range(1, 8).All(n => def.Pins.Any(p => p.Matches(n.ToString(CultureInfo.InvariantCulture))));

    /// <summary>El .lib de la carpeta cuyo nombre empieza por el id de la pieza y trae un subcircuito de 5 nodos; null si no hay.</summary>
    private static (string Path, string Subckt)? Macromodel(ComponentDefinition def, string? directory)
    {
        if (directory is null || !Directory.Exists(directory)) return null;
        foreach (string path in Directory.EnumerateFiles(directory, def.Id + "*.lib").Order(StringComparer.OrdinalIgnoreCase))
        {
            var m = Subckt().Match(File.ReadAllText(path));
            if (m.Success && m.Groups[2].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length == 5) return (path, m.Groups[1].Value);
        }
        return null;
    }

    /// <summary>El modelo D con el IS y la N del propio elemento: el LED lleva el Vf del catálogo en el nombre y en la tarjeta.</summary>
    private static string DiodeModel(Diode d, SortedDictionary<string, string> models)
    {
        bool led = d.ForwardVolts > 0;
        string name = led ? "LED_" + Clean(F(d.ForwardVolts)).Replace('_', 'V') : "DUNI";
        models[name] = $".model {name} D(IS={F(d.SaturationAmps)} N={F(d.Emission)}){(led ? $" ; Vf = {F(d.ForwardVolts)} V a 20 mA" : "")}";
        return name;
    }

    private static string Source(Waveform w)
    {
        switch (w)
        {
            case Sine s: return $"SIN({F(s.Offset)} {F(s.Amplitude)} {F(s.Frequency)} {F(s.Delay)} 0 {F(s.PhaseDegrees)})";
            // ngspice cambia un flanco de 0 s por el paso de impresión (1 ns lo deja vertical) y un ancho de 0 s por el tiempo final (1 ps lo deja en nada: la triangular).
            case Pulse p: return $"PULSE({F(p.Low)} {F(p.High)} {F(p.Delay)} {F(Math.Max(p.Rise, 1e-9))} {F(Math.Max(p.Fall, 1e-9))} {F(Math.Max(p.Width, 1e-12))} {F(p.Period)})";
            // Sin puntos el motor da 0 V y ngspice rechaza un PWL vacío.
            case Piecewise { Points.Count: 0 }: return "DC 0";
            case Piecewise pw:
                var sb = new StringBuilder("PWL(");
                for (int i = 0; i < pw.Points.Count; i++)
                {
                    if (i % 4 == 0) sb.AppendLine().Append('+');
                    sb.Append(' ').Append(F(pw.Points[i].Time)).Append(' ').Append(F(pw.Points[i].Value));
                }
                return sb.Append(')').ToString();
            default: return "DC " + F(w.Value(0));
        }
    }

    // «gnd» es en ngspice un alias global de la masa: el puerto de referencia de los subcircuitos se llama com.
    /// <summary>Un canal del <see cref="OpAmp"/> con las mismas ecuaciones que sella el motor (<see cref="OpAmpGm"/> y <see cref="OpAmpOut"/>):
    /// par de entrada con Vos, sujeciones exponenciales del nodo de ganancia, polarización de las entradas y etapa de salida (clase AB
    /// con su unión en serie con la resistencia, o resistencia sola), con sus corrientes de cortocircuito y en alta impedancia sin alimentación.</summary>
    private static string[] OpAmpSubckt(string name, OpAmp amp)
    {
        var m = amp.Model;
        double gm = m.Avol / OpAmp.GainOhms, vSat = m.InputRange, iMax = gm * vSat, c = 1 / (2 * Math.PI * OpAmp.GainOhms * m.PoleHz);
        double clamp = m.ClampAmps > 0 ? m.ClampAmps : iMax, minSupply = m.DropHi + Math.Abs(m.DropLo);
        string v = $"(v(inp)+{F(m.Vos)}-v(inn))", vn = "(v(n0)-v(com))", top = $"max(v(vcc)-v(com)-{F(m.DropHi)},{F(m.DropLo)})";
        string stage;
        if (m.PairVolts <= 0) stage = $"{F(gm)}*min(max({v},-{F(vSat)}),{F(vSat)})";
        else
        {
            double a = m.PairVolts / vSat;
            string t = $"tanh({v}/{F(m.PairVolts)})";
            stage = $"{F(iMax)}*({F(a)}*{t}+{F(1 - a)}*{t}*{t}*{t})";
        }
        string on = $"u(v(vcc)-v(com)-{F(minSupply)})";
        string Limit(string amps, double max) => max > 0 ? $"min({amps},{F(max)})" : amps;
        var lines = new List<string>
        {
            $".subckt {name} inp inn out vcc com",
            $"BG com n0 I = {stage}",
            $"RG n0 com {F(OpAmp.GainOhms)}",
            $"CG n0 com {F(c)}",
            $"BL com n0 I = {F(clamp)}*exp(min(({F(m.DropLo)}-{vn})/{F(m.Knee)},30))",
            $"BH n0 com I = {F(clamp)}*exp(min(({vn}-{top})/{F(m.Knee)},30))",
        };
        if (m.BiasAmps > 0)
            lines.AddRange([$"BBP vcc inp I = {F(m.BiasAmps)}*min(v(vcc)-v(inp),1)", $"BBN vcc inn I = {F(m.BiasAmps)}*min(v(vcc)-v(inn),1)"]);
        string source, sink;
        if (m.IdleAmps > 0)
        {
            // Cada sentido: una unión de IS = idle (más idle en paralelo: el motor no resta el 1 de la exponencial) en serie con la resistencia,
            // entre copias de las tensiones que la mandan; la corriente de la cadena es la que la etapa entrega o hunde.
            const double vt = 0.02585, vtSpice = 1.380649e-23 * 300 / 1.602176634e-19;
            lines.AddRange([
                $".model DAB_{name} D(IS={F(m.IdleAmps)} N={F(vt / vtSpice)})",
                "ESA sa com n0 com 1", $"DSA sa sb DAB_{name}", $"ISA sa sb DC {F(m.IdleAmps)}", $"RSA sb sc {F(m.Ohms)}", "VSA sc sx 0", "ESX sx com out com 1",
                "EKA ka com out com 1", $"DKA ka kb DAB_{name}", $"IKA ka kb DC {F(m.IdleAmps)}", $"RKA kb kc {F(m.Ohms)}", "VKA kc kx 0", "EKX kx com n0 com 1",
            ]);
            source = Limit("i(VSA)", m.SourceAmps);
            sink = $"min({Limit("i(VKA)", m.SinkAmps)},max(v(out)-v(com),0)/{F(m.Ohms)})";
        }
        else
        {
            source = Limit($"max(v(n0)-v(out),0)/{F(m.Ohms)}", m.SourceAmps);
            sink = Limit($"max(v(out)-v(n0),0)/{F(m.Ohms)}", m.SinkAmps);
        }
        lines.AddRange([
            $"BO vcc out I = {on}*{source}",
            $"BK out com I = {on}*{sink}",
            $"BZ out com I = (1-{on})*{F(Switch.OpenConductance)}*(v(out)-v(com))",
            ".ends",
        ]);
        return [.. lines];
    }

    /// <summary>Nombre de cada nodo: el que da quien llama, el pin de alimentación de un módulo (3V3), el GPIO del micro o, si no, el primer pin de la red (U1_3). Único y solo con letras, cifras y «_».</summary>
    private static string[] NodeNames(Circuit.Circuit circuit, ComponentCatalog catalog, CircuitNodes nodes, IReadOnlyDictionary<PinRef, string>? given)
    {
        var candidates = new (int Rank, string Name)?[nodes.Count];
        foreach (var c in circuit.Components)
        {
            var def = catalog.Get(c.DefinitionId);
            foreach (var p in def.Pins)
            {
                var pin = new PinRef(c.Reference, p.Name);
                int n = nodes.Node(pin);
                bool micro = def.Electrical.Model == ElectricalModel.Microcontroller, supply = def.Electrical.Model == ElectricalModel.Supply;
                var candidate = given is not null && given.TryGetValue(pin, out var label) ? (0, label)
                    : p is { Role: PinRole.PowerOut, NominalVoltage: not null } && !supply ? (1, p.Name)
                    : micro ? (2, p.Name)
                    : (3, $"{c.Reference}_{p.Name}");
                if (candidates[n] is not { } best || candidate.Item1 < best.Rank) candidates[n] = candidate;
            }
        }
        var names = new string[nodes.Count];
        // «gnd» es en ngspice otro nombre del nodo 0: una red que no sea la masa no puede llamarse así, o el deck la uniría con ella.
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "0", "gnd" };
        names[0] = "0";
        for (int n = 1; n < names.Length; n++)
        {
            string name = Clean(candidates[n]?.Name ?? "n" + n.ToString(CultureInfo.InvariantCulture));
            if (name.Length == 0 || char.IsAsciiDigit(name[0])) name = "N" + name;
            string stem = name;
            for (int k = n; !taken.Add(name); k++) name = $"{stem}_{k.ToString(CultureInfo.InvariantCulture)}";
            names[n] = name;
        }
        return names;
    }
}
