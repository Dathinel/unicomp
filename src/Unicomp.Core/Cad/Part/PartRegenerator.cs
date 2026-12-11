// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Cad;

/// <summary>
/// Con qué valores se regenera una pieza: las variables del montaje, las de la pieza con su variante y las de la instancia
/// (T, el espesor nominal de su material, y kerf) y las holguras de la impresora calibrada (holgura_ajuste, holgura_apriete y holgura_rosca, C7).
/// D-001: solo lee el montaje.
/// </summary>
public sealed record PartContext(IReadOnlyList<CadVariable> Globals, double? Thickness = null, double Kerf = 0.15, string? Configuration = null, PrinterSettings? Printer = null, IReadOnlyDictionary<string, byte[]>? Files = null)
{
    public EnclosurePlan? EnclosurePlan { get; init; }
    /// <summary>El material de la instancia: la chapa saca de él su K y su radio mínimo (build\chapa.json).</summary>
    public string? MaterialId { get; init; }

    public static PartContext For(MechanicsModel model, MechPart? instance = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        double? t = instance is { NominalThickness: > 0 } p ? p.NominalThickness : null;
        // Los archivos adjuntos (cuerpos importados) se copian: la regeneración corre en otro hilo mientras la interfaz puede añadir.
        return new PartContext([.. model.Variables], t, model.Kerf, instance?.Configuration, model.Printer, new Dictionary<string, byte[]>(model.Files, StringComparer.Ordinal)) { MaterialId = instance?.MaterialId };
    }
}

/// <summary>
/// Regenera el árbol de una pieza (diseno-cad.md §4): evalúa variables, resuelve los bocetos, hace cada operación en el kernel
/// con nombres topológicos para sus caras y guarda cada resultado en la caché por su huella (SHA-256 de sus parámetros
/// evaluados, sus referencias y la huella de la anterior). Igual entrada, igual forma: deshacer o cambiar la operación 10
/// de 40 solo recalcula desde ella.
/// </summary>
public sealed partial class PartRegenerator
{
    private readonly ISolidKernel _kernel;
    private readonly PartCache _cache;

    public PartRegenerator(ISolidKernel kernel, PartCache cache)
    {
        _kernel = kernel ?? throw new ArgumentNullException(nameof(kernel));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
    }

    public ISolidKernel Kernel => _kernel;

    /// <summary>
    /// Versión de la lógica de regeneración: se sube con cada cambio de PartRegenerator, de sus Build* o de unicomp_occt.dll que
    /// pueda cambiar una forma. Entra en la huella con la API del DLL y la versión de Unicomp.Core, así que una caché guardada
    /// por una versión anterior deja de casar y la pieza se regenera (D-001: la verdad es el árbol, la caché solo la acelera).
    /// </summary>
    public const int RegenVersion = 7;

    private static readonly string CoreVersion = typeof(PartRegenerator).Assembly.GetName().Version?.ToString() ?? "?";

    /// <summary>
    /// T (el espesor nominal del material de la instancia), kerf (el del montaje) y las holguras de la impresora (holgura_ajuste, holgura_apriete y
    /// holgura_rosca, de su calibración) no son variables del alumno: una variable del montaje o de la pieza con esos nombres se ignora
    /// y no se deja crear (decisiones.md D-018).
    /// </summary>
    public static readonly IReadOnlySet<string> Reserved = new HashSet<string>(StringComparer.Ordinal) { "T", "kerf", "holgura_ajuste", "holgura_apriete", "holgura_rosca" };

    public static string ReservedMessage(string name) => name switch
    {
        "T" => "«T» es el espesor del material de cada instancia de pieza: cambie el material en Mecánica o use otro nombre.",
        "kerf" => "«kerf» es el del montaje (Mecánica › Kerf): use otro nombre.",
        _ => $"«{name}» es la de la impresora calibrada (Mecánica › Impresión 3D › Calibración): use otro nombre.",
    };

    /// <summary>Las variables que pone el montaje: kerf, T (si la instancia es de lámina) y las holguras de la impresora.</summary>
    private static Dictionary<string, Quantity> Builtins(PartContext context)
    {
        var printer = context.Printer ?? new PrinterSettings();
        var builtins = new Dictionary<string, Quantity>(StringComparer.Ordinal)
        {
            ["kerf"] = new Quantity(context.Kerf, 1),
            ["holgura_ajuste"] = new Quantity(printer.SlidingFit, 1),
            ["holgura_apriete"] = new Quantity(printer.PressFit, 1),
            ["holgura_rosca"] = new Quantity(printer.ThreadClearance, 1),
        };
        if (context.Thickness is { } t) builtins["T"] = new Quantity(t, 1);
        return builtins;
    }

