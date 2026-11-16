using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Mechanics;

/// <summary>
/// Un paso del explosionado (diseno-cad.md §4.5): las piezas de Parts se alejan Distance mm a lo largo de Direction (ensamble,
/// unitaria). Los pasos se suman en orden: una pieza que sale en dos pasos acaba en la suma de los dos desplazamientos.
/// </summary>
public sealed record ExplodeStep(string Id, IReadOnlyList<string> Parts, Point3d Direction, double Distance)
{
    public string Name { get; init; } = "";
    /// <summary>La unión o la relación de la que salió el paso automático (null si es a mano).</summary>
    public string? From { get; init; }
}

/// <summary>Línea de trayectoria de una pieza en el explosionado: su centro al empezar y tras cada paso que la mueve (mm, ensamble).</summary>
public sealed record ExplodeTrail(string PartId, IReadOnlyList<Point3d> Points);

/// <summary>
/// La vista explosionada (ronda C4.5) y su API para el plano de conjunto (M3.6):
/// <list type="bullet">
/// <item><see cref="Offsets"/>: el desplazamiento final de cada pieza (lo que dibuja el plano de conjunto);</item>
/// <item><see cref="Frames"/>: dónde va cada pieza en un instante de la animación (0 = armado, 1 = explosionado);</item>
/// <item><see cref="Trails"/>: las líneas de trayectoria, para dibujarlas a trazos;</item>
/// <item><see cref="Auto"/>: los pasos automáticos por el eje de cada unión (<c>Joints</c> de diseno-mecanica.md §2.2).</item>
/// </list>
/// Todo lee <c>Mechanics.Explode</c> y las Poses del ensamble (mm); no cambia el modelo.
/// </summary>
public static class ExplodedView
{
    /// <summary>El desplazamiento (mm, ensamble) de cada pieza tras los pasos 0..<paramref name="steps"/>−1 (todos, si null); las que no salen no están.</summary>
    public static Dictionary<string, Point3d> Offsets(MechanicsModel model, int? steps = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        var offsets = new Dictionary<string, Point3d>(StringComparer.Ordinal);
        foreach (var step in model.Explode.Take(steps ?? int.MaxValue))
        {
            var d = Vec.Scale(Vec.Normalize(step.Direction), step.Distance);
            foreach (var p in step.Parts) offsets[p] = Vec.Add(offsets.GetValueOrDefault(p), d);
        }
        return offsets;
    }

    /// <summary>
    /// Los marcos de las piezas en el instante <paramref name="t"/> de la animación (0 armado, 1 explosionado): los pasos van uno
    /// tras otro, cada uno en 1/N del tiempo y con arranque y frenada suaves. Parte de <paramref name="start"/> (o de las Poses).
    /// </summary>
    public static Dictionary<string, Rigid> Frames(MechanicsModel model, double t, IReadOnlyDictionary<string, Rigid>? start = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        var frames = model.Parts.DistinctBy(p => p.Id).ToDictionary(p => p.Id, p => start is not null && start.TryGetValue(p.Id, out var f) ? f : Rigid.FromPose(p.Pose), StringComparer.Ordinal);
        int n = model.Explode.Count;
        if (n == 0) return frames;
        double at = Math.Clamp(t, 0, 1) * n;
        var offsets = new Dictionary<string, Point3d>(StringComparer.Ordinal);
        for (int k = 0; k < n; k++)
        {
            double s = Math.Clamp(at - k, 0, 1);
            if (s <= 0) break;
            s = s * s * (3 - 2 * s);
            var step = model.Explode[k];
            var d = Vec.Scale(Vec.Normalize(step.Direction), step.Distance * s);
            foreach (var p in step.Parts) offsets[p] = Vec.Add(offsets.GetValueOrDefault(p), d);
        }
        foreach (var (p, d) in offsets)
            if (frames.TryGetValue(p, out var f)) frames[p] = f.Then(Rigid.Translation(d));
        return frames;
    }

