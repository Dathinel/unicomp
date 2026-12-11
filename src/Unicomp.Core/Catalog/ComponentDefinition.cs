// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using System.Text.Json.Serialization;
using Unicomp.Core.Geometry;

namespace Unicomp.Core.Catalog;

public enum PinKind { Male, Female, Leg, Terminal, Jst, Pad, Wire, Usb, Jack }

/// <summary>Papel eléctrico de un pin, para las reglas de avisos y para enchufar la alimentación en el simulador.</summary>
public enum PinRole { Passive, Anode, Cathode, Positive, Negative, PowerOut, PowerIn, Ground, Input, Output, Bidirectional }

/// <summary>Modelo eléctrico con que el simulador y los avisos tratan un componente; None = sin modelo eléctrico (solo se dibuja).</summary>
public enum ElectricalModel
{
    None, Wire, Resistor, Capacitor, Inductor, Supply, Diode, Led, Bjt, Mosfet, Switch, Potentiometer, Relay, Motor, Fuse, Microcontroller, Module,
}

/// <summary>OpAmp: un triángulo por canal (operacional o comparador doble en DIP-8). Thermistor y Ldr: resistencia con su marca. Potentiometer: resistencia con cursor (el segundo pin). Connector: tira de pines numerados.</summary>
public enum SymbolKind { Resistor, Capacitor, Led, Diode, Switch, Source, Ic, Module, OpAmp, Thermistor, Ldr, Potentiometer, Connector }

public enum Package { Other, Dip }

/// <summary>Pin con su posición en metros y su dirección de salida, ya en y arriba. MaxVoltage para entradas (3,3 V), NominalVoltage para salidas de alimentación (5 V). Internal: pin de un submódulo enchufado, no se cablea desde fuera. MaxCurrent: lo que puede dar una salida de alimentación (A). Adc: entrada analógica de un micro.</summary>
public sealed record PinDefinition(
    string Name,
    PinKind Kind,
    Vector3 Position,
    Vector3 Direction,
    IReadOnlyList<string>? Aliases = null,
    PinRole Role = PinRole.Passive,
    double? MaxVoltage = null,
    double? NominalVoltage = null,
    bool Internal = false,
    double? MaxCurrent = null,
    bool Adc = false)
{
    public bool Matches(string name) => Name == name || (Aliases?.Contains(name) ?? false);
}

/// <summary>Hueco que ocupa cada pin respecto al de anclaje (el primero), en pasos de protoboard.</summary>
public sealed record FootprintPin(string Pin, int ColumnOffset, int RowOffset);

public sealed record Footprint(float PitchMeters, IReadOnlyList<FootprintPin> Pins);

public sealed record ChangeoverSpec(string Common, string First, string Second);

/// <summary>Valor y límites para la simulación y los avisos: Value en ohmios, faradios, henrios, voltios (fuente, Vf del LED, umbral del MOSFET, tensión de salida del buck) o beta (BJT) según el modelo.</summary>
/// <summary>Pnp: BJT PNP o MOSFET de canal P (su hermano N va con false). Zener: diodo con clamp en inversa a su tensión (MaxVoltage o Value). Polarized: electrolítico/tántalo.
/// Behavior: en un Module, el comportamiento con que lo simula <c>ModuleBehaviors</c> (rgb-led, ldo, hbridge…); null = caja negra (solo «alimentado»).</summary>
public sealed record ElectricalSpec(ElectricalModel Model, double Value = 0, double MaxVoltage = 0, double MaxCurrent = 0, bool Polarized = false, bool Pnp = false, bool Zener = false, string? Behavior = null)
{
    public ChangeoverSpec? Changeover { get; init; }
    /// <summary>Parámetros numéricos del modelo de esta pieza (vos, dropHi, r25, b…): lo que distingue un LM358 de un MCP6002 sale de aquí, no de constantes del código. Los nombres los define cada modelo (docs/modelos.md).</summary>
    public IReadOnlyDictionary<string, double>? Params { get; init; }
    /// <summary>La pieza mide una magnitud física que se cambia simulando (temperatura, luz, viento); null = no es un sensor.</summary>
    public SensorSpec? Sensor { get; init; }
    /// <summary>La tarjeta de la placa (§2.7, F2.9) si la pieza es una placa con micro; null en el resto.</summary>
    public McuCard? Mcu { get; init; }
    /// <summary>La lente y el sensor de una webcam (F6); null en el resto.</summary>
    public CameraCard? Camera { get; init; }

