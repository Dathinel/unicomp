// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Globalization;
using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Mechanics;

/// <summary>Arrastrar: el punto <paramref name="Local"/> (mm, en el marco de la pieza) va hacia <paramref name="Target"/> (mm, ensamble) lo que dejen las relaciones.</summary>
public sealed record AssemblyDrag(string PartId, Point3d Local, Point3d Target);

/// <summary>
/// Un motor en este paso: la pieza del eje gira <paramref name="Delta"/> radianes alrededor de él (o avanza mm a lo largo, si es lineal)
/// desde donde estaba. Los engranajes y los tornillos miden el giro en (−π, π]: <c>Solve</c> parte un giro que lleve a alguna rueda
/// más de 30° (Δ por la razón del tren) en pasos de 30° como mucho.
/// </summary>
public sealed record AssemblyDrive(MateRef Axis, double Delta, bool Linear = false);

/// <summary>Grados de libertad de un cuerpo (una pieza suelta o un subensamblaje rígido) con los demás quietos: «Rotor: 1 (gira en Y)».</summary>
public sealed record BodyFreedom(string Body, string Name, IReadOnlyList<string> Parts, int Degrees, bool Grounded, string Text);

/// <summary>Una relación que no se cumple o no se puede aplicar, con el motivo para el alumno.</summary>
public sealed record MateIssue(string MateId, string Message);

/// <summary>Lo que pide una resolución además de las relaciones.</summary>
public sealed class AssemblySolveOptions
{
    /// <summary>De dónde parte cada pieza (mm); las que falten, de su Pose. El estudio de movimiento pasa aquí el paso anterior.</summary>
    public IReadOnlyDictionary<string, Rigid>? Start { get; init; }
    public IReadOnlyList<AssemblyDrag> Drags { get; init; } = [];
    public IReadOnlyList<AssemblyDrive> Drives { get; init; } = [];
    /// <summary>Calcular los grados de libertad y buscar las relaciones en conflicto (el arrastre y los pasos del estudio no lo necesitan).</summary>
    public bool Analyze { get; init; } = true;
}

/// <summary>El ensamble resuelto: dónde queda cada pieza, si se cumplió todo y los grados de libertad.</summary>
public sealed class AssemblySolution
{
    internal AssemblySolution(Dictionary<string, Rigid> frames, HashSet<string> moved) => (Frames, Moved) = (frames, moved);

    /// <summary>El marco de cada pieza (mm), movida o no.</summary>
    public IReadOnlyDictionary<string, Rigid> Frames { get; }

    /// <summary>Las piezas que se movieron.</summary>
    public IReadOnlySet<string> Moved { get; }
    public bool Converged { get; internal set; } = true;
    /// <summary>El mayor residuo (mm; los de dirección van por la longitud del ensamble).</summary>
    public double Residual { get; internal set; }
    public int Iterations { get; internal set; }
    public TimeSpan Elapsed { get; internal set; }
    public List<BodyFreedom> Bodies { get; } = [];
    public List<MateIssue> Issues { get; } = [];

    /// <summary>Grados de libertad que quedan en el ensamble (de los cuerpos con relaciones).</summary>
    public int Degrees { get; internal set; }

    public BodyFreedom? FreedomOf(string partId) => Bodies.FirstOrDefault(b => b.Parts.Contains(partId));

    /// <summary>Las piezas movidas, con su Pose nueva.</summary>
    public IEnumerable<(string PartId, Pose Pose)> Changes() => Moved.Select(p => (p, Frames[p].ToPose()));

    /// <summary>Escribe en el modelo las Poses de las piezas movidas.</summary>
    public int ApplyTo(MechanicsModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        int n = 0;
        for (int i = 0; i < model.Parts.Count; i++)
            if (Moved.Contains(model.Parts[i].Id))
            {
                model.Parts[i] = model.Parts[i] with { Pose = Frames[model.Parts[i].Id].ToPose() };
                n++;
            }
        return n;
    }
}

/// <summary>
/// Resolvedor de cuerpo rígido de los ensamblajes (diseno-cad.md §4.6, ronda C4.1): 6 incógnitas por cuerpo libre (giro
/// incremental alrededor de su centro y traslación, sin cuaternión que normalizar), Levenberg–Marquardt sobre las ecuaciones de
/// las relaciones con el jacobiano por diferencias centrales, descomposición en componentes conexas (arrastrar mueve solo lo
/// suyo), arrastre como restricción blanda seguida de una proyección sobre las relaciones, y grados de libertad por el rango
/// numérico del jacobiano (QR con pivoteo de columnas, tolerancia relativa 1e-9).
/// </summary>
public static class AssemblySolver
{
    // La de los bocetos (§3.3): 1e-10 mm.
    private const double Tolerance = 1e-10;
    private const int MaxIterations = 100;
    private static readonly CultureInfo Es = SpanishNumbers.Culture;

