// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;

namespace Unicomp.Core.Cad;

/// <summary>Los tipos de operación del árbol (diseno-cad.md §4.1). Se guardan como texto: un tipo que esta versión no conoce se conserva y queda en rojo.</summary>
public static class FeatureKinds
{
    public const string Sketch = "sketch";
    public const string Plane = "plane";
    public const string Axis = "axis";
    public const string Point = "point";
    public const string Extrude = "extrude";
    public const string Revolve = "revolve";
    public const string Fillet = "fillet";
    public const string Chamfer = "chamfer";
    public const string Shell = "shell";
    public const string Hole = "hole";
    public const string Draft = "draft";
    public const string LinearPattern = "linearPattern";
    public const string CircularPattern = "circularPattern";
    public const string Mirror = "mirror";
    public const string Rib = "rib";
    public const string Sweep = "sweep";
    public const string Loft = "loft";
    public const string Thread = "thread";
    public const string Combine = "combine";
    public const string Split = "split";
    public const string MoveBody = "moveBody";
    public const string Box = "box";
    public const string LivingHinge = "livingHinge";
    public const string BaseFlange = "baseFlange";
    public const string EdgeFlange = "edgeFlange";
    public const string Hem = "hem";
    public const string SketchBend = "sketchBend";
    public const string Flatten = "flatten";
    public const string Clearance = "clearance";
    /// <summary>Cuerpo importado de un STEP (C8.1): la forma va en el .unicomp y se le siguen añadiendo operaciones.</summary>
    public const string Imported = "imported";

    public static readonly IReadOnlySet<string> Known = new HashSet<string>(StringComparer.Ordinal)
    {
        Sketch, Plane, Axis, Point, Extrude, Revolve, Fillet, Chamfer, Shell, Hole, Draft, LinearPattern, CircularPattern, Mirror, Rib,
        Sweep, Loft, Thread, Combine, Split, MoveBody, Box, LivingHinge, BaseFlange, EdgeFlange, Hem, SketchBend, Flatten, Clearance, Imported,
    };

    /// <summary>Las de lámina y chapa (diseno-cad.md §5): llevan el estado de las láminas y dejan un desarrollo para el láser.</summary>
    public static bool IsSheet(string kind) => kind is Box or LivingHinge or BaseFlange or EdgeFlange or Hem or SketchBend or Flatten;

    /// <summary>Las que dejan una herramienta que un patrón puede repetir.</summary>
    public static bool HasTool(string kind) => kind is Extrude or Revolve or Hole or Rib or Sweep or Loft or Imported;

    /// <summary>Las que dejan un plano, un eje o un punto, no un sólido.</summary>
    public static bool IsReference(string kind) => kind is Sketch or Plane or Axis or Point;

    /// <summary>Nombre en español para el árbol: «Extrusión», «Redondeo»…</summary>
    public static string Label(string kind) => kind switch
    {
        Sketch => "Boceto",
        Plane => "Plano",
        Axis => "Eje",
        Point => "Punto",
        Extrude => "Extrusión",
        Revolve => "Revolución",
        Fillet => "Redondeo",
        Chamfer => "Chaflán",
        Shell => "Vaciado",
        Hole => "Agujero",
        Draft => "Salida",
        LinearPattern => "Patrón lineal",
        CircularPattern => "Patrón circular",
        Mirror => "Simetría",
        Rib => "Nervio",
        Sweep => "Barrido",
        Loft => "Recubrimiento",
        Thread => "Rosca",
        Combine => "Combinar",
        Split => "Partir",
        MoveBody => "Mover cuerpo",
        Box => "Caja de láminas",
        LivingHinge => "Bisagra viva",
        BaseFlange => "Brida base",
        EdgeFlange => "Brida de arista",
        Hem => "Dobladillo",
        SketchBend => "Doblez sobre línea",
        Flatten => "Desplegar",
        Clearance => "Holgura",
        Imported => "Cuerpo importado",
        _ => "Operación desconocida",
    };
}

/// <summary>
/// Consulta topológica (diseno-cad.md §4.3): nombra una cara por la operación que la creó, la entidad del boceto de la que sale
/// y su papel (<c>{ "feature": "F7", "entity": "S2.L4", "role": "side" }</c>), nunca por su índice. Una arista son sus dos
/// caras (<see cref="Faces"/>) y un vértice, tres. Las referencias a geometría de referencia van por operación y papel:
/// <c>{ "feature": "origin", "role": "xy" }</c>, <c>{ "feature": "F3", "role": "plane" }</c>; una entidad de boceto,
/// <c>{ "feature": "F2", "entity": "L3", "role": "sketch" }</c>. <see cref="Signature"/> es la firma geométrica para el respaldo
/// por parecido: centroide (3), normal o dirección (3), área o longitud y tipo de superficie o curva.
/// </summary>
public sealed record TopoRef
{
    public string? Feature { get; init; }
    public string? Entity { get; init; }
    public string? Role { get; init; }
    /// <summary>Copia de un patrón o simetría (1, 2…); 0 en el original.</summary>
    public int Instance { get; init; }
    public IReadOnlyList<TopoRef>? Faces { get; init; }
    public IReadOnlyList<double>? Signature { get; init; }

