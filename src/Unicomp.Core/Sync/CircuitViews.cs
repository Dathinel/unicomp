// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Nets;
using Unicomp.Core.Schematic;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Sync;

/// <summary>Mantiene Layout3D y Schematic coherentes con el Circuit (D-001): editar en cualquier vista actualiza el Circuit y la otra vista solo rellena lo que le falta. Cada método público es un paso de deshacer con su etiqueta.</summary>
public sealed partial class CircuitViews(ComponentCatalog catalog, Assembly assembly)
{
    private bool _schematicPending = true;

    public ComponentCatalog Catalog { get; private set; } = catalog;
    public void SetCatalog(ComponentCatalog value)
    {
        Catalog = value ?? throw new ArgumentNullException(nameof(value));
        Assembly.DefinitionCatalog = value;
        _snapshot = null;
    }

    /// <summary>Una definición nueva solo para esa instancia; el respaldo anterior sigue disponible al deshacer.</summary>
    public void UpdateDefinition(string reference, ComponentDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        int index = Circuit.Components.FindIndex(c => c.Reference == reference);
        if (index < 0) throw new InvalidOperationException("La pieza ya no está en el montaje.");
        var instance = Circuit.Components[index];
        string id = definition.Id + ".revision-" + Guid.NewGuid().ToString("N");
        SetCatalog(Catalog with { Components = [.. Catalog.Components, definition with { Id = id }] });
        Edit($"actualizar {reference} a la definición nueva", false, () => Circuit.Components[index] = instance with { DefinitionId = id });
    }
    public Assembly Assembly { get; private set; } = AttachCatalog(assembly, catalog);

    private static Assembly AttachCatalog(Assembly value, ComponentCatalog definitions)
    {
        value.DefinitionCatalog = definitions;
        return value;
    }
    public Circuit.Circuit Circuit => Assembly.Circuit;
    public Layout3D.Layout3D Layout => Assembly.Layout3D;
    /// <summary>Completa los trazados pendientes del 3D una vez, al consultar el esquema.</summary>
    public Schematic.Schematic Schematic
    {
        get
        {
            if (_schematicPending)
            {
                FillSchematic(true);
                _schematicPending = false;
            }
            return Assembly.Schematic;
        }
    }

    private string? _laidOut;
    private List<PinRef> _reveal = [];

    /// <summary>Pines que el esquema debe enseñar aunque no tengan cable (los del paso de la guía, las puntas del multímetro): la caja compacta que los escondía los añade, y así se ven y se pueden cablear desde el esquema.</summary>
    public void Reveal(IEnumerable<PinRef> pins)
    {
        ArgumentNullException.ThrowIfNull(pins);
        var wanted = pins.Where(p => Circuit.Components.Any(c => c.Reference == p.Component)).Distinct().ToList();
        if (wanted.SequenceEqual(_reveal)) return;
        _reveal = wanted;
        _schematicPending = true;
    }

    /// <summary>D-012: mientras el alumno no haya colocado nada a mano en el esquema, cada cambio del circuito lo ordena entero de nuevo (montando en 3D pieza a pieza sale igual de legible que de golpe); después, solo se rellena lo que falte.</summary>
    private void FillSchematic(bool routeWires)
    {
        if (!Assembly.Schematic.Manual && routeWires)
        {
            var signature = string.Join('|', Circuit.Components.Select(c => $"{c.Reference}:{c.DefinitionId}:{c.Value}").Concat(Circuit.Wires.Select(w => $"{w.A}-{w.B}")).Concat(_reveal.Select(p => p.ToString())));
            if (signature != _laidOut)
            {
                AutoLayoutSchematic.Relayout(Circuit, Assembly.Schematic, Catalog, _reveal);
                _laidOut = signature;
                return;
            }
        }
        AutoLayoutSchematic.Fill(Circuit, Assembly.Schematic, Catalog, routeWires, _reveal);
    }

    /// <summary>El alumno está editando en el esquema: a partir de aquí no se reordena solo (D-012).</summary>
    private void KeepSchematic() => Schematic.Manual = true;

    private void Arrange(SymbolPlacement symbol)
    {
        KeepSchematic();
        Schematic.Place(symbol);
    }
    /// <summary>Lo que puede retener el historial de deshacer, en caracteres de instantánea (unos 200 MB): miles de pasos de un montaje corriente, y un tope si el montaje carga con una tabla de señal grande.</summary>
    public const long HistoryBudget = 100_000_000;

    public EditHistory History { get; } = new() { Budget = HistoryBudget };
    /// <summary>Sube con cada edición, deshacer o rehacer que pueda cambiar el Circuit: quien lo analice sabe si reconstruir.</summary>
    public int ElectricalVersion { get; private set; }
    /// <summary>Sube con los cambios solo de presentación (mover, girar o voltear símbolos, vértices de cable).</summary>
    public int VisualVersion { get; private set; }
    /// <summary>Sube cuando hay que recalcular avisos, incluidos los colores de cables y su deshacer o rehacer.</summary>
    public int WarningsVersion { get; private set; }
    /// <summary>Motivo por el que se rechazó el último cambio de modelo o valor.</summary>
    public string? Notice { get; private set; }

    private string? _snapshot;
    /// <summary>El montaje.json del estado actual (el que ya escribe cada edición para deshacer): quien analice en otro hilo lo lee de aquí y trabaja con su propia copia, porque la siguiente edición muta <see cref="Assembly"/> en el sitio.</summary>
    public string Snapshot => _snapshot ??= AssemblyJson.Write(Assembly);
    /// <summary>La instantánea ya calculada por la última edición; consultarla no serializa el documento.</summary>
    public string? CachedSnapshot => _snapshot;

    public CircuitViews(ComponentCatalog catalog) : this(catalog, new Assembly()) { }

    /// <summary>Con <paramref name="anchor3D"/> la pieza se clava en ese hueco; con <paramref name="free3D"/> queda suelta en la mesa con el origen ahí; sin ninguno la coloca el montaje (en una placa si cabe; si no, en la mesa).</summary>
    public string AddComponent(string definitionId, Point2? schematicPosition = null, Hole? anchor3D = null, double? value = null, float rotation3D = 0, Vector3? free3D = null, int? legSpan = null)
    {
        var def = Catalog.Get(definitionId);
        var reference = Circuit.NewReference(def.ReferencePrefix);
        Edit($"colocar {reference}", anchor3D is not null, () =>
        {
            Circuit.Components.Add(new ComponentInstance(reference, definitionId, value, LegSpan: legSpan) { Uid = ComponentUid.New() });
            if (schematicPosition is { } p) Arrange(new SymbolPlacement(reference, p));
            if (anchor3D is { } h && def.Footprint is not null) Plug(reference, h, rotation3D);
            else if (free3D is { } at) Layout.Place(new Layout3D.Placement(reference, at, rotation3D));
            else if (def.Footprint is null) Layout.Place(Layout3D.AutoPlace3D.FreeStanding(def, reference, Circuit, Layout, Catalog, rotation3D));
        });
        return reference;
    }

