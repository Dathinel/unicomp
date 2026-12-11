// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Nodes;
using Unicomp.Core.Catalog;
using Unicomp.Core.Editor;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Nets;

namespace Unicomp.Core.Serialization;

/// <summary>Medida del multímetro que el alumno anota en el montaje: entre qué terminales (+ y −), qué leyó, su etiqueta y cuándo (null en archivos anteriores a C4).
/// Shown: la pantalla tal cual («113,7 Hz», «1,414 V» en V~), para lo que Reading no guarda (V~, Hz, continuidad); Expected: lo que pedía el paso de la guía, si lo había; Function: el modo del multímetro (null en archivos anteriores).</summary>
public sealed record NotedMeasurement(Terminal A, Terminal B, Measurement Reading, string Note = "", DateTime? Time = null, string? Shown = null, string? Expected = null, MeterFunction? Function = null)
{
    /// <summary>Lo que se leyó, como en la pantalla del multímetro.</summary>
    [JsonIgnore]
    public string Text => Shown ?? Reading.Text;
}

/// <summary>montaje.json: el Circuit y sus dos vistas, con la versión del formato y los datos del alumno (v2).</summary>
public sealed class Assembly
{
    public List<PackageRequirement> Requires { get; set; } = [];
    public List<ComponentDefinition> Definitions { get; set; } = [];
    [JsonIgnore]
    public ComponentCatalog? DefinitionCatalog { get; set; }
    public int Version { get; set; } = FormatVersion.Current;
    public string Student { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Notes { get; set; } = "";
    /// <summary>Fecha que el informe lleva escrita (D1); vacío usa el día en que se genera.</summary>
    public string ReportDate { get; set; } = "";
    /// <summary>Ruta de la guía abierta y el paso por el que iba; la sesión los escribe al guardar.</summary>
    public string? GuidePath { get; set; }
    public int GuideStep { get; set; }
    public Circuit.Circuit Circuit { get; init; } = new();
    public Layout3D.Layout3D Layout3D { get; init; } = new();
    public Schematic.Schematic Schematic { get; init; } = new() { Manual = false };
    // Con init, el generador deja null lo que falte en el JSON (un v1 no trae medidas): set conserva la lista vacía.
    public List<NotedMeasurement> Measurements { get; set; } = [];
    /// <summary>Sección mecánica (v4, D-013), con las variables y los bocetos del CAD; un v3 carga con ella vacía.</summary>
    public MechanicsModel Mechanics { get; set; } = new();
    /// <summary>Solo lectura de los v3 de la rama C1: <c>Read</c> pasa su contenido a <c>Mechanics</c> y la deja en null, así que nunca se escribe.</summary>
    public Cad.CadSection? Cad { get; set; }
    /// <summary>Animación con el modelo de Blender (v5, ronda A0): acciones con F-curves por Uid, cámaras, marcadores; null si el montaje no tiene.</summary>
    public Animation.AnimationModel? Animation { get; set; }
    public Meshes.SceneLighting? Lighting { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true, NewLine = "\n", PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Assembly))]
public sealed partial class AssemblyJsonContext : JsonSerializerContext;

public static class AssemblyJson
{
    /// <summary>JSON canónico (v6): referencias a texturas, orden fijo de claves, sangría de dos espacios y LF.</summary>
    public static string Write(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        foreach (var part in assembly.Mechanics.PartDefinitions) part.Surface = part.Surface?.Intern(assembly.Mechanics.Files);
        assembly.Lighting = assembly.Lighting?.Intern(assembly.Mechanics.Files);
        assembly.Circuit.EnsureUids();
        if (assembly.DefinitionCatalog is { } catalog) AssemblyLibrary.Capture(assembly, catalog);
        var root = (JsonObject)JsonSerializer.SerializeToNode(assembly, AssemblyJsonContext.Default.Assembly)!;
        ComponentReferences.Capture(root);
        return root.ToJsonString(AssemblyJsonContext.Default.Options);
    }

