// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Catalog;
using Unicomp.Core.Simulation;

namespace Unicomp.Core.Mechanics;

public enum MotorKind { Rotary, Linear }

/// <summary>
/// Motor de un estudio de movimiento (diseno-cad.md §4.6): gira la pieza de Axis a Speed rpm o la lleva a lo largo a Speed mm/s.
/// Con Sensor (una referencia del Circuit, que solo se lee: D-001), la velocidad sale de los Hz del sensor: su estímulo por hzPerUnit,
/// la misma entrada con la que la simulación hace pulsar su salida (la autoprueba y StationAssemblyTests comprueban que DO simulado
/// pulsa a esa frecuencia): rpm = 60 · Hz / PulsesPerTurn (el KY-024 de la estación ve 3 imanes por vuelta); si no está, se usa Speed.
/// </summary>
public sealed record Motor(string Id, MotorKind Kind, MateRef Axis)
{
    public double Speed { get; init; }
    public string? Sensor { get; init; }
    public double PulsesPerTurn { get; init; } = 1;
}

public enum PlotKind { Distance, Angle, Turn }

/// <summary>Lo que dibuja la gráfica del estudio: la distancia o el ángulo entre A y B, o lo que lleva girado A en su eje (°).</summary>
public sealed record MotionPlot(PlotKind Kind, MateRef A, MateRef? B = null)
{
    public string Name { get; init; } = "";
}

/// <summary>Estudio de movimiento: motores, duración (s) y pasos; cada paso se resuelve partiendo del anterior.</summary>
public sealed record MotionStudy(string Id, string Name)
{
    public IReadOnlyList<Motor> Motors { get; init; } = [];
    public double Duration { get; init; } = 1;
    public int Steps { get; init; } = 60;
    public MotionPlot? Plot { get; init; }
}

/// <summary>Lo que dio un estudio: los marcos de cada paso, la gráfica y dónde se paró o chocó.</summary>
public sealed class MotionResult
{
    public List<double> Times { get; } = [];
    public List<Dictionary<string, Rigid>> Frames { get; } = [];
    public List<double> Plot { get; } = [];
    public string PlotUnit { get; internal set; } = "";
    /// <summary>La velocidad usada por cada motor (rpm o mm/s) y de dónde salió («KY1: 113,7 Hz / 3 → 2274 rpm»).</summary>
    public Dictionary<string, (double Speed, string Source)> Speeds { get; } = new(StringComparer.Ordinal);
    public bool Converged { get; internal set; } = true;
    /// <summary>El primer paso que no se pudo resolver (el mecanismo se bloquea ahí) y por qué.</summary>
    public int? FailedStep { get; internal set; }
    public string? Message { get; internal set; }
    /// <summary>El primer paso en el que dos piezas se tocan de más (C4.4) y cuáles.</summary>
    public int? FirstCollision { get; internal set; }
    public string? Collision { get; internal set; }
    public HashSet<string> Moving { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Los instantes en que alguna de <paramref name="parts"/> pasa por delante de <paramref name="sensor"/> girando alrededor del eje
    /// (punto y dirección): lo que contaría un sensor fijo, como el 49E del KY-024 bajo los imanes. Interpola entre pasos.
    /// </summary>
    public List<double> Passes(IEnumerable<string> parts, Point3d sensor, Point3d axisPoint, Point3d axisDirection)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var axis = Vec.Normalize(axisDirection);
        var refDir = Flat(Vec.Sub(sensor, axisPoint), axis);
        double Angle(Point3d p)
        {
            var v = Flat(Vec.Sub(p, axisPoint), axis);
            return Math.Atan2(Vec.Dot(axis, Vec.Cross(refDir, v)), Vec.Dot(refDir, v));
        }
        var times = new List<double>();
        foreach (string part in parts)
        {
            for (int k = 1; k < Frames.Count; k++)
            {
                double a0 = Angle(Frames[k - 1][part].T), a1 = a0 + AssemblySolver.Wrap(Angle(Frames[k][part].T) - a0);
                // Cruza el ángulo del sensor (un múltiplo de 2π) entre los dos pasos.
                for (double n = Math.Ceiling(Math.Min(a0, a1) / (2 * Math.PI)); n * 2 * Math.PI <= Math.Max(a0, a1); n++)
                {
                    double at = n * 2 * Math.PI;
                    if (at == a0) continue;
                    times.Add(Times[k - 1] + (Times[k] - Times[k - 1]) * (at - a0) / (a1 - a0));
                }
            }
        }
        times.Sort();
        return times;
    }

    private static Point3d Flat(Point3d v, Point3d axis) => Vec.Sub(v, Vec.Scale(axis, Vec.Dot(v, axis)));
}

/// <summary>Corre los estudios de movimiento (ronda C4.3).</summary>
public static class MotionRunner
{
    private static readonly CultureInfo Es = SpanishNumbers.Culture;

