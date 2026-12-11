// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Cad;

/// <summary>Una fila de build\agujeros.json: las medidas de una métrica ISO para cada tipo de agujero, con su fuente.</summary>
public sealed record HoleSize(string Size, double D, double Pitch)
{
    public double ClearanceFine { get; init; }
    public double ClearanceMedium { get; init; }
    public double ClearanceCoarse { get; init; }
    public double TapDrill { get; init; }
    public double Counterbore { get; init; }
    public double CounterboreDepth { get; init; }
    public double Head { get; init; }
    public double HeadHeight { get; init; }
    public double Countersink { get; init; }
    public double NutWidth { get; init; }
    public double NutHeight { get; init; }
    public double Insert { get; init; }
    public double InsertDepth { get; init; }
    public double SelfTapping { get; init; }
    public string Source { get; init; } = "";
}

public sealed class HoleTableFile
{
    public string Nota { get; set; } = "";
    public List<HoleSize> Rows { get; set; } = [];
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(HoleTableFile))]
internal sealed partial class HoleTableJsonContext : JsonSerializerContext;

/// <summary>El perfil de un agujero para revolucionar (u radial, v hacia dentro del material) y lo que va al plano.</summary>
public sealed record HoleGeometry(IReadOnlyList<NamedSegment> Profile, IReadOnlyList<string> Notes, double? NutAcrossFlats = null, double NutDepth = 0);

/// <summary>
/// El asistente de agujeros (diseno-cad.md §4.1): pasante ISO 273 (fino, medio o basto), caja para DIN 912 / ISO 4762,
/// avellanado a 90° para ISO 10642, roscado (broca d − P, rosca cosmética o modelada) y, para FDM, alojamiento de tuerca, inserto
/// térmico y autorroscante. Las medidas vienen de build\agujeros.json, incrustado en el ensamblado.
/// </summary>
public sealed class HoleTable
{
    /// <summary>Holgura del alojamiento de tuerca impreso (mm) si la operación no da la suya («nutClearance»: 2*holgura_ajuste en las piezas impresas, C7).</summary>
    public const double NutClearance = 0.3;

    private const double Above = 0.5;

    private HoleTable(List<HoleSize> rows) => Rows = rows;

    public IReadOnlyList<HoleSize> Rows { get; }

    public static HoleTable Default { get; } = Load();

    public HoleSize? Find(string size) => Rows.FirstOrDefault(r => string.Equals(r.Size, size, StringComparison.OrdinalIgnoreCase));

    /// <summary>La designación ISO 965 de una rosca métrica, «M10×1,5»: la misma en el asistente y en la operación Rosca (las leen los planos).</summary>
    public static string ThreadDesignation(string size, double pitch) => $"{size}×{pitch.ToString("0.###", SpanishNumbers.Culture)}";

    public static HoleTable Parse(string json)
    {
        var file = JsonSerializer.Deserialize(json, HoleTableJsonContext.Default.HoleTableFile) ?? throw new JsonException("agujeros.json vacío.");
        foreach (var r in file.Rows)
            if (r.D <= 0 || r.Pitch <= 0 || r.ClearanceFine < r.D || r.ClearanceMedium < r.ClearanceFine || r.ClearanceCoarse < r.ClearanceMedium || r.TapDrill >= r.D || string.IsNullOrWhiteSpace(r.Source))
                throw new JsonException($"agujeros.json: la fila {r.Size} no es coherente o no dice su fuente.");
        return new HoleTable(file.Rows);
    }

