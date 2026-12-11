// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;

namespace Unicomp.Core.Mechanics;

/// <summary>A cuántas piezas llega un cambio (diseno-mecanica.md §8): esa sola, todas las del mismo material (y espesor; en lo impreso, todas las FDM de ese plástico) o todas las de la misma referencia.</summary>
public enum ChangeScope { Part, SameMaterial, SameReference }

/// <summary>Un cambio de una pieza: otro material (y espesor, si es lámina), otra referencia comercial o de perfil, u otro relleno.</summary>
public sealed record PartChange(string PartId, string? MaterialId = null, double? Thickness = null, string? DefinitionId = null, double? Infill = null)
{
    /// <summary>Lo aplica a las piezas que alcanza y devuelve cuántas cambió.</summary>
    public int Apply(MechanicsModel model, ChangeScope scope)
    {
        ArgumentNullException.ThrowIfNull(model);
        var origin = model.Parts.FirstOrDefault(p => p.Id == PartId) ?? throw new KeyNotFoundException($"no hay pieza «{PartId}».");
        int n = 0;
        for (int i = 0; i < model.Parts.Count; i++)
        {
            var p = model.Parts[i];
            bool reached = scope switch
            {
                ChangeScope.Part => p.Id == PartId,
                // Lo impreso: todas las piezas FDM de ese plástico, sean importadas o comerciales de la biblioteca (Cuna_carro, Rodillo_guia_623…).
                ChangeScope.SameMaterial when origin.Process == Process.Fdm => p.Process == Process.Fdm && p.MaterialId == origin.MaterialId,
                ChangeScope.SameMaterial => p.Kind == origin.Kind && p.MaterialId == origin.MaterialId && (p.Kind != PartKind.Sheet || Math.Abs(p.NominalThickness - origin.NominalThickness) < 1e-9),
                _ => p.Kind == origin.Kind && p.DefinitionId is not null && p.DefinitionId == origin.DefinitionId,
            };
            if (!reached) continue;
            // Otro perfil de la biblioteca: la sección y el material propios eran los del anterior y mandarían sobre el nuevo.
            bool otherProfile = p.Kind == PartKind.Stock && DefinitionId is not null && DefinitionId != p.DefinitionId;
            var changed = p with
            {
                MaterialId = MaterialId ?? (otherProfile ? null : p.MaterialId),
                Section = otherProfile ? null : p.Section,
                NominalThickness = Thickness ?? p.NominalThickness,
                DefinitionId = DefinitionId ?? p.DefinitionId,
                Print = Infill is { } f && p.Process == Process.Fdm ? (p.Print ?? PrintSettings.Default) with { Infill = f } : p.Print,
            };
            if (changed == p) continue;
            model.Parts[i] = changed;
            n++;
        }

        return n;
    }
}

/// <summary>Un candidato con su nivel 1 recalculado al vuelo: el FS peor de la pieza, su masa y, si falla, por qué (va tachado).</summary>
public sealed record Alternative(string Text, PartChange Change, double WorstFs, double? MassGrams, IReadOnlyList<string> Fails)
{
    public bool Ok => Fails.Count == 0;
}

/// <summary>Qué recalculó un cambio en cadena (§8, la tabla): piezas cambiadas, comprobaciones que cambiaron, las que quedan en rojo, masa e impresión.</summary>
public sealed record ChainReport(int Parts, int ChecksRecalculated, IReadOnlyList<string> Worse, IReadOnlyList<string> Better, IReadOnlyList<string> Blocking,
    double MassBefore, double MassAfter, double PrintHoursBefore, double PrintHoursAfter)
{
    public string Text
    {
        get
        {
            var es = SpanishNumbers.Culture;
            string s = Parts == 1 ? "" : "s";
            return $"{Parts} pieza{s} cambiada{s}; {ChecksRecalculated} comprobaciones recalculadas"
                + (Worse.Count > 0 ? $", {Worse.Count} empeoran" : "") + (Better.Count > 0 ? $", {Better.Count} mejoran" : "")
                + (Blocking.Count > 0 ? $"; {Blocking.Count} en rojo (no se exporta): {Blocking[0]}" : "; ninguna en rojo")
                + string.Create(es, $"; masa {MassBefore:0} → {MassAfter:0} g")
                + (PrintHoursBefore > 0 || PrintHoursAfter > 0 ? string.Create(es, $"; impresión {PrintHoursBefore:0.#} → {PrintHoursAfter:0.#} h") : "") + ".";
        }
    }

}

/// <summary>
/// Alternativas de una pieza y cambio en cadena (diseno-mecanica.md §8, ronda M2.6). Lo que se deriva del modelo (expresiones en T y Kerf,
/// encajes, asientos, nivel 1, masas, lista de materiales e impresión) se recalcula solo; aquí se busca, se compara y se cuenta.
/// </summary>
public static class MechanicsAlternatives
{
    private static readonly CultureInfo Es = SpanishNumbers.Culture;

