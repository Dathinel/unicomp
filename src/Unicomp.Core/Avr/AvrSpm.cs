// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Avr;

/// <summary>Autoprogramación por páginas; direcciones públicas en bytes, PC en palabras.</summary>
public sealed class AvrSpm : AvrPeripheral
{
    public const int Spmcsr = 0x57;
    // Tiempo fijo de 4,5 ms por borrado o escritura (máximo de la tabla 26-6), a 16 MHz.
    public const ulong ProgrammingCycles = 72_000;
    private readonly int _vector;
    private readonly ushort[] _buffer;
    private readonly ushort[] _writeBuffer;
    private byte _control;
    private ulong _enabledUntil;
    private bool _busy, _erase;
    private int _page;

    public AvrSpm(AvrCore core, int vector) : base(core)
    {
        _vector = vector;
        PageBytes = core.Flash.Length > 0x10000 ? 256 : 128;
        NrwwStart = core.Flash.Length * 2 - (PageBytes == 256 ? 8192 : 4096);
        _buffer = new ushort[PageBytes / 2];
        _writeBuffer = new ushort[_buffer.Length];
        Array.Fill(_buffer, ushort.MaxValue);
        core.MapIo(Spmcsr, _ => { Expire(); return _control; }, (_, v) => WriteControl(v));
    }

    public int PageBytes { get; }
    public int NrwwStart { get; }
    public byte LowFuse { get; set; } = 0x62;
    public byte HighFuse { get; set; } = 0xD9;
    public byte ExtendedFuse { get; set; } = 0xFF;
    public byte LockBits { get; private set; } = 0xFF;
    public int BootStart => Core.Flash.Length * 2 - ((Core.Flash.Length * 2 - NrwwStart) >> ((HighFuse >> 1) & 3));
    public int ResetWord => (HighFuse & 1) == 0 ? BootStart / 2 : 0;
    public ulong StallUntil => _busy && _page >= NrwwStart ? Next : 0;
    public bool RwwBlocked => (_control & 0x40) != 0;
    public bool Busy => _busy;

    private void Irq() => Core.SetIrq(_vector, (_control & 0x81) == 0x80);

    private void Expire()
    {
        if (!_busy && (_control & 0x3F) != 0 && Core.AwakeCycles >= _enabledUntil)
        {
            _control &= 0xC0;
            Irq();
        }
    }

    private void WriteControl(byte value)
    {
        Expire();
        _control = (byte)((_control & 0x7F) | (value & 0x80));
        if (!_busy)
        {
            if ((Core.ReadIo(AvrEeprom.Eecr) & 2) != 0) { Irq(); return; }
            _control = (byte)((_control & 0xC0) | (value & 0x3F));
            _enabledUntil = Core.AwakeCycles + 4;
            Reschedule((value & 0x3F) != 0 ? Core.Cycle + 4 : ulong.MaxValue);
        }
        Irq();
    }

    internal void Execute(int pc, int address, ushort word)
    {
        Expire();
        if (_busy || (_control & 1) == 0 || pc * 2 < BootStart || (Core.ReadIo(AvrEeprom.Eecr) & 2) != 0) return;
        address &= Core.Flash.Length * 2 - 1;
        int command = _control & 0x3F;
        _control &= 0xC0;
        Reschedule(ulong.MaxValue);
        switch (command)
        {
            case 1:
                _buffer[(address % PageBytes) / 2] &= word;
                _control &= 0x80;
                break;
            case 3:
            case 5:
                int lockMask = address < BootStart ? 4 : 16;
                if ((LockBits & lockMask) == 0) break;
                _page = address & ~(PageBytes - 1);
                _erase = command == 3;
                if (!_erase) _buffer.CopyTo(_writeBuffer, 0);
                _busy = true;
                _control |= (byte)command;
                if (_page < NrwwStart) _control |= 0x40;
                Reschedule(Core.Cycle + ProgrammingCycles);
                break;
            case 9:
                LockBits &= (byte)(word | 0xC0);
                break;
            case 17:
                _control &= 0x80;
                ClearBuffer();
                break;
        }
        Irq();
    }

    internal byte? ReadSpecial(int pc, int address)
    {
        Expire();
        if ((_control & 0x3F) is 9 or 33 && Core.AwakeCycles + 1 < _enabledUntil && (Core.ReadIo(AvrEeprom.Eecr) & 2) == 0)
        {
            bool signature = (_control & 0x20) != 0;
            _control &= 0xC0;
            Irq();
            if (signature) return address switch { 0 => 0x1E, 2 => PageBytes == 128 ? (byte)0x95 : (byte)0x98, 4 => PageBytes == 128 ? (byte)0x0F : (byte)1, _ => 0xFF };
            return address switch { 0 => LowFuse, 1 => LockBits, 2 => ExtendedFuse, 3 => HighFuse, _ => 0 };
        }
        if (RwwBlocked && address < NrwwStart) return 0xFF;
        bool boot = pc * 2 >= BootStart, targetBoot = address >= BootStart;
        if (boot && !targetBoot && (LockBits & 8) == 0 || !boot && targetBoot && (LockBits & 32) == 0) return 0;
        return null;
    }

    internal bool AllowsInterrupt(int pc, int vectorBase) =>
        !(pc * 2 >= BootStart && vectorBase == 0 && (LockBits & 32) == 0 ||
          pc * 2 < BootStart && vectorBase != 0 && (LockBits & 8) == 0);

    internal void ClearBuffer() => Array.Fill(_buffer, ushort.MaxValue);

    internal void CpuResumed()
    {
        if (_busy) return;
        Expire();
        if ((_control & 0x3F) != 0) Reschedule(Core.Cycle + _enabledUntil - Core.AwakeCycles);
    }

    public void Reset(bool powered = true)
    {
        ClearBuffer();
        // Un RESET con alimentación conserva la operación física en curso; un corte la cancela.
        if (!powered) _busy = false;
        _control = _busy ? (byte)(_erase ? 3 : 5) : (byte)0;
        if (_busy && _page < NrwwStart) _control |= 0x40;
        if (!_busy) Reschedule(ulong.MaxValue);
        Irq();
    }

    public override void OnEvent(ulong cycle)
    {
        if (_busy)
        {
            int first = _page / 2;
            for (int i = 0; i < _buffer.Length; i++)
                Core.Flash[first + i] = _erase ? ushort.MaxValue : (ushort)(Core.Flash[first + i] & _writeBuffer[i]);
            Core.DecodeFlashPage(first, _buffer.Length);
            if (!_erase) ClearBuffer();
            _busy = false;
            _control &= 0xC0;
        }
        else Expire();
        // La ventana usa clkCPU: si SLEEP la conserva, se comprobará al despertar o leer SPMCSR.
        Next = ulong.MaxValue;
        Irq();
    }
}
