// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using Unicomp.Core.Cosim;
using Unicomp.Core.Devices;
using Unicomp.Core.Devices.Wasm;

namespace Unicomp.Core.Tests.Devices;

/// <summary>
/// Nivel 3 (diseno-micros-fisica.md §4.3): un módulo WebAssembly con la ABI de dispositivo v1, aislado en su almacén de
/// Wasmtime con combustible. Un bucle sin fin se corta en milisegundos y deja el dispositivo en rojo, sin colgar nada.
/// </summary>
public class WasmDeviceTests
{
    internal const string Descriptor = """
        { "formatVersion": 1, "id": "eco", "name": "Eco", "bus": "i2c", "address": "0x40", "mode": "wasm", "wasm": "eco.wasm", "abi": 1,
          "supply": { "min": 1.8, "max": 5.5 },
          "catalog": [ { "id": "Prueba_Eco", "vdd": "VDD", "gnd": "GND", "sda": "SDA", "scl": "SCL", "pins": { "OUT": "INT" } } ],
          "quantities": [ { "name": "T", "label": "Temperatura", "unit": "°C", "min": -40, "max": 85, "default": 25 } ],
          "pins": [ { "name": "OUT", "role": "output" } ] }
        """;

    /// <summary>El mismo descriptor solo con alimentación y bus, para otra pieza del catálogo.</summary>
    internal static string BusOnly(string part) => $$"""
        { "formatVersion": 1, "id": "eco", "name": "Eco", "bus": "i2c", "address": "0x40", "mode": "wasm", "wasm": "eco.wasm", "abi": 1,
          "supply": { "min": 1.8, "max": 5.5 },
          "catalog": [ { "id": "{{part}}", "vdd": "VDD", "gnd": "GND", "sda": "SDA", "scl": "SCL" } ],
          "quantities": [] }
        """;

    /// <summary>Un periférico de 256 registros por I²C (puntero y autoincremento) que además usa la agenda, una salida y una magnitud.</summary>
    internal const string Eco = """
        (module
          (import "unicomp" "host_log" (func $log (param i32 i32)))
          (import "unicomp" "host_schedule" (func $schedule (param f64 i32)))
          (import "unicomp" "host_set_pin" (func $pin (param i32 i32)))
          (import "unicomp" "host_quantity" (func $quantity (param i32 i32) (result f64)))
          (import "unicomp" "host_visual" (func $visual (param i32 i32 f64)))
          (import "unicomp" "host_time" (func $time (result f64)))
          (memory (export "memory") 1)
          (data (i32.const 0) "hola")
          (data (i32.const 16) "T")
          (data (i32.const 32) "angle")
          (global $ptr (mut i32) (i32.const 0))
          (global $first (mut i32) (i32.const 0))
          (func (export "dev_init")
            (call $log (i32.const 0) (i32.const 4))
            (call $schedule (f64.add (call $time) (f64.const 0.001)) (i32.const 7)))
          (func (export "dev_timer") (param $tag i32) (param $t f64)
            (call $pin (i32.const 0) (i32.const 1))
            (call $visual (i32.const 32) (i32.const 5) (f64.mul (call $quantity (i32.const 16) (i32.const 1)) (f64.convert_i32_s (local.get $tag)))))
          (func (export "dev_i2c") (param $k i32) (param $d i32) (param $t f64) (result i32)
            (local $v i32)
            (if (i32.eq (local.get $k) (i32.const 0))
              (then (global.set $first (i32.eqz (local.get $d))) (return (i32.const 0))))
            (if (i32.eq (local.get $k) (i32.const 1))
              (then
                (if (global.get $first)
                  (then (global.set $ptr (local.get $d)) (global.set $first (i32.const 0)))
                  (else
                    (i32.store8 (i32.add (i32.const 256) (global.get $ptr)) (local.get $d))
                    (global.set $ptr (i32.and (i32.add (global.get $ptr) (i32.const 1)) (i32.const 255)))))
                (return (i32.const 0))))
            (if (i32.eq (local.get $k) (i32.const 2))
              (then
                (local.set $v (i32.load8_u (i32.add (i32.const 256) (global.get $ptr))))
                (global.set $ptr (i32.and (i32.add (global.get $ptr) (i32.const 1)) (i32.const 255)))
                (return (local.get $v))))
            (i32.const 0)))
        """;

    internal const string Bucle = """
        (module
          (func (export "dev_i2c") (param i32 i32 f64) (result i32)
            (loop $siempre (br $siempre))
            (i32.const 0)))
        """;

    internal static WasmDevice Create(string wat, TestDeviceHost? host = null)
    {
        var d = DeviceDescriptors.Parse(Descriptor);
        var device = new WasmDevice(d, d.Catalog[0], WasmDevice.FromWat(wat));
        device.Attach(host ?? new TestDeviceHost());
        return device;
    }

    private static I2cResponse I2c(IDeviceModel m, I2cEventKind kind, byte data = 0, bool read = false) => m.OnI2c(new I2cTransaction(kind, read, data, 0.5));

