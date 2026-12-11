// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Globalization;

namespace Unicomp.Core.Cad;

/// <summary>Punto que el alumno arrastra y adónde lo lleva el ratón (mm).</summary>
public readonly record struct SketchDrag(string PointId, double X, double Y);

/// <summary>Estado de una entidad para el color del lienzo (diseno-cad.md §3.2).</summary>
public enum EntityState
{
    /// <summary>Azul: le quedan grados de libertad.</summary>
    UnderConstrained,
    /// <summary>Negro (texto): totalmente definida.</summary>
    FullyConstrained,
    /// <summary>Rojo: en una restricción redundante o contradictoria.</summary>
    OverConstrained,
}

/// <summary>Un grupo mínimo de restricciones que sobran entre sí (redundantes) o que no se pueden cumplir a la vez (contradictorias).</summary>
public sealed record SketchProblem(IReadOnlyList<string> Constraints, bool Contradictory, string Message);

/// <summary>Lo que devuelve <see cref="SketchSolver.Solve"/>: si convergió, grados de libertad, problemas y medidas.</summary>
public sealed class SolveResult
{
    public bool Converged { get; internal set; } = true;
    /// <summary>Grados de libertad que le quedan al boceto entero.</summary>
    public int Dof { get; internal set; }
    /// <summary>Incógnitas sin fijar por entidad (punto: 0–2; circunferencia: centro y radio; línea y arco: las de sus puntos).</summary>
    public Dictionary<string, int> FreeVars { get; } = new(StringComparer.Ordinal);
    public List<SketchProblem> Problems { get; } = [];
    /// <summary>Restricciones que no se pudieron aplicar (expresión mal escrita, referencias que no encajan), con el motivo.</summary>
    public Dictionary<string, string> Errors { get; } = new(StringComparer.Ordinal);
    /// <summary>Valor actual de cada cota (mm o grados), conductora o de referencia.</summary>
    public Dictionary<string, double> Measured { get; } = new(StringComparer.Ordinal);
    /// <summary>Valor que pide cada cota conductora, ya evaluada su expresión.</summary>
    public Dictionary<string, double> Values { get; } = new(StringComparer.Ordinal);
    public int Iterations { get; internal set; }
    public int Components { get; internal set; }
    public TimeSpan Elapsed { get; internal set; }
    public HashSet<string> OverConstrained { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, EntityState> States { get; } = new(StringComparer.Ordinal);

    public EntityState StateOf(string entityId) => States.GetValueOrDefault(entityId, EntityState.UnderConstrained);

    public bool FullyConstrained => Converged && Dof == 0 && Problems.Count == 0;

    /// <summary>«4 grados de libertad», «Totalmente definido» o «Sobredefinido: …», para la barra de estado.</summary>
    public string Summary => Problems.Count > 0
        ? (Problems.Any(p => p.Contradictory) ? "En conflicto: " : "Sobredefinido: ") + Problems[0].Message
        : !Converged ? "No se pudo resolver"
        : Dof == 0 ? "Totalmente definido"
        : Dof == 1 ? "1 grado de libertad"
        : $"{Dof} grados de libertad";
}

/// <summary>
/// Resolvedor de restricciones 2D propio (diseno-cad.md §3.3). Incógnitas: coordenadas de los puntos y radios de las
/// circunferencias. Cada restricción es una o varias ecuaciones escritas con <see cref="Dual"/>, así que su gradiente es
/// exacto. El sistema se parte en componentes conexas (los grupos de SolveSpace) y cada una se resuelve con
/// Levenberg–Marquardt en su forma de mínima norma —el paso que menos mueve la geometría—, con DogLeg de respaldo. El
/// punto arrastrado pesa más, así que es lo último que cede. Los grados de libertad y las restricciones que sobran salen
/// de una eliminación dispersa del jacobiano que recuerda qué ecuaciones se combinaron.
/// </summary>
public static class SketchSolver
{
    /// <summary>Tolerancia de las ecuaciones (mm o rad).</summary>
    public const double Tolerance = 1e-10;
    public const int MaxIterations = 50;
    private const double RankTolerance = 1e-8;
    private const double DragWeight = 1e6;

    private enum EqKind
    {
        Equal0,
        Fix,
        PointOnLine,
        PointOnCurve,
        Parallel,
        Perpendicular,
        Angle,
        Length,
        PointLineDistance,
        HDistance,
        VDistance,
        Radius,
        Diameter,
        ArcLength,
        TangentLineCurve,
        TangentCurves,
        TangentAtPoint,
        CurvesAtPoint,
        EqualLength,
        EqualRadius,
        MidX,
        MidY,
        SymMid,
        SymPerp,
        ArcInternal,
    }

    private sealed class Eq
    {
        public EqKind Kind;
        public int[] Vars = [];
        public double P;
        public double S = 1;
        /// <summary>Si la curva 1 o 2 de la ecuación es un arco (4 incógnitas: centro e inicio) en vez de una circunferencia (3).</summary>
        public bool Arc1, Arc2;
        /// <summary>Índice de la restricción en el boceto; −1 para la ecuación interna de un arco.</summary>
        public int Constraint;
    }