    /// <summary>La semilla de la huella de una pieza: versión de la lógica, kernel, API del DLL, Unicomp.Core y la pieza.</summary>
    private static string Seed(PartDefinition part, string kernelVersion, PartContext context) =>
        Sha($"unicomp-part|regen {RegenVersion}|{kernelVersion}|api {OcctKernel.ExpectedApiVersion}|core {CoreVersion}|{part.Id}"
            // La chapa toma K y el radio mínimo del material: otro material con la misma T es otra forma (solo en las piezas de lámina).
            // T y el kerf entran aunque ninguna operación los escriba («thickness» vale T por defecto; el corte de la bisagra, el kerf).
            + (part.Features.Any(f => FeatureKinds.IsSheet(f.Kind)) ? string.Create(CultureInfo.InvariantCulture, $"|mat {context.MaterialId}|T {context.Thickness:R}|kerf {context.Kerf:R}") : ""));

    /// <summary>Las variables de la pieza evaluadas en el contexto (con las cotas de sus bocetos como <c>D1@Boceto2</c>).</summary>
    public static VariableValues Variables(PartDefinition part, PartContext context)
    {
        ArgumentNullException.ThrowIfNull(part);
        ArgumentNullException.ThrowIfNull(context);
        var builtins = Builtins(context);
        var globals = VariableTable.Evaluate(context.Globals.Where(v => !Reserved.Contains(v.Name)).Select(v => (v.Name, v.Expr, (string?)v.Unit)), n => builtins.TryGetValue(n, out var q) ? q : null);
        var config = context.Configuration is { } c ? part.Configurations.Find(x => x.Name == c) : null;
        var locals = part.Variables.Where(v => !Reserved.Contains(v.Name)).Select(v => (v.Name, Expr: config?.Values.TryGetValue(v.Name, out var e) == true ? e : v.Expr, (string?)v.Unit)).ToList();
        var sketches = part.Features.Where(f => f.Sketch is not null).ToList();
        // Una variable de la pieza puede nombrar la cota de un boceto (D1@Boceto1), y esa cota valer otra variable: se evalúa por
        // pasadas (variables, bocetos) hasta que las cotas no cambien. Sin «@» en las variables basta una, como siempre.
        bool chained = locals.Any(l => l.Expr.Contains('@', StringComparison.Ordinal));
        var dims = new Dictionary<string, Quantity>(StringComparer.Ordinal);
        VariableValues values;
        for (int pass = 0; ; pass++)
        {
            values = VariableTable.Evaluate(locals, n => globals.Lookup(n) ?? (builtins.TryGetValue(n, out var q) ? q : dims.TryGetValue(n, out var d) ? d : null));
            foreach (var (k, v) in globals.Values) values.Values.TryAdd(k, v);
            foreach (var (k, v) in builtins) values.Values.TryAdd(k, v);
            foreach (var (k, v) in globals.Errors) values.Errors.TryAdd(k, v);
            bool changed = false;
            foreach (var f in sketches)
            {
                var sk = f.Sketch!.Clone();
                SketchSolver.Solve(sk, values.Lookup, analyze: false);
                string suffix = "@" + DimensionSuffix(f);
                foreach (var con in sk.Constraints.Where(c => c.IsDimension && c.Name is not null))
                {
                    if (SketchSolver.Measure(sk, con) is not { } m) continue;
                    var q = con.Kind == ConstraintKind.Angle ? new Quantity(m, 0, 1) : new Quantity(m, 1);
                    if (dims.TryGetValue(con.Name + suffix, out var old) && Math.Abs(old.Value - q.Value) <= 1e-9) continue;
                    dims[con.Name + suffix] = q;
                    changed = true;
                }
            }
            if (!chained || !changed) break;
            if (pass <= sketches.Count + locals.Count) continue;
            // No se estabiliza: una variable usa una cota que, a su vez, depende de ella.
            foreach (var l in locals.Where(l => l.Expr.Contains('@', StringComparison.Ordinal)))
            {
                values.Values.Remove(l.Name);
                values.Errors[l.Name] = $"«{l.Name}» usa una cota de boceto que depende de «{l.Name}».";
            }
            break;
        }
        foreach (var (k, v) in dims) values.Values.TryAdd(k, v);
        return values;
    }

