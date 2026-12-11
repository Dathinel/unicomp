// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Editor;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Cad;

public enum SketchTool
{
    Select,
    Point,
    Line,
    Arc,
    Circle,
    Rectangle,
    Slot,
    Dimension,
}

/// <summary>Restricción que se pondrá sola al soltar el clic, con dónde dibujar su icono (mm).</summary>
public sealed record InferredConstraint(ConstraintKind Kind, double X, double Y);

/// <summary>
/// Edición de bocetos sin interfaz (diseno-cad.md §3 y C1.5): herramientas, restricciones automáticas al dibujar,
/// selección, arrastre que respeta las restricciones, cotas con expresión y variables. Cada acción aceptada es un paso del
/// historial único (<see cref="CircuitViews.EditCad"/>); arrastrar cuenta como uno al soltar. La App solo traduce
/// píxeles a mm y pinta.
/// </summary>
public sealed class SketchSession(EditorSession owner)
{
    /// <summary>Ángulo (grados) por debajo del cual una línea casi horizontal o vertical lo queda del todo.</summary>
    public const double AxisSnapDegrees = 3;

    private readonly List<string> _selection = [];
    private readonly List<(double X, double Y, string? Point, string? Curve)> _clicks = [];
    private (double X, double Y, string? Point, string? Curve) _hover;
    private bool _noInference;
    private string? _chainEnd;
    private Sketch? _dragStart;
    private List<string>? _dragPoints;
    private (double X, double Y) _dragFrom;
    private bool _dragMoved;
    private SolveResult? _result;
    private (object? Assembly, int Version, string? Sketch) _resultKey;

    private CircuitViews Views => owner.Views;

    public SketchTool Tool { get; private set; }

    /// <summary>Las entidades nuevas salen como construcción (tecla X sin nada elegido).</summary>
    public bool ConstructionMode { get; private set; }

    /// <summary>La operación de boceto activa (su id en el árbol de la pieza).</summary>
    public string ActiveId { get; private set; } = "";

    /// <summary>Sube con cada cambio visible: la vista repinta.</summary>
    public int Revision { get; private set; }

    public IReadOnlyList<string> Selection => _selection;

    /// <summary>Por qué no se hizo lo último (selección que no encaja, expresión mal escrita), o null.</summary>
    public string? Notice { get; private set; }

    /// <summary>La cota recién creada, para que la vista abra su cuadro de edición.</summary>
    public string? EditingDimension { get; set; }

    public MechanicsModel Mechanics => Views.Assembly.Mechanics;

    /// <summary>La pieza en la que se dibuja (la del contexto Pieza; los bocetos viven en su árbol, diseno-cad.md §4.7).</summary>
    public PartDefinition? Part => owner.Part.Definition;

    /// <summary>Los bocetos de la pieza, en el orden del árbol.</summary>
    public IReadOnlyList<Sketch> Sketches => [.. SketchFeatures(Part).Select(f => f.Sketch!)];

    public Sketch? Sketch => ActiveFeature(Part)?.Sketch;

    private Feature? ActiveFeature(PartDefinition? part) => SketchFeatures(part).FirstOrDefault(f => f.Id == ActiveId) ?? SketchFeatures(part).FirstOrDefault();

    private static IEnumerable<Feature> SketchFeatures(PartDefinition? part) => part?.Features.Where(f => f.Sketch is not null) ?? [];

    /// <summary>Todos los bocetos del montaje (de todas las piezas), para regenerar en cadena al cambiar una variable.</summary>
    private static IEnumerable<Sketch> AllSketches(MechanicsModel m) => m.PartDefinitions.SelectMany(d => SketchFeatures(d)).Select(f => f.Sketch!);

    public bool Dragging => _dragPoints is not null;

    /// <summary>Lo que se está dibujando: entidades provisionales (ids con «~»).</summary>
    public IReadOnlyList<SketchEntity> Preview { get; private set; } = [];

    public IReadOnlyList<InferredConstraint> Inferred { get; private set; } = [];

    /// <summary>Punto bajo el ratón al que se engancharía el siguiente clic, o null.</summary>
    public string? SnapPoint => _hover.Point;

    public string? SnapCurve => _hover.Curve;

    /// <summary>Resultado del resolvedor para el boceto activo; se recalcula si el montaje cambió (deshacer incluido).</summary>
    public SolveResult Result
    {
        get
        {
            var key = ((object?)Views.Assembly, Views.VisualVersion, Sketch?.Id);
            if (_result is not null && Equals(key, _resultKey)) return _result;
            _resultKey = key;
            _result = Sketch is { } s ? SketchSolver.Solve(s.Clone(), Lookup) : new SolveResult();
            return _result;
        }
    }

    /// <summary>«Boceto 1: 4 grados de libertad», para la barra de estado.</summary>
    public string Status => Sketch is { } s ? $"{s.Name}: {Result.Summary}" : "Boceto vacío: elija Línea (L), Rectángulo (R) o Circunferencia (C)";

    private VariableValues _variableValues = new();
    private (object? Cad, int Version, string? Part) _variablesKey = (null, -1, null);

    /// <summary>Las variables que ve el boceto: las del montaje y, con una pieza abierta, las suyas, T y kerf (se recalculan si el montaje cambió).</summary>
    public VariableValues Variables
    {
        get
        {
            var key = ((object?)Mechanics, Views.VisualVersion, Part?.Id);
            if (Equals(key, _variablesKey)) return _variableValues;
            _variablesKey = key;
            _variableValues = VariablesOf(Mechanics, Part);
            return _variableValues;
        }
    }

    private VariableValues VariablesOf(MechanicsModel model, PartDefinition? part) =>
        part is null ? VariableTable.Evaluate(model.Variables.Where(v => !PartRegenerator.Reserved.Contains(v.Name)).Select(v => (v.Name, v.Expr, (string?)v.Unit)), n => n == "kerf" ? new Quantity(model.Kerf, 1) : null) : PartRegenerator.Variables(part, owner.Part.Context(part, model));

    public Quantity? Lookup(string name) => Variables.Lookup(name);

    private void Touch() => Revision++;

