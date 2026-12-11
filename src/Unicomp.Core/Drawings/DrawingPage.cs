// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Drawings;

/// <summary>Dónde quedó una vista en el papel: su origen (el 0,0 de la pieza), la escala y su caja en mm del papel.</summary>
public sealed record PlacedView(string Name, Pt Origin, double Scale, Pt Min, Pt Max)
{
    public Pt ToPaper(Pt p) => new(Origin.X + p.X * Scale, Origin.Y + p.Y * Scale);
}

/// <summary>Un plano ya compuesto: el dibujo del papel, lo huérfano en rojo aparte y las cotas con su caja (para elegirlas con el ratón).</summary>
public sealed class DrawingPage
{
    public required PaperSize Paper { get; init; }
    public required double Scale { get; init; }
    public required Drawing2D Content { get; init; }
    /// <summary>Lo que va en rojo (cotas huérfanas): solo en pantalla; el plano no se exporta mientras haya algo.</summary>
    public Drawing2D Errors { get; init; } = new();
    public IReadOnlyList<ResolvedDimension> Dimensions { get; init; } = [];
    /// <summary>Caja en el papel del texto de cada cota (por Id).</summary>
    public IReadOnlyDictionary<string, (Pt Min, Pt Max)> DimensionBoxes { get; init; } = new Dictionary<string, (Pt, Pt)>();
    public IReadOnlyList<PlacedView> Views { get; init; } = [];
    public IReadOnlyList<string> Orphans { get; init; } = [];
    public TitleBlockData Title { get; init; } = new();
    /// <summary>En un plano de conjunto, de dónde sale su explosionado y cuánto aparta («explosionado del montaje: 13 pasos…»).</summary>
    public string Explosion { get; init; } = "";
    /// <summary>En un plano de conjunto, sus marcas de referencia tal como se dibujaron.</summary>
    public IReadOnlyList<Balloon> Balloons { get; init; } = [];
    /// <summary>
    /// Avisos que no impiden exportar: en un plano de conjunto, las piezas que no llevan marca en esta vista (tapadas del todo) o cuya
    /// marca no encontró sitio libre.
    /// </summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
    /// <summary>En un plano de conjunto, qué pieza se ve en cada punto del papel (lo que comprueban las pruebas de las marcas).</summary>
    internal PickBuffer? Picks { get; init; }

    public (double Width, double Height) Size => SheetFormat.Size(Paper);

    public static string ScaleText(double s) => s >= 1
        ? $"{s.ToString("0.##", CultureInfo.InvariantCulture)}:1"
        : $"1:{(1 / s).ToString("0.##", CultureInfo.InvariantCulture)}";
}

/// <summary>Una cota ya resuelta en su vista: los puntos medidos (o el centro y el radio), el valor y si quedó huérfana.</summary>
public sealed record ResolvedDimension(string Id, string? AutoKey, string View, DimensionKind Kind, Pt A, Pt B, double Value, double Radius)
{
    public string Prefix { get; init; } = "";
    public string? Tolerance { get; init; }
    public double Offset { get; init; }
    public bool Orphan { get; init; }
    public bool Manual { get; init; }

    /// <summary>Lado de la vista: «below», «above», «left» o «right» (lineales).</summary>
    public string Side { get; init; } = "below";

    /// <summary>Las anclas con las que se resolvió (se guardan tal cual si el alumno la toca).</summary>
    public IReadOnlyList<string> Anchors { get; init; } = [];

    public string Text()
    {
        string v = Value.ToString("0.##", SpanishNumbers.Culture);
        string body = Kind switch
        {
            DimensionKind.Diameter => "Ø" + v,
            DimensionKind.Radius => "R" + v,
            _ => v,
        };
        string tol;
        try
        {
            tol = ToleranceText.Format(Tolerance, Value);
        }
        catch (FormatException)
        {
            tol = "(?)";
        }
        return Prefix + body + (tol.Length > 0 ? " " + tol : "");
    }
}
