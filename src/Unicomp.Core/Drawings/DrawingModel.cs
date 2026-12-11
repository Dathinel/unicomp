// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Drawings;

/// <summary>Formatos de la serie A de ISO 5457 (NTC 1687): A4 en vertical, A3 a A1 en horizontal.</summary>
public enum PaperSize { A4, A3, A2, A1 }

public enum DimensionKind { Horizontal, Vertical, Diameter, Radius }

/// <summary>
/// Una cota del plano que el alumno tocó (diseno-mecanica.md §7.3): una automática movida, con otra tolerancia, o una nueva. Las
/// automáticas sin tocar no se guardan: se rehacen con la pieza. <see cref="Anchors"/> son referencias a la geometría de la vista
/// (<c>ViewFeatures</c>): «ext:xmin»; «n:pc1@x,y,r», una circunferencia o un arco con nombre (el círculo 1 del perfil de la lámina, la
/// entidad «S1.C3» del boceto de una modelada), que se sigue aunque se mueva (las coordenadas tras la @ solo dicen dónde estaba);
/// «c:x,y,r», «a:x,y,r» y «p:x,y», por posición, para lo que no tiene nombre (mallas, aristas de HLR sin entidad de boceto); o
/// «sk:F2:C5» y «ex:F3», las cotas del boceto y de la extrusión. Si una deja de existir, la cota queda huérfana, en rojo, y el plano no
/// se exporta.
/// </summary>
public sealed record DrawingDimension(string Id, string View, DimensionKind Kind, IReadOnlyList<string> Anchors)
{
    /// <summary>La automática de la que salió (para no repetirla al regenerar), o null si la añadió el alumno.</summary>
    public string? AutoKey { get; init; }
    /// <summary>Distancia de la línea de cota al contorno de la vista, en mm del papel (0: la del acomodo automático).</summary>
    public double Offset { get; init; }
    /// <summary>Lado de la vista en el que va una lineal («below», «above», «left», «right»); null: el de su clave.</summary>
    public string? Side { get; init; }
    /// <summary>«±0.1», «+0.1/-0.05», un ajuste ISO 286 («H7», «k6») o null para la tolerancia general.</summary>
    public string? Tolerance { get; init; }
    /// <summary>Delante del valor: «4×» en una repetición.</summary>
    public string Prefix { get; init; } = "";
    /// <summary>Lo que medía la última vez que se tocó: solo para decir cuál era si queda huérfana.</summary>
    public double Value { get; init; }
}

/// <summary>
/// Campos del cajetín (ISO 7200, NTC 1914). Ninguno se llena con datos del perfil del equipo: el autor es un alias que escribe el alumno
/// (diseno-mecanica.md §7.4), y Revisó, Aprobó y el propietario se quedan en blanco si nadie los escribe.
/// </summary>
public sealed record TitleBlockFields
{
    public string Title { get; init; } = "";
    /// <summary>Número de identificación del plano.</summary>
    public string Number { get; init; } = "";
    /// <summary>Dibujó: el alias del autor (nunca el nombre del perfil de Windows).</summary>
    public string Author { get; init; } = "";
    public string Checked { get; init; } = "";
    public string Approved { get; init; } = "";
    /// <summary>Propietario legal: institución o empresa.</summary>
    public string Owner { get; init; } = "";
    public string Revision { get; init; } = "A";
    /// <summary>Fecha de emisión (AAAA-MM-DD, ISO 8601, como pide ISO 7200).</summary>
    public string Date { get; init; } = "";
    public string Status { get; init; } = "En elaboración";
}

