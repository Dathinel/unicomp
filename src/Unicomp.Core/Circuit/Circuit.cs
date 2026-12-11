// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Nets;

namespace Unicomp.Core.Circuit;

/// <summary>Pin de un componente instanciado: referencia (R1) y nombre del pin.</summary>
public readonly record struct PinRef(string Component, string Pin)
{
    public override string ToString() => $"{Component}.{Pin}";
}

/// <summary>Closed: estado de un interruptor o pulsador (lo alterna la UI con un clic). Notes: las del alumno sobre esta pieza. LegSpan: separación de patas en huecos (B9); null, la de la huella del catálogo. Position: cursor del potenciómetro 0..1 (C3); null, al medio. Signal: en una fuente, la forma de su primera salida (generador de señales); null, continua de Value. Stimulus: valor de la magnitud de un sensor (°C, lx, km/h…) en la unidad de su <c>electrical.sensor</c>; null, el valor por defecto del catálogo. Firmware: en un micro, la carpeta del sketch de Arduino que corre emulado (F1.7), o <c>codigo/…</c> si va dentro del montaje (F2.4); null, el micro queda inerte. Fqbn: la placa de Arduino con que se compila (F2.4); null, la que corresponde a la pieza del catálogo.</summary>
public sealed record ComponentInstance(string Reference, string DefinitionId, double? Value = null, bool Closed = false, string? Notes = null, int? LegSpan = null, double? Position = null, SignalSpec? Signal = null, double? Stimulus = null, string? Firmware = null, string? Fqbn = null)
{
    /// <summary>Identificador inmutable (montaje.json v5, ronda E0): sobrevive a renombrar R1 y es lo que anclan comentarios, uniones y animaciones. Vacío (o null, si el JSON no lo trae) hasta que <see cref="Circuit.EnsureUids"/> lo rellena al leer o escribir.</summary>
    [System.Text.Json.Serialization.JsonPropertyOrder(-1)]
    public string Uid { get; init; } = "";
}

/// <summary>Los <c>Uid</c> de los componentes: aleatorios al colocar o pegar, y deterministas (de la referencia) al migrar un v4, para que un v4 abra igual cada vez.</summary>
public static class ComponentUid
{
    public static string New() => Guid.NewGuid().ToString("N");

    /// <summary>32 cifras hexadecimales del SHA-256 de la referencia; <paramref name="salt"/> desempata si dos coinciden.</summary>
    public static string FromReference(string reference, int salt = 0)
    {
        var text = salt == 0 ? "uid:" + reference : $"uid:{reference}#{salt.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)), 0, 16);
    }
}

/// <summary>Cable lógico pin a pin; en el 3D puede ser un puente por la protoboard.</summary>
public sealed record Wire(string Id, PinRef A, PinRef B, string? Color = null);

/// <summary>Fuente de verdad (D-001): componentes con sus pines, redes y cables lógicos.</summary>
public sealed class Circuit
{
    public string Name { get; set; } = "";
    public List<ComponentInstance> Components { get; init; } = [];
    public List<Wire> Wires { get; init; } = [];
    public int NextWireId { get; set; } = 1;

    /// <summary>Copia independiente: instancias y cables son inmutables, solo se copian las listas.</summary>
    public Circuit Copy() => new() { Name = Name, Components = [.. Components], Wires = [.. Wires], NextWireId = NextWireId };

    public ComponentInstance Component(string reference) =>
        Components.FirstOrDefault(c => c.Reference == reference) ?? throw new KeyNotFoundException($"No existe {reference}.");

    public string NewReference(string prefix)
    {
        var n = 1;
        while (Components.Any(c => c.Reference == prefix + n)) n++;
        return prefix + n;
    }

    public Wire Connect(PinRef a, PinRef b, string? color = null)
    {
        var wire = new Wire("w" + NextWireId++, a, b, color);
        Wires.Add(wire);
        return wire;
    }

    /// <summary>Quita el componente y sus cables.</summary>
    public void Remove(string reference)
    {
        Components.RemoveAll(c => c.Reference == reference);
        Wires.RemoveAll(w => w.A.Component == reference || w.B.Component == reference);
    }

    /// <summary>Redes por unión de cables; un pin sin cable no aparece.</summary>
    public IReadOnlyList<Net> Nets()
    {
        var uf = new UnionFind<PinRef>();
        foreach (var w in Wires) uf.Union(w.A, w.B);
        return uf.Groups().Select((g, i) => new Net(i + 1, g)).ToList();
    }

    public bool Connected(PinRef a, PinRef b) => Nets().Any(n => n.Pins.Contains(a) && n.Pins.Contains(b));

    /// <summary>Da <c>Uid</c> a los componentes que no lo tienen o lo repiten (un v4, un archivo editado a mano): el determinista de su referencia, desempatado si hace falta. Devuelve cuántos cambió.</summary>
    public int EnsureUids()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in Components) if (!string.IsNullOrEmpty(c.Uid)) seen.Add(c.Uid);
        var kept = new HashSet<string>(StringComparer.Ordinal);
        int changed = 0;
        for (int i = 0; i < Components.Count; i++)
        {
            var c = Components[i];
            if (!string.IsNullOrEmpty(c.Uid) && kept.Add(c.Uid)) continue;
            string uid = ComponentUid.FromReference(c.Reference);
            for (int salt = 1; seen.Contains(uid); salt++) uid = ComponentUid.FromReference(c.Reference, salt);
            seen.Add(uid);
            kept.Add(uid);
            Components[i] = c with { Uid = uid };
            changed++;
        }
        return changed;
    }

    /// <summary>El componente con ese <c>Uid</c>, o null.</summary>
    public ComponentInstance? ByUid(string uid) => Components.Find(c => c.Uid == uid);
}
