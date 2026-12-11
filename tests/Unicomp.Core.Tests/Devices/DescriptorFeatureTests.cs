// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cosim;
using Unicomp.Core.Devices;

namespace Unicomp.Core.Tests.Devices;

/// <summary>Lo que F4 añade al descriptor de nivel 2 sin subir su formato: campos, reinicio, W1C, pin de dirección y SPI.</summary>
public class DescriptorFeatureTests
{
    private const string Json = """
        { "formatVersion": 1, "id": "chip", "name": "Chip", "bus": "i2c", "address": "0x68", "mode": "registers",
          "supply": { "min": 1.8, "max": 3.6 },
          "catalog": [ { "id": "Prueba_Chip", "vdd": "VDD", "gnd": "GND", "sda": "SDA", "scl": "SCL", "pins": { "AD0": "AD0", "CS": "NCS" } } ],
          "quantities": [ { "name": "g", "label": "Aceleración", "unit": "g", "min": -2, "max": 2, "default": 1 } ],
          "addressPin": { "pin": "AD0", "high": "0x69" },
          "pins": [ { "name": "CS", "role": "cs" } ],
          "registers": [
            { "address": "0x1A", "name": "config", "access": "rw", "reset": "0x03", "fields": [ { "name": "dlpf", "bits": "2:0" } ] },
            { "address": "0x3A", "name": "int_status", "access": "w1c", "reset": "0x0F" },
            { "address": "0x3B", "name": "accel", "bytes": 2, "value": "round(g * 16384)" },
            { "address": "0x75", "name": "who_am_i", "value": "104" } ] }
        """;

    private static (IDeviceModel Model, DescriptorDevice Device) Create()
    {
        var d = DeviceDescriptors.Parse(Json);
        var device = new DescriptorDevice(d, d.Catalog[0]);
        device.Attach(new TestDeviceHost());
        return (device, device);
    }

    private static byte[] ReadI2c(IDeviceModel m, byte register, int count)
    {
        m.OnI2c(new I2cTransaction(I2cEventKind.Start, false, 0, 0));
        m.OnI2c(new I2cTransaction(I2cEventKind.Write, false, register, 0));
        m.OnI2c(new I2cTransaction(I2cEventKind.Start, true, 0, 0));
        var bytes = Enumerable.Range(0, count).Select(_ => m.OnI2c(new I2cTransaction(I2cEventKind.Read, true, 0, 0)).Data).ToArray();
        m.OnI2c(new I2cTransaction(I2cEventKind.Stop, false, 0, 0));
        return bytes;
    }

    private static void WriteI2c(IDeviceModel m, byte register, byte value)
    {
        m.OnI2c(new I2cTransaction(I2cEventKind.Start, false, 0, 0));
        m.OnI2c(new I2cTransaction(I2cEventKind.Write, false, register, 0));
        m.OnI2c(new I2cTransaction(I2cEventKind.Write, false, value, 0));
        m.OnI2c(new I2cTransaction(I2cEventKind.Stop, false, 0, 0));
    }

    [Fact]
    public void Reinicio_W1C_y_ultima_escritura()
    {
        var (m, _) = Create();
        Assert.Equal([0x03], ReadI2c(m, 0x1A, 1));
        Assert.Equal([0x0F], ReadI2c(m, 0x3A, 1));
        // Escribir 1 en un bit W1C lo borra; los 0 no tocan nada.
        WriteI2c(m, 0x3A, 0x05);
        Assert.Equal([0x0A], ReadI2c(m, 0x3A, 1));
        var rows = m.Registers;
        Assert.True(rows.Single(r => r.Name == "int_status").LastWritten);
        Assert.False(rows.Single(r => r.Name == "config").LastWritten);
        Assert.Equal(new RegisterField("dlpf", 2, 0), rows.Single(r => r.Name == "config").Fields.Single());
        Assert.Equal(16384ul, rows.Single(r => r.Name == "accel").Value);
        Assert.Equal(104ul, rows.Single(r => r.Name == "who_am_i").Value);
    }

    [Fact]
    public void El_pin_de_direccion_cambia_la_direccion()
    {
        var (m, d) = Create();
        Assert.Equal(0x68, m.CurrentAddress);
        Assert.Contains(m.Info.Pins, p => p.Name == "AD0" && p.Role == DevicePinRole.Input);
        m.OnPin(new PinEvent("AD0", true, 0));
        Assert.Equal(0x69, m.CurrentAddress);
        Assert.Equal(0x69, d.Address);
    }

    [Fact]
    public void Por_SPI_el_primer_byte_es_el_registro_con_el_bit_de_lectura()
    {
        var (m, _) = Create();
        Assert.Equal("NCS", m.Info.Pin(DevicePinRole.SpiCs)!.PartPin);
        // Sin CS bajo el chip no contesta.
        Assert.Equal(0xFF, m.OnSpi(0xF5, 0));
        m.OnPin(new PinEvent("CS", false, 0));
        m.OnSpi(0x80 | 0x3B, 0);
        Assert.Equal(0x40, m.OnSpi(0, 0));
        Assert.Equal(0x00, m.OnSpi(0, 0));
        m.OnPin(new PinEvent("CS", true, 0));
        // Escritura: dirección sin el bit y el dato.
        m.OnPin(new PinEvent("CS", false, 0));
        m.OnSpi(0x1A, 0);
        m.OnSpi(0x06, 0);
        m.OnPin(new PinEvent("CS", true, 0));
        Assert.Equal([0x06], ReadI2c(m, 0x1A, 1));
    }

    [Theory]
    [InlineData("\"bits\": \"2:0\"", "\"bits\": \"9:8\"")]
    [InlineData("\"access\": \"w1c\"", "\"access\": \"rc\"")]
    [InlineData("\"reset\": \"0x03\"", "\"reset\": \"0x1FF\"")]
    [InlineData("\"high\": \"0x69\"", "\"high\": \"0x99\"")]
    [InlineData("\"role\": \"cs\"", "\"role\": \"chip\"")]
    [InlineData("\"bus\": \"i2c\"", "\"bus\": \"can\"")]
    public void Lo_mal_descrito_se_rechaza_con_el_motivo(string from, string to)
    {
        var e = Assert.Throws<InvalidDataException>(() => DeviceDescriptors.Parse(Json.Replace(from, to, StringComparison.Ordinal)));
        Assert.Contains("chip", e.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Un_JSON_roto_se_rechaza_como_dato_invalido()
    {
        Assert.Throws<InvalidDataException>(() => DeviceDescriptors.Parse("{ \"formatVersion\": 1, "));
        Assert.Throws<InvalidDataException>(() => DeviceDescriptors.Parse(Json.Replace("\"formatVersion\": 1", "\"formatVersion\": 2", StringComparison.Ordinal)));
    }
}
