namespace Unicomp.Core.Drawings;

/// <summary>Formatos de la serie A de ISO 5457 (NTC 1687): A4 en vertical, A3 a A1 en horizontal.</summary>
public enum PaperSize { A4, A3, A2, A1 }

public enum DimensionKind { Horizontal, Vertical, Diameter, Radius }

/// <summary>
/// Una cota del plano que el alumno tocó (diseno-mecanica.md §7.3): una automática movida, con otra tolerancia, o una nueva. Las
/// automáticas sin tocar no se guardan: se rehacen con la pieza. <see cref="Anchors"/> son referencias a la geometría de la vista
/// (<c>ViewFeatures</c>): «ext:xmin», «c:x,y,r» (circunferencia), «a:x,y,r» (arco), «p:x,y» (vértice) o «sk:F2:C5» (la cota
/// del boceto); si una deja de existir, la cota queda huérfana, en rojo, y el plano no se exporta.
/// </summary>
public sealed record DrawingDimension(string Id, string View, DimensionKind Kind, IReadOnlyList<string> Anchors)
{
    /// <summary>La automática de la que salió (para no repetirla al regenerar), o null si la añadió el alumno.</summary>
    public string? AutoKey { get; init; }
    /// <summary>Distancia de la línea de cota al contorno de la vista, en mm del papel (0: la del acomodo automático).</summary>
    public double Offset { get; init; }
    /// <summary>«±0.1», «+0.1/-0.05», un ajuste ISO 286 («H7», «k6») o null para la tolerancia general.</summary>
    public string? Tolerance { get; init; }
    /// <summary>Delante del valor: «4×» en una repetición.</summary>
    public string Prefix { get; init; } = "";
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
    public PaperSize? Paper { get; init; }
    /// <summary>Escala como factor (0,5 = 1:2); null: la mayor de ISO 5455 que quepa.</summary>
    public double? Scale { get; init; }
    /// <summary>Eje de la pieza que mira al observador en el alzado: z, -z, x, -x, y o -y.</summary>
    public string Front { get; init; } = "z";
    public bool TopView { get; init; } = true;
    public bool SideView { get; init; } = true;
    public bool Isometric { get; init; } = true;
    public TitleBlockFields Fields { get; init; } = new();
    /// <summary>Espesor real medido de la lámina (mm), confirmado antes de exportar.</summary>
    public double? MeasuredThickness { get; init; }
    /// <summary>Cantidad del plano, confirmada antes de exportar (sale de la pieza).</summary>
    public int? Quantity { get; init; }
    /// <summary>Tolerancia general («ISO 2768-m»); null: aún no confirmada (se propone la del montaje).</summary>
    public string? GeneralTolerance { get; init; }
    /// <summary>Rugosidad Ra general en µm (ISO 1302); null: sin exigencia, solo el acabado en texto.</summary>
    public double? Roughness { get; init; }
    public string Notes { get; init; } = "";
    public IReadOnlyList<DrawingDimension> Dimensions { get; init; } = [];
    /// <summary>Claves de las automáticas que el alumno borró: no vuelven al regenerar.</summary>
    public IReadOnlyList<string> Suppressed { get; init; } = [];
}
