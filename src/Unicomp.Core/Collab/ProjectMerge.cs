// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Unicomp.Core.Cad;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Serialization;
using Unicomp.Core.Sync;
using Unicomp.Core.Warnings;

namespace Unicomp.Core.Collab;

public sealed record MergeProblem(string Domain, string Id, string Message);

/// <summary>Valida la propuesta completa, incluidos errores que no existían en ninguna de sus entradas.</summary>
public sealed partial class ProjectMerge
{
    private readonly ProjectSnapshot _base, _mine, _theirs;
    private readonly ProjectSnapshot? _working;
    private readonly ComponentCatalog _catalog;
    private readonly CommercialLibrary? _commercials;
    private readonly Dictionary<string, byte[]> _code = new(StringComparer.Ordinal);
    private readonly HashSet<string> _codeConflicts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);
    private readonly HashSet<string> _meshFiles;
    private readonly HashSet<string> _assetConflicts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MergeChoice> _domainChoices = new(StringComparer.Ordinal);
    private readonly HashSet<string> _known;
    private readonly IReadOnlySet<string> _gitConflicts;
    public MergeResult Document { get; }
    public ProjectSnapshot? Snapshot { get; private set; }
    public IReadOnlyList<MergeProblem> Problems { get; private set; } = [];
    public IReadOnlySet<string> CodeConflicts => _codeConflicts;
    public IReadOnlySet<string> AssetConflicts => _assetConflicts;
    public Dictionary<string, MergeResult> ExtraDocuments { get; } = new(StringComparer.Ordinal);
    public bool CanAccept => Document.CanAccept && ExtraDocuments.Values.All(d => d.CanAccept) && _codeConflicts.Count == 0 && _assetConflicts.Count == 0 && Problems.Count == 0 && Snapshot is not null;

    public ProjectMerge(ProjectSnapshot original, ProjectSnapshot mine, ProjectSnapshot theirs, ComponentCatalog catalog, CommercialLibrary? commercials = null,
        ProjectSnapshot? working = null, IReadOnlySet<string>? gitConflicts = null)
    {
        ArgumentNullException.ThrowIfNull(original); ArgumentNullException.ThrowIfNull(mine); ArgumentNullException.ThrowIfNull(theirs); ArgumentNullException.ThrowIfNull(catalog);
        (_base, _mine, _theirs, _catalog, _commercials) = (original, mine, theirs, catalog, commercials);
        _working = working;
        _gitConflicts = gitConflicts ?? new HashSet<string>(StringComparer.Ordinal);
        // El árbol puede contener ediciones posteriores; no convierte sus errores en errores conocidos de los padres.
        _known = new[] { original, mine, theirs }.SelectMany(s => Check(s, catalog, commercials)).Where(p => p.Domain != "entorno").Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        var bDocument = Normalize(original); var mDocument = Normalize(mine); var tDocument = Normalize(theirs);
        Document = working is null ? Merge.Json(bDocument, mDocument, tDocument, "proyecto")
            : Merge.Json(bDocument, mDocument, tDocument, "proyecto", Normalize(working, original, mine, theirs));
        foreach (string file in original.Code.Keys.Concat(mine.Code.Keys).Concat(theirs.Code.Keys).Distinct(StringComparer.Ordinal))
        {
            original.Code.TryGetValue(file, out var b); mine.Code.TryGetValue(file, out var m); theirs.Code.TryGetValue(file, out var t);
            static bool Same(byte[]? a, byte[]? c) => a is null ? c is null : c is not null && a.AsSpan().SequenceEqual(c);
            byte[]? value;
            if (Same(m, t) || Same(b, t)) value = m;
            else if (Same(b, m)) value = t;
            else if (m is null || t is null) { _codeConflicts.Add(file); value = m; }
            else
            {
                var merged = Merge.Code(b is null ? "" : Encoding.UTF8.GetString(b), Encoding.UTF8.GetString(m), Encoding.UTF8.GetString(t));
                value = Encoding.UTF8.GetBytes(merged.Text);
                if (!merged.Clean) _codeConflicts.Add(file);
            }
            if (value is not null) _code[file] = value;
        }
        _meshFiles = original.Assembly.Mechanics.Meshes.Keys.Concat(mine.Assembly.Mechanics.Meshes.Keys)
            .Concat(theirs.Assembly.Mechanics.Meshes.Keys).ToHashSet(StringComparer.Ordinal);
        var bf = Assets(original); var mf = Assets(mine); var tf = Assets(theirs);
        foreach (string file in bf.Keys.Concat(mf.Keys).Concat(tf.Keys).Distinct(StringComparer.Ordinal))
        {
            bf.TryGetValue(file, out var b); mf.TryGetValue(file, out var m); tf.TryGetValue(file, out var t);
            if (ProjectAssets.IsValid(file))
            {
                _files[file] = m ?? t ?? b!;
                continue;
            }
            static bool Same(byte[]? a, byte[]? c) => a is null ? c is null : c is not null && a.AsSpan().SequenceEqual(c);
            var selected = m;
            if (Same(b, m)) selected = t;
            else if (!Same(m, t) && !Same(b, t)) _assetConflicts.Add(file);
            if (selected is not null) _files[file] = selected;
        }
        if (working is not null)
        {
            // Conserva ediciones y borrados; los marcadores provisionales de Git no sustituyen una unión semántica limpia.
            foreach (string file in _code.Keys.Except(working.Code.Keys).ToArray()) _code.Remove(file);
            foreach (var (file, bytes) in working.Code)
                if (!HasCodeMarkers(file, bytes) || !_code.ContainsKey(file)) _code[file] = bytes;
            foreach (string file in _files.Keys.Where(f => !ProjectAssets.IsValid(f)).ToArray()) _files.Remove(file);
            foreach (var (file, bytes) in Assets(working)) _files[file] = bytes;
            _meshFiles.UnionWith(working.Assembly.Mechanics.Meshes.Keys);
        }
        Recheck();
    }

    public void Resolve(string id, MergeChoice choice) { Document.Resolve(id, choice); Recheck(); }
    public void ResolveCode(string file, MergeChoice choice)
    {
        if (!_codeConflicts.Remove(file)) throw new KeyNotFoundException("No hay conflicto en ese archivo.");
        var source = choice == MergeChoice.Mine ? _mine : _theirs;
        if (choice == MergeChoice.Mine && _working is { } working
            && (!working.Code.TryGetValue(file, out var current) || !HasCodeMarkers(file, current))) source = working;
        if (source.Code.TryGetValue(file, out var bytes)) _code[file] = bytes; else _code.Remove(file);
        Recheck();
    }
    public void ResolveDomain(string domain, MergeChoice choice)
    {
        if (domain == "entorno") throw new InvalidOperationException("No se puede aceptar sin ejecutar la comprobación que falta.");
        _domainChoices[domain] = choice;
        Recheck();
    }
    public void ResolveAsset(string file, MergeChoice choice)
    {
        if (!_assetConflicts.Remove(file)) throw new KeyNotFoundException("No hay conflicto en ese adjunto.");
        var source = choice == MergeChoice.Mine ? _working ?? _mine : _theirs;
        if (Assets(source).TryGetValue(file, out var bytes)) _files[file] = bytes; else _files.Remove(file);
        Recheck();
    }

    private static Dictionary<string, byte[]> Assets(ProjectSnapshot snapshot)
    {
        var files = new Dictionary<string, byte[]>(snapshot.Assembly.Mechanics.Files, StringComparer.Ordinal);
        foreach (var (file, mesh) in snapshot.Assembly.Mechanics.Meshes) files[file] = mesh.ToStl("Unicomp " + file);
        return files;
    }

    private void Recheck()
    {
        Snapshot = null;
        try
        {
            var json = Denormalize((JsonObject)Document.Value!.DeepClone());
            var code = new Dictionary<string, byte[]>(_code, StringComparer.Ordinal);
            foreach (var (domain, choice) in _domainChoices)
            {
                var source = choice == MergeChoice.Mine ? _mine : _theirs;
                var side = JsonNode.Parse(AssemblyJson.Write(source.Assembly))!;
                if (domain == "circuit")
                {
                    foreach (string key in new[] { "circuit", "layout3D", "schematic" }) json[key] = side[key]?.DeepClone();
                    code = new(source.Code, StringComparer.Ordinal);
                }
                else json[domain] = side[domain]?.DeepClone();
            }
            foreach (var (file, bytes) in code)
                if (HasCodeMarkers(file, bytes)) _codeConflicts.Add(file);
            var assembly = AssemblyJson.Read(json.ToJsonString());
            foreach (var (file, bytes) in _files)
                if (_meshFiles.Contains(file)) assembly.Mechanics.Meshes[file] = PartMesh.FromStl(bytes);
                else assembly.Mechanics.Files[file] = bytes;
            // Las claves y el esquema automático se regeneran, no se conservan sus derivados de una rama.
            if (assembly.Animation is { } animation)
                foreach (var channel in animation.Actions.SelectMany(a => a.Channels))
                    channel.Keys.Sort((a, b) => a.Time.CompareTo(b.Time));
            Snapshot = new(assembly, code);
            Problems = Check(Snapshot, _catalog, _commercials).Where(p => !_known.Contains(p.Id)).ToArray();
            if (Problems.Count == 0 && !assembly.Schematic.Manual)
                Schematic.AutoLayoutSchematic.Relayout(assembly.Circuit, assembly.Schematic, _catalog);
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or ArgumentException or KeyNotFoundException)
        {
            Problems = [new("animation", "estructura", "La unión no forma un proyecto válido: " + e.Message)];
        }
    }

    private bool HasCodeMarkers(string file, byte[] bytes)
    {
        if (!_gitConflicts.Contains(file)) return false;
        int state = 0;
        using var reader = new StringReader(Encoding.UTF8.GetString(bytes));
        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith("<<<<<<< ", StringComparison.Ordinal)) state = 1;
            else if (state == 1 && line == "=======") state = 2;
            else if (state == 2 && line.StartsWith(">>>>>>> ", StringComparison.Ordinal)) return true;
        }
        return false;
    }

    private static JsonObject Normalize(ProjectSnapshot snapshot, params ProjectSnapshot[] parents)
    {
        snapshot.Assembly.Circuit.EnsureUids();
        var root = snapshot.ReferenceDocument is { } saved ? (JsonObject)saved.DeepClone()
            : parents.Length == 0 ? (JsonObject)JsonNode.Parse(AssemblyJson.Write(snapshot.Assembly))!
            : (JsonObject)JsonSerializer.SerializeToNode(snapshot.Assembly, AssemblyJsonContext.Default.Assembly)!;
        var names = snapshot.Assembly.Circuit.Components.Concat(parents.SelectMany(p => p.Assembly.Circuit.Components))
            .GroupBy(c => c.Reference, StringComparer.Ordinal).Where(g => g.Select(c => c.Uid).Distinct(StringComparer.Ordinal).Count() == 1)
            .ToDictionary(g => g.Key, g => g.First().Uid, StringComparer.Ordinal);
        foreach (var (owner, key) in ComponentReferences.Slots(root).ToArray())
        {
            if (owner[key + "Uid"] is { } uid) owner[key] = uid.DeepClone();
            else if (names.TryGetValue(owner[key]!.GetValue<string>(), out string? legacy)) owner[key] = legacy;
            else if (parents.Length > 0 && parents.SelectMany(p => p.Assembly.Circuit.Components).Any(c => c.Reference == owner[key]!.GetValue<string>()))
                throw new IOException("La referencia antigua «" + owner[key] + "» es ambigua. Recupera una versión anterior y guárdala con las identidades Uid antes de unir.");
            owner.Remove(key + "Uid");
        }
        var components = (JsonArray)root["circuit"]!["components"]!;
        foreach (var component in components)
        {
            string uid = component!["uid"]!.GetValue<string>();
            foreach (var (section, list) in new[] { ("layout3D", "placements"), ("schematic", "symbols") })
            {
                var items = (JsonArray)root[section]![list]!;
                var item = items.FirstOrDefault(n => n?["reference"]?.GetValue<string>() == uid);
                if (item is null) continue;
                items.Remove(item);
                if (section != "schematic" || snapshot.Assembly.Schematic.Manual) component["_" + section] = item;
            }
        }
        if (!snapshot.Assembly.Schematic.Manual) root["schematic"] = JsonNode.Parse("""{"manual":false,"symbols":[],"wires":[]}""");
        return root;
    }

    private static JsonObject Denormalize(JsonObject root)
    {
        var components = (JsonArray)root["circuit"]!["components"]!;
        foreach (var component in components)
            foreach (var (section, list) in new[] { ("layout3D", "placements"), ("schematic", "symbols") })
                if (((JsonObject)component!).Remove("_" + section, out var value) && value is not null)
                    ((JsonArray)root[section]![list]!).Add(value);
        var names = components.ToDictionary(c => c!["uid"]!.GetValue<string>(), c => c!["reference"]!.GetValue<string>(), StringComparer.Ordinal);
        foreach (var (owner, key) in ComponentReferences.Slots(root).ToArray())
        {
            string uid = owner[key]!.GetValue<string>();
            if (names.TryGetValue(uid, out string? name))
            {
                owner[key] = name;
                owner[key + "Uid"] = uid;
            }
        }
        return root;
    }

    public static IReadOnlyList<MergeProblem> Check(ProjectSnapshot snapshot, ComponentCatalog catalog, CommercialLibrary? commercials = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot); ArgumentNullException.ThrowIfNull(catalog);
        var result = new List<MergeProblem>();
        var a = snapshot.Assembly;
        foreach (string file in a.Mechanics.PartDefinitions.SelectMany(p => p.Surface?.TextureFiles() ?? [])
            .Concat(new[] { a.Lighting?.HdriFile }.OfType<string>()).Distinct(StringComparer.Ordinal))
            if (!a.Mechanics.Files.ContainsKey(file)) result.Add(new("mechanics", "textura:" + file, "Falta la textura o el HDRI: " + file));
        var modeled = new Dictionary<string, TriangleMesh>(StringComparer.Ordinal);
        try
        {
            foreach (var duplicate in a.Circuit.Components.GroupBy(c => c.Reference).Where(g => g.Count() > 1))
                result.Add(new("circuit", "nombre:" + duplicate.Key, "Dos componentes se llaman " + duplicate.Key));
            foreach (var wire in a.Circuit.Wires)
                foreach (var pin in new[] { wire.A, wire.B })
                    if (!a.Circuit.Components.Any(c => c.Reference == pin.Component && catalog.Get(c.DefinitionId).Pins.Any(p => p.Name == pin.Pin || p.Aliases?.Contains(pin.Pin) == true)))
                        result.Add(new("circuit", "pin:" + pin, "No existe el pin " + pin));
            if (result.Count == 0)
            {
                foreach (var warning in CircuitAnalysis.Warnings(a.Circuit, catalog, a.Layout3D).Where(w => w.Severity == Severity.Error))
                    result.Add(new("circuit", warning.Code + ":" + warning.ComponentId, warning.Message));
                var sim = CircuitAnalysis.Simulation(a.Circuit, catalog);
                if (ShortGuard.Structural(a.Circuit, catalog, sim) is { } shorted)
                    result.Add(new("circuit", "corto:" + shorted.Culprit, shorted.Message));
            }
            else result.Add(new("entorno", "electrica-incompleta", "No se pudo completar la comprobación eléctrica: corrige los nombres o pines inválidos antes de unir."));
            var references = a.Mechanics.Bodies.Select(b => b.Reference)
                .Concat(a.Mechanics.Parts.Select(p => p.Device))
                .Concat(a.Mechanics.Loads.Select(l => l.BodyReference))
                .Concat(a.Mechanics.MotionStudies.SelectMany(s => s.Motors).Select(m => m.Sensor));
            foreach (string reference in references.OfType<string>().Where(r => r.Length > 0).Distinct(StringComparer.Ordinal))
                if (!a.Circuit.Components.Any(c => c.Reference == reference))
                    result.Add(new("mechanics", "referencia:" + reference, "La mecánica apunta a un componente que no existe: " + reference));
            foreach (var micro in a.Circuit.Components.Where(c => c.Firmware is not null))
            {
                var definition = catalog.Get(micro.DefinitionId);
                foreach (var file in snapshot.Code.Where(p => p.Key.StartsWith(micro.Firmware!.TrimEnd('/') + "/", StringComparison.Ordinal) || p.Key == micro.Firmware))
                    foreach (Match match in GpioPattern().Matches(Encoding.UTF8.GetString(file.Value)))
                    {
                        string number = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
                        if (!definition.Pins.Any(p => p.Name == number || p.Name == "GPIO" + number || p.Name == "IO" + number || p.Aliases?.Contains("GPIO" + number) == true))
                            result.Add(new("circuit", $"gpio:{micro.Uid}:{number}", $"{micro.Reference} ({definition.Id}) no tiene GPIO{number}, usado en {file.Key}."));
                    }
            }
            if (a.Mechanics.PartDefinitions.Count > 0)
            {
                var kernel = OcctKernel.TryCreate(out var reason);
                if (kernel is null) result.Add(new("entorno", "kernel", "No se pudo comprobar el CAD: " + reason));
                else
                {
                    var cache = new PartCache();
                    var regenerator = new PartRegenerator(kernel, cache);
                    foreach (var part in a.Mechanics.PartDefinitions)
                    {
                        var instances = a.Mechanics.Parts.Where(p => p.DefinitionId == part.Id).ToArray();
                        foreach (var instance in instances.Length == 0 ? new MechPart?[] { null } : instances)
                        {
                            var context = PartContext.For(a.Mechanics, instance);
                            if (part.Enclosure is { } spec)
                            {
                                try { context = context with { EnclosurePlan = EnclosurePlanner.Plan(spec, a.Circuit, a.Layout3D, catalog) }; }
                                catch (ArgumentException e)
                                {
                                    result.Add(new("mechanics", $"cad:{part.Id}:caja", "No se pudo validar la caja: " + e.Message));
                                    continue;
                                }
                            }
                            var regenerated = regenerator.Regenerate(part, context);
                            foreach (var feature in regenerated.Features.Where(f => f.Status is FeatureStatus.Error or FeatureStatus.Blocked))
                                result.Add(new("mechanics", $"cad:{part.Id}:{feature.FeatureId}", feature.Message ?? "No regenera la pieza " + part.Name));
                            if (instance is not null && regenerated.Body is { } body)
                                modeled[instance.Id] = MechanicsMesh.FromPartMesh(PartMesh.FromSolidMesh(kernel.Mesh(body.Shape)), MechanicsMesh.ColorOf(instance.MaterialId));
                        }
                    }
                    cache.Clear();
                }
            }
            if (a.Mechanics.Parts.Count > 0)
            {
                if (commercials is null) result.Add(new("entorno", "comerciales", "Hace falta la biblioteca mecánica para comprobar interferencias."));
                else
                    foreach (var check in AssemblyChecks.From(a.Mechanics, AssemblySolver.Solve(a.Mechanics), Interference.Check(a.Mechanics, commercials, new InterferenceOptions { Modeled = p => modeled.GetValueOrDefault(p.Id) })).Where(c => c.Blocks))
                        result.Add(new("mechanics", "mecanica:" + check.Id, check.Summary));
            }
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or KeyNotFoundException or KernelException)
        {
            result.Add(new("entorno", "comprobacion", "No se pudo completar la comprobación: " + e.Message));
        }
        return result;
    }

    [GeneratedRegex(@"\bGPIO(?:_NUM_)?(\d+)\b|\b(?:pinMode|digitalWrite|digitalRead|analogRead|Pin)\s*\(\s*(\d+)\b", RegexOptions.CultureInvariant)]
    private static partial Regex GpioPattern();
}