    public static Assembly Read(string json)
    {
        JsonObject root;
        var assets = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        try
        {
            root = JsonNode.Parse(json) as JsonObject ?? throw new JsonException("montaje.json vacío.");
            int version = root["version"]?.GetValue<int>() ?? 1;
            if (version > FormatVersion.Current) throw new JsonException($"montaje.json versión {version}; esta app lee hasta la {FormatVersion.Current}.");
            MigrateTextures(root, version, assets);
            ComponentReferences.Restore(root);
        }
        // Un archivo roto o con tipos cambiados se rechaza siempre igual, como JSON no válido.
        catch (Exception ex) when (ex is InvalidOperationException || (ex is JsonException && ex.GetType() != typeof(JsonException)))
        {
            throw new JsonException("montaje.json no es válido: " + ex.Message, ex);
        }

        var a = root.Deserialize(AssemblyJsonContext.Default.Assembly) ?? throw new JsonException("montaje.json vacío.");
        // Un null explícito (archivo escrito a mano o dañado) pasa el deserializador y fallaría después, lejos, con NullReferenceException.
        (string, object?)[] checks =
        [
            ("requires", a.Requires), ("definitions", a.Definitions),
            ("circuit", a.Circuit), ("circuit.components", a.Circuit?.Components), ("circuit.wires", a.Circuit?.Wires),
            ("layout3D", a.Layout3D), ("layout3D.boards", a.Layout3D?.Boards), ("layout3D.placements", a.Layout3D?.Placements), ("layout3D.wires", a.Layout3D?.Wires),
            ("schematic", a.Schematic), ("schematic.symbols", a.Schematic?.Symbols), ("schematic.wires", a.Schematic?.Wires),
            ("measurements", a.Measurements), ("mechanics", a.Mechanics),
            .. a.Mechanics?.Lists() ?? [],
            ("cad.variables", a.Cad is null ? [] : a.Cad.Variables), ("cad.sketches", a.Cad is null ? [] : a.Cad.Sketches),
            .. MechanicsModel.SketchLists("cad.sketches", a.Cad?.Sketches),
        ];
        foreach (var (name, value) in checks)
        {
            if (value is null) throw new JsonException($"montaje.json: «{name}» no puede ser null.");
            if (value is IEnumerable<object?> items && items.Contains(null)) throw new JsonException($"montaje.json: «{name}» trae un elemento null.");
        }
        CatalogJson.Validate(new ComponentCatalog(3, a.Definitions));
        foreach (var requirement in a.Requires)
            if (!Rodaje.Packages.Identifiers.IsValid(requirement.Package) || !Rodaje.Packages.PackageVersion.TryParse(requirement.Min, out _))
                throw new JsonException("Requisito de biblioteca no válido.");
        if (a.Animation?.Problem() is { } animationProblem) throw new JsonException("montaje.json: " + animationProblem);
        try
        {
            a.Lighting?.Validate();
            foreach (var part in a.Mechanics!.PartDefinitions)
            {
                if (part.Detail is { } detail) _ = detail.Evaluate();
                part.Surface?.Validate();
            }
        }
        catch (InvalidDataException ex)
        {
            throw new JsonException("montaje.json: " + ex.Message, ex);
        }
        // v4 o anterior, o un Uid repetido a mano: Uid deterministas de la referencia (E0).
        a.Circuit!.EnsureUids();
        if (a.Mechanics!.SheetProblem() is { } sheetProblem) throw new JsonException("montaje.json: " + sheetProblem);
        // Sin símbolos no hay nada colocado a mano que respetar (D-012).
        if (a.Schematic!.Symbols.Count == 0) a.Schematic.Manual = false;
        // Los bocetos sueltos de C1 (v3 en «cad» o v4 en «mechanics.sketches») pasan a una pieza modelada (C2).
        if (a.Cad is { } cad)
        {
            a.Mechanics!.Variables.AddRange(cad.Variables);
            a.Mechanics.AdoptLooseSketches(cad.Sketches);
            a.Cad = null;
        }
        if (a.Mechanics!.Sketches is { } loose)
        {
            a.Mechanics.AdoptLooseSketches(loose);
            a.Mechanics.Sketches = null;
        }
        a.Version = FormatVersion.Current;
        foreach (var (name, bytes) in assets) a.Mechanics.Files.Add(name, bytes);
        return a;
    }