    public void SetTool(SketchTool tool)
    {
        Tool = tool;
        _clicks.Clear();
        _chainEnd = null;
        Preview = [];
        Inferred = [];
        Notice = null;
        Touch();
    }

    /// <summary>Esc: suelta lo que se dibujaba, luego vuelve a Seleccionar, luego vacía la selección. Devuelve si hizo algo.</summary>
    public bool Cancel()
    {
        if (_dragPoints is not null) { CancelDrag(); return true; }
        if (_clicks.Count > 0 || _chainEnd is not null) { _clicks.Clear(); _chainEnd = null; Preview = []; Inferred = []; Touch(); return true; }
        if (Tool != SketchTool.Select) { SetTool(SketchTool.Select); return true; }
        if (_selection.Count > 0) { _selection.Clear(); Touch(); return true; }
        return false;
    }

    public void SelectOnly(params string[] ids)
    {
        _selection.Clear();
        _selection.AddRange(ids);
        Touch();
    }

    /// <summary>
    /// Nuevo boceto vacío y activo en la pieza abierta (si no hay, se crea una), sobre <paramref name="plane"/> (el plano XY si no
    /// se da): una operación de boceto en el árbol, delante de la barra de retroceso. Un paso de deshacer.
    /// </summary>
    public void NewSketch(TopoRef? plane = null)
    {
        string id = "";
        Views.EditCad("boceto nuevo", () =>
        {
            var part = owner.Part.Ensure();
            int n = 1;
            while (SketchFeatures(part).Any(f => f.Sketch!.Id == "S" + n.ToString(CultureInfo.InvariantCulture))) n++;
            var sketch = new Sketch { Id = "S" + n.ToString(CultureInfo.InvariantCulture), Name = $"Boceto {n.ToString(CultureInfo.InvariantCulture)}" };
            id = part.NewFeatureId();
            part.Insert(new Feature(id, FeatureKinds.Sketch) { Name = sketch.Name, Sketch = sketch }.WithRefs("plane", plane ?? TopoRef.Origin("xy")));
        });
        ActiveId = id;
        owner.Part.Select(id);
        SetTool(SketchTool.Select);
    }

    /// <summary>Activa un boceto de la pieza, por el id de su operación o el del boceto.</summary>
    public void Activate(string id)
    {
        ActiveId = SketchFeatures(Part).FirstOrDefault(f => f.Id == id || f.Sketch!.Id == id)?.Id ?? id;
        _selection.Clear();
        SetTool(SketchTool.Select);
    }

    /// <summary>Edita el boceto activo (creándolo si no hay) y lo resuelve, todo en un paso de deshacer.</summary>
    private void Edit(string label, Action<Sketch> apply)
    {
        Views.EditCad(label, () =>
        {
            var part = owner.Part.Ensure();
            var feature = ActiveFeature(part);
            if (feature is null)
            {
                feature = new Feature(part.NewFeatureId(), FeatureKinds.Sketch) { Name = "Boceto 1", Sketch = new Sketch() }.WithRefs("plane", TopoRef.Origin("xy"));
                part.Insert(feature);
            }
            ActiveId = feature.Id;
            var sketch = feature.Sketch!;
            apply(sketch);
            SketchSolver.Solve(sketch, Lookup);
        });
        Touch();
    }

    // --- Elegir ---

    /// <summary>La entidad más cercana a (x, y) dentro de <paramref name="radius"/> mm: primero los puntos, luego las curvas.</summary>
    public string? Pick(double x, double y, double radius, Func<SketchEntity, bool>? filter = null)
    {
        if (Sketch is not { } s) return null;
        string? best = null;
        double bestD = radius;
        foreach (var e in s.Entities.Where(e => e.Kind == SketchEntityKind.Point && (filter?.Invoke(e) ?? true)))
        {
            double d = Math.Sqrt(Sq(e.X - x) + Sq(e.Y - y));
            if (d <= bestD) (best, bestD) = (e.Id, d);
        }
        if (best is not null) return best;
        foreach (var e in s.Entities.Where(e => e.Kind != SketchEntityKind.Point && (filter?.Invoke(e) ?? true)))
        {
            double d = DistanceTo(s, e, x, y);
            if (d <= bestD) (best, bestD) = (e.Id, d);
        }
        return best;
    }

    private static double Sq(double v) => v * v;

    /// <summary>Distancia de (x, y) a la curva (segmento, circunferencia o arco).</summary>
    public static double DistanceTo(Sketch sketch, SketchEntity e, double x, double y)
    {
        ArgumentNullException.ThrowIfNull(sketch);
        ArgumentNullException.ThrowIfNull(e);
        switch (e.Kind)
        {
            case SketchEntityKind.Point: return Math.Sqrt(Sq(e.X - x) + Sq(e.Y - y));
            case SketchEntityKind.Line:
                {
                    var (ax, ay) = sketch.PointOf(e.A!);
                    var (bx, by) = sketch.PointOf(e.B!);
                    double dx = bx - ax, dy = by - ay, len2 = dx * dx + dy * dy;
                    double t = len2 > 0 ? Math.Clamp(((x - ax) * dx + (y - ay) * dy) / len2, 0, 1) : 0;
                    return Math.Sqrt(Sq(ax + t * dx - x) + Sq(ay + t * dy - y));
                }
            case SketchEntityKind.Circle:
                {
                    var (cx, cy) = sketch.PointOf(e.A!);
                    return Math.Abs(Math.Sqrt(Sq(x - cx) + Sq(y - cy)) - e.Radius);
                }
            default:
                {
                    var (cx, cy) = sketch.PointOf(e.A!);
                    var (sx, sy) = sketch.PointOf(e.B!);
                    var (ex, ey) = sketch.PointOf(e.C!);
                    double r = Math.Sqrt(Sq(sx - cx) + Sq(sy - cy));
                    if (InSweep(Math.Atan2(sy - cy, sx - cx), Math.Atan2(ey - cy, ex - cx), Math.Atan2(y - cy, x - cx)))
                        return Math.Abs(Math.Sqrt(Sq(x - cx) + Sq(y - cy)) - r);
                    return Math.Min(Math.Sqrt(Sq(x - sx) + Sq(y - sy)), Math.Sqrt(Sq(x - ex) + Sq(y - ey)));
                }
        }
    }