    /// <summary>El sufijo de las cotas de un boceto: su nombre sin espacios (<c>D1@Boceto2</c>).</summary>
    public static string DimensionSuffix(Feature sketch) => (sketch.Name.Length > 0 ? sketch.Name : sketch.Sketch?.Name ?? "").Replace(" ", "", StringComparison.Ordinal);

    /// <summary>Regenera la pieza. Lo que ya está en la caché no se recalcula; cancelar deja la caché como estaba.</summary>
    public PartResult Regenerate(PartDefinition part, PartContext context, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(part);
        ArgumentNullException.ThrowIfNull(context);
        if (part.Enclosure is not null) part = EnclosureCad.Refresh(part, context.EnclosurePlan);
        var clock = Stopwatch.StartNew();
        var values = Variables(part, context);
        var config = context.Configuration is { } c ? part.Configurations.Find(x => x.Name == c) : null;
        var results = new List<FeatureResult>();
        string hash = Seed(part, _kernel.Version, context);
        NamedShape? body = null;
        SheetState? sheet = null;
        IReadOnlyList<SheetFlat>? flattened = null;
        bool sheetPart = part.Features.Any(f => FeatureKinds.IsSheet(f.Kind));
        int rebuilt = 0;
        bool blocked = false;
        int active = part.Rollback is { } r ? Math.Clamp(r, 0, part.Features.Count) : part.Features.Count;
        string finalHash = hash;

        // Al abrir un .unicomp la caché del archivo trae el cuerpo final, guardado con la huella de la última operación de sólido:
        // si casa, lo de antes no se recalcula. Las de referencia que vengan detrás (planos, bocetos) se hacen sobre ese cuerpo,
        // salvo que usen una de referencia de antes: el archivo no guarda planos, ejes, puntos ni bocetos resueltos.
        int restored = -1;
        var hashes = Hashes(part, context, _kernel.Version);
        // Una pieza de lámina o chapa no se restaura: el archivo no guarda sus láminas, que hacen falta para el desarrollo.
        if (!sheetPart && hashes.BodyFeature is { } bodyFeature && (!_cache.TryGet(hashes.Body, out var hit) || hit.FromFile)
            && !TrailingNeedsReferences(part, bodyFeature, config)
            && _cache.Restore(_kernel, bodyFeature, hashes.Body))
            restored = part.IndexOf(bodyFeature);
        string bodyHash = hash;

        for (int i = 0; i < part.Features.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var feature = part.Features[i];
            FeatureStatus? passive = i >= active ? FeatureStatus.RolledBack
                : feature.Suppressed || config?.Suppressed.Contains(feature.Id) == true ? FeatureStatus.Suppressed
                : blocked ? FeatureStatus.Blocked
                : null;
            if (passive is { } status)
            {
                results.Add(new FeatureResult { FeatureId = feature.Id, Hash = hash, Status = status, Body = body, Message = status == FeatureStatus.Blocked ? "Suprimida hasta arreglar la operación en rojo." : null });
                continue;
            }

            string key;
            try
            {
                key = Sha(hash + "|" + Fingerprint(feature, values));
            }
            catch (Exception e) when (e is ExpressionException or FeatureException)
            {
                results.Add(new FeatureResult { FeatureId = feature.Id, Hash = hash, Status = FeatureStatus.Error, Message = e.Message, Body = body });
                blocked = true;
                continue;
            }

            bool cached = _cache.TryGet(key, out var result);
            // Lo restaurado del archivo solo trae el cuerpo y las notas: con operaciones detrás (un patrón necesita su herramienta)
            // se recalcula y su resultado completo sustituye al del archivo.
            if (cached && result.FromFile && i != restored) cached = false;
            if (!cached && i < restored)
            {
                // Antes de la forma restaurada: no hay cuerpo intermedio en el archivo; se calcula si se edita desde aquí.
                results.Add(new FeatureResult { FeatureId = feature.Id, Hash = key, Status = FeatureStatus.Ok, Message = "De la caché del archivo." });
                hash = key;
                continue;
            }
            if (!cached)
            {
                result = Build(part, feature, key, body, results, values, sheet, context, cancel);
                rebuilt++;
                _cache.Put(key, result);
            }
            results.Add(result);
            hash = key;
            finalHash = key;
            if (result.Status == FeatureStatus.Error) blocked = true;
            else
            {
                body = result.Body;
                if (!FeatureKinds.IsReference(feature.Kind)) bodyHash = key;
                if (feature.Kind == FeatureKinds.Flatten) (sheet, flattened) = (null, result.Flats);
                else if (result.Sheet is { } s) (sheet, flattened) = (s, null);
            }
        }
        var flats = flattened ?? [];
        if (flattened is null && sheet is not null && body is not null)
        {
            try
            {
                flats = SheetFlats.Build(_kernel, body.Shape, sheet);
            }
            catch (KernelException e)
            {
                flats = [new SheetFlat(part.Name, new Fabrication.Drawing2D(), [], 0) { Issues = [$"No se pudo sacar el desarrollo: {e.Message}"] }];
            }
        }
        return new PartResult { Features = results, Body = body, Rebuilt = rebuilt, Elapsed = clock.Elapsed, FinalHash = finalHash, BodyHash = bodyHash, Flats = flats };
    }