    public double Param(string name, double fallback) => Params is not null && Params.TryGetValue(name, out double v) ? v : fallback;
}

/// <summary>Magnitud de un sensor para rotularla sin conocer la pieza: «Temperatura 25 °C», «Luz 300 lx», «Viento 20 km/h».</summary>
public sealed record SensorQuantity(string Name, string Unit, double Min, double Max, double Default)
{
    public string Label(double value) => $"{Name} {value.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture).Replace('.', ',')} {Unit}";
}

/// <summary>Kind: ley que une la magnitud con el modelo eléctrico (ntc, ldr, hall, ambient). La primera magnitud es la del estímulo (<c>ComponentInstance.Stimulus</c>); las demás solo se enseñan.</summary>
public sealed record SensorSpec(string Kind, IReadOnlyList<SensorQuantity> Quantities)
{
    /// <summary>La magnitud del estímulo; un sensor mal escrito (sin magnitudes) queda con una vacía en vez de romper.</summary>
    [JsonIgnore]
    public SensorQuantity Quantity => Quantities.Count > 0 ? Quantities[0] : new SensorQuantity("", "", 0, 0, 0);
}

/// <summary>Ic: n pines sin rótulo; Module: pines rotulados (PinLabels o los nombres de los pines).</summary>
public sealed record SymbolDefinition(SymbolKind Kind, IReadOnlyList<string>? PinLabels = null);

/// <summary>Empty del modelo (ancla de tornillo o pivote que gira), en metros y y arriba.</summary>
public sealed record NamedPoint(string Name, Vector3 Position);

/// <summary>Commercial: tornillo, rodamiento… (comerciales.json); Stock: perfil o lámina; Fabricated: pieza de biblioteca con proceso fijo; Body: cuerpo de una pieza electrónica.</summary>
public enum MechanicalKind { Commercial, Stock, Fabricated, Body }

/// <summary>Bloque <c>mechanical</c> de catalogo.json v3 (diseno-mecanica.md §2.1): masa en g con su fuente, y en las piezas mecánicas su familia, norma y material.</summary>
public sealed record MechanicalSpec(MechanicalKind Kind, double? MassGrams = null)
{
    public string? MassSource { get; init; }
    public string? Family { get; init; }
    public string? Standard { get; init; }
    public string? Designation { get; init; }
    public string? MaterialId { get; init; }
    /// <summary>Id en comerciales.json de una pieza comercial de la biblioteca 3D («608-2Z», «KFL08», «M3x30-HH»).</summary>
    public string? CommercialId { get; init; }
    /// <summary>Cómo se hace una Fabricated de la biblioteca («Fdm», «Laser»…), como <c>Mechanics.Process</c>.</summary>
    public string? Process { get; init; }
}

