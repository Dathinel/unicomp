// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Numerics;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Geometry;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Printing;

namespace Unicomp.App.Views.Mechanics.Logic;

/// <summary>Una fila del árbol de piezas: cabecera de grupo (PartId null) o pieza con su cantidad, material y espesor, y su estado peor.</summary>
internal sealed record MechanicsTreeRow(string Text, string? PartId, CheckStatus Status);

/// <summary>Una pieza para el 3D: su malla (metros), dónde va y su estado (rojo, ámbar o bien) para teñirla.</summary>
internal sealed record MechanicsSceneItem(string PartId, TriangleMesh Mesh, Matrix4x4 World, CheckStatus Status)
{
    /// <summary>Se pinta en fantasma: el resto del montaje mientras se edita una pieza (diseno-cad.md §8.1).</summary>
    public bool Ghost { get; init; }
    /// <summary>Pieza modelada que se está regenerando: se ve su última forma buena, en gris.</summary>
    public bool Stale { get; init; }
    /// <summary>El mapa de colores de un estudio de esfuerzos (o su marcador): se pinta con sus colores, sin teñir.</summary>
    public bool Map { get; init; }
}

/// <summary>
/// La impresión de una pieza FDM (diseno-cad.md §9, ronda C7): las orientaciones (las tres mejores, la de ahora y el veredicto), su
/// análisis fino, la imprimibilidad, el soporte en gramos y minutos y el mapa de voladizos de la orientación de ahora.
/// </summary>
internal sealed record PrintingInfo(OrientationResult Orientation, PrintabilityReport Report, double SupportGrams, double SupportMinutes, TriangleMesh Map);

/// <summary>
/// Lo que enseña la pestaña Mecánica (diseno-mecanica.md §9, ronda M1.8), sin WinUI para poder probarlo: el árbol por grupo, el
/// inspector de la pieza, las comprobaciones con lo que bloquea arriba, la lista de materiales y la escena 3D.
/// </summary>
internal sealed class MechanicsPanel(MechanicsModel model, MaterialLibrary materials, CommercialLibrary commercials)
{
    private static readonly CultureInfo Es = SpanishNumbers.Culture;
    private List<CheckResult>? _checks;
    private List<MechBomLine>? _bom;
    private (double Grams, double Hours, int Spools)? _totals;
    private bool _totalsDone;
    private List<string>? _blockers;
    private List<MechanicsSceneItem>? _scene;
    private readonly Dictionary<string, List<Alternative>> _alternatives = new(StringComparer.Ordinal);

    /// <summary>
    /// Una copia del modelo para calcular fuera del hilo de la interfaz (listas propias y su propio diccionario de mallas: lo que la
    /// interfaz edite después no la toca; las piezas, las mallas y lo demás son inmutables o se reemplazan al editar).
    /// </summary>
    public static MechanicsModel Snapshot(MechanicsModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var copy = MechanicsAlternatives.Clone(model);
        copy.Meshes = new Dictionary<string, PartMesh>(model.Meshes, StringComparer.Ordinal);
        copy.ModeledMeshes = new Dictionary<string, PartMesh>(model.ModeledMeshes, StringComparer.Ordinal);
        copy.Files = new Dictionary<string, byte[]>(model.Files, StringComparer.Ordinal);
        return copy;
    }

    /// <summary>La huella de lo que mira una comprobación de interferencias: las piezas (records: cambian al moverlas o cambiarlas) y las mallas.</summary>
    public static (List<MechPart> Parts, object Meshes) InterferenceKey(MechanicsModel model, IEnumerable<object?> modeled)
    {
        ArgumentNullException.ThrowIfNull(model);
        return ([.. model.Parts], string.Join(",", modeled.Select(m => m is null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(m))) + "|" + model.Meshes.Count);
    }

    /// <summary>¿Sigue valiendo una comprobación hecha con la huella <paramref name="key"/>?</summary>
    public static bool SameKey((List<MechPart> Parts, object Meshes) key, (List<MechPart> Parts, object Meshes) now) =>
        key.Parts.SequenceEqual(now.Parts) && Equals(key.Meshes, now.Meshes);

    /// <summary>Calcula de una vez lo que enseña la pestaña (comprobaciones, lista, impresión, bloqueos, escena y las alternativas de <paramref name="selected"/>): se llama en otro hilo.</summary>
    public MechanicsPanel Prepare(string? selected)
    {
        _ = Assembly;
        _ = Checks;
        _ = Bom();
        _ = PrintTotals();
        _ = Blockers();
        _ = Scene();
        if (selected is not null)
        {
            _ = Alternatives(selected);
            _ = Printing(selected);
        }
        return this;
    }