    private static bool InSweep(double start, double end, double a)
    {
        double sweep = Normalize(end - start), at = Normalize(a - start);
        return at <= sweep;
    }

    private static double Normalize(double a)
    {
        a %= 2 * Math.PI;
        return a < 0 ? a + 2 * Math.PI : a;
    }

    // --- Ratón ---

    /// <summary>El ratón se movió (sin botón): actualiza el enganche y la vista previa.</summary>
    public void Hover(double x, double y, double pick, bool noInference = false)
    {
        _noInference = noInference;
        _hover = Snap(x, y, pick);
        UpdatePreview();
        Touch();
    }

    private (double X, double Y, string? Point, string? Curve) Snap(double x, double y, double pick)
    {
        if (_noInference || Sketch is not { } s || Tool is SketchTool.Select or SketchTool.Dimension) return (x, y, null, null);
        // No se engancha a lo que ya está dibujando el mismo trazo.
        if (Pick(x, y, pick, e => e.Kind == SketchEntityKind.Point) is { } p && s.Find(p) is { } pe) return (pe.X, pe.Y, p, null);
        if (Pick(x, y, pick, e => e.Kind != SketchEntityKind.Point) is { } c && s.Find(c) is { } ce)
        {
            var (px, py) = Project(s, ce, x, y);
            return (px, py, null, c);
        }
        return (x, y, null, null);
    }

    private static (double X, double Y) Project(Sketch s, SketchEntity e, double x, double y)
    {
        if (e.Kind == SketchEntityKind.Line)
        {
            var (ax, ay) = s.PointOf(e.A!);
            var (bx, by) = s.PointOf(e.B!);
            double dx = bx - ax, dy = by - ay, len2 = dx * dx + dy * dy;
            double t = len2 > 0 ? ((x - ax) * dx + (y - ay) * dy) / len2 : 0;
            return (ax + t * dx, ay + t * dy);
        }
        var (cx, cy) = s.PointOf(e.A!);
        double r = s.RadiusOf(e), d = Math.Sqrt(Sq(x - cx) + Sq(y - cy));
        return d > 0 ? (cx + (x - cx) * r / d, cy + (y - cy) * r / d) : (x, y);
    }

    /// <summary>Botón pulsado: con una herramienta de dibujo es un clic más del trazo; en Seleccionar elige y empieza a arrastrar.</summary>
    public void Press(double x, double y, double pick, bool noInference = false, bool extend = false)
    {
        Notice = null;
        _noInference = noInference;
        if (Tool == SketchTool.Select || Tool == SketchTool.Dimension)
        {
            string? hit = Pick(x, y, pick);
            if (Tool == SketchTool.Dimension)
            {
                // Cota: se eligen las entidades con clics y un clic en vacío la pone ahí.
                if (hit is not null) { if (!_selection.Remove(hit)) _selection.Add(hit); }
                else if (_selection.Count > 0 && AddDimension(labelAt: (x, y)) is not null) _selection.Clear();
                Touch();
                return;
            }
            if (hit is null)
            {
                if (!extend) _selection.Clear();
                Touch();
                return;
            }
            if (extend)
            {
                if (!_selection.Remove(hit)) _selection.Add(hit);
            }
            else if (!_selection.Contains(hit)) SelectOnly(hit);
            StartDrag(hit, x, y);
            Touch();
            return;
        }
        _hover = Snap(x, y, pick);
        _clicks.Add(_hover);
        int needed = Tool switch
        {
            SketchTool.Point => 1,
            SketchTool.Line or SketchTool.Circle or SketchTool.Rectangle => 2,
            _ => 3,
        };
        if (Tool == SketchTool.Line && _chainEnd is not null && _clicks.Count == 1) needed = 1;
        if (_clicks.Count >= needed) CommitTool();
        UpdatePreview();
        Touch();
    }

    /// <summary>Un clic completo de dibujo (pulsar y soltar en el mismo sitio), para pruebas y la autoprueba.</summary>
    public void Click(double x, double y, double pick = 0.5, bool noInference = false)
    {
        Hover(x, y, pick, noInference);
        Press(x, y, pick, noInference);
        Release();
    }

    private void StartDrag(string hit, double x, double y)
    {
        if (Sketch is not { } s || s.Find(hit) is not { } e) return;
        _dragPoints = e.Kind switch
        {
            SketchEntityKind.Point => [e.Id],
            SketchEntityKind.Line => [e.A!, e.B!],
            SketchEntityKind.Circle => [e.A!],
            _ => [e.A!, e.B!, e.C!],
        };
        _dragStart = s.Clone();
        _dragFrom = (x, y);
        _dragMoved = false;
    }

    /// <summary>Arrastrando: lo elegido sigue al ratón y el resto se acomoda respetando las restricciones (sin paso de deshacer hasta soltar).</summary>
    public SolveResult? DragTo(double x, double y)
    {
        if (_dragPoints is not { } points || _dragStart is not { } start || Sketch is not { } s) return null;
        _dragMoved = true;
        double dx = x - _dragFrom.X, dy = y - _dragFrom.Y;
        // Se parte siempre de la posición de antes del arrastre: el resultado no depende de la historia del ratón.
        s.Entities = [.. start.Entities];
        var drags = points.Select(id => start.Find(id)!).Select(p => new SketchDrag(p.Id, p.X + dx, p.Y + dy)).ToList();
        var result = SketchSolver.Solve(s, Lookup, drags, analyze: false);
        if (!result.Converged) s.Entities = [.. start.Entities];
        Touch();
        return result;
    }

    /// <summary>Soltar: si se arrastró, deja la posición como un solo paso de deshacer.</summary>
    public void Release()
    {
        if (_dragPoints is null) return;
        var start = _dragStart!;
        var moved = _dragMoved;
        var final = Sketch!.Entities.ToList();
        Sketch.Entities = [.. start.Entities];
        _dragPoints = null;
        _dragStart = null;
        if (moved) Edit("arrastrar en el boceto", s => s.Entities = final);
        Touch();
    }

