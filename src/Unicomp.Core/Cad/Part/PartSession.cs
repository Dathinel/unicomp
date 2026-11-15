using Unicomp.Core.Editor;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Cad;

/// <summary>
/// El contexto Pieza de la pestaña Mecánica sin interfaz (diseno-cad.md §4.2 y §8.1, ronda C2.9): la pieza abierta, su árbol
/// (añadir, editar, suprimir, renombrar, reordenar y la barra de retroceso), sus variables y variantes, y la regeneración.
/// Cada cambio aceptado es un paso del historial único del montaje (<see cref="CircuitViews.EditCad"/>); las formas no van
/// al historial: deshacer vuelve a encontrar su huella en la caché.
/// </summary>
public sealed class PartSession(EditorSession owner)
{
    private CircuitViews Views => owner.Views;

    public MechanicsModel Mechanics => Views.Assembly.Mechanics;

    /// <summary>La regeneración de la sesión (kernel, caché y segundo plano).</summary>
    public PartService Service { get; } = new();

    /// <summary>La pieza abierta en el contexto Pieza (id de su PartDefinition), o null en Ensamblaje.</summary>
    public string? ActiveId { get; private set; }

    public PartDefinition? Definition => Mechanics.FindDefinition(ActiveId);

    /// <summary>La operación elegida en el árbol (la que enseña el inspector).</summary>
    public string? Selected { get; private set; }

    /// <summary>Por qué no se hizo lo último, o null.</summary>
    public string? Notice { get; private set; }

    /// <summary>Sube con cada cambio visible: la vista repinta.</summary>
    public int Revision { get; private set; }

    private void Touch() => Revision++;

    /// <summary>La instancia del montaje de esa pieza (la primera Modeled que la usa), para T, su material y su variante.</summary>
    public MechPart? Instance(PartDefinition part) => Mechanics.Parts.FirstOrDefault(p => p.Kind == PartKind.Modeled && p.DefinitionId == part?.Id);

    public PartContext Context(PartDefinition part, MechanicsModel? model = null)
    {
        var m = model ?? Mechanics;
        return PartContext.For(m, m.Parts.FirstOrDefault(p => p.Kind == PartKind.Modeled && p.DefinitionId == part.Id));
    }

    /// <summary>Abre una pieza en el contexto Pieza (null vuelve a Ensamblaje).</summary>
    public void Activate(string? definitionId)
    {
        ActiveId = definitionId is not null && Mechanics.FindDefinition(definitionId) is not null ? definitionId : null;
        Selected = null;
        Notice = null;
        Touch();
    }

    public void Select(string? featureId)
    {
        Selected = featureId;
        Touch();
    }

    /// <summary>«Nueva pieza»: una PartDefinition y su instancia Modeled en el montaje, abierta. Un paso de deshacer.</summary>
    public string NewPart(string? name = null, string? materialId = null, double thickness = 0)
    {
        string id = "";
        Views.EditCad("pieza nueva", () => id = Views.Assembly.Mechanics.AddModeledPart(name, materialId, thickness));
        Activate(id);
        return id;
    }

    /// <summary>
    /// Dentro de una edición (<see cref="CircuitViews.EditCad"/>): la pieza abierta del montaje actual, creándola si no hay
    /// (como al dibujar un boceto sin pieza).
    /// </summary>
    public PartDefinition Ensure()
    {
        var m = Views.Assembly.Mechanics;
        if (m.FindDefinition(ActiveId) is { } d) return d;
        ActiveId = m.AddModeledPart(null, null, 0);
        return m.FindDefinition(ActiveId)!;
    }

    // --- El árbol ---

    /// <summary>Añade la operación delante de la barra de retroceso con id y nombre nuevos; devuelve su id. Un paso de deshacer.</summary>
    public string Add(Feature feature)
    {
        ArgumentNullException.ThrowIfNull(feature);
        string id = "";
        Views.EditCad($"añadir {FeatureKinds.Label(feature.Kind).ToLowerInvariant()}", () =>
        {
            var part = Ensure();
            id = part.NewFeatureId();
            part.Insert(feature with { Id = id, Name = feature.Name.Length > 0 ? feature.Name : part.NewFeatureName(feature.Kind) });
        });
        Select(id);
        return id;
    }