    /// <summary>
    /// Resuelve <paramref name="sketch"/> en el sitio (cambia las posiciones de sus entidades). Con <paramref name="drags"/>
    /// los puntos van al ratón y el resto se acomoda; una componente que no converge vuelve a como estaba. Con
    /// <paramref name="analyze"/> calcula también grados de libertad y conflictos (al arrastrar se puede saltar).
    /// </summary>
    public static SolveResult Solve(Sketch sketch, Func<string, Quantity?>? variables = null, IReadOnlyList<SketchDrag>? drags = null, bool analyze = true)
    {
        ArgumentNullException.ThrowIfNull(sketch);
        var watch = Stopwatch.StartNew();
        var result = new SolveResult();
        var values = EvaluateDimensions(sketch, variables, result);

        // Incógnitas: x e y de cada punto, el radio de cada circunferencia.
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        var x = new List<double>();
        foreach (var e in sketch.Entities)
        {
            if (e.Kind == SketchEntityKind.Point) { index[e.Id] = x.Count; x.Add(e.X); x.Add(e.Y); }
            else if (e.Kind == SketchEntityKind.Circle) { index[e.Id] = x.Count; x.Add(e.Radius); }
        }
        var xs = x.ToArray();
        var original = (double[])xs.Clone();
        var weight = new double[xs.Length];
        Array.Fill(weight, 1.0);
        foreach (var d in drags ?? [])
        {
            if (!index.TryGetValue(d.PointId, out int di) || sketch.Find(d.PointId)?.Kind != SketchEntityKind.Point) continue;
            xs[di] = d.X;
            xs[di + 1] = d.Y;
            weight[di] = weight[di + 1] = DragWeight;
        }
        var eqs = new List<Eq>();
        foreach (var e in sketch.Entities)
        {
            if (e.Kind != SketchEntityKind.Arc) continue;
            if (sketch.Constraints.Any(k => k is { Kind: ConstraintKind.Fixed, Reference: false, Refs.Count: 1 } && k.Refs[0] == e.Id)) continue;
            if (Pt(sketch, index, e.A) is { } c && Pt(sketch, index, e.B) is { } s && Pt(sketch, index, e.C) is { } en)
                eqs.Add(new Eq { Kind = EqKind.ArcInternal, Vars = [c, c + 1, s, s + 1, en, en + 1], Constraint = -1 });
        }
        var links = Links(sketch);
        for (int ci = 0; ci < sketch.Constraints.Count; ci++)
        {
            var con = sketch.Constraints[ci];
            if (result.Errors.ContainsKey(con.Id) || con.Reference) continue;
            int before = eqs.Count;
            string? error = Build(sketch, index, con, values.GetValueOrDefault(con.Id), xs, eqs, links);
            if (error is not null)
            {
                eqs.RemoveRange(before, eqs.Count - before);
                result.Errors[con.Id] = error;
                continue;
            }
            for (int k = before; k < eqs.Count; k++) eqs[k].Constraint = ci;
        }
        // Componentes conexas de incógnitas unidas por ecuaciones.
        var parent = Enumerable.Range(0, xs.Length).ToArray();
        int Find(int i)
        {
            while (parent[i] != i) { parent[i] = parent[parent[i]]; i = parent[i]; }
            return i;
        }
        foreach (var eq in eqs)
            for (int k = 1; k < eq.Vars.Length; k++)
            {
                int a = Find(eq.Vars[0]), b = Find(eq.Vars[k]);
                if (a != b) parent[b] = a;
            }
        var groups = new Dictionary<int, (List<int> Vars, List<Eq> Eqs)>();
        for (int v = 0; v < xs.Length; v++)
        {
            int r = Find(v);
            if (!groups.TryGetValue(r, out var g)) groups[r] = g = ([], []);
            g.Vars.Add(v);
        }
        foreach (var eq in eqs) groups[Find(eq.Vars[0])].Eqs.Add(eq);

        var determined = new bool[xs.Length];
        int dof = 0;
        foreach (var (vars, geqs) in groups.Values)
        {
            if (geqs.Count == 0) { dof += vars.Count; continue; }
            result.Components++;
            var component = new Component(vars, geqs, xs.Length);
            var start = vars.Select(v => xs[v]).ToArray();
            bool ok = component.LevenbergMarquardt(xs, weight, out int iterations);
            result.Iterations += iterations;
            if (!ok)
            {
                // DogLeg desde el mismo punto de partida; se queda el que más se acercó.
                var lm = vars.Select(v => xs[v]).ToArray();
                double lmCost = component.Cost(xs);
                for (int k = 0; k < vars.Count; k++) xs[vars[k]] = start[k];
                ok = component.DogLeg(xs, weight, out iterations);
                result.Iterations += iterations;
                if (!ok && component.Cost(xs) > lmCost)
                    for (int k = 0; k < vars.Count; k++) xs[vars[k]] = lm[k];
            }
            // Se analiza donde quedó (en un conflicto, ahí se ve qué ecuaciones chocan) y luego, si falló, vuelve a como estaba.
            if (analyze) dof += component.Analyze(xs, determined, result, sketch, ok);
            if (!ok)
            {
                result.Converged = false;
                for (int k = 0; k < vars.Count; k++) xs[vars[k]] = original[vars[k]];
            }
        }
        // Las posiciones resueltas vuelven al boceto.
        for (int i = 0; i < sketch.Entities.Count; i++)
        {
            var e = sketch.Entities[i];
            if (!index.TryGetValue(e.Id, out int at)) continue;
            sketch.Entities[i] = e.Kind == SketchEntityKind.Point ? e with { X = xs[at], Y = xs[at + 1] } : e with { Radius = Math.Abs(xs[at]) };
        }
        foreach (var con in sketch.Constraints)
            if (con.IsDimension && Measure(sketch, con) is { } m) result.Measured[con.Id] = m;
        foreach (var (id, v) in values) result.Values[id] = v;
        if (analyze)
        {
            result.Dof = dof;
            Classify(sketch, index, determined, result);
        }
        result.Elapsed = watch.Elapsed;
        return result;
    }

    /// <summary>Valor actual de una cota (mm o grados) medido sobre la geometría; null si sus referencias no encajan.</summary>
    public static double? Measure(Sketch sketch, SketchConstraint con)
    {
        ArgumentNullException.ThrowIfNull(sketch);
        ArgumentNullException.ThrowIfNull(con);
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        var x = new List<double>();
        foreach (var id in con.Refs.SelectMany(r => Owned(sketch, r)).Distinct())
        {
            var e = sketch.Find(id);
            if (e?.Kind == SketchEntityKind.Point) { index[id] = x.Count; x.Add(e.X); x.Add(e.Y); }
            else if (e?.Kind == SketchEntityKind.Circle) { index[id] = x.Count; x.Add(e.Radius); }
        }
        var xs = x.ToArray();
        var eqs = new List<Eq>();
        if (Build(sketch, index, con, 0, xs, eqs) is not null || eqs.Count != 1) return null;
        double v = Residual(eqs[0], xs).V;
        return con.Kind == ConstraintKind.Angle ? v * 180 / Math.PI : v;
    }

    /// <summary>Mayor diferencia entre el gradiente de <see cref="Dual"/> y diferencias centradas, en todas las ecuaciones del boceto (para las pruebas).</summary>
    internal static double GradientError(Sketch sketch)
    {
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        var x = new List<double>();
        foreach (var e in sketch.Entities)
        {
            if (e.Kind == SketchEntityKind.Point) { index[e.Id] = x.Count; x.Add(e.X); x.Add(e.Y); }
            else if (e.Kind == SketchEntityKind.Circle) { index[e.Id] = x.Count; x.Add(e.Radius); }
        }
        var xs = x.ToArray();
        var eqs = new List<Eq>();
        foreach (var con in sketch.Constraints) Build(sketch, index, con, 1, xs, eqs);
        double worst = 0;
        foreach (var eq in eqs)
        {
            var d = Residual(eq, xs);
            for (int s = 0; s < eq.Vars.Length; s++)
            {
                const double h = 1e-6;
                double keep = xs[eq.Vars[s]];
                xs[eq.Vars[s]] = keep + h;
                double up = Residual(eq, xs).V;
                xs[eq.Vars[s]] = keep - h;
                double down = Residual(eq, xs).V;
                xs[eq.Vars[s]] = keep;
                // Las variables repetidas en una ecuación suman sus derivadas parciales.
                double analytic = 0;
                for (int t = 0; t < eq.Vars.Length; t++) if (eq.Vars[t] == eq.Vars[s]) analytic += d.Grad(t);
                worst = Math.Max(worst, Math.Abs(analytic - (up - down) / (2 * h)));
            }
        }
        return worst;
    }

    private static IEnumerable<string> Owned(Sketch sketch, string id)
    {
        yield return id;
        if (sketch.Find(id) is { } e)
            foreach (var p in (string?[])[e.A, e.B, e.C])
                if (p is not null) yield return p;
    }

    private static Dictionary<string, double> EvaluateDimensions(Sketch sketch, Func<string, Quantity?>? variables, SolveResult result)
    {
        var values = new Dictionary<string, double>(StringComparer.Ordinal);
        var named = sketch.Constraints.Where(c => c.IsDimension && !c.Reference && c.Name is { Length: > 0 }).ToList();
        var table = VariableTable.Evaluate(named.Select(c => (c.Name!, c.Expr ?? "", (string?)null)), variables);
        foreach (var con in sketch.Constraints.Where(c => c.IsDimension && !c.Reference))
        {
            Quantity q;
            try
            {
                if (con.Name is { Length: > 0 } name)
                {
                    if (table.Errors.TryGetValue(name, out var err)) throw new ExpressionException(err);
                    q = table.Values[name];
                }
                else q = Expression.Parse(con.Expr ?? "").Evaluate(n => table.Lookup(n) ?? variables?.Invoke(n));
            }
            catch (ExpressionException e)
            {
                result.Errors[con.Id] = e.Message;
                continue;
            }
            bool angle = con.Kind == ConstraintKind.Angle;
            if (!q.IsPure && (angle ? q.Angle != 1 || q.Length != 0 : q.Length != 1 || q.Angle != 0))
            {
                result.Errors[con.Id] = $"La cota {Label(con)} espera {(angle ? "un ángulo" : "una longitud")} y «{con.Expr}» da {q.Unit}.";
                continue;
            }
            if (!angle && q.Value < 0 && con.Kind != ConstraintKind.Distance)
            {
                result.Errors[con.Id] = $"La cota {Label(con)} no puede ser negativa ({q.Value.ToString("0.###", CultureInfo.CurrentCulture)}).";
                continue;
            }
            values[con.Id] = angle ? q.Value * Math.PI / 180 : q.Value;
        }
        return values;
    }

