// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json.Serialization;
using Unicomp.Core.Cad;
using Unicomp.Core.Geometry;

namespace Unicomp.Core.Mechanics;

/// <summary>Modeled (diseno-cad.md D-014.5): pieza del CAD, con DefinitionId = la <c>PartDefinition</c> y Configuration = su variante.</summary>
public enum PartKind { Sheet, Stock, Commercial, Imported, Modeled }

public enum Process { Laser, CncRouter, HandCut, Fdm, Bought, Saw }

public enum ProjectionMethod { First, Third }

public enum SectionShape { Tube, Rod, Rect, RectTube }

public enum JointKind { Bolted, Bearing, Slot, Glued, PrintedRivet, Contact }

public enum SupportKind { Fixed, Pinned, Roller, Table }

public enum LoadKind { Force, Torque, Pressure, Mass, Wind, SelfWeight, Heat }

public enum LoadDuration { ShortTerm, Sustained }

/// <summary>Posición en mm y giro como cuaternión, en el marco del ensamble.</summary>
public readonly record struct Pose(Vector3 Position, float Qx = 0, float Qy = 0, float Qz = 0, float Qw = 1);

/// <summary>Sección de un perfil (Stock) en mm: D y Wall en tubo y varilla; B × H (y Wall) en el rectangular.</summary>
public sealed record StockSection(SectionShape Shape, double D = 0, double Wall = 0, double B = 0, double H = 0);

/// <summary>Impresión FDM: dirección de construcción en el marco de la pieza, relleno (%), perímetros y altura de capa (mm).</summary>
public sealed record PrintSettings(Vector3 BuildDirection, double Infill = 20, int Perimeters = 4, double LayerHeight = 0.2)
{
    /// <summary>La de una pieza FDM sin ajustes propios (la que pone el importador): +z, 20 %, 4 perímetros, capa de 0,2.</summary>
    public static PrintSettings Default { get; } = new(new Vector3(0, 0, 1));

    /// <summary>Ancho del brim (mm; 0 sin brim). En la tanda, una pieza con más brim que las otras ocupa la diferencia por cada lado.</summary>
    public double Brim { get; init; }

    /// <summary>Separación con las vecinas en la cama (mm entre sus huellas más 1 mm, con los brims de la tanda dentro); null: la de la impresora.</summary>
    public double? Spacing { get; init; }
}

/// <summary>
/// Pieza mecánica (diseno-mecanica.md §2.2). Thickness es una expresión en T («T», «T+0.2»); Section y Length, de un Stock;
/// DefinitionId, de una Commercial (id de comerciales.json o del catálogo); MeshFile, de una Imported (mecanica/&lt;Id&gt;.stl en el .unicomp).
/// </summary>
public sealed record MechPart(string Id, string Name, PartKind Kind, Pose Pose = default)
{
    public int Quantity { get; init; } = 1;
    public string Group { get; init; } = "";
    public string? MaterialId { get; init; }
    public Process Process { get; init; } = Process.Bought;
    public string? Thickness { get; init; }
    /// <summary>Espesor nominal de la lámina en mm: el valor de T en el perfil y en Thickness.</summary>
    public double NominalThickness { get; init; }
    /// <summary>Perfil de una lámina (Sheet), con medidas en T y Kerf.</summary>
    public SheetProfile? Profile { get; init; }
    public StockSection? Section { get; init; }
    public double Length { get; init; }
    public string? DefinitionId { get; init; }
    /// <summary>Variante de la tabla de diseño de una pieza Modeled (null: los valores de la pieza).</summary>
    public string? Configuration { get; init; }
    public string? MeshFile { get; init; }
    public PrintSettings? Print { get; init; }
    public string Finish { get; init; } = "";
    public string? Tolerance { get; init; }
    public string Notes { get; init; } = "";
    /// <summary>Dónde van en el ensamble las demás copias (Quantity − 1 como mucho): la misma pieza en otro sitio.</summary>
    public IReadOnlyList<Pose>? Copies { get; init; }
    /// <summary>Una Imported que sale de un .scad (diseno-cad.md §7.1): se vuelve a generar con OpenSCAD al cambiar sus variables.</summary>
    public ScadSource? Scad { get; init; }
    /// <summary>
    /// La pieza del circuito que esta pieza mecánica es por fuera (la caja del servo M1, el cuerpo del pulsador SW1, el 49E del KY1): la
    /// física la acopla con su modelo (diseno-micros-fisica.md §5.3, ronda F5). Campo opcional de montaje.json v4 (null no se escribe).
    /// </summary>
    public string? Device { get; init; }
    /// <summary>
    /// La pieza es una banda transportadora (diseno-micros-fisica.md §5.3): al simular con física su superficie se mueve en la dirección
    /// dada (marco de la pieza) y arrastra por fricción lo que lleva encima. Campo opcional de montaje.json v5 (null no se escribe).
    /// </summary>
    public BeltDrive? Belt { get; init; }
}

