// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cosim;
using Unicomp.Core.Rp2040;

namespace Unicomp.Core.Tests.Rp2040;

public sealed class Rp2040I2cIntegrationTests
{
    private static void W(RpI2c i2c, uint offset, uint value) => i2c.Write(offset, value, uint.MaxValue);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Direccion_estirada_se_reintenta_sin_NACK_ni_consumir_dato(bool restart)
    {
        var (chip, host) = Rp2040CpuTests.Program([0xE7FE]);
        var i2c = chip.I2cs[0];
        bool waiting = false;
        int probes = 0, bytes = 0, stops = 0;
        host.CallHandler = (_, a, _) =>
        {
            int ev = (int)(a >> 16 & 0xFF);
            if (ev is 0 or 1) { probes++; return waiting ? I2cBus.StretchWrite : 0; }
            if (ev == 5) bytes++;
            if (ev == 3) stops++;
            return 0;
        };
        W(i2c, 0x04, 8);
        W(i2c, 0x6C, 1);
        if (restart)
        {
            W(i2c, 0x10, 0x41);
            chip.RunUntil(chip.NowPs + 1_000_000_000);
            Assert.Equal(1, bytes);
        }
        int before = bytes;
        waiting = true;
        W(i2c, 0x10, 0x242u | (restart ? 0x400u : 0));
        chip.RunUntil(chip.NowPs + 1_000_000_000);
        Assert.True(probes > 1);
        Assert.Equal(before, bytes);
        Assert.Equal(0, stops);
        Assert.Equal(0u, i2c.Read(0x80));
        waiting = false;
        chip.RunUntil(chip.NowPs + 1_000_000_000);
        Assert.Equal(before + 1, bytes);
        Assert.Equal(1, stops);
        Assert.Equal(restart ? 2 : 1, i2c.Starts);
    }

    [Fact]
    public void Esclavo_espera_el_sello_y_captura_ACK_antes_de_cambiar_SAR()
    {
        var (chip, _) = Rp2040CpuTests.Program([0xE7FE]);
        var target = chip.I2cs[1];
        target.TimeOriginNs = 100_000;
        target.At(900_000);
        Assert.Equal(-1, target.PollAddress(8, false));
        chip.RunUntil(500_000_000);
        W(target, 0x00, 4);
        W(target, 0x08, 8);
        W(target, 0x6C, 1);
        chip.RunUntil(800_000_000);
        W(target, 0x08, 9);
        Assert.Equal(0, target.PollAddress(8, false));
        Assert.True(target.Address(8, false));
        target.At(910_000);
        Assert.Equal(0, target.Write(0x42));
        Assert.Equal(0u, target.Read(0x78));
        chip.RunUntil(810_000_000);
        Assert.Equal(0x842u, target.Read(0x10));
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public void Cancelar_una_direccion_estirada_suelta_el_bus_sin_transmitir(int cancel)
    {
        var (chip, host) = Rp2040CpuTests.Program([0xE7FE]);
        var i2c = chip.I2cs[0];
        int stops = 0, bytes = 0;
        host.CallHandler = (_, a, _) =>
        {
            int ev = (int)(a >> 16 & 0xFF);
            if (ev is 0 or 1) return I2cBus.StretchWrite;
            if (ev == 3) stops++;
            if (ev == 5) bytes++;
            return 0;
        };
        W(i2c, 0x6C, 1);
        W(i2c, 0x10, 0x42);
        if (cancel == 2) i2c.Reset();
        else W(i2c, 0x6C, cancel == 0 ? 0u : 3u);
        chip.RunUntil(chip.NowPs + 1_000_000_000);
        Assert.Equal(1, stops);
        Assert.Equal(0, bytes);
    }
}