    /// <summary>
    /// Solo las huellas, sin el kernel: la de la última operación que cuenta (con ella se sabe si un resultado sigue al día).
    /// </summary>
    public static string FinalHash(PartDefinition part, PartContext context, string kernelVersion) => Hashes(part, context, kernelVersion).Final;

    /// <summary>
    /// Las huellas sin el kernel: la final y la del cuerpo (la de la última operación de sólido, con su id). La caché del
    /// .unicomp va por la del cuerpo: un boceto o un plano añadido al final no la invalida.
    /// </summary>
    public static (string Final, string Body, string? BodyFeature) Hashes(PartDefinition part, PartContext context, string kernelVersion)
    {
        ArgumentNullException.ThrowIfNull(part);
        ArgumentNullException.ThrowIfNull(context);
        if (part.Enclosure is not null) part = EnclosureCad.Refresh(part, context.EnclosurePlan);
        var values = Variables(part, context);
        var config = context.Configuration is { } c ? part.Configurations.Find(x => x.Name == c) : null;
        string hash = Seed(part, kernelVersion, context), body = hash;
        string? bodyFeature = null;
        foreach (var f in part.Active)
        {
            if (f.Suppressed || config?.Suppressed.Contains(f.Id) == true) continue;
            try { hash = Sha(hash + "|" + Fingerprint(f, values)); }
            catch (Exception e) when (e is ExpressionException or FeatureException) { break; }
            if (!FeatureKinds.IsReference(f.Kind)) (body, bodyFeature) = (hash, f.Id);
        }
        return (hash, body, bodyFeature);
    }

    /// <summary>Si alguna operación activa detrás de <paramref name="bodyFeature"/> usa un plano, eje, punto o boceto de antes de ella.</summary>
    private static bool TrailingNeedsReferences(PartDefinition part, string bodyFeature, PartConfiguration? config)
    {
        int at = part.IndexOf(bodyFeature);
        var before = part.Features.Take(at).Where(f => FeatureKinds.IsReference(f.Kind)).Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        return part.Active.Skip(at + 1).Where(f => !f.Suppressed && config?.Suppressed.Contains(f.Id) != true).Any(f => f.Dependencies().Any(before.Contains));
    }