    /// <summary>Espesores que se venden de cada lámina (§3).</summary>
    public static IReadOnlyDictionary<string, double[]> SoldThicknesses { get; } = new Dictionary<string, double[]>(StringComparer.Ordinal)
    {
        ["mdf"] = [2.5, 3, 5.5, 9],
        ["triplex"] = [3.2, 6.5],
        ["carton-corrugado-c"] = [3, 3.3],
        ["carton-paja"] = [1.5, 2, 2.5],
        ["cartulina"] = [0.3, 0.5],
        ["pmma"] = [2, 3, 4, 5, 6, 8],
    };

    /// <summary>Copia del modelo con sus propias listas (las piezas son inmutables; las mallas se comparten; las piezas modeladas, que se editan en su sitio, se copian).</summary>
    public static MechanicsModel Clone(MechanicsModel m)
    {
        ArgumentNullException.ThrowIfNull(m);
        return new MechanicsModel
        {
            Units = m.Units, Projection = m.Projection, GeneralTolerance = m.GeneralTolerance, Kerf = m.Kerf, Printer = m.Printer, Physics = m.Physics,
            Materials = [.. m.Materials], Parts = [.. m.Parts], Bodies = [.. m.Bodies], Joints = [.. m.Joints], Supports = [.. m.Supports],
            Loads = [.. m.Loads], Checks = [.. m.Checks], Variables = [.. m.Variables], PartDefinitions = [.. m.PartDefinitions.Select(d => d.Clone())],
            Sketches = m.Sketches is null ? null : [.. m.Sketches], Meshes = m.Meshes, Files = m.Files, Mates = [.. m.Mates], FlexibleGroups = [.. m.FlexibleGroups], MotionStudies = [.. m.MotionStudies], FemStudies = [.. m.FemStudies], Explode = [.. m.Explode], Sheets = [.. m.Sheets],
        };
    }

    /// <summary>Los candidatos compatibles con la pieza, cada uno con su FS, su masa y si falla.</summary>
    public static List<Alternative> For(MechanicsModel model, string partId, MaterialLibrary materials, CommercialLibrary commercials)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(materials);
        ArgumentNullException.ThrowIfNull(commercials);
        var part = model.Parts.FirstOrDefault(p => p.Id == partId) ?? throw new KeyNotFoundException($"no hay pieza «{partId}».");
        var lib = materials.With(model.Materials);
        var changes = new List<(string Text, PartChange Change)>();
        switch (part.Kind)
        {
            case PartKind.Sheet:
                foreach (var (mat, ts) in SoldThicknesses)
                    foreach (double t in ts)
                        if ((mat != part.MaterialId || Math.Abs(t - part.NominalThickness) > 1e-9) && (mat == part.MaterialId || Math.Abs(t - part.NominalThickness) <= 0.5))
                            changes.Add((string.Create(Es, $"{lib.Find(mat)?.Name ?? mat} de {t:0.##} mm"), new PartChange(partId, mat, t)));
                break;
            case PartKind.Imported or PartKind.Commercial when part.Process == Process.Fdm:
                foreach (var m in lib.Materials.Where(m => m.Kind == MaterialKind.Printed && m.Id != part.MaterialId))
                    changes.Add(($"Imprimir en {m.Name}", new PartChange(partId, m.Id)));
                foreach (double f in new[] { 20.0, 40, 100 }.Where(f => f > (part.Print ?? PrintSettings.Default).Infill))
                        changes.Add((string.Create(Es, $"Relleno del {f:0} %"), new PartChange(partId, Infill: f)));
                break;
            case PartKind.Commercial when part.DefinitionId is { } id:
                changes.AddRange(CommercialCandidates(commercials, id).Select(c => (MechanicsBom.Designation(commercials, c), new PartChange(partId, DefinitionId: c))));
                break;
            case PartKind.Stock when part.DefinitionId is { } id && commercials.Profiles.FirstOrDefault(p => p.Id == id) is { } prof:
                changes.AddRange(commercials.Profiles.Where(p => p.Id != id && p.Shape == prof.Shape).Select(p => (p.Name, new PartChange(partId, DefinitionId: p.Id))));
                break;
        }

