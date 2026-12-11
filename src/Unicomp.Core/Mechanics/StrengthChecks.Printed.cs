// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Mechanics;

/// <summary>
/// Nivel 1 de las piezas impresas (ronda M2.4): viga continua sobre n apoyos, sección de una malla cortada, remaches impresos (cortante y
/// arranque de la uña, también en grupo con excentricidad), rosca de un tornillo en plástico, calor contra la temperatura máxima del
/// plástico, mallas estancas y que quepan en la cama, y el asiento de un rodamiento. Cada uno reproduce una fila de esfuerzos.py.
/// </summary>
public sealed partial class StrengthChecks
{
    /// <summary>Asiento de un rodamiento en una pieza (holgura alojamiento − Ø exterior) y eje (Ø interior − eje), en mm.</summary>
    public const double SeatMin = -0.1, SeatMax = 0.1, ShaftMin = -0.02, ShaftMax = 0.1;

    private readonly Dictionary<string, IReadOnlyList<double>> _reactions = new(StringComparer.Ordinal);

    /// <summary>Matriz de la pieza en el ensamble, en mm (la de la escena es en metros).</summary>
    public static Matrix4x4 PoseMatrix(Pose pose)
    {
        var q = new Quaternion(pose.Qx, pose.Qy, pose.Qz, pose.Qw);
        if (q.LengthSquared() < 1e-12f) q = Quaternion.Identity;
        return Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(q)) * Matrix4x4.CreateTranslation(pose.Position.X, pose.Position.Y, pose.Position.Z);
    }

    private static Vec3 V(Geometry.Vector3 v) => new(v.X, v.Y, v.Z);

    /// <summary>La fuerza de una carga en N como vector (una masa tira hacia −y; una fuerza sin dirección, también).</summary>
    private static Vec3 ForceVector(MechLoad l)
    {
        var dir = V(l.Direction);
        dir = dir.LengthSquared() > 1e-12f ? Vec3.Normalize(dir) : -Vec3.UnitY;
        return l.Kind switch
        {
            LoadKind.Mass => -Vec3.UnitY * (float)(l.Value * Formulas.Gravity),
            LoadKind.Force => dir * (float)l.Value,
            LoadKind.Wind => dir * (float)Formulas.WindForce(l.Value, l.Cd, l.Area),
            _ => throw new InvalidOperationException($"la carga «{l.Id}» ({l.Kind}) no es una fuerza"),
        };
    }

    private static LoadDuration Duration(IEnumerable<MechLoad> loads) => loads.Any(l => l.Duration == LoadDuration.ShortTerm) ? LoadDuration.ShortTerm : LoadDuration.Sustained;

    /// <summary>Fuerza que toma de la comprobación From (la reacción del apoyo «support», 1 el primero) o del parámetro.</summary>
    private double ReactionOrParam(StressCheck c, MechPart part, string name)
    {
        if (c.From is { } from && _reactions.TryGetValue(from, out var r))
        {
            int i = (int)Param(c, "support", part) - 1;
            if (i < 0 || i >= r.Count) throw new KeyNotFoundException($"«{c.Name}»: «{from}» no tiene el apoyo {i + 1}.");
            return r[i];
        }

        if (c.From is { } f && !c.Params.ContainsKey(name)) throw new KeyNotFoundException($"«{c.Name}» toma su carga de «{f}», que no está calculada antes.");
        return Param(c, name, part);
    }

    /// <summary>A, I y c de la sección de una pieza importada: su malla en el ensamble cortada en «sectionAt» del eje «sectionAxis», para flexión en «bend» (y por defecto).</summary>
    private SectionProperties CutSection(MechPart part, StressCheck c)
    {
        var mesh = model.MeshOf(part) ?? throw new KeyNotFoundException($"{part.Name} no tiene su malla ({part.MeshFile}).");
        int axis = MeshSection.Axis(Text(c, "sectionAxis", "x"));
        var cut = MeshSection.Cut(mesh, axis, Param(c, "sectionAt", part), PoseMatrix(part.Pose));
        if (cut.A <= 0) throw new KeyNotFoundException($"el corte de {part.Name} en {Text(c, "sectionAxis", "x")} = {Param(c, "sectionAt", part):0.#} no la atraviesa.");
        if (part.Process == Process.Fdm && Param(c, "solid", part, 0) == 0) cut = cut.Printed(part.Print ?? PrintSettings.Default);
        // Sin «bend», la flexión vertical (y); en una pieza vertical (corte en y), la de menor I (el pandeo va por ahí).
        var (i, cc) = c.Params.ContainsKey("bend") || axis != 1 ? Bending(cut, axis, MeshSection.Axis(Text(c, "bend", "y")))
            : cut.Iu <= cut.Iv ? (cut.Iu, cut.Cv) : (cut.Iv, cut.Cu);
        return new SectionProperties(cut.A, i, i / cc, cut.Iu + cut.Iv, cc);
    }

    /// <summary>I y c para la flexión que estira a lo largo de <paramref name="stretch"/> (eje del mundo).</summary>
    private static (double I, double C) Bending(SectionCut cut, int axis, int stretch)
    {
        if (stretch == axis) throw new FormatException("la flexión no estira a lo largo del eje de la pieza");
        // u es el eje siguiente (cíclico) al del corte y v el otro.
        return stretch == (axis + 1) % 3 ? (cut.Iv, cut.Cu) : (cut.Iu, cut.Cv);
    }

    private static string Text(StressCheck c, string name, string fallback) => c.Params.TryGetValue(name, out var e) ? e.Text : fallback;

    /// <summary>
    /// Viga continua a lo largo de «axis» desde «x0» hasta «x1» (coordenadas del ensamble), apoyada en «s1», «s2»… con las cargas en su x y el
    /// peso propio (selfWeight = 1 por defecto: A·ρ·g). σ = M·c/I en el peor tramo; flecha contra L/500 (sostenida) o L/200 (corta) de cada tramo.
    /// </summary>
    private CheckResult Beam(StressCheck c)
    {
        var part = Part(c.PartId ?? throw new KeyNotFoundException($"«{c.Name}» necesita la pieza."));
        string axis = Text(c, "axis", "x");
        // Solo toma la componente vertical (y) de las cargas: una viga a lo largo de y sería una columna (Euler).
        if (axis == "y") throw new FormatException($"«{c.Name}»: la viga continua va a lo largo de x o z (una pieza vertical se comprueba a pandeo).");
        double x0 = Param(c, "x0", part), length = Param(c, "x1", part) - x0;
        var supports = Enumerable.Range(1, 9).Where(i => c.Params.ContainsKey($"s{i}")).Select(i => Param(c, $"s{i}", part) - x0).ToList();
        var loads = c.Loads.Select(Load).ToList();
        foreach (int i in Enumerable.Range(1, 9).Where(i => c.Params.ContainsKey($"s{i}")))
            if (Param(c, $"s{i}", part) - x0 is var s && (s < -1e-9 || s > length + 1e-9))
                throw new FormatException(string.Create(Es, $"«{c.Name}»: el apoyo s{i} ({s + x0:0.#}) cae fuera de la viga ({x0:0.#} a {x0 + length:0.#})."));
        foreach (var l in loads)
            if (Coordinate(l.Point, axis) - x0 is var lx && (lx < -1e-9 || lx > length + 1e-9))
                throw new FormatException(string.Create(Es, $"«{c.Name}»: la carga «{l.Id}» ({lx + x0:0.#}) cae fuera de la viga ({x0:0.#} a {x0 + length:0.#})."));
        var sec = Section(part, c);
        var duration = Duration(loads);
        var (mat, allow, target, basis) = Allowable(part, loads.FirstOrDefault(l => l.Duration == duration));
        double e = mat.E ?? throw new KeyNotFoundException($"{mat.Name} no tiene E.");
        double w = Param(c, "selfWeight", part, 1) > 0 ? sec.A * mat.Density * 1e-9 * Formulas.Gravity : 0;
        var points = loads.Select(l => (X: Coordinate(l.Point, axis) - x0, F: -ForceVector(l).Y)).ToList();
        var r = ContinuousBeam.Solve(length, supports, [.. points.Select(p => (p.X, (double)p.F))], w, e * sec.I);
        _reactions[c.Id] = r.Reactions;
        double ratio = duration == LoadDuration.Sustained ? 500 : 200;
        var spans = r.Spans.Where(s => s.Length > 1e-6).ToList();
        var worst = spans.MaxBy(s => Math.Max(s.MaxMoment / sec.Z / allow, s.MaxDeflection / (s.Length / ratio)))!;
        double sigma = spans.Max(s => s.MaxMoment / sec.Z), fs = allow / sigma;
        bool deflectionOk = spans.All(s => s.MaxDeflection <= s.Length / ratio);
        var status = fs < target || !deflectionOk ? CheckStatus.Fail : mat.Confidence == Confidence.Approximate ? CheckStatus.Warning : CheckStatus.Pass;
        string detail = string.Join("; ", spans.Select((s, i) => string.Create(Es,
            $"tramo {i + 1} ({s.Length:0} mm): σ {s.MaxMoment / sec.Z:0.##} MPa, flecha {s.MaxDeflection:0.##} mm en {AxisName(axis)} {s.DeflectionAt + x0:0} (L/{ratio:0} = {s.Length / ratio:0.##})")))
            + "; reacciones " + string.Join(", ", r.Reactions.Select(x => string.Create(Es, $"{x:0.#}"))) + string.Create(Es, $" N; carga {points.Sum(p => p.F) + w * length:0.#} N");
        string where = string.Create(Es, $"{part.Name}, tramo de {worst.From + x0:0} a {worst.To + x0:0}");
        string why = status != CheckStatus.Fail ? detail
            : !deflectionOk ? string.Create(Es, $"flecha de {worst.MaxDeflection:0.##} mm > L/{ratio:0} = {worst.Length / ratio:0.##} mm en {where} ({detail})")
            : string.Create(Es, $"σ de flexión de {sigma:0.##} MPa con FS {fs:0.0} < {target:0} en {where} ({detail})");
        return new CheckResult(c.Id, c.Name, part.Id, status, sigma, allow / target, "MPa", fs, target, where, why,
            "Agregue un apoyo (puntal), acorte el tramo o use un tubo de más sección.",
            $"viga continua por rigidez (exacta para cargas puntuales y repartidas); σ = M·c/I con A = {sec.A:0.#} mm² e I = {sec.I:0} mm⁴; {basis} de {mat.Name}: {mat.Source}{Note(c)}");
    }

    /// <summary>
    /// Sección de una pieza importada cortada en «at» del eje «axis» (del ensamble): σ = |N|/A + |Mu|·cv/Iu + |Mv|·cu/Iv, con los momentos de las
    /// fuerzas respecto al centroide del corte (llevado a «root» en el eje, si se da: la raíz de un brazo). Una pieza impresa cuenta su
    /// sección impresa salvo con «solid» = 1.
    /// </summary>
    private CheckResult SectionStress(StressCheck c)
    {
        var part = Part(c.PartId ?? throw new KeyNotFoundException($"«{c.Name}» necesita la pieza."));
        var mesh = model.MeshOf(part) ?? throw new KeyNotFoundException($"{part.Name} no tiene su malla ({part.MeshFile}).");
        int axis = MeshSection.Axis(Text(c, "axis", "z"));
        double at = Param(c, "at", part), root = Param(c, "root", part, at);
        var cut = MeshSection.Cut(mesh, axis, at, PoseMatrix(part.Pose));
        if (cut.A <= 0) throw new KeyNotFoundException($"el corte de {part.Name} en {Text(c, "axis", "z")} = {at:0.#} no la atraviesa.");
        // «solid» = 1: la sección llena, como la toma esfuerzos.py; si no, la impresa (perímetros enteros y el núcleo por su relleno, §3).
        bool solid = Param(c, "solid", part, 0) != 0;
        if (part.Process == Process.Fdm && !solid) cut = cut.Printed(part.Print ?? PrintSettings.Default);
        var loads = c.Loads.Select(Load).ToList();
        var (mat, allow, target, basis) = Allowable(part, loads.FirstOrDefault(l => l.Duration == Duration(loads)));
        Vec3 origin = FromCyclic(cut.U0, cut.V0, root, axis), force = Vec3.Zero, moment = Vec3.Zero;
        foreach (var l in loads)
        {
            var f = ForceVector(l);
            force += f;
            moment += Vec3.Cross(V(l.Point) - origin, f);
        }

        var (mu, mv, n) = MeshSection.Cyclic(moment, axis);
        double fn = MeshSection.Cyclic(force, axis).W;
        double sigma = Math.Abs(fn) / cut.A + Math.Abs(mu) * cut.Cv / cut.Iu + Math.Abs(mv) * cut.Cu / cut.Iv, fs = allow / sigma;
        var status = fs < target ? CheckStatus.Fail : mat.Confidence == Confidence.Approximate ? CheckStatus.Warning : CheckStatus.Pass;
        string axisName = Text(c, "axis", "z");
        string detail = string.Create(Es, $"corte en {axisName} = {at:0.#}: A = {cut.A:0} mm², Iu = {cut.Iu:0} e Iv = {cut.Iv:0} mm⁴; M = {Math.Sqrt(mu * mu + mv * mv):0} N·mm, N = {fn:0.#} N; torsión {Math.Abs(n):0} N·mm sin contar");
        return new CheckResult(c.Id, c.Name, part.Id, status, sigma, allow / target, "MPa", fs, target, $"{part.Name}, {detail[..detail.IndexOf(':', StringComparison.Ordinal)]}",
            status == CheckStatus.Fail ? string.Create(Es, $"σ de {sigma:0.##} MPa con FS {fs:0.0} < {target:0} ({detail})") : detail,
            "Engruese la pieza en ese corte, imprímala para que la flexión no tire entre capas o pase a PETG.",
            $"seccion() de esfuerzos.py: Green sobre el corte de la malla; {basis} de {mat.Name}: {mat.Source}{Note(c)}");
    }

    private static Vec3 FromCyclic(double u, double v, double w, int axis) => axis switch
    {
        0 => new Vec3((float)w, (float)u, (float)v),
        1 => new Vec3((float)v, (float)w, (float)u),
        _ => new Vec3((float)u, (float)v, (float)w),
    };

    /// <summary>
    /// Remaches impresos (§5.1, PrintedRivet): «count» remaches a cortante («mode» shear: F/A_corte) o a arranque de la uña («mode» pull:
    /// F/A_uña con 0,6 del admisible). Con las coordenadas «u1», «v1»… en los ejes «uAxis» y «vAxis», el grupo toma la fuerza excéntrica
    /// por el método elástico (el remache más cargado); si no, F/n. Las áreas, de la unión From o las del remache de comun.scad.
    /// </summary>
    private CheckResult Rivets(StressCheck c)
    {
        var part = Part(c.PartId ?? throw new KeyNotFoundException($"«{c.Name}» necesita la pieza."));
        var loads = c.Loads.Select(Load).ToList();
        int count = (int)Param(c, "count", part, 1);
        bool pull = Text(c, "mode", "shear") == "pull";
        var joint = c.From is { } j ? model.Joints.FirstOrDefault(x => x.Id == j && x.Kind == JointKind.PrintedRivet) : null;
        double area = joint?.Params?.GetValueOrDefault(pull ? "clawArea" : "shearArea") is { } a ? a.Eval(Variables(model, part))
            : pull ? Formulas.RivetClawArea() : Formulas.RivetShearArea();
        double most;
        string how;
        var rivets = Enumerable.Range(1, 32).Where(i => c.Params.ContainsKey($"u{i}")).Select(i => (Param(c, $"u{i}", part), Param(c, $"v{i}", part))).ToList();
        if (rivets.Count > 0)
        {
            int ua = MeshSection.Axis(Text(c, "uAxis", "x")), va = MeshSection.Axis(Text(c, "vAxis", "y"));
            double fu = 0, fv = 0, mz = 0, cu = rivets.Average(r => r.Item1), cv = rivets.Average(r => r.Item2);
            foreach (var l in loads)
            {
                var f = ForceVector(l);
                double lu = Component(f, ua), lv = Component(f, va), pu = Component(V(l.Point), ua) - cu, pv = Component(V(l.Point), va) - cv;
                fu += lu;
                fv += lv;
                mz += pu * lv - pv * lu;
            }

            double r2 = rivets.Sum(r => (r.Item1 - cu) * (r.Item1 - cu) + (r.Item2 - cv) * (r.Item2 - cv));
            most = rivets.Max(r =>
            {
                double ru = r.Item1 - cu, rv = r.Item2 - cv;
                double x = fu / rivets.Count + (r2 > 0 ? mz * -rv / r2 : 0), y = fv / rivets.Count + (r2 > 0 ? mz * ru / r2 : 0);
                return Math.Sqrt(x * x + y * y);
            });
            how = string.Create(Es, $"{rivets.Count} remaches, el más cargado con {most:0.#} N (F = ({fu:0.#}; {fv:0.#}) N y M = {mz:0} N·mm en su centro)");
        }
        else
        {
            double f = loads.Count > 0 ? loads.Sum(l => ForceVector(l).Length()) : Param(c, "force", part);
            most = f / count;
            how = string.Create(Es, $"{most:0.#} N en cada uno de {count}");
        }

        var duration = Duration(loads);
        var mat = _materials.Find(part.MaterialId ?? "") ?? throw new KeyNotFoundException($"{part.Name} no tiene material.");
        double allow = mat.Kind == MaterialKind.Printed ? Fdm.Allowable(mat, duration, pull) : Allowable(part, null).Allowable;
        double sigma = most / area, fs = allow / sigma;
        var status = fs < 1 ? CheckStatus.Fail : mat.Confidence == Confidence.Approximate ? CheckStatus.Warning : CheckStatus.Pass;
        string what = pull ? string.Create(Es, $"arranque de la uña (A = {area:0.##} mm², 0,6 del admisible)") : string.Create(Es, $"cortante (A = {area:0.##} mm²)");
        return new CheckResult(c.Id, c.Name, part.Id, status, sigma, allow, "MPa", fs, 1, part.Name,
            status == CheckStatus.Fail ? string.Create(Es, $"{sigma:0.##} MPa > {allow:0.##} en {what}: {how}") : $"{what}: {how}",
            "Agregue remaches, sepárelos más o pase la carga a un apoyo que empuje.", $"esfuerzos.py (remache, grupo); {mat.Name}: {mat.Source}{Note(c)}");
    }

    private static double Component(Vec3 v, int axis) => axis switch { 0 => v.X, 1 => v.Y, _ => v.Z };

    /// <summary>Rosca de un tornillo en plástico (autorroscante de Ø «d» con «engagement» mm de rosca): max(axial/(π·d·L/2), lateral/(d·L)), con el eje («ax», «ay», «az»).</summary>
    private CheckResult Thread(StressCheck c)
    {
        var part = Part(c.PartId ?? throw new KeyNotFoundException($"«{c.Name}» necesita la pieza."));
        var loads = c.Loads.Select(Load).ToList();
        var f = loads.Aggregate(Vec3.Zero, (s, l) => s + ForceVector(l));
        var dir = new Vec3((float)Param(c, "ax", part, 0), (float)Param(c, "ay", part, 1), (float)Param(c, "az", part, 0));
        dir = Vec3.Normalize(dir);
        double d = Param(c, "d", part), length = Param(c, "engagement", part);
        double axial = Math.Abs(Vec3.Dot(f, dir)), lateral = (f - Vec3.Dot(f, dir) * dir).Length();
        double sigma = Math.Max(axial / (Math.PI * d * length / 2), lateral / (d * length));
        var (mat, allow, target, basis) = Allowable(part, loads.FirstOrDefault(l => l.Duration == Duration(loads)));
        double fs = allow / sigma;
        var status = fs < target ? CheckStatus.Fail : mat.Confidence == Confidence.Approximate ? CheckStatus.Warning : CheckStatus.Pass;
        string detail = string.Create(Es, $"{axial:0.#} N axial y {lateral:0.#} N lateral en {length:0.#} mm de rosca de Ø {d:0.#}");
        return new CheckResult(c.Id, c.Name, part.Id, status, sigma, allow / target, "MPa", fs, target, part.Name,
            status == CheckStatus.Fail ? string.Create(Es, $"{sigma:0.##} MPa con FS {fs:0.0}: {detail}") : detail,
            "Alargue la rosca (más material bajo la cabeza) o ponga un inserto de latón.", $"corte en la rosca y apoyo del costado (esfuerzos.py); {basis} de {mat.Name}: {mat.Source}{Note(c)}");
    }

    /// <summary>Calor (§5.1, esfuerzos.py §7): T = «ambient» (25 °C) + Σ P·Rth de las fuentes, contra la temperatura máxima del plástico cargado.</summary>
    private CheckResult Heat(StressCheck c)
    {
        var part = Part(c.PartId ?? throw new KeyNotFoundException($"«{c.Name}» necesita la pieza."));
        var heat = c.Loads.Select(Load).Where(l => l.Kind == LoadKind.Heat).ToList();
        if (heat.Count == 0) throw new KeyNotFoundException($"«{c.Name}» necesita una carga de calor.");
        var mat = _materials.Find(part.MaterialId ?? "") ?? throw new KeyNotFoundException($"{part.Name} no tiene material.");
        double ambient = Param(c, "ambient", part, 25), t = ambient + heat.Sum(l => l.Value * l.ThermalResistance), max = Fdm.MaxLoadedTemperature(mat);
        double fs = t > ambient ? (max - ambient) / (t - ambient) : double.PositiveInfinity;
        bool approx = (mat.MaxLoadedTemperatureConfidence ?? mat.Confidence) == Confidence.Approximate || mat.MaxLoadedTemperature is null;
        var status = t > max ? CheckStatus.Fail : approx ? CheckStatus.Warning : CheckStatus.Pass;
        string detail = string.Join(" + ", heat.Select(l => string.Create(Es, $"{l.Value:0.##} W × {l.ThermalResistance:0.#} °C/W"))) + string.Create(Es, $" sobre {ambient:0} °C = {t:0} °C (máx. {max:0} °C")
            + (approx && t <= max ? $", sin verificar para {mat.Name})" : ")");
        return new CheckResult(c.Id, c.Name, part.Id, status, t, max, "°C", fs, 1, part.Name,
            status == CheckStatus.Fail ? $"se calienta más que lo que aguanta {mat.Name} cargado: {detail}" : detail,
            "Separe la fuente del plástico (separadores, aire), baje su potencia o imprima esa pieza en PETG o ABS.", $"T = Tamb + P·Rth (esfuerzos.py §7); {mat.Name}: {mat.Source}{Note(c)}");
    }

    /// <summary>Piezas importadas: la malla está, es estanca y, si se imprime, cabe en la cama (§8).</summary>
    private IEnumerable<CheckResult> MeshChecks()
    {
        var printer = model.Printer;
        foreach (var p in model.Parts.Where(p => p.Kind == PartKind.Imported))
        {
            var mesh = model.MeshOf(p);
            // Sin archivo y siendo una pieza del circuito (el 49E de la estación) no se fabrica: solo pone el punto del sensor en la física.
            if (mesh is null && p.MeshFile is null && p.Device is not null) continue;
            if (mesh is null)
            {
                yield return new CheckResult($"malla:{p.Id}", $"Malla de {p.Name}", p.Id, CheckStatus.Fail, 0, 0, "", 0, 1, p.Name,
                    $"falta su malla ({p.MeshFile ?? "sin archivo"})", "Vuelva a importar el STL o el 3MF.", "");
                continue;
            }

            if (!mesh.IsClosed)
                yield return new CheckResult($"malla:{p.Id}", $"Malla de {p.Name}", p.Id, CheckStatus.Fail, mesh.OpenEdges, 0, "aristas", 0, 1, p.Name,
                    mesh.Volume <= 0 ? "la malla tiene las normales hacia adentro o no encierra volumen" : $"la malla no es estanca: {mesh.OpenEdges} aristas sin su pareja",
                    "Repárela en el programa de origen (OpenSCAD: render con CGAL o Manifold) o impórtela otra vez.", "STL estanco (§6)");
            if (p.Process != Process.Fdm) continue;
            var size = Fdm.OnBed(mesh, p.Print).Size;
            double w = printer.BedWidth - 2 * printer.Margin, d = printer.BedDepth - 2 * printer.Margin;
            bool fits = size.Z <= printer.MaxHeight && (size.X <= w && size.Y <= d || size.Y <= w && size.X <= d);
            if (!fits)
                yield return new CheckResult($"cama:{p.Id}", $"Cama para {p.Name}", p.Id, CheckStatus.Fail, 0, 0, "", 0, 1, p.Name,
                    string.Create(Es, $"mide {size.X:0} × {size.Y:0} × {size.Z:0} mm como se imprime y la cama útil de la {printer.Name} es {w:0} × {d:0} × {printer.MaxHeight:0}"),
                    "Pártala con una unión (cola de milano y remaches) o imprímala en otra orientación.", "exportar.py (cama)");
        }
    }

    /// <summary>Una unión que nombra una pieza que no está (archivo editado a mano o de otra versión): en rojo, sin tumbar el resto.</summary>
    private CheckResult? Orphan(MechJoint j, string prefix)
    {
        var missing = j.Parts.Where(id => model.Parts.All(p => p.Id != id)).ToList();
        if (missing.Count == 0 && j.Parts.Count >= 2) return null;
        return new CheckResult($"{prefix}:{j.Id}", j.Name.Length > 0 ? j.Name : $"Unión {j.Id}", null, CheckStatus.Fail, 0, 0, "", 0, 1, j.Id,
            missing.Count == 0 ? $"la unión {j.Id} necesita dos piezas y tiene {j.Parts.Count}"
                : $"la unión {j.Id} apunta a {(missing.Count == 1 ? "una pieza que no está" : "piezas que no están")}: {string.Join(", ", missing)}",
            "Quite la unión o vuelva a poner la pieza.", "");
    }

    /// <summary>
    /// Asiento de cada rodamiento (unión Bearing: Parts[0] el rodamiento comercial, Parts[1] el alojamiento con «seat», el Ø del agujero, y
    /// «shaft», el Ø del eje): Ø del agujero − Ø exterior dentro de [−0,1; 0,1] mm (prensado en una pieza impresa) y Ø interior − eje dentro de [−0,02; 0,1].
    /// </summary>
    private IEnumerable<CheckResult> BearingSeatChecks()
    {
        foreach (var j in model.Joints.Where(j => j.Kind == JointKind.Bearing))
        {
            if (Orphan(j, "asiento") is { } orphan)
            {
                yield return orphan;
                continue;
            }

            var bearingPart = Part(j.Parts[0]);
            var housing = Part(j.Parts[1]);
            string name = j.Name.Length > 0 ? j.Name : $"Asiento de {bearingPart.Name} en {housing.Name}";
            var b = commercials.Bearings.FirstOrDefault(x => x.Designation == bearingPart.DefinitionId);
            if (b is null)
            {
                yield return new CheckResult($"asiento:{j.Id}", name, housing.Id, CheckStatus.Fail, 0, 0, "", 0, 1, housing.Name,
                    $"{bearingPart.DefinitionId} no es un rodamiento de comerciales.json", "Elija un rodamiento de la biblioteca.", "comerciales.json");
                continue;
            }

            var vars = Variables(model, housing);
            // Sin «seat» no hay alojamiento que medir: solo se comprueba el eje y se dice (un 608 → 625 en un agujero no pasaría sin aviso).
            double? seat = j.Params is { } ps && ps.TryGetValue("seat", out var s) ? s.Eval(vars) : null;
            double? shaft = j.Params is { } pp && pp.TryGetValue("shaft", out var sh) ? sh.Eval(vars) : null;
            if (seat is null && shaft is null)
            {
                // No es un fallo (el 608 de la estación va en un spinner comprado), pero tampoco un asiento comprobado: aviso.
                yield return new CheckResult($"asiento:{j.Id}", name, housing.Id, CheckStatus.Warning, 0, SeatMax, CheckResult.SeatUnit, 1, 1, housing.Name,
                    $"{b.Designation} sin Ø de alojamiento («seat») ni de eje («shaft»): el asiento no se comprueba",
                    "Escriba «seat» (Ø del agujero) o «shaft» (Ø del eje) en la unión para comprobarlo.", "comerciales.json");
                continue;
            }

            double outer = seat is { } st ? st - b.Outer : 0, inner = shaft is { } e ? b.Bore - e : 0;
            bool ok = outer >= SeatMin - 1e-9 && outer <= SeatMax + 1e-9 && inner >= ShaftMin - 1e-9 && inner <= ShaftMax + 1e-9;
            string where = seat is { } x0 ? string.Create(Es, $"en Ø {x0:0.##}") : "sin alojamiento («seat»): solo el eje";
            string why = ok ? string.Create(Es, $"{b.Designation} ({b.Bore:0.#} × {b.Outer:0.#} × {b.Width:0.#}) {where}{(shaft is { } x ? string.Create(Es, $", eje Ø {x:0.##}") : "")}")
                : outer < SeatMin ? string.Create(Es, $"{b.Designation} mide Ø {b.Outer:0.#} por fuera y el alojamiento de {housing.Name} es Ø {seat:0.##}: no entra")
                : outer > SeatMax ? string.Create(Es, $"{b.Designation} mide Ø {b.Outer:0.#} por fuera y el alojamiento de {housing.Name} es Ø {seat:0.##}: queda suelto ({outer:0.##} mm)")
                : string.Create(Es, $"{b.Designation} tiene Ø {b.Bore:0.#} por dentro y el eje es Ø {shaft:0.##}: {(inner < ShaftMin ? "no entra" : $"baila {inner:0.##} mm")}");
            yield return new CheckResult($"asiento:{j.Id}", name, housing.Id, ok ? CheckStatus.Pass : CheckStatus.Fail, outer, SeatMax, CheckResult.SeatUnit, ok ? 1 : 0, 1, housing.Name, why,
                "Vuelva al rodamiento que pide el alojamiento o cambie el agujero y el eje a su medida.", $"asiento prensado en pieza impresa (holgura entre {SeatMin:0.##} y {SeatMax:0.##} mm); {b.Source}");
        }
    }
}
