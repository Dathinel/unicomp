// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Devices;

namespace Unicomp.Core.Tests.Devices;

public class Mpu6050Tests
{
    private static (IDeviceModel Model, TestDeviceHost Host) Create(bool awake = false)
    {
        var factory = Assert.Single(DeviceRegistry.For("GY-521_MPU6050"));
        var definition = new ComponentDefinition("GY-521_MPU6050", "GY-521", "Sensores", "U", [],
            new ElectricalSpec(ElectricalModel.Module), new SymbolDefinition(SymbolKind.Module));
        var model = factory.Create(new DeviceCreate("U1", definition, new ComponentInstance("U1", definition.Id)));
        Assert.IsType<Unicomp.Core.Cosim.DescriptorDevice>(model);
        var host = new TestDeviceHost("U1");
        model.Attach(host);
        if (awake) WriteI2c(model, 0x6B, 0x00);
        return (model, host);
    }

    private static byte[] ReadI2c(IDeviceModel model, byte register, int count)
    {
        Assert.True(model.OnI2c(new I2cTransaction(I2cEventKind.Start, false, 0, 0)).Ack);
        Assert.True(model.OnI2c(new I2cTransaction(I2cEventKind.Write, false, register, 0)).Ack);
        Assert.True(model.OnI2c(new I2cTransaction(I2cEventKind.Start, true, 0, 0)).Ack);
        var bytes = Enumerable.Range(0, count).Select(_ => model.OnI2c(new I2cTransaction(I2cEventKind.Read, true, 0, 0)).Data).ToArray();
        model.OnI2c(new I2cTransaction(I2cEventKind.Stop, false, 0, 0));
        return bytes;
    }

    private static void WriteI2c(IDeviceModel model, byte register, byte value)
    {
        Assert.True(model.OnI2c(new I2cTransaction(I2cEventKind.Start, false, 0, 0)).Ack);
        Assert.True(model.OnI2c(new I2cTransaction(I2cEventKind.Write, false, register, 0)).Ack);
        Assert.True(model.OnI2c(new I2cTransaction(I2cEventKind.Write, false, value, 0)).Ack);
        model.OnI2c(new I2cTransaction(I2cEventKind.Stop, false, 0, 0));
    }

    private static int ReadSigned(IDeviceModel model, byte register)
    {
        var bytes = ReadI2c(model, register, 2);
        return unchecked((short)((bytes[0] << 8) | bytes[1]));
    }

    [Fact]
    public void Identidad_de_solo_lectura_y_pines_del_catalogo()
    {
        // §4.32: WHO_AM_I conserva 0x68; §4.14 y §4.32 describen INT y AD0.
        var (model, _) = Create();
        Assert.Equal([0x68], ReadI2c(model, 0x75, 1));
        WriteI2c(model, 0x75, 0xFF);
        Assert.Equal([0x68], ReadI2c(model, 0x75, 1));
        Assert.Equal("VCC", model.Info.Pin(DevicePinRole.Power)!.PartPin);
        Assert.Equal("GND", model.Info.Pin(DevicePinRole.Ground)!.PartPin);
        Assert.Equal("SDA", model.Info.Pin(DevicePinRole.I2cSda)!.PartPin);
        Assert.Equal("SCL", model.Info.Pin(DevicePinRole.I2cScl)!.PartPin);
        Assert.Contains(model.Info.Pins, p => p.Name == "AD0" && p.PartPin == "AD0" && p.Role == DevicePinRole.Input);
    }

    [Fact]
    public void Reinicio_arranca_dormido_y_despertar_habilita_las_salidas()
    {
        // §3 y §4.28: PWR_MGMT_1 inicia en 0x40; §4.17: 1 g por 16384 LSB/g = 0x4000 al despertar.
        var (model, host) = Create();
        Assert.Equal([0x40], ReadI2c(model, 0x6B, 1));
        Assert.Equal(new byte[14], ReadI2c(model, 0x3B, 14));
        Assert.Equal(1, host.Quantities["az"]);
        WriteI2c(model, 0x6B, 0x00);
        Assert.Equal([0x00], ReadI2c(model, 0x6B, 1));
        Assert.Equal([0x40, 0x00], ReadI2c(model, 0x3F, 2));
        WriteI2c(model, 0x6B, 0x41);
        Assert.Equal(new byte[14], ReadI2c(model, 0x3B, 14));
    }