    private void CancelDrag()
    {
        if (_dragStart is { } start && Sketch is { } s) s.Entities = [.. start.Entities];
        _dragPoints = null;
        _dragStart = null;
        Touch();
    }

    // --- Herramientas ---

    private void UpdatePreview()
    {
        Inferred = [];
        if (Tool is SketchTool.Select or SketchTool.Dimension || (_clicks.Count == 0 && _chainEnd is null))
        {
            Preview = [];
            var only = new List<InferredConstraint>();
            if (Tool is not (SketchTool.Select or SketchTool.Dimension)) AddSnapIcon(only, _hover);
            Inferred = only;
            return;
        }
        var probe = new Sketch { Id = "~" };
        var clicks = _clicks.Append(_hover).ToList();
        if (Tool == SketchTool.Line && _chainEnd is not null && Sketch?.Find(_chainEnd) is { } end) clicks.Insert(0, (end.X, end.Y, _chainEnd, null));
        var icons = new List<InferredConstraint>();
        Build(probe, clicks, icons, preview: true);
        Preview = probe.Entities;
        Inferred = icons;
    }

    private static void AddSnapIcon(List<InferredConstraint> icons, (double X, double Y, string? Point, string? Curve) c)
    {
        if (c.Point is not null) icons.Add(new InferredConstraint(ConstraintKind.Coincident, c.X, c.Y));
        else if (c.Curve is not null) icons.Add(new InferredConstraint(ConstraintKind.PointOnCurve, c.X, c.Y));
    }

    private void CommitTool()
    {
        var clicks = _clicks.ToList();
        if (Tool == SketchTool.Line && _chainEnd is not null && Sketch?.Find(_chainEnd) is { } end) clicks.Insert(0, (end.X, end.Y, _chainEnd, null));
        _clicks.Clear();
        // Un trazo de longitud cero no crea nada.
        if (clicks.Count >= 2 && Math.Abs(clicks[0].X - clicks[1].X) < 1e-9 && Math.Abs(clicks[0].Y - clicks[1].Y) < 1e-9 && Tool != SketchTool.Point) return;
        string label = Tool switch
        {
            SketchTool.Point => "punto",
            SketchTool.Line => "línea",
            SketchTool.Arc => "arco",
            SketchTool.Circle => "circunferencia",
            SketchTool.Rectangle => "rectángulo",
            _ => "ranura",
        };
        string? last = null;
        Edit(label, s =>
        {
            var created = Build(s, clicks, [], preview: false);
            last = created;
        });
        // La línea sigue desde su extremo, como una polilínea, hasta Esc o hasta cerrar sobre un punto que ya existía.
        _chainEnd = Tool == SketchTool.Line && clicks[^1].Point is null ? last : null;
    }

    private static double Dist((double X, double Y, string?, string?) a, (double X, double Y, string?, string?) b) => Math.Sqrt(Sq(a.X - b.X) + Sq(a.Y - b.Y));