    private static int? Pt(Sketch sketch, Dictionary<string, int> index, string? id) =>
        id is not null && sketch.Find(id)?.Kind == SketchEntityKind.Point && index.TryGetValue(id, out int i) ? i : null;

    /// <summary>Incógnitas de una curva: circunferencia [cx, cy, r]; arco [cx, cy, sx, sy].</summary>
    private static int[]? CurveVars(Sketch sketch, Dictionary<string, int> index, SketchEntity e, out bool arc)
    {
        arc = e.Kind == SketchEntityKind.Arc;
        if (Pt(sketch, index, e.A) is not { } c) return null;
        if (e.Kind == SketchEntityKind.Circle) return index.TryGetValue(e.Id, out int r) ? [c, c + 1, r] : null;
        if (e.Kind == SketchEntityKind.Arc && Pt(sketch, index, e.B) is { } s) return [c, c + 1, s, s + 1];
        return null;
    }

    private static int[]? LineVars(Sketch sketch, Dictionary<string, int> index, SketchEntity e) =>
        e.Kind == SketchEntityKind.Line && Pt(sketch, index, e.A) is { } a && Pt(sketch, index, e.B) is { } b ? [a, a + 1, b, b + 1] : null;

    /// <summary>Añade las ecuaciones de <paramref name="con"/>; devuelve el motivo si sus referencias no encajan con el tipo.</summary>
    private static string? Build(Sketch sketch, Dictionary<string, int> index, SketchConstraint con, double value, double[] xs, List<Eq> eqs, ILookup<string, string>? links = null)
    {
        var refs = new List<SketchEntity>();
        foreach (var id in con.Refs)
        {
            if (sketch.Find(id) is not { } e) return $"La restricción nombra «{id}», que ya no existe.";
            refs.Add(e);
        }
        string kinds = string.Concat(refs.Select(r => r.Kind switch
        {
            SketchEntityKind.Point => 'P',
            SketchEntityKind.Line => 'L',
            _ => 'C',
        }));
        int[] P(int i) => Pt(sketch, index, refs[i].Id) is { } v ? [v, v + 1] : throw new InvalidOperationException();
        int[] L(int i) => LineVars(sketch, index, refs[i]) ?? throw new InvalidOperationException();
        int[] C(int i, out bool arc) => CurveVars(sketch, index, refs[i], out arc) ?? throw new InvalidOperationException();
        void Add(EqKind kind, int[] vars, double p = 0, double s = 1, bool arc1 = false, bool arc2 = false) =>
            eqs.Add(new Eq { Kind = kind, Vars = vars, P = p, S = s, Arc1 = arc1, Arc2 = arc2 });
        string Wrong() => $"{Label(con)}: no se aplica a {Describe(kinds)}.";

        try
        {
            switch (con.Kind)
            {
                case ConstraintKind.Coincident when kinds == "PP":
                    {
                        var (a, b) = (P(0), P(1));
                        Add(EqKind.Equal0, [a[0], b[0]]);
                        Add(EqKind.Equal0, [a[1], b[1]]);
                        return null;
                    }
                case ConstraintKind.Coincident or ConstraintKind.PointOnCurve when kinds == "PL":
                    Add(EqKind.PointOnLine, [.. P(0), .. L(1)]);
                    return null;
                case ConstraintKind.Coincident or ConstraintKind.PointOnCurve when kinds == "PC":
                    {
                        var c = C(1, out bool arc);
                        Add(EqKind.PointOnCurve, [.. P(0), .. c], arc2: arc);
                        return null;
                    }
                case ConstraintKind.Concentric when kinds == "CC":
                    {
                        int a = Pt(sketch, index, refs[0].A)!.Value, b = Pt(sketch, index, refs[1].A)!.Value;
                        Add(EqKind.Equal0, [a, b]);
                        Add(EqKind.Equal0, [a + 1, b + 1]);
                        return null;
                    }
                case ConstraintKind.Horizontal or ConstraintKind.Vertical when kinds is "L" or "PP":
                    {
                        var v = kinds == "L" ? L(0) : [.. P(0), .. P(1)];
                        int o = con.Kind == ConstraintKind.Horizontal ? 1 : 0;
                        Add(EqKind.Equal0, [v[o], v[2 + o]]);
                        return null;
                    }
                case ConstraintKind.Parallel when kinds == "LL":
                    Add(EqKind.Parallel, [.. L(0), .. L(1)]);
                    return null;
                case ConstraintKind.Perpendicular when kinds == "LL":
                    Add(EqKind.Perpendicular, [.. L(0), .. L(1)]);
                    return null;
                case ConstraintKind.Collinear when kinds == "LL":
                    {
                        var (a, b) = (L(0), L(1));
                        Add(EqKind.PointOnLine, [b[0], b[1], .. a]);
                        Add(EqKind.PointOnLine, [b[2], b[3], .. a]);
                        return null;
                    }
                case ConstraintKind.Angle when kinds == "LL":
                    Add(EqKind.Angle, [.. L(0), .. L(1)], value);
                    return null;
                case ConstraintKind.Tangent when (kinds is "LC" or "CL") && SharedEnd(sketch, refs[kinds[0] == 'L' ? 0 : 1], refs[kinds[0] == 'L' ? 1 : 0], links) is { } shared:
                    {
                        // Con el extremo común, la tangencia es «recta ⟂ radio en ese punto»: regular, al contrario que la distancia.
                        int li = kinds[0] == 'L' ? 0 : 1;
                        int c = Pt(sketch, index, refs[1 - li].A)!.Value, p = Pt(sketch, index, shared)!.Value;
                        Add(EqKind.TangentAtPoint, [.. L(li), c, c + 1, p, p + 1]);
                        return null;
                    }
                case ConstraintKind.Tangent when kinds == "CC" && SharedEnd(sketch, refs[0], refs[1], links) is { } shared:
                    {
                        // Dos arcos que se tocan en un extremo: los centros y el punto quedan alineados.
                        int c1 = Pt(sketch, index, refs[0].A)!.Value, c2 = Pt(sketch, index, refs[1].A)!.Value, p = Pt(sketch, index, shared)!.Value;
                        Add(EqKind.CurvesAtPoint, [c1, c1 + 1, c2, c2 + 1, p, p + 1]);
                        return null;
                    }
                case ConstraintKind.Tangent when kinds is "LC" or "CL":
                    {
                        int li = kinds[0] == 'L' ? 0 : 1;
                        var l = L(li);
                        var c = C(1 - li, out bool arc);
                        var eq = new Eq { Kind = EqKind.TangentLineCurve, Vars = [.. l, .. c], Arc2 = arc };
                        // Lado de la recta en que queda el centro: el de ahora.
                        eq.S = Residual(eq, xs, signedOnly: true).V >= 0 ? 1 : -1;
                        eqs.Add(eq);
                        return null;
                    }
                case ConstraintKind.Tangent when kinds == "CC":
                    {
                        var (a, b) = (C(0, out bool arc1), C(1, out bool arc2));
                        var eq = new Eq { Kind = EqKind.TangentCurves, Vars = [.. a, .. b], Arc1 = arc1, Arc2 = arc2 };
                        // Exterior (d = r1 + r2) o interior (d = |r1 − r2|): la que esté más cerca ahora.
                        var (dist, r1, r2) = CurvePair(eq, xs);
                        bool external = Math.Abs(dist - (r1 + r2)) <= Math.Abs(dist - Math.Abs(r1 - r2));
                        eq.P = external ? 0 : 1;
                        eq.S = r1 >= r2 ? 1 : -1;
                        eqs.Add(eq);
                        return null;
                    }
                case ConstraintKind.Equal when kinds == "LL":
                    Add(EqKind.EqualLength, [.. L(0), .. L(1)]);
                    return null;
                case ConstraintKind.Equal when kinds == "CC":
                    {
                        var (a, b) = (C(0, out bool arc1), C(1, out bool arc2));
                        Add(EqKind.EqualRadius, [.. a, .. b], arc1: arc1, arc2: arc2);
                        return null;
                    }
                case ConstraintKind.Symmetric when kinds == "PPL":
                    {
                        var (p, q, l) = (P(0), P(1), L(2));
                        Add(EqKind.SymMid, [.. p, .. q, .. l]);
                        Add(EqKind.SymPerp, [.. p, .. q, .. l]);
                        return null;
                    }
                case ConstraintKind.Midpoint when kinds == "PL":
                    {
                        var (p, l) = (P(0), L(1));
                        Add(EqKind.MidX, [p[0], l[0], l[2]]);
                        Add(EqKind.MidY, [p[1], l[1], l[3]]);
                        return null;
                    }
                case ConstraintKind.Fixed when kinds.Length == 1:
                    {
                        var e = refs[0];
                        var points = e.Kind == SketchEntityKind.Point ? [e.Id] : new[] { e.A, e.B, e.C }.OfType<string>().ToArray();
                        foreach (var id in points)
                        {
                            var p = sketch.Find(id)!;
                            int v = Pt(sketch, index, id)!.Value;
                            // Un punto suelto se fija donde lo dejó la restricción; los de otra entidad, donde están. El fin de un arco
                            // también entero (con una sola coordenada podía saltar a su reflejo): su ecuación de radio no se pone.
                            Add(EqKind.Fix, [v], e.Kind == SketchEntityKind.Point ? con.X : p.X);
                            Add(EqKind.Fix, [v + 1], e.Kind == SketchEntityKind.Point ? con.Y : p.Y);
                        }
                        if (e.Kind == SketchEntityKind.Circle) Add(EqKind.Fix, [index[e.Id]], e.Radius);
                        return null;
                    }
                case ConstraintKind.Distance when kinds == "PP":
                    Add(EqKind.Length, [.. P(0), .. P(1)], value);
                    return null;
                case ConstraintKind.Distance when kinds == "L":
                    Add(EqKind.Length, L(0), value);
                    return null;
                case ConstraintKind.Distance when kinds is "PL" or "LP":
                    {
                        int pi = kinds[0] == 'P' ? 0 : 1;
                        Add(EqKind.PointLineDistance, [.. P(pi), .. L(1 - pi)], value);
                        return null;
                    }
                case ConstraintKind.Distance when kinds == "LL":
                    {
                        var (a, b) = (L(0), L(1));
                        Add(EqKind.PointLineDistance, [b[0], b[1], .. a], value);
                        return null;
                    }
                case ConstraintKind.HorizontalDistance or ConstraintKind.VerticalDistance when kinds is "PP" or "L":
                    {
                        var v = kinds == "L" ? L(0) : [.. P(0), .. P(1)];
                        Add(con.Kind == ConstraintKind.HorizontalDistance ? EqKind.HDistance : EqKind.VDistance, v, value);
                        return null;
                    }
                case ConstraintKind.Radius or ConstraintKind.Diameter when kinds == "C":
                    {
                        var c = C(0, out bool arc);
                        Add(con.Kind == ConstraintKind.Radius ? EqKind.Radius : EqKind.Diameter, c, value, arc1: arc);
                        return null;
                    }
                case ConstraintKind.ArcLength when kinds == "C" && refs[0].Kind == SketchEntityKind.Arc:
                    {
                        var c = C(0, out _);
                        int en = Pt(sketch, index, refs[0].C)!.Value;
                        Add(EqKind.ArcLength, [.. c, en, en + 1], value, arc1: true);
                        return null;
                    }
                default:
                    return Wrong();
            }
        }
        catch (InvalidOperationException)
        {
            return $"{Label(con)}: a una de sus entidades le faltan puntos.";
        }
    }