    public void RemoveComponent(string reference, bool fromSchematic = false) => Edit($"quitar {reference}", false, () =>
    {
        if (fromSchematic) KeepSchematic();
        var wires = Circuit.Wires.Where(w => w.A.Component == reference || w.B.Component == reference).Select(w => w.Id).ToHashSet();
        Circuit.Remove(reference);
        Layout.Remove(reference);
        // Los cables 3D que nacieron de sus conexiones se van con ellas; los tendidos a mano entre huecos se quedan.
        Layout.Wires.RemoveAll(w => w.CircuitWireId is { } id && wires.Contains(id));
        Assembly.Schematic.Remove(reference);
        // Provisional (pregunta de pendientes.md): la medida anotada en una pata se va con la pieza; las de hueco a hueco se quedan.
        Assembly.Measurements.RemoveAll(m => m.A.Pin?.Component == reference || m.B.Pin?.Component == reference);
        Assembly.Mechanics.RemoveBody(reference);
    });

    /// <summary>Quita varias piezas (la multiselección) en un solo paso de deshacer.</summary>
    public void RemoveComponents(IReadOnlyCollection<string> references, bool fromSchematic = false)
    {
        ArgumentNullException.ThrowIfNull(references);
        Group(references.Count == 1 ? $"quitar {references.First()}" : $"quitar {references.Count} piezas", () => { foreach (var r in references) RemoveComponent(r, fromSchematic); });
    }

    /// <summary>Cable lógico pin a pin; el 3D tiende uno recto. fromSchematic: lo cableó el alumno en el esquema, que desde ese paso deja de reordenarse solo (D-012); va dentro del paso para que deshacer lo devuelva.</summary>
    public Wire Connect(PinRef a, PinRef b, string? color = null, bool fromSchematic = false)
    {
        Wire? wire = null;
        // El Circuit guarda el nombre de catálogo: «D1.anodo» entra como D1.A.
        var identity = new PinIdentity(Circuit, Catalog);
        (a, b) = (identity.Of(a), identity.Of(b));
        Edit($"conectar {a} con {b}", false, () =>
        {
            if (fromSchematic) KeepSchematic();
            wire = Circuit.Connect(a, b, color);
        });
        return wire!;
    }

    /// <summary>Desde el esquema: quita el cable lógico y su cable 3D; si la protoboard sigue uniendo los pines, el cable vuelve.</summary>
    public void Disconnect(string circuitWireId, bool fromSchematic = false) => Edit($"quitar el cable {circuitWireId}", false, () =>
    {
        if (fromSchematic) KeepSchematic();
        Circuit.Wires.RemoveAll(w => w.Id == circuitWireId);
        Layout.Wires.RemoveAll(w => w.CircuitWireId == circuitWireId);
    });

    /// <summary>Desde el esquema, sobre el símbolo de masa o alimentación de un pin: lo suelta de su red (sus cables lógicos y los 3D que nacieron de ellos) y deja unidos entre sí los pines que colgaban de él.</summary>
    public void DetachPin(PinRef pin) => Edit($"desconectar {pin}", false, () =>
    {
        KeepSchematic();
        var wires = Circuit.Wires.Where(w => w.A == pin || w.B == pin).ToList();
        var ids = wires.Select(w => w.Id).ToHashSet();
        var others = wires.Select(w => w.A == pin ? w.B : w.A).Distinct().ToList();
        Circuit.Wires.RemoveAll(w => ids.Contains(w.Id));
        Layout.Wires.RemoveAll(w => w.CircuitWireId is { } id && ids.Contains(id));
        for (var i = 1; i < others.Count; i++)
            if (!Circuit.Connected(others[0], others[i])) Circuit.Connect(others[0], others[i]);
    });

    /// <summary>Abre o cierra un interruptor o pulsador.</summary>
    public void SetClosed(string reference, bool closed) => Edit(closed ? $"cerrar {reference}" : $"abrir {reference}", false, () => Replace(reference, c => c with { Closed = closed }));

    /// <summary>Señal de una fuente (generador de señales); null la devuelve a la continua de su valor.</summary>
    public void SetSignal(string reference, SignalSpec? signal) => Edit($"señal de {reference}", false, () => Replace(reference, c => c with { Signal = signal }));

    /// <summary>Cursor del potenciómetro (0 = pin 1, 1 = pin 3); un paso de deshacer por giro con la rueda (C3).</summary>
    public void SetPosition(string reference, double position) => Edit($"girar {reference}", false, () => Replace(reference, c => c with { Position = Math.Clamp(position, 0, 1) }));

    /// <summary>El programa de un micro (la carpeta del sketch de Arduino, F1.7); null lo quita. Un paso de deshacer.</summary>
    public void SetFirmware(string reference, string? sketch) => Edit($"programa de {reference}", false, () => Replace(reference, c => c with { Firmware = string.IsNullOrWhiteSpace(sketch) ? null : sketch }));

    /// <summary>La placa de Arduino (FQBN) con que se compila el programa de un micro (F2.4); null vuelve a la de la pieza. Un paso de deshacer.</summary>
    public void SetFqbn(string reference, string? fqbn) => Edit($"placa de {reference}", false, () => Replace(reference, c => c with { Fqbn = string.IsNullOrWhiteSpace(fqbn) ? null : fqbn.Trim() }));

    /// <summary>Valor de la magnitud de un sensor (°C, lx, km/h…): un paso de deshacer por cambio.</summary>
    public void SetStimulus(string reference, double stimulus) => Edit($"estímulo de {reference}", false, () => Replace(reference, c => c with { Stimulus = stimulus }));

    /// <summary>unit: el canal de una pieza de varios símbolos (U1:B = 1).</summary>
    public void MoveSymbol(string reference, Point2 position, int unit = 0) => Edit($"mover {reference}", false, visual: true, apply: () => Arrange(Symbol(reference, unit) with { Position = position }));

    /// <summary>Referencia y valor del símbolo desplazados desde su ancla (arrastre de la etiqueta); null los devuelve al ancla.</summary>
    public void MoveLabel(string reference, Point2? offset, int unit = 0) => Edit($"etiqueta de {reference}", false, visual: true, apply: () => Arrange(Symbol(reference, unit) with { LabelOffset = offset }));

