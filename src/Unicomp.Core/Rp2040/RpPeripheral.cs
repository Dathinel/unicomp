// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Rp2040;

/// <summary>
/// Un bloque de registros del RP2040 en el APB o el AHB-Lite. El bus le da cada escritura con su máscara: las de los alias atómicos
/// (§2.1.2 de la hoja: +0x1000 XOR, +0x2000 SET, +0x3000 CLR) escriben solo los bits de la máscara, como el hardware, de modo que un
/// registro que se borra escribiendo un 1 (W1C) se borra por el alias SET y no por el CLR.
/// </summary>
public abstract class RpPeripheral(Rp2040Chip chip)
{
    protected Rp2040Chip Chip { get; } = chip;

    /// <summary>Lee el registro en <paramref name="offset"/> (alineado a 4, dentro del bloque de 4 KiB).</summary>
    public abstract uint Read(uint offset);

    /// <summary>Escribe <paramref name="value"/> en los bits de <paramref name="mask"/> (todos en una escritura normal).</summary>
    public abstract void Write(uint offset, uint value, uint mask);

    /// <summary>El valor sin efectos (el alias XOR y el depurador): por omisión, el de <see cref="Read"/>.</summary>
    public virtual uint Peek(uint offset) => Read(offset);

    /// <summary>El bloque vuelve a su estado de reinicio (RESETS o el reinicio del chip).</summary>
    public virtual void Reset() { }

    /// <summary>Un registro normal: los bits de la máscara toman el valor escrito.</summary>
    protected static uint Merge(uint old, uint value, uint mask) => (old & ~mask) | (value & mask);

    /// <summary>
    /// Un registro que se borra escribiendo un 1 en el bit. Por un alias atómico se borran los bits de la máscara (el SDK y TinyUSB
    /// borran BUFF_STATUS y SIE_STATUS con el alias CLR).
    /// </summary>
    protected static uint ClearOnOne(uint old, uint value, uint mask) => old & ~(mask == 0xFFFFFFFF ? value : mask);
}

/// <summary>Un evento del chip en un instante (ps): lo atiende <see cref="Fire"/>; volver a armarlo anula el anterior.</summary>
public sealed class RpEvent(Rp2040Chip chip, Action<ulong> fire)
{
    internal int Generation;

    /// <summary>El instante al que está armado (o <see cref="ulong.MaxValue"/>).</summary>
    public ulong At { get; internal set; } = ulong.MaxValue;

    public bool Armed => At != ulong.MaxValue;

    internal void Fire(ulong ps) => fire(ps);

    public void Arm(ulong ps) => chip.Arm(this, ps);

    public void Cancel()
    {
        Generation++;
        At = ulong.MaxValue;
    }
}