    /// <summary>Extremo del arco <paramref name="curve"/> unido por una coincidencia a un extremo de <paramref name="other"/> (línea o arco), o null.</summary>
    private static string? SharedEnd(Sketch sketch, SketchEntity other, SketchEntity curve, ILookup<string, string>? links)
    {
        if (curve.Kind != SketchEntityKind.Arc) (other, curve) = (curve, other);
        if (curve.Kind != SketchEntityKind.Arc) return null;
        var ends = new HashSet<string>(StringComparer.Ordinal);
        if (other.Kind == SketchEntityKind.Line) { ends.Add(other.A!); ends.Add(other.B!); }
        else if (other.Kind == SketchEntityKind.Arc) { ends.Add(other.B!); ends.Add(other.C!); }
        else return null;
        links ??= Links(sketch);
        foreach (var arcEnd in new[] { curve.B, curve.C })
        {
            if (arcEnd is null) continue;
            if (ends.Contains(arcEnd) || links[arcEnd].Any(ends.Contains)) return arcEnd;
        }
        return null;
    }

    /// <summary>Puntos unidos por una coincidencia, en los dos sentidos.</summary>
    private static ILookup<string, string> Links(Sketch sketch) =>
        sketch.Constraints.Where(c => c.Kind == ConstraintKind.Coincident && c.Refs.Count == 2)
            .SelectMany(c => new[] { (c.Refs[0], c.Refs[1]), (c.Refs[1], c.Refs[0]) })
            .ToLookup(p => p.Item1, p => p.Item2, StringComparer.Ordinal);

    private static string Describe(string kinds) => kinds.Length == 0 ? "nada" : string.Join(" y ", kinds.Select(k => k switch
    {
        'P' => "un punto",
        'L' => "una línea",
        _ => "una curva",
    }));