    /// <summary>La caja de un módulo enseña solo los pines cableados (true) o todos.</summary>
    public void SetCompact(string reference, bool compact) => Edit($"pines de {reference}", false, visual: true, apply: () => Arrange(Symbol(reference) with { Compact = compact, Shown = null }));

    /// <summary>Conexiones del Circuit sin cable dibujado en el esquema (el trazado no encontró paso limpio): la vista las pinta como ratsnest discontinuo pin a pin hasta que algo se mueva u «Ordenar». Las de masa y alimentación que se dibujan con un símbolo en cada pin no cuentan.</summary>
    public IReadOnlyList<Wire> PendingConnections()
    {
        var drawn = Schematic.Wires.Select(w => w.WireId).ToHashSet();
        var nets = new SchematicNets(Circuit, Catalog);
        return Circuit.Wires.Where(w => !drawn.Contains(w.Id) && !nets.IsPort(w)).ToList();
    }

    /// <summary>«Ordenar todo»: coloca y traza el esquema entero de nuevo por flujo de señal, en un paso de deshacer.</summary>
    public void RelayoutSchematic() => Edit("ordenar todo el esquema", false, visual: true, apply: () =>
    {
        Assembly.Schematic.Manual = false;
        AutoLayoutSchematic.Relayout(Circuit, Assembly.Schematic, Catalog);
    });

    /// <summary>Pega lo copiado del esquema con referencias nuevas (R3, R4…), los símbolos desplazados y los cables entre ellos, en un paso de deshacer; el 3D coloca lo que pueda. Devuelve las referencias nuevas en el orden del portapapeles.</summary>
    public IReadOnlyList<string> Paste(SchematicClipboard clipboard, Point2 offset, string? label = null)
    {
        ArgumentNullException.ThrowIfNull(clipboard);
        var references = new List<string>();
        Edit(label ?? (clipboard.Items.Count == 1 ? "pegar 1 pieza" : $"pegar {clipboard.Items.Count} piezas"), false, () =>
        {
            foreach (var item in clipboard.Items)
            {
                var reference = Circuit.NewReference(Catalog.Get(item.DefinitionId).ReferencePrefix);
                references.Add(reference);
                Circuit.Components.Add(new ComponentInstance(reference, item.DefinitionId, item.Value, Notes: item.Notes, LegSpan: item.LegSpan, Position: item.Cursor, Signal: item.Signal, Stimulus: item.Stimulus) { Uid = ComponentUid.New() });
                foreach (var symbol in item.Symbols) Arrange(symbol with { Reference = reference, Position = new Point2(symbol.Position.X + offset.X, symbol.Position.Y + offset.Y) });
            }
            foreach (var w in clipboard.Wires) Circuit.Connect(new PinRef(references[w.A], w.PinA), new PinRef(references[w.B], w.PinB), w.Color);
        });
        return references;
    }

    public void RotateSymbol(string reference, int unit = 0) => Edit($"girar {reference}", false, visual: true, apply: () => Arrange(Symbol(reference, unit) with { Rotation = (Symbol(reference, unit).Rotation + 1) % 4 }));

    public void FlipSymbol(string reference, int unit = 0) => Edit($"voltear {reference}", false, visual: true, apply: () => Arrange(Symbol(reference, unit) with { Mirrored = !Symbol(reference, unit).Mirrored }));

    /// <summary>«Ordenar»: recoloca solo lo solapado del esquema (<see cref="AutoLayoutSchematic.Arrange"/>) en un paso de deshacer. Devuelve cuántos símbolos y cables cambiaron; con 0 no hay paso.</summary>
    public int ArrangeSchematic()
    {
        var (symbols, wires) = AutoLayoutSchematic.Overlaps(Circuit, Schematic, Catalog);
        if (symbols.Count + wires.Count == 0) return 0;
        Edit("ordenar el esquema", false, visual: true, apply: () =>
        {
            KeepSchematic();
            AutoLayoutSchematic.Arrange(Circuit, Schematic, Catalog);
        });
        return symbols.Count + wires.Count;
    }

    /// <summary>Mueve un vértice interior de un cable del esquema; los extremos los fijan los pines.</summary>
    public void MoveWireVertex(string wireId, int index, Point2 position) => Edit($"mover el cable {wireId}", false, visual: true, apply: () =>
    {
        KeepSchematic();
        var i = Schematic.Wires.FindIndex(w => w.WireId == wireId);
        if (i < 0 || index <= 0 || index >= Schematic.Wires[i].Points.Count - 1) throw new ArgumentOutOfRangeException(nameof(index), $"El cable {wireId} no tiene vértice interior {index}.");
        var points = Schematic.Wires[i].Points.ToList();
        points[index] = position;
        Schematic.Wires[i] = Schematic.Wires[i] with { Points = points };
    });

    /// <summary>Valor propio de la instancia (ohmios, faradios, voltios…); null vuelve al del catálogo. En una fuente con señal, un valor distinto la deja en continua de ese valor (la señal se quita: es ella, no el valor, lo que se simulaba). Si el catálogo modela ese valor exacto en una pieza del mismo tipo (ComponentCatalog.FindByValue), la pieza pasa a ese modelo en el mismo paso; si no, conserva su geometría con el valor nuevo (B12).</summary>
    public bool SetValue(string reference, double? value)
    {
        Notice = null;
        var def = Catalog.Get(Circuit.Component(reference).DefinitionId);
        var modeled = value is { } v ? Catalog.FindByValue(def, v) : null;
        if (modeled is not null && !ReplacementFits(reference, modeled)) return false;
        Edit($"valor de {reference}", false, () =>
        {
            if (modeled is not null) Swap(reference, modeled.Id);
            else Replace(reference, c => c with { Value = value, Signal = c.Value == value ? c.Signal : null });
        });
        return true;
    }

    /// <summary>Otro modelo conservando referencia, ancla, giro y cables; el valor propio vuelve al del catálogo. False con Notice si no cabe; falla si le falta un pin usado.</summary>
    public bool ReplaceDefinition(string reference, string definitionId)
    {
        Notice = null;
        if (!ReplacementFits(reference, Catalog.Get(definitionId))) return false;
        Edit($"modelo de {reference}", false, () => Swap(reference, definitionId));
        return true;
    }