    [WasmFact]
    public void Un_modulo_de_registros_contesta_por_I2C_y_usa_al_anfitrion()
    {
        var host = new TestDeviceHost();
        host.Quantities["T"] = 21.5;
        IDeviceModel eco = Create(Eco, host);
        Assert.Null(eco.Fault);
        Assert.Equal(DeviceLevel.Wasm, eco.Info.Level);
        Assert.Equal(0x40, eco.Info.I2cAddress);
        Assert.Contains(eco.Info.Pins, p => p.Name == "OUT" && p.Role == DevicePinRole.Output && p.PartPin == "INT");
        Assert.Equal([("Wasm", "hola")], host.Logged);
        Assert.Equal([(0.001, 7)], host.Scheduled);

        // Escribe 0xAB y 0xCD desde el registro 0x10 y los lee de vuelta con autoincremento.
        Assert.True(I2c(eco, I2cEventKind.Start).Ack);
        foreach (byte b in new byte[] { 0x10, 0xAB, 0xCD }) Assert.True(I2c(eco, I2cEventKind.Write, b).Ack);
        I2c(eco, I2cEventKind.Stop);
        I2c(eco, I2cEventKind.Start);
        I2c(eco, I2cEventKind.Write, 0x10);
        I2c(eco, I2cEventKind.Start, read: true);
        Assert.Equal(0xAB, I2c(eco, I2cEventKind.Read).Data);
        Assert.Equal(0xCD, I2c(eco, I2cEventKind.Read).Data);

        eco.OnTimer(7, 0.001);
        Assert.Equal([("OUT", (bool?)true)], host.Pins);
        Assert.Equal(21.5 * 7, eco.Visual.Values["angle"]);
    }

    [WasmFact]
    public void Un_bucle_sin_fin_se_corta_por_combustible_y_deja_el_dispositivo_en_rojo()
    {
        var device = Create(Bucle);
        IDeviceModel model = device;
        var clock = Stopwatch.StartNew();
        var r = I2c(model, I2cEventKind.Start);
        clock.Stop();
        Assert.False(r.Ack);
        Assert.NotNull(model.Fault);
        Assert.Contains("sin combustible", model.Fault, StringComparison.Ordinal);
        Assert.Equal(WasmDevice.DefaultFuel, device.LastFuel);
        // Margen holgado: con el equipo cargado; sin combustible no acabaría nunca.
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"tardó {clock.Elapsed}");
        // En rojo ya no se llama al módulo: contesta NACK en el acto.
        clock.Restart();
        Assert.False(I2c(model, I2cEventKind.Start).Ack);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1));
        // Otro dispositivo del mismo módulo compilado sigue a lo suyo: cada uno tiene su almacén.
        IDeviceModel other = Create(Eco);
        Assert.True(I2c(other, I2cEventKind.Start).Ack);
        Assert.Null(other.Fault);
    }

    [WasmFact]
    public void El_anfitrion_no_lee_fuera_de_la_memoria_del_modulo()
    {
        IDeviceModel m = Create("""
            (module
              (import "unicomp" "host_log" (func $log (param i32 i32)))
              (memory (export "memory") 1)
              (func (export "dev_init") (call $log (i32.const 65530) (i32.const 100))))
            """);
        Assert.NotNull(m.Fault);
        Assert.Contains("fuera de la memoria", m.Fault, StringComparison.Ordinal);
    }

    [WasmFact]
    public void Sin_WASI_un_modulo_que_importa_archivos_no_se_instancia()
    {
        var e = Assert.Throws<InvalidDataException>(() => Create("""
            (module
              (import "wasi_snapshot_preview1" "fd_write" (func (param i32 i32 i32 i32) (result i32))))
            """));
        Assert.Contains("unicomp", e.Message, StringComparison.Ordinal);
    }

    [WasmFact]
    public void La_memoria_no_crece_de_16_MiB()
    {
        IDeviceModel m = Create("""
            (module
              (memory (export "memory") 1)
              (func (export "dev_i2c") (param $k i32) (param $d i32) (param f64) (result i32)
                (i32.lt_s (memory.grow (local.get $d)) (i32.const 0))))
            """);
        // Crecer 100 páginas de 64 KiB cabe; otras 200 pasarían de los 16 MiB (256 páginas) y memory.grow da −1 (NACK).
        Assert.True(m.OnI2c(new I2cTransaction(I2cEventKind.Write, false, 100, 0)).Ack);
        Assert.False(m.OnI2c(new I2cTransaction(I2cEventKind.Write, false, 200, 0)).Ack);
        Assert.Null(m.Fault);
    }

    [WasmFact]
    public void El_estado_se_guarda_y_se_recupera_con_la_memoria()
    {
        IDeviceModel eco = Create(Eco);
        I2c(eco, I2cEventKind.Start);
        foreach (byte b in new byte[] { 0x00, 0x11 }) I2c(eco, I2cEventKind.Write, b);
        var saved = eco.Snapshot();
        I2c(eco, I2cEventKind.Start);
        foreach (byte b in new byte[] { 0x00, 0x99 }) I2c(eco, I2cEventKind.Write, b);
        eco.Restore(saved);
        I2c(eco, I2cEventKind.Start);
        I2c(eco, I2cEventKind.Write, 0x00);
        I2c(eco, I2cEventKind.Start, read: true);
        Assert.Equal(0x11, I2c(eco, I2cEventKind.Read).Data);
    }

    [Fact]
    public void El_descriptor_de_nivel_3_se_valida()
    {
        Assert.Throws<InvalidDataException>(() => DeviceDescriptors.Parse(Descriptor.Replace("\"abi\": 1", "\"abi\": 2", StringComparison.Ordinal)));
        Assert.Throws<InvalidDataException>(() => DeviceDescriptors.Parse(Descriptor.Replace("eco.wasm", "../fuera.wasm", StringComparison.Ordinal)));
        Assert.Throws<InvalidDataException>(() => DeviceDescriptors.Parse(Descriptor.Replace("\"output\"", "\"altavoz\"", StringComparison.Ordinal)));
        // Un descriptor Wasm no se crea sin su módulo.
        Assert.Throws<InvalidDataException>(() => DeviceRegistry.DescriptorFactories(DeviceDescriptors.Parse(Descriptor)).ToList());
    }
}
