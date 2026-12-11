// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Collab;

public enum ChangeKind { Added, Removed, Changed }

/// <summary>Un cambio entre dos versiones: su sección («Circuito», «3D»…), qué pasó y a qué objeto va «Ir» o «Restaurar».</summary>
public sealed record ProjectChange(string Section, ChangeKind Kind, string Text, CommentAnchor? Anchor = null);

/// <summary>Una línea de la diferencia de un archivo de código: ' ' igual, '-' solo antes, '+' solo después.</summary>
public readonly record struct DiffLine(char Kind, string Text);

/// <summary>
/// Comparador semántico (§8.3, <c>Unicomp.Core.Collab.Diff</c>): dos montajes por <c>Uid</c> y por sección, con el texto de cada
/// cambio en el idioma del dominio («R3: valor 10k → 4,7k», «Caja › Redondeo 1: radius 2 → 3»). Las redes se recalculan y se
/// comparan como particiones (se unen o se parten), no en bruto. Un componente nuevo no lista además su sitio en el 3D ni su
/// símbolo; un cable del 3D nacido de un cable lógico nuevo tampoco: cada cosa se cuenta una vez.
/// </summary>
public static class ProjectDiff
{
    public const string CircuitSection = "Circuito", ThreeD = "3D", SchematicSection = "Esquema", MechanicsSection = "Mecánica", Cad = "CAD", CodeSection = "Código", AnimationSection = "Animación", ProjectSection = "Proyecto";

    private static readonly (string Key, string Name)[] MechanicsLists =
    [
        ("mates", "relación"), ("joints", "unión"), ("loads", "carga"), ("checks", "comprobación"), ("explode", "paso del explosionado"),
        ("motionStudies", "estudio de movimiento"), ("femStudies", "estudio de esfuerzos"),
    ];

    public static List<ProjectChange> Compare(ProjectSnapshot before, ProjectSnapshot after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var a = Node(before.Assembly);
        var b = Node(after.Assembly);
        // Renombrar una pieza reescribe las referencias de la mecánica (cuerpos, cargas, dispositivos, sensores): por Uid no cambian.
        a["mechanics"] = Uids(a["mechanics"], before.Assembly, MechanicsReferences);
        b["mechanics"] = Uids(b["mechanics"], after.Assembly, MechanicsReferences);
        var changes = new List<ProjectChange>();
        var common = CircuitChanges(before.Assembly, after.Assembly, a, b, changes, out var addedWires, out var removedWires);
        LayoutChanges(before.Assembly, after.Assembly, a, b, common, addedWires, removedWires, changes);
        SchematicChanges(before.Assembly, after.Assembly, common, changes);
        MechanicsChanges(a["mechanics"] as JsonObject, b["mechanics"] as JsonObject, changes);
        MeshChanges(before.Assembly, after.Assembly, changes);
        AnimationChanges(before.Assembly, after.Assembly, a["animation"] as JsonObject, b["animation"] as JsonObject, changes);
        CodeChanges(before.Code, after.Code, changes);
        if (before.Assembly.Circuit.Name != after.Assembly.Circuit.Name)
            changes.Add(new(ProjectSection, ChangeKind.Changed, $"El montaje se llama ahora «{after.Assembly.Circuit.Name}» (antes «{before.Assembly.Circuit.Name}»)", CommentAnchor.Project));
        var info = ChangedKeys(Pick(a, "student", "subject", "notes", "reportDate"), Pick(b, "student", "subject", "notes", "reportDate"));
        if (info.Count > 0) changes.Add(new(ProjectSection, ChangeKind.Changed, $"Cambian los datos del proyecto ({string.Join(", ", info)})", CommentAnchor.Project));
        int measured = before.Assembly.Measurements.Count, measuredNow = after.Assembly.Measurements.Count;
        if (!JsonNode.DeepEquals(Uids(a["measurements"], before.Assembly), Uids(b["measurements"], after.Assembly)))
            changes.Add(new(ProjectSection, ChangeKind.Changed, measuredNow > measured ? $"{measuredNow - measured} medidas anotadas más" : "Cambian las medidas anotadas", CommentAnchor.Project));
        return changes;
    }

    private static JsonObject Node(Assembly assembly) => (JsonObject)JsonNode.Parse(AssemblyJson.Write(assembly))!;

    private static JsonObject Pick(JsonObject o, params string[] keys)
    {
        var r = new JsonObject();
        foreach (var k in keys) r[k] = o[k]?.DeepClone();
        return r;
    }

    // ---- Circuito ----