    private bool ReplacementFits(string reference, ComponentDefinition def)
    {
        var missing = Circuit.Wires.SelectMany(w => new[] { w.A, w.B }).Concat(Layout.Wires.SelectMany(w => new[] { w.A.Pin, w.B.Pin }).OfType<PinRef>())
            .Where(p => p.Component == reference && !def.Pins.Any(d => d.Matches(p.Pin))).Select(p => p.Pin).FirstOrDefault();
        if (missing is not null) throw new ArgumentException($"{def.Id} no tiene el pin {missing} que usan los cables de {reference}.", nameof(def));
        if (!Catalog.Compatible(Catalog.Get(Circuit.Component(reference).DefinitionId)).Any(d => d.Id == def.Id))
        {
            Notice = "El modelo no pertenece a la misma familia de componentes.";
            return false;
        }
        if (Layout.NewBoard() is not { } board || Layout.PlacementOf(reference) is not { Anchor: { } anchor } p) return true;
        var candidate = Layout3D.AutoPlace3D.PlacementAt(board, def, reference, anchor, p.RotationDegrees);
        var holes = Layout3D.AutoPlace3D.PinHoles(board, candidate, def, Circuit.Component(reference).LegSpan).ToList();
        if (!holes.All(x => board.IsValid(x.Hole)))
        {
            Notice = "No cabe: alguna pata queda fuera de la protoboard.";
            return false;
        }
        var occupied = Layout3D.AutoPlace3D.OccupiedHoles(Circuit, Layout, Catalog, reference);
        // Un cable ya conectado en el propio hueco puede quedarse con la misma pata.
        var old = Layout3D.AutoPlace3D.PinHoles(board, p, Circuit, Catalog).ToList();
        var clash = holes.FirstOrDefault(x => occupied.Contains(x.Hole) && !old.Contains(x));
        if (clash.Pin is null) return true;
        Notice = $"El hueco {clash.Hole} está ocupado.";
        return false;
    }

    private void Swap(string reference, string definitionId)
    {
        var before = Catalog.Get(Circuit.Component(reference).DefinitionId);
        var after = Catalog.Get(definitionId);
        var old = Layout.PlacementOf(reference) is { } p ? Layout3D.AutoPlace3D.PinHoles(Layout.NewBoard(), p, Circuit, Catalog).ToList() : [];
        Replace(reference, c => c with { DefinitionId = definitionId, Value = null });
        // La posición depende del modelo (asiento, largo de pata): se vuelve a clavar en el mismo hueco y los cables siguen a las patas.
        if (Layout.PlacementOf(reference) is { Anchor: { } anchor } placed) Plug(reference, anchor, placed.RotationDegrees, old);
        if (before.Id == after.Id) return;
        bool limits = before.Electrical.MaxVoltage != after.Electrical.MaxVoltage || before.Electrical.MaxCurrent != after.Electrical.MaxCurrent
            || before.Pins.Any(pin => after.Pin(pin.Name) is var next && (pin.MaxVoltage != next.MaxVoltage || pin.MaxCurrent != next.MaxCurrent));
        bool polarity = before.Electrical.Polarized != after.Electrical.Polarized || before.Electrical.Pnp != after.Electrical.Pnp
            || before.Pins.Any(pin => pin.Role != after.Pin(pin.Name).Role);
        if (limits || polarity)
            Notice = string.Join(" ", new[] { Notice, $"{reference}: al cambiar a {after.Name} cambian {(limits && polarity ? "los límites eléctricos y la polaridad de los pines" : limits ? "los límites eléctricos" : "la polaridad de los pines")}; revisa el montaje." }.OfType<string>());
    }

    /// <summary>Separación de patas en huecos (B9); null o la de la huella vuelven al catálogo. Con <paramref name="anchor"/> la pieza se clava ahí a la vez (arrastre de la pata de anclaje). Los cables que llegaban a la columna de la pata la siguen con la regla de la tira compartida, y lo que se suelta se dice en <see cref="Notice"/> como al mover la pieza; <see cref="ReplaceDefinition"/> la conserva.</summary>
    public void SetLegSpan(string reference, int? legSpan, Hole? anchor = null) => Move(reference, $"patas de {reference}", () =>
    {
        var old = Layout.PlacementOf(reference) is { } p ? Layout3D.AutoPlace3D.PinHoles(Layout.NewBoard(), p, Circuit, Catalog).ToList() : [];
        var def = Catalog.Get(Circuit.Component(reference).DefinitionId);
        Replace(reference, c => c with { LegSpan = legSpan == Layout3D.AutoPlace3D.LegSpanOf(def, null) ? null : legSpan });
        if (Layout.PlacementOf(reference) is { Anchor: { } a } placed) Plug(reference, anchor ?? a, placed.RotationDegrees, old);
    });

    /// <summary>El mismo valor para varias piezas en un solo paso de deshacer («valor de 3 piezas»).</summary>
    public bool SetValue(IReadOnlyCollection<string> references, double? value)
    {
        ArgumentNullException.ThrowIfNull(references);
        Notice = null;
        if (references.Count == 0) return true;
        var candidate = new CircuitViews(Catalog, Restore(AssemblyJson.Write(Assembly)));
        var notices = new List<string>();
        foreach (var r in references)
        {
            if (!candidate.SetValue(r, value)) { Notice = candidate.Notice; return false; }
            if (candidate.Notice is { } notice) notices.Add(notice);
        }
        Edit($"valor de {references.Count} piezas", false, () => Assembly = candidate.Assembly);
        Notice = notices.Count > 0 ? string.Join(" ", notices) : null;
        return true;
    }

    /// <summary>Las mismas notas para varias piezas en un solo paso de deshacer.</summary>
    public void SetNotes(IReadOnlyCollection<string> references, string? notes)
    {
        ArgumentNullException.ThrowIfNull(references);
        Group($"notas de {references.Count} piezas", () => { foreach (var r in references) SetNotes(r, notes); });
    }

    /// <summary>Notas del alumno sobre la pieza; vacío o null las quita.</summary>
    public void SetNotes(string reference, string? notes) => Edit($"notas de {reference}", false, () => Replace(reference, c => c with { Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim() }));

