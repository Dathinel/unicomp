// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Unicomp.Core.Mechanics;

/// <summary>Criterio de falla de diseno-mecanica.md §5.1: Ductile contra Sy, Brittle contra Su (Rankine), Printed con los admisibles de FDM.</summary>
public enum MaterialKind { Ductile, Brittle, Printed }

/// <summary>Dato: sale de la ficha citada. Approximate: falta verificarlo; deja exportar con aviso ámbar (§8).</summary>
public enum Confidence
{
    [JsonStringEnumMemberName("dato")] Datasheet,
    [JsonStringEnumMemberName("aprox")] Approximate,
}

/// <summary>
/// Fila de materiales.json: densidad en kg/m³, módulo y resistencias en MPa (null = sin dato); SyZ y SuZ son entre capas en FDM.
/// Ect es la resistencia al aplastamiento de canto del cartón (kN/m = N/mm, ISO 3037) y Foldable dice si se dobla por una línea marcada.
/// </summary>
public sealed record Material(string Id, string Name, MaterialKind Kind, double Density, double? E = null, double? Sy = null, double? Su = null,
    double? SyZ = null, double? SuZ = null, string Formats = "", Confidence Confidence = Confidence.Approximate, string Source = "", string Note = "")
{
    public double? Ect { get; init; }
    public bool Foldable { get; init; }
    /// <summary>Plásticos: temperatura máxima con carga (°C), lejos de la Tg (esfuerzos.py: 45 °C en PLA).</summary>
    public double? MaxLoadedTemperature { get; init; }
    /// <summary>Confianza de MaxLoadedTemperature si no es la del material (la temperatura de PETG y ABS sale de la HDT con margen: aprox).</summary>
    public Confidence? MaxLoadedTemperatureConfidence { get; init; }
    /// <summary>Coeficiente de Poisson para los elementos finitos (§5.2); null: el típico de su clase (<c>FemMaterial.Poisson</c>).</summary>
    public double? Poisson { get; init; }
    /// <summary>Reflectancia difusa en el infrarrojo cercano (850–940 nm, 0..1) para los sensores ópticos y de rango (F5, §5.3); null: 0,5 con aviso.</summary>
    public double? Reflectance { get; init; }
    public string? ReflectanceSource { get; init; }
    public string? ReflectanceNote { get; init; }
}

/// <summary>
/// Contacto en seco entre dos materiales (sin orden) para la física (diseno-micros-fisica.md §5.2): Friction es el μ cinético que usa
/// el motor, StaticFriction el estático (informativo) y Restitution la del choque a ~1 m/s.
/// </summary>
public sealed record MaterialPair(string A, string B, double Friction, double StaticFriction, double Restitution,
    Confidence Confidence = Confidence.Approximate, string Source = "", string Note = "")
{
    public bool Joins(string a, string b) => (A == a && B == b) || (A == b && B == a);
}

public sealed record MaterialLibrary(int Version, IReadOnlyList<Material> Materials)
{
    /// <summary>Los pares de fricción y restitución (F5); un par sin fila usa la media geométrica de la fricción y la mayor restitución.</summary>
    public IReadOnlyList<MaterialPair> Pairs { get; init; } = [];

    public Material? Find(string id) => Materials.FirstOrDefault(m => m.Id == id);

    public MaterialPair? Pair(string a, string b) => Pairs.FirstOrDefault(p => p.Joins(a, b));

    /// <summary>Los de la biblioteca con los propios del proyecto encima (los mismos ids se sobrescriben; los nuevos van al final).</summary>
    public MaterialLibrary With(IReadOnlyCollection<Material> own)
    {
        ArgumentNullException.ThrowIfNull(own);
        var ids = own.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
        return this with { Materials = [.. Materials.Where(m => !ids.Contains(m.Id)), .. own] };
    }
}

public sealed record ThreadRow(string Size, double D, double Pitch, double StressArea, double ProofLoad88, Confidence Confidence = Confidence.Datasheet);

public sealed record ThreadTable(string Source, string Note, IReadOnlyList<ThreadRow> Rows);

/// <summary>Allen (DIN 912), hexagonal (DIN 933), alomada en cruz (DIN 7985) y prisionero sin cabeza (DIN 916).</summary>
public enum BoltHead { SocketCap, Hex, Pan, SetScrew }

/// <summary>Una talla de tornillo: cabeza (HeadDiameter null en la hexagonal: sale de la llave), llave y largos de serie en mm.</summary>
public sealed record BoltSize(string Size, double? HeadDiameter, double HeadHeight, double Key, IReadOnlyList<double> Lengths);

public sealed record BoltSeries(string Standard, string Equivalent, BoltHead Head, string MaterialId, IReadOnlyList<BoltSize> Sizes,
    Confidence Confidence = Confidence.Datasheet, string Source = "", string Note = "");

public sealed record NutSize(string Size, double Key, double Height);

public sealed record NutSeries(string Standard, string Equivalent, string MaterialId, IReadOnlyList<NutSize> Sizes,
    Confidence Confidence = Confidence.Datasheet, string Source = "", string Note = "");

public sealed record WasherSize(string Size, double Inner, double Outer, double Thickness);

public sealed record WasherSeries(string Standard, string Equivalent, string MaterialId, IReadOnlyList<WasherSize> Sizes,
    Confidence Confidence = Confidence.Datasheet, string Source = "", string Note = "");