/// <summary>
/// Cómo se mueve una banda: a <see cref="Speed"/> mm/s fijos o, con <see cref="Roller"/> (una pieza en bisagra, la que mueve el motor),
/// a ω·r de ese rodillo de <see cref="RollerRadius"/> mm.
/// </summary>
public sealed record BeltDrive(Vector3 Direction)
{
    public double Speed { get; init; }
    public string? Roller { get; init; }
    public double RollerRadius { get; init; }
}

/// <summary>
/// El .scad de una pieza importada: Main y Files son entradas del .unicomp (<c>mecanica/scad/&lt;id&gt;/…</c>, el principal y lo que
/// incluye), Values las variables que cambió el alumno (texto de OpenSCAD: <c>130</c>, <c>"chasis"</c>, <c>true</c>) y Origin la ruta de la que vino.
/// </summary>
public sealed record ScadSource(string Main)
{
    public IReadOnlyList<string> Files { get; init; } = [];
    public IReadOnlyDictionary<string, string> Values { get; init; } = new Dictionary<string, string>();
    public string Origin { get; init; } = "";
}

/// <summary>Cuerpo de una pieza electrónica del <c>Circuit</c> (por su referencia), con su posición propia en el ensamble.</summary>
public sealed record MechBody(string Reference, Pose Pose = default);

/// <summary>
/// Unión entre piezas; Hardware son los ids comerciales que la forman (tornillo, tuerca, arandelas, rodamiento) y Axis, el eje del explosionado.
/// En un Slot, Parts[0] lleva la ranura y Parts[1] la pestaña; Params["width"] es el ancho dibujado de la ranura (en las variables de Parts[0]).
/// </summary>
public sealed record MechJoint(string Id, JointKind Kind, IReadOnlyList<string> Parts, IReadOnlyList<string>? Hardware = null, Vector3 Axis = default)
{
    public IReadOnlyDictionary<string, Expr>? Params { get; init; }
    public string Name { get; init; } = "";
}

/// <summary>Apoyo en un punto o cara de una pieza (mm) con su normal.</summary>
public sealed record MechSupport(string PartId, SupportKind Kind, Vector3 Point = default, Vector3 Normal = default);

/// <summary>
/// Carga en N, N·mm, Pa, kg, m/s o W según Kind; una Mass cuelga de un cuerpo electrónico (BodyReference) o de una pieza. Una Force
/// empuja en Direction (si es nula, hacia abajo: −y). Heat es una fuente de calor de Value W con su resistencia térmica a ambiente (°C/W).
/// </summary>
public sealed record MechLoad(string Id, LoadKind Kind, double Value, LoadDuration Duration = LoadDuration.ShortTerm)
{
    public string? PartId { get; init; }
    public string? BodyReference { get; init; }
    public Vector3 Point { get; init; }
    public Vector3 Direction { get; init; }
    /// <summary>Viento: área expuesta (mm²) y coeficiente de arrastre; la fuerza es ½ρv²·Cd·A con v = Value en m/s (§5.1).</summary>
    public double Area { get; init; }
    public double Cd { get; init; }
    /// <summary>Heat: resistencia térmica de la fuente al aire (°C/W) (esfuerzos.py §7).</summary>
    public double ThermalResistance { get; init; }
    public string Name { get; init; } = "";
}