    [Theory]
    [InlineData(0, 16384)]
    [InlineData(1, 8192)]
    [InlineData(2, 4096)]
    [InlineData(3, 2048)]
    public void Los_cuatro_rangos_del_acelerometro_se_aplican_a_los_tres_ejes(int range, int expected)
    {
        // §4.5 y §4.17: AFS_SEL 0..3 selecciona 16384/8192/4096/2048 LSB/g; los bits de autoprueba no son el rango.
        var (model, host) = Create(awake: true);
        host.Quantities["ax"] = 1;
        host.Quantities["ay"] = -1;
        host.Quantities["az"] = 1;
        WriteI2c(model, 0x1C, (byte)(0xE0 | (range << 3)));
        Assert.Equal(expected, ReadSigned(model, 0x3B));
        Assert.Equal(-expected, ReadSigned(model, 0x3D));
        Assert.Equal(expected, ReadSigned(model, 0x3F));
    }

    [Fact]
    public void Menos_dos_g_en_rango_cuatro_g_da_menos_16384()
    {
        // §4.17: -2 g por 8192 LSB/g (AFS_SEL = 1) = -16384, complemento a dos 0xC000.
        var (model, host) = Create(awake: true);
        host.Quantities["ax"] = -2;
        WriteI2c(model, 0x1C, 0x08);
        Assert.Equal(-16384, ReadSigned(model, 0x3B));
        Assert.Equal([0xC0, 0x00], ReadI2c(model, 0x3B, 2));
    }

    [Theory]
    [InlineData(0, 1310)]
    [InlineData(1, 655)]
    [InlineData(2, 328)]
    [InlineData(3, 164)]
    public void Los_cuatro_rangos_del_giroscopo_se_aplican_a_los_tres_ejes(int range, int expected)
    {
        // §4.4 y §4.19: 10 °/s por 131/65,5/32,8/16,4 LSB/(°/s), aislando FS_SEL de los demás bits.
        var (model, host) = Create(awake: true);
        host.Quantities["gx"] = 10;
        host.Quantities["gy"] = -10;
        host.Quantities["gz"] = 10;
        WriteI2c(model, 0x1B, (byte)(0xE0 | (range << 3)));
        Assert.Equal(expected, ReadSigned(model, 0x43));
        Assert.Equal(-expected, ReadSigned(model, 0x45));
        Assert.Equal(expected, ReadSigned(model, 0x47));
    }

    [Theory]
    [InlineData("ax", 0x3B, 16, 32767)]
    [InlineData("ay", 0x3D, -16, -32768)]
    [InlineData("gx", 0x43, 251, 32767)]
    [InlineData("gy", 0x45, -2000, -32768)]
    public void Las_cuentas_saturan_en_los_limites_de_16_bits(string quantity, byte register, double value, int expected)
    {
        // §4.17 y §4.19: salida de 16 bits con signo; 251 × 131 = 32881 satura a 32767.
        var (model, host) = Create(awake: true);
        host.Quantities[quantity] = value;
        Assert.Equal(expected, ReadSigned(model, register));
    }

    [Fact]
    public void Doscientos_cincuenta_grados_por_segundo_aun_no_saturan()
    {
        // §4.19: FS_SEL = 0 da 131 LSB/(°/s); 250 × 131 = 32750, no 32767 como dice el encargo.
        var (model, host) = Create(awake: true);
        host.Quantities["gx"] = 250;
        Assert.Equal(32750, ReadSigned(model, 0x43));
    }

    [Theory]
    [InlineData(36.53, 0)]
    [InlineData(25, -3920)]
    [InlineData(-40, -26020)]
    [InlineData(85, 16480)]
    public void Temperatura_aplica_la_formula_y_redondea_al_entero_mas_cercano(double temperature, int expected)
    {
        // §4.18: TEMP_OUT = (T - 36,53) × 340; a 25 °C da -3920,2 y se redondea a -3920.
        var (model, host) = Create(awake: true);
        host.Quantities["T"] = temperature;
        Assert.Equal(expected, ReadSigned(model, 0x41));
    }

