// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Cad;

/// <summary>Estado de una operación en el árbol (diseno-cad.md §4.2).</summary>
public enum FeatureStatus
{
    Ok,
    /// <summary>Ámbar: una referencia se resolvió por parecido geométrico.</summary>
    Warning,
    /// <summary>Roja: la operación falló (o es de una versión más nueva); las de después quedan suprimidas hasta arreglarla.</summary>
    Error,
    Suppressed,
    /// <summary>Detrás de la barra de retroceso.</summary>
    RolledBack,
    /// <summary>Detrás de una operación en rojo.</summary>
    Blocked,
}

/// <summary>
/// Nombre topológico de una cara (§4.3): la operación que la creó, su papel (<c>side</c>, <c>cap-start</c>, <c>cap-end</c>,
/// <c>fillet</c>…), la entidad de la que sale (un tramo del boceto <c>S2.L4</c>, la arista redondeada…) y la copia de un patrón.
/// </summary>
public readonly record struct TopoName(string Feature, string Role, string? Entity = null, int Instance = 0)
{
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Feature}:{Role}:{Entity}#{Instance}");

    public bool Matches(TopoRef r) =>
        (r.Feature is null || r.Feature == Feature) && (r.Role is null || r.Role == Role) && (r.Entity is null || r.Entity == Entity) && r.Instance == Instance;

    public TopoRef ToRef() => new() { Feature = Feature, Role = Role, Entity = Entity, Instance = Instance };
}

/// <summary>Un sólido con el nombre de cada una de sus caras (Names[i − 1] es la cara i).</summary>
public sealed record NamedShape(Solid Shape, TopoName[] Names);

/// <summary>Lo que dejó una operación al regenerar: el cuerpo de la pieza tras ella, su herramienta (para los patrones) y su geometría de referencia.</summary>
public sealed class FeatureResult
{
    public required string FeatureId { get; init; }
    public required string Hash { get; init; }
    public FeatureStatus Status { get; init; }
    public string? Message { get; init; }
    /// <summary>El cuerpo tras la operación (null si aún no hay sólido).</summary>
    public NamedShape? Body { get; init; }
    /// <summary>El sólido que la operación sumó o restó, para repetirla en un patrón.</summary>
    public NamedShape? Tool { get; init; }
    public BooleanOp ToolOp { get; init; }
    public Frame3d? Plane { get; init; }
    public (Point3d Point, Point3d Direction)? Axis { get; init; }
    public Point3d? Point { get; init; }
    /// <summary>El boceto ya resuelto, si la operación es un boceto.</summary>
    public Sketch? Sketch { get; init; }
    /// <summary>Notas para el plano o el inspector (rosca cosmética M3 × 0,5, profundidad…).</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];
    /// <summary>Restaurado de la caché del .unicomp: solo trae el cuerpo y las notas (ni herramienta ni geometría de referencia).</summary>
    public bool FromFile { get; init; }
    /// <summary>Las láminas tras la operación, si es de lámina o chapa (§5); las demás la heredan al regenerar.</summary>
    public SheetState? Sheet { get; init; }
    /// <summary>Los desarrollos que dejó «Desplegar» (calculados sobre el cuerpo de antes, el doblado).</summary>
    public IReadOnlyList<SheetFlat>? Flats { get; init; }
}

/// <summary>Resultado de regenerar una pieza: una fila por operación, el cuerpo final y cuántas se recalcularon de verdad.</summary>
public sealed class PartResult
{
    public required IReadOnlyList<FeatureResult> Features { get; init; }
    public NamedShape? Body { get; init; }
    /// <summary>Operaciones que se calcularon (las demás salieron de la caché por su huella).</summary>
    public int Rebuilt { get; init; }
    public TimeSpan Elapsed { get; init; }
    /// <summary>La huella de la última operación que cuenta: con ella se guarda la caché del .unicomp.</summary>
    public string FinalHash { get; init; } = "";
    /// <summary>La huella de la última operación de sólido: con ella va el cuerpo en la caché del .unicomp.</summary>
    public string BodyHash { get; init; } = "";
    /// <summary>Los desarrollos de las piezas de lámina o chapa (diseno-cad.md §5), con lo que se cortó después: van al láser y al plano.</summary>
    public IReadOnlyList<SheetFlat> Flats { get; init; } = [];

    public FeatureResult? Of(string featureId) => Features.FirstOrDefault(f => f.FeatureId == featureId);

    /// <summary>La primera operación en rojo (F4), o null.</summary>
    public FeatureResult? FirstError => Features.FirstOrDefault(f => f.Status == FeatureStatus.Error);

    public bool Blocks => Features.Any(f => f.Status is FeatureStatus.Error or FeatureStatus.Warning or FeatureStatus.Blocked);
}

/// <summary>Una operación que no se pudo hacer, con el motivo en español para el árbol.</summary>
public sealed class FeatureException : Exception
{
    public FeatureException() : base("La operación no se pudo hacer.") { }
    public FeatureException(string message) : base(message) { }
    public FeatureException(string message, Exception inner) : base(message, inner) { }
}