    /// <summary>Crea en <paramref name="s"/> lo que dibujan los clics con la herramienta activa, más sus restricciones propias y las inferidas. Devuelve el último punto (para seguir la polilínea).</summary>
    private string? Build(Sketch s, List<(double X, double Y, string? Point, string? Curve)> c, List<InferredConstraint> icons, bool preview)
    {
        bool construction = ConstructionMode;
        string Point(double x, double y, string? owner)
        {
            string id = s.NewId("P");
            s.Entities.Add(new SketchEntity(id, SketchEntityKind.Point) { X = x, Y = y, Owner = owner, Construction = construction });
            return id;
        }
        void Constrain(ConstraintKind kind, params string[] refs)
        {
            if (preview) return;
            s.Constraints.Add(new SketchConstraint(s.NewId("K"), kind, refs));
        }
        // Lo que se engancha al clic: coincidente con un punto o sobre una curva.
        void Infer(string point, (double X, double Y, string? Point, string? Curve) click)
        {
            if (_noInference) return;
            AddSnapIcon(icons, click);
            if (click.Point is { } p && s.Find(p) is not null) Constrain(ConstraintKind.Coincident, point, p);
            else if (click.Curve is { } k && s.Find(k) is not null) Constrain(ConstraintKind.PointOnCurve, point, k);
        }
        string Line(double ax, double ay, double bx, double by, bool axes)
        {
            string id = s.NewId("L");
            s.Entities.Add(new SketchEntity(id, SketchEntityKind.Line) { Construction = construction });
            string a = Point(ax, ay, id), b = Point(bx, by, id);
            s.Entities[s.Entities.FindIndex(e => e.Id == id)] = s.Entities.First(e => e.Id == id) with { A = a, B = b };
            if (axes && !_noInference)
            {
                double angle = Math.Abs(Math.Atan2(by - ay, bx - ax) * 180 / Math.PI);
                var (mx, my) = ((ax + bx) / 2, (ay + by) / 2);
                if (angle < AxisSnapDegrees || angle > 180 - AxisSnapDegrees) { Constrain(ConstraintKind.Horizontal, id); icons.Add(new(ConstraintKind.Horizontal, mx, my)); }
                else if (Math.Abs(angle - 90) < AxisSnapDegrees) { Constrain(ConstraintKind.Vertical, id); icons.Add(new(ConstraintKind.Vertical, mx, my)); }
            }
            return id;
        }
        string Arc(double cx, double cy, double sx, double sy, double ex, double ey)
        {
            string id = s.NewId("A");
            s.Entities.Add(new SketchEntity(id, SketchEntityKind.Arc) { Construction = construction });
            string ce = Point(cx, cy, id), st = Point(sx, sy, id), en = Point(ex, ey, id);
            s.Entities[s.Entities.FindIndex(e => e.Id == id)] = s.Entities.First(e => e.Id == id) with { A = ce, B = st, C = en };
            return id;
        }
        SketchEntity E(string id) => s.Find(id)!;

        switch (Tool)
        {
            case SketchTool.Point:
                {
                    string p = Point(c[0].X, c[0].Y, null);
                    Infer(p, c[0]);
                    return p;
                }
            case SketchTool.Line:
                {
                    var (a, b) = (c[0], c[^1]);
                    string l = Line(a.X, a.Y, b.X, b.Y, axes: true);
                    Infer(E(l).A!, a);
                    Infer(E(l).B!, b);
                    return E(l).B;
                }
            case SketchTool.Circle:
                {
                    string id = s.NewId("C");
                    s.Entities.Add(new SketchEntity(id, SketchEntityKind.Circle) { Radius = Math.Max(Dist(c[0], c[^1]), 1e-3), Construction = construction });
                    string ce = Point(c[0].X, c[0].Y, id);
                    s.Entities[s.Entities.FindIndex(e => e.Id == id)] = E(id) with { A = ce };
                    Infer(ce, c[0]);
                    return ce;
                }
            case SketchTool.Arc:
                {
                    var center = c[0];
                    var start = c[1];
                    if (c.Count < 3)
                    {
                        string guide = Line(center.X, center.Y, start.X, start.Y, axes: false);
                        return E(guide).B;
                    }
                    var end = c[2];
                    double r = Dist(center, start);
                    double ang = Math.Atan2(end.Y - center.Y, end.X - center.X);
                    var (ex, ey) = (center.X + r * Math.Cos(ang), center.Y + r * Math.Sin(ang));
                    // Siempre antihorario de inicio a fin: si se dibujó al revés, se intercambian.
                    bool ccw = (start.X - center.X) * (ey - center.Y) - (start.Y - center.Y) * (ex - center.X) >= 0;
                    // El fin va donde el rayo del tercer clic corta la circunferencia: solo se ata a lo enganchado si eso está en ella.
                    var tie = Math.Abs(Dist(center, end) - r) <= 1e-6 * Math.Max(1, r) ? end : end with { Point = null, Curve = null };
                    var (s0, e0, ps, pe) = ccw ? ((start.X, start.Y), (ex, ey), start, tie) : ((ex, ey), (start.X, start.Y), tie, start);
                    string id = Arc(center.X, center.Y, s0.Item1, s0.Item2, e0.Item1, e0.Item2);
                    Infer(E(id).A!, center);
                    Infer(E(id).B!, ps);
                    Infer(E(id).C!, pe);
                    return E(id).C;
                }
            case SketchTool.Rectangle:
                {
                    var (a, b) = (c[0], c[^1]);
                    if (Math.Abs(a.X - b.X) < 1e-9 || Math.Abs(a.Y - b.Y) < 1e-9)
                    {
                        Line(a.X, a.Y, b.X, b.Y, axes: false);
                        return null;
                    }
                    (double, double)[] corners = [(a.X, a.Y), (b.X, a.Y), (b.X, b.Y), (a.X, b.Y)];
                    var lines = new string[4];
                    for (int k = 0; k < 4; k++) lines[k] = Line(corners[k].Item1, corners[k].Item2, corners[(k + 1) % 4].Item1, corners[(k + 1) % 4].Item2, axes: false);
                    for (int k = 0; k < 4; k++) Constrain(ConstraintKind.Coincident, E(lines[k]).B!, E(lines[(k + 1) % 4]).A!);
                    Constrain(ConstraintKind.Horizontal, lines[0]);
                    Constrain(ConstraintKind.Horizontal, lines[2]);
                    Constrain(ConstraintKind.Vertical, lines[1]);
                    Constrain(ConstraintKind.Vertical, lines[3]);
                    Infer(E(lines[0]).A!, a);
                    Infer(E(lines[1]).B!, b);
                    return null;
                }
            default:
                {
                    // Ranura: dos centros y el radio (tercer clic a la distancia del semiancho).
                    var (c1, c2) = (c[0], c[1]);
                    if (c.Count < 3)
                    {
                        Line(c1.X, c1.Y, c2.X, c2.Y, axes: false);
                        return null;
                    }
                    double len = Dist(c1, c2);
                    if (len < 1e-9) return null;
                    double ux = (c2.X - c1.X) / len, uy = (c2.Y - c1.Y) / len;
                    // El semiancho es la distancia del tercer clic al eje de la ranura.
                    double r = Math.Max(Math.Abs((c[2].X - c1.X) * -uy + (c[2].Y - c1.Y) * ux), 1e-3);
                    double nx = -uy * r, ny = ux * r;
                    // Arco 1 alrededor de c1 de (c1 + n) a (c1 − n), antihorario por detrás; arco 2 alrededor de c2 de (c2 − n) a (c2 + n).
                    string arc1 = Arc(c1.X, c1.Y, c1.X + nx, c1.Y + ny, c1.X - nx, c1.Y - ny);
                    string arc2 = Arc(c2.X, c2.Y, c2.X - nx, c2.Y - ny, c2.X + nx, c2.Y + ny);
                    string top = Line(c2.X + nx, c2.Y + ny, c1.X + nx, c1.Y + ny, axes: false);
                    string bottom = Line(c1.X - nx, c1.Y - ny, c2.X - nx, c2.Y - ny, axes: false);
                    Constrain(ConstraintKind.Coincident, E(arc1).C!, E(bottom).A!);
                    Constrain(ConstraintKind.Coincident, E(bottom).B!, E(arc2).B!);
                    Constrain(ConstraintKind.Coincident, E(arc2).C!, E(top).A!);
                    Constrain(ConstraintKind.Coincident, E(top).B!, E(arc1).B!);
                    Constrain(ConstraintKind.Tangent, top, arc1);
                    Constrain(ConstraintKind.Tangent, bottom, arc1);
                    Constrain(ConstraintKind.Tangent, top, arc2);
                    Constrain(ConstraintKind.Tangent, bottom, arc2);
                    Constrain(ConstraintKind.Equal, arc1, arc2);
                    double angle = Math.Abs(Math.Atan2(uy, ux) * 180 / Math.PI);
                    if (!_noInference && (angle < AxisSnapDegrees || angle > 180 - AxisSnapDegrees)) { Constrain(ConstraintKind.Horizontal, E(arc1).A!, E(arc2).A!); icons.Add(new(ConstraintKind.Horizontal, (c1.X + c2.X) / 2, (c1.Y + c2.Y) / 2)); }
                    else if (!_noInference && Math.Abs(angle - 90) < AxisSnapDegrees) { Constrain(ConstraintKind.Vertical, E(arc1).A!, E(arc2).A!); icons.Add(new(ConstraintKind.Vertical, (c1.X + c2.X) / 2, (c1.Y + c2.Y) / 2)); }
                    Infer(E(arc1).A!, c1);
                    Infer(E(arc2).A!, c2);
                    return null;
                }
        }
    }

