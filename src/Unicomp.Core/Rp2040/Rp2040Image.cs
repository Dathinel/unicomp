// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers.Binary;

namespace Unicomp.Core.Rp2040;

/// <summary>
/// Las imágenes que se cargan en el RP2040: UF2 (bloques de 512 B con la familia RP2040, 0xE48BFF56, o sin familia), ELF (los segmentos
/// PT_LOAD por su dirección física: los de XIP van a la flash) y el binario de la flash tal cual. Lo que va a la SRAM (programas
/// <c>no_flash</c>) arranca desde su tabla de vectores, como la bootrom con un UF2 de SRAM.
/// </summary>
public static class Rp2040Image
{
    public const uint Uf2Magic0 = 0x0A324655, Uf2Magic1 = 0x9E5D5157, Uf2MagicEnd = 0x0AB16F30, FamilyRp2040 = 0xE48BFF56;

    public static void Load(Rp2040Chip chip, byte[] image)
    {
        ArgumentNullException.ThrowIfNull(chip);
        ArgumentNullException.ThrowIfNull(image);
        var ram = new List<(uint Address, byte[] Data)>();
        if (IsUf2(image)) LoadUf2(chip, image, ram);
        else if (image.Length >= 52 && image[0] == 0x7F && image[1] == 'E' && image[2] == 'L' && image[3] == 'F') LoadElf(chip, image, ram);
        else
        {
            if (image.Length > chip.Flash.Length) throw new FormatException($"La imagen ocupa {image.Length} B y la flash tiene {chip.Flash.Length} B.");
            image.CopyTo(chip.Flash, 0);
        }
        chip.RamImage = ram.Count > 0 ? ram : null;
    }

    public static bool IsUf2(ReadOnlySpan<byte> image) =>
        image.Length >= 512 && BinaryPrimitives.ReadUInt32LittleEndian(image) == Uf2Magic0 && BinaryPrimitives.ReadUInt32LittleEndian(image[4..]) == Uf2Magic1;

    /// <summary>La flash entera que deja un UF2 (para guardarla como binario): 0xFF donde no escribe.</summary>
    public static byte[] FlashOf(byte[] image, int flashBytes = 2 * 1024 * 1024)
    {
        var chip = new Rp2040Chip(new NullHost(), flashBytes);
        Load(chip, image);
        return chip.Flash;
    }

    private static void LoadUf2(Rp2040Chip chip, byte[] image, List<(uint, byte[])> ram)
    {
        int blocks = 0;
        for (int off = 0; off + 512 <= image.Length; off += 512)
        {
            var b = image.AsSpan(off, 512);
            if (BinaryPrimitives.ReadUInt32LittleEndian(b) != Uf2Magic0 || BinaryPrimitives.ReadUInt32LittleEndian(b[4..]) != Uf2Magic1
                || BinaryPrimitives.ReadUInt32LittleEndian(b[508..]) != Uf2MagicEnd)
                throw new FormatException($"El bloque {off / 512} del UF2 no tiene sus números mágicos.");
            uint flags = BinaryPrimitives.ReadUInt32LittleEndian(b[8..]), target = BinaryPrimitives.ReadUInt32LittleEndian(b[12..]),
                size = BinaryPrimitives.ReadUInt32LittleEndian(b[16..]), family = BinaryPrimitives.ReadUInt32LittleEndian(b[28..]);
            if ((flags & 1) != 0) continue;
            if ((flags & 0x2000) != 0 && family != FamilyRp2040) continue;
            if (size > 476) throw new FormatException($"El bloque {off / 512} del UF2 dice llevar {size} B.");
            Place(chip, target, b.Slice(32, (int)size), ram);
            blocks++;
        }
        if (blocks == 0) throw new FormatException("El UF2 no tiene bloques para el RP2040 (familia 0xE48BFF56).");
    }

    private static void LoadElf(Rp2040Chip chip, byte[] image, List<(uint, byte[])> ram)
    {
        if (image[4] != 1 || image[5] != 1) throw new FormatException("El ELF no es de 32 bits little-endian.");
        if (BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(18)) != 40) throw new FormatException("El ELF no es de ARM.");
        uint phoff = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(28));
        int phentsize = BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(42)), phnum = BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(44));
        int loaded = 0;
        for (int i = 0; i < phnum; i++)
        {
            int h = checked((int)phoff + i * phentsize);
            if (h + 32 > image.Length) throw new FormatException("El ELF está cortado.");
            var p = image.AsSpan(h, 32);
            if (BinaryPrimitives.ReadUInt32LittleEndian(p) != 1) continue;
            uint offset = BinaryPrimitives.ReadUInt32LittleEndian(p[4..]), paddr = BinaryPrimitives.ReadUInt32LittleEndian(p[12..]),
                filesz = BinaryPrimitives.ReadUInt32LittleEndian(p[16..]);
            if (filesz == 0) continue;
            if ((ulong)offset + filesz > (ulong)image.Length) throw new FormatException("Un segmento del ELF se sale del archivo.");
            Place(chip, paddr, image.AsSpan((int)offset, (int)filesz), ram);
            loaded++;
        }
        if (loaded == 0) throw new FormatException("El ELF no tiene segmentos que cargar.");
    }

    private static void Place(Rp2040Chip chip, uint address, ReadOnlySpan<byte> data, List<(uint, byte[])> ram)
    {
        if (address - Rp2040Chip.XipBase < 0x01000000)
        {
            uint off = address - Rp2040Chip.XipBase;
            if (off + data.Length > chip.Flash.Length) throw new FormatException($"La imagen escribe en 0x{address:X8}, fuera de la flash de {chip.Flash.Length / 1024} KiB.");
            data.CopyTo(chip.Flash.AsSpan((int)off));
        }
        else if (address - Rp2040Chip.SramBase < Rp2040Chip.SramSize)
            ram.Add((address, data.ToArray()));
        else throw new FormatException($"La imagen escribe en 0x{address:X8}, que no es ni la flash ni la SRAM.");
    }

    private sealed class NullHost : IRp2040Host
    {
        public void PinChanged(ulong ns, Cosim.PinState state) { }
        public void Pwm(ulong ns, Cosim.PwmDescriptor pwm) { }
        public void UartByte(ulong ns, int uart, uint baud, uint frameNs, byte value) { }
        public void Notice(ulong ns, string text) { }
        public uint BusCall(ulong ns, uint kind, uint a, uint b) => 0;
        public double Analog(int row, ulong ns) => double.NaN;
    }
}
