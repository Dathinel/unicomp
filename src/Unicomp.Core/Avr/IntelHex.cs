// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;

namespace Unicomp.Core.Avr;

/// <summary>Formato Intel HEX (registros 00 datos, 01 fin, 02 segmento y 04 dirección alta), con la suma de cada línea comprobada.</summary>
public static class IntelHex
{
    /// <summary>La imagen desde la dirección 0 hasta el último byte con datos; los huecos valen 0xFF (flash borrada).</summary>
    public static byte[] Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var bytes = new Dictionary<int, byte>();
        int upper = 0, line = 0, end = 0;
        foreach (string raw in text.Split('\n'))
        {
            line++;
            string s = raw.Trim();
            if (s.Length == 0) continue;
            if (s[0] != ':' || s.Length < 11 || s.Length % 2 == 0) throw new FormatException($"Línea {line} del HEX no es un registro («{Short(s)}»).");
            var rec = Convert.FromHexString(s.AsSpan(1));
            int count = rec[0];
            if (rec.Length != count + 5) throw new FormatException($"Línea {line} del HEX: dice {count} bytes y trae {rec.Length - 5}.");
            byte sum = 0;
            foreach (byte b in rec) sum += b;
            if (sum != 0) throw new FormatException($"Línea {line} del HEX: la suma de comprobación no cuadra.");
            int address = rec[1] << 8 | rec[2];
            if (rec[3] is 2 or 4 && count != 2) throw new FormatException($"Línea {line} del HEX: el registro de dirección trae {count} bytes y no 2.");
            switch (rec[3])
            {
                case 0:
                    for (int i = 0; i < count; i++)
                    {
                        int a = upper + address + i;
                        if (a < 0 || a >= MaxImage) throw new FormatException($"Línea {line} del HEX: dirección 0x{a:X} fuera de la flash.");
                        bytes[a] = rec[4 + i];
                        end = Math.Max(end, a + 1);
                    }
                    break;
                case 1:
                    return Image(bytes, end);
                case 2:
                    upper = (rec[4] << 8 | rec[5]) << 4;
                    break;
                case 4:
                    upper = (rec[4] << 8 | rec[5]) << 16;
                    break;
                case 3:
                case 5:
                    break;
                default:
                    throw new FormatException(string.Create(CultureInfo.InvariantCulture, $"Línea {line} del HEX: registro de tipo {rec[3]:X2} desconocido."));
            }
        }
        return Image(bytes, end);
    }

    /// <summary>La flash más grande de un AVR (256 KiB del ATmega2560): más allá, el HEX no es de un AVR.</summary>
    public const int MaxImage = 256 * 1024;

    private static string Short(string s) => s.Length > 20 ? s[..20] + "…" : s;

    private static byte[] Image(Dictionary<int, byte> bytes, int end)
    {
        var image = new byte[end];
        Array.Fill(image, (byte)0xFF);
        foreach (var (a, b) in bytes) image[a] = b;
        return image;
    }
}