    // --- Restricciones y cotas ---

    /// <summary>Kinds de la selección: P punto, L línea, C curva.</summary>
    private string SelectionKinds(Sketch s) => string.Concat(_selection.Select(id => KindOf(s, id)));

    /// <summary>Pone la restricción <paramref name="kind"/> sobre la selección; si no encaja, deja el motivo en <see cref="Notice"/>.</summary>
    public bool Constrain(ConstraintKind kind)
    {
        Notice = null;
        if (Sketch is not { } s || _selection.Count == 0)
        {
            Notice = "Elija primero las entidades (clic; Ctrl+clic para añadir).";
            Touch();
            return false;
        }
        string k = SelectionKinds(s);
        var refs = _selection.ToList();
        // Ordena la selección como la pide el tipo (punto antes que línea, etc.).
        List<string> Order(params char[] order) => [.. refs.OrderBy(id => Array.IndexOf(order, KindOf(s, id)))];
        List<string>? ordered = kind switch
        {
            ConstraintKind.Coincident when k is "PP" or "PL" or "LP" or "PC" or "CP" => Order('P', 'L', 'C'),
            ConstraintKind.PointOnCurve when k is "PL" or "LP" or "PC" or "CP" => Order('P', 'L', 'C'),
            ConstraintKind.Horizontal or ConstraintKind.Vertical when k is "L" or "PP" => refs,
            ConstraintKind.Parallel or ConstraintKind.Perpendicular or ConstraintKind.Collinear when k == "LL" => refs,
            ConstraintKind.Tangent when k is "LC" or "CL" or "CC" => refs,
            ConstraintKind.Equal when k is "LL" or "CC" => refs,
            ConstraintKind.Concentric when k == "CC" => refs,
            ConstraintKind.Symmetric when k is "PPL" or "PLP" or "LPP" => Order('P', 'L'),
            ConstraintKind.Midpoint when k is "PL" or "LP" => Order('P', 'L'),
            ConstraintKind.Fixed when k.Length >= 1 && !k.Contains('?', StringComparison.Ordinal) => refs,
            _ => null,
        };
        if (ordered is null)
        {
            Notice = $"{Capital(Describe(kind))} no se aplica a la selección ({k.Length} entidades). {Hint(kind)}";
            Touch();
            return false;
        }
        Edit(Describe(kind), sk =>
        {
            if (kind == ConstraintKind.Fixed)
                foreach (var id in ordered)
                {
                    var e = sk.Find(id)!;
                    sk.Constraints.Add(new SketchConstraint(sk.NewId("K"), kind, [id]) { X = e.X, Y = e.Y });
                }
            else sk.Constraints.Add(new SketchConstraint(sk.NewId("K"), kind, ordered));
        });
        return true;
    }

    private static char KindOf(Sketch s, string id) => s.Find(id)?.Kind switch
    {
        SketchEntityKind.Point => 'P',
        SketchEntityKind.Line => 'L',
        null => '?',
        _ => 'C',
    };

    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpper(s[0], CultureInfo.CurrentCulture) + s[1..];

    public static string Describe(ConstraintKind kind) => kind switch
    {
        ConstraintKind.Coincident => "coincidente",
        ConstraintKind.Horizontal => "horizontal",
        ConstraintKind.Vertical => "vertical",
        ConstraintKind.Parallel => "paralelo",
        ConstraintKind.Perpendicular => "perpendicular",
        ConstraintKind.Tangent => "tangente",
        ConstraintKind.Equal => "igual",
        ConstraintKind.Symmetric => "simétrico",
        ConstraintKind.Fixed => "fijo",
        ConstraintKind.PointOnCurve => "punto sobre curva",
        ConstraintKind.Midpoint => "punto medio",
        ConstraintKind.Concentric => "concéntrico",
        ConstraintKind.Collinear => "colineal",
        ConstraintKind.Distance => "distancia",
        ConstraintKind.HorizontalDistance => "distancia horizontal",
        ConstraintKind.VerticalDistance => "distancia vertical",
        ConstraintKind.Angle => "ángulo",
        ConstraintKind.Radius => "radio",
        ConstraintKind.Diameter => "diámetro",
        _ => "longitud de arco",
    };

    private static string Hint(ConstraintKind kind) => kind switch
    {
        ConstraintKind.Coincident => "Elija dos puntos, o un punto y una curva.",
        ConstraintKind.PointOnCurve => "Elija un punto y una línea, arco o circunferencia.",
        ConstraintKind.Horizontal or ConstraintKind.Vertical => "Elija una línea o dos puntos.",
        ConstraintKind.Parallel or ConstraintKind.Perpendicular or ConstraintKind.Collinear => "Elija dos líneas.",
        ConstraintKind.Tangent => "Elija una línea y un arco o circunferencia, o dos curvas.",
        ConstraintKind.Equal => "Elija dos líneas o dos curvas.",
        ConstraintKind.Concentric => "Elija dos arcos o circunferencias.",
        ConstraintKind.Symmetric => "Elija dos puntos y la línea de simetría.",
        ConstraintKind.Midpoint => "Elija un punto y una línea.",
        _ => "Elija una entidad.",
    };

