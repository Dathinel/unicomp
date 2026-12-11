// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;

namespace Unicomp.Core.Cad;

public enum SketchEntityKind
{
    Point,
    Line,
    Circle,
    /// <summary>Arco antihorario de B a C con centro en A.</summary>
    Arc,
}

/// <summary>
/// Entidad de boceto. Un punto guarda X e Y; una línea sus extremos (A, B: ids de punto); una circunferencia su centro (A) y
/// su radio; un arco su centro (A), inicio (B) y fin (C), recorrido en sentido antihorario. Cada línea, arco o
/// circunferencia es dueña de sus puntos: las uniones son restricciones de coincidencia, como en SolveSpace.
/// </summary>
public sealed record SketchEntity(string Id, SketchEntityKind Kind)
{
    public double X { get; init; }
    public double Y { get; init; }
    public string? A { get; init; }
    public string? B { get; init; }
    public string? C { get; init; }
    public double Radius { get; init; }
    /// <summary>Geometría de construcción (gris, a trazos): restringe pero no forma perfil.</summary>
    public bool Construction { get; init; }
    /// <summary>Punto que pertenece a otra entidad (extremo de línea, centro de arco); null si es un punto suelto.</summary>
    public string? Owner { get; init; }
}

public enum ConstraintKind
{
    Coincident,
    Horizontal,
    Vertical,
    Parallel,
    Perpendicular,
    Tangent,
    Equal,
    Symmetric,
    Fixed,
    PointOnCurve,
    Midpoint,
    Concentric,
    Collinear,
    Distance,
    HorizontalDistance,
    VerticalDistance,
    Angle,
    Radius,
    Diameter,
    ArcLength,
}

/// <summary>
/// Restricción o cota. <see cref="Refs"/> son ids de entidad en el orden que pide el tipo; una cota lleva su valor como
/// expresión (<c>espesor*2 + kerf</c>) en mm o en grados. Si es de referencia solo mide. X e Y son la posición fijada (Fijo)
/// o dónde se dibuja el rótulo de la cota.
/// </summary>
public sealed record SketchConstraint(string Id, ConstraintKind Kind, IReadOnlyList<string> Refs)
{
    public string? Expr { get; init; }
    public bool Reference { get; init; }
    /// <summary>Nombre de la cota (D1, D2…) para usarla en otras expresiones.</summary>
    public string? Name { get; init; }
    public double X { get; init; }
    public double Y { get; init; }

    public bool IsDimension => Kind is ConstraintKind.Distance or ConstraintKind.HorizontalDistance or ConstraintKind.VerticalDistance
        or ConstraintKind.Angle or ConstraintKind.Radius or ConstraintKind.Diameter or ConstraintKind.ArcLength;
}

/// <summary>Boceto 2D en mm: entidades y restricciones. Va dentro de una operación de boceto del árbol de su pieza (<c>Mechanics.PartDefinitions</c>).</summary>
public sealed class Sketch
{
    public string Id { get; set; } = "S1";
    public string Name { get; set; } = "Boceto 1";
    public List<SketchEntity> Entities { get; set; } = [];
    public List<SketchConstraint> Constraints { get; set; } = [];

    private Dictionary<string, int>? _index;
    private List<SketchEntity>? _indexed;

    /// <summary>La entidad con ese id, o null. Recuerda la posición de cada id y la comprueba en cada consulta: si la lista cambió, se rehace.</summary>
    public SketchEntity? Find(string? id)
    {
        if (id is null) return null;
        if (!ReferenceEquals(_indexed, Entities) || _index is null || !_index.TryGetValue(id, out int at) || at >= Entities.Count || Entities[at].Id != id)
        {
            _indexed = Entities;
            _index = new Dictionary<string, int>(Entities.Count, StringComparer.Ordinal);
            for (int i = 0; i < Entities.Count; i++) _index.TryAdd(Entities[i].Id, i);
            if (!_index.TryGetValue(id, out at)) return null;
        }
        return Entities[at];
    }

    public string NewId(string prefix)
    {
        int n = 1;
        var used = new HashSet<string>(Entities.Select(e => e.Id).Concat(Constraints.Select(c => c.Id)), StringComparer.Ordinal);
        while (used.Contains(prefix + n.ToString(CultureInfo.InvariantCulture))) n++;
        return prefix + n.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>D1, D2…: el primer nombre de cota libre.</summary>
    public string NewDimensionName()
    {
        int n = 1;
        while (Constraints.Any(c => c.Name == "D" + n.ToString(CultureInfo.InvariantCulture))) n++;
        return "D" + n.ToString(CultureInfo.InvariantCulture);
    }

    public (double X, double Y) PointOf(string id) => Find(id) is { Kind: SketchEntityKind.Point } p ? (p.X, p.Y) : (0, 0);

    /// <summary>Radio de una circunferencia o de un arco (distancia del centro al inicio).</summary>
    public double RadiusOf(SketchEntity e)
    {
        if (e.Kind == SketchEntityKind.Circle) return e.Radius;
        var (cx, cy) = PointOf(e.A!);
        var (sx, sy) = PointOf(e.B!);
        return Math.Sqrt((sx - cx) * (sx - cx) + (sy - cy) * (sy - cy));
    }

    /// <summary>Copia profunda (las entidades y restricciones son inmutables).</summary>
    public Sketch Clone() => new() { Id = Id, Name = Name, Entities = [.. Entities], Constraints = [.. Constraints] };

    /// <summary>Quita las entidades y todo lo que cuelga de ellas: sus puntos y las restricciones que las nombran.</summary>
    public void Remove(IEnumerable<string> ids)
    {
        var gone = new HashSet<string>(ids, StringComparer.Ordinal);
        foreach (var e in Entities) if (e.Owner is { } o && gone.Contains(o)) gone.Add(e.Id);
        // Un punto propio de una entidad no se borra solo: se va con su dueño.
        foreach (var e in Entities.Where(e => gone.Contains(e.Id) && e.Owner is { } o && !gone.Contains(o)).ToList()) gone.Remove(e.Id);
        Entities.RemoveAll(e => gone.Contains(e.Id));
        Constraints.RemoveAll(c => gone.Contains(c.Id) || c.Refs.Any(gone.Contains));
    }
}

/// <summary>La sección <c>cad</c> que escribía la rama C1 en montaje.json v3; al leerla, las variables pasan a <c>Mechanics.Variables</c> y los bocetos a una pieza modelada.</summary>
public sealed class CadSection
{
    public List<CadVariable> Variables { get; set; } = [];
    public List<Sketch> Sketches { get; set; } = [];
}