    /// <summary>«la cota D1 (40)», «la horizontal», … para los mensajes.</summary>
    public static string Label(SketchConstraint con)
    {
        ArgumentNullException.ThrowIfNull(con);
        string Dim(string what) => con.Name is { } n ? $"la cota {n} ({what} {con.Expr})" : $"la cota de {what} {con.Expr}";
        if (con.IsDimension) return Kind();
        // Las geométricas llevan lo que restringen: «la vertical de L2», para distinguir dos iguales.
        return $"{Kind()} de {string.Join(" y ", con.Refs)}";

        string Kind() => con.Kind switch
        {
            ConstraintKind.Coincident => "la coincidencia",
            ConstraintKind.Horizontal => "la horizontal",
            ConstraintKind.Vertical => "la vertical",
            ConstraintKind.Parallel => "el paralelismo",
            ConstraintKind.Perpendicular => "la perpendicularidad",
            ConstraintKind.Tangent => "la tangencia",
            ConstraintKind.Equal => "la igualdad",
            ConstraintKind.Symmetric => "la simetría",
            ConstraintKind.Fixed => "el fijo",
            ConstraintKind.PointOnCurve => "el punto sobre curva",
            ConstraintKind.Midpoint => "el punto medio",
            ConstraintKind.Concentric => "la concentricidad",
            ConstraintKind.Collinear => "la colinealidad",
            ConstraintKind.Distance => Dim("distancia"),
            ConstraintKind.HorizontalDistance => Dim("distancia horizontal"),
            ConstraintKind.VerticalDistance => Dim("distancia vertical"),
            ConstraintKind.Angle => Dim("ángulo"),
            ConstraintKind.Radius => Dim("radio"),
            ConstraintKind.Diameter => Dim("diámetro"),
            _ => Dim("longitud de arco"),
        };
    }

    private static (double Dist, double R1, double R2) CurvePair(Eq eq, double[] xs)
    {
        int n1 = eq.Arc1 ? 4 : 3;
        double R(int at, bool arc) => arc ? Math.Sqrt(Sq(xs[eq.Vars[at + 2]] - xs[eq.Vars[at]]) + Sq(xs[eq.Vars[at + 3]] - xs[eq.Vars[at + 1]])) : Math.Abs(xs[eq.Vars[at + 2]]);
        double dist = Math.Sqrt(Sq(xs[eq.Vars[n1]] - xs[eq.Vars[0]]) + Sq(xs[eq.Vars[n1 + 1]] - xs[eq.Vars[1]]));
        return (dist, R(0, eq.Arc1), R(n1, eq.Arc2));
    }

    private static double Sq(double v) => v * v;

    private static Dual Residual(Eq eq, double[] xs, bool signedOnly = false)
    {
        Span<Dual> v = stackalloc Dual[Dual.Slots];
        for (int i = 0; i < eq.Vars.Length; i++) v[i] = Dual.Var(xs[eq.Vars[i]], i);
        return Residual(eq, v, signedOnly);
    }

    private static Dual Cross(Dual ax, Dual ay, Dual bx, Dual by) => ax * by - ay * bx;

    private static (Dual Cx, Dual Cy, Dual R) Curve(ReadOnlySpan<Dual> v, int at, bool arc) =>
        arc ? (v[at], v[at + 1], Dual.Hypot(v[at + 2] - v[at], v[at + 3] - v[at + 1])) : (v[at], v[at + 1], v[at + 2]);

    private static Dual Residual(Eq eq, ReadOnlySpan<Dual> v, bool signedOnly = false)
    {
        switch (eq.Kind)
        {
            case EqKind.Equal0: return v[0] - v[1];
            case EqKind.Fix: return v[0] - eq.P;
            case EqKind.PointOnLine:
                {
                    var (ux, uy) = (v[4] - v[2], v[5] - v[3]);
                    return Cross(ux, uy, v[0] - v[2], v[1] - v[3]) / Dual.Hypot(ux, uy);
                }
            case EqKind.PointOnCurve:
                {
                    var (cx, cy, r) = Curve(v, 2, eq.Arc2);
                    return Dual.Hypot(v[0] - cx, v[1] - cy) - r;
                }
            case EqKind.Parallel or EqKind.Perpendicular or EqKind.Angle:
                {
                    var (ux, uy, wx, wy) = (v[2] - v[0], v[3] - v[1], v[6] - v[4], v[7] - v[5]);
                    var norm = Dual.Hypot(ux, uy) * Dual.Hypot(wx, wy);
                    if (eq.Kind == EqKind.Parallel) return Cross(ux, uy, wx, wy) / norm;
                    if (eq.Kind == EqKind.Perpendicular) return (ux * wx + uy * wy) / norm;
                    var a = Dual.Atan2(Cross(ux, uy, wx, wy), ux * wx + uy * wy) - eq.P;
                    a.V -= 2 * Math.PI * Math.Round(a.V / (2 * Math.PI));
                    return a;
                }
            case EqKind.Length: return Dual.Hypot(v[2] - v[0], v[3] - v[1]) - eq.P;
            case EqKind.PointLineDistance:
                {
                    var (ux, uy) = (v[4] - v[2], v[5] - v[3]);
                    return Dual.Abs(Cross(ux, uy, v[0] - v[2], v[1] - v[3]) / Dual.Hypot(ux, uy)) - eq.P;
                }
            case EqKind.HDistance: return Dual.Abs(v[2] - v[0]) - eq.P;
            case EqKind.VDistance: return Dual.Abs(v[3] - v[1]) - eq.P;
            case EqKind.Radius: return Curve(v, 0, eq.Arc1).R - eq.P;
            case EqKind.Diameter: return Curve(v, 0, eq.Arc1).R * 2 - eq.P;
            case EqKind.ArcLength:
                {
                    var (sx, sy, ex, ey) = (v[2] - v[0], v[3] - v[1], v[4] - v[0], v[5] - v[1]);
                    var sweep = Dual.Atan2(Cross(sx, sy, ex, ey), sx * ex + sy * ey);
                    if (sweep.V <= 0) sweep.V += 2 * Math.PI;
                    return Dual.Hypot(sx, sy) * sweep - eq.P;
                }
            case EqKind.TangentLineCurve:
                {
                    var (ux, uy) = (v[2] - v[0], v[3] - v[1]);
                    var (cx, cy, r) = Curve(v, 4, eq.Arc2);
                    var signed = Cross(ux, uy, cx - v[0], cy - v[1]) / Dual.Hypot(ux, uy);
                    return signedOnly ? signed : signed * eq.S - r;
                }
            case EqKind.TangentCurves:
                {
                    int n1 = eq.Arc1 ? 4 : 3;
                    var (c1x, c1y, r1) = Curve(v, 0, eq.Arc1);
                    var (c2x, c2y, r2) = Curve(v, n1, eq.Arc2);
                    var dist = Dual.Hypot(c2x - c1x, c2y - c1y);
                    return eq.P == 0 ? dist - r1 - r2 : dist - (r1 - r2) * eq.S;
                }
            case EqKind.TangentAtPoint:
                {
                    var (ux, uy, rx, ry) = (v[2] - v[0], v[3] - v[1], v[6] - v[4], v[7] - v[5]);
                    return (ux * rx + uy * ry) / (Dual.Hypot(ux, uy) * Dual.Hypot(rx, ry));
                }
            case EqKind.CurvesAtPoint:
                {
                    var (ax, ay, bx, by) = (v[0] - v[4], v[1] - v[5], v[2] - v[4], v[3] - v[5]);
                    return Cross(ax, ay, bx, by) / (Dual.Hypot(ax, ay) * Dual.Hypot(bx, by));
                }
            case EqKind.EqualLength: return Dual.Hypot(v[2] - v[0], v[3] - v[1]) - Dual.Hypot(v[6] - v[4], v[7] - v[5]);
            case EqKind.EqualRadius: return Curve(v, 0, eq.Arc1).R - Curve(v, eq.Arc1 ? 4 : 3, eq.Arc2).R;
            case EqKind.MidX or EqKind.MidY: return v[0] - (v[1] + v[2]) * 0.5;
            case EqKind.SymMid:
                {
                    var (ux, uy) = (v[6] - v[4], v[7] - v[5]);
                    var (mx, my) = ((v[0] + v[2]) * 0.5, (v[1] + v[3]) * 0.5);
                    return Cross(ux, uy, mx - v[4], my - v[5]) / Dual.Hypot(ux, uy);
                }
            case EqKind.SymPerp:
                {
                    var (ux, uy) = (v[6] - v[4], v[7] - v[5]);
                    return ((v[2] - v[0]) * ux + (v[3] - v[1]) * uy) / Dual.Hypot(ux, uy);
                }
            default: return Dual.Hypot(v[2] - v[0], v[3] - v[1]) - Dual.Hypot(v[4] - v[0], v[5] - v[1]);
        }
    }

