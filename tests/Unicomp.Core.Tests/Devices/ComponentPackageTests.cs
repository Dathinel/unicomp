// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using Unicomp.Core.Catalog;
using Unicomp.Core.Devices;
using Unicomp.Core.Devices.Packages;
using Unicomp.Core.Devices.Wasm;

namespace Unicomp.Core.Tests.Devices;

/// <summary>Paquetes <c>component</c> (§4.3) leídos de una carpeta local: formato de Rodaje, validación y registro.</summary>
public sealed class ComponentPackageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "unicomp-paquetes-" + Guid.NewGuid().ToString("N"));

    public ComponentPackageTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private const string Registers = """
        { "formatVersion": 1, "id": "chip-paquete", "name": "Chip de paquete", "bus": "i2c", "address": "0x50", "mode": "registers",
          "supply": { "min": 1.8, "max": 5.5 },
          "catalog": [ { "id": "Paquete_Sensor", "vdd": "VDD", "gnd": "GND", "sda": "SDA", "scl": "SCL" } ],
          "quantities": [],
          "registers": [ { "address": "0x00", "name": "id", "value": "66" } ] }
        """;

    private static string Manifest(string id = "sensores-de-prueba", string version = "1.0.0", string kind = "component", string apps = "\"unicomp\"", string items = "") => $$"""
        { "formatVersion": 1, "id": "{{id}}", "version": "{{version}}", "kind": "{{kind}}", "name": "Sensores de prueba",
          "author": "Unicomp", "license": "CC0-1.0", "apps": [ {{apps}} ],
          "items": [ { "id": "chip", "kind": "device", "name": "Chip", "file": "dispositivos/chip.device.json" },
                     { "id": "ficha", "kind": "part", "name": "Sensor", "file": "ficha.json" } {{items}} ] }
        """;

    private string Write(string folder, string manifest, string device = Registers)
    {
        string dir = Path.Combine(_root, folder);
        Directory.CreateDirectory(Path.Combine(dir, "dispositivos"));
        File.WriteAllText(Path.Combine(dir, "paquete.json"), manifest);
        File.WriteAllText(Path.Combine(dir, "dispositivos", "chip.device.json"), device);
        var part = EstacionMeteoTests.Catalog.Get("AHT20_BMP280") with { Id = "Paquete_Sensor", Name = "Sensor de paquete", File = null };
        File.WriteAllText(Path.Combine(dir, "ficha.json"), JsonSerializer.Serialize(part, CatalogJsonContext.Default.ComponentDefinition));
        return dir;
    }

    [Fact]
    public void Un_paquete_local_registra_su_dispositivo_y_su_pieza()
    {
        Write("sensores-de-prueba", Manifest(items: ", { \"id\": \"futuro\", \"kind\": \"holograma\", \"name\": \"Algo nuevo\" }"));
        var result = ComponentPackages.LoadFolder(_root);
        Assert.Empty(result.Errors);
        var package = Assert.Single(result.Packages);
        Assert.Equal("sensores-de-prueba", package.Id);
        Assert.Contains(result.Notes, n => n.Contains("no está firmado", StringComparison.Ordinal));
        Assert.Contains(result.Notes, n => n.Contains("holograma", StringComparison.Ordinal));
        var errors = new List<string>();
        try
        {
            var catalog = ComponentPackages.Install(EstacionMeteoTests.Catalog, result.Packages, errors);
            Assert.Empty(errors);
            Assert.Equal("Sensor de paquete", catalog.Get("Paquete_Sensor").Name);
            var factory = Assert.Single(DeviceRegistry.For("Paquete_Sensor"));
            Assert.Equal(("chip-paquete", DeviceLevel.Descriptor, "sensores-de-prueba"), (factory.Id, factory.Level, factory.Origin));
            // Reinstalar (al recargar) no duplica.
            ComponentPackages.Install(EstacionMeteoTests.Catalog, result.Packages, errors);
            Assert.Single(DeviceRegistry.For("Paquete_Sensor"));
        }
        finally
        {
            DeviceRegistry.Unregister("sensores-de-prueba");
        }
        Assert.Empty(DeviceRegistry.For("Paquete_Sensor"));
    }

    [WasmFact]
    public void Un_paquete_con_Wasm_carga_el_modulo_junto_al_descriptor()
    {
        string device = WasmDeviceTests.BusOnly("Paquete_Sensor").Replace("eco.wasm", "eco.wasm", StringComparison.Ordinal);
        string dir = Write("con-wasm", Manifest(id: "con-wasm"), device);
        File.WriteAllBytes(Path.Combine(dir, "dispositivos", "eco.wasm"), WasmDevice.FromWat(WasmDeviceTests.Eco));
        var package = ComponentPackage.Load(dir);
        var d = Assert.Single(package.Devices);
        Assert.NotNull(d.Wasm);
        var factory = Assert.Single(package.Factories());
        Assert.Equal(DeviceLevel.Wasm, factory.Level);
        var model = factory.Create(new DeviceCreate("U7", EstacionMeteoTests.Catalog.Get("AHT20_BMP280"), new Circuit.ComponentInstance("U7", "Paquete_Sensor")));
        model.Attach(new TestDeviceHost("U7"));
        Assert.Null(model.Fault);
        Assert.True(model.OnI2c(new I2cTransaction(I2cEventKind.Start, false, 0, 0)).Ack);

        File.Delete(Path.Combine(dir, "dispositivos", "eco.wasm"));
        var e = Assert.Throws<InvalidDataException>(() => ComponentPackage.Load(dir));
        Assert.Contains("eco.wasm", e.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("kind", "content", "solo instala paquetes «component»")]
    [InlineData("apps", "\"rodaje\"", "no es para Unicomp")]
    [InlineData("id", "Sensores", "no vale como id")]
    [InlineData("id", "nul", "no vale como id")]
    [InlineData("version", "1.0", "versión semántica")]
    public void Un_manifiesto_mal_hecho_se_rechaza_con_el_motivo(string field, string value, string reason)
    {
        string manifest = field switch
        {
            "kind" => Manifest(kind: value),
            "apps" => Manifest(apps: value),
            "id" => Manifest(id: value),
            _ => Manifest(version: value),
        };
        Write("malo", manifest);
        var result = ComponentPackages.LoadFolder(_root);
        Assert.Empty(result.Packages);
        Assert.Contains(reason, Assert.Single(result.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void Una_ruta_que_sale_del_paquete_se_rechaza()
    {
        Write("otro", Manifest(id: "otro"));
        string dir = Write("fuera", Manifest(id: "fuera").Replace("dispositivos/chip.device.json", "../otro/dispositivos/chip.device.json", StringComparison.Ordinal));
        Assert.True(File.Exists(Path.Combine(dir, "..", "otro", "dispositivos", "chip.device.json")));
        var e = Assert.Throws<InvalidDataException>(() => ComponentPackage.Load(dir));
        Assert.Contains("..", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Un_paquete_roto_no_impide_los_demas_y_gana_la_version_mayor()
    {
        Write("a", Manifest(version: "1.2.0"));
        Write("b", Manifest(version: "1.10.0"));
        Write("c", Manifest(id: "roto").Replace("\"license\": \"CC0-1.0\",", "", StringComparison.Ordinal));
        var result = ComponentPackages.LoadFolder(_root);
        Assert.Equal("1.10.0", Assert.Single(result.Packages).Manifest.Version);
        Assert.Contains("falta license", Assert.Single(result.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void Una_pieza_que_ya_esta_en_el_catalogo_no_se_pisa()
    {
        Write("pisa", Manifest(id: "pisa"), Registers.Replace("Paquete_Sensor", "AHT20_BMP280", StringComparison.Ordinal));
        File.WriteAllText(Path.Combine(_root, "pisa", "ficha.json"), JsonSerializer.Serialize(EstacionMeteoTests.Catalog.Get("AHT20_BMP280") with { File = null }, CatalogJsonContext.Default.ComponentDefinition));
        var package = ComponentPackage.Load(Path.Combine(_root, "pisa"));
        var errors = new List<string>();
        try
        {
            var catalog = ComponentPackages.Install(EstacionMeteoTests.Catalog, [package], errors);
            Assert.Equal(EstacionMeteoTests.Catalog.Components.Count, catalog.Components.Count);
            Assert.Contains(errors, e => e.Contains("ya está en el catálogo", StringComparison.Ordinal));
            // Su dispositivo sí entra en la pieza oficial, detrás de los de la app.
            Assert.Equal(["aht20", "bmp280", "chip-paquete"], DeviceRegistry.For("AHT20_BMP280").Select(f => f.Id));
        }
        finally
        {
            DeviceRegistry.Unregister("pisa");
        }
    }
}