/// <summary>Rodamiento rígido de bolas: d × D × B en mm, capacidades C y C0 en N y velocidad límite en r/min (null = sin dato).</summary>
public sealed record Bearing(string Designation, double Bore, double Outer, double Width, double C, double C0, double MassGrams,
    Confidence Confidence = Confidence.Datasheet, string Source = "", string Note = "")
{
    public double? LimitingSpeed { get; init; }
}

public sealed record MagnetGrade(string Grade, double BrMin, double BrMax);

public sealed record DiscMagnet(string Designation, double Diameter, double Height, string Grade, double AdhesionN, double ShearN, double MassGrams,
    Confidence Confidence = Confidence.Datasheet, string Source = "", string Note = "");

public sealed record MagnetTable(string Source, IReadOnlyList<MagnetGrade> Grades, IReadOnlyList<DiscMagnet> Discs);

/// <summary>Separador hexagonal: hembra-hembra (Male = false) o macho-hembra con el macho de MaleLength mm.</summary>
public sealed record Standoff(string Designation, string Size, double Key, double Length, bool Male, double MaleLength);

public sealed record StandoffSeries(string Standard, string Equivalent, string MaterialId, IReadOnlyList<Standoff> Sizes,
    Confidence Confidence = Confidence.Approximate, string Source = "", string Note = "");

public enum ItemShape { Box, Cylinder }

/// <summary>
/// Comercial sin tabla de tallas (prioridad 3: chumacera, resorte, rueda loca, acople): masa, caja o cilindro (Size en mm: x, y, alto) y,
/// si lo hay, el modelo de la biblioteca 3D (Model, relativo a la carpeta de la biblioteca).
/// </summary>
public sealed record CommercialItem(string Id, string Name, string Family, string MaterialId, double MassGrams, ItemShape Shape, IReadOnlyList<double> Size,
    string? Model = null, Confidence Confidence = Confidence.Approximate, string Source = "", string Note = "");

public enum ProfileShape { Rod, Tube }

/// <summary>Perfil que se corta a un largo: Ø exterior y pared en mm (0 en una varilla maciza).</summary>
public sealed record StockProfile(string Id, string Name, ProfileShape Shape, double Outer, double Wall, string MaterialId,
    Confidence Confidence = Confidence.Datasheet, string Source = "", string Note = "");

/// <summary>
/// comerciales.json (diseno-mecanica.md §4). Los ids de catálogo son «DIN912-M3x10», «DIN7985-M3x8», «DIN916-M3x6», «DIN934-M3», «DIN985-M3»,
/// «DIN125-M8», «608-2Z», «S-05-03-N», «M3x10-HH» (separador), el id de un perfil y el de un artículo («KFL08»).
/// </summary>
public sealed record CommercialLibrary(int Version, ThreadTable Threads, IReadOnlyList<BoltSeries> Bolts, NutSeries Nuts, WasherSeries Washers,
    IReadOnlyList<Bearing> Bearings, MagnetTable Magnets, IReadOnlyList<StockProfile> Profiles)
{
    /// <summary>Tuercas autoblocantes DIN 985 (prioridad 2).</summary>
    public NutSeries? LockNuts { get; init; }
    public StandoffSeries? Standoffs { get; init; }
    public IReadOnlyList<CommercialItem> Items { get; init; } = [];

    public ThreadRow Thread(string size) =>
        Threads.Rows.FirstOrDefault(r => r.Size == size) ?? throw new KeyNotFoundException($"comerciales.json no tiene la rosca {size}.");

    /// <summary>«DIN 912» → «DIN912», como en los ids de catálogo.</summary>
    public static string Code(string standard) => standard.Replace(" ", "", StringComparison.Ordinal);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(MaterialLibrary))]
[JsonSerializable(typeof(CommercialLibrary))]
public sealed partial class MechanicsLibraryJsonContext : JsonSerializerContext;

/// <summary>Lee build\materiales.json y build\comerciales.json (copiados a dist\biblioteca por exportar-biblioteca.py).</summary>
public static class MechanicsLibraryJson
{
    public static MaterialLibrary ReadMaterials(string json)
    {
        var m = JsonSerializer.Deserialize(json, MechanicsLibraryJsonContext.Default.MaterialLibrary) ?? throw new JsonException("materiales.json vacío.");
        if (m.Materials is null || m.Materials.Contains(null!)) throw new JsonException("materiales.json sin «materials» o con una fila null.");
        // Una biblioteca de antes de F5 no trae «pairs».
        if (m.Pairs is null) m = m with { Pairs = [] };
        if (m.Pairs.Contains(null!)) throw new JsonException("materiales.json con una fila null en «pairs».");
        foreach (var p in m.Pairs)
            if (p.A is null || p.B is null || !(p.Friction >= 0 && p.Friction <= 2) || !(p.Restitution >= 0 && p.Restitution <= 1))
                throw new JsonException($"materiales.json: el par {p.A}–{p.B} no vale (fricción entre 0 y 2, restitución entre 0 y 1).");
        return m;
    }

    public static CommercialLibrary ReadCommercials(string json)
    {
        var c = JsonSerializer.Deserialize(json, MechanicsLibraryJsonContext.Default.CommercialLibrary) ?? throw new JsonException("comerciales.json vacío.");
        if (c.Threads is null || c.Bolts is null || c.Nuts is null || c.Washers is null || c.Bearings is null || c.Magnets is null || c.Profiles is null || c.Items is null || c.Items.Contains(null!))
            throw new JsonException("comerciales.json: le falta una tabla.");
        return c;
    }
}