    /// <summary>Una componente conexa: sus incógnitas, sus ecuaciones y el álgebra dispersa para resolverla y analizarla.</summary>
    private sealed class Component
    {
        /// <summary>Una incógnita con más vecinas que esto (el origen del que cuelgan todas las cotas) va al final del orden: así la envolvente queda estrecha.</summary>
        private const int HubDegree = 24;
        private readonly List<int> _vars;
        private readonly List<Eq> _eqs;
        private readonly int[] _local;
        private readonly int _m, _n;
        private readonly double[] _r;
        // Jacobiano por filas: columnas locales y valores (cada ecuación toca a lo sumo 8 incógnitas).
        private readonly int[][] _cols;
        private readonly double[][] _vals;
        // Ecuaciones normales JᵀJ + λW en envolvente (skyline) compacta, en el orden _pos.
        private readonly int[] _pos, _first, _off;
        private readonly double[] _a, _l;

        public Component(List<int> vars, List<Eq> eqs, int total)
        {
            _vars = vars;
            _eqs = eqs;
            _m = eqs.Count;
            _n = vars.Count;
            _local = new int[total];
            for (int k = 0; k < _n; k++) _local[vars[k]] = k;
            _r = new double[_m];
            _cols = new int[_m][];
            _vals = new double[_m][];
            var neighbours = new HashSet<int>[_n];
            for (int k = 0; k < _n; k++) neighbours[k] = [];
            for (int i = 0; i < _m; i++)
            {
                var cols = eqs[i].Vars.Select(v => _local[v]).Distinct().ToArray();
                _cols[i] = cols;
                _vals[i] = new double[cols.Length];
                foreach (int a in cols) foreach (int b in cols) if (a != b) neighbours[a].Add(b);
            }
            // Orden: el de creación (local), con las incógnitas muy conectadas al final.
            var order = Enumerable.Range(0, _n).OrderBy(k => neighbours[k].Count > HubDegree ? 1 : 0).ThenBy(k => k).ToArray();
            _pos = new int[_n];
            for (int p = 0; p < _n; p++) _pos[order[p]] = p;
            _first = new int[_n];
            for (int k = 0; k < _n; k++)
            {
                int p = _pos[k], f = p;
                foreach (int nb in neighbours[k]) f = Math.Min(f, _pos[nb]);
                _first[p] = f;
            }
            _off = new int[_n + 1];
            for (int p = 0; p < _n; p++) _off[p + 1] = _off[p] + p - _first[p] + 1;
            _a = new double[_off[_n]];
            _l = new double[_off[_n]];
        }

        private int At(int i, int j) => _off[i] + j - _first[i];

        public double Cost(double[] xs) => Evaluate(xs, jacobian: false);

        private double Evaluate(double[] xs, bool jacobian)
        {
            double sum = 0;
            for (int i = 0; i < _m; i++)
            {
                var eq = _eqs[i];
                var d = Residual(eq, xs);
                double r = d.V;
                if (double.IsNaN(r) || double.IsInfinity(r)) r = 1e6;
                _r[i] = r;
                sum += r * r;
                if (!jacobian) continue;
                var vals = _vals[i];
                Array.Clear(vals);
                var cols = _cols[i];
                for (int s = 0; s < eq.Vars.Length; s++)
                {
                    int c = _local[eq.Vars[s]];
                    double g = d.Grad(s);
                    if (double.IsNaN(g) || double.IsInfinity(g)) g = 0;
                    for (int k = 0; k < cols.Length; k++)
                        if (cols[k] == c) { vals[k] += g; break; }
                }
            }
            return sum;
        }

        private double MaxResidual()
        {
            double m = 0;
            for (int i = 0; i < _m; i++) m = Math.Max(m, Math.Abs(_r[i]));
            return m;
        }

        /// <summary>A = Jᵀ·J en la envolvente; devuelve la mayor diagonal.</summary>
        private double BuildNormal()
        {
            Array.Clear(_a);
            for (int i = 0; i < _m; i++)
            {
                var cols = _cols[i];
                var vals = _vals[i];
                for (int p = 0; p < cols.Length; p++)
                {
                    int pp = _pos[cols[p]];
                    for (int q = 0; q < cols.Length; q++)
                    {
                        int qq = _pos[cols[q]];
                        if (qq <= pp) _a[At(pp, qq)] += vals[p] * vals[q];
                    }
                }
            }
            double max = 0;
            for (int p = 0; p < _n; p++) max = Math.Max(max, _a[At(p, p)]);
            return max;
        }

        /// <summary>Cholesky en la envolvente de A + λ·W y resuelve; b (en el orden de _pos) se sobrescribe con la solución.</summary>
        private bool Cholesky(double lambda, double[] w, double[] b)
        {
            for (int i = 0; i < _n; i++)
            {
                int fi = _first[i], oi = _off[i] - fi;
                for (int j = fi; j <= i; j++)
                {
                    double s = _a[oi + j] + (i == j ? lambda * w[i] : 0);
                    int fj = _first[j], oj = _off[j] - fj;
                    for (int k = Math.Max(fi, fj); k < j; k++) s -= _l[oi + k] * _l[oj + k];
                    if (j < i) _l[oi + j] = s / _l[oj + j];
                    else
                    {
                        if (!(s > 1e-300)) return false;
                        _l[oi + i] = Math.Sqrt(s);
                    }
                }
            }
            for (int i = 0; i < _n; i++)
            {
                int oi = _off[i] - _first[i];
                double s = b[i];
                for (int k = _first[i]; k < i; k++) s -= _l[oi + k] * b[k];
                b[i] = s / _l[oi + i];
            }
            for (int i = _n - 1; i >= 0; i--)
            {
                int oi = _off[i] - _first[i];
                b[i] /= _l[oi + i];
                double yi = b[i];
                for (int k = _first[i]; k < i; k++) b[k] -= _l[oi + k] * yi;
            }
            return true;
        }

        /// <summary>
        /// Paso de Levenberg–Marquardt: (JᵀJ + λW)·dx = −Jᵀr. Es el mismo paso de mínima norma ponderada que
        /// W⁻¹Jᵀ(JW⁻¹Jᵀ + λI)⁻¹(−r): con λ pequeño mueve lo mínimo las incógnitas libres, y el arrastrado (W grande) aún menos.
        /// </summary>
        private bool Step(double lambda, double[] weight, double[] dx)
        {
            var b = new double[_n];
            var w = new double[_n];
            for (int c = 0; c < _n; c++) w[_pos[c]] = weight[_vars[c]];
            for (int i = 0; i < _m; i++)
            {
                var cols = _cols[i];
                for (int k = 0; k < cols.Length; k++) b[_pos[cols[k]]] -= _vals[i][k] * _r[i];
            }
            if (!Cholesky(lambda, w, b)) return false;
            for (int c = 0; c < _n; c++) dx[c] = b[_pos[c]];
            return true;
        }

