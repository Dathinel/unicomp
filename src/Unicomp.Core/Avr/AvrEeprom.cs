// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Avr;

/// <summary>
/// La EEPROM (EEAR, EEDR, EECR): leer con EERE copia el byte a EEDR y para la CPU 4 ciclos; escribir exige EEMPE y, en los 4 ciclos
/// siguientes, EEPE: la CPU se para 2 ciclos y la escritura dura 3,4 ms (borrar y escribir) o 1,8 ms (solo una de las dos, por
/// EEPM), con EEPE a 1 hasta el final y la interrupción EE_READY mientras EEPE esté a 0 y EERIE a 1. Empieza borrada (0xFF) en cada
/// arranque del micro emulado. Simplificación declarada: el contenido no se guarda entre rearmados.
/// </summary>
public sealed class AvrEeprom : AvrPeripheral
{
    public const int Eecr = 0x3F, Eedr = 0x40, Eearl = 0x41, Eearh = 0x42;

    private readonly int _vector;
    private byte _eecr, _eedr, _eearl, _eearh;
    private ulong _masterUntil;
    private int _writeAddress;
    private byte _writeData;
    private int _mode;

    public AvrEeprom(AvrCore core, int vector) : base(core)
    {
        _vector = vector;
        core.MapIo(Eecr, _ => (byte)(_eecr & ~(Core.AwakeCycles > _masterUntil ? 4 : 0)), (_, v) => WriteControl(v));
        core.MapIo(Eedr, _ => _eedr, (_, v) => _eedr = v);
        core.MapIo(Eearl, _ => _eearl, (_, v) => _eearl = v);
        core.MapIo(Eearh, _ => _eearh, (_, v) => _eearh = v);
        Irq();
    }

    public int Writes { get; private set; }

    private int Address => (_eearh << 8 | _eearl) % Core.Eeprom.Length;

    public void Reset(bool powered = true)
    {
        bool writing = powered && (_eecr & 2) != 0;
        (_eecr, _eedr, _eearl, _eearh, _masterUntil) = (writing ? (byte)2 : (byte)0, 0, 0, 0, 0);
        if (!writing) Reschedule(ulong.MaxValue);
        Irq();
    }

    private void WriteControl(byte v)
    {
        bool busy = (_eecr & 0x02) != 0;
        if (Core.AwakeCycles > _masterUntil) _eecr &= unchecked((byte)~4);
        // EEPM solo se cambia sin escritura en curso; EERIE siempre.
        _eecr = (byte)((_eecr & 0x07) | (v & 0x08) | (busy ? _eecr & 0x30 : v & 0x30));
        if ((v & 0x04) != 0 && (v & 0x02) == 0)
        {
            _eecr |= 0x04;
            // Los 4 ciclos son de la CPU: dormida no corren.
            _masterUntil = Core.AwakeCycles + 4;
        }
        else if ((v & 0x02) != 0 && (_eecr & 0x04) != 0 && Core.AwakeCycles <= _masterUntil && !busy && Core.SelfProgramming is not { Busy: true })
        {
            Core.SelfProgramming?.ClearBuffer();
            _eecr = (byte)((_eecr | 0x02) & ~0x04);
            _mode = (_eecr >> 4) & 3;
            (_writeAddress, _writeData) = (Address, _eedr);
            Core.Cycle += 2;
            double ms = _mode == 0 ? 3.4 : 1.8;
            Reschedule(Now + (ulong)(ms * 1e-3 * AvrChip.ClockHz));
        }
        if ((v & 0x01) != 0 && !busy)
        {
            _eedr = Core.Eeprom[Address];
            Core.Cycle += 4;
        }
        Irq();
    }

    public override void OnEvent(ulong cycle)
    {
        Next = ulong.MaxValue;
        ref byte cell = ref Core.Eeprom[_writeAddress];
        cell = _mode switch { 1 => 0xFF, 2 => (byte)(cell & _writeData), _ => _writeData };
        Writes++;
        _eecr &= unchecked((byte)~0x02);
        Irq();
    }

    private void Irq() => Core.SetIrq(_vector, (_eecr & 0x08) != 0 && (_eecr & 0x02) == 0);
}