    [Fact]
    public void Rafaga_de_14_bytes_autoincrementa_y_conserva_una_sola_muestra()
    {
        // §4.17–4.19: orden AX, AY, AZ, T, GX, GY, GZ; -3920 = 0xF0B0 y -131 = 0xFF7D.
        var (model, host) = Create(awake: true);
        host.Quantities["ax"] = 0.5;
        host.Quantities["ay"] = -0.5;
        host.Quantities["gx"] = 1;
        host.Quantities["gy"] = -1;
        host.Quantities["gz"] = 2;
        byte[] expected = [0x20, 0x00, 0xE0, 0x00, 0x40, 0x00, 0xF0, 0xB0, 0x00, 0x83, 0xFF, 0x7D, 0x01, 0x06];
        Assert.Equal(expected, ReadI2c(model, 0x3B, 14));
        model.OnI2c(new I2cTransaction(I2cEventKind.Start, false, 0, 0));
        model.OnI2c(new I2cTransaction(I2cEventKind.Write, false, 0x3B, 0));
        model.OnI2c(new I2cTransaction(I2cEventKind.Start, true, 0, 0));
        foreach (var name in host.Quantities.Keys.ToArray()) host.Quantities[name] = 0;
        var captured = Enumerable.Range(0, 14).Select(_ => model.OnI2c(new I2cTransaction(I2cEventKind.Read, true, 0, 0)).Data).ToArray();
        model.OnI2c(new I2cTransaction(I2cEventKind.Stop, false, 0, 0));
        Assert.Equal(expected, captured);
    }

    [Fact]
    public void AD0_alto_cambia_la_direccion_pero_no_la_identidad()
    {
        // §4.32: AD0 cambia 0x68 a 0x69 y no afecta WHO_AM_I = 0x68.
        var (model, _) = Create();
        Assert.Equal(0x68, model.CurrentAddress);
        model.OnPin(new PinEvent("AD0", true, 0));
        Assert.Equal(0x69, model.CurrentAddress);
        Assert.Equal([0x68], ReadI2c(model, 0x75, 1));
        model.OnPin(new PinEvent("AD0", false, 0));
        Assert.Equal(0x68, model.CurrentAddress);
    }

    [Fact]
    public void Dato_disponible_solo_despierto_y_las_salidas_son_de_solo_lectura()
    {
        // §4.16: DATA_RDY_INT es el bit 0; §4.17–4.19: los 14 bytes de datos son de solo lectura.
        var (model, _) = Create();
        Assert.Equal([0x00], ReadI2c(model, 0x3A, 1));
        WriteI2c(model, 0x6B, 0);
        Assert.Equal([0x01], ReadI2c(model, 0x3A, 1));
        var expected = ReadI2c(model, 0x3B, 14);
        for (byte address = 0x3B; address <= 0x48; address++) WriteI2c(model, address, 0xFF);
        WriteI2c(model, 0x3A, 0xFF);
        Assert.Equal(expected, ReadI2c(model, 0x3B, 14));
        Assert.Equal([0x01], ReadI2c(model, 0x3A, 1));
    }

    [Fact]
    public void Reinicio_por_DEVICE_RESET_restaura_registros_y_se_borra_solo()
    {
        // §3 y §4.28: DEVICE_RESET se borra y devuelve PWR_MGMT_1 a 0x40 y los demás registros configurables a 0.
        var (model, _) = Create(awake: true);
        byte[] addresses = [0x19, 0x1A, 0x1B, 0x1C, 0x37, 0x38, 0x6A, 0x6C];
        foreach (byte address in addresses)
        {
            WriteI2c(model, address, 0x60);
            Assert.Equal([0x60], ReadI2c(model, address, 1));
        }
        WriteI2c(model, 0x68, 0x07);
        WriteI2c(model, 0x6B, 0x80);
        Assert.Equal([0x40], ReadI2c(model, 0x6B, 1));
        foreach (byte address in addresses) Assert.Equal([0x00], ReadI2c(model, address, 1));
        Assert.Equal([0x00], ReadI2c(model, 0x68, 1));
        Assert.Equal(new byte[14], ReadI2c(model, 0x3B, 14));
        WriteI2c(model, 0x6B, 0);
        Assert.Equal(16384, ReadSigned(model, 0x3F));
    }
}