    /// <summary>Cambia la referencia (R1 → R7) en el Circuit, los cables y las dos vistas. False si está vacía, repetida o es la misma: no se edita nada.</summary>
    public bool SetReference(string reference, string newReference)
    {
        ArgumentNullException.ThrowIfNull(newReference);
        newReference = newReference.Trim();
        if (newReference.Length == 0 || newReference == reference || Circuit.Components.Any(c => c.Reference == newReference)) return false;
        Edit($"renombrar {reference} a {newReference}", false, () =>
        {
            Replace(reference, c => c with { Reference = newReference });
            PinRef Pin(PinRef p) => p.Component == reference ? p with { Component = newReference } : p;
            Terminal At(Terminal t) => t.Pin is { } p ? Terminal.Of(Pin(p)) : t;
            for (var i = 0; i < Circuit.Wires.Count; i++) Circuit.Wires[i] = Circuit.Wires[i] with { A = Pin(Circuit.Wires[i].A), B = Pin(Circuit.Wires[i].B) };
            for (var i = 0; i < Layout.Placements.Count; i++) if (Layout.Placements[i].Reference == reference) Layout.Placements[i] = Layout.Placements[i] with { Reference = newReference };
            for (var i = 0; i < Layout.Wires.Count; i++) Layout.Wires[i] = Layout.Wires[i] with { A = At(Layout.Wires[i].A), B = At(Layout.Wires[i].B) };
            for (var i = 0; i < Assembly.Schematic.Symbols.Count; i++) if (Assembly.Schematic.Symbols[i].Reference == reference) Assembly.Schematic.Symbols[i] = Assembly.Schematic.Symbols[i] with { Reference = newReference };
            for (var i = 0; i < Assembly.Measurements.Count; i++) Assembly.Measurements[i] = Assembly.Measurements[i] with { A = At(Assembly.Measurements[i].A), B = At(Assembly.Measurements[i].B) };
            Assembly.Mechanics.RenameBody(reference, newReference);
        });
        return true;
    }

    /// <summary>Color del cable físico (nombre de WireColors.Names).</summary>
    public void SetWireColor(string layoutWireId, string color) => Edit($"color del cable {layoutWireId}", false, visual: true, warnings: true, apply: () => ReplaceWire(layoutWireId, w => w with { Color = color }));

    /// <summary>Trazado del cable físico: Arco, Puente o Recto.</summary>
    public void SetWireShape(string layoutWireId, Layout3D.WireShape shape) => Edit($"forma del cable {layoutWireId}", false, visual: true, apply: () => ReplaceWire(layoutWireId, w => w with { Shape = shape }));

    /// <summary>Vértices interiores arrastrados del cable 3D (D3): los extremos siempre los resuelven los terminales; vacío o null vuelve al trazado calculado. Un paso de deshacer por arrastre.</summary>
    public void SetWireRoutePoints(string layoutWireId, IReadOnlyList<Vector3>? points) => Edit($"ruta del cable {layoutWireId}", false, visual: true, apply: () => ReplaceWire(layoutWireId, w => w with { Points = points is { Count: > 0 } ? [.. points] : null }));

    /// <summary>«Enderezar» (D3): borra los vértices arrastrados — el cable vuelve a su trazado calculado.</summary>
    public void StraightenWire(string layoutWireId) => Edit($"enderezar el cable {layoutWireId}", false, visual: true, apply: () => ReplaceWire(layoutWireId, w => w with { Points = null }));

    private void ReplaceWire(string layoutWireId, Func<Layout3D.LayoutWire, Layout3D.LayoutWire> change)
    {
        var i = Layout.Wires.FindIndex(w => w.Id == layoutWireId);
        if (i < 0) throw new KeyNotFoundException($"No existe el cable {layoutWireId}.");
        Layout.Wires[i] = change(Layout.Wires[i]);
    }

    public void SetName(string name) => Edit("nombre del montaje", false, visual: true, apply: () => Circuit.Name = name);

    /// <summary>Alumno, asignatura, notas y fecha del informe; null deja el campo como está.</summary>
    public void SetInfo(string? student = null, string? subject = null, string? notes = null, string? date = null) => Edit("datos del montaje", false, visual: true, apply: () =>
    {
        Assembly.Student = student ?? Assembly.Student;
        Assembly.Subject = subject ?? Assembly.Subject;
        Assembly.Notes = notes ?? Assembly.Notes;
        Assembly.ReportDate = date ?? Assembly.ReportDate;
    });

    public void AddMeasurement(NotedMeasurement measurement) => Edit("anotar medida", false, visual: true, apply: () => Assembly.Measurements.Add(measurement));

    /// <summary>Tipo y rieles partidos (D-005) de una placa (la primera si no se dice): las redes se recalculan. False con <see cref="Notice"/> y sin tocar nada si una pieza clavada o un cable quedaría fuera de la placa nueva (quitarlos o moverlos antes) o si con el tamaño nuevo pisaría a otra placa o a una pieza suelta.</summary>
    public bool SetBoard(BreadboardKind kind, bool splitRails, int index = 0)
    {
        Notice = null;
        if (index < Layout.Boards.Count && Layout.Boards[index].Kind != kind)
        {
            if (Under(index, Layout.Boards[index] with { Kind = kind }) is { } under)
            {
                Notice = $"Con ese tamaño pisa a {under}: sepáralas antes de cambiar.";
                return false;
            }
            if (Straddling(index) is { } straddling)
            {
                Notice = straddling;
                return false;
            }
        }
        var board = new Breadboard(kind) { Index = index };
        bool Outside(Hole? hole) => hole is { } h && h.Board == index && !board.IsValid(h);
        var outside = Layout.Placements.Where(p => Outside(p.Anchor)).Select(p => p.Reference)
            .Concat(Layout.Wires.Where(w => Outside(w.A.Hole) || Outside(w.B.Hole)).Select(w => $"el cable {w.Id}")).ToList();
        if (outside.Count > 0)
        {
            Notice = $"Con esa protoboard quedarían fuera {string.Join(", ", outside)}: quítalos o muévelos dentro antes de cambiar.";
            return false;
        }
        Edit("protoboard", true, () =>
        {
            if (index >= Layout.Boards.Count) Layout.Boards.Add(BoardSet.Beside(Layout.Boards, kind, splitRails, LooseFloors().Select(x => x.Floor).ToList()));
            else Layout.Boards[index] = Layout.Boards[index] with { Kind = kind, SplitRails = splitRails };
            Replug(index, 0);
        });
        return true;
    }

    /// <summary>Lo que pisaría esa placa en ese sitio: otra protoboard o una pieza suelta de la mesa (la regla contraria a la que impide dejar una pieza suelta sobre una placa); null si queda libre.</summary>
    private string? Under(int index, BoardPlacement placed)
    {
        if (Layout.Boards.Where((_, i) => i != index).Any(b => BoardSet.Overlap(b, placed))) return "otra protoboard";
        var floor = BoardSet.Floor(placed);
        foreach (var (reference, loose) in LooseFloors())
            if (floor.Overlaps(loose)) return reference;
        return null;
    }

    private IEnumerable<(string Reference, FloorRect Floor)> LooseFloors()
    {
        foreach (var p in Layout.Placements)
            if (p.Anchor is null && Catalog.Find(Circuit.Component(p.Reference).DefinitionId) is { } def && Layout3D.AutoPlace3D.FloorOf(def, p) is { } floor) yield return (p.Reference, floor);
    }