    /// <summary>Cambia una operación (sus parámetros o referencias). Un paso de deshacer; si no cambia nada, no hay paso.</summary>
    public bool Update(string featureId, Func<Feature, Feature> change, string? label = null)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (Definition?.Find(featureId) is not { } f) return Fail("La operación no está en la pieza abierta.");
        Views.EditCad(label ?? $"editar {f.Name}", () =>
        {
            var part = Ensure();
            int i = part.IndexOf(featureId);
            part.Features[i] = change(part.Features[i]) with { Id = featureId };
        });
        Touch();
        return true;
    }

    public bool SetParam(string featureId, string name, string value) => Update(featureId, f => f.With(name, value), $"{name} = {value}");

    public bool SetSuppressed(string featureId, bool suppressed) =>
        Update(featureId, f => f with { Suppressed = suppressed }, suppressed ? "suprimir" : "activar");

    public bool Rename(string featureId, string name) => !string.IsNullOrWhiteSpace(name) && Update(featureId, f => f with { Name = name.Trim() }, "renombrar");

    /// <summary>Reordena arrastrando; si las referencias no lo permiten, dice cuál lo impide (<see cref="Notice"/>) y no cambia nada.</summary>
    public bool Move(string featureId, int index)
    {
        if (Definition is not { } d) return Fail("No hay pieza abierta.");
        var probe = d.Clone();
        if (probe.Move(featureId, index) is { } reason) return Fail(reason);
        Views.EditCad("reordenar", () => Ensure().Move(featureId, index));
        Touch();
        return true;
    }

    /// <summary>Mueve la barra de retroceso (Ctrl+B): <paramref name="count"/> operaciones cuentan; null la devuelve al final.</summary>
    public void SetRollback(int? count)
    {
        if (Definition is not { } d) return;
        int? value = count is { } c && c < d.Features.Count ? Math.Max(0, c) : null;
        if (value == d.Rollback) return;
        Views.EditCad(value is null ? "devolver la barra" : "mover la barra de retroceso", () => Ensure().Rollback = value);
        Touch();
    }

    /// <summary>Borra la operación; si otras la usan, no la borra y dice cuáles (como SolidWorks pide borrar también los hijos).</summary>
    public bool Delete(string featureId, bool withDependents = false)
    {
        if (Definition is not { } d || d.Find(featureId) is not { } f) return Fail("La operación no está en la pieza abierta.");
        var gone = new HashSet<string>(StringComparer.Ordinal) { featureId };
        bool grew = true;
        while (grew)
        {
            grew = false;
            foreach (var dep in d.Features.Where(x => !gone.Contains(x.Id) && x.Dependencies().Any(gone.Contains)))
                grew |= gone.Add(dep.Id);
        }
        if (gone.Count > 1 && !withDependents)
            return Fail($"{string.Join(", ", d.Features.Where(x => gone.Contains(x.Id) && x.Id != featureId).Select(x => x.Name))} usa {f.Name}: bórrelas también o cámbielas antes.");
        Views.EditCad($"borrar {f.Name}", () =>
        {
            var part = Ensure();
            int before = part.Features.Count(x => part.Rollback is { } r && part.IndexOf(x.Id) < r && gone.Contains(x.Id));
            part.Features.RemoveAll(x => gone.Contains(x.Id));
            if (part.Rollback is { } rb) part.Rollback = rb - before >= part.Features.Count ? null : rb - before;
        });
        if (Selected is { } s && gone.Contains(s)) Selected = null;
        Touch();
        return true;
    }

    // --- Variables y variantes (C2.7) ---

    /// <summary>Crea o cambia una variable de la pieza; si la tabla queda con error en ella, no se aplica.</summary>
    public bool SetVariable(string name, string expr, string unit = "mm", string comment = "")
    {
        if (Definition is not { } d) return Fail("No hay pieza abierta.");
        var probe = d.Clone();
        probe.Variables.RemoveAll(v => v.Name == name);
        probe.Variables.Add(new CadVariable(name, expr, unit, comment));
        var values = PartRegenerator.Variables(probe, Context(probe));
        if (values.Errors.TryGetValue(name, out var error)) return Fail(error);
        Views.EditCad($"variable {name} de {d.Name}", () =>
        {
            var part = Ensure();
            int i = part.Variables.FindIndex(v => v.Name == name);
            if (i >= 0) part.Variables[i] = new CadVariable(name, expr, unit, comment);
            else part.Variables.Add(new CadVariable(name, expr, unit, comment));
        });
        Touch();
        return true;
    }

    /// <summary>Añade o cambia una fila de la tabla de diseño.</summary>
    public bool SetConfiguration(PartConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (Definition is not { } d) return Fail("No hay pieza abierta.");
        foreach (var name in configuration.Values.Keys)
            if (d.Variables.All(v => v.Name != name)) return Fail($"La variante «{configuration.Name}» cambia «{name}», que no es una variable de {d.Name}.");
        Views.EditCad($"variante {configuration.Name}", () =>
        {
            var part = Ensure();
            part.Configurations.RemoveAll(c => c.Name == configuration.Name);
            part.Configurations.Add(configuration);
        });
        Touch();
        return true;
    }

    /// <summary>La instancia del montaje usa la variante dada (null: la de la pieza).</summary>
    public void UseConfiguration(string partId, string? configuration)
    {
        Views.EditMechanics($"variante {configuration ?? "base"}", m =>
        {
            int i = m.Parts.FindIndex(p => p.Id == partId);
            if (i >= 0) m.Parts[i] = m.Parts[i] with { Configuration = configuration };
        });
        Touch();
    }

    // --- Regenerar ---

    private readonly Dictionary<string, PartResult> _last = new(StringComparer.Ordinal);

    /// <summary>Regenera la pieza abierta en este hilo (las pruebas y la autoprueba; la interfaz usa <see cref="RegenerateAsync"/>).</summary>
    public PartResult Regenerate(PartDefinition? part = null)
    {
        var d = part ?? Definition ?? throw new InvalidOperationException("No hay pieza abierta.");
        return Remember(d.Id, Service.Regenerate(d, Context(d)));
    }

    public async Task<PartResult> RegenerateAsync(PartDefinition? part = null)
    {
        var d = part ?? Definition ?? throw new InvalidOperationException("No hay pieza abierta.");
        return Remember(d.Id, await Service.RegenerateAsync(d, Context(d)).ConfigureAwait(true));
    }

    private PartResult Remember(string id, PartResult result)
    {
        lock (_last) _last[id] = result;
        return result;
    }

    /// <summary>El último resultado de esa pieza, si sigue siendo el de su árbol actual (por la huella), o null.</summary>
    public PartResult? Current(PartDefinition part)
    {
        ArgumentNullException.ThrowIfNull(part);
        PartResult? r;
        lock (_last) _last.TryGetValue(part.Id, out r);
        return r is not null && Service.Kernel is { } k && r.FinalHash == PartRegenerator.FinalHash(part, Context(part), k.Version) ? r : null;
    }

    /// <summary>La malla guardada en el .unicomp para el árbol actual de la pieza (dibujar al abrir sin regenerar), o null.</summary>
    public Kernel.SolidMesh? StoredMesh(PartDefinition part)
    {
        ArgumentNullException.ThrowIfNull(part);
        return Service.Kernel is { } k ? Service.Cache.StoredMesh(PartRegenerator.FinalHash(part, Context(part), k.Version)) : null;
    }

    /// <summary>La caché para el .unicomp: la forma final, su malla y sus nombres, de cada pieza al día y sin nada en rojo.</summary>
    public Dictionary<string, byte[]> CacheEntries()
    {
        var entries = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        if (Service.Kernel is not { } kernel) return entries;
        foreach (var part in Mechanics.PartDefinitions)
        {
            if (Current(part) is not { Body: { } body, Blocks: false } r) continue;
            foreach (var (k, v) in PartCache.Export(kernel, r.FinalHash, body, Service.Mesh(part.Id, body))) entries[k] = v;
        }
        return entries;
    }

    /// <summary>La caché leída del .unicomp (al abrir).</summary>
    public void ImportCache(IReadOnlyDictionary<string, byte[]> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        lock (_last) _last.Clear();
        Service.Cache.Import(entries);
        ActiveId = null;
        Selected = null;
        Touch();
    }

    /// <summary>F4: la primera operación en rojo; la elige y devuelve su id (null si no hay).</summary>
    public string? GoToFirstError(PartResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.FirstError is not { } e) return null;
        Select(e.FeatureId);
        return e.FeatureId;
    }

    private bool Fail(string reason)
    {
        Notice = reason;
        Touch();
        return false;
    }
}