    public MechanicsModel Model => model;

    /// <summary>El modelo de la sesión del que salió la copia (<see cref="Snapshot"/>): la escena se encuadra de nuevo solo si cambia.</summary>
    public MechanicsModel? Origin { get; init; }

    public MaterialLibrary Materials { get; } = materials.With(model.Materials);

    private static string TablePath(string directory, string name, Rodaje.Packages.PackageLocations? locations)
    {
        if (locations is not null)
        {
            var scan = Rodaje.Packages.PackageLibrary.Scan(locations, "unicomp", Unicomp.Core.Catalog.LibrarySet.ReadOptions);
            var package = scan.Find("unicomp-mecanica");
            if (package?.Manifest.Items.FirstOrDefault(i => i.File == name) is { File: { } relative })
                return Unicomp.Core.Catalog.LibrarySet.Inside(package.Directory, relative);
        }
        string loose = Path.Combine(directory, name);
        return File.Exists(loose) ? loose : Path.Combine(directory, "unicomp-mecanica", name);
    }

    /// <summary>Lee materiales.json y comerciales.json de la biblioteca; null y el motivo si faltan o están dañados.</summary>
    public static (MaterialLibrary? Materials, CommercialLibrary? Commercials, string? Error) Load(string libraryDirectory, Rodaje.Packages.PackageLocations? locations = null)
    {
        try
        {
            return (MechanicsLibraryJson.ReadMaterials(File.ReadAllText(TablePath(libraryDirectory, "materiales.json", locations))),
                MechanicsLibraryJson.ReadCommercials(File.ReadAllText(TablePath(libraryDirectory, "comerciales.json", locations))), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return (null, null, $"No se pudo leer la biblioteca mecánica ({ex.Message}). Corra build\\exportar-biblioteca.py.");
        }
    }

    /// <summary>El resultado al día de cada pieza modelada (<c>PartSession.ResultOf</c>): sin él, las modeladas bloquean la exportación.</summary>
    public Func<MechPart, Unicomp.Core.Cad.PartResult?>? Modeled { get; init; }

    public FabricationExport Export(string title) => new(model, materials, commercials) { Title = title, Modeled = Modeled, Interference = Interference };

    /// <summary>Las de nivel 1 más las del ensamblaje: relaciones que no se cumplen y, si se comprobaron, las interferencias (D-014 regla 9).</summary>
    public IReadOnlyList<CheckResult> Checks => _checks ??= [.. new StrengthChecks(model, materials, commercials).Run(), .. AssemblyChecks.From(model, Assembly, Interference)];

    /// <summary>El ensamble resuelto desde las Poses: grados de libertad por cuerpo y relaciones en conflicto.</summary>
    public AssemblySolution Assembly => _assembly ??= AssemblySolver.Solve(model);

    private AssemblySolution? _assembly;

    /// <summary>La última comprobación de interferencias de este mismo modelo (null si no se hizo o cambió algo desde entonces).</summary>
    public InterferenceReport? Interference { get; init; }

    /// <summary>«Rotor: 1 (gira en Y)» por cada cuerpo con relaciones, lo fijo al final.</summary>
    public List<(string Text, bool Grounded)> Freedom() =>
        [.. Assembly.Bodies.Where(b => b.Grounded || b.Degrees < 6).OrderBy(b => b.Grounded).ThenByDescending(b => b.Degrees).Select(b => ($"{b.Name}: {b.Text}", b.Grounded))];

    /// <summary>«Concéntrica R5 · Rodamiento del spinner (eje Y) – Tornillo M8 × 60 (eje Y)».</summary>
    public string MateText(Mate mate)
    {
        ArgumentNullException.ThrowIfNull(mate);
        string Ref(MateRef r) => $"{model.Parts.FirstOrDefault(p => p.Id == r.PartId)?.Name ?? r.PartId}{(r.Face.Length > 0 ? $" ({r.Face})" : "")}";
        string value = mate.Value is { } v ? $" = {v.Text}{(mate.Kind is MateKind.Angle ? "°" : mate.Kind is MateKind.Gear ? "" : " mm")}" : "";
        string name = mate.Name.Length > 0 ? mate.Name + " · " : "";
        return $"{AssemblySolver.KindName(mate.Kind)}{value} · {name}{Ref(mate.A)}{(mate.B is { } b ? " – " + Ref(b) : "")}";
    }

    /// <summary>Peor estado de una pieza entre sus comprobaciones (Pass si no tiene).</summary>
    public CheckStatus StatusOf(string partId) =>
        Checks.Where(c => c.PartId == partId).Select(c => c.Status).DefaultIfEmpty(CheckStatus.Pass).Max();

    public List<MechanicsTreeRow> Tree()
    {
        var rows = new List<MechanicsTreeRow>();
        foreach (var g in model.Parts.GroupBy(p => p.Group.Length > 0 ? p.Group : "Sin grupo"))
        {
            rows.Add(new MechanicsTreeRow(g.Key, null, g.Select(p => StatusOf(p.Id)).DefaultIfEmpty(CheckStatus.Pass).Max()));
            foreach (var p in g) rows.Add(new MechanicsTreeRow(Label(p), p.Id, StatusOf(p.Id)));
        }

        return rows;
    }

    /// <summary>«Muro largo 1 · MDF 3 mm · láser», «Tornillo M8 × 60 ×1».</summary>
    public string Label(MechPart p)
    {
        ArgumentNullException.ThrowIfNull(p);
        string qty = p.Quantity > 1 ? $" ×{p.Quantity}" : "";
        return p.Kind switch
        {
            PartKind.Sheet when p.MaterialId is { } m => string.Create(Es, $"{p.Name}{qty} · {Materials.Find(m)?.Name.Split(' ')[0] ?? m} {p.NominalThickness:0.##} mm · {ProcessName(p.Process)}"),
            PartKind.Stock => string.Create(Es, $"{p.Name}{qty} · {p.Length:0} mm"),
            PartKind.Imported when p.MaterialId is { } m => $"{p.Name}{qty} · {Materials.Find(m)?.Name.Split(' ')[0] ?? m} · {ProcessName(p.Process)}",
            _ => $"{p.Name}{qty}",
        };
    }

    public static string ProcessName(Process p) => p switch
    {
        Process.Laser => "láser",
        Process.CncRouter => "router CNC",
        Process.HandCut => "a mano",
        Process.Fdm => "impresión 3D",
        Process.Saw => "corte con segueta",
        _ => "comprado",
    };

    /// <summary>Las líneas del inspector: nombre, tipo, material, espesor, proceso, masa y notas.</summary>
    public List<(string Label, string Value)> Inspector(string partId)
    {
        var p = model.Parts.FirstOrDefault(x => x.Id == partId);
        if (p is null) return [];
        var lines = new List<(string, string)> { ("Pieza", $"{p.Name} ({p.Id})"), ("Grupo", p.Group), ("Cantidad", p.Quantity.ToString(Es)) };
        if (p.MaterialId is { } m) lines.Add(("Material", Materials.Find(m)?.Name ?? $"{m} (no está en la biblioteca)"));
        if (p.Kind == PartKind.Sheet)
        {
            lines.Add(("Espesor", string.Create(Es, $"{p.NominalThickness:0.##} mm nominal; real «{p.Thickness ?? "T"}» = {StrengthChecks.RealThickness(model, p):0.##} mm")));
            lines.Add(("Área neta", string.Create(Es, $"{MechanicsBom.NetArea(model, p) / 100:0.#} cm²")));
        }

        if (p.Kind == PartKind.Stock) lines.Add(("Largo", string.Create(Es, $"{p.Length:0} mm")));
        if (model.MeshOf(p) is { } mesh)
        {
            lines.Add(("Malla", string.Create(Es, $"{mesh.TriangleCount} triángulos, {Math.Abs(mesh.Volume) / 1000:0.##} cm³, {mesh.Size.X:0.#} × {mesh.Size.Y:0.#} × {mesh.Size.Z:0.#} mm; {(mesh.IsClosed ? "estanca" : $"abierta ({mesh.OpenEdges} aristas)")}")));
            if (p.Print is { } print)
                lines.Add(("Impresión", string.Create(Es, $"capa {print.LayerHeight:0.##} mm, {print.Perimeters} perímetros, relleno {print.Infill:0} %")));
            if (MechanicsBom.Printed(model, p, Materials) is { } e)
                lines.Add(("Masa y tiempo", string.Create(Es, $"{e.Grams:0.#} g y {e.Minutes:0} min cada una (maciza: {e.SolidGrams:0.#} g)")));
        }
        else if (p.Kind == PartKind.Imported) lines.Add(("Malla", $"falta ({p.MeshFile})"));
        if (p.DefinitionId is { } id) lines.Add(("Referencia", MechanicsBom.Designation(commercials, id)));
        lines.Add(("Proceso", ProcessName(p.Process)));
        if (p.Notes.Length > 0) lines.Add(("Notas", p.Notes));
        foreach (var c in Checks.Where(c => c.PartId == partId)) lines.Add((c.Status == CheckStatus.Fail ? "⛔ " + c.Name : c.Name, c.Why));
        return lines;
    }

    /// <summary>Las comprobaciones con lo que bloquea arriba, luego los avisos ámbar y luego lo que pasa.</summary>
    public List<CheckResult> OrderedChecks() => [.. Checks.OrderByDescending(c => c.Status).ThenBy(c => c.Name, StringComparer.Ordinal)];

    /// <summary>Los materiales de lámina que tiene el modelo (material y espesor), para el cambio en cadena.</summary>
    public List<(string MaterialId, double Thickness)> SheetStocks() =>
        [.. model.Parts.Where(p => p.Kind == PartKind.Sheet && p.MaterialId is not null && p.Process != Process.Bought).Select(p => (p.MaterialId!, p.NominalThickness)).Distinct()];

    /// <summary>Lo que se puede elegir en el cambio en cadena: las láminas de la biblioteca con un espesor típico.</summary>
    public static IReadOnlyList<(string MaterialId, double Thickness, string Text)> SheetChoices { get; } =
    [
        ("mdf", 3, "MDF de 3 mm"),
        ("mdf", 2.5, "MDF de 2,5 mm"),
        ("carton-corrugado-c", 3, "Cartón corrugado de 3 mm"),
        ("carton-corrugado-c", 3.3, "Cartón corrugado flauta C de 3,3 mm"),
        ("triplex", 3.2, "Triplex de 3,2 mm"),
        ("pmma", 3, "Acrílico de 3 mm"),
    ];

    public List<MechBomLine> Bom() => _bom ??= MechanicsBom.Build(model, materials, commercials);

    /// <summary>Por qué Fabricar no exporta (comprobaciones en rojo y lo que no cabe en la hoja o en la cama).</summary>
    public List<string> Blockers() => _blockers ??= Export("").Blockers(Checks);

    /// <summary>Lo impreso en total (gramos, horas y bobinas), o null si no hay piezas impresas.</summary>
    public (double Grams, double Hours, int Spools)? PrintTotals()
    {
        if (_totalsDone) return _totals;
        var t = MechanicsBom.PrintTotals(model, materials);
        _totals = t.Grams > 0 ? t : null;
        _totalsDone = true;
        return _totals;
    }

    /// <summary>Los candidatos de la pieza (§8), con su FS recalculado, su masa y por qué fallan.</summary>
    public List<Alternative> Alternatives(string partId)
    {
        ArgumentNullException.ThrowIfNull(partId);
        if (_alternatives.TryGetValue(partId, out var cached)) return cached;
        return _alternatives[partId] = model.Parts.Any(p => p.Id == partId) ? MechanicsAlternatives.For(model, partId, materials, commercials) : [];
    }

    private readonly Dictionary<string, PrintingInfo?> _printing = new(StringComparer.Ordinal);

    /// <summary>La impresión de la pieza (null si no es FDM o no tiene malla todavía): orientación automática, imprimibilidad y mapa.</summary>
    public PrintingInfo? Printing(string partId)
    {
        ArgumentNullException.ThrowIfNull(partId);
        if (_printing.TryGetValue(partId, out var cached)) return cached;
        var p = model.Parts.FirstOrDefault(x => x.Id == partId);
        if (p is not { Process: Process.Fdm } || model.MeshOf(p) is not { } mesh) return _printing[partId] = null;
        var up = p.Print?.BuildDirection is { } d ? new System.Numerics.Vector3(d.X, d.Y, d.Z) : System.Numerics.Vector3.UnitZ;
        double density = Materials.Find(p.MaterialId ?? "")?.Density ?? 1240;
        var stresses = AutoOrient.StressesOf(model, p, Checks);
        // La misma malla con los mismos ajustes da lo mismo: un Refresh no vuelve a orientar (lo modelado trae malla nueva al regenerarse).
        string key = string.Join("|", up, p.Print, model.Printer, p.MaterialId, density, string.Join(";", stresses));
        var byKey = PrintingCache.GetOrCreateValue(mesh);
        if (byKey.TryGetValue(key, out var hit)) return _printing[partId] = hit;
        var orient = AutoOrient.Run(mesh, up, model.Printer, p.Print, stresses, density);
        var now = orient.Current.Analysis;
        var report = Printability.Check(mesh, now, model.Printer, p.Print, model.FindDefinition(p.DefinitionId));
        var (g, min) = now.SupportCost(density, model.Printer);
        return _printing[partId] = byKey[key] = new PrintingInfo(orient, report, g, min, OverhangMap.Build(mesh, now, MechanicsMesh.ColorOf(p.MaterialId)));
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PartMesh, System.Collections.Concurrent.ConcurrentDictionary<string, PrintingInfo>> PrintingCache = new();

    /// <summary>«FS 3,2 · 12,4 g» o «✗ flecha de 0,67 mm…» para la fila de una alternativa.</summary>
    public static string AlternativeText(Alternative a)
    {
        ArgumentNullException.ThrowIfNull(a);
        string mass = a.MassGrams is { } g ? string.Create(Es, $" · {g:0.#} g") : "";
        string fs = double.IsPositiveInfinity(a.WorstFs) ? "" : string.Create(Es, $" · FS {a.WorstFs:0.0} del objetivo");
        return a.Ok ? $"{a.Text}{fs}{mass}" : $"{a.Text}: no ({a.Fails[0]})";
    }

    /// <summary>Los plásticos de las piezas impresas del modelo, para el cambio en cadena.</summary>
    public List<string> PrintedMaterials() =>
        [.. model.Parts.Where(p => p.Process == Process.Fdm && p.MaterialId is not null).Select(p => p.MaterialId!).Distinct(StringComparer.Ordinal)];

    /// <summary>Plásticos a los que se puede pasar lo impreso.</summary>
    public List<Material> PrintedChoices() => [.. Materials.Materials.Where(m => m.Kind == MaterialKind.Printed)];

    /// <summary>La escena: cada pieza con malla en su Pose y en la de cada copia.</summary>
    public List<MechanicsSceneItem> Scene()
    {
        if (_scene is not null) return _scene;
        var items = new List<MechanicsSceneItem>();
        foreach (var p in model.Parts)
        {
            TriangleMesh? mesh;
            try
            {
                mesh = MechanicsMesh.Build(p, model, commercials);
            }
            catch (Exception ex) when (ex is KeyNotFoundException or ArgumentException or FormatException)
            {
                continue;
            }

            if (mesh is null || mesh.Positions.Count == 0) continue;
            var status = StatusOf(p.Id);
            items.Add(new MechanicsSceneItem(p.Id, mesh, MechanicsMesh.World(p.Pose), status));
            foreach (var copy in p.Copies ?? []) items.Add(new MechanicsSceneItem(p.Id, mesh, MechanicsMesh.World(copy), status));
        }

        return _scene = items;
    }

    /// <summary>Caja de la escena en metros (para encuadrar la cámara).</summary>
    public static Aabb Bounds(IReadOnlyList<MechanicsSceneItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var min = new System.Numerics.Vector3(float.MaxValue);
        var max = new System.Numerics.Vector3(float.MinValue);
        foreach (var it in items)
        {
            foreach (var corner in Corners(it.Mesh.Min, it.Mesh.Max))
            {
                var w = System.Numerics.Vector3.Transform(corner, it.World);
                min = System.Numerics.Vector3.Min(min, w);
                max = System.Numerics.Vector3.Max(max, w);
            }
        }

        return items.Count == 0 ? new Aabb(new Core.Geometry.Vector3(-0.1f, 0, -0.1f), new Core.Geometry.Vector3(0.1f, 0.1f, 0.1f)) : new Aabb(Core.Geometry.Vector3.From(min), Core.Geometry.Vector3.From(max));
    }

    /// <summary>Caja de lo armado (lo que se levanta más de 15 mm, con lo que tenga debajo dentro): lo que queda plano al lado no entra; si no hay nada armado, todo.</summary>
    public static Aabb FocusBounds(IReadOnlyList<MechanicsSceneItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var standing = items.Where(i => Bounds([i]) is var b && b.Max.Y - b.Min.Y > 0.015f).ToList();
        return Bounds(standing.Count > 0 ? standing : items);
    }

    private static IEnumerable<System.Numerics.Vector3> Corners(System.Numerics.Vector3 a, System.Numerics.Vector3 b)
    {
        for (int i = 0; i < 8; i++) yield return new((i & 1) == 0 ? a.X : b.X, (i & 2) == 0 ? a.Y : b.Y, (i & 4) == 0 ? a.Z : b.Z);
    }
}
