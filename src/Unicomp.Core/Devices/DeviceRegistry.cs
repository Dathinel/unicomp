// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;

namespace Unicomp.Core.Devices;

/// <summary>Lo que recibe una fábrica para crear el modelo de una pieza del montaje.</summary>
public sealed record DeviceCreate(string Component, ComponentDefinition Definition, ComponentInstance Instance);

/// <summary>
/// Cómo se crea un modelo para una pieza del catálogo (<paramref name="DefinitionId"/>). <paramref name="Origin"/> dice de dónde
/// viene: <c>unicomp</c> para los de la app y el id del paquete para los instalados.
/// </summary>
public sealed record DeviceFactory(string Id, DeviceLevel Level, string DefinitionId, Func<DeviceCreate, IDeviceModel> Create, string Origin = DeviceRegistry.BuiltInOrigin);

/// <summary>
/// Qué modelos lleva cada pieza del catálogo. Los de la app son los propios en C# (<see cref="BuiltInDevices"/>) y los
/// descriptores que trae Unicomp; los paquetes <c>component</c> añaden los suyos con <see cref="Register"/>. Un modelo nuevo
/// entra sin tocar el banco ni los buses: basta con su fábrica.
/// </summary>
public static class DeviceRegistry
{
    public const string BuiltInOrigin = "unicomp";

    private static readonly Lock s_gate = new();
    private static IReadOnlyList<DeviceFactory> s_extra = [];
    private static readonly Lazy<IReadOnlyList<DeviceFactory>> s_builtIn = new(() =>
        [.. BuiltInDevices.All, .. DeviceDescriptors.BuiltIn.SelectMany(DescriptorFactories)]);

    public static IReadOnlyList<DeviceFactory> All
    {
        get
        {
            lock (s_gate) return [.. s_builtIn.Value, .. s_extra];
        }
    }

    /// <summary>Los modelos de una pieza, en orden estable (los de la app primero, después los de paquetes por orden de carga).</summary>
    public static IReadOnlyList<DeviceFactory> For(string definitionId)
    {
        IReadOnlyList<DeviceFactory> extra;
        lock (s_gate) extra = s_extra;
        return [.. s_builtIn.Value.Where(f => f.DefinitionId == definitionId), .. extra.Where(f => f.DefinitionId == definitionId)];
    }

    public static IReadOnlyList<DeviceFactory> For(ComponentDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return For(definition.Source?.Component ?? definition.Id);
    }

    /// <summary>Añade fábricas de un paquete; un id que ya existe para esa pieza se rechaza (no se pisan los oficiales).</summary>
    public static void Register(IEnumerable<DeviceFactory> factories)
    {
        ArgumentNullException.ThrowIfNull(factories);
        lock (s_gate)
        {
            var list = s_extra.ToList();
            foreach (var f in factories)
            {
                if (s_builtIn.Value.Concat(list).Any(x => x.Id == f.Id && x.DefinitionId == f.DefinitionId))
                    throw new InvalidDataException($"Ya hay un modelo «{f.Id}» para la pieza {f.DefinitionId}.");
                list.Add(f);
            }
            s_extra = list;
        }
    }

    /// <summary>Quita lo que añadió un paquete (al desinstalarlo o recargarlo).</summary>
    public static void Unregister(string origin)
    {
        lock (s_gate) s_extra = [.. s_extra.Where(f => f.Origin != origin)];
    }

    /// <summary>Una fábrica por cada pieza del catálogo donde va el descriptor.</summary>
    public static IEnumerable<DeviceFactory> DescriptorFactories(DeviceDescriptor descriptor) => DescriptorFactories(descriptor, BuiltInOrigin, null);

    internal static IEnumerable<DeviceFactory> DescriptorFactories(DeviceDescriptor descriptor, string origin, Func<DeviceCreate, DeviceCatalogBinding, IDeviceModel>? create)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        if (descriptor.Mode == "wasm" && create is null) throw new InvalidDataException($"«{descriptor.Id}» es de WebAssembly: se carga desde su paquete.");
        foreach (var binding in descriptor.Catalog)
        {
            var b = binding;
            yield return new DeviceFactory(descriptor.Id, descriptor.Mode == "wasm" ? DeviceLevel.Wasm : DeviceLevel.Descriptor, b.Id,
                create is null ? c => new DescriptorDevice(descriptor, b) : c => create(c, b), origin);
        }
    }
}

/// <summary>Los modelos propios en C# (nivel 1) que trae la app: una línea por pieza del catálogo.</summary>
public static class BuiltInDevices
{
    public static IReadOnlyList<DeviceFactory> All { get; } =
    [
        new("servo-sg90", DeviceLevel.CSharp, "Servo_SG90", c => new BuiltIn.Servo(BuiltIn.Servo.Sg90, c.Definition)),
        new("servo-mg996r", DeviceLevel.CSharp, "Servo_MG996R", c => new BuiltIn.Servo(BuiltIn.Servo.Mg996r, c.Definition)),
        new("pca9685", DeviceLevel.CSharp, "PCA9685", _ => new BuiltIn.Pca9685()),
        new("a4988", DeviceLevel.CSharp, "A4988", c => new BuiltIn.StepDriver(BuiltIn.StepDriver.A4988, c.Definition)),
        new("tmc2208", DeviceLevel.CSharp, "TMC2208", c => new BuiltIn.StepDriver(BuiltIn.StepDriver.Tmc2208, c.Definition)),
        new("uln2003-28byj48", DeviceLevel.CSharp, "ULN2003", _ => new BuiltIn.Uln2003Stepper()),
        new("lcd1602-i2c", DeviceLevel.CSharp, "LCD_1602_I2C", c => new BuiltIn.Lcd1602I2c(c.Definition)),
        new("lcd1602", DeviceLevel.CSharp, "LCD_1602_Azul", c => new BuiltIn.Lcd1602Parallel(c.Definition)),
        new("lcd1602", DeviceLevel.CSharp, "LCD_1602_Verde", c => new BuiltIn.Lcd1602Parallel(c.Definition)),
        new("ssd1306", DeviceLevel.CSharp, "OLED_0.96_SSD1306", _ => new BuiltIn.Ssd1306()),
        new("ds18b20", DeviceLevel.CSharp, "DS18B20", _ => new BuiltIn.Ds18b20()),
        new("ds18b20", DeviceLevel.CSharp, "DS18B20_sonda", _ => new BuiltIn.Ds18b20()),
        new("hc-sr04", DeviceLevel.CSharp, "HC-SR04", _ => new BuiltIn.HcSr04()),
        new("vl53l0x", DeviceLevel.CSharp, "VL53L0X_GY-VL53L0XV2", _ => new BuiltIn.Vl53l0x()),
        new("fc-51", DeviceLevel.CSharp, "FC-51", _ => new BuiltIn.Fc51()),
        new("tcrt5000", DeviceLevel.CSharp, "TCRT5000_modulo", _ => new BuiltIn.Tcrt5000()),
        new("h206", DeviceLevel.CSharp, "H206_encoder", _ => new BuiltIn.H206()),
        new("nrf24-e01", DeviceLevel.CSharp, "E01-ML01DP5", _ => new BuiltIn.Nrf24()),
        new("zumbador-activo", DeviceLevel.CSharp, "Buzzer_12mm", _ => new BuiltIn.Buzzer(true)),
        new("zumbador-pasivo", DeviceLevel.CSharp, "Buzzer_pasivo_9mm", _ => new BuiltIn.Buzzer(false)),
    ];
}