    public static TopoRef Origin(string role) => new() { Feature = "origin", Role = role };

    public static TopoRef OfFeature(string featureId, string role) => new() { Feature = featureId, Role = role };

    public static TopoRef SketchEntity(string sketchFeatureId, string entityId) => new() { Feature = sketchFeatureId, Entity = entityId, Role = "sketch" };

    /// <summary>Un cuerpo de una pieza de varios cuerpos: el sólido que contiene esa cara.</summary>
    public static TopoRef OfBody(TopoRef face) => new() { Role = "body", Faces = [face] };

    /// <summary>Texto corto para el inspector: «F7 lado S2.L4».</summary>
    public override string ToString() => Faces is { Count: > 0 } f
        ? (f.Count switch { 1 => "cuerpo de ", 2 => "arista ", _ => "vértice " }) + string.Join(" × ", f)
        : string.Join(" ", new[] { Feature, Role, Entity, Instance > 0 ? "#" + Instance.ToString(CultureInfo.InvariantCulture) : null }.Where(t => !string.IsNullOrEmpty(t)));
}

/// <summary>
/// Una operación del árbol de una pieza: record inmutable con sus parámetros como expresiones (<c>"distance": "ancho/2 + T"</c>)
/// o textos de opción (<c>"end": "throughAll"</c>), su boceto si es un boceto y sus referencias (consultas §4.3). Origin es el
/// origen en la electrónica (<c>U1/usb</c>, §6); vacío si es del alumno.
/// </summary>
public sealed record Feature(string Id, string Kind)
{
    public DateTimeOffset? CreatedAt { get; init; }
    private static readonly IReadOnlyDictionary<string, string> NoParams = new Dictionary<string, string>();
    private static readonly IReadOnlyDictionary<string, IReadOnlyList<TopoRef>> NoRefs = new Dictionary<string, IReadOnlyList<TopoRef>>();

    public string Name { get; init; } = "";
    public bool Suppressed { get; init; }
    public string Note { get; init; } = "";
    /// <summary>Carpeta del árbol en la que va (vacío: suelta).</summary>
    public string Folder { get; init; } = "";
    public IReadOnlyDictionary<string, string> Params { get; init; } = NoParams;
    public Sketch? Sketch { get; init; }
    public IReadOnlyDictionary<string, IReadOnlyList<TopoRef>> Refs { get; init; } = NoRefs;
    public string? Origin { get; init; }

    public string? Param(string name) => Params.TryGetValue(name, out var v) ? v : null;

    public IReadOnlyList<TopoRef> RefList(string name) => Refs.TryGetValue(name, out var v) ? v : [];

    public TopoRef? Ref(string name) => Refs.TryGetValue(name, out var v) && v.Count > 0 ? v[0] : null;

    public Feature With(string name, string value) => this with { Params = new Dictionary<string, string>(Params, StringComparer.Ordinal) { [name] = value } };

    public Feature WithRefs(string name, params TopoRef[] refs) => this with { Refs = new Dictionary<string, IReadOnlyList<TopoRef>>(Refs, StringComparer.Ordinal) { [name] = refs } };

    /// <summary>Sin esa referencia (vaciada en el inspector con «—»).</summary>
    public Feature WithoutRef(string name)
    {
        if (!Refs.ContainsKey(name)) return this;
        var refs = new Dictionary<string, IReadOnlyList<TopoRef>>(Refs, StringComparer.Ordinal);
        refs.Remove(name);
        return this with { Refs = refs };
    }

    /// <summary>Las operaciones de las que depende por sus parámetros y referencias (para reordenar y para «¿dónde se usa?»).</summary>
    public IEnumerable<string> Dependencies()
    {
        foreach (var key in new[] { "sketch", "features", "path", "guide", "sections" })
            if (Param(key) is { } v)
                foreach (var id in v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) yield return id;
        foreach (var list in Refs.Values)
            foreach (var r in list)
                foreach (var id in RefFeatures(r)) yield return id;
    }

    private static IEnumerable<string> RefFeatures(TopoRef r)
    {
        if (r.Feature is { } f && f != "origin") yield return f;
        foreach (var face in r.Faces ?? []) foreach (var id in RefFeatures(face)) yield return id;
    }
}

