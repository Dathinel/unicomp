// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Fabrication;

namespace Unicomp.Core.Mechanics;

/// <summary>Verde: cumple el objetivo; ámbar: cumple pero con un material «aprox» (deja exportar con aviso); rojo: bloquea.</summary>
public enum CheckStatus { Pass, Warning, Fail }

/// <summary>
/// Resultado de una comprobación (diseno-mecanica.md §5.3): qué es, el esfuerzo y el admisible (en las unidades de Unit), el FS y su
/// objetivo, dónde y por qué, qué cambiar y de dónde salen los números. Value y Detail van en texto listo para la lista.
/// </summary>
public sealed record CheckResult(string Id, string Name, string? PartId, CheckStatus Status, double Stress, double Allowable, string Unit,
    double Fs, double Target, string Where, string Why, string Fix, string Source)
{
    public const string SlotUnit = "mm de juego", SeatUnit = "mm de holgura";

    /// <summary>Las filas del ensamblaje (relaciones e interferencias, C4): se enseñan con su texto, sin esfuerzo ni FS.</summary>
    public const string AssemblyUnit = "ensamblaje";

    public bool Blocks => Status == CheckStatus.Fail;

    public string Summary => Status == CheckStatus.Fail || Unit is SlotUnit or SeatUnit or AssemblyUnit
        ? $"{Name}: {Why}"
        : string.Create(SpanishNumbers.Culture, $"{Name}: {Stress:0.###} {Unit} contra {Allowable:0.###} {Unit}, FS {Fs:0.0} (objetivo {Target:0.#})");
}

/// <summary>
/// Nivel 1 de esfuerzos (diseno-mecanica.md §5.1): evalúa las <see cref="StressCheck"/> del modelo, los encajes de las uniones
/// <see cref="JointKind.Slot"/>, que cada material tenga lo que se le pide y que una lámina con dobleces sea de un material que se dobla.
/// Criterio: metales FS ≥ 2 contra Sy; madera, cartón y acrílico FS ≥ 3 contra Su (Rankine); plásticos FDM con sus admisibles.
/// </summary>
public sealed partial class StrengthChecks(MechanicsModel model, MaterialLibrary materials, CommercialLibrary commercials)
{
    public const double DuctileTarget = 2, BrittleTarget = 3;
    private const double SlotMin = 0, SlotMax = 0.2;

    private readonly MaterialLibrary _materials = materials.With(model.Materials);
    private readonly Dictionary<string, (double M, double V, double Rpm, double Lever)> _out = new(StringComparer.Ordinal);

    private static readonly CultureInfo Es = SpanishNumbers.Culture;

