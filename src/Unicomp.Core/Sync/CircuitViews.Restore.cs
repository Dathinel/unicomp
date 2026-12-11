// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Circuit;
using Unicomp.Core.Nets;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Sync;

/// <summary>Restaurar desde una versión del historial (ronda E2, §8.3): la versión entera o un objeto, cada uno un paso de deshacer.</summary>
public sealed partial class CircuitViews
{
    /// <summary>El montaje entero de <paramref name="old"/> (un paso de deshacer; la guía en curso se queda como está). No cambia <paramref name="old"/>.</summary>
    public void RestoreAll(string label, Assembly old)
    {
        ArgumentNullException.ThrowIfNull(old);
        Notice = null;
        var copy = AssemblyJson.Read(AssemblyJson.Write(old));
        copy.GuidePath = Assembly.GuidePath;
        copy.GuideStep = Assembly.GuideStep;
        var before = AssemblyJson.Write(Assembly);
        var after = AssemblyJson.Write(copy);
        if (after == before) return;
        AdoptAttachments(old);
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

    /// <summary>Las secciones que se pueden restaurar solas (§8.3) y sus claves de montaje.json.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Sections = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["circuito"] = ["circuit", "layout3D", "schematic", "measurements", "definitions", "requires"],
        ["mecanica"] = ["mechanics"],
        ["animacion"] = ["animation"],
    };