/// <summary>Modelos del nivel 1 (diseno-mecanica.md §5.1).</summary>
public enum CheckModel { Cantilever, EdgeCrush, Bearing, Axial, Euler, ContinuousBeam, MeshSection, PrintedRivet, PlasticThread, Heat }

/// <summary>
/// Comprobación de nivel 1: una instancia de un modelo con sus parámetros (expresiones en las variables de la pieza), las cargas que la
/// alimentan y, si toma su fuerza de otra comprobación (la reacción de un mástil en el zócalo), From y Reaction («top» o «bottom»).
/// </summary>
public sealed record StressCheck(string Id, CheckModel Model, string Name)
{
    public string? PartId { get; init; }
    public IReadOnlyList<string> Loads { get; init; } = [];
    public IReadOnlyDictionary<string, Expr> Params { get; init; } = new Dictionary<string, Expr>();
    public string? From { get; init; }
    public string? Reaction { get; init; }
    public string Note { get; init; } = "";
}

/// <summary>
/// Sección mecánica de montaje.json v4 (D-013): la verdad de los cuerpos. Solo lee el <c>Circuit</c> (D-001): al quitar una pieza
/// electrónica se van su cuerpo y las cargas de masa que colgaban de él.
/// </summary>
public sealed class MechanicsModel
{
    public string Units { get; set; } = "mm";
    public ProjectionMethod Projection { get; set; } = ProjectionMethod.First;
    public string GeneralTolerance { get; set; } = "ISO 2768-m";
    public List<Material> Materials { get; set; } = [];
    public List<MechPart> Parts { get; set; } = [];
    public List<MechBody> Bodies { get; set; } = [];
    public List<MechJoint> Joints { get; set; } = [];
    public List<MechSupport> Supports { get; set; } = [];
    public List<MechLoad> Loads { get; set; } = [];
    public List<StressCheck> Checks { get; set; } = [];
    /// <summary>Relaciones de ensamblaje (diseno-cad.md §4.6); las resuelve <c>AssemblySolver</c>.</summary>
    public List<Mate> Mates { get; set; } = [];
    /// <summary>
    /// Los grupos (Group de MechPart) que no se mueven en bloque: cada pieza suya es un cuerpo aparte. Los demás grupos son
    /// subensamblajes rígidos, como en SolidWorks; una pieza sin grupo es un cuerpo propio.
    /// </summary>
    public List<string> FlexibleGroups { get; set; } = [];
    /// <summary>Estudios de movimiento (diseno-cad.md §4.6): motores sobre ejes, conducidos o no por un sensor del circuito.</summary>
    public List<MotionStudy> MotionStudies { get; set; } = [];
    /// <summary>Estudios de elementos finitos (diseno-mecanica.md §5.2, ronda M4): apoyos y cargas sobre caras de una pieza.</summary>
    public List<FemStudy> FemStudies { get; set; } = [];
    /// <summary>Pasos de la vista explosionada (diseno-cad.md §4.5); los lee el plano de conjunto (M3.6) con <c>ExplodedView</c>.</summary>
    public List<ExplodeStep> Explode { get; set; } = [];
    /// <summary>
    /// true: al simular, las piezas se mueven con la física (Jolt, diseno-micros-fisica.md §5, ronda F5). Campo opcional de montaje.json v4
    /// (null no se escribe): sin él, la simulación no mueve las piezas.
    /// </summary>
    public bool? Physics { get; set; }
    /// <summary>Lo que quema el láser (mm): los contornos se compensan con Kerf/2 al exportar (§6).</summary>
    public double Kerf { get; set; } = 0.15;
    /// <summary>Variables del montaje (diseno-cad.md §4.4: T, kerf, holguras), que usan las cotas de todos los bocetos.</summary>
    public List<CadVariable> Variables { get; set; } = [];
    /// <summary>Las piezas modeladas del CAD (diseno-cad.md §4.7): su árbol, con los bocetos dentro.</summary>
    public List<PartDefinition> PartDefinitions { get; set; } = [];
    /// <summary>Solo lectura de los montajes de la ronda C1, con los bocetos sueltos: <c>AssemblyJson.Read</c> los pasa a una PartDefinition y lo deja en null, así que nunca se escribe.</summary>
    public List<Sketch>? Sketches { get; set; }