    private static HoleTable Load()
    {
        using var stream = typeof(HoleTable).Assembly.GetManifestResourceStream("agujeros.json") ?? throw new InvalidDataException("Falta agujeros.json en Unicomp.Core.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    /// <summary>
    /// El perfil del agujero <paramref name="type"/> (clearance, tapped, counterbore, countersink, nutTrap, heatInsert, selfTapping)
    /// hasta <paramref name="depth"/> mm; si es ciego, con punta de broca de 118°.
    /// </summary>
    public static HoleGeometry Geometry(HoleSize spec, string type, string fit, double depth, bool blind, string thread = "cosmetic", double nutClearance = NutClearance)
    {
        ArgumentNullException.ThrowIfNull(spec);
        double clearance = fit switch
        {
            "fine" => spec.ClearanceFine,
            "medium" => spec.ClearanceMedium,
            "coarse" => spec.ClearanceCoarse,
            _ => throw new FeatureException($"«{fit}» no es un ajuste (fine, medium o coarse)."),
        };
        var notes = new List<string>();
        string Mm(double v) => v.ToString("0.###", SpanishNumbers.Culture);
        // El lazo (u radial, v hacia dentro del material) va del eje, por encima de la cara, bajando por el costado; cada tramo lleva el nombre de su cara.
        var pts = new List<(double U, double V, string Name)>();
        void To(double u, double v, string name) => pts.Add((u, v, name));
        double r;
        double? nut = null;
        double nutDepth = 0;
        switch (type)
        {
            case "clearance":
                r = clearance / 2;
                To(r, -Above, "top");
                notes.Add($"Pasante {spec.Size} ({fit}): Ø{Mm(clearance)} (ISO 273)");
                break;
            case "tapped":
                if (thread is not ("cosmetic" or "modeled")) throw new FeatureException($"«{thread}» no es un tipo de rosca (cosmetic o modeled).");
                r = spec.TapDrill / 2;
                To(r, -Above, "top");
                notes.Add(thread == "modeled"
                    ? $"Rosca {ThreadDesignation(spec.Size, spec.Pitch)} modelada (perfil ISO 68-1), broca Ø{Mm(spec.TapDrill)} (ISO 2306)"
                    : $"Rosca {ThreadDesignation(spec.Size, spec.Pitch)} cosmética, broca Ø{Mm(spec.TapDrill)} (ISO 2306)");
                break;
            case "counterbore":
                r = clearance / 2;
                To(spec.Counterbore / 2, -Above, "top");
                To(spec.Counterbore / 2, spec.CounterboreDepth, "cbore");
                To(r, spec.CounterboreDepth, "cbore-floor");
                notes.Add($"Caja para {spec.Size} ISO 4762: Ø{Mm(spec.Counterbore)} × {Mm(spec.CounterboreDepth)}, pasante Ø{Mm(clearance)}");
                break;
            case "countersink":
            {
                r = clearance / 2;
                double rk = spec.Countersink / 2;
                To(rk, -Above, "top");
                To(rk, 0, "csk-lip");
                To(r, rk - r, "csk");
                notes.Add($"Avellanado 90° para {spec.Size} ISO 10642: Ø{Mm(spec.Countersink)}, pasante Ø{Mm(clearance)}");
                break;
            }
            case "nutTrap":
                r = clearance / 2;
                To(r, -Above, "top");
                nut = spec.NutWidth + nutClearance;
                nutDepth = spec.NutHeight + 0.2;
                notes.Add($"Alojamiento de tuerca {spec.Size} ISO 4032: {Mm(nut.Value)} entre caras × {Mm(nutDepth)}, pasante Ø{Mm(clearance)}");
                break;
            case "heatInsert":
                if (spec.Insert <= 0) throw new FeatureException($"agujeros.json no trae inserto térmico para {spec.Size}.");
                r = spec.Insert / 2;
                depth = spec.InsertDepth + 1;
                blind = true;
                To(r, -Above, "top");
                notes.Add($"Inserto térmico {spec.Size}: Ø{Mm(spec.Insert)} × {Mm(depth)}");
                break;
            case "selfTapping":
                if (spec.SelfTapping <= 0) throw new FeatureException($"agujeros.json no trae autorroscante para {spec.Size}.");
                r = spec.SelfTapping / 2;
                To(r, -Above, "top");
                notes.Add($"Autorroscante {spec.Size} en plástico: Ø{Mm(spec.SelfTapping)}");
                break;
            default:
                throw new FeatureException($"«{type}» no es un tipo de agujero.");
        }

        if (depth <= pts[^1].V + 1e-6) throw new FeatureException("El agujero es menos profundo que su caja o avellanado.");
        To(r, depth, "wall");
        if (blind) To(0, depth + r / Math.Tan(59 * Math.PI / 180), "tip");
        else To(0, depth, "bottom");
        var segs = new List<NamedSegment>();
        (double U, double V) from = (0, -Above);
        foreach (var (u, v, name) in pts)
        {
            segs.Add(new NamedSegment(ProfileSegment.Line(from.U, from.V, u, v), name));
            from = (u, v);
        }
        segs.Add(new NamedSegment(ProfileSegment.Line(from.U, from.V, 0, -Above), "axis"));
        return new HoleGeometry(segs, notes, nut, nutDepth);
    }

    internal static string Describe(HoleSize s) => string.Create(CultureInfo.InvariantCulture, $"{s.Size} P{s.Pitch}");
}