    /// <summary>
    /// Solo una sección de <paramref name="old"/> («restaurar la mecánica de la versión 7»): el circuito con su 3D, esquema y medidas,
    /// la mecánica o la animación; lo demás se queda como está. Un paso de deshacer. El código lo restaura quien tiene los archivos.
    /// </summary>
    public void RestoreSection(string label, Assembly old, string section)
    {
        ArgumentNullException.ThrowIfNull(old);
        if (!Sections.TryGetValue(section, out var keys)) throw new ArgumentException($"No hay una sección «{section}».", nameof(section));
        var now = (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(AssemblyJson.Write(Assembly))!;
        var then = (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(AssemblyJson.Write(old))!;
        foreach (var key in keys)
        {
            if (then[key] is { } value) now[key] = value.DeepClone();
            else now.Remove(key);
        }
        var mixed = AssemblyJson.Read(now.ToJsonString());
        foreach (var (name, mesh) in Assembly.Mechanics.Meshes) mixed.Mechanics.Meshes.TryAdd(name, mesh);
        foreach (var (name, data) in Assembly.Mechanics.Files) mixed.Mechanics.Files.TryAdd(name, data);
        foreach (var (name, mesh) in old.Mechanics.Meshes) mixed.Mechanics.Meshes.TryAdd(name, mesh);
        foreach (var (name, data) in old.Mechanics.Files) mixed.Mechanics.Files.TryAdd(name, data);
        RestoreAll(label, mixed);
    }

    /// <summary>
    /// «Devolver R3 como estaba»: la pieza con su referencia, valor y modelo de <paramref name="old"/>, su sitio en el 3D, sus símbolos
    /// del esquema y sus cables lógicos y físicos tal como estaban (los suyos de ahora se quitan; los de la versión vuelven si la otra
    /// punta sigue en el montaje). Si la pieza se borró, vuelve. Si su hueco ya no existe o está ocupado, vuelve suelta en su sitio y
    /// lo dice <see cref="Notice"/>. Falla si otra pieza tiene ya esa referencia.
    /// </summary>
    public void RestoreComponent(Assembly old, string uid)
    {
        ArgumentNullException.ThrowIfNull(old);
        var was = old.Circuit.ByUid(uid) ?? throw new ArgumentException("Esa versión no tiene la pieza.", nameof(uid));
        if (Circuit.Components.Any(c => c.Reference == was.Reference && c.Uid != uid))
            throw new InvalidOperationException($"Ya hay otro {was.Reference}: renómbralo antes de devolver este.");
        string r = was.Reference;
        string? notice = null;
        Group($"devolver {r} como estaba", () =>
        {
            if (Circuit.ByUid(uid) is { } now && now.Reference != r) SetReference(now.Reference, r);
            Edit($"devolver {r}", false, () =>
            {
                int i = Circuit.Components.FindIndex(c => c.Uid == uid);
                if (i >= 0) Circuit.Components[i] = was;
                else Circuit.Components.Add(was);

                // El sitio: el de la versión si su hueco sigue libre y en una placa que existe; si no, suelta en el mismo punto.
                if (old.Layout3D.PlacementOf(r) is { } placement)
                {
                    if (placement.Anchor is not null && !Fits(placement))
                    {
                        placement = placement with { Anchor = null };
                        notice = $"{r} vuelve suelta: su hueco de la versión ya no está libre.";
                    }
                    Settle(r, placement);
                }
                else Layout.Placements.RemoveAll(p => p.Reference == r);

                Assembly.Schematic.Symbols.RemoveAll(s => s.Reference == r);
                Assembly.Schematic.Symbols.AddRange(old.Schematic.Symbols.Where(s => s.Reference == r));

                // Los cables: fuera los suyos de ahora, dentro los de la versión (con su id si está libre).
                PinRef? Map(PinRef p) => p.Component == r ? p
                    : old.Circuit.Components.Find(c => c.Reference == p.Component) is { } o && Circuit.ByUid(o.Uid) is { } n ? p with { Component = n.Reference } : null;
                var boards = Layout.NewBoard();
                Terminal? MapTerminal(Terminal t) => t.Pin is { } p ? Map(p) is { } m ? Terminal.Of(m) : null
                    : t.Hole is { } h && (boards is null || !boards.IsValid(h)) ? null : t;
                bool Touches(Wire w) => w.A.Component == r || w.B.Component == r;
                var gone = Circuit.Wires.Where(Touches).Select(w => w.Id).ToHashSet(StringComparer.Ordinal);
                Circuit.Wires.RemoveAll(Touches);
                Layout.Wires.RemoveAll(w => w.CircuitWireId is { } id && gone.Contains(id) || w.A.Pin?.Component == r || w.B.Pin?.Component == r);
                var restored = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var w in old.Circuit.Wires.Where(Touches))
                {
                    if (Map(w.A) is not { } a || Map(w.B) is not { } b) continue;
                    if (Circuit.Wires.Any(x => x.Id == w.Id)) restored[w.Id] = Circuit.Connect(a, b, w.Color).Id;
                    else
                    {
                        Circuit.Wires.Add(w with { A = a, B = b });
                        restored[w.Id] = w.Id;
                    }
                }
                foreach (var w in old.Layout3D.Wires.Where(w => w.CircuitWireId is { } id && restored.ContainsKey(id) || w.A.Pin?.Component == r || w.B.Pin?.Component == r))
                {
                    if (MapTerminal(w.A) is not { } a || MapTerminal(w.B) is not { } b) continue;
                    string? logical = w.CircuitWireId is { } id ? restored.GetValueOrDefault(id) : null;
                    if (Layout.Wires.Any(x => x.Id == w.Id)) Layout.AddWire(a, b, w.Color, logical, w.Shape);
                    else Layout.Wires.Add(w with { A = a, B = b, CircuitWireId = logical });
                }
            });
        });
        Notice = notice;
    }

    /// <summary>El hueco de la versión existe en las placas de ahora y ninguna otra pieza lo ocupa.</summary>
    private bool Fits(Layout3D.Placement placement)
    {
        if (Layout.NewBoard() is not { } board) return false;
        var holes = Layout3D.AutoPlace3D.PinHoles(board, placement, Circuit, Catalog).ToList();
        if (holes.Count == 0 || !holes.All(h => board.IsValid(h.Hole))) return false;
        var occupied = Layout3D.AutoPlace3D.OccupiedHoles(Circuit, Layout, Catalog, placement.Reference);
        return !holes.Any(h => occupied.Contains(h.Hole));
    }

    /// <summary>Las mallas y archivos importados de la versión, para que la pieza devuelta no se quede sin la suya al guardar.</summary>
    // shortcut: una malla con el mismo nombre en las dos versiones se queda con la de ahora (un import tras reabrir puede reutilizar el nombre); renombrar si llega a pasar.
    private void AdoptAttachments(Assembly old)
    {
        foreach (var (name, mesh) in old.Mechanics.Meshes) Assembly.Mechanics.Meshes.TryAdd(name, mesh);
        foreach (var (name, data) in old.Mechanics.Files) Assembly.Mechanics.Files.TryAdd(name, data);
    }

    /// <summary>Una pieza mecánica (por su id) o una pieza modelada del CAD entera (por el de su definición) como estaba en <paramref name="old"/>.</summary>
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

    /// <summary>
    /// Solo una operación del CAD como estaba en <paramref name="old"/> («Redondeo 1» con su radio y su boceto), sin tocar las demás
    /// ni el material: si se había quitado, vuelve tras la operación que la precedía. Falla si la pieza ya no está.
    /// </summary>
    public void RestoreFeature(Assembly old, string definitionId, string featureId)
    {
        ArgumentNullException.ThrowIfNull(old);
        old = AssemblyJson.Read(AssemblyJson.Write(old));
        var oldDefinition = old.Mechanics.FindDefinition(definitionId) ?? throw new ArgumentException("Esa versión no tiene la pieza.", nameof(definitionId));
        int oldIndex = oldDefinition.Features.FindIndex(f => f.Id == featureId);
        if (oldIndex < 0) throw new ArgumentException("Esa versión no tiene la operación.", nameof(featureId));
        var feature = oldDefinition.Features[oldIndex];
        if (Assembly.Mechanics.FindDefinition(definitionId) is null) throw new InvalidOperationException($"La pieza {oldDefinition.Name} ya no está: restaura la pieza entera.");
        EditMechanics($"devolver {(feature.Name.Length > 0 ? feature.Name : feature.Id)} como estaba", m =>
        {
            var definition = m.FindDefinition(definitionId)!;
            int i = definition.Features.FindIndex(f => f.Id == featureId);
            if (i >= 0)
            {
                definition.Features[i] = feature;
                return;
            }
            int at = 0;
            for (int k = oldIndex - 1; k >= 0; k--)
                if (definition.Features.FindIndex(f => f.Id == oldDefinition.Features[k].Id) is >= 0 and var found)
                {
                    at = found + 1;
                    break;
                }
            definition.Features.Insert(at, feature);
            if (definition.Rollback is { } rollback && at < rollback) definition.Rollback = rollback + 1;
        });
    }
}
