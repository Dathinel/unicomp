// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Unicomp.Core.Catalog;

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, RespectNullableAnnotations = true)]
[JsonSerializable(typeof(ComponentCatalog))]
public sealed partial class CatalogJsonContext : JsonSerializerContext;

/// <summary>Lee y escribe catalogo.json (el de dist\biblioteca lo genera build\exportar-biblioteca.py; formato en docs/biblioteca.md).</summary>
public static class CatalogJson
{
    public static string Write(ComponentCatalog catalog) => JsonSerializer.Serialize(catalog, CatalogJsonContext.Default.ComponentCatalog);

    public static ComponentCatalog Read(string json)
    {
        try
        {
            var catalog = JsonSerializer.Deserialize(json, CatalogJsonContext.Default.ComponentCatalog)
                ?? throw new JsonException("catalogo.json vacío.");
            Validate(catalog);
            return catalog;
        }
        catch (JsonException ex) { throw new JsonException("El catálogo contiene datos incompletos o no válidos: " + ex.Message, ex); }
    }

    public static void Validate(ComponentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (catalog.Version is < 1 or > 3 || catalog.Components is null) throw new JsonException("Versión o componentes del catálogo no válidos.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var component in catalog.Components)
        {
            if (component is null || string.IsNullOrWhiteSpace(component.Id) || !ids.Add(component.Id)
                || string.IsNullOrWhiteSpace(component.Name) || string.IsNullOrWhiteSpace(component.Category)
                || string.IsNullOrWhiteSpace(component.ReferencePrefix)
                || component.Pins is null || component.Electrical is null || component.Symbol is null)
                throw new JsonException("Definición de componente incompleta o repetida.");
            ValidateDetails(component);
            foreach (var pin in component.Pins)
                if (pin is null || string.IsNullOrWhiteSpace(pin.Name) || !Finite(pin.Position) || !Finite(pin.Direction)
                    || !Enum.IsDefined(pin.Kind) || !Enum.IsDefined(pin.Role) || !Finite(pin.MaxVoltage) || !Finite(pin.NominalVoltage)
                    || !Finite(pin.MaxCurrent) || pin.Aliases?.Any(string.IsNullOrWhiteSpace) == true)
                    throw new JsonException($"Pin no válido en {component.Id}.");
            // Una red puede tener varios puntos físicos con el mismo nombre (las masas de la placa GVS).
            var pins = component.Pins.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
            if (component.Footprint is { } footprint && (!float.IsFinite(footprint.PitchMeters) || footprint.PitchMeters <= 0
                || footprint.Pins is null || footprint.Pins.Any(p => p is null || !pins.Contains(p.Pin))
                || footprint.Pins.Select(p => p.Pin).Distinct(StringComparer.Ordinal).Count() != footprint.Pins.Count))
                throw new JsonException($"Huella no válida en {component.Id}.");
            if (component.Bonds?.Any(b => b is null || b.Count == 0 || b.Any(p => !component.Pins.Any(pin => pin.Matches(p)))) == true)
                throw new JsonException($"Unión de pines no válida en {component.Id}.");
            foreach (var port in component.Ports ?? [])
            {
                if (port is null || string.IsNullOrWhiteSpace(port.Name) || string.IsNullOrWhiteSpace(port.Kind) || string.IsNullOrWhiteSpace(port.Shape) || !Finite(port.Position)
                    || !Finite(port.Direction) || port.Direction.Length < .001 || !double.IsFinite(port.W) || port.W <= 0
                    || !double.IsFinite(port.H) || port.H <= 0 || !double.IsFinite(port.R) || port.R < 0
                    || port.PlugClearance is { } clearance && (clearance.Count != 2 || clearance.Any(v => !double.IsFinite(v) || v < 0)))
                    throw new JsonException($"Puerto no válido en {component.Id}.");
                if (port.Kind.StartsWith("usb-", StringComparison.Ordinal)
                    && !component.Pins.Any(p => p.Kind == PinKind.Usb && (p.Position - port.Position).Length < .00001f && (p.Direction - port.Direction).Length < .001f))
                    throw new JsonException($"El puerto {component.Id}/{port.Name} no coincide con su pin Usb.");
            }
            foreach (var hole in component.MountingHoles ?? [])
                if (hole is null || string.IsNullOrWhiteSpace(hole.Name) || !Finite(hole.Position) || !Finite(hole.Direction) || hole.Direction.Length < .001
                    || !double.IsFinite(hole.D) || hole.D <= 0 || !double.IsFinite(hole.PadD) || hole.PadD < hole.D)
                    throw new JsonException($"Fijación no válida en {component.Id}.");
            foreach (var zone in component.Keepouts ?? [])
                if (zone is null || string.IsNullOrWhiteSpace(zone.Name) || string.IsNullOrWhiteSpace(zone.Kind) || !Finite(zone.Box.Min) || !Finite(zone.Box.Max) || zone.Box.Min.X > zone.Box.Max.X
                    || zone.Box.Min.Y > zone.Box.Max.Y || zone.Box.Min.Z > zone.Box.Max.Z)
                    throw new JsonException($"Zona reservada no válida en {component.Id}.");
            if (component.Source is { } source && (!Rodaje.Packages.Identifiers.IsValid(source.Package)
                || !Rodaje.Packages.PackageVersion.TryParse(source.Version, out _) || string.IsNullOrWhiteSpace(source.License)
                || !Enum.IsDefined(source.Origin)))
                throw new JsonException("Versión de origen no válida.");
        }
    }

    private static bool Finite(Geometry.Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    private static bool Finite(double? value) => value is null || double.IsFinite(value.Value);
    private static bool Vector(IReadOnlyList<float>? value) => value is { Count: 3 } && value.All(float.IsFinite);

    private static void ValidateDetails(ComponentDefinition c)
    {
        if (!Enum.IsDefined(c.Package) || !Enum.IsDefined(c.Symbol.Kind) || !Enum.IsDefined(c.Electrical.Model)
            || c.SizeMm is not null && (!Vector(c.SizeMm) || c.SizeMm.Any(v => v < 0))
            || c.MinMm is not null && !Vector(c.MinMm) || c.Aliases?.Any(string.IsNullOrWhiteSpace) == true
            || c.Symbol.PinLabels?.Any(p => p is null) == true
            || c.Anchors?.Any(p => p is null || string.IsNullOrWhiteSpace(p.Name) || !Finite(p.Position)) == true
            || c.Pivots?.Any(p => p is null || string.IsNullOrWhiteSpace(p.Name) || !Finite(p.Position)) == true
            || c.ModelSha256 is { } hash && (hash.Length != 64 || hash.Any(ch => !char.IsAsciiHexDigit(ch))))
            throw new JsonException($"Dimensiones, nombres o tipo no válidos en {c.Id}.");
        var e = c.Electrical;
        if (e.Changeover is { } changeover && (e.Model != ElectricalModel.Switch
            || new[] { changeover.Common, changeover.First, changeover.Second }.Any(string.IsNullOrWhiteSpace)
            || new[] { changeover.Common, changeover.First, changeover.Second }.Select(name => c.Pins.FirstOrDefault(p => p is not null && p.Matches(name))?.Name).Distinct(StringComparer.Ordinal).Count() != 3))
            throw new JsonException($"Contactos de conmutador no válidos en {c.Id}.");
        if (!double.IsFinite(e.Value) || !double.IsFinite(e.MaxCurrent) || !double.IsFinite(e.MaxVoltage)
            || e.Params?.Any(p => string.IsNullOrWhiteSpace(p.Key) || !double.IsFinite(p.Value)) == true)
            throw new JsonException($"Parámetros eléctricos no válidos en {c.Id}.");
        int minimum = e.Model switch
        {
            ElectricalModel.Bjt or ElectricalModel.Mosfet or ElectricalModel.Potentiometer => 3,
            ElectricalModel.Resistor or ElectricalModel.Capacitor or ElectricalModel.Inductor or ElectricalModel.Supply
                or ElectricalModel.Diode or ElectricalModel.Led or ElectricalModel.Switch or ElectricalModel.Motor or ElectricalModel.Fuse => 2,
            _ => 0,
        };
        if (c.Pins.Count < minimum) throw new JsonException($"Faltan pines para el modelo eléctrico de {c.Id}.");
        string[] required = e.Model switch
        {
            ElectricalModel.Bjt => ["B", "C", "E"], ElectricalModel.Mosfet => ["G", "D", "S"],
            ElectricalModel.Switch when e.Changeover is { } contacts => [contacts.Common, contacts.First, contacts.Second],
            ElectricalModel.Relay when c.Pins.Any(p => p is { Role: PinRole.Ground }) => ["IN", "COM", "NO"],
            _ => [],
        };
        if (required.Any(name => !c.Pins.Any(p => p is not null && p.Matches(name))))
            throw new JsonException($"Faltan pines con nombre para el modelo eléctrico de {c.Id}.");
        if (e.Sensor is { } sensor && (string.IsNullOrWhiteSpace(sensor.Kind) || sensor.Quantities is null
            || sensor.Quantities.Any(q => q is null || q.Name is null || q.Unit is null || !double.IsFinite(q.Min)
                || !double.IsFinite(q.Max) || !double.IsFinite(q.Default) || q.Min > q.Max)))
            throw new JsonException($"Sensor no válido en {c.Id}.");
        if (e.Camera is { } camera && (!Vector(camera.Forward) || !Vector(camera.Up) || string.IsNullOrWhiteSpace(camera.Lens)
            || !double.IsFinite(camera.FocalMm) || camera.FocalMm <= 0 || !double.IsFinite(camera.SensorWidthMm) || camera.SensorWidthMm <= 0
            || !double.IsFinite(camera.SensorHeightMm) || camera.SensorHeightMm <= 0 || camera.Width is < 1 or > 8192
            || camera.Height is < 1 or > 8192 || !double.IsFinite(camera.Fps) || camera.Fps <= 0 || camera.JpegQuality is < 1 or > 100))
            throw new JsonException($"Cámara no válida en {c.Id}.");
        if (e.Mcu is { } mcu && (mcu.Board is null || mcu.Chip is null || mcu.Pins is null || mcu.NotEmulated is null
            || mcu.Pins.Any(p => p.Value is null || p.Value.Arduino?.Any(string.IsNullOrWhiteSpace) == true)
            || mcu.NotEmulated.Any(p => p is null)
            || mcu.Adc is { } adc && (adc.Units is null || adc.Atten is null
                || adc.Units.Any(u => u is null || u.Id is null || u.Pins is null || u.Pins.Any(string.IsNullOrWhiteSpace))
                || adc.Atten.Any(a => a is null || !double.IsFinite(a.Min) || !double.IsFinite(a.Max) || !double.IsFinite(a.Db)))))
            throw new JsonException($"Tarjeta de micro no válida en {c.Id}.");
        if (c.Mechanical is { } mechanical && (!Enum.IsDefined(mechanical.Kind) || !Finite(mechanical.MassGrams) || mechanical.MassGrams < 0))
            throw new JsonException($"Datos mecánicos no válidos en {c.Id}.");
    }

    public static ComponentCatalog ReadFile(string path) => Read(File.ReadAllText(path));
}