    /// <summary>Variables de una pieza: T (espesor nominal) y Kerf.</summary>
    public static Dictionary<string, double> Variables(MechanicsModel model, MechPart part)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(part);
        return new Dictionary<string, double>(StringComparer.Ordinal) { ["T"] = part.NominalThickness, ["Kerf"] = model.Kerf };
    }

    /// <summary>Espesor real (Thickness, «T» por defecto) en mm.</summary>
    public static double RealThickness(MechanicsModel model, MechPart part)
    {
        ArgumentNullException.ThrowIfNull(part);
        return Expr.Parse(part.Thickness ?? "T").Eval(Variables(model, part));
    }

    public List<CheckResult> Run()
    {
        _out.Clear();
        _reactions.Clear();
        var results = new List<CheckResult>();
        results.AddRange(MaterialChecks());
        results.AddRange(SlotChecks());
        results.AddRange(MeshChecks());
        results.AddRange(BearingSeatChecks());
        foreach (var check in model.Checks)
        {
            try
            {
                results.Add(check.Model switch
                {
                    CheckModel.Cantilever => Cantilever(check),
                    CheckModel.EdgeCrush => EdgeCrush(check),
                    CheckModel.Bearing => Bearing(check),
                    CheckModel.Axial => Axial(check),
                    CheckModel.ContinuousBeam => Beam(check),
                    CheckModel.MeshSection => SectionStress(check),
                    CheckModel.PrintedRivet => Rivets(check),
                    CheckModel.PlasticThread => Thread(check),
                    CheckModel.Heat => Heat(check),
                    _ => Euler(check),
                });
            }
            catch (Exception ex) when (ex is KeyNotFoundException or FormatException or InvalidOperationException or ArgumentException)
            {
                results.Add(Failed(check, ex.Message));
            }
        }

        return results;
    }

    private static CheckResult Failed(StressCheck c, string why) =>
        new(c.Id, c.Name, c.PartId, CheckStatus.Fail, double.NaN, double.NaN, "", 0, 1, c.PartId ?? "", why, "Complete los datos de la comprobación.", "");

    private IEnumerable<CheckResult> MaterialChecks()
    {
        foreach (var p in model.Parts)
        {
            if (p.Kind == PartKind.Commercial || p.MaterialId is null) continue;
            if (_materials.Find(p.MaterialId) is not { } m)
            {
                yield return new CheckResult($"material:{p.Id}", $"Material de {p.Name}", p.Id, CheckStatus.Fail, 0, 0, "", 0, 1, p.Name,
                    $"el material «{p.MaterialId}» no está en la biblioteca ni en el proyecto", "Elija un material de la biblioteca o defínalo en el proyecto.", "materiales.json");
                continue;
            }

            if (p.Kind == PartKind.Sheet && p.Profile is { } profile && profile.Paths.Any(x => x.Layer == Layer.Fold) && !m.Foldable)
                yield return new CheckResult($"doblez:{p.Id}", $"Dobleces de {p.Name}", p.Id, CheckStatus.Fail, 0, 0, "", 0, 1, p.Name,
                    $"tiene líneas de doblez y {m.Name} no se dobla", "Córtela en cartón o cartulina, o cambie el doblez por una unión.", m.Source);
        }
    }

    /// <summary>Encaje (§5.1): ranura dibujada − espesor real de la pestaña dentro de [0, 0,2] mm (el láser compensa el kerf).</summary>
    private IEnumerable<CheckResult> SlotChecks()
    {
        foreach (var j in model.Joints.Where(j => j.Kind == JointKind.Slot))
        {
            if (Orphan(j, "encaje") is { } orphan)
            {
                yield return orphan;
                continue;
            }

            var slotPart = Part(j.Parts[0]);
            var tabPart = Part(j.Parts[1]);
            double width = (j.Params?.GetValueOrDefault("width") ?? Expr.Parse("T")).Eval(Variables(model, slotPart));
            double t = RealThickness(model, tabPart);
            double gap = width - t;
            bool ok = gap >= SlotMin - 1e-9 && gap <= SlotMax + 1e-9;
            string name = j.Name.Length > 0 ? j.Name : $"Encaje {tabPart.Name} en {slotPart.Name}";
            string why = gap < SlotMin
                ? string.Create(Es, $"la ranura de {width:0.##} mm de {slotPart.Name} es {-gap:0.##} mm más angosta que {tabPart.Name} ({t:0.##} mm): no entra")
                : string.Create(Es, $"la ranura de {width:0.##} mm de {slotPart.Name} deja {gap:0.##} mm de juego con {tabPart.Name} ({t:0.##} mm): queda floja (máx. 0,2)");
            yield return new CheckResult($"encaje:{j.Id}", name, slotPart.Id, ok ? CheckStatus.Pass : CheckStatus.Fail, gap, SlotMax, CheckResult.SlotUnit, ok ? 1 : 0, 1,
                slotPart.Name, ok ? string.Create(Es, $"juego de {gap:0.##} mm (entre 0 y 0,2)") : why,
                "Ponga las dos piezas del mismo espesor o ajuste la ranura a T del material de la pestaña.", "diseno-mecanica.md §5.1 (encaje)");
        }
    }

    private MechPart Part(string id) => model.Parts.FirstOrDefault(p => p.Id == id) ?? throw new KeyNotFoundException($"no hay pieza «{id}».");

    private double Param(StressCheck c, string name, MechPart? part, double? fallback = null)
    {
        if (c.Params.TryGetValue(name, out var e)) return e.Eval(part is null ? new Dictionary<string, double>() : Variables(model, part));
        return fallback ?? throw new KeyNotFoundException($"«{c.Name}» necesita el parámetro «{name}».");
    }

    private (Material M, double Allowable, double Target, string Basis) Allowable(MechPart part, MechLoad? load)
    {
        string id = part.MaterialId ?? CommercialMaterial(part) ?? throw new KeyNotFoundException($"{part.Name} no tiene material.");
        var m = _materials.Find(id) ?? throw new KeyNotFoundException($"el material «{id}» no está en la biblioteca.");
        return m.Kind switch
        {
            MaterialKind.Ductile => (m, m.Sy ?? throw new KeyNotFoundException($"{m.Name} no tiene Sy."), DuctileTarget, "Sy"),
            MaterialKind.Brittle => (m, m.Su ?? throw new KeyNotFoundException($"{m.Name} no tiene resistencia (Su): mídala (§5.4)."), BrittleTarget, "Su"),
            _ => (m, Fdm.Allowable(m, load?.Duration ?? LoadDuration.ShortTerm), 1, load?.Duration == LoadDuration.Sustained ? "admisible FDM sostenido" : "admisible FDM corto"),
        };
    }

    internal string? CommercialMaterial(MechPart part)
    {
        if (part.DefinitionId is not { } id) return null;
        if (commercials.Profiles.FirstOrDefault(p => p.Id == id) is { } prof) return prof.MaterialId;
        if (commercials.Items.FirstOrDefault(i => i.Id == id) is { } item) return item.MaterialId;
        if (commercials.Standoffs?.Sizes.Any(s => s.Designation == id) == true) return commercials.Standoffs.MaterialId;
        var code = id.Split('-')[0];
        return commercials.Bolts.FirstOrDefault(b => CommercialLibrary.Code(b.Standard) == code)?.MaterialId;
    }

    private SectionProperties Section(MechPart part, StressCheck? c = null)
    {
        if (part.Section is { } s) return SectionProperties.Of(s);
        if (part.Kind == PartKind.Imported) return CutSection(part, c ?? throw new KeyNotFoundException($"{part.Name}: la sección de una pieza importada sale de cortar su malla («sectionAxis» y «sectionAt»)."));
        if (part.DefinitionId is { } id)
        {
            if (commercials.Profiles.FirstOrDefault(p => p.Id == id) is { } prof)
                return prof.Shape == ProfileShape.Rod ? SectionProperties.Rod(prof.Outer) : SectionProperties.Tube(prof.Outer, prof.Wall);
            // Tornillo: diámetro equivalente al área resistente As (ISO 898-1).
            var size = id.Split('-').ElementAtOrDefault(1)?.Split('x')[0] ?? throw new KeyNotFoundException($"{id}: no es un perfil ni un tornillo.");
            return SectionProperties.Rod(Math.Sqrt(4 * commercials.Thread(size).StressArea / Math.PI));
        }

        throw new KeyNotFoundException($"{part.Name} no tiene sección.");
    }

    private MechLoad Load(string id) => model.Loads.FirstOrDefault(l => l.Id == id) ?? throw new KeyNotFoundException($"no hay carga «{id}».");

    private static double Force(MechLoad l) => l.Kind switch
    {
        LoadKind.Wind => Formulas.WindForce(l.Value, l.Cd, l.Area),
        LoadKind.Force => l.Value,
        LoadKind.Mass => l.Value * Formulas.Gravity,
        _ => throw new InvalidOperationException($"la carga «{l.Id}» ({l.Kind}) no empuja de lado"),
    };

    private static double Coordinate(Geometry.Vector3 p, string axis) => axis switch { "x" => p.X, "z" => p.Z, _ => p.Y };

    /// <summary>Voladizo empotrado en «x0» del eje «axis» (y = vertical) con cargas laterales: σ = M/Z en el empotramiento y flecha por superposición.</summary>
    private CheckResult Cantilever(StressCheck c)
    {
        var part = Part(c.PartId ?? throw new KeyNotFoundException($"«{c.Name}» necesita la pieza."));
        string axis = c.Params.TryGetValue("axis", out var ax) ? ax.Text : "y";
        double x0 = Param(c, "x0", part);
        var loads = c.Loads.Select(Load).ToList();
        var sec = Section(part);
        var (mat, allow, target, basis) = Allowable(part, loads.FirstOrDefault());
        double e = mat.E ?? throw new KeyNotFoundException($"{mat.Name} no tiene E.");
        double m = 0, v = 0, length = 0;
        var arms = loads.Select(l => (F: Force(l), A: Coordinate(l.Point, axis) - x0)).ToList();
        // Lo que empuja por debajo del empotramiento (a ≤ 0) va al apoyo, no al voladizo.
        foreach (var (f, a) in arms.Where(x => x.A > 0))
        {
            m += f * a;
            v += f;
            length = Math.Max(length, a);
        }

        // El sentido del empuje no cambia lo que sufre la sección: módulo del momento, del cortante y de la flecha.
        (m, v) = (Math.Abs(m), Math.Abs(v));
        double deflection = Math.Abs(arms.Sum(x => Formulas.CantileverPointDeflection(x.F, Math.Max(0, x.A), length, e, sec.I)));
        double sigma = Formulas.BendingStress(m, sec.Z), fs = sigma > 0 ? allow / sigma : double.PositiveInfinity;
        _out[c.Id] = (m, v, 0, Param(c, "lever", part, 0));
        double ratio = Param(c, "deflectionRatio", part, 0);
        bool deflectionOk = ratio <= 0 || deflection <= length / ratio;
        var status = fs < target || !deflectionOk ? CheckStatus.Fail : mat.Confidence == Confidence.Approximate ? CheckStatus.Warning : CheckStatus.Pass;
        string where = string.Create(Es, $"{part.Name}, en el empotramiento ({AxisName(axis)} = {x0:0.#} mm)");
        string detail = string.Create(Es, $"M = {m / 1000:0.###} N·m con {v:0.##} N; flecha {deflection:0.##} mm en {length:0} mm");
        string why = status == CheckStatus.Fail
            ? !deflectionOk
                ? string.Create(Es, $"flecha de {deflection:0.##} mm > L/{ratio:0} = {length / ratio:0.##} mm en {where}")
                : string.Create(Es, $"σ de flexión de {sigma:0.##} MPa con FS {fs:0.0} < {target:0} en {where} ({detail})")
            : detail;
        return new CheckResult(c.Id, c.Name, part.Id, status, sigma, allow / target, "MPa", fs, target, where, why,
            "Use un tubo más grueso o más corto, baje la carga o amárrelo con vientos.", $"σ = M·c/I; flecha P·a²(3L−a)/6EI; {basis} de {mat.Name}: {mat.Source}{Note(c)}");
    }

    private static string AxisName(string axis) => axis == "y" ? "altura" : axis;

    private static string Note(StressCheck c) => c.Note.Length > 0 ? $". {c.Note}" : "";

    /// <summary>
    /// Aplastamiento de canto (cartón: carga por largo contra el ECT; otro material: σ = F/(largo·capas·T) contra su admisible) por la reacción
    /// «top» (V + M/h) o «bottom» (M/h) del voladizo From, con h = «lever» de esa comprobación.
    /// </summary>
    private CheckResult EdgeCrush(StressCheck c)
    {
        var part = Part(c.PartId ?? throw new KeyNotFoundException($"«{c.Name}» necesita la pieza."));
        var from = c.From is { } f && _out.TryGetValue(f, out var o) ? o : throw new KeyNotFoundException($"«{c.Name}» toma su carga de «{c.From}», que no está calculada antes.");
        if (from.Lever <= 0) throw new KeyNotFoundException($"«{c.From}» necesita «lever» (la distancia entre los dos apoyos del zócalo).");
        double force = c.Reaction == "top" ? from.V + from.M / from.Lever : from.M / from.Lever;
        double length = Param(c, "length", part), layers = Param(c, "layers", part, 1);
        var mat = _materials.Find(part.MaterialId ?? "") ?? throw new KeyNotFoundException($"{part.Name} no tiene material.");
        string where = $"{part.Name}, {c.Note}".TrimEnd(' ', ',');
        if (mat.Ect is { } ect)
        {
            double q = force / (length * layers), fs = ect / q;
            var status = fs < BrittleTarget ? CheckStatus.Fail : mat.Confidence == Confidence.Approximate ? CheckStatus.Warning : CheckStatus.Pass;
            return new CheckResult(c.Id, c.Name, part.Id, status, q, ect / BrittleTarget, "N/mm", fs, BrittleTarget, where,
                status == CheckStatus.Fail ? string.Create(Es, $"{force:0.#} N en {length:0.#} mm × {layers:0} capas = {q:0.##} N/mm > ECT/3 = {ect / 3:0.##} N/mm en {where}") : string.Create(Es, $"{force:0.#} N en {length:0.#} mm × {layers:0} capas"),
                "Agregue capas de cartón o escuadras, o pase a MDF.", $"ECT (ISO 3037) de {mat.Name}: {mat.Source}");
        }

        var (_, allow, target, basis) = Allowable(part, null);
        double t = RealThickness(model, part), sigma = force / (length * layers * t), fsb = allow / sigma;
        var st = fsb < target ? CheckStatus.Fail : mat.Confidence == Confidence.Approximate ? CheckStatus.Warning : CheckStatus.Pass;
        return new CheckResult(c.Id, c.Name, part.Id, st, sigma, allow / target, "MPa", fsb, target, where,
            st == CheckStatus.Fail ? string.Create(Es, $"σ de aplastamiento de {sigma:0.##} MPa con FS {fsb:0.0} < {target:0} en {where}") : string.Create(Es, $"{force:0.#} N sobre {length:0.#} × {layers * t:0.#} mm"),
            "Agregue capas o escuadras.", $"σb = F/(d·t); {basis} de {mat.Name} (a falta del aplastamiento en el plano): {mat.Source}");
    }

    /// <summary>
    /// Rodamiento a la velocidad de giro: r/min del anemómetro (v de la primera carga, «radius» en m y «k»), carga radial = la suma de las
    /// cargas y axial = «axial» (N). FS = el menor de s0 = C0/P0 y n_lím/n (objetivo 1); da también la vida L10 en horas.
    /// </summary>
    private CheckResult Bearing(StressCheck c)
    {
        var part = Part(c.PartId ?? throw new KeyNotFoundException($"«{c.Name}» necesita la pieza."));
        var b = commercials.Bearings.FirstOrDefault(x => x.Designation == part.DefinitionId) ?? throw new KeyNotFoundException($"{part.DefinitionId} no es un rodamiento de comerciales.json.");
        var loads = c.Loads.Select(Load).ToList();
        double speed = loads.FirstOrDefault(l => l.Kind == LoadKind.Wind)?.Value ?? throw new KeyNotFoundException($"«{c.Name}» necesita la carga de viento (da la velocidad).");
        double rpm = Formulas.CupAnemometerRpm(speed, Param(c, "radius", part), Param(c, "k", part));
        double radial = loads.Sum(Force), axial = Param(c, "axial", part, 0), p = radial + axial;
        var (s0, l10) = Formulas.BallBearing(b.C, b.C0, p, p);
        double hours = Formulas.LifeHours(l10, rpm);
        double limit = b.LimitingSpeed ?? throw new KeyNotFoundException($"{b.Designation} no tiene velocidad límite en comerciales.json.");
        double fsSpeed = limit / rpm, fs = Math.Min(s0, fsSpeed);
        _out[c.Id] = (0, radial, rpm, 0);
        var status = fs < 1 ? CheckStatus.Fail : b.Confidence == Confidence.Approximate ? CheckStatus.Warning : CheckStatus.Pass;
        string detail = string.Create(Es, $"{rpm:0} r/min a {speed * 3.6:0} km/h (límite {limit:0}); P = {p:0.##} N, s0 = {s0:0}, L10 = {hours:0.#E+0} h");
        return new CheckResult(c.Id, c.Name, part.Id, status, rpm, limit, "r/min", fs, 1, part.Name,
            status == CheckStatus.Fail ? (fsSpeed < 1 ? $"pasa de su velocidad límite: {detail}" : $"s0 < 1: {detail}") : detail,
            "Use un rodamiento más grande o baje la velocidad de prueba.", $"C, C0 y velocidad límite: {b.Source}; r/min = 60v/(2πrK) (CALCULOS.md §6.2)");
    }

    /// <summary>Tracción por el giro: F = m·ω²·r («mass» en g y «radius» en mm, ω de la comprobación From de rodamiento), σ = F/A.</summary>
    private CheckResult Axial(StressCheck c)
    {
        var part = Part(c.PartId ?? throw new KeyNotFoundException($"«{c.Name}» necesita la pieza."));
        double force;
        string how;
        if (c.From is { } f)
        {
            var o = _out.TryGetValue(f, out var x) ? x : throw new KeyNotFoundException($"«{c.Name}» toma la velocidad de «{f}», que no está calculada antes.");
            double w = o.Rpm * 2 * Math.PI / 60, mass = Param(c, "mass", part) / 1000, r = Param(c, "radius", part) / 1000;
            force = mass * w * w * r;
            how = string.Create(Es, $"F = m·ω²·r = {force:0.##} N a {o.Rpm:0} r/min");
        }
        else
        {
            force = Param(c, "force", part);
            how = string.Create(Es, $"F = {force:0.##} N");
        }

        var sec = Section(part);
        var (mat, allow, target, basis) = Allowable(part, null);
        // Tracción o compresión (signo de la fuerza): el mismo esfuerzo; sin fuerza no hay nada que comparar.
        double sigma = Math.Abs(force) / sec.A, fs = sigma > 0 ? allow / sigma : double.PositiveInfinity;
        var status = fs < target ? CheckStatus.Fail : mat.Confidence == Confidence.Approximate ? CheckStatus.Warning : CheckStatus.Pass;
        return new CheckResult(c.Id, c.Name, part.Id, status, sigma, allow / target, "MPa", fs, target, part.Name,
            status == CheckStatus.Fail ? string.Create(Es, $"σ de {sigma:0.##} MPa con FS {fs:0.0} < {target:0} en {part.Name}: {how}") : how,
            "Use una sección mayor o un material más resistente.", $"σ = F/A; {basis} de {mat.Name}: {mat.Source}");
    }

    /// <summary>Pandeo (Johnson o Euler) de la pieza a compresión: «force» (N), «k» y «length» (mm).</summary>
    private CheckResult Euler(StressCheck c)
    {
        var part = Part(c.PartId ?? throw new KeyNotFoundException($"«{c.Name}» necesita la pieza."));
        var sec = Section(part, c);
        var (mat, allow, target, _) = Allowable(part, null);
        double e = mat.E ?? throw new KeyNotFoundException($"{mat.Name} no tiene E.");
        // Un plástico impreso: Johnson con su rotura en el plano (no con el admisible) y FS 3 sobre Pcr, como esfuerzos.py.
        if (mat.Kind == MaterialKind.Printed) (allow, target) = (mat.Su ?? mat.Sy ?? allow, BrittleTarget);
        double force = ReactionOrParam(c, part, "force"), length = Param(c, "length", part);
        if (force == 0 && c.From is null)
            throw new KeyNotFoundException($"«{c.Name}» tiene «force» = 0: ponga la compresión de la columna o tómela de una reacción (From).");
        if (force <= 0)
            return new CheckResult(c.Id, c.Name, part.Id, CheckStatus.Pass, -force, allow, "N", double.PositiveInfinity, target, part.Name,
                string.Create(Es, $"a tracción ({-force:0.#} N): no pandea"), "", c.From is { } from ? $"reacción de «{from}»" : "parámetro «force»");
        double pcr = Formulas.CriticalLoad(e, allow, sec.A, sec.I, Param(c, "k", part), length);
        double fs = pcr / force;
        var status = fs < target ? CheckStatus.Fail : mat.Confidence == Confidence.Approximate ? CheckStatus.Warning : CheckStatus.Pass;
        return new CheckResult(c.Id, c.Name, part.Id, status, force, pcr / target, "N", fs, target, part.Name,
            string.Create(Es, $"Pcr = {pcr:0} N para {force:0.#} N (FS {fs:0}); I = {sec.I:0} mm⁴, L = {length:0} mm"), "Acorte la columna o use una sección más rígida.", $"Pcr = π²EI/(KL)² (Johnson si es corta); {mat.Source}{Note(c)}");
    }
}