    /// <summary>Las trayectorias de las piezas que se mueven, desde su centro (<paramref name="centers"/>, mm; si falta, su origen).</summary>
    public static List<ExplodeTrail> Trails(MechanicsModel model, IReadOnlyDictionary<string, Point3d>? centers = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        var points = new Dictionary<string, List<Point3d>>(StringComparer.Ordinal);
        var parts = model.Parts.DistinctBy(p => p.Id).ToDictionary(p => p.Id, StringComparer.Ordinal);
        foreach (var step in model.Explode)
        {
            var d = Vec.Scale(Vec.Normalize(step.Direction), step.Distance);
            foreach (var p in step.Parts.Where(parts.ContainsKey))
            {
                if (!points.TryGetValue(p, out var list))
                    points[p] = list = [centers is not null && centers.TryGetValue(p, out var c) ? c : Rigid.FromPose(parts[p].Pose).T];
                list.Add(Vec.Add(list[^1], d));
            }
        }
        return [.. points.Select(kv => new ExplodeTrail(kv.Key, kv.Value))];
    }

    /// <summary>
    /// Pasos automáticos: desde las piezas fijas, por las uniones (y las relaciones entre cuerpos) como un árbol; cada pieza sale de
    /// su padre por el eje de la unión (o, sin eje, de centro a centro) <paramref name="spacing"/> mm y se lleva lo que cuelga de
    /// ella. Lo que va en un subensamblaje rígido sin unión propia sale con la pieza de su grupo por la que se llegó. Los pasos van
    /// de lo más lejano a lo más cercano al suelo (se desmonta de fuera adentro). <paramref name="centers"/> da el centro de cada pieza.
    /// </summary>
    public static List<ExplodeStep> Auto(MechanicsModel model, IReadOnlyDictionary<string, Point3d> centers, double spacing = 30)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(centers);
        var parts = model.Parts.DistinctBy(p => p.Id).ToDictionary(p => p.Id, StringComparer.Ordinal);
        Point3d Center(string id) => centers.TryGetValue(id, out var c) ? c : Rigid.FromPose(parts[id].Pose).T;
        // Aristas por unión o relación: (vecina, eje o null, de dónde sale).
        var links = model.Parts.DistinctBy(p => p.Id).ToDictionary(p => p.Id, _ => new List<(string Other, Point3d? Axis, string From)>(), StringComparer.Ordinal);
        void Link(string a, string b, Point3d? axis, string from)
        {
            if (a == b || !links.TryGetValue(a, out var la) || !links.TryGetValue(b, out var lb)) return;
            la.Add((b, axis, from));
            lb.Add((a, axis, from));
        }
        foreach (var j in model.Joints)
        {
            Point3d? axis = j.Axis.Length > 1e-9 ? new Point3d(j.Axis.X, j.Axis.Y, j.Axis.Z) : null;
            // Una pestaña sale de su ranura por la normal de la lámina que lleva la ranura (Parts[0]): los muros suben de la base y el techo se levanta de sus frontones.
            if (axis is null && j.Kind == JointKind.Slot && parts.TryGetValue(j.Parts[0], out var slot) && slot.Kind == PartKind.Sheet)
                axis = Rigid.FromPose(slot.Pose).Rotate(new Point3d(0, 0, 1));
            for (int i = 1; i < j.Parts.Count; i++) Link(j.Parts[0], j.Parts[i], axis, j.Id);
        }
        foreach (var m in model.Mates.Where(m => m.B is not null && m.Kind != MateKind.Fixed && m.JointId is null))
            Link(m.A.PartId, m.B!.PartId, m.A.Kind == MateGeometry.Axis ? Rigid.FromPose(parts.GetValueOrDefault(m.A.PartId)?.Pose ?? default).Rotate(m.A.Direction) : null, m.Id);

        var groups = model.Parts.Where(p => p.Group.Length > 0 && !model.FlexibleGroups.Contains(p.Group)).GroupBy(p => p.Group).ToDictionary(g => g.Key, g => g.Select(p => p.Id).ToList(), StringComparer.Ordinal);
        var parent = new Dictionary<string, (string Parent, Point3d? Axis, string? From)>(StringComparer.Ordinal);
        var depth = new Dictionary<string, int>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        foreach (var m in model.Mates.Where(m => m.Kind == MateKind.Fixed && parts.ContainsKey(m.A.PartId)))
            if (depth.TryAdd(m.A.PartId, 0)) queue.Enqueue(m.A.PartId);
        if (depth.Count == 0 && model.Parts.Count > 0)
        {
            depth[model.Parts[0].Id] = 0;
            queue.Enqueue(model.Parts[0].Id);
        }
        while (true)
        {
            while (queue.Count > 0)
            {
                string q = queue.Dequeue();
                foreach (var (other, axis, from) in links[q])
                {
                    if (depth.ContainsKey(other)) continue;
                    depth[other] = depth[q] + 1;
                    parent[other] = (q, axis, from);
                    queue.Enqueue(other);
                }
            }
            // Lo que no se alcanzó por uniones y va en el grupo rígido de algo alcanzado sale con ello, sin paso propio.
            bool added = false;
            foreach (var (_, members) in groups)
            {
                if (members.FirstOrDefault(depth.ContainsKey) is not { } anchor) continue;
                foreach (var p in members.Where(p => !depth.ContainsKey(p)))
                {
                    depth[p] = depth[anchor];
                    parent[p] = (anchor, null, null);
                    queue.Enqueue(p);
                    added = true;
                }
            }
            if (!added) break;
        }