    /// <summary>Aviso si alguna pieza tiene patas en esa placa y en otra a la vez (no puede seguir a las dos); null si ninguna.</summary>
    private string? Straddling(int index)
    {
        var board = Layout.NewBoard()!;
        var straddling = Layout.Placements.Where(p => p.Anchor is { } a && Layout3D.AutoPlace3D.PinHoles(board, p, Circuit, Catalog).Any(x => board.IsValid(x.Hole) && x.Hole.Board != a.Board && (a.Board == index || x.Hole.Board == index))).Select(p => p.Reference).ToList();
        return straddling.Count > 0 ? $"{string.Join(", ", straddling)} está a caballo entre dos protoboards: muévela antes." : null;
    }

    /// <summary>Añade una protoboard pegada por el lado largo a la última (o en <paramref name="at"/>) y devuelve su índice: sus huecos se escriben «2:j30». Cada placa tiene sus redes; las une un cable.</summary>
    public int AddBoard(BreadboardKind kind, bool splitRails = false, BoardPlacement? at = null)
    {
        int index = Layout.Boards.Count;
        Edit($"añadir la protoboard {index + 1}", true, () => Layout.Boards.Add(at is null ? BoardSet.Beside(Layout.Boards, kind, splitRails, LooseFloors().Select(x => x.Floor).ToList()) : at with { Kind = kind, SplitRails = splitRails }));
        return index;
    }

    /// <summary>Quita una protoboard vacía; las siguientes bajan un número (la 3 pasa a ser la 2) y sus huecos con ellas. False con <see cref="Notice"/> si es la única o si tiene piezas clavadas o cables: se quitan o se mueven antes. Las medidas anotadas en sus huecos se van con ella.</summary>
    public bool RemoveBoard(int index)
    {
        Notice = null;
        if (index < 0 || index >= Layout.Boards.Count) return false;
        if (Layout.Boards.Count == 1)
        {
            Notice = "El montaje necesita al menos una protoboard.";
            return false;
        }
        var board = Layout.NewBoard()!;
        var onIt = Layout.Placements.Where(p => p.Anchor?.Board == index || Layout3D.AutoPlace3D.PinHoles(board, p, Circuit, Catalog).Any(x => x.Hole.Board == index && board.IsValid(x.Hole))).Select(p => p.Reference)
            .Concat(Layout.Wires.Where(w => w.A.Hole?.Board == index || w.B.Hole?.Board == index).Select(w => $"el cable {w.Id}")).ToList();
        if (onIt.Count > 0)
        {
            Notice = $"La protoboard {index + 1} tiene {string.Join(", ", onIt)}: quítalos o muévelos antes de quitarla.";
            return false;
        }
        Edit($"quitar la protoboard {index + 1}", true, () =>
        {
            Layout.Boards.RemoveAt(index);
            Assembly.Measurements.RemoveAll(m => m.A.Hole?.Board == index || m.B.Hole?.Board == index);
            Hole Down(Hole h) => h.Board > index ? h with { Board = h.Board - 1 } : h;
            Terminal At(Terminal t) => t.Hole is { } h ? Terminal.Of(Down(h)) : t;
            for (var i = 0; i < Layout.Placements.Count; i++) if (Layout.Placements[i].Anchor is { } a) Layout.Placements[i] = Layout.Placements[i] with { Anchor = Down(a) };
            for (var i = 0; i < Layout.Wires.Count; i++) Layout.Wires[i] = Layout.Wires[i] with { A = At(Layout.Wires[i].A), B = At(Layout.Wires[i].B) };
            for (var i = 0; i < Assembly.Measurements.Count; i++) Assembly.Measurements[i] = Assembly.Measurements[i] with { A = At(Assembly.Measurements[i].A), B = At(Assembly.Measurements[i].B) };
        });
        return true;
    }

    /// <summary>Lleva una protoboard a otro sitio de la mesa (centro en x, z) y giro (pasos de 90°) con todo lo clavado en ella; los cables entre huecos la siguen solos. False con <see cref="Notice"/> si pisaría a otra placa o a una pieza suelta, o si una pieza está a caballo entre esta y otra. El imán es de quien llama (<see cref="BoardSet.Snap"/>).</summary>
    public bool MoveBoard(int index, Vector3 position, float rotationDegrees)
    {
        Notice = null;
        if (index < 0 || index >= Layout.Boards.Count) return false;
        var moved = Layout.Boards[index] with { Position = new Vector3(position.X, 0, position.Z), RotationDegrees = Breadboard.Quarter(rotationDegrees) * 90 };
        if (moved == Layout.Boards[index]) return true;
        if (Under(index, moved) is { } under)
        {
            Notice = $"Ahí pisa a {under}.";
            return false;
        }
        if (Straddling(index) is { } straddling)
        {
            Notice = straddling;
            return false;
        }
        float turn = moved.RotationDegrees - Layout.Boards[index].RotationDegrees;
        var from = Layout.Boards[index];
        Edit($"mover la protoboard {index + 1}", true, () =>
        {
            Layout.Boards[index] = moved;
            Replug(index, turn);
            // Los dobleces a mano de los cables que viven enteros en esta placa viajan con ella.
            Vector3 Carry(Vector3 p) => moved.Position + Breadboard.Turn(p - from.Position, Breadboard.Quarter(turn));
            bool OnIt(Terminal t) => t.Hole is { } h ? h.Board == index : Layout.PlacementOf(t.Pin!.Value.Component)?.Anchor?.Board == index;
            for (var i = 0; i < Layout.Wires.Count; i++)
                if (Layout.Wires[i] is { Points: { } points } w && OnIt(w.A) && OnIt(w.B)) Layout.Wires[i] = w with { Points = [.. points.Select(Carry)] };
        });
        return true;
    }

    /// <summary>Vuelve a clavar en su hueco lo que vive en esa placa (cambió de tipo, de sitio o de giro).</summary>
    private void Replug(int index, float turnDegrees)
    {
        var board = Layout.NewBoard()!;
        // Un ancla fuera de placa (montaje escrito a mano) se queda como está: avisa PIN_A_MEDIAS, no un fallo.
        foreach (var p in Layout.Placements.Where(p => p.Anchor is { } a && a.Board == index && board.IsValid(a)).ToList())
            Layout.Place(Layout3D.AutoPlace3D.PlacementAt(board, Catalog.Get(Circuit.Component(p.Reference).DefinitionId), p.Reference, p.Anchor!.Value, (p.RotationDegrees + turnDegrees + 360) % 360));
    }