        public bool LevenbergMarquardt(double[] xs, double[] weight, out int iterations)
        {
            iterations = 0;
            var dx = new double[_n];
            var trial = new double[_n];
            double cost = Evaluate(xs, jacobian: true);
            double lambda = -1;
            for (int attempts = 0; attempts < 4 * MaxIterations && iterations < MaxIterations; attempts++)
            {
                if (MaxResidual() < Tolerance) return true;
                double diag = BuildNormal();
                if (diag <= 0) return false;
                // Suelo de λ: lo justo para que las direcciones libres (sin ecuación) no amplifiquen el redondeo.
                double floor = 1e-10 * diag;
                if (lambda < 0) lambda = floor;
                if (!Step(lambda, weight, dx)) { lambda *= 10; continue; }
                for (int c = 0; c < _n; c++) { trial[c] = xs[_vars[c]]; xs[_vars[c]] += dx[c]; }
                // Casi todos los pasos se aceptan: se evalúa ya con jacobiano y solo se repite si hay que volver atrás.
                double next = Evaluate(xs, jacobian: true);
                if (next < cost)
                {
                    iterations++;
                    cost = next;
                    lambda = Math.Max(lambda / 10, floor);
                }
                else
                {
                    for (int c = 0; c < _n; c++) xs[_vars[c]] = trial[c];
                    Evaluate(xs, jacobian: true);
                    lambda *= 10;
                    if (lambda > 1e10 * diag) break;
                }
            }
            Evaluate(xs, jacobian: false);
            return MaxResidual() < Tolerance;
        }

        /// <summary>DogLeg de Powell (región de confianza entre el paso de Gauss–Newton y el de máximo descenso), como en PlaneGCS.</summary>
        public bool DogLeg(double[] xs, double[] weight, out int iterations)
        {
            iterations = 0;
            var gn = new double[_n];
            var sd = new double[_n];
            var step = new double[_n];
            var save = new double[_n];
            double cost = Evaluate(xs, jacobian: true);
            double radius = 1;
            for (int attempts = 0; attempts < 4 * MaxIterations && iterations < MaxIterations; attempts++)
            {
                if (MaxResidual() < Tolerance) return true;
                double diag = BuildNormal();
                if (diag <= 0) return false;
                // Máximo descenso: −W⁻¹·Jᵀ·r, con su longitud óptima a lo largo de la recta.
                Array.Clear(sd);
                for (int i = 0; i < _m; i++)
                {
                    var cols = _cols[i];
                    for (int k = 0; k < cols.Length; k++) sd[cols[k]] -= _vals[i][k] * _r[i];
                }
                for (int c = 0; c < _n; c++) sd[c] /= weight[_vars[c]];
                double sdNorm2 = 0, jsd2 = 0;
                for (int c = 0; c < _n; c++) sdNorm2 += sd[c] * sd[c] * weight[_vars[c]];
                for (int i = 0; i < _m; i++)
                {
                    double s = 0;
                    var cols = _cols[i];
                    for (int k = 0; k < cols.Length; k++) s += _vals[i][k] * sd[cols[k]];
                    jsd2 += s * s;
                }
                if (sdNorm2 == 0) return false;
                double alpha = jsd2 > 0 ? sdNorm2 / jsd2 : 1;
                bool haveGn = Step(1e-10 * diag, weight, gn);
                double gnNorm = Norm(gn), sdLen = alpha * Math.Sqrt(sdNorm2);
                if (haveGn && gnNorm <= radius) Array.Copy(gn, step, _n);
                else if (sdLen >= radius || !haveGn)
                    for (int c = 0; c < _n; c++) step[c] = sd[c] * (Math.Min(radius, sdLen) / Math.Sqrt(sdNorm2));
                else
                {
                    // Tramo desde el punto de Cauchy hacia Gauss–Newton hasta el borde de la región.
                    var a = new double[_n];
                    for (int c = 0; c < _n; c++) a[c] = alpha * sd[c];
                    double aa = 0, ab = 0, bb = 0;
                    for (int c = 0; c < _n; c++) { double b = gn[c] - a[c]; aa += a[c] * a[c]; ab += a[c] * b; bb += b * b; }
                    double t = (-ab + Math.Sqrt(ab * ab + bb * (radius * radius - aa))) / bb;
                    for (int c = 0; c < _n; c++) step[c] = a[c] + t * (gn[c] - a[c]);
                }
                // Reducción prevista con el modelo lineal.
                double predicted = 0;
                for (int i = 0; i < _m; i++)
                {
                    double s = _r[i];
                    var cols = _cols[i];
                    for (int k = 0; k < cols.Length; k++) s += _vals[i][k] * step[cols[k]];
                    predicted += s * s;
                }
                for (int c = 0; c < _n; c++) { save[c] = xs[_vars[c]]; xs[_vars[c]] += step[c]; }
                double next = Evaluate(xs, jacobian: false);
                double rho = (cost - next) / Math.Max(cost - predicted, 1e-300);
                if (next < cost)
                {
                    iterations++;
                    cost = Evaluate(xs, jacobian: true);
                    if (rho > 0.75) radius = Math.Max(radius, 3 * Norm(step));
                    else if (rho < 0.25) radius /= 2;
                }
                else
                {
                    for (int c = 0; c < _n; c++) xs[_vars[c]] = save[c];
                    Evaluate(xs, jacobian: true);
                    radius /= 4;
                    if (radius < 1e-14) break;
                }
            }
            Evaluate(xs, jacobian: false);
            return MaxResidual() < Tolerance;
        }

        private static double Norm(double[] v)
        {
            double s = 0;
            foreach (double x in v) s += x * x;
            return Math.Sqrt(s);
        }