        if (changes.Count == 0) return [];
        var baseline = new StrengthChecks(model, materials, commercials).Run().Where(c => c.Blocks).Select(c => c.Summary).ToHashSet(StringComparer.Ordinal);
        return [.. changes.Select(c => Evaluate(model, c.Text, c.Change, baseline, materials, commercials))];
    }

    /// <summary>Misma familia y talla con un largo suficiente (tornillos), u otro rodamiento o imán de la tabla.</summary>
    private static IEnumerable<string> CommercialCandidates(CommercialLibrary c, string id)
    {
        if (c.Bearings.Any(b => b.Designation == id)) return c.Bearings.Where(b => b.Designation != id).Select(b => b.Designation);
        if (c.Magnets.Discs.Any(d => d.Designation == id)) return c.Magnets.Discs.Where(d => d.Designation != id).Select(d => d.Designation);
        var parts = id.Split('-');
        if (parts.Length != 2 || !parts[1].Contains('x', StringComparison.Ordinal)) return [];
        string size = parts[1].Split('x')[0];
        double length = double.Parse(parts[1].Split('x')[1], CultureInfo.InvariantCulture);
        return c.Bolts.SelectMany(s => s.Sizes.Where(z => z.Size == size).SelectMany(z => z.Lengths.Where(l => l >= length && l <= length * 1.6)
                .Select(l => $"{CommercialLibrary.Code(s.Standard)}-{size}x{l.ToString(CultureInfo.InvariantCulture)}")))
            .Where(x => x != id);
    }

    private static Alternative Evaluate(MechanicsModel model, string text, PartChange change, HashSet<string> baseline, MaterialLibrary materials, CommercialLibrary commercials)
    {
        var copy = Clone(model);
        change.Apply(copy, ChangeScope.Part);
        var checks = new StrengthChecks(copy, materials, commercials).Run();
        var mine = checks.Where(c => c.PartId == change.PartId).ToList();
        double fs = mine.Where(c => !double.IsNaN(c.Fs)).Select(c => c.Target > 0 ? c.Fs / c.Target : c.Fs).DefaultIfEmpty(double.PositiveInfinity).Min();
        var fails = checks.Where(c => c.Blocks).Select(c => c.Summary).Where(f => !baseline.Contains(f)).Distinct(StringComparer.Ordinal).ToList();
        var part = copy.Parts.First(p => p.Id == change.PartId);
        var lines = MechanicsBom.Build(new MechanicsModel { Parts = [part], Meshes = copy.Meshes, Materials = copy.Materials, Printer = copy.Printer, Kerf = copy.Kerf }, materials, commercials);
        return new Alternative(text, change, fs, MechanicsBom.TotalMass(lines), fails);
    }

    /// <summary>Aplica el cambio en cadena y cuenta lo que se recalculó (el modelo queda cambiado).</summary>
    public static ChainReport Chain(MechanicsModel model, PartChange change, ChangeScope scope, MaterialLibrary materials, CommercialLibrary commercials)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(change);
        var before = new StrengthChecks(model, materials, commercials).Run().ToDictionary(c => c.Id, StringComparer.Ordinal);
        double massBefore = MechanicsBom.TotalMass(MechanicsBom.Build(model, materials, commercials)) ?? 0, hoursBefore = MechanicsBom.PrintTotals(model, materials).Hours;
        int n = change.Apply(model, scope);
        return Report(model, n, before, massBefore, hoursBefore, materials, commercials);
    }

    /// <summary>Lo mismo para un cambio cualquiera ya escrito como acción (el cambio de láminas de M1, por ejemplo).</summary>
    public static ChainReport Chain(MechanicsModel model, Func<MechanicsModel, int> apply, MaterialLibrary materials, CommercialLibrary commercials)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(apply);
        var before = new StrengthChecks(model, materials, commercials).Run().ToDictionary(c => c.Id, StringComparer.Ordinal);
        double massBefore = MechanicsBom.TotalMass(MechanicsBom.Build(model, materials, commercials)) ?? 0, hoursBefore = MechanicsBom.PrintTotals(model, materials).Hours;
        return Report(model, apply(model), before, massBefore, hoursBefore, materials, commercials);
    }

    private static ChainReport Report(MechanicsModel model, int n, Dictionary<string, CheckResult> before, double massBefore, double hoursBefore, MaterialLibrary materials, CommercialLibrary commercials)
    {
        var after = new StrengthChecks(model, materials, commercials).Run();
        var worse = new List<string>();
        var better = new List<string>();
        int recalculated = 0;
        foreach (var c in after)
        {
            if (!before.TryGetValue(c.Id, out var b)) { recalculated++; continue; }
            if (b.Stress.Equals(c.Stress) && b.Status == c.Status && b.Why == c.Why) continue;
            recalculated++;
            double fb = b.Target > 0 ? b.Fs / b.Target : b.Fs, fa = c.Target > 0 ? c.Fs / c.Target : c.Fs;
            if (c.Status > b.Status || fa < fb - 1e-9) worse.Add(c.Name);
            else if (c.Status < b.Status || fa > fb + 1e-9) better.Add(c.Name);
        }

        double massAfter = MechanicsBom.TotalMass(MechanicsBom.Build(model, materials, commercials)) ?? 0;
        return new ChainReport(n, recalculated, worse, better, [.. after.Where(c => c.Blocks).Select(c => c.Summary)], massBefore, massAfter, hoursBefore, MechanicsBom.PrintTotals(model, materials).Hours);
    }
}