    /// <summary>Los Uid que están en las dos versiones (sobre ellos se comparan 3D y esquema).</summary>
    private static HashSet<string> CircuitChanges(Assembly before, Assembly after, JsonObject a, JsonObject b, List<ProjectChange> changes, out HashSet<string> addedWires, out HashSet<string> removedWires)
    {
        var x = ById(a["circuit"]?["components"], "uid");
        var y = ById(b["circuit"]?["components"], "uid");
        foreach (var (uid, _) in x.Where(p => !y.ContainsKey(p.Key)))
            changes.Add(new(CircuitSection, ChangeKind.Removed, $"Se quitó {CommentAnchors.ComponentLabel(before.Circuit.ByUid(uid)!)}", Component(uid)));
        foreach (var (uid, _) in y.Where(p => !x.ContainsKey(p.Key)))
            changes.Add(new(CircuitSection, ChangeKind.Added, $"Se añadió {CommentAnchors.ComponentLabel(after.Circuit.ByUid(uid)!)}", Component(uid)));
        var common = x.Keys.Where(y.ContainsKey).ToHashSet(StringComparer.Ordinal);
        foreach (var uid in common)
        {
            var old = before.Circuit.ByUid(uid)!;
            var now = after.Circuit.ByUid(uid)!;
            var keys = ChangedKeys(x[uid], y[uid]);
            if (keys.Remove("reference")) changes.Add(new(CircuitSection, ChangeKind.Changed, $"{old.Reference} se llama ahora {now.Reference}", Component(uid)));
            if (keys.Remove("definitionId")) changes.Add(new(CircuitSection, ChangeKind.Changed, $"{now.Reference}: modelo {old.DefinitionId} → {now.DefinitionId}", Component(uid)));
            if (keys.Remove("value")) changes.Add(new(CircuitSection, ChangeKind.Changed, $"{now.Reference}: valor {Value(old.Value)} → {Value(now.Value)}", Component(uid)));
            if (keys.Count > 0) changes.Add(new(CircuitSection, ChangeKind.Changed, $"{now.Reference}: cambia {string.Join(", ", keys)}", Component(uid)));
        }

        // Cables lógicos por id, con sus extremos por Uid (renombrar una pieza no cambia sus cables).
        string End(Assembly s, PinRef p) => (s.Circuit.Components.Find(c => c.Reference == p.Component)?.Uid ?? p.Component) + "." + p.Pin;
        string Ends(Assembly s, Wire w) => string.Join("|", new[] { End(s, w.A), End(s, w.B) }.Order(StringComparer.Ordinal));
        var wx = before.Circuit.Wires.GroupBy(w => w.Id).ToDictionary(g => g.Key, g => g.First());
        var wy = after.Circuit.Wires.GroupBy(w => w.Id).ToDictionary(g => g.Key, g => g.First());
        removedWires = wx.Keys.Where(k => !wy.ContainsKey(k)).ToHashSet(StringComparer.Ordinal);
        addedWires = wy.Keys.Where(k => !wx.ContainsKey(k)).ToHashSet(StringComparer.Ordinal);
        foreach (var id in removedWires) changes.Add(new(CircuitSection, ChangeKind.Removed, $"Se quitó el cable {wx[id].A} → {wx[id].B}", Wire(id)));
        foreach (var id in addedWires) changes.Add(new(CircuitSection, ChangeKind.Added, $"Se añadió el cable {wy[id].A} → {wy[id].B}", Wire(id)));
        foreach (var id in wx.Keys.Where(wy.ContainsKey))
        {
            if (Ends(before, wx[id]) != Ends(after, wy[id])) changes.Add(new(CircuitSection, ChangeKind.Changed, $"El cable {id} va ahora de {wy[id].A} a {wy[id].B}", Wire(id)));
            else if (wx[id].Color != wy[id].Color) changes.Add(new(CircuitSection, ChangeKind.Changed, $"El cable {wy[id].A} → {wy[id].B} cambia de color", Wire(id)));
        }

        NetChanges(before, after, common, changes);
        return common;
    }