    /// <summary>Los pasos por segundo (Hz) que simula el sensor <paramref name="reference"/> del circuito: su estímulo por <c>hzPerUnit</c>; null si no es un sensor de pulsos.</summary>
    public static double? SensorHz(Circuit.Circuit circuit, ComponentCatalog catalog, string reference)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(catalog);
        if (circuit.Components.FirstOrDefault(c => c.Reference == reference) is not { } c || catalog.Find(c.DefinitionId) is not { Electrical.Sensor: not null } def) return null;
        if (!def.Electrical.Sensor.Kind.StartsWith("hall", StringComparison.Ordinal)) return null;
        return SensorModels.Stimulus(def, c) * def.Electrical.Param("hzPerUnit", 1);
    }

    /// <summary>
    /// Corre el estudio: cada paso parte del anterior; <paramref name="sensorHz"/> da los Hz de un sensor del circuito (la app lee la
    /// simulación en vivo) y <paramref name="collides"/>, si se da, dice qué choca en un paso (null si nada) con los marcos del paso y las piezas que se han movido;
    /// <paramref name="progress"/> recibe cada paso terminado y <paramref name="cancel"/> lo para entre pasos.
    /// </summary>
    public static MotionResult Run(MechanicsModel model, MotionStudy study, Func<string, double?>? sensorHz = null,
        Func<IReadOnlyDictionary<string, Rigid>, IReadOnlySet<string>, string?>? collides = null, IProgress<int>? progress = null, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(study);
        var result = new MotionResult();
        // Velocidad de cada motor por segundo (rad/s o mm/s).
        var rates = new List<(Motor Motor, double Rate)>();
        foreach (var motor in study.Motors)
        {
            double speed = motor.Speed;
            string source = motor.Kind == MotorKind.Rotary ? string.Create(Es, $"{speed:0.#} rpm fijas") : string.Create(Es, $"{speed:0.#} mm/s fijos");
            if (motor.Sensor is { } sensor)
            {
                if (sensorHz?.Invoke(sensor) is { } hz && motor.Kind == MotorKind.Rotary)
                {
                    speed = 60 * hz / Math.Max(motor.PulsesPerTurn, 1e-9);
                    source = string.Create(Es, $"{sensor}: {hz:0.0##} Hz / {motor.PulsesPerTurn:0.##} por vuelta → {speed:0} rpm");
                }
                else source = string.Create(Es, $"{sensor} no está en el circuito o no simula pulsos: {speed:0.#} rpm fijas");
            }
            result.Speeds[motor.Id] = (speed, source);
            rates.Add((motor, motor.Kind == MotorKind.Rotary ? speed * 2 * Math.PI / 60 : speed));
        }

        var frames = model.Parts.DistinctBy(p => p.Id).ToDictionary(p => p.Id, p => Rigid.FromPose(p.Pose), StringComparer.Ordinal);
        // Un archivo escrito a mano puede traer un motor o una gráfica sobre una pieza que ya no está: se dice, no se lanza.
        if (study.Motors.FirstOrDefault(m => !frames.ContainsKey(m.Axis.PartId)) is { } orphan)
        {
            result.Converged = false;
            result.FailedStep = 0;
            result.Message = $"El motor {orphan.Id} va en la pieza {orphan.Axis.PartId}, que ya no está en el ensamble.";
            return result;
        }
        if (study.Plot is { } p0 && (!frames.ContainsKey(p0.A.PartId) || p0.B is { } pb && !frames.ContainsKey(pb.PartId)))
            study = study with { Plot = null };
        int steps = Math.Max(1, study.Steps);
        double dt = study.Duration / steps;
        // La pieza que más gira (por la razón de un tren, o movida por una cremallera o un husillo) no pasa de 30° por paso de resolución.
        int sub = AssemblySolver.Substeps(model, rates.Select(r => (r.Rate * dt, r.Motor.Kind == MotorKind.Linear)));
        double turned = 0;
        result.PlotUnit = study.Plot?.Kind switch { PlotKind.Distance => "mm", null => "", _ => "°" };
        Record(0);
        for (int k = 1; k <= steps; k++)
        {
            cancel.ThrowIfCancellationRequested();
            for (int s = 0; s < sub; s++)
            {
                var drives = rates.Select(r => new AssemblyDrive(r.Motor.Axis, r.Rate * dt / sub, r.Motor.Kind == MotorKind.Linear)).ToList();
                var solved = AssemblySolver.Solve(model, new AssemblySolveOptions { Start = frames, Drives = drives, Analyze = false });
                if (!solved.Converged)
                {
                    result.Converged = false;
                    result.FailedStep = k;
                    result.Message = string.Create(Es, $"El mecanismo no puede seguir en t = {k * dt * 1000:0.##} ms: las relaciones no se cumplen a la vez (¿un límite o una pieza que lo frena?).");
                    return result;
                }
                if (study.Plot is { Kind: PlotKind.Turn } plot) turned += AssemblySolver.Turn(plot.A, frames[plot.A.PartId], solved.Frames[plot.A.PartId]);
                foreach (var p in solved.Moved) result.Moving.Add(p);
                frames = new Dictionary<string, Rigid>(solved.Frames, StringComparer.Ordinal);
            }
            Record(k);
            progress?.Report(k);
            if (result.FirstCollision is null && collides?.Invoke(frames, result.Moving) is { } what)
            {
                result.FirstCollision = k;
                result.Collision = what;
            }
        }
        return result;

        void Record(int k)
        {
            result.Times.Add(k * dt);
            result.Frames.Add(frames);
            if (study.Plot is { } plot) result.Plot.Add(Measure(plot, frames, turned));
        }
    }

    private static double Measure(MotionPlot plot, Dictionary<string, Rigid> frames, double turned)
    {
        if (plot.Kind == PlotKind.Turn) return turned * 180 / Math.PI;
        if (plot.B is null || !frames.TryGetValue(plot.A.PartId, out var wa) || !frames.TryGetValue(plot.B.PartId, out var wb)) return double.NaN;
        var (oa, da) = AssemblySolver.Eqs.Geometry(plot.A, wa);
        var (ob, db) = AssemblySolver.Eqs.Geometry(plot.B, wb);
        if (plot.Kind == PlotKind.Angle) return Math.Atan2(Vec.Length(Vec.Cross(da, db)), Vec.Dot(da, db)) * 180 / Math.PI;
        if (plot.A.Kind == MateGeometry.Plane) return Vec.Dot(Vec.Sub(ob, oa), da);
        if (plot.B.Kind == MateGeometry.Plane) return Vec.Dot(Vec.Sub(oa, ob), db);
        if (plot.A.Kind == MateGeometry.Axis) return Vec.Length(Vec.Cross(Vec.Sub(ob, oa), da));
        if (plot.B.Kind == MateGeometry.Axis) return Vec.Length(Vec.Cross(Vec.Sub(oa, ob), db));
        return Vec.Distance(oa, ob);
    }
}