    private SymbolPlacement Symbol(string reference, int unit = 0) => Schematic.SymbolOf(reference, unit) ?? throw new KeyNotFoundException($"{reference} no está en el esquema.");

    private void Replace(string reference, Func<ComponentInstance, ComponentInstance> change)
    {
        var i = Circuit.Components.FindIndex(c => c.Reference == reference);
        if (i < 0) throw new KeyNotFoundException($"No existe {reference}.");
        Circuit.Components[i] = change(Circuit.Components[i]);
    }

    /// <summary>Desde el 3D: clava el primer pin del componente en un hueco; las uniones por la protoboard pasan al Circuit. Si al irse de una tira compartida la pieza pierde conexiones, <see cref="Notice"/> las dice.</summary>
    public void Place3D(string reference, Hole anchor, float rotationDegrees = 0, string? label = null) => Move(reference, label, () => Plug(reference, anchor, rotationDegrees));

    /// <summary>Mueve una pieza en el 3D y avisa de las conexiones que deja atrás (pregunta 22): lo que comparte su tira no se va con ella.</summary>
    private void Move(string reference, string? label, Action place)
    {
        var before = Circuit.Wires.ToList();
        Edit(label ?? $"mover {reference}", true, place);
        var lost = before.Where(w => Circuit.Wires.All(x => x.Id != w.Id)).Select(w => $"{w.A} → {w.B}").ToList();
        if (lost.Count == 0) return;
        const int shown = 3;
        string list = string.Join(", ", lost.Take(shown)) + (lost.Count > shown ? $" y {lost.Count - shown} más" : "");
        Notice = $"Al mover {reference} {(lost.Count == 1 ? "se soltó la conexión" : "se soltaron las conexiones")} {list}: lo que queda en la tira no se va con la pieza.";
    }

    /// <summary>Desde el 3D: deja la pieza suelta en la mesa (tenga huella o no) con el origen en <paramref name="position"/> y ese giro, el que sea. Si estaba clavada, los cables que llegaban a la columna de una pata pasan a la propia pata.</summary>
    public void PlaceFree(string reference, Vector3 position, float rotationDegrees = 0, string? label = null) =>
        Move(reference, label, () => Settle(reference, new Layout3D.Placement(reference, position, ((rotationDegrees % 360) + 360) % 360)));

    /// <summary>Desde el 3D: cable físico entre huecos o pines; el Circuit recibe los cables lógicos que haga falta.</summary>
    public void Connect3D(Terminal a, Terminal b, string? color = null, Layout3D.WireShape? shape = null) => Edit($"cable de {a} a {b}", true, () => Layout.AddWire(a, b, color, shape: shape));

    public void Disconnect3D(string layoutWireId) => Edit($"quitar el cable {layoutWireId}", true, () => Layout.Wires.RemoveAll(w => w.Id == layoutWireId));

    /// <summary>Varias ediciones como un solo paso de deshacer con esa etiqueta.</summary>
    public void Group(string label, Action edits) => History.Group(label, edits);

    public void Undo() { Notice = null; History.Undo(); }
    public void Redo() { Notice = null; History.Redo(); }

    public IReadOnlyList<Net> Nets() => Circuit.Nets();

    /// <summary><paramref name="old"/>: los huecos de antes si quien llama ya cambió la definición o la separación de patas.</summary>
    private void Plug(string reference, Hole anchor, float rotationDegrees, List<(string Pin, Hole Hole)>? old = null)
    {
        var board = Layout.NewBoard() ?? throw new InvalidOperationException("El montaje no tiene protoboard.");
        var def = Catalog.Get(Circuit.Component(reference).DefinitionId);
        Settle(reference, Layout3D.AutoPlace3D.PlacementAt(board, def, reference, anchor, rotationDegrees), old);
    }

    /// <summary>Deja la pieza en ese sitio, clavada o suelta; los cables de la columna de una pata la siguen a su columna nueva o, si ya no cae en un hueco, a la propia pata. Sigue a la pata el cable nacido de una conexión suya y el tendido a mano si en la tira no queda la pata de otra pieza; el nacido de la conexión de otra pieza se queda en la tira (pregunta 22 de pendientes.md).</summary>
    private void Settle(string reference, Layout3D.Placement placement, List<(string Pin, Hole Hole)>? old = null)
    {
        var board = Layout.NewBoard();
        old ??= Layout.PlacementOf(reference) is { } p ? Layout3D.AutoPlace3D.PinHoles(board, p, Circuit, Catalog).ToList() : [];
        Layout.Place(placement);
        if (board is null) return;
        var moved = Layout3D.AutoPlace3D.PinHoles(board, placement, Circuit, Catalog).ToDictionary(x => x.Pin, x => x.Hole);
        var identity = new PinIdentity(Circuit, Catalog);
        var shared = Layout.Placements.Where(x => x.Reference != reference).SelectMany(x => Layout3D.AutoPlace3D.PinHoles(board, x, Circuit, Catalog))
            .Where(x => board.IsValid(x.Hole)).Select(x => board.NetOf(x.Hole)).ToHashSet();
        bool Owns(Layout3D.LayoutWire wire, string pin, Hole hole) =>
            wire.CircuitWireId is { } id && Circuit.Wires.FirstOrDefault(w => w.Id == id) is { } logical
                ? identity.Of(logical.A) == new PinRef(reference, pin) || identity.Of(logical.B) == new PinRef(reference, pin)
                : !shared.Contains(board.NetOf(hole));
        Terminal Follow(Layout3D.LayoutWire wire, Terminal t)
        {
            if (t.Hole is not { } h || !board.IsValid(h)) return t;
            var pin = old.FirstOrDefault(o => o.Hole.Column == h.Column && board.IsValid(o.Hole) && board.NetOf(o.Hole) == board.NetOf(h)).Pin;
            if (pin is null || !Owns(wire, pin, h)) return t;
            if (!moved.TryGetValue(pin, out var target)) return Terminal.Of(new PinRef(reference, pin));
            var dest = target with { Row = h.Row };
            return board.IsValid(dest) && board.NetOf(dest) == board.NetOf(target) ? Terminal.Of(dest) : Terminal.Of(new PinRef(reference, pin));
        }
        for (var i = 0; i < Layout.Wires.Count; i++)
            Layout.Wires[i] = Layout.Wires[i] with { A = Follow(Layout.Wires[i], Layout.Wires[i].A), B = Follow(Layout.Wires[i], Layout.Wires[i].B) };
    }