    /// <summary>
    /// Cota de la selección con su valor actual: una línea o dos puntos dan distancia; punto y línea, distancia a la recta;
    /// dos líneas, ángulo (o distancia si son paralelas); una circunferencia, diámetro; un arco, radio. Devuelve su id.
    /// </summary>
    public string? AddDimension(ConstraintKind? kind = null, (double X, double Y)? labelAt = null)
    {
        Notice = null;
        if (Sketch is not { } s || _selection.Count == 0)
        {
            Notice = "Elija una línea, dos puntos, un punto y una línea, dos líneas o una curva para acotar.";
            Touch();
            return null;
        }
        string k = SelectionKinds(s);
        var refs = _selection.ToList();
        ConstraintKind? auto = k switch
        {
            "L" or "PP" => ConstraintKind.Distance,
            "PL" or "LP" => ConstraintKind.Distance,
            "LL" => Parallel(s, refs) ? ConstraintKind.Distance : ConstraintKind.Angle,
            "C" => s.Find(refs[0])!.Kind == SketchEntityKind.Circle ? ConstraintKind.Diameter : ConstraintKind.Radius,
            _ => null,
        };
        var chosen = kind ?? auto;
        if (chosen is not { } dim)
        {
            Notice = "No sé acotar esa selección: elija una línea, dos puntos, un punto y una línea, dos líneas o una curva.";
            Touch();
            return null;
        }
        if (k is "LP") refs.Reverse();
        var probe = new SketchConstraint("~", dim, refs);
        if (SketchSolver.Measure(s, probe) is not { } value)
        {
            Notice = $"La cota de {Describe(dim)} no se aplica a esa selección.";
            Touch();
            return null;
        }
        // El ángulo se guarda positivo: si ahora mide negativo, se invierte el orden de las líneas.
        if (dim == ConstraintKind.Angle && value < 0) { refs.Reverse(); value = -value; }
        var (lx, ly) = labelAt ?? LabelSpot(s, refs, dim);
        string id = "";
        Edit($"cota de {Describe(dim)}", sk =>
        {
            id = sk.NewId("K");
            sk.Constraints.Add(new SketchConstraint(id, dim, refs) { Expr = Format(Math.Abs(value)), Name = sk.NewDimensionName(), X = lx, Y = ly });
        });
        EditingDimension = id;
        return id;
    }

    private static bool Parallel(Sketch s, List<string> lines)
    {
        var (a, b) = (s.Find(lines[0])!, s.Find(lines[1])!);
        var (a1, a2, b1, b2) = (s.PointOf(a.A!), s.PointOf(a.B!), s.PointOf(b.A!), s.PointOf(b.B!));
        double ux = a2.X - a1.X, uy = a2.Y - a1.Y, wx = b2.X - b1.X, wy = b2.Y - b1.Y;
        double cross = ux * wy - uy * wx, norm = Math.Sqrt((ux * ux + uy * uy) * (wx * wx + wy * wy));
        return norm == 0 || Math.Abs(cross) / norm < 1e-6;
    }

    /// <summary>
    /// Dónde va el rótulo de una cota nueva, fuera de la figura como en un plano: la horizontal debajo, la vertical a la
    /// izquierda, la de una línea a un lado de ella; cada nueva del mismo tipo un escalón más lejos para no pisarse.
    /// </summary>
    private static (double X, double Y) LabelSpot(Sketch s, List<string> refs, ConstraintKind kind)
    {
        var all = s.Entities.Where(e => e.Kind == SketchEntityKind.Point).ToList();
        double size = all.Count == 0 ? 50 : Math.Max(all.Max(e => e.X) - all.Min(e => e.X), all.Max(e => e.Y) - all.Min(e => e.Y));
        // Escalón: un 8 % del lado mayor de la figura, con 4 mm como mínimo.
        double step = Math.Max(4, size * 0.08);
        var (x, y, dx, dy) = FirstSpot(s, refs, kind, all, step);
        // Si cae sobre el rótulo de otra cota, se aleja un escalón más hacia fuera.
        for (int k = 0; k < 20 && s.Constraints.Any(c => c.IsDimension && Math.Abs(c.X - x) < step * 4 && Math.Abs(c.Y - y) < step * 0.6); k++)
            (x, y) = (x + dx * step, y + dy * step);
        return (x, y);
    }

    /// <summary>Primer sitio del rótulo y la dirección «hacia fuera» en que se aleja si choca.</summary>
    private static (double X, double Y, double Dx, double Dy) FirstSpot(Sketch s, List<string> refs, ConstraintKind kind, List<SketchEntity> all, double step)
    {
        var first = s.Find(refs[0]);
        if (first?.Kind is SketchEntityKind.Circle or SketchEntityKind.Arc)
        {
            var (cx, cy) = s.PointOf(first.A!);
            double r = s.RadiusOf(first);
            return (cx + r * 0.9, cy + r * 0.9, 0.7, 0.7);
        }
        var pts = new List<(double X, double Y)>();
        foreach (var id in refs)
        {
            if (s.Find(id) is not { } e) continue;
            if (e.Kind == SketchEntityKind.Point) pts.Add((e.X, e.Y));
            else { pts.Add(s.PointOf(e.A!)); pts.Add(s.PointOf(e.B!)); }
        }
        if (pts.Count == 0) return (0, 0, 0, -1);
        double midX = pts.Average(p => p.X), midY = pts.Average(p => p.Y);
        switch (kind)
        {
            case ConstraintKind.HorizontalDistance: return (midX, pts.Min(p => p.Y) - step, 0, -1);
            case ConstraintKind.VerticalDistance: return (pts.Min(p => p.X) - step, midY, -1, 0);
        }
        if (pts.Count == 2)
        {
            // A un lado de lo medido, el contrario al centro de la figura.
            double dx = pts[1].X - pts[0].X, dy = pts[1].Y - pts[0].Y, len = Math.Sqrt(dx * dx + dy * dy);
            if (len > 1e-9)
            {
                double nx = -dy / len, ny = dx / len;
                double cx = all.Count == 0 ? midX : all.Average(e => e.X), cy = all.Count == 0 ? midY : all.Average(e => e.Y);
                if ((midX - cx) * nx + (midY - cy) * ny < 0) (nx, ny) = (-nx, -ny);
                return (midX + nx * step, midY + ny * step, nx, ny);
            }
        }
        return (midX, midY + step, 0, 1);
    }

