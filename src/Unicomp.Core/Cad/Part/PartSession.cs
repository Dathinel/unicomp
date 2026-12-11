// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.RegularExpressions;
using Unicomp.Core.Cad.Kernel;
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

    /// <summary>La instancia del montaje de esa pieza (la primera Modeled que la usa): la que se edita en el contexto Pieza.</summary>
    public MechPart? Instance(PartDefinition part) => Instances(part).FirstOrDefault();

    /// <summary>Todas las instancias Modeled de la pieza: cada una con su material (T) y su variante (§4.4).</summary>
    public IEnumerable<MechPart> Instances(PartDefinition part, MechanicsModel? model = null) =>
        (model ?? Mechanics).Parts.Where(p => p.Kind == PartKind.Modeled && p.DefinitionId == part?.Id);

    /// <summary>Con qué se regenera la pieza para esa instancia (por defecto, la primera).</summary>
    public PartContext Context(PartDefinition part, MechanicsModel? model = null, MechPart? instance = null)
    {
        ArgumentNullException.ThrowIfNull(part);
        var m = model ?? Mechanics;
        var context = PartContext.For(m, instance ?? Instances(part, m).FirstOrDefault());
        try
        {
            return part.Enclosure is { } spec ? context with { EnclosurePlan = EnclosurePlanner.Plan(spec, Views.Circuit, Views.Layout, Views.Catalog) } : context;
        }
        catch (ArgumentException)
        {
            return context;
        }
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

    public string NewEnclosure(EnclosureSpec spec)
    {
        var plan = EnclosurePlanner.Plan(spec, Views.Circuit, Views.Layout, Views.Catalog);
        var definition = EnclosureCad.Create(spec, plan);
        string id = "";
        Views.EditCad("caja para el montaje", () =>
        {
            var model = Views.Assembly.Mechanics;
            id = model.AddModeledPart(definition.Name, "pla", 0);
            int index = model.PartDefinitions.FindIndex(d => d.Id == id);
            definition.Id = id;
            model.PartDefinitions[index] = definition;
        });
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

    /// <summary>
    /// Renombra. Si es un boceto, en el mismo paso de deshacer reescribe las expresiones de la pieza que nombran sus cotas
    /// (<c>D1@Boceto1</c> pasa a <c>D1@Muro</c>), como SolidWorks: renombrar no cambia la forma.
    /// </summary>
    public bool Rename(string featureId, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (Definition is not { } d || d.Find(featureId) is not { } f) return Fail("La operación no está en la pieza abierta.");
        string to = name.Trim();
        if (f.Sketch is null) return Update(featureId, x => x with { Name = to }, "renombrar");
        string oldSuffix = PartRegenerator.DimensionSuffix(f), newSuffix = PartRegenerator.DimensionSuffix(f with { Name = to });
        if (oldSuffix != newSuffix && d.Features.Any(x => x.Id != featureId && x.Sketch is not null && PartRegenerator.DimensionSuffix(x) == newSuffix))
            return Fail($"Ya hay un boceto que se llama «{to}»: sus cotas (D1@{newSuffix}) se confundirían.");
        var pattern = new Regex(@"(?<=[\p{L}\p{N}_])@" + Regex.Escape(oldSuffix) + @"(?![\p{L}\p{N}_@])", RegexOptions.CultureInvariant);
        string Fix(string text) => oldSuffix == newSuffix ? text : pattern.Replace(text, "@" + newSuffix);
        Views.EditCad("renombrar", () =>
        {
            var part = Ensure();
            for (int i = 0; i < part.Features.Count; i++)
            {
                var x = part.Features[i];
                if (x.Id == featureId)
                {
                    x = x with { Name = to };
                    // El boceto lleva su propio nombre (el del estado, los avisos y «se usa en»): el mismo.
                    if (x.Sketch is { } own) own.Name = to;
                }
                if (x.Params.Values.Any(v => Fix(v) != v))
                    x = x with { Params = x.Params.ToDictionary(p => p.Key, p => Fix(p.Value), StringComparer.Ordinal) };
                if (x.Sketch is { } sk)
                {
                    for (int c = 0; c < sk.Constraints.Count; c++)
                        if (sk.Constraints[c].Expr is { } e && Fix(e) != e) sk.Constraints[c] = sk.Constraints[c] with { Expr = Fix(e) };
                }
                part.Features[i] = x;
            }
            for (int i = 0; i < part.Variables.Count; i++) part.Variables[i] = part.Variables[i] with { Expr = Fix(part.Variables[i].Expr) };
            for (int i = 0; i < part.Configurations.Count; i++)
                part.Configurations[i] = part.Configurations[i] with { Values = part.Configurations[i].Values.ToDictionary(p => p.Key, p => Fix(p.Value), StringComparer.Ordinal) };
        });
        Touch();
        return true;
    }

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

    private (object? Model, int Version, object? Part, VariableValues? Values) _values;

    /// <summary>Las variables de la pieza evaluadas para su primera instancia, guardadas por montaje y versión visual (el inspector no resuelve los bocetos en cada tecla).</summary>
    public VariableValues Values(PartDefinition part)
    {
        ArgumentNullException.ThrowIfNull(part);
        var v = _values;
        if (v.Values is not null && ReferenceEquals(v.Model, Mechanics) && v.Version == Views.VisualVersion && ReferenceEquals(v.Part, part)) return v.Values;
        var values = PartRegenerator.Variables(part, Context(part));
        _values = (Mechanics, Views.VisualVersion, part, values);
        return values;
    }

    /// <summary>Crea o cambia una variable de la pieza; si la tabla queda con error en ella, no se aplica.</summary>
    public bool SetVariable(string name, string expr, string unit = "mm", string comment = "")
    {
        if (Definition is not { } d) return Fail("No hay pieza abierta.");
        if (PartRegenerator.Reserved.Contains(name)) return Fail(PartRegenerator.ReservedMessage(name));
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

    // Por instancia (pieza|instancia): el último resultado, su malla (la última buena), las regeneraciones en marcha y la huella final.
    private readonly Dictionary<string, PartResult> _last = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (PartResult Result, SolidMesh Mesh)> _meshes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _pending = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (object Model, int Version, object Part, string Final, string Body)> _hashes = new(StringComparer.Ordinal);

    private static string Key(PartDefinition part, MechPart? instance) => part.Id + "|" + instance?.Id;

    /// <summary>Regenera la pieza abierta (o la dada, para esa instancia) en este hilo, con su malla (las pruebas y la autoprueba).</summary>
    public PartResult Regenerate(PartDefinition? part = null, MechPart? instance = null, CancellationToken cancellationToken = default)
    {
        var d = part ?? Definition ?? throw new InvalidOperationException("No hay pieza abierta.");
        var inst = instance ?? Instance(d);
        cancellationToken.ThrowIfCancellationRequested();
        var r = Service.Regenerate(d, Context(d, null, inst), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return Remember(Key(d, inst), r, r.Body is { } body ? Service.Mesh(d.Id, body) : null);
    }

    /// <summary>Regenera en segundo plano para esa instancia (por defecto, la primera) y tesela allí mismo: la interfaz no espera.</summary>
    public async Task<PartResult> RegenerateAsync(PartDefinition? part = null, MechPart? instance = null)
    {
        var d = part ?? Definition ?? throw new InvalidOperationException("No hay pieza abierta.");
        var inst = instance ?? Instance(d);
        string key = Key(d, inst);
        var service = Service;
        var context = Context(d, null, inst);
        string id = d.Id;
        // Que RegenerateStaleAsync (la pestaña Mecánica, que ahora refresca en otro hilo) no relance ni cancele esta misma huella.
        string? hash = FinalHash(d, inst);
        if (hash is not null) lock (_last) _pending[key] = hash;
        try
        {
            var (r, mesh) = await Task.Run(async () =>
            {
                var result = await service.RegenerateAsync(d, context, key).ConfigureAwait(false);
                return (result, result.Body is { } body ? service.Mesh(id, body) : null);
            }).ConfigureAwait(true);
            return Remember(key, r, mesh);
        }
        finally
        {
            if (hash is not null)
                lock (_last)
                    if (_pending.TryGetValue(key, out var running) && running == hash) _pending.Remove(key);
        }
    }

    private PartResult Remember(string key, PartResult result, SolidMesh? mesh)
    {
        lock (_last)
        {
            _last[key] = result;
            if (mesh is not null) _meshes[key] = (result, mesh);
        }
        return result;
    }

    /// <summary>
    /// La huella final de la pieza para esa instancia (null sin kernel). Se guarda por montaje y versión visual: repintar o
    /// pulsar una tecla en el inspector no vuelve a resolver todos los bocetos.
    /// </summary>
    public string? FinalHash(PartDefinition part, MechPart? instance = null) => Hashes(part, instance)?.Final;

    private (string Final, string Body)? Hashes(PartDefinition part, MechPart? instance)
    {
        ArgumentNullException.ThrowIfNull(part);
        if (Service.Kernel is not { } k) return null;
        var inst = instance ?? Instance(part);
        string key = Key(part, inst);
        var model = Mechanics;
        int version = Views.VisualVersion;
        lock (_last)
        {
            if (_hashes.TryGetValue(key, out var h) && ReferenceEquals(h.Model, model) && h.Version == version && ReferenceEquals(h.Part, part)) return (h.Final, h.Body);
        }
        var (final, body, _) = PartRegenerator.Hashes(part, Context(part, null, inst), k.Version);
        lock (_last) _hashes[key] = (model, version, part, final, body);
        return (final, body);
    }

    /// <summary>El último resultado de esa pieza para esa instancia (por defecto, la primera), si sigue siendo el de su árbol actual, o null.</summary>
    public PartResult? Current(PartDefinition part, MechPart? instance = null)
    {
        ArgumentNullException.ThrowIfNull(part);
        var inst = instance ?? Instance(part);
        PartResult? r;
        lock (_last) _last.TryGetValue(Key(part, inst), out r);
        return r is not null && r.FinalHash == FinalHash(part, inst) ? r : null;
    }

    /// <summary>El resultado al día de una instancia modelada del montaje, o null si falta regenerarla.</summary>
    public PartResult? ResultOf(MechPart instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return Mechanics.FindDefinition(instance.DefinitionId) is { } d ? Current(d, instance) : null;
    }

    /// <summary>La malla ya teselada de ese resultado (la de su regeneración), o null si es otro.</summary>
    public SolidMesh? MeshOf(PartDefinition part, PartResult result, MechPart? instance = null)
    {
        ArgumentNullException.ThrowIfNull(part);
        lock (_last) return _meshes.TryGetValue(Key(part, instance ?? Instance(part)), out var m) && ReferenceEquals(m.Result, result) ? m.Mesh : null;
    }

    /// <summary>La malla guardada en el .unicomp para el árbol actual de la pieza (dibujar al abrir sin regenerar), o null.</summary>
    public SolidMesh? StoredMesh(PartDefinition part, MechPart? instance = null)
    {
        ArgumentNullException.ThrowIfNull(part);
        return Hashes(part, instance) is { } h ? Service.Cache.StoredMesh(h.Body) : null;
    }

    /// <summary>
    /// Qué dibujar de una instancia modelada en la escena del montaje, sin teselar ni regenerar aquí: la malla al día, o la del
    /// .unicomp, o la última buena (entonces <c>Fresh</c> es false y se pinta en fantasma mientras se regenera).
    /// </summary>
    public (SolidMesh? Mesh, bool Fresh, PartResult? Result) Shown(PartDefinition part, MechPart instance)
    {
        ArgumentNullException.ThrowIfNull(part);
        var current = Current(part, instance);
        (PartResult Result, SolidMesh Mesh) last;
        bool has;
        lock (_last) has = _meshes.TryGetValue(Key(part, instance), out last);
        SolidMesh? WithDetail(SolidMesh? mesh) => mesh is not null && part.Detail is { } detail ? detail.Combine(mesh) : mesh;
        if (current is not null && has && ReferenceEquals(last.Result, current)) return (WithDetail(last.Mesh), true, current);
        if (current is null && StoredMesh(part, instance) is { } stored) return (WithDetail(stored), true, null);
        return (WithDetail(has ? last.Mesh : null), false, current);
    }

    /// <summary>Las instancias modeladas cuyo resultado no está al día (las que hay que regenerar).</summary>
    public List<(PartDefinition Part, MechPart Instance)> Stale() =>
        [.. Mechanics.PartDefinitions.SelectMany(d => Instances(d).Select(i => (d, i))).Where(x => Current(x.d, x.i) is null)];

    /// <summary>
    /// Regenera en segundo plano cada instancia modelada que no esté al día, abierta o no (C2.7: cambiar T o una variable del
    /// montaje llega a todas). No lanza dos veces la misma huella. Devuelve cuántas terminaron; las que fallan por el kernel o
    /// se cancelan no cuentan.
    /// </summary>
    public async Task<int> RegenerateStaleAsync()
    {
        if (Service.Kernel is null) return 0;
        var tasks = new List<Task<bool>>();
        foreach (var (part, instance) in Stale())
        {
            string key = Key(part, instance);
            if (FinalHash(part, instance) is not { } hash) continue;
            lock (_last)
            {
                if (_pending.TryGetValue(key, out var running) && running == hash) continue;
                _pending[key] = hash;
            }
            tasks.Add(Run(part, instance, key, hash));
        }
        return (await Task.WhenAll(tasks).ConfigureAwait(true)).Count(done => done);

        async Task<bool> Run(PartDefinition part, MechPart instance, string key, string hash)
        {
            try
            {
                await RegenerateAsync(part, instance).ConfigureAwait(true);
                return true;
            }
            catch (Exception e) when (e is OperationCanceledException or KernelException)
            {
                return false;
            }
            finally
            {
                lock (_last)
                {
                    if (_pending.TryGetValue(key, out var running) && running == hash) _pending.Remove(key);
                }
            }
        }
    }

    /// <summary>La caché para el .unicomp: la forma final, su malla, sus nombres y sus notas, de cada instancia al día y sin nada en rojo ni ámbar.</summary>
    public Dictionary<string, byte[]> CacheEntries()
    {
        var entries = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        if (Service.Kernel is not { } kernel) return entries;
        foreach (var part in Mechanics.PartDefinitions)
        {
            foreach (var instance in Instances(part).DefaultIfEmpty())
            {
                if (Current(part, instance) is not { Body: { } body, Blocks: false } r) continue;
                var mesh = MeshOf(part, r, instance) ?? Service.Mesh(part.Id, body);
                var notes = r.Features.LastOrDefault(f => f.Hash == r.BodyHash && f.Status == FeatureStatus.Ok)?.Notes;
                foreach (var (k, v) in PartCache.Export(kernel, r.BodyHash, body, mesh, notes)) entries[k] = v;
            }
        }
        return entries;
    }

    /// <summary>La caché leída del .unicomp (al abrir).</summary>
    public void ImportCache(IReadOnlyDictionary<string, byte[]> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        lock (_last)
        {
            _last.Clear();
            _meshes.Clear();
            _hashes.Clear();
        }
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