    /// <summary>
    /// Lee una instantánea conservando las mallas importadas (no van en el JSON: son archivos del .unicomp y nunca cambian). El diccionario
    /// es uno para todo el historial: un import nuevo nunca reutiliza un archivo que ya está en él (<see cref="Mechanics.MechanicsImport.Add"/>).
    /// </summary>
    private Assembly Restore(string json)
    {
        var a = AssemblyJson.Read(json);
        Catalog = AssemblyLibrary.Restore(a, Catalog);
        a.DefinitionCatalog = Catalog;
        a.Mechanics.Meshes = Assembly.Mechanics.Meshes;
        a.Mechanics.Files = Assembly.Mechanics.Files;
        // La guía abierta no pasa por deshacer: se queda la de ahora.
        a.GuidePath = Assembly.GuidePath;
        a.GuideStep = Assembly.GuideStep;
        return a;
    }

    /// <summary>Un cambio de la sección mecánica (material en cadena, kerf…) como un solo paso de deshacer (diseno-mecanica.md §8).</summary>
    public void EditMechanics(string label, Action<Mechanics.MechanicsModel> apply)
    {
        ArgumentNullException.ThrowIfNull(apply);
        Edit(label, false, () => apply(Assembly.Mechanics), visual: true);
    }

    /// <summary>Cada edición es un salto entre dos instantáneas de montaje.json: deshacer y rehacer son exactos. Si el cambio o la reconciliación fallan, la instantánea previa se restaura antes de relanzar (M16): nunca queda un estado a medias.</summary>
    private void Edit(string label, bool from3D, Action apply, bool visual = false, bool warnings = false)
    {
        Notice = null;
        var before = AssemblyJson.Write(Assembly);
        var beforePending = _schematicPending;
        string after;
        try
        {
            apply();
            Reconcile(from3D);
            after = AssemblyJson.Write(Assembly);
        }
        catch
        {
            Assembly = Restore(before);
            _snapshot = before;
            _schematicPending = beforePending;
            _laidOut = null;
            throw;
        }
        var afterPending = _schematicPending;
        History.Execute(label,
            () => { Assembly = Restore(after); _snapshot = after; _schematicPending = afterPending || _reveal.Count > 0; _laidOut = null; Bump(visual, warnings); },
            () => { Assembly = Restore(before); _snapshot = before; _schematicPending = beforePending || _reveal.Count > 0; _laidOut = null; Bump(visual, warnings); },
            before.Length + after.Length);
    }

    /// <summary>Edición del CAD (bocetos y variables): un paso del mismo historial, sin tocar el Circuit ni reconciliar las vistas (D-014, §8.4).</summary>
    public void EditCad(string label, Action apply)
    {
        ArgumentNullException.ThrowIfNull(apply);
        Notice = null;
        var before = AssemblyJson.Write(Assembly);
        try { apply(); }
        catch
        {
            Assembly = Restore(before);
            _snapshot = before;
            throw;
        }
        var after = AssemblyJson.Write(Assembly);
        if (after == before) return;
        _snapshot = after;
        History.Execute(label,
            () => { Assembly = Restore(after); _snapshot = after; VisualVersion++; },
            () => { Assembly = Restore(before); _snapshot = before; VisualVersion++; },
            before.Length + after.Length);
    }

    /// <summary>Sube con cada edición de la animación (y su deshacer o rehacer): quien guarda una caché de lo evaluado sabe cuándo soltarla.</summary>
    public int AnimationVersion { get; private set; }

    /// <summary>
    /// Edición de la animación (ronda A1): un paso del mismo historial, sin tocar el Circuit ni reconciliar las vistas (D-001: animar no es
    /// editar). Crea la sección si el montaje no tenía. Si <paramref name="apply"/> no cambia nada, no deja paso.
    /// </summary>
    public void EditAnimation(string label, Action<Animation.AnimationModel> apply)
    {
        ArgumentNullException.ThrowIfNull(apply);
        Notice = null;
        var before = AssemblyJson.Write(Assembly);
        bool created = Assembly.Animation is null;
        try
        {
            apply(Assembly.Animation ??= new Animation.AnimationModel());
            if (created && Assembly.Animation.IsEmpty) Assembly.Animation = null;
        }
        catch
        {
            Assembly = Restore(before);
            _snapshot = before;
            AnimationVersion++;
            throw;
        }
        var after = AssemblyJson.Write(Assembly);
        AnimationVersion++;
        if (after == before) return;
        _snapshot = after;
        History.Execute(label,
            () => { Assembly = Restore(after); _snapshot = after; VisualVersion++; AnimationVersion++; },
            () => { Assembly = Restore(before); _snapshot = before; VisualVersion++; AnimationVersion++; },
            before.Length + after.Length);
    }

    private void Bump(bool visual, bool warnings)
    {
        if (visual) VisualVersion++;
        else ElectricalVersion++;
        if (!visual || warnings) WarningsVersion++;
    }

    /// <summary>Desde el 3D manda lo físico: cables lógicos sin unión física se quitan. Desde el esquema manda el Circuit: el 3D realiza lo que falte. Al final las dos vistas rellenan.</summary>
    private void Reconcile(bool from3D)
    {
        if (from3D)
        {
            var physical = Layout3D.AutoPlace3D.Nets(Circuit, Layout, Catalog);
            Circuit.Wires.RemoveAll(w => !physical.Connected(w.A, w.B));
        }
        // El cable 3D cuyo cable lógico ya no existe se queda como tendido a mano: su enlace no puede apuntar a nada.
        for (var i = 0; i < Layout.Wires.Count; i++)
            if (Layout.Wires[i].CircuitWireId is { } id && Circuit.Wires.All(w => w.Id != id)) Layout.Wires[i] = Layout.Wires[i] with { CircuitWireId = null };
        Layout3D.AutoPlace3D.Fill(Circuit, Layout, Catalog);
        // Por identidad de pin: un cable lógico a «D1.anodo» ya une D1.A y no se repite.
        var identity = new PinIdentity(Circuit, Catalog);
        var logical = new UnionFind<PinRef>();
        foreach (var w in Circuit.Wires) logical.Union(identity.Of(w.A), identity.Of(w.B));
        foreach (var net in Layout3D.AutoPlace3D.Nets(Circuit, Layout, Catalog).Build())
            for (var i = 1; i < net.Pins.Count; i++)
                if (!logical.Same(net.Pins[0], net.Pins[i]))
                {
                    Circuit.Connect(net.Pins[0], net.Pins[i]);
                    logical.Union(net.Pins[0], net.Pins[i]);
                }
        FillSchematic(routeWires: !from3D);
        _schematicPending = from3D;
    }
}
