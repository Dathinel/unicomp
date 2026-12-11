// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;

namespace Unicomp.Core.Warnings;

/// <summary>Pin colocado: red a la que pertenece (null = al aire) y si está bien metido en un hueco.</summary>
public sealed record PinPlacement(string Pin, int? Net, bool Seated = true);

/// <summary>Vista de un componente para las reglas: su definición del catálogo, sus pines, el estado que importa y su valor efectivo (en fuentes, el propio de la instancia; null deja usar el nominal del pin).</summary>
public sealed record ComponentPlacement(string Id, ComponentDefinition Definition, IReadOnlyList<PinPlacement> Pins, bool SwitchClosed = false, bool DipCrossesChannel = true, double? Value = null, Circuit.SignalSpec? Signal = null);

/// <summary>Reglas por red con los límites del catálogo.</summary>
public static class WarningRules
{
    public static List<CircuitWarning> Check(IReadOnlyList<ComponentPlacement> components)
    {
        var result = new List<CircuitWarning>();
        int nets = 0;
        foreach (var c in components) foreach (var p in c.Pins) if (p.Net is int n) nets = Math.Max(nets, n + 1);
        // zero: redes unidas por cables y conductores de ~0 Ω; resistive: además por resistencias (para polaridad).
        var zero = new UnionFind(nets);
        var resistive = new UnionFind(nets);
        foreach (var c in components)
        {
            bool conducts = c.Definition.Electrical.Model is ElectricalModel.Wire or ElectricalModel.Fuse or ElectricalModel.Inductor
                || (c.Definition.Electrical.Model == ElectricalModel.Switch && c.SwitchClosed);
            bool resists = c.Definition.Electrical.Model is ElectricalModel.Resistor or ElectricalModel.Potentiometer;
            foreach (var bond in c.Definition.Bonds ?? [])
            {
                int? bonded = null;
                foreach (var name in bond)
                {
                    if (c.Pins.FirstOrDefault(p => p.Pin == name)?.Net is not int n) continue;
                    if (bonded is int b) { zero.Union(b, n); resistive.Union(b, n); }
                    else bonded = n;
                }
            }
            if (!conducts && !resists) continue;
            int? first = null;
            foreach (var p in c.Pins)
            {
                if (p.Net is not int n) continue;
                if (first is int f) { resistive.Union(f, n); if (conducts) zero.Union(f, n); }
                else first = n;
            }
        }

        // Qué PowerOut emiten de verdad (D-003): los de Supply siempre; los demás solo si no tienen PowerIn o alguno ya está alimentado. Punto fijo: cada emisor puede alimentar al siguiente (buck → ESP32) y cada uno emite una vez, así que termina.
        var emitting = new bool[components.Count];
        var poweredRoots = new HashSet<int>();
        for (var i = 0; i < components.Count; i++)
        {
            if (components[i].Definition.Electrical.Model != ElectricalModel.Supply) continue;
            emitting[i] = true;
            foreach (var (spec, pin) in Specs(components[i]))
                if (spec.Role == PinRole.PowerOut && pin.Net is int n) poweredRoots.Add(zero.Find(n));
        }
        for (var changed = true; changed;)
        {
            changed = false;
            for (var i = 0; i < components.Count; i++)
            {
                if (emitting[i]) continue;
                var outs = Specs(components[i]).Where(x => x.Spec.Role == PinRole.PowerOut && x.Spec.NominalVoltage is not null).ToList();
                if (outs.Count == 0) continue;
                var ins = Specs(components[i]).Where(x => x.Spec.Role == PinRole.PowerIn).ToList();
                if (ins.Count > 0 && !ins.Any(x => x.Pin.Net is int n && poweredRoots.Contains(zero.Find(n)))) continue;
                emitting[i] = true;
                changed = true;
                foreach (var o in outs) if (o.Pin.Net is int n) poweredRoots.Add(zero.Find(n));
            }
        }

        var supplyZ = new Dictionary<int, double>();
        var supplyR = new HashSet<int>();
        var groundZ = new HashSet<int>();
        var groundR = new HashSet<int>();
        var driving = new Dictionary<int, (double Volts, string Id, string Pin)>();
        for (var i = 0; i < components.Count; i++)
        {
            var c = components[i];
            foreach (var (spec, pin) in Specs(c))
            {
                if (pin.Net is not int n) continue;
                if (spec.Role == PinRole.PowerOut)
                {
                    // Solo cuenta lo que emite: un PowerOut sin alimentación no impone tensión (A7).
                    double? v = ElectricalValues.OutputVolts(c.Definition, spec, c.Value, c.Signal);
                    if (!emitting[i] || v is not double volts) continue;
                    int r = zero.Find(n);
                    supplyZ[r] = Math.Max(volts, supplyZ.GetValueOrDefault(r));
                    supplyR.Add(resistive.Find(n));
                    if (driving.TryGetValue(r, out var other) && Math.Abs(other.Volts - volts) > 0.1)
                        result.Add(new("FUENTES_ENFRENTADAS", c.Id, $"La salida {pin.Pin} de {c.Id} saca {volts:0.#} V y {other.Pin} de {other.Id} saca {other.Volts:0.#} V en la misma red", Severity.Error));
                    else driving[r] = (volts, c.Id, pin.Pin);
                }
                else if (spec.Role == PinRole.Ground) { groundZ.Add(zero.Find(n)); groundR.Add(resistive.Find(n)); }
            }
        }

        var outputs = new Dictionary<int, (string Id, string Pin)>();
        int? firstGround = null;
        string firstGroundId = "";
        foreach (var c in components)
        {
            if (c.Definition.Package == Package.Dip && !c.DipCrossesChannel)
                result.Add(new("DIP_CANAL", c.Id, $"{c.Id} no cruza el canal central: sus pines enfrentados quedan en corto", Severity.Error));
            if (c.Value is double value && value <= 0 && c.Definition.Electrical.Model is ElectricalModel.Resistor or ElectricalModel.Capacitor or ElectricalModel.Inductor or ElectricalModel.Potentiometer or ElectricalModel.Led)
                result.Add(new("VALOR_NO_VALIDO", c.Id, $"El valor de {c.Id} tiene que ser mayor que 0: se simula con el mínimo", Severity.Warning));
            if (c.Definition.Electrical.Model == ElectricalModel.Supply && !c.Definition.Pins.Any(p => p.Role == PinRole.Ground))
                result.Add(new("FUENTE_SIN_GND", c.Id, $"La fuente {c.Id} no tiene pin de masa: sus salidas no tienen referencia y no se simulan", Severity.Error));
            // Dos patas de la misma pieza en la misma red la dejan puentada (los enlaces internos del catálogo, los pines repetidos de los módulos y los conductores, que unen sus pines a propósito, no cuentan).
            if (c.Definition.Electrical.Model is not (ElectricalModel.Module or ElectricalModel.Microcontroller or ElectricalModel.None or ElectricalModel.Supply
                or ElectricalModel.Wire or ElectricalModel.Fuse or ElectricalModel.Inductor or ElectricalModel.Switch))
            {
                var index = new Dictionary<string, int>();
                for (var i = 0; i < c.Pins.Count; i++) index.TryAdd(c.Pins[i].Pin, i);
                var bonded = new UnionFind(c.Pins.Count);
                foreach (var bond in c.Definition.Bonds ?? [])
                {
                    int? first = null;
                    foreach (var name in bond)
                        if (index.TryGetValue(name, out var i)) { if (first is int f) bonded.Union(f, i); else first = i; }
                }
                var byNet = new Dictionary<int, List<string>>();
                foreach (var p in c.Pins)
                    if (p.Net is int n && index.ContainsKey(p.Pin)) { var r = zero.Find(n); (byNet.TryGetValue(r, out var l) ? l : byNet[r] = []).Add(p.Pin); }
                foreach (var (_, pins) in byNet)
                    if (pins.Count > 1 && !pins.Skip(1).All(p => bonded.Same(index[pins[0]], index[p])) && !DiodeConnected(c.Definition, pins))
                        result.Add(new("PIEZA_PUENTEADA", c.Id, $"Las patas {string.Join(" y ", pins)} de {c.Id} quedan en la misma red: la pieza está puentada y no hace nada", Severity.Warning));
            }
            foreach (var p in c.Pins)
            {
                if (!p.Seated) result.Add(new("PIN_A_MEDIAS", c.Id, $"El pin {p.Pin} de {c.Id} no está metido en un hueco", Severity.Warning));
            }
            PinPlacement? power = null, ground = null, positive = null, negative = null;
            var anodes = new List<PinPlacement>();
            var cathodes = new List<PinPlacement>();
            foreach (var (spec, pin) in Specs(c))
            {
                switch (spec.Role)
                {
                    case PinRole.PowerOut: power ??= pin; break;
                    case PinRole.Ground: ground ??= pin; break;
                    case PinRole.Anode: anodes.Add(pin); break;
                    case PinRole.Cathode: cathodes.Add(pin); break;
                    case PinRole.Positive: positive = pin; break;
                    case PinRole.Negative: negative = pin; break;
                    case PinRole.Output:
                        if (pin.Net is int on)
                        {
                            int r = zero.Find(on);
                            if (outputs.TryGetValue(r, out var other))
                                result.Add(new("SALIDA_CONTRA_SALIDA", c.Id, $"La salida {pin.Pin} de {c.Id} está unida a la salida {other.Pin} de {other.Id}", Severity.Error));
                            else outputs[r] = (c.Id, pin.Pin);
                        }
                        break;
                    default: break;
                }
                if (spec.MaxVoltage is double max && pin.Net is int pn && supplyZ.TryGetValue(zero.Find(pn), out double supplied) && supplied > max + 0.1)
                    result.Add(new("SOBRETENSION_PIN", c.Id, $"El pin {pin.Pin} de {c.Id} admite {max:0.#} V y recibe {supplied:0.#} V", Severity.Error));
            }
            if (power?.Net is int pw && ground?.Net is int gn && zero.Same(pw, gn))
                result.Add(new("CORTO", c.Id, $"Cortocircuito entre {power.Pin} y {ground.Pin} de {c.Id}", Severity.Error));
            if (ground?.Net is int g)
            {
                int r = zero.Find(g);
                if (firstGround is int fg) { if (fg != r) result.Add(new("SIN_GND_COMUN", c.Id, $"La masa de {c.Id} no está unida a la de {firstGroundId}", Severity.Warning)); }
                else { firstGround = r; firstGroundId = c.Id; }
            }
            // Las reglas del LED miran los papeles Anode/Cathode, así un Module con esos pines (el LED RGB) también las cumple (M10).
            var ledWarnings = new HashSet<(string Code, string Pin)>();
            if (c.Definition.Electrical.Model is ElectricalModel.Led or ElectricalModel.Module)
            foreach (var anode in anodes)
            foreach (var cathode in cathodes)
            {
                if (anode.Net is not int an || cathode.Net is not int cn) continue;
                var channel = cathodes.Count > 1 ? cathode : anode;
                // El pin solo se nombra en las piezas de varios canales: en un LED suelto sobra.
                string who = anodes.Count + cathodes.Count > 2 ? $"{c.Id}, pin {channel.Pin}," : c.Id;
                if (supplyZ.ContainsKey(zero.Find(an)) && groundZ.Contains(zero.Find(cn)) && ledWarnings.Add(("LED_SIN_RESISTENCIA", channel.Pin)))
                    result.Add(new("LED_SIN_RESISTENCIA", c.Id, $"{who} va directo a la alimentación sin resistencia: se quema", Severity.Error, channel.Pin));
                else if (groundR.Contains(resistive.Find(an)) && supplyR.Contains(resistive.Find(cn)) && !supplyR.Contains(resistive.Find(an)) && ledWarnings.Add(("LED_INVERTIDO", channel.Pin)))
                    result.Add(new("LED_INVERTIDO", c.Id, $"{who} está al revés: el ánodo va a GND y el cátodo a la alimentación", Severity.Warning, channel.Pin));
            }
            if (c.Definition.Electrical.Model == ElectricalModel.Capacitor && c.Definition.Electrical.Polarized && positive?.Net is int pp && negative?.Net is int nn
                && groundR.Contains(resistive.Find(pp)) && supplyR.Contains(resistive.Find(nn)) && !supplyR.Contains(resistive.Find(pp)))
                result.Add(new("ELECTROLITICO_INVERTIDO", c.Id, $"{c.Id} está al revés: el positivo va a GND y el negativo a la alimentación", Severity.Error));
        }
        return result;
    }