/// <summary>Entrada del catálogo (catalogo.json, formato en docs/biblioteca.md): geometría del GLB más el modelo eléctrico.</summary>
public sealed record ComponentDefinition(
    string Id,
    string Name,
    string Category,
    string ReferencePrefix,
    IReadOnlyList<PinDefinition> Pins,
    ElectricalSpec Electrical,
    SymbolDefinition Symbol,
    Footprint? Footprint = null)
{
    /// <summary>Ruta del GLB relativa a la carpeta del catálogo.</summary>
    public string? File { get; init; }
    /// <summary>Huella del GLB validado; permite recuperar su geometría sin sustituir una versión guardada.</summary>
    public string? ModelSha256 { get; init; }
    public string? Description { get; init; }
    /// <summary>Otros nombres con los que se busca en el catálogo («infrarrojo» para el FC-51); de <c>build/electrico.json</c>.</summary>
    public IReadOnlyList<string>? Aliases { get; init; }
    /// <summary>Medidas sin hoja de datos.</summary>
    public bool Inferred { get; init; }
    /// <summary>Caja envolvente y su esquina mínima en mm, marco de Blender (z arriba).</summary>
    public IReadOnlyList<float>? SizeMm { get; init; }
    public IReadOnlyList<float>? MinMm { get; init; }
    /// <summary>Caja envolvente en metros y glTF (y arriba): Blender (x, y, z) -> (x, z, -y).</summary>
    [JsonIgnore]
    public Aabb? Bounds =>
        SizeMm is { Count: 3 } s && MinMm is { Count: 3 } m
            ? new Aabb(new Vector3(m[0], m[2], -(m[1] + s[1])) * 0.001f, new Vector3(m[0] + s[0], m[2] + s[2], -m[1]) * 0.001f)
            : null;
    /// <summary>Plano de asiento (lo que descansa sobre la placa) en el marco del modelo: la prop `asiento_mm` de Blender es lo que entra la punta más baja para dejarlo en la superficie; sin ella, el origen (base del cuerpo en la biblioteca).</summary>
    [JsonIgnore]
    public float SeatY =>
        Properties is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty("asiento_mm", out var mm) && mm is { ValueKind: JsonValueKind.Number } && Bounds is { } b
            ? b.Min.Y + mm.GetSingle() * 0.001f
            : 0;
    public IReadOnlyList<NamedPoint>? Anchors { get; init; }
    public IReadOnlyList<NamedPoint>? Pivots { get; init; }
    /// <summary>Props sueltas de la colección de Blender (la protoboard trae su rejilla).</summary>
    public JsonElement? Properties { get; init; }
    /// <summary>Grupos de pines unidos por dentro (las dos patas de cada lado de un pulsador).</summary>
    public IReadOnlyList<IReadOnlyList<string>>? Bonds { get; init; }
    public Package Package { get; init; }
    public long Bytes { get; init; }
    /// <summary>Masa y datos mecánicos (catálogo v3); null en un catálogo v1 o v2.</summary>
    public MechanicalSpec? Mechanical { get; init; }
    public IReadOnlyList<ComponentPort>? Ports { get; init; }
    public IReadOnlyList<MountingHole>? MountingHoles { get; init; }
    public IReadOnlyList<ComponentKeepout>? Keepouts { get; init; }
    public ComponentSource? Source { get; init; }

    /// <summary>Densidad con que se estima la masa de una pieza sin pesar (g/cm³, diseno-mecanica.md §2.1).</summary>
    public const double EstimatedDensity = 1.5;

    /// <summary>La masa del catálogo en g o, si falta, la de su caja envolvente a <see cref="EstimatedDensity"/> (Estimated = true: hay que avisar).</summary>
    public (double Grams, bool Estimated) Mass() =>
        Mechanical?.MassGrams is { } grams ? (grams, false)
        : (SizeMm is { Count: 3 } s ? s[0] * s[1] * s[2] * 1e-3 * EstimatedDensity : 0, true);

    public PinDefinition Pin(string name) =>
        Pins.FirstOrDefault(p => p.Matches(name))
        ?? throw new KeyNotFoundException($"El componente {Id} no tiene el pin {name}.");

    /// <summary>Se cierra solo mientras dura el clic (pulsador); los demás interruptores alternan.</summary>
    // shortcut: el catálogo no distingue pulsador de interruptor; lo dice el nombre. Si entra un campo en electrico.json, leerlo aquí.
    [JsonIgnore]
    public bool IsMomentary => Electrical.Model == ElectricalModel.Switch && (Has("pulsador") || Has("button") || Has("tact"));

    /// <summary>Módulo de dos pines con consumo conocido (zumbador, bombillo): se simula como carga resistiva MaxVoltage/MaxCurrent.</summary>
    [JsonIgnore]
    public bool IsTwoPinLoad => Electrical.Model == ElectricalModel.Module && Pins.Count == 2 && Electrical.MaxVoltage > 0 && Electrical.MaxCurrent > 0;

    /// <summary>Carga de dos pines que suena: anillos en el 3D y pitido opcional (C3).</summary>
    [JsonIgnore]
    public bool IsBuzzer => IsTwoPinLoad && (Has("buzzer") || Has("zumbador"));

    /// <summary>Tiene un cursor que se gira simulando: un potenciómetro o un módulo con trimmer (el KY-024 lo declara con el parámetro <c>trimmer</c>).</summary>
    [JsonIgnore]
    public bool HasCursor => Electrical.Model == ElectricalModel.Potentiometer || (Electrical.Params?.ContainsKey("trimmer") ?? false);

    /// <summary>Lo que mueve el cursor cada muesca de la rueda: 5 % un potenciómetro, 0,5 % el trimmer multivuelta de un módulo
    /// (en el KY-024 a 3,3 V el umbral útil cabe en unos 0,37 V: con el 5 % solo quedaban dos posiciones).</summary>
    [JsonIgnore]
    public double TurnStep => Electrical.Model == ElectricalModel.Potentiometer ? 0.05 : 0.005;

    /// <summary>Cursor de fábrica (0..1): al medio, o el <c>position</c> con que el catálogo deja ajustado el trimmer.</summary>
    [JsonIgnore]
    public double DefaultPosition => Electrical.Param("position", 0.5);

    /// <summary>Se maneja con el ratón simulando: pulsador o interruptor (clic), potenciómetro o trimmer (rueda) y sensor (la rueda cambia su estímulo).</summary>
    [JsonIgnore]
    public bool IsInteractive => Electrical.Model == ElectricalModel.Switch || HasCursor || Electrical.Sensor is not null;

    /// <summary>Familia de resistencias fijas de la biblioteca; LDR y NTC comparten el modelo Resistor, pero no son intercambiables.</summary>
    [JsonIgnore]
    public bool IsFixedResistor => Electrical.Model == ElectricalModel.Resistor && Id.StartsWith("resistencia_", StringComparison.OrdinalIgnoreCase);

    private bool Has(string word) => Id.Contains(word, StringComparison.OrdinalIgnoreCase) || Name.Contains(word, StringComparison.OrdinalIgnoreCase);
}