    public static string Format(double v) => Math.Round(v, 3).ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>Cambia la expresión de una cota; si da error se deja como estaba y el motivo queda en <see cref="Notice"/>.</summary>
    public bool SetExpression(string constraintId, string expr)
    {
        Notice = null;
        if (Sketch is not { } s || s.Constraints.FirstOrDefault(c => c.Id == constraintId) is not { } con) return false;
        var probe = s.Clone();
        int at = probe.Constraints.FindIndex(c => c.Id == constraintId);
        probe.Constraints[at] = con with { Expr = expr.Trim(), Reference = false };
        var result = SketchSolver.Solve(probe, Lookup, analyze: false);
        if (result.Errors.TryGetValue(constraintId, out var error))
        {
            Notice = error;
            Touch();
            return false;
        }
        Edit($"cota {con.Name}", sk =>
        {
            int i = sk.Constraints.FindIndex(c => c.Id == constraintId);
            sk.Constraints[i] = sk.Constraints[i] with { Expr = expr.Trim(), Reference = false };
        });
        if (!Result.Converged) Notice = "La cota no se puede cumplir con el resto de restricciones: mire las que salen en rojo.";
        return true;
    }

    /// <summary>Pasa una cota de conductora a referencia (solo mide) o al revés.</summary>
    public void ToggleReference(string constraintId)
    {
        if (Sketch?.Constraints.FirstOrDefault(c => c.Id == constraintId) is not { IsDimension: true } con) return;
        double? measured = Result.Measured.TryGetValue(constraintId, out var m) ? m : null;
        Edit(con.Reference ? "cota conductora" : "cota de referencia", sk =>
        {
            int i = sk.Constraints.FindIndex(c => c.Id == constraintId);
            sk.Constraints[i] = con with { Reference = !con.Reference, Expr = con.Reference || measured is null ? con.Expr : Format(Math.Abs(measured.Value)) };
        });
    }

    /// <summary>Mueve el rótulo de una cota (la vista lo arrastra).</summary>
    public void MoveLabel(string constraintId, double x, double y) =>
        Edit("mover cota", sk =>
        {
            int i = sk.Constraints.FindIndex(c => c.Id == constraintId);
            if (i >= 0) sk.Constraints[i] = sk.Constraints[i] with { X = x, Y = y };
        });

    /// <summary>Borra lo elegido (entidades con sus puntos y restricciones, o restricciones sueltas).</summary>
    public bool DeleteSelection()
    {
        if (Sketch is null || _selection.Count == 0) return false;
        var ids = _selection.ToList();
        Edit("borrar en el boceto", s => s.Remove(ids));
        _selection.Clear();
        _chainEnd = null;
        return true;
    }

    /// <summary>Quita una restricción o cota.</summary>
    public void RemoveConstraint(string constraintId) => Edit("quitar restricción", s => s.Constraints.RemoveAll(c => c.Id == constraintId));

    /// <summary>X: con algo elegido, lo pasa a construcción o lo devuelve; sin nada, cambia el modo de las entidades nuevas.</summary>
    public void ToggleConstruction()
    {
        if (Sketch is { } s && _selection.Count > 0)
        {
            var ids = _selection.ToHashSet(StringComparer.Ordinal);
            bool to = !_selection.All(id => s.Find(id)?.Construction == true);
            Edit(to ? "a construcción" : "quitar construcción", sk =>
            {
                for (int i = 0; i < sk.Entities.Count; i++)
                    if (ids.Contains(sk.Entities[i].Id) || sk.Entities[i].Owner is { } o && ids.Contains(o)) sk.Entities[i] = sk.Entities[i] with { Construction = to };
            });
            return;
        }
        ConstructionMode = !ConstructionMode;
        Touch();
    }

    // --- Variables globales ---

    /// <summary>Crea o cambia una variable del montaje; si la tabla queda con error en ella, no se aplica.</summary>
    public bool SetVariable(string name, string expr, string unit = "mm", string comment = "")
    {
        Notice = null;
        if (PartRegenerator.Reserved.Contains(name))
        {
            Notice = PartRegenerator.ReservedMessage(name);
            Touch();
            return false;
        }
        var list = Mechanics.Variables.Where(v => v.Name != name).Append(new CadVariable(name, expr, unit, comment)).ToList();
        var values = VariableTable.Evaluate(list.Select(v => (v.Name, v.Expr, (string?)v.Unit)));
        if (values.Errors.TryGetValue(name, out var error))
        {
            Notice = error;
            Touch();
            return false;
        }
        Views.EditCad($"variable {name}", () =>
        {
            var cad = Views.Assembly.Mechanics;
            int i = cad.Variables.FindIndex(v => v.Name == name);
            if (i >= 0) cad.Variables[i] = new CadVariable(name, expr, unit, comment);
            else cad.Variables.Add(new CadVariable(name, expr, unit, comment));
            // Las cotas que usan la variable siguen al nuevo valor en todos los bocetos de todas las piezas.
            foreach (var part in cad.PartDefinitions)
            {
                var lookup = VariablesOf(cad, part);
                foreach (var f in SketchFeatures(part)) SketchSolver.Solve(f.Sketch!, lookup.Lookup);
            }
        });
        Touch();
        return true;
    }

    public void RemoveVariable(string name)
    {
        Views.EditCad($"quitar variable {name}", () => Views.Assembly.Mechanics.Variables.RemoveAll(v => v.Name == name));
        Touch();
    }

    /// <summary>Dónde se usa una variable: las variables, las cotas y los parámetros de operación cuya expresión la nombra.</summary>
    public IEnumerable<string> UsesOf(string name)
    {
        var cad = Mechanics;
        foreach (var v in cad.Variables.Concat(cad.PartDefinitions.SelectMany(d => d.Variables)))
            if (SafeNames(v.Expr).Contains(name)) yield return v.Name;
        foreach (var sk in AllSketches(cad))
            foreach (var c in sk.Constraints.Where(c => c.Expr is not null))
                if (SafeNames(c.Expr!).Contains(name)) yield return $"{c.Name ?? c.Id}@{sk.Name}";
        foreach (var d in cad.PartDefinitions)
            foreach (var f in d.Features)
                foreach (var (key, value) in f.Params)
                    if (SafeNames(value).Contains(name)) yield return $"{key}@{f.Name}";
    }

    private static IReadOnlyList<string> SafeNames(string expr)
    {
        try { return Expression.Parse(expr).Names; }
        catch (ExpressionException) { return []; }
    }
}
