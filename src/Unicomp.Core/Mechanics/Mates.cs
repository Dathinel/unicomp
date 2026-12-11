// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json.Serialization;
using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Mechanics;

/// <summary>
/// Relaciones de ensamblaje (diseno-cad.md §4.6): geométricas (coincidente, paralela, perpendicular, tangente, concéntrica,
/// distancia, ángulo, fija y bloqueo), mecánicas (engranaje, piñón y cremallera, tornillo y leva) y límites de distancia y de ángulo.
/// </summary>
public enum MateKind
{
    Coincident, Parallel, Perpendicular, Tangent, Concentric, Distance, Angle,
    /// <summary>La pieza (su subensamblaje) queda fija en el ensamble: es el suelo.</summary>
    Fixed,
    /// <summary>B queda rígida respecto a A tal como están (el «bloqueo» de SolidWorks; lo proponen las ranuras, el pegado y los tornillos apretados).</summary>
    Lock,
    Gear, RackPinion, Screw, Cam, DistanceLimit, AngleLimit,
}

/// <summary>Qué elemento de la pieza toca la relación: un plano (origen y normal hacia fuera), un eje (punto y dirección) o un punto.</summary>
public enum MateGeometry { Plane, Axis, Point }

/// <summary>
/// Un elemento de una pieza en su marco propio (mm): el plano de una cara, el eje de un cilindro o un punto. Radius es el del
/// cilindro (tangente); Reference, un vector perpendicular al eje que mide su giro (engranaje, tornillo, leva; si falta, uno fijo).
/// Face dice de dónde salió («cara 3», «eje Y») para enseñarlo. La verdad es la cara (D-001), no los números: en una pieza
/// modelada, Topo (la consulta topológica de C2); en una lámina, un perfil o un comercial, MeshFace (la cara, desde 1, de su malla
/// segmentada). <see cref="MateRefresh"/> recalcula Origin, Direction y Radius desde ahí cuando la pieza cambia, y marca Lost si la cara ya no está.
/// </summary>
public sealed record MateRef(string PartId, MateGeometry Kind, Point3d Origin, Point3d Direction)
{
    public double Radius { get; init; }
    public Point3d? Reference { get; init; }
    public string Face { get; init; } = "";
    public Cad.TopoRef? Topo { get; init; }
    public int MeshFace { get; init; }

    /// <summary>La cara de la que salió ya no está en la pieza (lo pone <see cref="MateRefresh"/>; no se guarda).</summary>
    [JsonIgnore]
    public bool Lost { get; init; }

    /// <summary>El eje Y propio de una pieza (el de los comerciales, perfiles y tubos de <c>CommercialMesh</c>).</summary>
    public static MateRef AxisY(string partId) => new(partId, MateGeometry.Axis, default, new Point3d(0, 1, 0)) { Face = "eje Y" };

    /// <summary>El plano por el origen de la pieza normal a su eje Y.</summary>
    public static MateRef PlaneY(string partId, double y = 0, bool down = false) =>
        new(partId, MateGeometry.Plane, new Point3d(0, y, 0), new Point3d(0, down ? -1 : 1, 0)) { Face = down ? "base" : "cara de arriba" };
}

/// <summary>
/// Una relación entre A y B (Fixed solo usa A). Flip cambia la alineación (caras enfrentadas o alineadas) o el lado de una
/// distancia; Value es la distancia (mm), el ángulo (°), la razón del engranaje (z₁/z₂), el radio primitivo del piñón (mm), el
/// avance del tornillo (mm por vuelta) o la excentricidad de la leva (mm); Min y Max, los de un límite; Params, lo demás (el
/// radio de la leva «radius» y el del seguidor «follower»). JointId: la unión de fabricación que la propuso.
/// </summary>
public sealed record Mate(string Id, MateKind Kind, MateRef A, MateRef? B = null)
{
    public string Name { get; init; } = "";
    public bool Flip { get; init; }
    public Expr? Value { get; init; }
    public Expr? Min { get; init; }
    public Expr? Max { get; init; }
    public IReadOnlyDictionary<string, Expr>? Params { get; init; }
    public bool Suppressed { get; init; }
    public string? JointId { get; init; }

    /// <summary>Las piezas que toca.</summary>
    public IEnumerable<string> Parts => B is null ? [A.PartId] : [A.PartId, B.PartId];

    [JsonIgnore]
    public IEnumerable<MateRef> Refs => B is null ? [A] : [A, B];

    /// <summary>Un límite no quita grados de libertad: solo frena el movimiento al llegar.</summary>
    public bool IsLimit => Kind is MateKind.DistanceLimit or MateKind.AngleLimit;
}
