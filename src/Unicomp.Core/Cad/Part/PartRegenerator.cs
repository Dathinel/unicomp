using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Cad;

/// <summary>
/// Con qué valores se regenera una pieza: las variables del montaje, las de la pieza con su variante y las de la instancia
/// (T, el espesor nominal de su material, y kerf). D-001: solo lee el montaje.
/// </summary>
public sealed record PartContext(IReadOnlyList<CadVariable> Globals, double? Thickness = null, double Kerf = 0.15, string? Configuration = null)
{
    public static PartContext For(MechanicsModel model, MechPart? instance = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        double? t = instance is { NominalThickness: > 0 } p ? p.NominalThickness : null;
        return new PartContext([.. model.Variables], t, model.Kerf, instance?.Configuration);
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

    /// <summary>Las variables de la pieza evaluadas en el contexto (con las cotas de sus bocetos como <c>D1@Boceto2</c>).</summary>
    public static VariableValues Variables(PartDefinition part, PartContext context)
    {
        ArgumentNullException.ThrowIfNull(part);
        ArgumentNullException.ThrowIfNull(context);
        var builtins = new Dictionary<string, Quantity>(StringComparer.Ordinal) { ["kerf"] = new Quantity(context.Kerf, 1) };
        if (context.Thickness is { } t) builtins["T"] = new Quantity(t, 1);
        var globals = VariableTable.Evaluate(context.Globals.Select(v => (v.Name, v.Expr, (string?)v.Unit)), n => builtins.TryGetValue(n, out var q) ? q : null);
        var config = context.Configuration is { } c ? part.Configurations.Find(x => x.Name == c) : null;
        var locals = part.Variables.Select(v => (v.Name, config?.Values.TryGetValue(v.Name, out var e) == true ? e : v.Expr, (string?)v.Unit));
        var values = VariableTable.Evaluate(locals, n => globals.Lookup(n) ?? (builtins.TryGetValue(n, out var q) ? q : null));
        foreach (var (k, v) in globals.Values) values.Values.TryAdd(k, v);
        foreach (var (k, v) in builtins) values.Values.TryAdd(k, v);
        foreach (var (k, v) in globals.Errors) values.Errors.TryAdd(k, v);
        foreach (var f in part.Features.Where(f => f.Sketch is not null))
        {
            var sk = f.Sketch!.Clone();
            SketchSolver.Solve(sk, values.Lookup, analyze: false);
            string suffix = "@" + (f.Name.Length > 0 ? f.Name : sk.Name).Replace(" ", "", StringComparison.Ordinal);
            foreach (var con in sk.Constraints.Where(c => c.IsDimension && c.Name is not null))
                if (SketchSolver.Measure(sk, con) is { } m)
                    values.Values.TryAdd(con.Name + suffix, con.Kind == ConstraintKind.Angle ? new Quantity(m, 0, 1) : new Quantity(m, 1));
        }
        return values;
    }

    /// <summary>Regenera la pieza. Lo que ya está en la caché no se recalcula; cancelar deja la caché como estaba.</summary>
    public PartResult Regenerate(PartDefinition part, PartContext context, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(part);
        ArgumentNullException.ThrowIfNull(context);
        var clock = Stopwatch.StartNew();
        var values = Variables(part, context);
        var config = context.Configuration is { } c ? part.Configurations.Find(x => x.Name == c) : null;
        var results = new List<FeatureResult>();
        string hash = Sha("unicomp-part-v1|" + _kernel.Version);
        NamedShape? body = null;
        int rebuilt = 0;
        bool blocked = false;
        int active = part.Rollback is { } r ? Math.Clamp(r, 0, part.Features.Count) : part.Features.Count;
        string finalHash = hash;

        // Al abrir un .unicomp la caché del archivo trae la forma final: si su huella casa, lo de antes no se recalcula.
        int restored = -1;
        if (FinalHash(part, context, _kernel.Version) is var last && !_cache.TryGet(last, out _)
            && part.Active.LastOrDefault(f => !f.Suppressed && config?.Suppressed.Contains(f.Id) != true) is { } lastFeature
            && _cache.Restore(_kernel, lastFeature.Id, last))
            restored = part.IndexOf(lastFeature.Id);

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
            if (!cached && i < restored)
            {
                // Antes de la forma restaurada: no hay cuerpo intermedio en el archivo; se calcula si se edita desde aquí.
                results.Add(new FeatureResult { FeatureId = feature.Id, Hash = key, Status = FeatureStatus.Ok, Message = "De la caché del archivo." });
                hash = key;
                continue;
            }
            if (!cached)
            {
                result = Build(part, feature, key, body, results, values, cancel);
                rebuilt++;
                _cache.Put(key, result);
            }
            results.Add(result);
            hash = key;
            finalHash = key;
            if (result.Status == FeatureStatus.Error) blocked = true;
            else body = result.Body;
        }
        return new PartResult { Features = results, Body = body, Rebuilt = rebuilt, Elapsed = clock.Elapsed, FinalHash = finalHash };
    }

    /// <summary>
    /// Solo las huellas, sin el kernel: la de la última operación que cuenta. Al abrir un .unicomp, si su caché trae esa huella,
    /// la pieza se dibuja sin regenerar.
    /// </summary>
    public static string FinalHash(PartDefinition part, PartContext context, string kernelVersion)
    {
        ArgumentNullException.ThrowIfNull(part);
        var values = Variables(part, context);
        var config = context.Configuration is { } c ? part.Configurations.Find(x => x.Name == c) : null;
        string hash = Sha("unicomp-part-v1|" + kernelVersion);
        foreach (var f in part.Active)
        {
            if (f.Suppressed || config?.Suppressed.Contains(f.Id) == true) continue;
            try { hash = Sha(hash + "|" + Fingerprint(f, values)); }
            catch (Exception e) when (e is ExpressionException or FeatureException) { break; }
        }
        return hash;
    }

    private FeatureResult Build(PartDefinition part, Feature feature, string key, NamedShape? body, List<FeatureResult> done, VariableValues values, CancellationToken cancel)
    {
        var ctx = new BuildContext(this, part, feature, key, body, done, values, cancel);
        try
        {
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
        catch (ExpressionException) { return []; }
    }

    internal static string Sha(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