        /// <summary>
        /// Rango del jacobiano por eliminación dispersa de filas normalizadas, recordando qué ecuaciones se combinó en cada
        /// una. Una fila que se anula depende de las anteriores: su conjunto, podado hasta ser mínimo, es el grupo de
        /// restricciones que sobran. Con la forma reducida se ve qué incógnitas quedan fijadas.
        /// </summary>
        public int Analyze(double[] xs, bool[] determined, SolveResult result, Sketch sketch, bool converged)
        {
            Evaluate(xs, jacobian: true);
            // Sin solución, el mínimo de los cuadrados solo es casi singular: se busca la dependencia con más holgura.
            _tolerance = converged ? RankTolerance : 1e-4;
            var pivotRows = new List<(Dictionary<int, double> Row, int Pivot)>();
            var pivotOf = new Dictionary<int, int>();
            var dependent = new List<ulong[]>();
            int words = (_m + 63) / 64;
            for (int i = 0; i < _m; i++)
            {
                var row = new Dictionary<int, double>();
                double norm = 0;
                for (int k = 0; k < _cols[i].Length; k++) norm += _vals[i][k] * _vals[i][k];
                norm = Math.Sqrt(norm);
                var used = new ulong[words];
                used[i >> 6] |= 1UL << (i & 63);
                if (norm > 0)
                    for (int k = 0; k < _cols[i].Length; k++)
                        if (_vals[i][k] != 0) row[_cols[i][k]] = _vals[i][k] / norm;
                Reduce(row, pivotRows, pivotOf, used);
                int best = -1;
                double max = _tolerance;
                foreach (var (c, v) in row)
                    if (Math.Abs(v) > max) (best, max) = (c, Math.Abs(v));
                if (best < 0) { dependent.Add(used); continue; }
                pivotOf[best] = pivotRows.Count;
                pivotRows.Add((row, best));
                _contributors.Add(used);
            }

            // Forma reducida hacia atrás: cada pivote queda solo con columnas libres.
            var free = new HashSet<int>(Enumerable.Range(0, _n).Where(c => !pivotOf.ContainsKey(c)));
            for (int k = pivotRows.Count - 1; k >= 0; k--)
            {
                var (row, pivot) = pivotRows[k];
                foreach (var c in row.Keys.Where(c => c != pivot && pivotOf.TryGetValue(c, out int j) && j > k).ToList())
                {
                    double f = row[c] / pivotRows[pivotOf[c]].Row[c];
                    foreach (var (cc, vv) in pivotRows[pivotOf[c]].Row) Add(row, cc, -f * vv);
                    row.Remove(c);
                }
                double p = Math.Abs(row[pivot]);
                bool fixedVar = row.All(e => e.Key == pivot || !free.Contains(e.Key) || Math.Abs(e.Value) < RankTolerance * p);
                if (fixedVar) determined[_vars[pivot]] = true;
            }

            foreach (var used in dependent)
            {
                var minimal = Minimize(used);
                var constraints = minimal.Select(e => _eqs[e].Constraint).Where(c => c >= 0).Distinct().OrderBy(c => c).ToList();
                // Las coincidencias que solo unen las piezas del grupo no se nombran si quedan otras dos o más: el alumno busca la cota que sobra.
                var named = constraints.Where(c => sketch.Constraints[c].Kind != ConstraintKind.Coincident).ToList();
                if (named.Count >= 2) constraints = named;
                if (constraints.Count == 0) continue;
                var ids = constraints.Select(c => sketch.Constraints[c].Id).ToList();
                if (result.Problems.Any(p => p.Constraints.SequenceEqual(ids))) continue;
                if (result.Problems.Count >= 20) break;
                var labels = constraints.Select(c => Label(sketch.Constraints[c])).ToList();
                string list = labels.Count == 1 ? labels[0] : string.Join(", ", labels.Take(labels.Count - 1)) + " y " + labels[^1];
                string message = converged
                    ? $"{Capital(list)} sobran entre sí: quite una o conviértala en cota de referencia."
                    : $"{Capital(list)} se contradicen: no se pueden cumplir a la vez.";
                if (labels.Count == 1) message = converged ? $"{Capital(list)} sobra: ya la imponen otras." : $"{Capital(list)} no se puede cumplir.";
                result.Problems.Add(new SketchProblem(ids, !converged, message));
                foreach (var id in ids) result.OverConstrained.Add(id);
            }
            if (!converged && dependent.Count == 0)
            {
                var bad = Enumerable.Range(0, _m).Where(i => Math.Abs(_r[i]) >= Tolerance && _eqs[i].Constraint >= 0).Select(i => sketch.Constraints[_eqs[i].Constraint]).Distinct().ToList();
                if (bad.Count > 0)
                {
                    result.Problems.Add(new SketchProblem([.. bad.Select(c => c.Id)], true, $"{Capital(string.Join(", ", bad.Select(Label)))}: no se pudo cumplir."));
                    foreach (var c in bad) result.OverConstrained.Add(c.Id);
                }
            }
            return _n - pivotRows.Count;
        }

        // Qué ecuaciones se combinaron en cada fila pivote, como mapa de bits (unir es un OR por palabra).
        private readonly List<ulong[]> _contributors = [];
        private double _tolerance = RankTolerance;

        private void Reduce(Dictionary<int, double> row, List<(Dictionary<int, double> Row, int Pivot)> pivotRows, Dictionary<int, int> pivotOf, ulong[] used)
        {
            while (true)
            {
                int best = int.MaxValue;
                foreach (var c in row.Keys)
                    if (pivotOf.TryGetValue(c, out int j) && j < best) best = j;
                if (best == int.MaxValue) return;
                var (prow, pivot) = pivotRows[best];
                double f = row[pivot] / prow[pivot];
                foreach (var (c, v) in prow) Add(row, c, -f * v);
                row.Remove(pivot);
                var from = _contributors[best];
                for (int w = 0; w < used.Length; w++) used[w] |= from[w];
            }
        }

        private static void Add(Dictionary<int, double> row, int c, double v)
        {
            double nv = row.GetValueOrDefault(c) + v;
            if (Math.Abs(nv) < 1e-15) row.Remove(c);
            else row[c] = nv;
        }

        /// <summary>Quita restricciones del grupo mientras siga siendo dependiente: queda un grupo mínimo.</summary>
        private List<int> Minimize(ulong[] used)
        {
            var set = new List<int>();
            for (int i = 0; i < _m; i++) if ((used[i >> 6] & (1UL << (i & 63))) != 0) set.Add(i);
            foreach (int c in set.Select(e => _eqs[e].Constraint).Where(c => c >= 0).Distinct().ToList())
            {
                var without = set.Where(e => _eqs[e].Constraint != c).ToList();
                if (without.Count > 0 && Dependent(without)) set = without;
            }
            return set;
        }

        private bool Dependent(List<int> rows)
        {
            var pivots = new List<(Dictionary<int, double> Row, int Pivot)>();
            foreach (int i in rows)
            {
                var row = new Dictionary<int, double>();
                double norm = Math.Sqrt(_vals[i].Sum(v => v * v));
                if (norm == 0) return true;
                for (int k = 0; k < _cols[i].Length; k++) if (_vals[i][k] != 0) row[_cols[i][k]] = _vals[i][k] / norm;
                foreach (var (prow, pivot) in pivots)
                {
                    if (!row.TryGetValue(pivot, out double v)) continue;
                    double f = v / prow[pivot];
                    foreach (var (c, pv) in prow) Add(row, c, -f * pv);
                    row.Remove(pivot);
                }
                int best = -1;
                double max = _tolerance;
                foreach (var (c, v) in row) if (Math.Abs(v) > max) (best, max) = (c, Math.Abs(v));
                if (best < 0) return true;
                pivots.Add((row, best));
            }
            return false;
        }
    }

    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpper(s[0], CultureInfo.CurrentCulture) + s[1..];

    /// <summary>Incógnitas libres por entidad y su estado (azul, negro o rojo).</summary>
    private static void Classify(Sketch sketch, Dictionary<string, int> index, bool[] determined, SolveResult result)
    {
        int Free(string? id)
        {
            if (id is null || !index.TryGetValue(id, out int at)) return 0;
            var e = sketch.Find(id)!;
            return e.Kind == SketchEntityKind.Point ? (determined[at] ? 0 : 1) + (determined[at + 1] ? 0 : 1) : determined[at] ? 0 : 1;
        }
        var over = new HashSet<string>(StringComparer.Ordinal);
        foreach (var con in sketch.Constraints.Where(c => result.OverConstrained.Contains(c.Id)))
            foreach (var r in con.Refs) over.Add(r);
        foreach (var e in sketch.Entities)
        {
            int free = e.Kind switch
            {
                SketchEntityKind.Point => Free(e.Id),
                SketchEntityKind.Line => Free(e.A) + Free(e.B),
                SketchEntityKind.Circle => Free(e.A) + Free(e.Id),
                _ => Free(e.A) + Free(e.B) + Free(e.C),
            };
            result.FreeVars[e.Id] = free;
            bool red = over.Contains(e.Id) || (e.Owner is { } o && over.Contains(o)) || new[] { e.A, e.B, e.C }.Any(p => p is not null && over.Contains(p));
            result.States[e.Id] = red ? EntityState.OverConstrained : free == 0 ? EntityState.FullyConstrained : EntityState.UnderConstrained;
        }
    }
}