    /// <summary>El cuerpo de una pieza: su grupo si es un subensamblaje rígido, o ella sola.</summary>
    public static string BodyOf(MechanicsModel model, MechPart part)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(part);
        return part.Group.Length > 0 && !model.FlexibleGroups.Contains(part.Group) ? "g:" + part.Group : "p:" + part.Id;
    }

    /// <summary>Lo más que gira una pieza en una sola resolución: los engranajes y los motores miden el giro en (−π, π].</summary>
    internal const double MaxTurn = Math.PI / 6;

    /// <summary>
    /// Cuánto puede multiplicar el giro un tren de engranajes: el producto de max(r, 1/r) de cada engranaje activo (cota alta,
    /// hasta 1000). Un motor que gira Δ hace girar a alguna rueda hasta Δ por esto.
    /// </summary>
    internal static double TrainGain(MechanicsModel model)
    {
        double gain = 1;
        var parts = model.Parts.DistinctBy(p => p.Id).ToDictionary(p => p.Id, StringComparer.Ordinal);
        foreach (var m in model.Mates.Where(m => m is { Kind: MateKind.Gear, Suppressed: false } && m.A is not null && parts.ContainsKey(m.A.PartId)))
        {
            double r;
            try
            {
                r = Math.Abs(Eqs.Create(m, model, parts[m.A.PartId]).Value);
            }
            catch (Exception ex) when (ex is KeyNotFoundException or FormatException or ArgumentException)
            {
                continue;
            }
            if (r > 1e-9 && double.IsFinite(r)) gain *= Math.Max(r, 1 / r);
        }
        return Math.Min(gain, 1000);
    }

    /// <summary>
    /// Los radianes que gira alguna pieza por cada mm que avanza otra: el mayor de 1/radio de cada piñón y cremallera y de 2π/paso
    /// de cada husillo activos (0 si no hay). Un motor lineal de Δ mm hace girar hasta Δ por esto (y por <see cref="TrainGain"/>).
    /// </summary>
    internal static double TurnPerMm(MechanicsModel model)
    {
        double most = 0;
        var parts = model.Parts.DistinctBy(p => p.Id).ToDictionary(p => p.Id, StringComparer.Ordinal);
        foreach (var m in model.Mates.Where(m => m is { Kind: MateKind.RackPinion or MateKind.Screw, Suppressed: false } && m.A is not null && parts.ContainsKey(m.A.PartId)))
        {
            double v;
            try
            {
                v = Math.Abs(Eqs.Create(m, model, parts[m.A.PartId]).Value);
            }
            catch (Exception ex) when (ex is KeyNotFoundException or FormatException or ArgumentException)
            {
                continue;
            }
            if (v > 1e-9 && double.IsFinite(v)) most = Math.Max(most, m.Kind == MateKind.Screw ? 2 * Math.PI / v : 1 / v);
        }
        return most;
    }

    /// <summary>En cuántos pasos se resuelve un avance de los motores (rad o mm cada uno) para que ninguna pieza gire más de 30° en uno.</summary>
    internal static int Substeps(MechanicsModel model, IEnumerable<(double Delta, bool Linear)> drives)
    {
        double perMm = TurnPerMm(model);
        double turn = drives.Select(d => Math.Abs(d.Delta) * (d.Linear ? perMm : 1)).DefaultIfEmpty(0).Max();
        return turn <= 0 ? 1 : (int)Math.Clamp(Math.Ceiling(turn * TrainGain(model) / MaxTurn), 1, 10000);
    }

    public static AssemblySolution Solve(MechanicsModel model, AssemblySolveOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        options ??= new AssemblySolveOptions();
        // Un motor que hace girar a alguna pieza más de 30° (por la razón del tren, o empujando una cremallera o un husillo) se
        // resuelve en pasos que no pasen de ahí.
        int sub = options.Drives.Count == 0 ? 1 : Substeps(model, options.Drives.Select(d => (d.Delta, d.Linear)));
        return sub > 1 ? Stepped(model, options, sub) : SolveOnce(model, options);
    }

    private static AssemblySolution Stepped(MechanicsModel model, AssemblySolveOptions options, int sub)
    {
        var clock = Stopwatch.StartNew();
        var frames = options.Start;
        var moved = new HashSet<string>(StringComparer.Ordinal);
        AssemblySolution? last = null;
        bool converged = true;
        int iterations = 0;
        double residual = 0;
        for (int s = 0; s < sub; s++)
        {
            last = SolveOnce(model, new AssemblySolveOptions
            {
                Start = frames,
                Drags = options.Drags,
                Drives = [.. options.Drives.Select(d => d with { Delta = d.Delta / sub })],
                Analyze = options.Analyze && s == sub - 1,
            });
            moved.UnionWith(last.Moved);
            converged &= last.Converged;
            iterations += last.Iterations;
            residual = Math.Max(residual, last.Residual);
            frames = last.Frames;
        }
        var result = new AssemblySolution(new Dictionary<string, Rigid>(last!.Frames, StringComparer.Ordinal), moved)
        {
            Converged = converged, Iterations = iterations, Residual = residual, Degrees = last.Degrees, Elapsed = clock.Elapsed,
        };
        result.Bodies.AddRange(last.Bodies);
        result.Issues.AddRange(last.Issues.DistinctBy(i => (i.MateId, i.Message)));
        return result;
    }

    private static AssemblySolution SolveOnce(MechanicsModel model, AssemblySolveOptions options)
    {
        var clock = Stopwatch.StartNew();
        var parts = model.Parts.DistinctBy(p => p.Id).ToDictionary(p => p.Id, StringComparer.Ordinal);
        var start = new Dictionary<string, Rigid>(StringComparer.Ordinal);
        foreach (var p in model.Parts) start[p.Id] = options.Start is { } s && s.TryGetValue(p.Id, out var f) ? f : Rigid.FromPose(p.Pose);
        var bodyOf = model.Parts.DistinctBy(p => p.Id).ToDictionary(p => p.Id, p => BodyOf(model, p), StringComparer.Ordinal);
        var solution = new AssemblySolution(new Dictionary<string, Rigid>(start, StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));

        // Relaciones activas, con sus valores evaluados; las que no se pueden aplicar van a Issues.
        var mates = new List<Eqs>();
        var grounded = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in model.Mates.Where(m => !m.Suppressed))
        {
            if (m.Parts.FirstOrDefault(p => !parts.ContainsKey(p)) is { } missing)
            {
                solution.Issues.Add(new MateIssue(m.Id, $"{Label(m)}: la pieza {missing} ya no está en el ensamble."));
                continue;
            }

            if (m.Kind == MateKind.Fixed)
            {
                grounded.Add(bodyOf[m.A.PartId]);
                continue;
            }

            if (m.B is null)
            {
                solution.Issues.Add(new MateIssue(m.Id, $"{Label(m)}: le falta la segunda pieza."));
                continue;
            }

            if (m.Refs.FirstOrDefault(r => r.Lost) is { } lost)
            {
                solution.Issues.Add(new MateIssue(m.Id, $"{Label(m)}: la {(lost.Face.Length > 0 ? lost.Face : "cara")} de {BodyName("p:" + lost.PartId, parts)} ya no existe (la pieza cambió); vuelva a elegirla."));
                continue;
            }

            if (bodyOf[m.A.PartId] == bodyOf[m.B.PartId])
            {
                solution.Issues.Add(new MateIssue(m.Id, $"{Label(m)}: {m.A.PartId} y {m.B.PartId} van en el mismo subensamblaje rígido; sobra."));
                continue;
            }

            try
            {
                var eq = Eqs.Create(m, model, parts[m.A.PartId]);
                if (eq.Problem is { } why) solution.Issues.Add(new MateIssue(m.Id, $"{Label(m)}: {why}"));
                else mates.Add(eq);
            }
            catch (Exception ex) when (ex is KeyNotFoundException or FormatException or ArgumentException)
            {
                solution.Issues.Add(new MateIssue(m.Id, $"{Label(m)}: {ex.Message}"));
            }
        }

        // Componentes conexas de cuerpos libres (un cuerpo fijo no une componentes).
        var free = new HashSet<string>(StringComparer.Ordinal);
        foreach (var eq in mates) foreach (var p in eq.Mate.Parts) if (!grounded.Contains(bodyOf[p])) free.Add(bodyOf[p]);
        foreach (var d in options.Drags) if (bodyOf.TryGetValue(d.PartId, out var b) && !grounded.Contains(b)) free.Add(b);
        foreach (var d in options.Drives)
        {
            if (!bodyOf.TryGetValue(d.Axis.PartId, out var b)) solution.Issues.Add(new MateIssue("", $"El motor va en la pieza {d.Axis.PartId}, que ya no está en el ensamble."));
            else if (!grounded.Contains(b)) free.Add(b);
        }
        var parent = free.ToDictionary(b => b, b => b, StringComparer.Ordinal);
        string Find(string x) => parent[x] == x ? x : parent[x] = Find(parent[x]);
        foreach (var eq in mates)
        {
            var bodies = eq.Mate.Parts.Select(p => bodyOf[p]).Where(free.Contains).ToList();
            for (int i = 1; i < bodies.Count; i++) parent[Find(bodies[i])] = Find(bodies[0]);
        }

        var members = model.Parts.GroupBy(p => bodyOf[p.Id]).ToDictionary(g => g.Key, g => g.Select(p => p.Id).ToList(), StringComparer.Ordinal);
        // Entre dos cuerpos fijos no hay nada que mover: solo se comprueba que se cumpla.
        foreach (var eq in mates.Where(e => e.Mate.Parts.All(p => grounded.Contains(bodyOf[p]))))
        {
            var rows = new List<double>();
            if (eq.Mate.Kind == MateKind.Lock) continue;
            eq.Rows(p => start[p], p => start[p], 100, rows);
            if (rows.Count > 0 && rows.Max(Math.Abs) > 1e-6)
                solution.Issues.Add(new MateIssue(eq.Mate.Id, $"{Label(eq.Mate)}: no se cumple y las dos piezas están fijas."));
        }
        foreach (var component in free.GroupBy(Find))
        {
            var bodies = component.OrderBy(b => b, StringComparer.Ordinal).ToList();
            var set = bodies.ToHashSet(StringComparer.Ordinal);
            var eqs = mates.Where(e => e.Mate.Parts.Any(p => set.Contains(bodyOf[p]))).ToList();
            var drags = options.Drags.Where(d => bodyOf.TryGetValue(d.PartId, out var b) && set.Contains(b)).ToList();
            var drives = options.Drives.Where(d => bodyOf.TryGetValue(d.Axis.PartId, out var b) && set.Contains(b)).ToList();
            var problem = new Problem(bodies, members, bodyOf, start, eqs, drags, drives);
            problem.Run(solution);
            if (options.Analyze)
            {
                problem.Analyze(solution, model, grounded);
                if (!problem.Converged) problem.FindConflicts(solution);
            }
        }

        if (options.Analyze)
        {
            // Los cuerpos sin relaciones (ni fijos) quedan libres: 6 grados, como en SolidWorks.
            foreach (var (body, ids) in members)
            {
                if (free.Contains(body)) continue;
                bool isGround = grounded.Contains(body);
                solution.Bodies.Add(new BodyFreedom(body, BodyName(body, parts), ids, isGround ? 0 : 6, isGround, isGround ? "0 (fija)" : "6 (sin relaciones)"));
            }
        }

        solution.Elapsed = clock.Elapsed;
        return solution;
    }

    internal static string BodyName(string body, IReadOnlyDictionary<string, MechPart> parts) =>
        body.StartsWith("g:", StringComparison.Ordinal) ? body[2..] : parts.TryGetValue(body[2..], out var p) ? p.Name : body[2..];

    /// <summary>«Concéntrica M3 (P23–P30)».</summary>
    public static string Label(Mate mate)
    {
        ArgumentNullException.ThrowIfNull(mate);
        string kind = KindName(mate.Kind);
        string name = mate.Name is { Length: > 0 } ? mate.Name : $"{kind} {mate.Id}";
        return mate.B is null ? $"{name} ({mate.A.PartId})" : $"{name} ({mate.A.PartId}–{mate.B.PartId})";
    }

    public static string KindName(MateKind kind) => kind switch
    {
        MateKind.Coincident => "Coincidente",
        MateKind.Parallel => "Paralela",
        MateKind.Perpendicular => "Perpendicular",
        MateKind.Tangent => "Tangente",
        MateKind.Concentric => "Concéntrica",
        MateKind.Distance => "Distancia",
        MateKind.Angle => "Ángulo",
        MateKind.Fixed => "Fija",
        MateKind.Lock => "Bloqueo",
        MateKind.Gear => "Engranaje",
        MateKind.RackPinion => "Piñón y cremallera",
        MateKind.Screw => "Tornillo",
        MateKind.Cam => "Leva",
        MateKind.DistanceLimit => "Límite de distancia",
        _ => "Límite de ángulo",
    };

    internal static double Wrap(double a)
    {
        a %= 2 * Math.PI;
        if (a > Math.PI) a -= 2 * Math.PI;
        if (a <= -Math.PI) a += 2 * Math.PI;
        return a;
    }

    /// <summary>Un vector unitario perpendicular a <paramref name="axis"/>, fijo para cada eje.</summary>
    internal static Point3d Perpendicular(Point3d axis)
    {
        var a = Vec.Normalize(axis);
        var helper = Math.Abs(a.X) < 0.9 ? new Point3d(1, 0, 0) : new Point3d(0, 1, 0);
        return Vec.Normalize(Vec.Cross(Vec.Cross(a, helper), a));
    }

    /// <summary>Giro (rad) de la pieza alrededor de su eje desde <paramref name="before"/> a <paramref name="after"/>, en (−π, π].</summary>
    internal static double Turn(MateRef axis, Rigid before, Rigid after)
    {
        var d = Vec.Normalize(after.Rotate(axis.Direction));
        var u = axis.Reference ?? Perpendicular(axis.Direction);
        var u0 = Flat(before.Rotate(u), d);
        var u1 = Flat(after.Rotate(u), d);
        return Math.Atan2(Vec.Dot(d, Vec.Cross(u0, u1)), Vec.Dot(u0, u1));
    }

    private static Point3d Flat(Point3d v, Point3d axis) => Vec.Sub(v, Vec.Scale(axis, Vec.Dot(v, axis)));

    /// <summary>Las ecuaciones de una relación ya evaluada (sus valores en mm y radianes).</summary>
    internal sealed class Eqs
    {
        public required Mate Mate { get; init; }
        public double Value { get; init; }
        public double Min { get; init; }
        public double Max { get; init; }
        public string? Problem { get; init; }
        public Rigid Lock { get; set; }

        public static Eqs Create(Mate m, MechanicsModel model, MechPart partA)
        {
            var vars = StrengthChecks.Variables(model, partA);
            // Las variables del montaje (§4.4: holguras…) también, sin pisar T ni Kerf de la instancia (D-018).
            var globals = Cad.VariableTable.Evaluate(model.Variables.Where(v => !Cad.PartRegenerator.Reserved.Contains(v.Name)).Select(v => (v.Name, v.Expr, (string?)v.Unit)),
                n => n == "kerf" ? new Cad.Quantity(model.Kerf, 1) : null);
            foreach (var (name, q) in globals.Values) vars.TryAdd(name, q.Value);
            double Eval(Expr? e, double fallback) => e is { } x ? x.Eval(vars) : fallback;
            bool angle = m.Kind is MateKind.Angle or MateKind.AngleLimit;
            double k = angle ? Math.PI / 180 : 1;
            return new Eqs
            {
                Mate = m,
                Value = Eval(m.Value, 0) * k,
                Min = Eval(m.Min, double.NegativeInfinity) * k,
                Max = Eval(m.Max, double.PositiveInfinity) * k,
                Values = m.Params?.ToDictionary(p => p.Key, p => p.Value.Eval(vars), StringComparer.Ordinal) ?? new Dictionary<string, double>(),
                Problem = Check(m),
            };
        }

        private static string? Check(Mate m)
        {
            var (a, b) = (m.A.Kind, m.B!.Kind);
            bool Pair(MateGeometry x, MateGeometry y) => (a == x && b == y) || (a == y && b == x);
            bool ok = m.Kind switch
            {
                MateKind.Coincident or MateKind.Lock or MateKind.Parallel or MateKind.Perpendicular => true,
                MateKind.Concentric => Pair(MateGeometry.Axis, MateGeometry.Axis) || Pair(MateGeometry.Axis, MateGeometry.Point),
                MateKind.Distance or MateKind.DistanceLimit => !Pair(MateGeometry.Axis, MateGeometry.Plane),
                MateKind.Angle or MateKind.AngleLimit => a != MateGeometry.Point && b != MateGeometry.Point,
                MateKind.Tangent => Pair(MateGeometry.Axis, MateGeometry.Plane) || Pair(MateGeometry.Axis, MateGeometry.Axis),
                MateKind.Gear or MateKind.Screw => a == MateGeometry.Axis && b == MateGeometry.Axis,
                MateKind.RackPinion => a == MateGeometry.Axis && b == MateGeometry.Axis,
                MateKind.Cam => a == MateGeometry.Axis && b == MateGeometry.Point,
                _ => false,
            };
            if (m.Kind is MateKind.Parallel or MateKind.Perpendicular && (a == MateGeometry.Point || b == MateGeometry.Point)) ok = false;
            return ok ? null : $"no se puede poner entre {GeometryName(a)} y {GeometryName(b)}.";
        }

        private static string GeometryName(MateGeometry g) => g switch { MateGeometry.Plane => "un plano", MateGeometry.Axis => "un eje", _ => "un punto" };

        /// <summary>Las ecuaciones en <paramref name="rows"/>, con los marcos actuales y los de partida.</summary>
        public void Rows(Func<string, Rigid> world, Func<string, Rigid> start, double length, List<double> rows)
        {
            var m = Mate;
            Rigid wa = world(m.A.PartId), wb = world(m.B!.PartId);
            var (oa, da) = Geometry(m.A, wa);
            var (ob, db) = Geometry(m.B, wb);
            var (ka, kb) = (m.A.Kind, m.B.Kind);
            double sign = m.Flip ? -1 : 1;
            void Add3(Point3d v, double k = 1) { rows.Add(v.X * k); rows.Add(v.Y * k); rows.Add(v.Z * k); }
            if (m.Kind >= MateKind.Gear)
            {
                Mechanical(wa, wb, start(m.A.PartId), start(m.B.PartId), oa, da, ob, db, length, rows);
                return;
            }
            // Con el plano o el eje siempre en A: los casos simétricos se dan la vuelta.
            bool swap = (ka == MateGeometry.Point && kb != MateGeometry.Point) || (ka == MateGeometry.Axis && kb == MateGeometry.Plane);
            if (swap)
            {
                (oa, ob) = (ob, oa);
                (da, db) = (db, da);
                (ka, kb) = (kb, ka);
            }

            switch (m.Kind)
            {
                case MateKind.Coincident:
                    if (ka == MateGeometry.Plane && kb == MateGeometry.Plane)
                    {
                        Add3(Vec.Add(da, Vec.Scale(db, sign)), length);
                        rows.Add(Vec.Dot(Vec.Sub(ob, oa), da));
                    }
                    else if (ka == MateGeometry.Plane && kb == MateGeometry.Point) rows.Add(Vec.Dot(Vec.Sub(ob, oa), da));
                    else if (ka == MateGeometry.Plane && kb == MateGeometry.Axis)
                    {
                        rows.Add(Vec.Dot(db, da) * length);
                        rows.Add(Vec.Dot(Vec.Sub(ob, oa), da));
                    }
                    else if (ka == MateGeometry.Axis && kb == MateGeometry.Axis) Concentric(oa, da, ob, db, length, Add3);
                    else if (ka == MateGeometry.Axis) Add3(Vec.Cross(Vec.Sub(ob, oa), da));
                    else Add3(Vec.Sub(ob, oa));
                    break;
                case MateKind.Concentric:
                    if (kb == MateGeometry.Axis) Concentric(oa, da, ob, db, length, Add3);
                    else Add3(Vec.Cross(Vec.Sub(ob, oa), da));
                    break;
                case MateKind.Parallel:
                    if (ka == MateGeometry.Plane && kb == MateGeometry.Axis) rows.Add(Vec.Dot(da, db) * length);
                    else Add3(Vec.Cross(da, db), length);
                    break;
                case MateKind.Perpendicular:
                    if (ka == MateGeometry.Plane && kb == MateGeometry.Axis) Add3(Vec.Cross(da, db), length);
                    else rows.Add(Vec.Dot(da, db) * length);
                    break;
                case MateKind.Distance:
                    if (ka == MateGeometry.Plane && kb == MateGeometry.Plane)
                    {
                        Add3(Vec.Cross(da, db), length);
                        rows.Add(Vec.Dot(Vec.Sub(ob, oa), da) - sign * Value);
                    }
                    else if (ka == MateGeometry.Plane) rows.Add(Vec.Dot(Vec.Sub(ob, oa), da) - sign * Value);
                    else if (ka == MateGeometry.Axis && kb == MateGeometry.Axis)
                    {
                        Add3(Vec.Cross(da, db), length);
                        rows.Add(Vec.Length(Vec.Cross(Vec.Sub(ob, oa), da)) - Value);
                    }
                    else if (ka == MateGeometry.Axis) rows.Add(Vec.Length(Vec.Cross(Vec.Sub(ob, oa), da)) - Value);
                    else rows.Add(Vec.Distance(oa, ob) - Value);
                    break;
                case MateKind.Angle:
                    // En 0° y 180° el ángulo medido (≥ 0) no tiene derivada y la relación quita dos giros, no uno: paralelas con su sentido.
                    if (Math.Abs(Value) < 1e-9) Add3(Vec.Sub(da, db), length);
                    else if (Math.Abs(Value - Math.PI) < 1e-9) Add3(Vec.Add(da, db), length);
                    else rows.Add((Math.Atan2(Vec.Length(Vec.Cross(da, db)), Vec.Dot(da, db)) - Value) * length);
                    break;
                case MateKind.Tangent:
                    if (ka == MateGeometry.Plane)
                    {
                        // El radio es el del eje, que tras darle la vuelta puede venir en A.
                        var axisRef = swap ? m.A : m.B;
                        rows.Add(Vec.Dot(db, da) * length);
                        rows.Add(Vec.Dot(Vec.Sub(ob, oa), da) - sign * axisRef.Radius);
                    }
                    else
                    {
                        Add3(Vec.Cross(da, db), length);
                        double r = m.Flip ? Math.Abs(m.A.Radius - m.B.Radius) : m.A.Radius + m.B.Radius;
                        rows.Add(Vec.Length(Vec.Cross(Vec.Sub(ob, oa), da)) - r);
                    }
                    break;
                case MateKind.Lock:
                {
                    // B sigue a A como estaban al empezar: wb = Lock ∘ wa, con Lock = wa0⁻¹ ∘ wb0 en el marco de A.
                    var target = Lock.Then(wa);
                    foreach (var e in new[] { new Point3d(1, 0, 0), new Point3d(0, 1, 0), new Point3d(0, 0, 1) })
                        Add3(Vec.Sub(wb.Rotate(e), target.Rotate(e)), length);
                    Add3(Vec.Sub(wb.T, target.T));
                    break;
                }
            }
        }

        /// <summary>
        /// Relaciones mecánicas (C4.2), sobre lo que cada pieza giró o avanzó desde el principio de esta resolución (como las de
        /// SolidWorks, son de velocidad: el estudio de movimiento resuelve paso a paso, cada uno desde el anterior), y límites.
        /// </summary>
        private void Mechanical(Rigid wa, Rigid wb, Rigid a0, Rigid b0, Point3d oa, Point3d da, Point3d ob, Point3d db, double length, List<double> rows)
        {
            var m = Mate;
            double sign = m.Flip ? -1 : 1;
            switch (m.Kind)
            {
                case MateKind.Gear:
                    // Exterior: θ₂ = −(z₁/z₂)·θ₁; con Flip (corona interior) giran al mismo lado.
                    rows.Add(Wrap(Turn(m.B!, b0, wb) + sign * Value * Turn(m.A, a0, wa)) * length);
                    break;
                case MateKind.RackPinion:
                {
                    // La cremallera avanza el radio primitivo por radián del piñón.
                    var dir = Vec.Normalize(b0.Rotate(m.B!.Direction));
                    rows.Add(Vec.Dot(Vec.Sub(ob, b0.Apply(m.B.Origin)), dir) - sign * Value * Turn(m.A, a0, wa));
                    break;
                }
                case MateKind.Screw:
                {
                    // La tuerca avanza el paso por vuelta relativa entre las dos, a lo largo del eje del tornillo.
                    var axis = Vec.Normalize(a0.Rotate(m.A.Direction));
                    double advance = Vec.Dot(Vec.Sub(Vec.Sub(ob, b0.Apply(m.B!.Origin)), Vec.Sub(oa, a0.Apply(m.A.Origin))), axis);
                    double turn = Wrap(Turn(m.A, a0, wa) - Turn(m.B, b0, wb));
                    rows.Add(advance - sign * Value / (2 * Math.PI) * turn);
                    break;
                }
                case MateKind.Cam:
                {
                    // Leva circular excéntrica: el centro del seguidor queda a R + r del centro de la leva, en el plano del giro.
                    var u = m.A.Reference ?? Perpendicular(m.A.Direction);
                    var center = Vec.Add(oa, Vec.Scale(Vec.Normalize(wa.Rotate(u)), Value));
                    var off = Vec.Sub(ob, center);
                    off = Vec.Sub(off, Vec.Scale(da, Vec.Dot(off, da)));
                    rows.Add(Vec.Length(off) - (Param("radius") + Param("follower")));
                    break;
                }
                case MateKind.DistanceLimit:
                    rows.Add(Clamp(Measure(oa, da, ob, db) * 1, Min, Max));
                    break;
                case MateKind.AngleLimit:
                    rows.Add(Clamp(Math.Atan2(Vec.Length(Vec.Cross(da, db)), Vec.Dot(da, db)), Min, Max) * length);
                    break;
            }
        }

        private double Param(string name) => Values.GetValueOrDefault(name);

        /// <summary>Params de la relación ya evaluados (mm).</summary>
        public IReadOnlyDictionary<string, double> Values { get; init; } = new Dictionary<string, double>();

        private static double Clamp(double value, double min, double max) => value > max ? value - max : value < min ? value - min : 0;

        /// <summary>La distancia que mide un límite: entre planos, con signo a lo largo de la normal de A; entre ejes o de un punto a un eje, la perpendicular; entre puntos, la recta.</summary>
        private double Measure(Point3d oa, Point3d da, Point3d ob, Point3d db)
        {
            var (ka, kb) = (Mate.A.Kind, Mate.B!.Kind);
            double sign = Mate.Flip ? -1 : 1;
            if (ka == MateGeometry.Plane) return sign * Vec.Dot(Vec.Sub(ob, oa), da);
            if (kb == MateGeometry.Plane) return sign * Vec.Dot(Vec.Sub(oa, ob), db);
            if (ka == MateGeometry.Axis) return Vec.Length(Vec.Cross(Vec.Sub(ob, oa), da));
            if (kb == MateGeometry.Axis) return Vec.Length(Vec.Cross(Vec.Sub(oa, ob), db));
            return Vec.Distance(oa, ob);
        }

        private static void Concentric(Point3d oa, Point3d da, Point3d ob, Point3d db, double length, Action<Point3d, double> add3)
        {
            add3(Vec.Cross(da, db), length);
            add3(Vec.Cross(Vec.Sub(ob, oa), da), 1);
        }

        public static (Point3d Origin, Point3d Direction) Geometry(MateRef r, Rigid world) =>
            (world.Apply(r.Origin), r.Kind == MateGeometry.Point ? default : Vec.Normalize(world.Rotate(r.Direction)));
    }

    /// <summary>Una componente conexa: sus cuerpos libres, sus relaciones y su estado.</summary>
    private sealed class Problem
    {
        private readonly List<string> _bodies;
        private readonly Dictionary<string, List<string>> _members;
        private readonly Dictionary<string, string> _bodyOf;
        private readonly Dictionary<string, Rigid> _start;
        private readonly List<Eqs> _eqs;
        private readonly List<AssemblyDrag> _drags;
        private readonly List<AssemblyDrive> _drives;
        private readonly Dictionary<string, int> _index;
        private readonly Rigid[] _base;
        private readonly Point3d[] _center;
        private readonly double _length;
        private readonly bool[] _translateOnly;

        public Problem(List<string> bodies, Dictionary<string, List<string>> members, Dictionary<string, string> bodyOf, Dictionary<string, Rigid> start,
            List<Eqs> eqs, List<AssemblyDrag> drags, List<AssemblyDrive> drives)
        {
            (_bodies, _members, _bodyOf, _start, _eqs, _drags, _drives) = (bodies, members, bodyOf, start, eqs, drags, drives);
            _index = bodies.Select((b, i) => (b, i)).ToDictionary(x => x.b, x => x.i, StringComparer.Ordinal);
            _base = [.. bodies.Select(_ => Rigid.Identity)];
            // El centro de cada cuerpo (la media de los orígenes de sus piezas) y la longitud que pesa los residuos de dirección.
            _center = [.. bodies.Select(b => Mean(members[b].Select(p => start[p].T)))];
            var all = Mean(_center);
            // Con los puntos agarrados: si no, girar mueve el punto más que trasladar y el arrastre prefiere girar.
            var grabs = drags.Select(d => start[d.PartId].Apply(d.Local));
            _length = Math.Max(10, _center.Concat(eqs.SelectMany(e => e.Mate.Parts).Select(p => start[p].T)).Concat(grabs).Max(c => Vec.Distance(c, all)));
            // Un cuerpo sin relaciones se arrastra como en SolidWorks: se traslada, no gira.
            var related = eqs.SelectMany(e => e.Mate.Parts).Select(p => bodyOf[p]).ToHashSet(StringComparer.Ordinal);
            related.UnionWith(drives.Select(d => bodyOf[d.Axis.PartId]));
            _translateOnly = [.. bodies.Select(b => !related.Contains(b))];
            foreach (var e in eqs.Where(e => e.Mate.Kind == MateKind.Lock)) e.Lock = start[e.Mate.B!.PartId].Then(start[e.Mate.A.PartId].Inverse());
        }

        public bool Converged { get; private set; }

        private static Point3d Mean(IEnumerable<Point3d> points)
        {
            var list = points.ToList();
            return list.Count == 0 ? default : Vec.Scale(list.Aggregate(Vec.Add), 1.0 / list.Count);
        }

        private int N => _bodies.Count * 6;

        /// <summary>El desplazamiento del cuerpo i con el incremento x (giro escalado por la longitud y traslación en mm).</summary>
        private Rigid Delta(int i, ReadOnlySpan<double> x)
        {
            var b = _base[i];
            var omega = _translateOnly[i] ? default : new Point3d(x[i * 6] / _length, x[i * 6 + 1] / _length, x[i * 6 + 2] / _length);
            return b.Then(Rigid.Rotation(omega, b.Apply(_center[i]))).Then(Rigid.Translation(new Point3d(x[i * 6 + 3], x[i * 6 + 4], x[i * 6 + 5])));
        }

        private Func<string, Rigid> World(double[] x)
        {
            var deltas = new Rigid?[_bodies.Count];
            return part =>
            {
                if (!_index.TryGetValue(_bodyOf[part], out int i)) return _start[part];
                deltas[i] ??= Delta(i, x);
                return _start[part].Then(deltas[i]!.Value);
            };
        }

        private Rigid StartOf(string part) => _start[part];

        /// <summary>Las filas de una relación, un motor o un arrastre: dónde van y qué cuerpos libres tocan (el jacobiano solo rehace los del cuerpo que se mueve).</summary>
        private readonly record struct Block(int Offset, int Count, int[] Bodies, Action<Func<string, Rigid>, List<double>> Write);

        private List<Block> Blocks(bool hard, bool soft, bool limits, List<Eqs>? only = null)
        {
            var blocks = new List<Block>();
            var world = World(new double[N]);
            var rows = new List<double>();
            void Add(IEnumerable<string> parts, Action<Func<string, Rigid>, List<double>> write)
            {
                int offset = rows.Count;
                write(world, rows);
                int[] bodies = [.. parts.Select(p => _index.TryGetValue(_bodyOf[p], out int i) ? i : -1).Where(i => i >= 0).Distinct()];
                blocks.Add(new Block(offset, rows.Count - offset, bodies, write));
            }
            foreach (var e in only ?? _eqs)
            {
                if (e.Mate.IsLimit && !limits) continue;
                if (hard || e.Mate.IsLimit) Add(e.Mate.Parts, (w, r) => e.Rows(w, StartOf, _length, r));
            }
            if (hard)
                foreach (var d in _drives)
                    Add([d.Axis.PartId], (world, rows) =>
                    {
                        var w = world(d.Axis.PartId);
                        var w0 = _start[d.Axis.PartId];
                        if (d.Linear)
                        {
                            var dir = Vec.Normalize(w0.Rotate(d.Axis.Direction));
                            rows.Add(Vec.Dot(Vec.Sub(w.Apply(d.Axis.Origin), w0.Apply(d.Axis.Origin)), dir) - d.Delta);
                        }
                        else rows.Add(Wrap(Turn(d.Axis, w0, w) - d.Delta) * _length);
                    });
            if (soft)
                foreach (var d in _drags)
                    Add([d.PartId], (world, rows) =>
                    {
                        var p = world(d.PartId).Apply(d.Local);
                        rows.Add(p.X - d.Target.X);
                        rows.Add(p.Y - d.Target.Y);
                        rows.Add(p.Z - d.Target.Z);
                    });
            return blocks;
        }

        private double[] Eval(List<Block> blocks, double[] x)
        {
            var world = World(x);
            var rows = new List<double>();
            foreach (var b in blocks) b.Write(world, rows);
            return [.. rows];
        }

        private double[] Residual(double[] x, bool hard, bool soft, bool limits, List<Eqs>? only = null) => Eval(Blocks(hard, soft, limits, only), x);

        private static double Max(double[] r) => r.Length == 0 ? 0 : r.Max(Math.Abs);

        private static double Cost(double[] r) => r.Sum(v => v * v);

        /// <summary>
        /// Jacobiano por diferencias centrales (filas × N), por bloques: mover una incógnita del cuerpo i solo cambia las filas de lo que
        /// toca i, así que solo esas se recalculan (en una cadena de 10 cuerpos, unas 2 relaciones de 21 por columna).
        /// </summary>
        private double[,] Jacobian(double[] x, List<Block> blocks, int rows)
        {
            const double h = 1e-6;
            var j = new double[rows, N];
            var plus = new List<double>();
            var minus = new List<double>();
            for (int body = 0; body < _bodies.Count; body++)
            {
                var mine = blocks.Where(b => b.Bodies.Contains(body)).ToList();
                if (mine.Count == 0) continue;
                for (int k = 0; k < 6; k++)
                {
                    int c = body * 6 + k;
                    double keep = x[c];
                    x[c] = keep + h;
                    plus.Clear();
                    var up = World(x);
                    foreach (var b in mine) b.Write(up, plus);
                    x[c] = keep - h;
                    minus.Clear();
                    var down = World(x);
                    foreach (var b in mine) b.Write(down, minus);
                    x[c] = keep;
                    int at = 0;
                    foreach (var b in mine)
                    {
                        for (int r = 0; r < b.Count; r++) j[b.Offset + r, c] = (plus[at + r] - minus[at + r]) / (2 * h);
                        at += b.Count;
                    }
                }
            }
            return j;
        }

        public void Run(AssemblySolution solution)
        {
            int iterations = 0;
            if (_drags.Count > 0) Minimize(Blocks(hard: true, soft: true, limits: true), ref iterations, project: false);
            Converged = Minimize(Blocks(hard: true, soft: false, limits: true), ref iterations, project: true);
            solution.Iterations += iterations;
            solution.Residual = Math.Max(solution.Residual, Max(Residual(new double[N], hard: true, soft: false, limits: true)));
            if (!Converged) solution.Converged = false;
            for (int i = 0; i < _bodies.Count; i++)
            {
                if (_base[i] == Rigid.Identity) continue;
                // Las Poses van en float: retocar 1e-5 mm al cuadrar no es mover la pieza.
                var b = _base[i];
                bool moved = Vec.Distance(b.Apply(_center[i]), _center[i]) > 1e-4 || Math.Abs(3 - b[0, 0] - b[1, 1] - b[2, 2]) > 1e-12;
                foreach (var p in _members[_bodies[i]])
                {
                    ((Dictionary<string, Rigid>)solution.Frames)[p] = _start[p].Then(b);
                    if (moved) ((HashSet<string>)solution.Moved).Add(p);
                }
            }
        }

        /// <summary>Levenberg–Marquardt desde la base; al aceptar un paso se suma a la base. true si los residuos bajan de la tolerancia.</summary>
        private bool Minimize(List<Block> blocks, ref int iterations, bool project)
        {
            double[] f(double[] v) => Eval(blocks, v);
            var x = new double[N];
            var r = f(x);
            if (r.Length == 0 || Max(r) < Tolerance) return true;
            double lambda = project ? 1e-3 : 1e-6;
            for (int it = 0; it < MaxIterations; it++)
            {
                iterations++;
                var j = Jacobian(x, blocks, r.Length);
                var (a, g) = Normal(j, r);
                bool accepted = false;
                for (int tries = 0; tries < 12 && !accepted; tries++)
                {
                    var dx = SolveDamped(a, g, lambda);
                    if (dx is null) { lambda *= 10; continue; }
                    var trial = f(dx);
                    if (Cost(trial) < Cost(r))
                    {
                        for (int i = 0; i < _bodies.Count; i++) _base[i] = Delta(i, dx);
                        r = f(x);
                        lambda = Math.Max(lambda / 10, 1e-12);
                        accepted = true;
                    }
                    else lambda *= 10;
                }
                if (Max(r) < Tolerance) return true;
                if (!accepted) return false;
            }
            return Max(r) < Tolerance;
        }

        private (double[,] A, double[] G) Normal(double[,] j, double[] r)
        {
            int n = N, m = r.Length;
            var a = new double[n, n];
            var g = new double[n];
            for (int c = 0; c < n; c++)
            {
                for (int k = 0; k < m; k++) g[c] -= j[k, c] * r[k];
                for (int d = c; d < n; d++)
                {
                    double s = 0;
                    for (int k = 0; k < m; k++) s += j[k, c] * j[k, d];
                    a[c, d] = a[d, c] = s;
                }
            }
            return (a, g);
        }

        /// <summary>(A + λ(diag A + 1)) dx = g por Cholesky; null si no es definida positiva.</summary>
        private static double[]? SolveDamped(double[,] a, double[] g, double lambda)
        {
            int n = g.Length;
            var l = new double[n, n];
            for (int i = 0; i < n; i++)
                for (int k = 0; k <= i; k++)
                {
                    double s = a[i, k] + (i == k ? lambda * (a[i, i] + 1) : 0);
                    for (int p = 0; p < k; p++) s -= l[i, p] * l[k, p];
                    if (i == k)
                    {
                        if (s <= 0) return null;
                        l[i, i] = Math.Sqrt(s);
                    }
                    else l[i, k] = s / l[k, k];
                }
            var y = new double[n];
            for (int i = 0; i < n; i++)
            {
                double s = g[i];
                for (int p = 0; p < i; p++) s -= l[i, p] * y[p];
                y[i] = s / l[i, i];
            }
            var dx = new double[n];
            for (int i = n - 1; i >= 0; i--)
            {
                double s = y[i];
                for (int p = i + 1; p < n; p++) s -= l[p, i] * dx[p];
                dx[i] = s / l[i, i];
            }
            return dx;
        }

        /// <summary>Grados de libertad de cada cuerpo con los demás quietos y del conjunto, por el rango del jacobiano de las relaciones.</summary>
        public void Analyze(AssemblySolution solution, MechanicsModel model, HashSet<string> grounded)
        {
            var hard = _eqs.Where(e => !e.Mate.IsLimit).ToList();
            var x = new double[N];
            // Solo las relaciones (un bloque por relación, en orden): sin los motores.
            var blocks = Blocks(hard: true, soft: false, limits: false, only: hard).Take(hard.Count).ToList();
            int rows = blocks.Sum(b => b.Count);
            var j = rows == 0 ? new double[0, N] : Jacobian(x, blocks, rows);
            var parts = model.Parts.DistinctBy(p => p.Id).ToDictionary(p => p.Id, StringComparer.Ordinal);
            // El conjunto: incógnitas menos rango (un engranaje acopla dos giros: cada rueda sola queda fija, el par conserva 1).
            solution.Degrees += N - Rank(j);
            for (int i = 0; i < _bodies.Count; i++)
            {
                var block = new double[rows, 6];
                for (int r = 0; r < rows; r++) for (int c = 0; c < 6; c++) block[r, c] = j[r, i * 6 + c];
                int rank = Rank(block);
                int degrees = 6 - rank;
                solution.Bodies.Add(new BodyFreedom(_bodies[i], BodyName(_bodies[i], parts), _members[_bodies[i]], degrees, false, Describe(block, degrees)));
            }
        }

        /// <summary>«1 (gira en Y)»: los movimientos libres del cuerpo, del espacio nulo de su bloque del jacobiano.</summary>
        private static string Describe(double[,] block, int degrees)
        {
            if (degrees == 0) return "0 (totalmente definido)";
            if (degrees == 6) return "6 (libre)";
            var null6 = NullSpace(block);
            int turns = Rank(Columns(null6, 0)), slides = degrees - turns;
            var axes = new List<string>();
            if (turns > 0) axes.Add(turns == 1 ? "gira en " + AxisName(Dominant(null6, 0)) : $"gira en {turns} ejes");
            if (slides > 0) axes.Add(slides == 1 ? "se desliza en " + AxisName(SlideDirection(null6)) : $"se desliza en {slides} direcciones");
            return $"{degrees.ToString(Es)} ({string.Join(" y ", axes)})";
        }

        private static string AxisName(Point3d v)
        {
            v = Vec.Normalize(v);
            if (Math.Abs(Math.Abs(v.X) - 1) < 1e-6) return "X";
            if (Math.Abs(Math.Abs(v.Y) - 1) < 1e-6) return "Y";
            if (Math.Abs(Math.Abs(v.Z) - 1) < 1e-6) return "Z";
            return string.Create(Es, $"({v.X:0.##}; {v.Y:0.##}; {v.Z:0.##})");
        }

        private static Point3d Dominant(List<double[]> basis, int offset) =>
            basis.Select(b => new Point3d(b[offset], b[offset + 1], b[offset + 2])).MaxBy(Vec.Length);

        /// <summary>La dirección de deslizamiento: la parte de traslación de un vector nulo sin giro (o la de menor giro).</summary>
        private static Point3d SlideDirection(List<double[]> basis)
        {
            // Combinación sin giro: se quita a cada vector su parte de giro proyectándola con el de mayor giro.
            var pivot = basis.MaxBy(b => b[0] * b[0] + b[1] * b[1] + b[2] * b[2])!;
            double pp = pivot[0] * pivot[0] + pivot[1] * pivot[1] + pivot[2] * pivot[2];
            foreach (var b in basis.Where(b => !ReferenceEquals(b, pivot)).Prepend(pivot))
            {
                double k = pp < 1e-18 ? 0 : (b[0] * pivot[0] + b[1] * pivot[1] + b[2] * pivot[2]) / pp;
                var v = b.Select((x, i) => ReferenceEquals(b, pivot) ? x : x - k * pivot[i]).ToArray();
                if (Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]) < 1e-6 && Math.Sqrt(v[3] * v[3] + v[4] * v[4] + v[5] * v[5]) > 1e-6)
                    return new Point3d(v[3], v[4], v[5]);
            }
            return new Point3d(pivot[3], pivot[4], pivot[5]);
        }

        private static double[,] Columns(List<double[]> basis, int offset)
        {
            var m = new double[basis.Count, 3];
            for (int i = 0; i < basis.Count; i++) for (int c = 0; c < 3; c++) m[i, c] = basis[i][offset + c];
            return m;
        }

        /// <summary>Las relaciones que se contradicen: las que, quitadas una a una, dejan converger al resto.</summary>
        public void FindConflicts(AssemblySolution solution)
        {
            var culprits = new List<Eqs>();
            if (_eqs.Count <= 40)
            {
                foreach (var e in _eqs)
                {
                    var rest = _eqs.Where(o => !ReferenceEquals(o, e)).ToList();
                    var trial = new Problem(_bodies, _members, _bodyOf, _start, rest, [], _drives);
                    int it = 0;
                    if (trial.Minimize(trial.Blocks(hard: true, soft: false, limits: true), ref it, project: true)) culprits.Add(e);
                }
            }
            string names = culprits.Count == 0 ? "las relaciones de " + string.Join(", ", _bodies.Select(b => b[2..])) : string.Join(" y ", culprits.Select(c => Label(c.Mate)));
            foreach (var c in culprits.DefaultIfEmpty(_eqs.FirstOrDefault()).OfType<Eqs>())
                solution.Issues.Add(new MateIssue(c.Mate.Id, $"No se cumplen a la vez: {names}. Quite una o cambie su valor."));
        }
    }

    /// <summary>Rango numérico por QR de Householder con pivoteo de columnas (tolerancia relativa 1e-9).</summary>
    internal static int Rank(double[,] a)
    {
        int m = a.GetLength(0), n = a.GetLength(1);
        if (m == 0 || n == 0) return 0;
        var r = (double[,])a.Clone();
        var norms = new double[n];
        for (int c = 0; c < n; c++) for (int k = 0; k < m; k++) norms[c] += r[k, c] * r[k, c];
        int rank = 0;
        double first = 0;
        for (int step = 0; step < Math.Min(m, n); step++)
        {
            int best = step;
            for (int c = step + 1; c < n; c++) if (norms[c] > norms[best]) best = c;
            if (best != step)
            {
                for (int k = 0; k < m; k++) (r[k, step], r[k, best]) = (r[k, best], r[k, step]);
                (norms[step], norms[best]) = (norms[best], norms[step]);
            }
            double alpha = 0;
            for (int k = step; k < m; k++) alpha += r[k, step] * r[k, step];
            alpha = Math.Sqrt(alpha);
            if (step == 0) first = alpha;
            if (alpha <= 1e-9 * Math.Max(first, 1e-300) || alpha < 1e-12) break;
            rank++;
            if (r[step, step] > 0) alpha = -alpha;
            var v = new double[m];
            for (int k = step; k < m; k++) v[k] = r[k, step];
            v[step] -= alpha;
            double vv = 0;
            for (int k = step; k < m; k++) vv += v[k] * v[k];
            if (vv < 1e-300) continue;
            for (int c = step; c < n; c++)
            {
                double s = 0;
                for (int k = step; k < m; k++) s += v[k] * r[k, c];
                s = 2 * s / vv;
                for (int k = step; k < m; k++) r[k, c] -= s * v[k];
            }
            for (int c = step + 1; c < n; c++)
            {
                norms[c] = 0;
                for (int k = step + 1; k < m; k++) norms[c] += r[k, c] * r[k, c];
            }
        }
        return rank;
    }

    /// <summary>Base del espacio nulo de un bloque de 6 columnas (vectores propios de JᵀJ con valor propio casi nulo).</summary>
    internal static List<double[]> NullSpace(double[,] j)
    {
        int m = j.GetLength(0), n = j.GetLength(1);
        var a = new double[n, n];
        for (int c = 0; c < n; c++)
            for (int d = 0; d < n; d++)
                for (int k = 0; k < m; k++) a[c, d] += j[k, c] * j[k, d];
        var (values, v) = Eigen(a);
        double top = values.Max(Math.Abs);
        var basis = new List<double[]>();
        for (int i = 0; i < n; i++)
            if (Math.Abs(values[i]) <= 1e-9 * Math.Max(top, 1e-300)) basis.Add([.. Enumerable.Range(0, n).Select(k => v[k, i])]);
        return basis;
    }

    /// <summary>Valores y vectores propios (en columnas) de una matriz simétrica, por rotaciones de Jacobi.</summary>
    internal static (double[] Values, double[,] Vectors) Eigen(double[,] matrix)
    {
        int n = matrix.GetLength(0);
        var a = (double[,])matrix.Clone();
        var v = new double[n, n];
        for (int i = 0; i < n; i++) v[i, i] = 1;
        for (int sweep = 0; sweep < 60; sweep++)
        {
            double off = 0;
            for (int p = 0; p < n; p++) for (int q = p + 1; q < n; q++) off += a[p, q] * a[p, q];
            if (off < 1e-30) break;
            for (int p = 0; p < n; p++)
                for (int q = p + 1; q < n; q++)
                {
                    if (Math.Abs(a[p, q]) < 1e-300) continue;
                    double theta = (a[q, q] - a[p, p]) / (2 * a[p, q]);
                    double t = Math.Sign(theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
                    if (theta == 0) t = 1;
                    double c = 1 / Math.Sqrt(t * t + 1), s = t * c;
                    for (int k = 0; k < n; k++)
                    {
                        double akp = a[k, p], akq = a[k, q];
                        a[k, p] = c * akp - s * akq;
                        a[k, q] = s * akp + c * akq;
                    }
                    for (int k = 0; k < n; k++)
                    {
                        double apk = a[p, k], aqk = a[q, k];
                        a[p, k] = c * apk - s * aqk;
                        a[q, k] = s * apk + c * aqk;
                    }
                    for (int k = 0; k < n; k++)
                    {
                        double vkp = v[k, p], vkq = v[k, q];
                        v[k, p] = c * vkp - s * vkq;
                        v[k, q] = s * vkp + c * vkq;
                    }
                }
        }
        return ([.. Enumerable.Range(0, n).Select(i => a[i, i])], v);
    }
}