/// <summary>Una fila de la tabla de diseño: el nombre de la variante y los valores que cambia de las variables de la pieza.</summary>
public sealed record PartConfiguration(string Name)
{
    public IReadOnlyDictionary<string, string> Values { get; init; } = new Dictionary<string, string>();
    /// <summary>Operaciones suprimidas solo en esta variante.</summary>
    public IReadOnlyList<string> Suppressed { get; init; } = [];
}

/// <summary>
/// Pieza modelada (diseno-cad.md §4.7): variables propias, variantes y el árbol de operaciones (los bocetos van dentro como
/// operaciones). <see cref="Rollback"/> es la barra de retroceso: cuántas operaciones cuentan (null: todas).
/// </summary>
public sealed class PartDefinition
{
    public EnclosureSpec? Enclosure { get; set; }
    public string Id { get; set; } = "PD1";
    public string Name { get; set; } = "Pieza 1";
    public List<CadVariable> Variables { get; set; } = [];
    public List<PartConfiguration> Configurations { get; set; } = [];
    public List<Feature> Features { get; set; } = [];
    public int? Rollback { get; set; }
    public string? MaterialId { get; set; }
    public Mechanics.Process Process { get; set; } = Mechanics.Process.Fdm;
    /// <summary>Color en hexadecimal (#RRGGBB); vacío usa el del material.</summary>
    public string Appearance { get; set; } = "";
    public Meshes.MeshDetail? Detail { get; set; }
    public Meshes.PbrSurface? Surface { get; set; }

    /// <summary>Las operaciones que cuentan: hasta la barra de retroceso.</summary>
    public IEnumerable<Feature> Active => Rollback is { } r ? Features.Take(Math.Clamp(r, 0, Features.Count)) : Features;

    public Feature? Find(string? id) => id is null ? null : Features.Find(f => f.Id == id);

    public int IndexOf(string id) => Features.FindIndex(f => f.Id == id);

    /// <summary>F1, F2…: el primer id libre.</summary>
    public string NewFeatureId()
    {
        int n = 1;
        while (Features.Any(f => f.Id == "F" + n.ToString(CultureInfo.InvariantCulture))) n++;
        return "F" + n.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>«Extrusión 2»: el primer nombre libre para el tipo.</summary>
    public string NewFeatureName(string kind)
    {
        string label = FeatureKinds.Label(kind);
        int n = 1;
        while (Features.Any(f => f.Name == $"{label} {n.ToString(CultureInfo.InvariantCulture)}")) n++;
        return $"{label} {n.ToString(CultureInfo.InvariantCulture)}";
    }

    /// <summary>Inserta la operación delante de la barra de retroceso (o al final) y, si la barra estaba puesta, la deja detrás de ella.</summary>
    public void Insert(Feature feature)
    {
        ArgumentNullException.ThrowIfNull(feature);
        feature = feature with { CreatedAt = feature.CreatedAt ?? DateTimeOffset.UtcNow };
        if (Rollback is { } r && r < Features.Count)
        {
            Features.Insert(r, feature);
            Rollback = r + 1;
        }
        else Features.Add(feature);
    }

    /// <summary>Las operaciones que usan <paramref name="id"/> (por su boceto, sus referencias o su lista de operaciones).</summary>
    public IEnumerable<Feature> Dependents(string id) => Features.Where(f => f.Dependencies().Contains(id));

    /// <summary>
    /// Mueve la operación a la posición <paramref name="index"/>. No se puede poner antes de algo que usa ni después de algo que la
    /// usa: devuelve null si se movió o el motivo («Extrusión 1 usa Boceto 1: tiene que ir detrás»).
    /// </summary>
    public string? Move(string id, int index)
    {
        int from = IndexOf(id);
        if (from < 0) return "La operación no está en el árbol.";
        index = Math.Clamp(index, 0, Features.Count - 1);
        if (index == from) return null;
        var feature = Features[from];
        var order = Features.ToList();
        order.RemoveAt(from);
        order.Insert(index, feature);
        for (int i = 0; i < order.Count; i++)
        {
            foreach (var dep in order[i].Dependencies())
            {
                int at = order.FindIndex(f => f.Id == dep);
                if (at > i) return $"{order[i].Name} usa {order[at].Name}: tiene que ir detrás.";
            }
        }
        Features.Clear();
        Features.AddRange(order);
        return null;
    }

    public PartDefinition Clone() => new()
    {
        Id = Id, Name = Name, Variables = [.. Variables], Configurations = [.. Configurations], Rollback = Rollback, MaterialId = MaterialId, Process = Process, Appearance = Appearance, Enclosure = Enclosure,
        Features = [.. Features.Select(f => f.Sketch is { } s ? f with { Sketch = s.Clone() } : f)],
        Detail = Detail?.Copy(), Surface = Surface?.Copy(),
    };
}
