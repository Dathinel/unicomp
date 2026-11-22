using Unicomp.Core.Circuit;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Sync;

/// <summary>Restaurar desde una versión del historial (ronda E2, §8.3): la versión entera o un objeto, cada uno un paso de deshacer.</summary>
public sealed partial class CircuitViews
{
    /// <summary>El montaje entero de <paramref name="old"/> (un paso de deshacer; la guía en curso se queda como está).</summary>
    public void RestoreAll(string label, Assembly old)
    {
        ArgumentNullException.ThrowIfNull(old);
        Notice = null;
        AdoptAttachments(old);
        old.GuidePath = Assembly.GuidePath;
        old.GuideStep = Assembly.GuideStep;
        var before = AssemblyJson.Write(Assembly);
        var after = AssemblyJson.Write(old);
        if (after == before) return;
        var pending = _schematicPending;
        void Show(string json)
        {
            Assembly = Restore(json);
            _snapshot = json;
            _schematicPending = pending || _reveal.Count > 0;
            _laidOut = null;
            Bump(false, true);
            VisualVersion++;
            AnimationVersion++;
        }
        History.Execute(label, () => Show(after), () => Show(before), before.Length + after.Length);
    }

    /// <summary>
    /// «Devolver R3 como estaba»: la pieza con su referencia, valor y modelo de <paramref name="old"/>, su sitio en el 3D y en el
    /// esquema, y sus cables a piezas que siguen en el montaje. Si la pieza se borró, vuelve. Falla si otra pieza tiene ya esa referencia.
    /// </summary>
    public void RestoreComponent(Assembly old, string uid)
    {
        ArgumentNullException.ThrowIfNull(old);
        var was = old.Circuit.ByUid(uid) ?? throw new ArgumentException("Esa versión no tiene la pieza.", nameof(uid));
        if (Circuit.Components.Any(c => c.Reference == was.Reference && c.Uid != uid))
            throw new InvalidOperationException($"Ya hay otro {was.Reference}: renómbralo antes de devolver este.");
        Group($"devolver {was.Reference} como estaba", () =>
        {
            if (Circuit.ByUid(uid) is { } now && now.Reference != was.Reference) SetReference(now.Reference, was.Reference);
            Edit($"devolver {was.Reference}", false, () =>
            {
                int i = Circuit.Components.FindIndex(c => c.Uid == uid);
                if (i >= 0) Circuit.Components[i] = was;
                else Circuit.Components.Add(was);
                if (old.Layout3D.PlacementOf(was.Reference) is { } placement) Settle(was.Reference, placement);
                var symbols = old.Schematic.Symbols.Where(s => s.Reference == was.Reference).ToList();
                if (symbols.Count > 0)
                {
                    Assembly.Schematic.Symbols.RemoveAll(s => s.Reference == was.Reference);
                    Assembly.Schematic.Symbols.AddRange(symbols);
                }
                PinRef? Map(PinRef p) => p.Component == was.Reference ? p
                    : old.Circuit.Components.Find(c => c.Reference == p.Component) is { } o && Circuit.ByUid(o.Uid) is { } n ? p with { Component = n.Reference } : null;
                foreach (var w in old.Circuit.Wires.Where(w => w.A.Component == was.Reference || w.B.Component == was.Reference))
                    if (Map(w.A) is { } a && Map(w.B) is { } b && !Circuit.Connected(a, b)) Circuit.Connect(a, b, w.Color);
            });
        });
    }

    /// <summary>Las mallas y archivos importados de la versión, para que la pieza devuelta no se quede sin la suya al guardar.</summary>
    // shortcut: una malla con el mismo nombre en las dos versiones se queda con la de ahora (un import tras reabrir puede reutilizar el nombre); renombrar si llega a pasar.
    private void AdoptAttachments(Assembly old)
    {
        foreach (var (name, mesh) in old.Mechanics.Meshes) Assembly.Mechanics.Meshes.TryAdd(name, mesh);
        foreach (var (name, data) in old.Mechanics.Files) Assembly.Mechanics.Files.TryAdd(name, data);
    }

    /// <summary>Una pieza mecánica (por su id) o una pieza modelada del CAD (por el de su definición) como estaba en <paramref name="old"/>.</summary>
    public void RestoreMechanics(Assembly old, string id)
    {
        ArgumentNullException.ThrowIfNull(old);
        AdoptAttachments(old);
        // Una copia: la definición devuelta no puede ser el mismo objeto que la versión (quien la guarda para comparar la vería cambiar).
        old = AssemblyJson.Read(AssemblyJson.Write(old));
        if (old.Mechanics.Parts.Find(p => p.Id == id) is { } part)
        {
            EditMechanics($"devolver {part.Name} como estaba", m =>
            {
                int i = m.Parts.FindIndex(p => p.Id == id);
                if (i >= 0) m.Parts[i] = part;
                else m.Parts.Add(part);
                if (part.DefinitionId is { } def && m.FindDefinition(def) is null && old.Mechanics.FindDefinition(def) is { } definition) m.PartDefinitions.Add(definition);
            });
            return;
        }
        var restored = old.Mechanics.FindDefinition(id) ?? throw new ArgumentException("Esa versión no tiene la pieza.", nameof(id));
        EditMechanics($"devolver {restored.Name} como estaba", m =>
        {
            int i = m.PartDefinitions.FindIndex(d => d.Id == id);
            if (i >= 0) m.PartDefinitions[i] = restored;
            else m.PartDefinitions.Add(restored);
        });
    }
}
