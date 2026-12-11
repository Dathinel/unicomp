// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Unicomp.Core.Cad;

public sealed record SheetKRow(double MaxROverT, double K);

public sealed record SheetRadiusRow(double MaxThickness, double Radius);

/// <summary>Una fila de build\chapa.json: el factor K por R/T y el radio interior mínimo por espesor de un material, con su fuente.</summary>
public sealed record SheetMaterial(string MaterialId, IReadOnlyList<SheetKRow> KFactor, IReadOnlyList<SheetRadiusRow> MinRadius)
{
    public string Confidence { get; init; } = "aprox";
    public string Source { get; init; } = "";
    public string Note { get; init; } = "";
}

public sealed class SheetTableFile
{
    public int Version { get; set; }
    public double DefaultK { get; set; } = 0.44;
    public List<SheetMaterial> Materials { get; set; } = [];
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(SheetTableFile))]
internal sealed partial class SheetTableJsonContext : JsonSerializerContext;

/// <summary>
/// La tabla de chapa (diseno-cad.md §5.2): factor K y radio mínimo por material y espesor, de build\chapa.json (incrustado). Sin fila
/// para el material, K es el de por defecto (0,44) y no hay radio mínimo que comprobar.
/// </summary>
public sealed class SheetTable
{
    private SheetTable(SheetTableFile file) => File = file;

    public SheetTableFile File { get; }

    public static SheetTable Default { get; } = Load();

    public double DefaultK => File.DefaultK;

    public SheetMaterial? Find(string? materialId) => materialId is null ? null : File.Materials.FirstOrDefault(m => m.MaterialId == materialId);

    /// <summary>K para el material con ese radio interior y espesor: la primera fila con R/T ≤ su tope.</summary>
    public double K(string? materialId, double radius, double thickness)
    {
        if (Find(materialId) is not { KFactor.Count: > 0 } m || thickness <= 0) return DefaultK;
        double ratio = radius / thickness;
        return (m.KFactor.FirstOrDefault(r => ratio <= r.MaxROverT + 1e-12) ?? m.KFactor[^1]).K;
    }

    /// <summary>El radio interior mínimo para el espesor (null: sin dato).</summary>
    public double? MinRadius(string? materialId, double thickness)
    {
        if (Find(materialId) is not { MinRadius.Count: > 0 } m) return null;
        if (m.MinRadius.FirstOrDefault(r => thickness <= r.MaxThickness + 1e-9) is { } row) return row.Radius;
        // Más grueso que la tabla: el mismo R/T que su último escalón (no el radio de una chapa más fina, que se agrietaría).
        var last = m.MinRadius[^1];
        return last.Radius * thickness / last.MaxThickness;
    }

    public static SheetTable Parse(string json)
    {
        var file = JsonSerializer.Deserialize(json, SheetTableJsonContext.Default.SheetTableFile) ?? throw new JsonException("chapa.json vacío.");
        if (file.Materials is null || file.DefaultK is <= 0 or > 0.5) throw new JsonException("chapa.json: falta «materials» o «defaultK» no está entre 0 y 0,5.");
        foreach (var m in file.Materials)
        {
            if (m is null || string.IsNullOrWhiteSpace(m.MaterialId) || string.IsNullOrWhiteSpace(m.Source) || m.KFactor is null || m.MinRadius is null)
                throw new JsonException("chapa.json: una fila sin material, fuente o tablas.");
            if (m.KFactor.Any(r => r is null || r.K is <= 0 or > 0.5) || !Increasing(m.KFactor.Select(r => r.MaxROverT)) || !Increasing(m.MinRadius.Select(r => r.MaxThickness)) || m.MinRadius.Any(r => r.Radius < 0))
                throw new JsonException($"chapa.json: las tablas de {m.MaterialId} no son crecientes o tienen un K fuera de (0, 0,5].");
        }
        return new SheetTable(file);
    }

    private static bool Increasing(IEnumerable<double> values)
    {
        double last = double.NegativeInfinity;
        foreach (double v in values)
        {
            if (v <= last) return false;
            last = v;
        }
        return true;
    }

    private static SheetTable Load()
    {
        using var stream = typeof(SheetTable).Assembly.GetManifestResourceStream("chapa.json") ?? throw new InvalidDataException("Falta chapa.json en Unicomp.Core.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }
}