/// <summary>
/// Un plano (diseno-mecanica.md §2.2 Sheets y §7): la pieza (o null en el de conjunto), formato y escala (null: los elige el acomodo),
/// qué vistas lleva, el cajetín, lo que se confirma antes de exportar y las cotas tocadas a mano.
/// </summary>
public sealed record DrawingSheet(string Id, string? PartId)
{
    /// <summary>
    /// En un plano de conjunto (PartId null), el subconjunto que dibuja: las piezas cuyo grupo es este o empieza por «este:» («Carro»
    /// toma «Carro: chasis», «Carro: cuna»…); null, todo el montaje.
    /// </summary>
    public string? Group { get; init; }
    public PaperSize? Paper { get; init; }
    /// <summary>Escala como factor (0,5 = 1:2); null: la mayor de ISO 5455 que quepa.</summary>
    public double? Scale { get; init; }
    /// <summary>Eje de la pieza que mira al observador en el alzado: z, -z, x, -x, y o -y.</summary>
    public string Front { get; init; } = "z";
    public bool TopView { get; init; } = true;
    public bool SideView { get; init; } = true;
    public bool Isometric { get; init; } = true;
    public TitleBlockFields Fields { get; init; } = new();
    /// <summary>
    /// Lo que el alumno ya confirmó en el diálogo «antes de exportar» (campos de <see cref="DrawingQuestions"/>: espesor, cantidad, kerf,
    /// relleno…). Solo el «sí»: los valores viven en la pieza y en el montaje (D-001, D-018), nunca en el plano.
    /// </summary>
    public IReadOnlyList<string> Confirmed { get; init; } = [];
    /// <summary>Tolerancia general («ISO 2768-m»); null: aún no confirmada (se propone la del montaje).</summary>
    public string? GeneralTolerance { get; init; }
    /// <summary>Rugosidad Ra general en µm (ISO 1302); null: sin exigencia, solo el acabado en texto.</summary>
    public double? Roughness { get; init; }
    public string Notes { get; init; } = "";
    public IReadOnlyList<DrawingDimension> Dimensions { get; init; } = [];
    /// <summary>Claves de las automáticas que el alumno borró: no vuelven al regenerar.</summary>
    public IReadOnlyList<string> Suppressed { get; init; } = [];

    public static readonly IReadOnlyList<string> Fronts = ["z", "-z", "x", "-x", "y", "-y"];
    public static readonly IReadOnlyList<string> Sides = ["below", "above", "left", "right"];

    /// <summary>Lo primero que no vale del plano (al leer montaje.json y antes de cada edición), o null.</summary>
    public string? Problem()
    {
        static bool Positive(double v) => double.IsFinite(v) && v > 0;
        if (Group is not null && (PartId is not null || Group.Trim().Length == 0)) return $"plano {Id}: «group» solo va en un plano de conjunto y no puede estar vacío.";
        if (Scale is { } s && !(Positive(s) && s <= 1000)) return $"plano {Id}: «scale» tiene que ser un factor mayor que 0 (vale {s}).";
        if (Paper is { } p && !Enum.IsDefined(p)) return $"plano {Id}: «paper» desconocido.";
        if (!Fronts.Contains(Front)) return $"plano {Id}: «front» tiene que ser z, -z, x, -x, y o -y (vale «{Front}»).";
        if (Roughness is { } ra && !Positive(ra)) return $"plano {Id}: «roughness» tiene que ser mayor que 0 µm.";
        foreach (var d in Dimensions)
        {
            if (!double.IsFinite(d.Value)) return $"plano {Id}, cota {d.Id}: «value» no es un número.";
            if (!double.IsFinite(d.Offset) || d.Offset < 0 || d.Offset > 500) return $"plano {Id}, cota {d.Id}: «offset» tiene que estar entre 0 y 500 mm.";
            if (d.Side is { } side && !Sides.Contains(side)) return $"plano {Id}, cota {d.Id}: «side» desconocido («{side}»).";
            if (!Enum.IsDefined(d.Kind)) return $"plano {Id}, cota {d.Id}: «kind» desconocido.";
        }
        if (Dimensions.Select(d => d.Id).Distinct(StringComparer.Ordinal).Count() != Dimensions.Count) return $"plano {Id}: dos cotas con el mismo id.";
        return null;
    }
}
