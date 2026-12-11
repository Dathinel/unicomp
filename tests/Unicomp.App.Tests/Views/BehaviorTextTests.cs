// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Views.Inspector.Logic;
using Unicomp.Core.Cosim;
using Unicomp.Core.Devices;

namespace Unicomp.App.Tests.Views;

/// <summary>La sección Comportamiento del inspector (diseno-micros-fisica.md §4.4): registros, transacciones y exportación.</summary>
public sealed class BehaviorTextTests
{
    private static readonly DeviceInfo Bmp = new("bmp280", "BMP280", 1, DeviceLevel.Descriptor, []) { I2cAddress = 0x77, Source = "Bosch BST-BMP280-DS001-26" };

    [Fact]
    public void La_cabecera_dice_nivel_bus_y_fuente()
    {
        var d = new DeviceInspection("U4", Bmp, null, [], [], 0, [], DeviceVisual.None);
        Assert.Equal("BMP280 · descriptor (nivel 2) · I²C 0x77" + Environment.NewLine + "Bosch BST-BMP280-DS001-26", BehaviorText.Header(d));
    }

    [Fact]
    public void Un_registro_con_campos_se_parte_en_binario_y_resalta_la_ultima_escritura()
    {
        var ctrl = new RegisterView(0xF4, "ctrl_meas", 1, "rw", 0x27, [new("osrs_t", 7, 5), new("osrs_p", 4, 2), new("mode", 1, 0)]) { LastWritten = true };
        var calib = new RegisterView(0x88, "dig_T1", 2, "r", 27504, []);
        var temp = new RegisterView(0xFA, "temp", 3, "r", 0x7EED00, []);
        var rows = BehaviorText.Registers([ctrl, calib, temp]);
        Assert.Equal(("0xF4  ctrl_meas  0x27  001|001|11  osrs_t=1  osrs_p=1  mode=3  (rw)", true), rows[0]);
        Assert.Equal(("0x88  dig_T1     0x6B70  0110 1011 0111 0000", false), rows[1]);
        Assert.Equal(("0xFA  temp       0x7EED00  = 8318208", false), rows[2]);
    }

    [Fact]
    public void El_filtro_pide_todas_las_palabras_y_enseña_las_ultimas()
    {
        var all = new List<DeviceTransaction>
        {
            new(0.0012, "I²C", "W 0x77 F4 27"),
            new(1.0005, "I²C", "W 0x77 F7 R 0x77 → 51 2A 00"),
            new(1.0806, "I²C", "W 0x38 AC 33 00"),
        };
        Assert.Equal(["    0,001200 s  I²C  W 0x77 F4 27"], BehaviorText.Transactions(all, "0x77 f4"));
        Assert.Equal(3, BehaviorText.Transactions(all, "  ").Count);
        var many = Enumerable.Range(0, 500).Select(i => new DeviceTransaction(i * 1e-3, "I²C", $"R 0x38 → {i % 256:X2}")).ToList();
        var shown = BehaviorText.Transactions(many, null);
        Assert.Equal(BehaviorText.ShownTransactions, shown.Count);
        Assert.EndsWith("F3", shown[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void El_CSV_lleva_pieza_dispositivo_tiempo_y_transaccion()
    {
        var all = new List<DeviceTransaction> { new(1.5, "I²C", "W 0x77 F4;27"), new(2, "Wasm", "hola") };
        string csv = BehaviorText.Csv("U4", Bmp, all, "0x77");
        Assert.Equal("pieza;dispositivo;tiempo_s;bus;transaccion" + Environment.NewLine + "U4;BMP280;1,500000000;I²C;W 0x77 F4,27" + Environment.NewLine, csv);
    }

    [Fact]
    public void La_magnitud_se_rotula_con_su_unidad()
    {
        Assert.Equal("Temperatura 21,5 °C", BehaviorText.Quantity(new DeviceQuantity("T", "Temperatura", "°C", -40, 85, 25), 21.5));
    }
}