public sealed record ComponentCatalog(int Version, IReadOnlyList<ComponentDefinition> Components)
{
    public string? Generated { get; init; }
    public string? Origin { get; init; }

    public ComponentDefinition Get(string id) =>
        Components.FirstOrDefault(c => c.Id == id) ?? throw new KeyNotFoundException($"El catálogo no tiene el componente {id}.");

    /// <summary>La entrada con ese id, o null (como <see cref="Get"/> pero sin lanzar).</summary>
    public ComponentDefinition? Find(string id) => Components.FirstOrDefault(c => c.Id == id);

    /// <summary>El valor de fábrica es ese, a una millonésima (lo que deja el parser de «4k7»).</summary>
    public static bool HasValue(ComponentDefinition definition, double value)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return Math.Abs(definition.Electrical.Value - value) <= Math.Abs(value) * 1e-6;
    }

    /// <summary>Las piezas de la misma familia, encapsulado, modelo eléctrico y nombres de pin; like incluida, en el orden del catálogo. Un sensor resistivo solo admite su propia definición.</summary>
    public IEnumerable<ComponentDefinition> Compatible(ComponentDefinition like)
    {
        ArgumentNullException.ThrowIfNull(like);
        var pins = like.Pins.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        return Components.Where(c => c.ReferencePrefix == like.ReferencePrefix && c.Electrical.Model == like.Electrical.Model
            && c.Package == like.Package && c.Electrical.Polarized == like.Electrical.Polarized && c.Electrical.Pnp == like.Electrical.Pnp
            && c.Electrical.Zener == like.Electrical.Zener && c.Electrical.Behavior == like.Electrical.Behavior
            && (like.Electrical.Model != ElectricalModel.Resistor || (like.IsFixedResistor && c.IsFixedResistor) || c.Id == like.Id)
            && pins.SetEquals(c.Pins.Select(p => p.Name)));
    }

    /// <summary>La pieza compatible con like modelada con ese valor exacto: like si ya lo tiene; si no, la primera del catálogo, antes las de la misma huella (330 horizontal → 1k horizontal, no vertical); null si no hay.</summary>
    public ComponentDefinition? FindByValue(ComponentDefinition like, double value)
    {
        ArgumentNullException.ThrowIfNull(like);
        if (HasValue(like, value)) return like;
        IReadOnlyList<FootprintPin> footprint = like.Footprint?.Pins ?? [];
        return Compatible(like)
            .Where(c => HasValue(c, value))
            .OrderBy(c => (c.Footprint?.Pins ?? []).SequenceEqual(footprint) ? 0 : 1)
            .FirstOrDefault();
    }
}
