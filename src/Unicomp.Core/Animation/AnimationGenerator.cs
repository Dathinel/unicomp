// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Rodaje.Core.Timing;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Nets;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Animation;

/// <summary>Lo que hizo una animación generada: cuántos objetos animó, cuánto dura, si pisó retoques del alumno y qué decir en la barra de estado.</summary>
public sealed record GenerationResult(int Targets, double Seconds, bool Overwrote, string Message);

/// <summary>
/// Las animaciones generadas (diseno-equipo-animacion-plataformas.md §4, ronda A2): el montaje paso a paso desde la guía, el explosionado y
/// el ensamblado desde el CAD, el giro alrededor y la toma de la simulación. Todas dejan claves normales que se retocan después y cada una
/// es un paso de deshacer (<see cref="Sync.CircuitViews.EditAnimation"/>). Generar otra vez la misma rehace sus claves y avisa si pisa retoques
/// (la huella de lo generado va en <see cref="GeneratedAnimation.Params"/>). Leen el montaje y nunca lo escriben (D-001).
/// </summary>
public static class AnimationGenerator
{
    /// <summary>Lo que dura cada paso de la guía y del explosionado si nadie dice otra cosa (§4.1).</summary>
    public const double DefaultStepSeconds = 1.5;
    /// <summary>Una vuelta del giro alrededor (§4.3).</summary>
    public const double DefaultTurnSeconds = 8;
    /// <summary>Desde cuánto más arriba (mm) cae una pieza en el montaje paso a paso.</summary>
    public const double DropMillimetres = 60;

    private const string TargetsParam = "targets", MarkersParam = "markers", CameraParam = "camera", HashParam = "hash", PreviousCameraParam = "previousCamera", BoundAtParam = "boundAt";
    // Separa los ids de las listas de Params: un id de pieza importada puede llevar comas.
    private const char ListSeparator = '\n';
    private static readonly Vec3 GuideView = Vec3.Normalize(new Vec3(0.35f, 0.9f, 1f));

    // --- 4.1 Montaje paso a paso ---

    /// <summary>
    /// El montaje paso a paso desde la guía (§4.1): por cada «Colocar», la pieza aparece y baja desde <see cref="DropMillimetres"/> mm hasta
    /// su sitio frenando; por cada «Conectar», el cable crece de un extremo al otro. Cada paso, un marcador con su texto («Paso 4: …») y la
    /// cámara «Guía» encuadra lo del paso. Los pasos que el montaje no tiene (la pieza no está, el cable no existe) se saltan y se cuentan.
    /// </summary>
    public static GenerationResult FromGuide(EditorSession session, Guide guide, double stepSeconds = DefaultStepSeconds)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(guide);
        if (!(stepSeconds >= 0.1)) stepSeconds = DefaultStepSeconds;
        var views = session.Views;
        var mapping = GuideRunner.Evaluate(guide, views.Circuit, views.Catalog, views.Layout).Mapping;
        string Mapped(string guideReference) => mapping.TryGetValue(guideReference, out var r) ? r : guideReference;
        // Un pin escrito con su alias en la guía («GPIO12») es el mismo que el cable guarda con su nombre de catálogo («G12»).
        var identity = new Circuit.PinIdentity(views.Circuit, views.Catalog);
        Terminal Canonical(Terminal t) => t.Pin is { } pin ? Terminal.Of(identity.Of(pin)) : t;
        Terminal End(string text)
        {
            var end = GuideStep.ParseEnd(text);
            return Canonical(end.Pin is { } pin ? Terminal.Of(pin with { Component = Mapped(pin.Component) }) : end);
        }

