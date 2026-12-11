// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Devices.BuiltIn;

namespace Unicomp.Core.Tests.Devices;

public class Hd44780RomTests
{
    [Fact]
    public void Glifo_H_tiene_el_patron_esperado()
    {
        ReadOnlySpan<byte> glyph = Hd44780Rom.Glyph((byte)'H');
        byte[] expected = [0x11, 0x11, 0x11, 0x1F, 0x11, 0x11, 0x11, 0x00];
        Assert.Equal(expected, glyph.ToArray());
    }

    [Fact]
    public void Glifo_0_tiene_el_patron_esperado()
    {
        ReadOnlySpan<byte> glyph = Hd44780Rom.Glyph((byte)'0');
        byte[] expected = [0x0E, 0x11, 0x13, 0x15, 0x19, 0x11, 0x0E, 0x00];
        Assert.Equal(expected, glyph.ToArray());
    }

    [Fact]
    public void Glifo_a_tiene_el_patron_esperado()
    {
        ReadOnlySpan<byte> glyph = Hd44780Rom.Glyph((byte)'a');
        byte[] expected = [0x00, 0x00, 0x0E, 0x01, 0x0F, 0x11, 0x0F, 0x00];
        Assert.Equal(expected, glyph.ToArray());
    }

    [Fact]
    public void Espacio_es_todo_cero()
    {
        ReadOnlySpan<byte> glyph = Hd44780Rom.Glyph((byte)' ');
        byte[] zeros = [0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
        Assert.Equal(zeros, glyph.ToArray());
    }

    [Fact]
    public void Glifo_0xFF_tiene_todas_las_filas_a_unos()
    {
        ReadOnlySpan<byte> glyph = Hd44780Rom.Glyph(0xFF);
        byte[] expected = [0x1F, 0x1F, 0x1F, 0x1F, 0x1F, 0x1F, 0x1F, 0x1F];
        Assert.Equal(expected, glyph.ToArray());
    }

    [Fact]
    public void Ningun_byte_usa_los_bits_5_a_7()
    {
        for (int code = 0; code < 256; code++)
        {
            ReadOnlySpan<byte> glyph = Hd44780Rom.Glyph((byte)code);
            Assert.Equal(8, glyph.Length);
            for (int row = 0; row < glyph.Length; row++)
            {
                Assert.True((glyph[row] & 0xE0) == 0, $"El código 0x{code:X2} fila {row} tiene bits 5-7 encendidos: 0x{glyph[row]:X2}");
            }
        }
    }

    [Fact]
    public void Imprimibles_son_todos_distintos_entre_si_y_no_vacios()
    {
        var vistos = new HashSet<string>();
        for (int code = 0x21; code <= 0x7F; code++)
        {
            ReadOnlySpan<byte> glyph = Hd44780Rom.Glyph((byte)code);
            bool noVacio = false;
            for (int r = 0; r < glyph.Length; r++)
            {
                if (glyph[r] != 0)
                {
                    noVacio = true;
                    break;
                }
            }
            Assert.True(noVacio, $"El carácter imprimible 0x{code:X2} está vacío.");

            string patron = Convert.ToHexString(glyph);
            Assert.True(vistos.Add(patron), $"El carácter imprimible 0x{code:X2} repite el patrón de otro.");
        }
        Assert.Equal(95, vistos.Count);
    }

    [Fact]
    public void Codigo_0x5C_es_el_yen_y_no_barra_invertida()
    {
        ReadOnlySpan<byte> yen = Hd44780Rom.Glyph(0x5C);
        byte[] expectedYen = [0x11, 0x0A, 0x1F, 0x04, 0x1F, 0x04, 0x04, 0x00];
        Assert.Equal(expectedYen, yen.ToArray());

        byte[] backslash = [0x00, 0x10, 0x08, 0x04, 0x02, 0x01, 0x00, 0x00];
        Assert.NotEqual(backslash, yen.ToArray());
    }

    [Fact]
    public void Cgram_y_zonas_en_blanco_son_todo_ceros()
    {
        byte[] zeros = [0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];

        // CGRAM: 0x00 - 0x0F
        for (int code = 0x00; code <= 0x0F; code++)
        {
            Assert.Equal(zeros, Hd44780Rom.Glyph((byte)code).ToArray());
        }

        // Zonas en blanco: 0x10 - 0x1F, 0x80 - 0xA0 y 0xFE
        for (int code = 0x10; code <= 0x1F; code++)
        {
            Assert.Equal(zeros, Hd44780Rom.Glyph((byte)code).ToArray());
        }

        for (int code = 0x80; code <= 0xA0; code++)
        {
            Assert.Equal(zeros, Hd44780Rom.Glyph((byte)code).ToArray());
        }

        Assert.Equal(zeros, Hd44780Rom.Glyph(0xFE).ToArray());
    }

    [Fact]
    public void Flechas_0x7E_y_0x7F_tienen_patrones_de_la_tabla()
    {
        byte[] flechaDerecha = [0x00, 0x04, 0x02, 0x1F, 0x02, 0x04, 0x00, 0x00];
        byte[] flechaIzquierda = [0x00, 0x04, 0x08, 0x1F, 0x08, 0x04, 0x00, 0x00];

        Assert.Equal(flechaDerecha, Hd44780Rom.Glyph(0x7E).ToArray());
        Assert.Equal(flechaIzquierda, Hd44780Rom.Glyph(0x7F).ToArray());
    }
}