    private FeatureResult Build(PartDefinition part, Feature feature, string key, NamedShape? body, List<FeatureResult> done, VariableValues values, SheetState? sheet, PartContext context, CancellationToken cancel)
    {
        var ctx = new BuildContext(this, part, feature, key, body, done, values, cancel) { Sheet = sheet, Context = context, Files = context.Files };
        try
        {
            if (feature.Param("originError") is { Length: > 0 } originError) throw new FeatureException(originError);
            if (!FeatureKinds.Known.Contains(feature.Kind))
                throw new FeatureException($"«{feature.Kind}» es una operación de una versión más nueva de Unicomp: este montaje no se puede regenerar aquí.");
            return feature.Kind switch
            {
                FeatureKinds.Sketch => BuildSketch(ctx),
                FeatureKinds.Plane => BuildPlane(ctx),
                FeatureKinds.Axis => BuildAxis(ctx),
                FeatureKinds.Point => BuildPoint(ctx),
                FeatureKinds.Extrude => BuildExtrude(ctx),
                FeatureKinds.Revolve => BuildRevolve(ctx),
                FeatureKinds.Fillet => BuildFillet(ctx),
                FeatureKinds.Chamfer => BuildChamfer(ctx),
                FeatureKinds.Shell => BuildShell(ctx),
                FeatureKinds.Hole => BuildHole(ctx),
                FeatureKinds.Draft => BuildDraft(ctx),
                FeatureKinds.LinearPattern or FeatureKinds.CircularPattern or FeatureKinds.Mirror => BuildPattern(ctx),
                FeatureKinds.Rib => BuildRib(ctx),
                FeatureKinds.Sweep => BuildSweep(ctx),
                FeatureKinds.Loft => BuildLoft(ctx),
                FeatureKinds.Thread => BuildThread(ctx),
                FeatureKinds.Combine => BuildCombine(ctx),
                FeatureKinds.Split => BuildSplit(ctx),
                FeatureKinds.MoveBody => BuildMoveBody(ctx),
                FeatureKinds.Box => BuildBox(ctx),
                FeatureKinds.LivingHinge => BuildLivingHinge(ctx),
                FeatureKinds.BaseFlange => BuildBaseFlange(ctx),
                FeatureKinds.EdgeFlange or FeatureKinds.Hem => BuildEdgeFlange(ctx),
                FeatureKinds.SketchBend => BuildSketchBend(ctx),
                FeatureKinds.Flatten => BuildFlatten(ctx),
                FeatureKinds.Clearance => BuildClearance(ctx),
                FeatureKinds.Imported => BuildImported(ctx),
                _ => throw new FeatureException("Operación sin implementar."),
            };
        }
        catch (Exception e) when (e is FeatureException or KernelException or ExpressionException)
        {
            string message = e is KernelException k ? k.Message : e.Message;
            return new FeatureResult { FeatureId = feature.Id, Hash = key, Status = FeatureStatus.Error, Message = message, Body = body };
        }
    }

    /// <summary>Lo que entra en la huella: la operación tal cual, los valores de las variables que nombra y, si es un boceto, su geometría resuelta.</summary>
    private static string Fingerprint(Feature feature, VariableValues values)
    {
        var sb = new StringBuilder();
        sb.Append(feature.Kind).Append('|').Append(feature.Id);
        foreach (var (k, v) in feature.Params.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            sb.Append('|').Append(k).Append('=').Append(v);
            foreach (var name in ExpressionNames(v))
            {
                if (values.Errors.TryGetValue(name, out var error)) throw new FeatureException(error);
                if (values.Lookup(name) is { } q) sb.Append(';').Append(name).Append('=').Append(q.Value.ToString("R", CultureInfo.InvariantCulture));
            }
        }
        foreach (var (k, list) in feature.Refs.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            sb.Append("|ref ").Append(k);
            foreach (var r in list) AppendRef(sb, r);
        }
        if (feature.Sketch is { } sketch)
        {
            var s = sketch.Clone();
            SketchSolver.Solve(s, values.Lookup, analyze: false);
            sb.Append("|sketch ").Append(s.Id);
            foreach (var e in s.Entities)
                sb.Append('|').Append(e.Id).Append(',').Append((int)e.Kind).Append(',').Append(e.Construction ? 1 : 0).Append(',')
                    .Append(e.X.ToString("R", CultureInfo.InvariantCulture)).Append(',').Append(e.Y.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                    .Append(e.Radius.ToString("R", CultureInfo.InvariantCulture)).Append(',').Append(e.A).Append(',').Append(e.B).Append(',').Append(e.C).Append(',').Append(e.Owner);
        }
        return sb.ToString();
    }

    private static void AppendRef(StringBuilder sb, TopoRef r)
    {
        sb.Append('{').Append(r.Feature).Append(':').Append(r.Role).Append(':').Append(r.Entity).Append('#').Append(r.Instance);
        foreach (var f in r.Faces ?? []) AppendRef(sb, f);
        foreach (var d in r.Signature ?? []) sb.Append(',').Append(d.ToString("R", CultureInfo.InvariantCulture));
        sb.Append('}');
    }

    private static IEnumerable<string> ExpressionNames(string text)
    {
        try { return Expression.Parse(text).Names; }
        catch (ExpressionException) { }
        // Un parámetro con varias expresiones («e1; e2», un espesor por cara): los nombres de cada una.
        var names = new List<string>();
        foreach (string item in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try { names.AddRange(Expression.Parse(item).Names); }
            catch (ExpressionException) { }
        }
        return names;
    }

    internal static string Sha(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