    /// <summary>Base con colector (BJT) o puerta con drenador (MOSFET) en la misma red es un transistor conectado como diodo (espejos de corriente, cargas activas): un montaje legítimo, no una pieza puentada.</summary>
    private static bool DiodeConnected(ComponentDefinition definition, List<string> pins) =>
        pins.Count == 2 && (definition.Electrical.Model == ElectricalModel.Bjt ? pins.Contains("B") && pins.Contains("C")
            : definition.Electrical.Model == ElectricalModel.Mosfet && pins.Contains("G") && pins.Contains("D"));

    private static IEnumerable<(PinDefinition Spec, PinPlacement Pin)> Specs(ComponentPlacement c)
    {
        foreach (var pin in c.Pins)
        {
            foreach (var spec in c.Definition.Pins)
            {
                if (spec.Matches(pin.Pin)) { yield return (spec, pin); break; }
            }
        }
    }

    private sealed class UnionFind(int n)
    {
        private readonly int[] _parent = Enumerable.Range(0, n).ToArray();

        public int Find(int i)
        {
            while (_parent[i] != i) { _parent[i] = _parent[_parent[i]]; i = _parent[i]; }
            return i;
        }

        public void Union(int a, int b) => _parent[Find(a)] = Find(b);
        public bool Same(int a, int b) => Find(a) == Find(b);
    }
}