        var steps = new List<(int Index, string Text, string Target, bool Wire, Vec3 Seat, Vec3 Center, float Size)>();
        int skipped = 0;
        var used = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < guide.Steps.Count; i++)
        {
            var step = guide.Steps[i];
            if (step.Kind == GuideStepKind.Place && step.Reference is { } reference)
            {
                string r = Mapped(reference);
                var placement = views.Layout.PlacementOf(r);
                var component = views.Circuit.Components.Find(c => c.Reference == r);
                if (placement is null || component is not { Uid.Length: > 0 } || !used.Add(component.Uid)) { skipped++; continue; }
                var rest = placement.Position.ToNumerics();
                var box = views.Catalog.Find(component.DefinitionId) is { } definition ? AutoPlace3D.BoxOf(definition, placement) : null;
                var (center, size) = box is { } b ? ((b.Min.ToNumerics() + b.Max.ToNumerics()) / 2, (b.Max.ToNumerics() - b.Min.ToNumerics()).Length()) : (rest, 0.05f);
                steps.Add((i, step.Text, component.Uid, false, rest, center, size));
            }
            else if (step.Kind == GuideStepKind.Connect && step.From is { } from && step.To is { } to)
            {
                Terminal a = End(from), b = End(to);
                var wire = views.Layout.Wires.Find(w => !used.Contains(w.Id) && Canonical(w.A) is var wa && Canonical(w.B) is var wb && (wa == a && wb == b || wa == b && wb == a));
                if (wire is null || AutoPlace3D.Route(wire, views.Circuit, views.Layout, views.Catalog) is not { } route) { skipped++; continue; }
                used.Add(wire.Id);
                var points = route.Sample(16).Select(p => p.ToNumerics()).ToList();
                Vec3 min = points.Aggregate(Vec3.Min), max = points.Aggregate(Vec3.Max);
                steps.Add((i, step.Text, wire.Id, true, default, (min + max) / 2, (max - min).Length()));
            }
        }
        if (steps.Count == 0) return new GenerationResult(0, 0, false, "La guía no tiene pasos de colocar ni de conectar que estén en este montaje.");

        long dur = Time.FromSeconds(stepSeconds).Ticks;
        long total = dur * (steps.Count + 1);
        GenerationResult? result = null;
        session.Views.EditAnimation("generar el montaje desde la guía", model =>
        {
            bool overwrote = Forget(model, GeneratedKind.Assembly) | Clear(model, steps.Select(x => x.Target), GeneratedKind.Assembly);
            var camera = AnimationEdit.AddCamera(model, "Guía");
            var markers = new List<long>();
            Quaternion? last = null;
            for (int s = 0; s < steps.Count; s++)
            {
                var (index, text, target, wire, rest, center, size) = steps[s];
                long t = dur * s;
                if (wire)
                {
                    AnimationEdit.InsertKey(model, target, AnimProperties.Grow, 0, t, 0, KeyInterpolation.EaseInOut);
                    AnimationEdit.InsertKey(model, target, AnimProperties.Grow, 0, t + dur * 4 / 5, 1, KeyInterpolation.Bezier);
                }
                else
                {
                    if (t > 0) AnimationEdit.InsertKey(model, target, AnimProperties.Visible, 0, 0, 0, KeyInterpolation.Constant);
                    AnimationEdit.InsertKey(model, target, AnimProperties.Visible, 0, t, 1, KeyInterpolation.Constant);
                    var mm = rest * 1000f;
                    Location(model, target, t, mm + new Vec3(0, (float)DropMillimetres, 0), KeyInterpolation.EaseOut);
                    Location(model, target, t + dur * 7 / 10, mm, KeyInterpolation.Bezier);
                }
                // La cámara llega en el primer tercio del paso y se queda hasta el siguiente.
                float distance = Math.Max(0.12f, Math.Max(size, 0.04f) * 1.3f / (2 * MathF.Tan(ViewPoint.FovOf(camera.Lens) / 2)));
                var eye = center + GuideView * distance;
                var turn = new ViewPoint(eye, center, ViewPoint.FovOf(camera.Lens)).Orientation();
                last = Camera(model, camera.Id, t + dur / 3, eye * 1000f, turn, last);
                last = Camera(model, camera.Id, t + dur, eye * 1000f, turn, last);
                string name = $"Paso {(index + 1).ToString(CultureInfo.InvariantCulture)}: {text}";
                if (NewMarker(model, t, name.Length > 120 ? name[..119] + "…" : name)) markers.Add(t);
            }
            if (Bind(model, 0, camera.Id)) markers.Add(0);
            model.Range = new TimeRange(0, Math.Max(total, model.Range.End));
            Remember(model, GeneratedKind.Assembly, [.. steps.Select(x => x.Target), camera.Id], markers, camera.Id, new() { ["guide"] = guide.Title, ["stepSeconds"] = Invariant(stepSeconds) });
            double seconds = (double)total / Time.TicksPerSecond;
            result = new GenerationResult(steps.Count, seconds, overwrote,
                $"Montaje paso a paso: {steps.Count} pasos en {seconds:0.#} s{(skipped > 0 ? $" ({skipped} pasos de la guía no están en este montaje)" : "")}{(overwrote ? "; se rehízo encima de retoques tuyos (Ctrl+Z los devuelve)" : "")}.");
        });
        return result!;
    }

    // --- 4.2 Explosionado y ensamblado ---

    /// <summary>
    /// El explosionado del CAD (§4.2) como claves de ubicación de las piezas de Mecánica: los pasos van uno tras otro, cada uno en
    /// <paramref name="stepSeconds"/>, con arranque y frenada suaves. <paramref name="assemble"/>: el ensamblado, el mismo movimiento al revés
    /// (empieza explosionado y los pasos se deshacen en orden inverso). <paramref name="steps"/> son los guardados o los automáticos de C4
    /// (<see cref="ExplodedView.Auto"/>), sin escribirlos en el montaje.
    /// </summary>
    public static GenerationResult Explode(EditorSession session, IReadOnlyList<ExplodeStep> steps, bool assemble = false, double stepSeconds = DefaultStepSeconds)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(steps);
        if (!(stepSeconds >= 0.1)) stepSeconds = DefaultStepSeconds;
        var parts = session.Views.Assembly.Mechanics.Parts.DistinctBy(p => p.Id).ToDictionary(p => p.Id, StringComparer.Ordinal);
        var moving = steps.Where(s => s.Parts.Any(parts.ContainsKey) && Vec.Length(s.Direction) > 1e-9).ToList();
        if (moving.Count == 0) return new GenerationResult(0, 0, false, "No hay pasos de explosionado: añádelos en Mecánica o usa el explosionado automático (necesita relaciones o uniones).");
        long dur = Time.FromSeconds(stepSeconds).Ticks;
        long total = dur * moving.Count;
        long At(long t) => assemble ? total - t : t;
        var kind = GeneratedKind.Explode;
        GenerationResult? result = null;
        session.Views.EditAnimation(assemble ? "generar el ensamblado" : "generar el explosionado", model =>
        {
            bool overwrote = Forget(model, kind) | Clear(model, moving.SelectMany(x => x.Parts).Where(parts.ContainsKey), kind);
            var offsets = new Dictionary<string, Point3d>(StringComparer.Ordinal);
            var markers = new List<long>();
            for (int k = 0; k < moving.Count; k++)
            {
                var step = moving[k];
                var d = Vec.Scale(Vec.Normalize(step.Direction), step.Distance);
                foreach (var id in step.Parts.Where(parts.ContainsKey).Distinct(StringComparer.Ordinal))
                {
                    var p = parts[id].Pose.Position;
                    var before = offsets.GetValueOrDefault(id);
                    var after = Vec.Add(before, d);
                    Location(model, id, At(dur * k), new Vec3(p.X + (float)before.X, p.Y + (float)before.Y, p.Z + (float)before.Z), KeyInterpolation.Bezier);
                    Location(model, id, At(dur * (k + 1)), new Vec3(p.X + (float)after.X, p.Y + (float)after.Y, p.Z + (float)after.Z), KeyInterpolation.Bezier);
                    offsets[id] = after;
                }
                long marker = assemble ? total - dur * (k + 1) : dur * k;
                string name = string.IsNullOrWhiteSpace(step.Name) ? step.Id : step.Name;
                if (NewMarker(model, marker, (assemble ? "Ensamblar " : "Separar ") + name)) markers.Add(marker);
            }
            model.Range = new TimeRange(0, Math.Max(total + Time.TicksPerSecond / 2, model.Range.End));
            Remember(model, kind, [.. offsets.Keys], markers, null, new() { ["mode"] = assemble ? "assemble" : "explode", ["steps"] = moving.Count.ToString(CultureInfo.InvariantCulture), ["stepSeconds"] = Invariant(stepSeconds) });
            double seconds = (double)total / Time.TicksPerSecond;
            result = new GenerationResult(offsets.Count, seconds, overwrote,
                $"{(assemble ? "Ensamblado" : "Explosionado")}: {moving.Count} pasos, {offsets.Count} piezas en {seconds:0.#} s{(overwrote ? "; se rehízo encima de retoques tuyos (Ctrl+Z los devuelve)" : "")}.");
        });
        return result!;
    }

    // --- 4.3 Giro alrededor ---

    /// <summary>
    /// El giro alrededor (§4.3): la cámara «Giro» da una vuelta en <paramref name="seconds"/> alrededor del centro de <paramref name="bounds"/>
    /// (metros), un poco desde arriba y a la distancia que la encuadra entera, en ciclo (la animación puede durar lo que quiera). Liga la cámara
    /// al principio de la animación.
    /// </summary>
    public static GenerationResult Turntable(EditorSession session, Geometry.Aabb bounds, double seconds = DefaultTurnSeconds)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!(seconds >= 1)) seconds = DefaultTurnSeconds;
        Vec3 min = bounds.Min.ToNumerics(), max = bounds.Max.ToNumerics();
        if (!(min.X <= max.X && min.Y <= max.Y && min.Z <= max.Z) || !float.IsFinite(min.X + max.X + min.Y + max.Y + min.Z + max.Z)) (min, max) = (new Vec3(-0.1f, 0, -0.1f), new Vec3(0.1f, 0.05f, 0.1f));
        var center = (min + max) / 2;
        float radius = Math.Max(0.02f, (max - min).Length() / 2);
        const int Keys = 12;
        const float Elevation = 25 * MathF.PI / 180;
        long turn = Time.FromSeconds(seconds).Ticks;
        GenerationResult? result = null;
        session.Views.EditAnimation("generar el giro alrededor", model =>
        {
            bool overwrote = Forget(model, GeneratedKind.Turntable);
            bool alone = model.Actions.Count == 0;
            var camera = AnimationEdit.AddCamera(model, "Giro");
            // La ubicación en Bézier automática sigue el círculo a ritmo casi constante; el giro, lineal, a ritmo constante: siempre mira al centro.
            float distance = radius / MathF.Sin(ViewPoint.FovOf(camera.Lens) / 2) * 1.05f;
            Quaternion? last = null;
            for (int i = 0; i <= Keys; i++)
            {
                float angle = 2 * MathF.PI * i / Keys;
                var eye = center + distance * new Vec3(MathF.Cos(Elevation) * MathF.Sin(angle), MathF.Sin(Elevation), MathF.Cos(Elevation) * MathF.Cos(angle));
                last = Camera(model, camera.Id, turn * i / Keys, eye * 1000f, new ViewPoint(eye, center, ViewPoint.FovOf(camera.Lens)).Orientation(), last, KeyInterpolation.Bezier, KeyInterpolation.Linear);
            }
            foreach (var channel in AnimationEdit.ActionOf(model, camera.Id)!.Channels)
            {
                channel.Extrapolation = Extrapolation.Cycle;
                FCurveEvaluator.RecalculateHandles(channel, model.FrameRate);
            }
            if (alone) model.Range = new TimeRange(0, turn);
            long start = model.Range.Start;
            // Si el marcador del inicio ya tenía cámara (la del alumno), se apunta para devolvérsela al rehacer o al quitar el giro.
            string? before = model.Markers.Find(m => m.Time == start)?.CameraId;
            var markers = Bind(model, start, camera.Id, force: true) ? new[] { start } : Array.Empty<long>();
            var extra = new Dictionary<string, string> { ["seconds"] = Invariant(seconds) };
            if (before is not null && before != camera.Id)
            {
                extra[PreviousCameraParam] = before;
                extra[BoundAtParam] = start.ToString(CultureInfo.InvariantCulture);
            }
            Remember(model, GeneratedKind.Turntable, [camera.Id], markers, camera.Id, extra);
            result = new GenerationResult(1, seconds, overwrote, $"Giro alrededor: la cámara «Giro» da una vuelta cada {seconds:0.#} s (Num 0 mira por ella){(overwrote ? "; se rehízo encima de retoques tuyos (Ctrl+Z los devuelve)" : "")}.");
        });
        return result!;
    }

    // --- 4.4 La toma ---

    /// <summary>La carpeta del proyecto donde van las tomas (<c>anim/&lt;id&gt;.bin</c>).</summary>
    public const string TakeFolder = Serialization.UnicompFile.AnimFolder;

    /// <summary>
    /// Guarda la toma grabada en el montaje (§4.4) como una pista que empieza en <paramref name="at"/> (ticks): sus bytes van a los archivos del
    /// proyecto y la animación lleva la entrada <see cref="GeneratedKind.SimulationTake"/> con su archivo, su inicio y su duración. Deshacer
    /// quita la pista. Devuelve el id, o null si la toma ya no encaja con el circuito del montaje (se editó o se abrió otro mientras grababa):
    /// una pista que nunca se podría reproducir no se guarda.
    /// </summary>
    public static string? AddTake(EditorSession session, SimulationTake take, long at)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(take);
        if (take.Count == 0) throw new ArgumentException("La toma está vacía.", nameof(take));
        if (take.SnapshotAt(0, session.Views.Circuit, session.Views.Catalog) is null) return null;
        var files = session.Views.Assembly.Mechanics.Files;
        string id = "toma1";
        for (int n = 2; files.ContainsKey(TakeFolder + id + ".bin") || session.Views.Assembly.Animation?.Generated.Exists(g => g.Id == id) == true; n++) id = "toma" + n.ToString(CultureInfo.InvariantCulture);
        string file = TakeFolder + id + ".bin";
        files[file] = take.Write();
        long length = Time.FromSeconds(take.Duration).Ticks;
        session.Views.EditAnimation("grabar la toma", model =>
        {
            model.Generated.Add(new GeneratedAnimation
            {
                Id = id,
                Kind = GeneratedKind.SimulationTake,
                Baked = false,
                Params = new()
                {
                    ["file"] = file,
                    ["at"] = at.ToString(CultureInfo.InvariantCulture),
                    ["seconds"] = Invariant(take.Duration),
                    ["speed"] = Invariant(take.Speed),
                },
            });
            NewMarker(model, at, $"Toma {id[4..]}");
            if (at + length > model.Range.End) model.Range = new TimeRange(model.Range.Start, at + length + 1);
        });
        return id;
    }

    /// <summary>La pista de toma que cubre ese tick (la última que empieza en o antes de él y no ha acabado), con su toma leída, y los segundos dentro de ella; null si ninguna.</summary>
    public static (GeneratedAnimation Entry, SimulationTake Take, double Seconds)? TakeAt(EditorSession session, long ticks, Func<string, SimulationTake?> load)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(load);
        if (session.Views.Assembly.Animation is not { } model) return null;
        foreach (var g in model.Generated.Where(g => g.Kind == GeneratedKind.SimulationTake).Reverse())
        {
            if (!g.Params.TryGetValue("at", out var a) || !long.TryParse(a, NumberStyles.Integer, CultureInfo.InvariantCulture, out long at) || ticks < at) continue;
            if (!g.Params.TryGetValue("file", out var file) || load(file) is not { } take) continue;
            double seconds = (double)(ticks - at) / Time.TicksPerSecond;
            if (seconds > take.Duration + take.Interval) continue;
            return (g, take, seconds);
        }
        return null;
    }

    /// <summary>
    /// Si en ese tick hay una pista de toma que no se puede enseñar, por qué («falta su archivo», «está dañada», «el circuito cambió»); null si no
    /// hay ninguna o se ve bien. Así una pista muerta no calla.
    /// </summary>
    public static string? TakeProblemAt(EditorSession session, long ticks, Func<string, SimulationTake?> load)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(load);
        if (session.Views.Assembly.Animation is not { } model) return null;
        foreach (var g in model.Generated.Where(g => g.Kind == GeneratedKind.SimulationTake).Reverse())
        {
            if (!long.TryParse(g.Params.GetValueOrDefault("at"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long at) || ticks < at) continue;
            double declared = double.TryParse(g.Params.GetValueOrDefault("seconds"), NumberStyles.Float, CultureInfo.InvariantCulture, out double s) ? s : 0;
            if ((double)(ticks - at) / Time.TicksPerSecond > declared + SimulationTake.DefaultInterval) continue;
            string file = g.Params.GetValueOrDefault("file") ?? "";
            if (!session.Views.Assembly.Mechanics.Files.ContainsKey(file)) return $"La toma «{g.Id}» no se ve: falta su archivo {file} en el proyecto.";
            if (load(file) is not { } take) return $"La toma «{g.Id}» no se ve: su archivo {file} está dañado.";
            return take.SnapshotAt(0, session.Views.Circuit, session.Views.Catalog) is null ? $"La toma «{g.Id}» no se ve: el circuito cambió desde que se grabó." : null;
        }
        return null;
    }

    /// <summary>Lee una toma de los archivos del proyecto (null si falta o está dañada).</summary>
    public static SimulationTake? LoadTake(EditorSession session, string file)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!session.Views.Assembly.Mechanics.Files.TryGetValue(file, out var data)) return null;
        try
        {
            return SimulationTake.Read(data);
        }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            return null;
        }
    }

    // --- Común ---

    private static string Invariant(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static void Location(AnimationModel model, string target, long at, Vec3 mm, KeyInterpolation interp)
    {
        AnimationEdit.InsertKey(model, target, AnimProperties.Location, 0, at, mm.X, interp);
        AnimationEdit.InsertKey(model, target, AnimProperties.Location, 1, at, mm.Y, interp);
        AnimationEdit.InsertKey(model, target, AnimProperties.Location, 2, at, mm.Z, interp);
    }

    /// <summary>Clave de ubicación (mm) y giro de una cámara; el cuaternión, en el hemisferio del anterior (el slerp va por el camino corto).</summary>
    private static Quaternion Camera(AnimationModel model, string camera, long at, Vec3 mm, Quaternion turn, Quaternion? previous, KeyInterpolation interp = KeyInterpolation.EaseInOut, KeyInterpolation? turning = null)
    {
        if (previous is { } p && Quaternion.Dot(p, turn) < 0) turn = -turn;
        Location(model, camera, at, mm, interp);
        AnimationEdit.InsertKey(model, camera, AnimProperties.Rotation, 0, at, turn.W, turning ?? interp);
        AnimationEdit.InsertKey(model, camera, AnimProperties.Rotation, 1, at, turn.X, turning ?? interp);
        AnimationEdit.InsertKey(model, camera, AnimProperties.Rotation, 2, at, turn.Y, turning ?? interp);
        AnimationEdit.InsertKey(model, camera, AnimProperties.Rotation, 3, at, turn.Z, turning ?? interp);
        return turn;
    }

    /// <summary>
    /// Quita lo que dejó la generación anterior de ese tipo (sus acciones, su cámara y sus marcadores) para rehacerla. Devuelve si el alumno
    /// lo había retocado (la huella de sus acciones ya no es la que se guardó al generarla).
    /// </summary>
    private static bool Forget(AnimationModel model, GeneratedKind kind)
    {
        var old = model.Generated.Find(g => g.Kind == kind);
        if (old is null) return false;
        var targets = Split(old.Params.GetValueOrDefault(TargetsParam));
        string? camera = old.Params.GetValueOrDefault(CameraParam) is { Length: > 0 } c ? c : null;
        bool touched = old.Params.GetValueOrDefault(HashParam) != Fingerprint(model, targets, kind, camera);
        if (camera is not null) AnimationEdit.RemoveCamera(model, camera);
        Clear(model, targets, kind);
        foreach (var t in Split(old.Params.GetValueOrDefault(MarkersParam)))
            if (long.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out long time)) AnimationEdit.RemoveMarker(model, time);
        // La cámara que el marcador tenía antes del giro vuelve a mandar ahí.
        if (old.Params.GetValueOrDefault(PreviousCameraParam) is { } previous && model.Cameras.Exists(x => x.Id == previous)
            && long.TryParse(old.Params.GetValueOrDefault(BoundAtParam), NumberStyles.Integer, CultureInfo.InvariantCulture, out long at)
            && model.Markers.Find(m => m.Time == at) is { CameraId: null })
            AnimationEdit.BindCamera(model, at, previous);
        model.Generated.Remove(old);
        return touched;
    }

    private static void Remember(AnimationModel model, GeneratedKind kind, IReadOnlyCollection<string> targets, IEnumerable<long> markers, string? camera, Dictionary<string, string> extra)
    {
        var set = targets.ToHashSet(StringComparer.Ordinal);
        extra[TargetsParam] = string.Join(ListSeparator, targets);
        extra[MarkersParam] = string.Join(ListSeparator, markers.Select(m => m.ToString(CultureInfo.InvariantCulture)));
        if (camera is not null) extra[CameraParam] = camera;
        extra[HashParam] = Fingerprint(model, set, kind, camera);
        string id = "gen1";
        for (int n = 2; model.Generated.Exists(g => g.Id == id); n++) id = "gen" + n.ToString(CultureInfo.InvariantCulture);
        model.Generated.Add(new GeneratedAnimation { Id = id, Kind = kind, Params = extra, Baked = true });
    }

    /// <summary>Lo que cada generada escribe (y rehace): el resto de canales de esos objetos es del alumno y no se toca.</summary>
    private static string[] Owned(GeneratedKind kind) => kind switch
    {
        GeneratedKind.Assembly => [AnimProperties.Location, AnimProperties.Visible, AnimProperties.Grow],
        GeneratedKind.Explode => [AnimProperties.Location],
        _ => [AnimProperties.Location, AnimProperties.Rotation],
    };

    /// <summary>Quita de esos objetos los canales que escribe la generada; devuelve si había alguno (se pisan claves que ya estaban).</summary>
    private static bool Clear(AnimationModel model, IEnumerable<string> targets, GeneratedKind kind)
    {
        var owned = Owned(kind);
        var set = targets.ToHashSet(StringComparer.Ordinal);
        int removed = 0;
        foreach (var action in model.Actions.Where(a => set.Contains(a.Target))) removed += action.Channels.RemoveAll(c => owned.Contains(c.Property));
        model.Actions.RemoveAll(a => set.Contains(a.Target) && a.Channels.Count == 0);
        return removed > 0;
    }

    /// <summary>Un marcador nuevo en ese tick; si ya hay uno (del alumno o de otra generada), se respeta y no se cuenta como suyo.</summary>
    private static bool NewMarker(AnimationModel model, long time, string name)
    {
        if (model.Markers.Exists(m => m.Time == time)) return false;
        AnimationEdit.AddMarker(model, time, name);
        return true;
    }

    /// <summary>Liga la cámara en ese tick si el marcador de ahí no tiene ya otra (o con <paramref name="force"/>); devuelve si creó el marcador.</summary>
    private static bool Bind(AnimationModel model, long time, string camera, bool force = false)
    {
        var existing = model.Markers.Find(m => m.Time == time);
        if (existing is { CameraId: not null } && !force && model.Cameras.Exists(c => c.Id == existing.CameraId)) return false;
        AnimationEdit.BindCamera(model, time, camera);
        return existing is null;
    }

    private static HashSet<string> Split(string? list) => (list ?? "").Split(ListSeparator, StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);

    /// <summary>Huella estable (entre sesiones) de las claves de esos objetos: tiempo, valor, interpolación y manejadores. De la cámara generada, todos sus canales (el giro también).</summary>
    private static string Fingerprint(AnimationModel model, HashSet<string> targets, GeneratedKind kind, string? camera)
    {
        var owned = Owned(kind);
        var text = new StringBuilder();
        foreach (var action in model.Actions.Where(a => targets.Contains(a.Target)).OrderBy(a => a.Target, StringComparer.Ordinal))
            foreach (var channel in action.Channels.Where(c => owned.Contains(c.Property) || action.Target == camera).OrderBy(c => c.Property, StringComparer.Ordinal).ThenBy(c => c.Index))
            {
                text.Append(action.Target).Append('|').Append(channel.Property).Append('|').Append(channel.Index).Append('|').Append(channel.Extrapolation).Append(';');
                foreach (var k in channel.Keys)
                    text.Append(k.Time).Append(':').Append(Invariant(k.Value)).Append(':').Append(k.Interp).Append(':').Append(k.HandleTypeL).Append(':').Append(k.HandleTypeR)
                        .Append(':').Append(Invariant(k.HandleL.Time)).Append(':').Append(Invariant(k.HandleL.Value)).Append(':').Append(Invariant(k.HandleR.Time)).Append(':').Append(Invariant(k.HandleR.Value)).Append(';');
            }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..16];
    }
}