    public PartDefinition? FindDefinition(string? id) => id is null ? null : PartDefinitions.Find(d => d.Id == id);

    /// <summary>PD1, PD2…: el primer id de pieza libre.</summary>
    public string NewDefinitionId()
    {
        int n = 1;
        while (PartDefinitions.Any(d => d.Id == "PD" + n.ToString(System.Globalization.CultureInfo.InvariantCulture))) n++;
        return "PD" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Pasa los bocetos sueltos (C1) a una pieza nueva, uno por operación de boceto en el plano XY.</summary>
    internal void AdoptLooseSketches(IEnumerable<Sketch> sketches)
    {
        var list = sketches.ToList();
        if (list.Count == 0) return;
        var part = FindDefinition(AddModeledPart(null, null, 0))!;
        foreach (var s in list)
            part.Features.Add(new Feature(part.NewFeatureId(), FeatureKinds.Sketch) { Name = s.Name, Sketch = s }.WithRefs("plane", TopoRef.Origin("xy")));
    }

    /// <summary>Una pieza modelada nueva y su instancia (Kind Modeled) en el montaje; devuelve el id de la PartDefinition.</summary>
    public string AddModeledPart(string? name, string? materialId, double thickness)
    {
        var def = new PartDefinition { Id = NewDefinitionId(), MaterialId = materialId };
        def.Name = name ?? "Pieza " + def.Id[2..];
        PartDefinitions.Add(def);
        int n = 1;
        while (Parts.Any(p => p.Id == "M" + n.ToString(System.Globalization.CultureInfo.InvariantCulture))) n++;
        Parts.Add(new MechPart("M" + n.ToString(System.Globalization.CultureInfo.InvariantCulture), def.Name, PartKind.Modeled)
        {
            DefinitionId = def.Id, MaterialId = materialId, NominalThickness = thickness, Process = def.Process,
        });
        return def.Id;
    }

    /// <summary>Los planos (diseno-mecanica.md §7, ronda M3): uno por pieza, con lo que el alumno tocó; las vistas y las cotas automáticas se rehacen.</summary>
    public List<Drawings.DrawingSheet> Sheets { get; set; } = [];

    /// <summary>
    /// Lo primero que no vale de los planos, o null: un plano mal formado, ids repetidos, dos planos de la misma pieza o uno de una pieza
    /// que no está (no hay forma de borrar piezas todavía; cuando la haya, quitar la pieza quita su plano en el mismo paso).
    /// </summary>
    public string? SheetProblem()
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var parts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in Sheets)
        {
            if (s.Problem() is { } p) return p;
            if (!ids.Add(s.Id)) return $"dos planos con el id {s.Id}.";
            if (!parts.Add(s.PartId ?? "@" + s.Group)) return s.PartId is not null ? $"dos planos de la pieza {s.PartId}." : s.Group is null ? "dos planos de conjunto." : $"dos planos del subconjunto {s.Group}.";
            if (s.PartId is { } part && !Parts.Any(x => x.Id == part)) return $"el plano {s.Id} es de la pieza {part}, que no está en el montaje.";
        }
        return null;
    }

    /// <summary>El primer id de plano libre: H1, H2…</summary>
    public string NewSheetId()
    {
        int n = 1;
        while (Sheets.Any(s => s.Id == "H" + n.ToString(System.Globalization.CultureInfo.InvariantCulture))) n++;
        return "H" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>La impresora de las piezas FDM (cama, caudal): la tanda de 3MF y la estimación de masa y tiempo.</summary>
    public PrinterSettings Printer { get; set; } = new();

    /// <summary>Mallas de las piezas Imported por su MeshFile («mecanica/P3.stl»): van como archivos del .unicomp, no en el JSON.</summary>
    [JsonIgnore]
    public Dictionary<string, PartMesh> Meshes { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// La teselación de cada instancia de pieza modelada (por su id), la pone quien tiene el kernel (la pestaña Mecánica) al día con
    /// su árbol; no va en el archivo: el .unicomp guarda el sólido en la caché del CAD (C7: así entran en la lista, la masa y la impresión).
    /// </summary>
    [JsonIgnore]
    public Dictionary<string, PartMesh> ModeledMeshes { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Archivos del .unicomp que no van en el JSON ni son mallas: los cuerpos importados de STEP (<c>cad/importado/&lt;id&gt;.brep</c>) y las
    /// fuentes de OpenSCAD (<c>mecanica/scad/&lt;id&gt;/…</c>). Como <see cref="Meshes"/>, uno para todo el historial: un nombre nunca se reutiliza.
    /// </summary>
    [JsonIgnore]
    public Dictionary<string, byte[]> Files { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Las entradas de <see cref="Files"/> que usa el montaje de ahora (las de un import deshecho no se guardan).</summary>
    public IEnumerable<string> UsedFiles() =>
        PartDefinitions.SelectMany(d => d.Features).Where(f => f.Kind == FeatureKinds.Imported).Select(f => f.Param("file")).OfType<string>()
            .Concat(Parts.SelectMany(p => p.Scad?.Files ?? []))
            .Concat(PartDefinitions.SelectMany(p => p.Surface?.TextureFiles() ?? []))
            .Distinct(StringComparer.Ordinal).Where(Files.ContainsKey);

    /// <summary>La malla de una pieza importada o la teselación al día de una modelada; null si no tiene o falta.</summary>
    public PartMesh? MeshOf(MechPart part)
    {
        ArgumentNullException.ThrowIfNull(part);
        return part.Kind switch
        {
            PartKind.Imported when part.MeshFile is { } f => Meshes.GetValueOrDefault(f),
            PartKind.Modeled => ModeledMeshes.GetValueOrDefault(part.Id),
            _ => null,
        };
    }

    /// <summary>La pieza electrónica <paramref name="reference"/> salió del circuito: se quitan su cuerpo y sus cargas de masa.</summary>
    public void RemoveBody(string reference)
    {
        Bodies.RemoveAll(b => b.Reference == reference);
        Loads.RemoveAll(l => l.BodyReference == reference);
    }

    /// <summary>La pieza cambió de referencia en el circuito: el cuerpo y sus cargas la siguen.</summary>
    public void RenameBody(string reference, string newReference)
    {
        for (int i = 0; i < Bodies.Count; i++) if (Bodies[i].Reference == reference) Bodies[i] = Bodies[i] with { Reference = newReference };
        for (int i = 0; i < Loads.Count; i++) if (Loads[i].BodyReference == reference) Loads[i] = Loads[i] with { BodyReference = newReference };
        // La pieza mecánica que es por fuera esa pieza del circuito (la física la acopla por su referencia).
        for (int i = 0; i < Parts.Count; i++) if (Parts[i].Device == reference) Parts[i] = Parts[i] with { Device = newReference };
        // El sensor que conduce un motor es una referencia del circuito: sigue al renombrado (al quitarlo, el estudio lo dice).
        for (int i = 0; i < MotionStudies.Count; i++)
            if (MotionStudies[i].Motors.Any(m => m.Sensor == reference))
                MotionStudies[i] = MotionStudies[i] with { Motors = [.. MotionStudies[i].Motors.Select(m => m.Sensor == reference ? m with { Sensor = newReference } : m)] };
    }

    /// <summary>Las listas con su nombre en el JSON, para que <c>AssemblyJson.Read</c> rechace un null.</summary>
    internal IEnumerable<(string Name, object? Value)> Lists() =>
    [
        ("mechanics.materials", Materials), ("mechanics.parts", Parts), ("mechanics.bodies", Bodies),
        ("mechanics.joints", Joints), ("mechanics.supports", Supports), ("mechanics.loads", Loads), ("mechanics.checks", Checks),
        ("mechanics.mates", Mates), ("mechanics.flexibleGroups", FlexibleGroups), ("mechanics.motionStudies", MotionStudies), ("mechanics.explode", Explode),
        .. (Explode ?? []).Where(s => s is not null).SelectMany(s => new (string, object?)[] { ("mechanics.explode.id", s.Id), ("mechanics.explode.parts", s.Parts), ("mechanics.explode.name", s.Name) }),
        .. (MotionStudies ?? []).Where(s => s is not null).SelectMany(StudyLists),
        ("mechanics.femStudies", FemStudies),
        .. (FemStudies ?? []).Where(s => s is not null).SelectMany(FemLists),
        .. (Mates ?? []).Where(m => m is not null).SelectMany(MateLists),
        ("mechanics.variables", Variables), ("mechanics.printer", Printer), ("mechanics.partDefinitions", PartDefinitions),
        ("mechanics.sheets", Sheets),
        .. SketchLists("mechanics.sketches", Sketches), .. PartLists(PartDefinitions), .. SheetLists(Sheets),
    ];

    private static (string Name, object? Value)[] RefLists(string name, MateRef? r) =>
        r is null ? [] : [(name + ".partId", r.PartId), (name + ".face", r.Face)];

    private static IEnumerable<(string Name, object? Value)> MateLists(Mate m)
    {
        yield return ("mechanics.mates.id", m.Id);
        yield return ("mechanics.mates.name", m.Name);
        yield return ("mechanics.mates.a", m.A);
        foreach (var item in RefLists("mechanics.mates.a", m.A)) yield return item;
        foreach (var item in RefLists("mechanics.mates.b", m.B)) yield return item;
    }

    private static IEnumerable<(string Name, object? Value)> StudyLists(MotionStudy s)
    {
        yield return ("mechanics.motionStudies.id", s.Id);
        yield return ("mechanics.motionStudies.name", s.Name);
        yield return ("mechanics.motionStudies.motors", s.Motors);
        foreach (var m in s.Motors ?? [])
        {
            if (m is null) continue;
            yield return ("mechanics.motionStudies.motors.id", m.Id);
            yield return ("mechanics.motionStudies.motors.axis", m.Axis);
            foreach (var item in RefLists("mechanics.motionStudies.motors.axis", m.Axis)) yield return item;
        }
        if (s.Plot is { } plot)
        {
            yield return ("mechanics.motionStudies.plot.a", plot.A);
            foreach (var item in RefLists("mechanics.motionStudies.plot.a", plot.A)) yield return item;
            foreach (var item in RefLists("mechanics.motionStudies.plot.b", plot.B)) yield return item;
            yield return ("mechanics.motionStudies.plot.name", plot.Name);
        }
    }

    private static IEnumerable<(string Name, object? Value)> FemLists(FemStudy s)
    {
        yield return ("mechanics.femStudies.id", s.Id);
        yield return ("mechanics.femStudies.name", s.Name);
        yield return ("mechanics.femStudies.partId", s.PartId);
        yield return ("mechanics.femStudies.conditions", s.Conditions);
        foreach (var c in s.Conditions ?? [])
        {
            if (c is null) continue;
            yield return ("mechanics.femStudies.conditions.id", c.Id);
            yield return ("mechanics.femStudies.conditions.face", c.Face);
            foreach (var item in RefLists("mechanics.femStudies.conditions.face", c.Face)) yield return item;
        }
    }

    private static IEnumerable<(string Name, object? Value)> SheetLists(List<Drawings.DrawingSheet>? sheets)
    {
        foreach (var s in sheets ?? [])
        {
            if (s is null) continue;
            yield return ("mechanics.sheets.id", s.Id);
            yield return ("mechanics.sheets.front", s.Front);
            yield return ("mechanics.sheets.notes", s.Notes);
            yield return ("mechanics.sheets.fields", s.Fields);
            if (s.Fields is { } f)
                foreach (var v in new[] { f.Title, f.Number, f.Author, f.Checked, f.Approved, f.Owner, f.Revision, f.Date, f.Status }) yield return ("mechanics.sheets.fields", v);
            yield return ("mechanics.sheets.dimensions", s.Dimensions);
            yield return ("mechanics.sheets.suppressed", s.Suppressed);
            yield return ("mechanics.sheets.confirmed", s.Confirmed);
            foreach (var d in s.Dimensions ?? [])
            {
                if (d is null) continue;
                yield return ("mechanics.sheets.dimensions.id", d.Id);
                yield return ("mechanics.sheets.dimensions.view", d.View);
                yield return ("mechanics.sheets.dimensions.prefix", d.Prefix);
                yield return ("mechanics.sheets.dimensions.anchors", d.Anchors);
                foreach (string? anchor in d.Anchors ?? []) yield return ("mechanics.sheets.dimensions.anchors", anchor);
            }
        }
    }

    /// <summary>
    /// Lo de dentro de cada pieza modelada que no puede ser null: su id, sus listas (variables, variantes con sus valores y
    /// suprimidas, operaciones), y de cada operación su id, su tipo, los valores de sus parámetros, sus referencias (con las
    /// caras de aristas y vértices, a cualquier profundidad) y su boceto.
    /// </summary>
    internal static IEnumerable<(string Name, object? Value)> PartLists(List<PartDefinition>? parts)
    {
        const string P = "mechanics.partDefinitions";
        foreach (var part in parts ?? [])
        {
            if (part is null) continue;
            yield return (P + ".id", part.Id);
            yield return (P + ".variables", part.Variables);
            yield return (P + ".configurations", part.Configurations);
            foreach (var c in part.Configurations ?? [])
            {
                if (c is null) continue;
                yield return (P + ".configurations.name", c.Name);
                yield return (P + ".configurations.values", c.Values);
                yield return (P + ".configurations.values", c.Values?.Values);
                yield return (P + ".configurations.suppressed", c.Suppressed);
            }
            yield return (P + ".features", part.Features);
            foreach (var f in part.Features ?? [])
            {
                if (f is null) continue;
                yield return (P + ".features.id", f.Id);
                yield return (P + ".features.kind", f.Kind);
                yield return (P + ".features.params", f.Params);
                yield return (P + ".features.params", f.Params?.Values);
                yield return (P + ".features.refs", f.Refs);
                foreach (var list in f.Refs?.Values ?? [])
                {
                    yield return (P + ".features.refs", list);
                    foreach (var item in RefLists(P + ".features.refs.faces", list)) yield return item;
                }
                if (f.Sketch is { } s) foreach (var item in SketchLists(P + ".features.sketch", [s])) yield return item;
            }
        }
    }

    private static IEnumerable<(string Name, object? Value)> RefLists(string name, IReadOnlyList<TopoRef>? refs)
    {
        foreach (var r in refs ?? [])
        {
            if (r?.Faces is not { } faces) continue;
            yield return (name, faces);
            foreach (var item in RefLists(name, faces)) yield return item;
        }
    }

    /// <summary>Las listas de dentro de cada boceto (entidades, restricciones y sus referencias).</summary>
    internal static IEnumerable<(string Name, object? Value)> SketchLists(string prefix, List<Sketch>? sketches)
    {
        foreach (var sketch in sketches ?? [])
        {
            if (sketch is null) continue;
            yield return (prefix + ".entities", sketch.Entities);
            yield return (prefix + ".constraints", sketch.Constraints);
            foreach (var c in sketch.Constraints ?? []) yield return (prefix + ".constraints.refs", c?.Refs);
        }
    }
}