    /// <summary>Redes que se unen o se parten, entre los pines de piezas que están en las dos versiones.</summary>
    private static void NetChanges(Assembly before, Assembly after, HashSet<string> common, List<ProjectChange> changes)
    {
        Dictionary<string, int> Partition(Assembly s)
        {
            var map = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var net in s.Circuit.Nets())
                foreach (var pin in net.Pins)
                    if (s.Circuit.Components.Find(c => c.Reference == pin.Component) is { } c && common.Contains(c.Uid)) map[c.Uid + "." + pin.Pin] = net.Id;
            return map;
        }
        string Name(Assembly s, string key)
        {
            int dot = key.IndexOf('.', StringComparison.Ordinal);
            return (s.Circuit.ByUid(key[..dot])?.Reference ?? "?") + key[dot..];
        }
        void Report(Dictionary<string, int> from, Dictionary<string, int> to, Assembly named, ChangeKind kind, string verb)
        {
            foreach (var group in to.Where(p => from.ContainsKey(p.Key)).GroupBy(p => p.Value))
            {
                var parts = group.GroupBy(p => from[p.Key]).Select(g => g.Select(p => Name(named, p.Key)).Order(StringComparer.Ordinal).First()).Order(StringComparer.Ordinal).ToList();
                if (parts.Count > 1) changes.Add(new(CircuitSection, kind, $"{verb} las redes de {string.Join(" y ", parts)}"));
            }
        }
        void Whole(Dictionary<string, int> from, Dictionary<string, int> to, Assembly named, ChangeKind kind, string verb)
        {
            foreach (var group in to.GroupBy(p => p.Value).Where(g => g.Count() > 1 && g.All(p => !from.ContainsKey(p.Key))))
                changes.Add(new(CircuitSection, kind, $"{verb} la red de {string.Join(", ", group.Select(p => Name(named, p.Key)).Order(StringComparer.Ordinal))}"));
        }
        var x = Partition(before);
        var y = Partition(after);
        Report(x, y, after, ChangeKind.Changed, "Se unen");
        Report(y, x, before, ChangeKind.Changed, "Se separan");
        Whole(x, y, after, ChangeKind.Added, "Se forma");
        Whole(y, x, before, ChangeKind.Removed, "Se deshace");
    }

    // ---- 3D y esquema ----

    private static void LayoutChanges(Assembly before, Assembly after, JsonObject a, JsonObject b, HashSet<string> common, HashSet<string> addedWires, HashSet<string> removedWires, List<ProjectChange> changes)
    {
        if (!JsonNode.DeepEquals(a["layout3D"]?["boards"], b["layout3D"]?["boards"])) changes.Add(new(ThreeD, ChangeKind.Changed, "Cambian las protoboards", CommentAnchor.Project));
        foreach (var uid in common)
        {
            string r0 = before.Circuit.ByUid(uid)!.Reference, r1 = after.Circuit.ByUid(uid)!.Reference;
            var p0 = before.Layout3D.Placements.Find(p => p.Reference == r0);
            var p1 = after.Layout3D.Placements.Find(p => p.Reference == r1);
            if (p0 is null && p1 is null) continue;
            if (p0 is null || p1 is null)
            {
                changes.Add(new(ThreeD, p1 is null ? ChangeKind.Removed : ChangeKind.Added, p1 is null ? $"{r1} se quitó del 3D" : $"{r1} se colocó en el 3D", Component(uid)));
                continue;
            }
            float distance = (p1.Position - p0.Position).Length * 1000;
            if (distance > 0.05f) changes.Add(new(ThreeD, ChangeKind.Changed, $"{r1} se movió {Mm(distance)} mm", Component(uid)));
            else if (p0.Anchor != p1.Anchor) changes.Add(new(ThreeD, ChangeKind.Changed, $"{r1} cambia de hueco", Component(uid)));
            if (Math.Abs(p1.RotationDegrees - p0.RotationDegrees) > 0.05f) changes.Add(new(ThreeD, ChangeKind.Changed, $"{r1} giró {Mm(p1.RotationDegrees - p0.RotationDegrees)}°", Component(uid)));
        }

        var x = ById(a["layout3D"]?["wires"], "id");
        var y = ById(b["layout3D"]?["wires"], "id");
        // El cable del 3D que nace o muere con su cable lógico ya está contado en Circuito.
        bool Counted(JsonObject w, HashSet<string> wires) => w["circuitWireId"]?.GetValue<string>() is { } id && wires.Contains(id);
        foreach (var (id, _) in x.Where(p => !y.ContainsKey(p.Key) && !Counted(p.Value, removedWires))) changes.Add(new(ThreeD, ChangeKind.Removed, $"Se quitó el cable {id} del 3D", Wire(id)));
        foreach (var (id, _) in y.Where(p => !x.ContainsKey(p.Key) && !Counted(p.Value, addedWires))) changes.Add(new(ThreeD, ChangeKind.Added, $"Se tendió el cable {id} en el 3D", Wire(id)));
        foreach (var id in x.Keys.Where(y.ContainsKey))
        {
            // Renombrar una pieza reescribe los extremos de sus cables: por Uid no es otra ruta.
            var keys = ChangedKeys(Uids(x[id], before), Uids(y[id], after));
            keys.Remove("circuitWireId");
            if (keys.Remove("color")) changes.Add(new(ThreeD, ChangeKind.Changed, $"El cable {id} es ahora {y[id]["color"]?.GetValue<string>() ?? "del color de fábrica"}", Wire(id)));
            if (keys.Count > 0) changes.Add(new(ThreeD, ChangeKind.Changed, $"El cable {id} va por otra ruta", Wire(id)));
        }
    }

    private static void SchematicChanges(Assembly before, Assembly after, HashSet<string> common, List<ProjectChange> changes)
    {
        // Un esquema automático (D-012) se rehace solo: no se lista.
        if (!before.Schematic.Manual || !after.Schematic.Manual) return;
        foreach (var uid in common)
        {
            string r0 = before.Circuit.ByUid(uid)!.Reference, r1 = after.Circuit.ByUid(uid)!.Reference;
            var s0 = before.Schematic.Symbols.Where(s => s.Reference == r0).Select(s => s with { Reference = "" }).ToList();
            var s1 = after.Schematic.Symbols.Where(s => s.Reference == r1).Select(s => s with { Reference = "" }).ToList();
            if (!s0.SequenceEqual(s1)) changes.Add(new(SchematicSection, ChangeKind.Changed, $"{r1} se movió en el esquema", Component(uid)));
        }
    }

    // ---- Mecánica y CAD ----

    private static void MechanicsChanges(JsonObject? a, JsonObject? b, List<ProjectChange> changes)
    {
        a ??= [];
        b ??= [];
        var x = ById(a["parts"], "id");
        var y = ById(b["parts"], "id");
        string Name(JsonObject p) => p["name"]?.GetValue<string>() ?? p["id"]!.GetValue<string>();
        CommentAnchor Part(string id) => new(AnchorKind.MechPart) { Target = id };
        foreach (var (id, p) in x.Where(p => !y.ContainsKey(p.Key))) changes.Add(new(MechanicsSection, ChangeKind.Removed, $"Se quitó la pieza {Name(p)}", Part(id)));
        foreach (var (id, p) in y.Where(p => !x.ContainsKey(p.Key))) changes.Add(new(MechanicsSection, ChangeKind.Added, $"Se añadió la pieza {Name(p)}", Part(id)));
        foreach (var id in x.Keys.Where(y.ContainsKey))
        {
            var keys = ChangedKeys(x[id], y[id]);
            string name = Name(y[id]);
            if (keys.Remove("pose"))
            {
                double d = Distance(x[id]["pose"]?["position"], y[id]["pose"]?["position"]);
                string moved = d >= 0.05 ? $"{name} se movió {Mm(d)} mm" : d > 1e-6 ? $"{name} se movió menos de 0,1 mm" : $"{name} giró";
                changes.Add(new(MechanicsSection, ChangeKind.Changed, moved, Part(id)));
            }
            if (keys.Remove("materialId")) changes.Add(new(MechanicsSection, ChangeKind.Changed, $"{name}: material {Text(x[id]["materialId"])} → {Text(y[id]["materialId"])}", Part(id)));
            if (keys.Count > 0) changes.Add(new(MechanicsSection, ChangeKind.Changed, $"{name}: cambia {string.Join(", ", keys)}", Part(id)));
        }

        var dx = ById(a["partDefinitions"], "id");
        var dy = ById(b["partDefinitions"], "id");
        CommentAnchor Def(string id, string? feature = null) => new(AnchorKind.Feature) { Target = id, Detail = feature };
        foreach (var (id, d) in dx.Where(p => !dy.ContainsKey(p.Key))) changes.Add(new(Cad, ChangeKind.Removed, $"Se quitó la pieza modelada {Name(d)}", Def(id)));
        foreach (var (id, d) in dy.Where(p => !dx.ContainsKey(p.Key))) changes.Add(new(Cad, ChangeKind.Added, $"Se añadió la pieza modelada {Name(d)}", Def(id)));
        foreach (var id in dx.Keys.Where(dy.ContainsKey))
        {
            string part = Name(dy[id]);
            var keys = ChangedKeys(dx[id], dy[id]);
            // «active» es la lista calculada de operaciones hasta la barra de retroceso: lo dicen ya «features» y «rollback».
            keys.Remove("active");
            if (keys.Remove("features"))
            {
                FeatureChanges(id, part, dx[id]["features"], dy[id]["features"], changes);
                var common = ById(dx[id]["features"], "id").Keys.Intersect(ById(dy[id]["features"], "id").Keys).ToHashSet(StringComparer.Ordinal);
                var o0 = ById(dx[id]["features"], "id").Keys.Where(common.Contains);
                var o1 = ById(dy[id]["features"], "id").Keys.Where(common.Contains);
                if (!o0.SequenceEqual(o1)) changes.Add(new(Cad, ChangeKind.Changed, $"{part}: cambia el orden de las operaciones", Def(id)));
            }
            if (keys.Remove("variables")) VariableChanges(Cad, part + ": ", dx[id]["variables"], dy[id]["variables"], changes, Def(id));
            if (keys.Remove("materialId")) changes.Add(new(Cad, ChangeKind.Changed, $"{part}: material {Text(dx[id]["materialId"])} → {Text(dy[id]["materialId"])}", Def(id)));
            if (keys.Count > 0) changes.Add(new(Cad, ChangeKind.Changed, $"{part}: cambia {string.Join(", ", keys)}", Def(id)));
        }

        VariableChanges(Cad, "", a["variables"], b["variables"], changes, CommentAnchor.Project);
        foreach (var (key, label) in MechanicsLists)
        {
            var lx = ById(a[key], "id");
            var ly = ById(b[key], "id");
            foreach (var id in lx.Keys.Where(k => !ly.ContainsKey(k))) changes.Add(new(MechanicsSection, ChangeKind.Removed, $"Se quitó {label} {id}"));
            foreach (var id in ly.Keys.Where(k => !lx.ContainsKey(k))) changes.Add(new(MechanicsSection, ChangeKind.Added, $"Se añadió {label} {id}"));
            foreach (var id in lx.Keys.Where(ly.ContainsKey).Where(k => !JsonNode.DeepEquals(lx[k], ly[k]))) changes.Add(new(MechanicsSection, ChangeKind.Changed, $"Cambia {label} {id}"));
        }
        var handled = new HashSet<string>(["parts", "partDefinitions", "variables", "meshes", "files", .. MechanicsLists.Select(l => l.Key)], StringComparer.Ordinal);
        var rest = ChangedKeys(a, b).Where(k => !handled.Contains(k)).ToList();
        if (rest.Count > 0) changes.Add(new(MechanicsSection, ChangeKind.Changed, $"Cambia {string.Join(", ", rest)}", CommentAnchor.Project));
    }

    /// <summary>Una pieza importada cuya malla (con el mismo nombre de archivo) es otra: el JSON no lo ve, las mallas sí.</summary>
    private static void MeshChanges(Assembly before, Assembly after, List<ProjectChange> changes)
    {
        foreach (var part in after.Mechanics.Parts)
        {
            if (part.MeshFile is not { } file || before.Mechanics.Parts.Find(p => p.Id == part.Id) is not { } was || was.MeshFile != file) continue;
            if (!before.Mechanics.Meshes.TryGetValue(file, out var old) || !after.Mechanics.Meshes.TryGetValue(file, out var now)) continue;
            if (!old.Positions.AsSpan().SequenceEqual(now.Positions) || !old.Triangles.AsSpan().SequenceEqual(now.Triangles))
                changes.Add(new(MechanicsSection, ChangeKind.Changed, $"{part.Name}: cambia su malla", new CommentAnchor(AnchorKind.MechPart) { Target = part.Id }));
        }
    }

    private static void FeatureChanges(string definition, string part, JsonNode? a, JsonNode? b, List<ProjectChange> changes)
    {
        var x = ById(a, "id");
        var y = ById(b, "id");
        string Name(JsonObject f) => f["name"]?.GetValue<string>() is { Length: > 0 } n ? n : f["id"]!.GetValue<string>();
        CommentAnchor At(string id) => new(AnchorKind.Feature) { Target = definition, Detail = id };
        foreach (var (_, f) in x.Where(p => !y.ContainsKey(p.Key))) changes.Add(new(Cad, ChangeKind.Removed, $"{part}: se quitó {Name(f)}", At(f["id"]!.GetValue<string>())));
        foreach (var (id, f) in y.Where(p => !x.ContainsKey(p.Key))) changes.Add(new(Cad, ChangeKind.Added, $"{part}: se añadió {Name(f)}", At(id)));
        foreach (var id in x.Keys.Where(y.ContainsKey))
        {
            string name = $"{part} › {Name(y[id])}";
            var keys = ChangedKeys(x[id], y[id]);
            if (keys.Remove("params"))
            {
                var p0 = x[id]["params"] as JsonObject ?? [];
                var p1 = y[id]["params"] as JsonObject ?? [];
                foreach (var k in ChangedKeys(p0, p1)) changes.Add(new(Cad, ChangeKind.Changed, $"{name}: {k} {Text(p0[k])} → {Text(p1[k])}", At(id)));
            }
            if (keys.Remove("suppressed")) changes.Add(new(Cad, ChangeKind.Changed, y[id]["suppressed"]?.GetValue<bool>() == true ? $"{name}: suprimida" : $"{name}: vuelve a contar", At(id)));
            if (keys.Remove("sketch"))
            {
                var c0 = ById(x[id]["sketch"]?["constraints"], "id");
                var c1 = ById(y[id]["sketch"]?["constraints"], "id");
                bool dims = false;
                foreach (var c in c0.Keys.Where(c1.ContainsKey).Where(c => !JsonNode.DeepEquals(c0[c]["expr"], c1[c]["expr"])))
                {
                    dims = true;
                    string dim = c1[c]["name"]?.GetValue<string>() ?? c;
                    changes.Add(new(Cad, ChangeKind.Changed, $"{name}: cota {dim} {Text(c0[c]["expr"])} → {Text(c1[c]["expr"])}", At(id)));
                }
                if (x[id]["sketch"] is not JsonObject sketch0 || y[id]["sketch"] is not JsonObject sketch1)
                {
                    changes.Add(new(Cad, ChangeKind.Changed, x[id]["sketch"] is null ? $"{name}: boceto nuevo" : $"{name}: sin boceto", At(id)));
                    goto Rest;
                }
                var s0 = sketch0.DeepClone().AsObject();
                var s1 = sketch1.DeepClone().AsObject();
                if (dims)
                {
                    // Lo que no son las cotas ya listadas (entidades movidas, otras restricciones) sale como «boceto cambiado».
                    foreach (var s in new[] { s0, s1 })
                        if (s["constraints"] is JsonArray list) foreach (var item in list) if (item is JsonObject o) o.Remove("expr");
                }
                if (!JsonNode.DeepEquals(s0, s1)) changes.Add(new(Cad, ChangeKind.Changed, $"{name}: boceto cambiado", At(id)));
            }
        Rest:
            if (keys.Count > 0) changes.Add(new(Cad, ChangeKind.Changed, $"{name}: cambia {string.Join(", ", keys)}", At(id)));
        }
    }

    private static void VariableChanges(string section, string prefix, JsonNode? a, JsonNode? b, List<ProjectChange> changes, CommentAnchor anchor)
    {
        var x = ById(a, "name");
        var y = ById(b, "name");
        foreach (var k in x.Keys.Where(k => !y.ContainsKey(k))) changes.Add(new(section, ChangeKind.Removed, $"{prefix}se quitó la variable {k}", anchor));
        foreach (var k in y.Keys.Where(k => !x.ContainsKey(k))) changes.Add(new(section, ChangeKind.Added, $"{prefix}variable nueva {k} = {Text(y[k]["expr"])}", anchor));
        foreach (var k in x.Keys.Where(y.ContainsKey).Where(k => !JsonNode.DeepEquals(x[k], y[k])))
            changes.Add(new(section, ChangeKind.Changed, $"{prefix}{k}: {Text(x[k]["expr"])} → {Text(y[k]["expr"])}", anchor));
    }

    // ---- Animación y código ----

    private static void AnimationChanges(Assembly before, Assembly after, JsonObject? a, JsonObject? b, List<ProjectChange> changes)
    {
        a ??= [];
        b ??= [];
        var x = ById(a["actions"], "id");
        var y = ById(b["actions"], "id");
        string Who(Assembly s, string? target) => target is null ? "?" : s.Circuit.ByUid(target)?.Reference ?? s.Mechanics.Parts.Find(p => p.Id == target)?.Name ?? target;
        string Target(JsonObject action) => action["target"]?.GetValue<string>() ?? "";
        CommentAnchor At(string id) => new(AnchorKind.AnimationAction) { Target = id };
        foreach (var id in x.Keys.Where(k => !y.ContainsKey(k))) changes.Add(new(AnimationSection, ChangeKind.Removed, $"Se quitó la animación de {Who(before, Target(x[id]))}", At(id)));
        foreach (var id in y.Keys.Where(k => !x.ContainsKey(k))) changes.Add(new(AnimationSection, ChangeKind.Added, $"Se animó {Who(after, Target(y[id]))}", At(id)));
        foreach (var id in x.Keys.Where(y.ContainsKey))
        {
            string who = Who(after, Target(y[id]));
            var keys = ChangedKeys(x[id], y[id]);
            if (keys.Remove("target")) changes.Add(new(AnimationSection, ChangeKind.Changed, $"La animación de {Who(before, Target(x[id]))} pasa a {who}", At(id)));
            if (keys.Remove("channels"))
            {
                static string Channel(JsonObject c) => $"{c["property"]?.GetValue<string>()}[{c["index"]?.ToJsonString() ?? "0"}]";
                var c0 = (x[id]["channels"] as JsonArray ?? []).OfType<JsonObject>().GroupBy(Channel).ToDictionary(g => g.Key, g => g.First());
                var c1 = (y[id]["channels"] as JsonArray ?? []).OfType<JsonObject>().GroupBy(Channel).ToDictionary(g => g.Key, g => g.First());
                int added = 0, removed = 0, moved = 0, changed = 0;
                var other = new List<string>();
                foreach (var channel in c0.Keys.Union(c1.Keys))
                {
                    var k0 = KeysOf(c0.GetValueOrDefault(channel));
                    var k1 = KeysOf(c1.GetValueOrDefault(channel));
                    int plus = k1.Keys.Count(t => !k0.ContainsKey(t)), minus = k0.Keys.Count(t => !k1.ContainsKey(t));
                    // Una clave que cambia de instante es una movida, no una quitada y otra puesta.
                    int shifted = Math.Min(plus, minus);
                    (added, removed, moved) = (added + plus - shifted, removed + minus - shifted, moved + shifted);
                    changed += k0.Keys.Count(t => k1.TryGetValue(t, out var v) && !JsonNode.DeepEquals(v, k0[t]));
                    if (c0.GetValueOrDefault(channel) is { } o && c1.GetValueOrDefault(channel) is { } n)
                        other.AddRange(ChangedKeys(o, n).Where(k => k != "keys").Select(k => k == "extrapolation" ? "extrapolación" : k));
                }
                var parts = new List<string>();
                if (added > 0) parts.Add($"{added} claves añadidas");
                if (removed > 0) parts.Add($"{removed} quitadas");
                if (moved > 0) parts.Add($"{moved} movidas en el tiempo");
                if (changed > 0) parts.Add($"{changed} cambiadas");
                parts.AddRange(other.Distinct(StringComparer.Ordinal).Select(o => "cambia " + o));
                if (parts.Count > 0) changes.Add(new(AnimationSection, ChangeKind.Changed, $"Animación de {who}: {string.Join(", ", parts)}", At(id)));
            }
            if (keys.Count > 0) changes.Add(new(AnimationSection, ChangeKind.Changed, $"Animación de {who}: cambia {string.Join(", ", keys)}", At(id)));
        }
        static Dictionary<string, JsonNode> KeysOf(JsonObject? channel)
        {
            var result = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
            foreach (var key in (channel?["keys"] as JsonArray ?? []).OfType<JsonObject>())
                if (key["time"] is { } time) result[time.ToJsonString()] = key;
            return result;
        }

        var cx = ById(a["cameras"], "id");
        var cy = ById(b["cameras"], "id");
        string Camera(JsonObject c) => c["name"]?.GetValue<string>() is { Length: > 0 } n ? n : c["id"]!.GetValue<string>();
        foreach (var id in cx.Keys.Where(k => !cy.ContainsKey(k))) changes.Add(new(AnimationSection, ChangeKind.Removed, $"Se quitó la cámara {Camera(cx[id])}", CommentAnchor.Project));
        foreach (var id in cy.Keys.Where(k => !cx.ContainsKey(k))) changes.Add(new(AnimationSection, ChangeKind.Added, $"Cámara nueva: {Camera(cy[id])}", CommentAnchor.Project));
        foreach (var id in cx.Keys.Where(cy.ContainsKey).Where(k => !JsonNode.DeepEquals(cx[k], cy[k])))
            changes.Add(new(AnimationSection, ChangeKind.Changed, $"Cámara {Camera(cy[id])}: cambia {string.Join(", ", ChangedKeys(cx[id], cy[id]))}", CommentAnchor.Project));
        if (!JsonNode.DeepEquals(a["markers"], b["markers"])) changes.Add(new(AnimationSection, ChangeKind.Changed, "Cambian los marcadores", CommentAnchor.Project));
        var rest = ChangedKeys(a, b).Where(k => k is not ("actions" or "cameras" or "markers")).ToList();
        if (rest.Count > 0) changes.Add(new(AnimationSection, ChangeKind.Changed, $"Animación: cambia {string.Join(", ", rest)}", CommentAnchor.Project));
    }

    private static void CodeChanges(IReadOnlyDictionary<string, byte[]> before, IReadOnlyDictionary<string, byte[]> after, List<ProjectChange> changes)
    {
        string Short(string path) => path.StartsWith(Unicomp.Core.Code.CodeWorkspace.Folder, StringComparison.Ordinal) ? path[Unicomp.Core.Code.CodeWorkspace.Folder.Length..] : path;
        CommentAnchor At(string path) => new(AnchorKind.Code) { Target = path, Detail = "1" };
        foreach (var path in before.Keys.Where(k => !after.ContainsKey(k)).Order(StringComparer.Ordinal)) changes.Add(new(CodeSection, ChangeKind.Removed, $"Se quitó {Short(path)}", At(path)));
        foreach (var path in after.Keys.Where(k => !before.ContainsKey(k)).Order(StringComparer.Ordinal)) changes.Add(new(CodeSection, ChangeKind.Added, $"Se añadió {Short(path)}", At(path)));
        foreach (var path in before.Keys.Where(after.ContainsKey).Order(StringComparer.Ordinal))
        {
            if (before[path].AsSpan().SequenceEqual(after[path])) continue;
            var lines = Lines(Encoding.UTF8.GetString(before[path]), Encoding.UTF8.GetString(after[path]));
            // Solo saltos de línea o el final del archivo: no hay nada que enseñar.
            if (lines.All(l => l.Kind == ' ')) continue;
            changes.Add(new(CodeSection, ChangeKind.Changed, $"{Short(path)}: +{lines.Count(l => l.Kind == '+')} −{lines.Count(l => l.Kind == '-')} líneas", At(path)));
        }
    }

    /// <summary>Diferencia por líneas (la subsecuencia común más larga tras quitar lo igual del principio y del final).</summary>
    public static List<DiffLine> Lines(string before, string after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var a = before.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n').Split('\n');
        var b = after.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n').Split('\n');
        if (before.Length == 0) a = [];
        if (after.Length == 0) b = [];
        int start = 0;
        while (start < a.Length && start < b.Length && a[start] == b[start]) start++;
        int end = 0;
        while (end < a.Length - start && end < b.Length - start && a[^(end + 1)] == b[^(end + 1)]) end++;
        int n = a.Length - start - end, m = b.Length - start - end;
        var result = new List<DiffLine>(a.Length + b.Length);
        result.AddRange(a.Take(start).Select(l => new DiffLine(' ', l)));
        // shortcut: más de 4 millones de celdas (dos archivos de ~2000 líneas distintas) se da como todo quitado y todo puesto.
        if ((long)n * m > 4_000_000)
        {
            result.AddRange(a.Skip(start).Take(n).Select(l => new DiffLine('-', l)));
            result.AddRange(b.Skip(start).Take(m).Select(l => new DiffLine('+', l)));
        }
        else
        {
            var lcs = new int[n + 1, m + 1];
            for (int i = n - 1; i >= 0; i--)
                for (int j = m - 1; j >= 0; j--)
                    lcs[i, j] = a[start + i] == b[start + j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
            int p = 0, q = 0;
            while (p < n || q < m)
            {
                if (p < n && q < m && a[start + p] == b[start + q]) { result.Add(new(' ', a[start + p])); p++; q++; }
                else if (p < n && (q == m || lcs[p + 1, q] >= lcs[p, q + 1])) result.Add(new('-', a[start + p++]));
                else result.Add(new('+', b[start + q++]));
            }
        }
        result.AddRange(a.Skip(a.Length - end).Select(l => new DiffLine(' ', l)));
        return result;
    }

    /// <summary>
    /// Lo que pinta la vista visual (§8.3): por Uid de componente, id de pieza mecánica o de pieza del CAD, si se añadió, se quitó o
    /// cambió (lo peor gana: quitada sobre añadida sobre cambiada). Los cambios del proyecto, el código y la animación no tienen objeto en el lienzo.
    /// </summary>
    public static IReadOnlyDictionary<string, ChangeKind> Marks(IEnumerable<ProjectChange> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var marks = new Dictionary<string, ChangeKind>(StringComparer.Ordinal);
        foreach (var c in changes)
        {
            if (c.Anchor is not { Kind: AnchorKind.Component or AnchorKind.MechPart or AnchorKind.Feature or AnchorKind.Wire, Target: { } target }) continue;
            if (!marks.TryGetValue(target, out var kind) || Rank(c.Kind) > Rank(kind)) marks[target] = c.Kind;
        }
        return marks;
        static int Rank(ChangeKind k) => k switch { ChangeKind.Removed => 2, ChangeKind.Added => 1, _ => 0 };
    }

    /// <summary>
    /// Los cables del 3D de la versión que hay que pintar en rojo fantasma (§8.3): los quitados, por su id o por el de su cable
    /// lógico. Su ruta la calcula el 3D con el montaje de la versión.
    /// </summary>
    public static IReadOnlyList<string> GhostWires(Assembly old, IReadOnlyDictionary<string, ChangeKind> marks)
    {
        ArgumentNullException.ThrowIfNull(old);
        ArgumentNullException.ThrowIfNull(marks);
        bool Removed(string? id) => id is not null && marks.TryGetValue(id, out var kind) && kind == ChangeKind.Removed;
        return old.Layout3D.Wires.Where(w => Removed(w.Id) || Removed(w.CircuitWireId)).Select(w => w.Id).ToList();
    }

    // ---- Utilidades ----

    private static CommentAnchor Component(string uid) => new(AnchorKind.Component) { Target = uid };
    private static CommentAnchor Wire(string id) => new(AnchorKind.Wire) { Target = id };

    /// <summary>Una copia con cada «component» (referencia de pin) cambiado por el Uid de la pieza: renombrar no cuenta como cambio.</summary>
    private static readonly string[] PinReferences = ["component"];
    private static readonly string[] MechanicsReferences = ["component", "reference", "bodyReference", "device", "sensor"];

    private static JsonNode? Uids(JsonNode? node, Assembly assembly, string[]? keys = null)
    {
        keys ??= PinReferences;
        if (node is null) return null;
        var uid = assembly.Circuit.Components.GroupBy(c => c.Reference).ToDictionary(g => g.Key, g => g.First().Uid, StringComparer.Ordinal);
        var copy = node.DeepClone();
        void Walk(JsonNode? n)
        {
            if (n is JsonArray array) foreach (var item in array) Walk(item);
            else if (n is JsonObject o)
            {
                foreach (var key in keys)
                    if (o[key] is JsonValue v && v.TryGetValue(out string? reference) && uid.TryGetValue(reference, out var id)) o[key] = id;
                foreach (var (_, child) in o.ToList()) Walk(child);
            }
        }
        Walk(copy);
        return copy;
    }

    private static JsonObject Uids(JsonObject node, Assembly assembly) => (JsonObject)Uids((JsonNode)node, assembly)!;

    private static Dictionary<string, JsonObject> ById(JsonNode? array, string key)
    {
        var result = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        if (array is not JsonArray items) return result;
        foreach (var item in items)
            if (item is JsonObject o && o[key] is JsonValue v && v.TryGetValue(out string? id)) result.TryAdd(id, o);
        return result;
    }

    /// <summary>Las claves con otro valor (o que solo están en uno), en el orden en que aparecen.</summary>
    private static List<string> ChangedKeys(JsonObject a, JsonObject b) =>
        a.Select(p => p.Key).Concat(b.Select(p => p.Key)).Distinct(StringComparer.Ordinal).Where(k => !JsonNode.DeepEquals(a[k], b[k])).ToList();

    private static string Text(JsonNode? node) => node switch
    {
        null => "—",
        JsonValue v when v.TryGetValue(out string? s) => s,
        JsonValue v when v.TryGetValue(out double d) => d.ToString("0.###", CultureInfo.CurrentCulture),
        _ => node.ToJsonString(),
    };

    private static string Value(double? value) => value is { } v ? UnitValue.Format(v) : "—";

    private static string Mm(double value) => value.ToString("0.#", CultureInfo.CurrentCulture);

    private static double Distance(JsonNode? a, JsonNode? b)
    {
        double C(JsonNode? n, string k) => n?[k] is JsonValue v && v.TryGetValue(out double d) ? d : 0;
        double dx = C(b, "x") - C(a, "x"), dy = C(b, "y") - C(a, "y"), dz = C(b, "z") - C(a, "z");
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }
}