/// <summary>Las relaciones que propone cada unión de fabricación (diseno-cad.md §4.6): el eje de un comercial o de un perfil es su Y propio.</summary>
public static class MateProposals
{
    /// <summary>
    /// Ranura, pegado, remache impreso y tornillo apretado dejan B rígida respecto a A (bloqueo); un rodamiento, concéntrica en su
    /// eje y coincidente en su asiento (gira, 1 grado). Las uniones dentro de un mismo subensamblaje rígido y las ya propuestas no dan nada.
    /// </summary>
    public static List<Mate> FromJoints(MechanicsModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var parts = model.Parts.DistinctBy(p => p.Id).ToDictionary(p => p.Id, StringComparer.Ordinal);
        var done = model.Mates.Where(m => m.JointId is not null).Select(m => m.JointId!).ToHashSet(StringComparer.Ordinal);
        var mates = new List<Mate>();
        int n = 1;
        string NewId()
        {
            while (model.Mates.Any(m => m.Id == "R" + n.ToString(CultureInfo.InvariantCulture)) || mates.Any(m => m.Id == "R" + n.ToString(CultureInfo.InvariantCulture))) n++;
            return "R" + n.ToString(CultureInfo.InvariantCulture);
        }
        foreach (var j in model.Joints)
        {
            if (done.Contains(j.Id) || j.Parts.Count < 2 || !parts.TryGetValue(j.Parts[0], out var a) || !parts.TryGetValue(j.Parts[1], out var b)) continue;
            if (AssemblySolver.BodyOf(model, a) == AssemblySolver.BodyOf(model, b)) continue;
            string name = j.Name.Length > 0 ? j.Name : j.Id;
            if (j.Kind == JointKind.Bearing)
            {
                // El rodamiento (A) en el eje (B): su asiento queda donde está ahora a lo largo del eje.
                var local = Rigid.FromPose(b.Pose).Inverse().Apply(Rigid.FromPose(a.Pose).T);
                var axisB = MateRef.AxisY(b.Id) with { Origin = new Point3d(0, local.Y, 0) };
                bool same = Vec.Dot(Rigid.FromPose(a.Pose).Rotate(new Point3d(0, 1, 0)), Rigid.FromPose(b.Pose).Rotate(new Point3d(0, 1, 0))) > 0;
                mates.Add(new Mate(NewId(), MateKind.Concentric, axisB, MateRef.AxisY(a.Id)) { Name = name + ": eje", JointId = j.Id });
                mates.Add(new Mate(NewId(), MateKind.Coincident, MateRef.PlaneY(b.Id, local.Y), MateRef.PlaneY(a.Id, 0, down: same)) { Name = name + ": asiento", JointId = j.Id });
            }
            else if (j.Kind != JointKind.Contact)
                mates.Add(new Mate(NewId(), MateKind.Lock, MateRef.AxisY(a.Id), MateRef.AxisY(b.Id)) { Name = name, JointId = j.Id });
        }
        return mates;
    }
}