    private static void MigrateTextures(JsonObject root, int version, Dictionary<string, byte[]> files)
    {
        try
        {
            if (root["mechanics"] is JsonObject mechanics && mechanics["partDefinitions"] is JsonArray parts)
                foreach (var part in parts.OfType<JsonObject>())
                    if (part["surface"] is JsonObject surface)
                        foreach (string key in new[] { "colorTexture", "normalTexture", "metallicRoughnessTexture", "emissionTexture" })
                            Migrate(surface, key, "png");
            if (root["lighting"] is JsonObject lighting) Migrate(lighting, "hdri", "hdr");
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or InvalidOperationException)
        {
            throw new JsonException("montaje.json: textura antigua no válida. " + ex.Message, ex);
        }

        void Migrate(JsonObject owner, string key, string extension)
        {
            if (!owner.TryGetPropertyValue(key, out var value)) return;
            if (version >= 6) throw new JsonException($"montaje.json v6 no admite «{key}»; usa «{key}File».");
            if (value is not null)
            {
                string encoded = value.GetValue<string>();
                if (encoded.Length > (ProjectAssets.MaxBytes + 2) / 3 * 4) throw new InvalidDataException("La textura supera 8 MB.");
                string name = ProjectAssets.Add(files, Convert.FromBase64String(encoded), extension);
                if (owner[key + "File"] is { } reference && reference.GetValue<string>() != name)
                    throw new InvalidDataException($"«{key}» y «{key}File» no coinciden.");
                owner[key + "File"] = name;
            }
            owner.Remove(key);
        }
    }

    /// <summary>Quita del montaje las piezas cuyo modelo no está en el catálogo (con sus cables lógicos y físicos, símbolos, medidas y rótulos) y devuelve (referencia, definitionId) de cada una; vacío si todas eran conocidas.</summary>
    public static List<(string Reference, string DefinitionId)> DropUnknown(Assembly assembly, ComponentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentNullException.ThrowIfNull(catalog);
        var known = catalog.Components.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        var dropped = assembly.Circuit.Components.Where(c => !known.Contains(c.DefinitionId)).Select(c => (c.Reference, c.DefinitionId)).ToList();
        if (dropped.Count == 0) return dropped;
        var gone = dropped.Select(d => d.Reference).ToHashSet(StringComparer.Ordinal);
        var wires = assembly.Circuit.Wires.Where(w => gone.Contains(w.A.Component) || gone.Contains(w.B.Component)).Select(w => w.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var (reference, _) in dropped)
        {
            assembly.Circuit.Remove(reference);
            assembly.Mechanics.RemoveBody(reference);
        }
        assembly.Layout3D.Placements.RemoveAll(p => gone.Contains(p.Reference));
        assembly.Layout3D.Wires.RemoveAll(w => w.A.Pin is { } a && gone.Contains(a.Component) || w.B.Pin is { } b && gone.Contains(b.Component) || w.CircuitWireId is { } id && wires.Contains(id));
        assembly.Schematic.Symbols.RemoveAll(s => gone.Contains(s.Reference));
        assembly.Schematic.Wires.RemoveAll(w => wires.Contains(w.WireId));
        assembly.Measurements.RemoveAll(m => m.A.Pin is { } a && gone.Contains(a.Component) || m.B.Pin is { } b && gone.Contains(b.Component));
        return dropped;
    }
}