        var children = parent.GroupBy(kv => kv.Value.Parent).ToDictionary(g => g.Key, g => g.Select(kv => kv.Key).ToList(), StringComparer.Ordinal);
        List<string> Subtree(string root)
        {
            var list = new List<string> { root };
            for (int i = 0; i < list.Count; i++) list.AddRange(children.GetValueOrDefault(list[i]) ?? []);
            return list;
        }
        var steps = new List<ExplodeStep>();
        foreach (var (p, (q, axis, from)) in parent.Where(kv => kv.Value.From is not null).OrderByDescending(kv => depth[kv.Key]).ThenBy(kv => model.Parts.FindIndex(x => x.Id == kv.Key)))
        {
            var away = Vec.Sub(Center(p), Center(q));
            var dir = axis is { } a ? Vec.Normalize(a) : Vec.Normalize(away);
            if (Vec.Length(dir) < 1e-9) dir = new Point3d(0, 1, 0);
            // Hacia fuera del padre; si da igual (piezas planas una junto a otra), hacia arriba, nunca bajo la mesa.
            double side = Vec.Dot(dir, away);
            if (side < -0.05 * Vec.Length(away) || (Math.Abs(side) <= 0.05 * Vec.Length(away) && dir.Y < 0)) dir = Vec.Scale(dir, -1);
            steps.Add(new ExplodeStep("X" + (steps.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), Subtree(p), dir, spacing) { Name = parts[p].Name, From = from });
        }
        return steps;
    }

    /// <summary>
    /// Explosionado radial por grupos (la «explosión radial» de SolidWorks), para lo que ni los pasos del montaje ni <see cref="Auto"/>
    /// mueven porque no tiene uniones: cada grupo (<c>Group</c> de la pieza; una pieza sin grupo va sola) sale en bloque desde el grupo
    /// más grande, que se queda de base, por el eje del ensamble más cercano a la recta entre los dos centros (hacia arriba si coinciden), hasta que su caja no toca la
    /// de la base ni la de los grupos ya apartados y queda a <paramref name="spacing"/> mm de ellas. Los más cercanos a la base salen primero.
    /// <paramref name="boxes"/> da la caja de cada pieza (mm, ensamble); solo se mueve lo de <paramref name="parts"/>.
    /// </summary>
    public static List<ExplodeStep> Radial(MechanicsModel model, IReadOnlyDictionary<string, (Point3d Min, Point3d Max)> boxes, IReadOnlyCollection<string> parts, double spacing = 30)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(boxes);
        ArgumentNullException.ThrowIfNull(parts);
        var wanted = parts.Where(boxes.ContainsKey).ToHashSet(StringComparer.Ordinal);
        var groups = model.Parts.DistinctBy(p => p.Id).Where(p => wanted.Contains(p.Id))
            .GroupBy(p => p.Group.Length > 0 ? "g:" + p.Group : "p:" + p.Id, StringComparer.Ordinal)
            .Select(g => (Name: g.Key.StartsWith("g:", StringComparison.Ordinal) ? g.Key[2..] : g.First().Name, Ids: g.Select(p => p.Id).ToList(), Box: Union(g.Select(p => boxes[p.Id]))))
            .ToList();
        if (groups.Count < 2) return [];
        static double Volume((Point3d Min, Point3d Max) b) => Math.Max(b.Max.X - b.Min.X, 1e-3) * Math.Max(b.Max.Y - b.Min.Y, 1e-3) * Math.Max(b.Max.Z - b.Min.Z, 1e-3);
        static Point3d Mid((Point3d Min, Point3d Max) b) => Vec.Scale(Vec.Add(b.Min, b.Max), 0.5);
        var baseGroup = groups.MaxBy(g => Volume(g.Box));
        var placed = new List<(Point3d Min, Point3d Max)> { baseGroup.Box };
        var steps = new List<ExplodeStep>();
        foreach (var g in groups.Where(g => g.Ids[0] != baseGroup.Ids[0]).OrderBy(g => Vec.Length(Vec.Sub(Mid(g.Box), Mid(baseGroup.Box)))))
        {
            var away = Vec.Sub(Mid(g.Box), Mid(baseGroup.Box));
            // Por el eje del ensamble más cercano a esa recta (como un paso a mano), para que el plano se lea.
            var dir = Math.Abs(away.X) >= Math.Abs(away.Y) && Math.Abs(away.X) >= Math.Abs(away.Z) && Math.Abs(away.X) > 1e-6 ? new Point3d(Math.Sign(away.X), 0, 0)
                : Math.Abs(away.Z) > Math.Abs(away.Y) ? new Point3d(0, 0, Math.Sign(away.Z)) : new Point3d(0, away.Y < 0 ? -1 : 1, 0);
            // Por esa recta, en pasos de spacing/4 (como mucho 400), hasta quedar a spacing de todo lo ya colocado.
            double d = spacing;
            for (int i = 0; i < 400 && placed.Any(b => Overlap(Shift(g.Box, Vec.Scale(dir, d)), b, spacing)); i++) d += spacing / 4;
            placed.Add(Shift(g.Box, Vec.Scale(dir, d)));
            steps.Add(new ExplodeStep("R" + (steps.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), g.Ids, dir, d) { Name = g.Name });
        }
        return steps;
    }

    private static (Point3d Min, Point3d Max) Union(IEnumerable<(Point3d Min, Point3d Max)> boxes)
    {
        var (min, max) = (new Point3d(double.MaxValue, double.MaxValue, double.MaxValue), new Point3d(double.MinValue, double.MinValue, double.MinValue));
        foreach (var (a, b) in boxes)
            (min, max) = (new(Math.Min(min.X, a.X), Math.Min(min.Y, a.Y), Math.Min(min.Z, a.Z)), new(Math.Max(max.X, b.X), Math.Max(max.Y, b.Y), Math.Max(max.Z, b.Z)));
        return (min, max);
    }

    private static (Point3d Min, Point3d Max) Shift((Point3d Min, Point3d Max) b, Point3d d) => (Vec.Add(b.Min, d), Vec.Add(b.Max, d));

    private static bool Overlap((Point3d Min, Point3d Max) a, (Point3d Min, Point3d Max) b, double gap) =>
        a.Min.X < b.Max.X + gap && b.Min.X < a.Max.X + gap && a.Min.Y < b.Max.Y + gap && b.Min.Y < a.Max.Y + gap && a.Min.Z < b.Max.Z + gap && b.Min.Z < a.Max.Z + gap;

    /// <summary>El centro de la caja de cada pieza (mm, ensamble), de sus mallas: lo que <see cref="Auto"/> y <see cref="Trails"/> necesitan.</summary>
    public static Dictionary<string, Point3d> Centers(MechanicsModel model, CommercialLibrary commercials, Func<MechPart, Geometry.TriangleMesh?>? modeled = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        var centers = new Dictionary<string, Point3d>(StringComparer.Ordinal);
        foreach (var p in model.Parts)
        {
            Geometry.TriangleMesh? mesh;
            try
            {
                mesh = p.Kind == PartKind.Modeled ? modeled?.Invoke(p) : MechanicsMesh.Build(p, model, commercials);
            }
            catch (Exception ex) when (ex is KeyNotFoundException or ArgumentException or FormatException)
            {
                mesh = null;
            }
            var w = Rigid.FromPose(p.Pose);
            centers[p.Id] = mesh is null || mesh.Positions.Count == 0 ? w.T
                : w.Apply(new Point3d((mesh.Min.X + mesh.Max.X) * 500.0, (mesh.Min.Y + mesh.Max.Y) * 500.0, (mesh.Min.Z + mesh.Max.Z) * 500.0));
        }
        return centers;
    }
}
