// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace Unicomp.Core.Rp2040;

/// <summary>
/// La caché de XIP y su XIP_CTRL (§2.6.3): 16 KiB en dos vías de líneas de 8 bytes (1024 conjuntos), con el menos usado como víctima. La
/// línea guarda sus datos: lo que se lee por los alias que miran la caché sale de ella hasta un FLUSH (§2.6.3.2: tras programar la flash
/// hay que vaciarla). Los alias: 0x10000000 mira y llena, 0x11000000 mira sin llenar, 0x12000000 llena sin mirar y 0x13000000 ni una cosa
/// ni otra. Un fallo cuesta la lectura de la línea por QSPI con el SSI como lo dejó el boot2 (<see cref="RpSsi.XipMissCycles"/>); con la
/// caché apagada (CTRL.EN a 0) todo es fallo. CTR_ACC cuenta los accesos a la flash y CTR_HIT los que sirve la caché (los dos saturan y se
/// borran al escribirlos). La búsqueda del Cortex-M0+ trae 32 bits: la segunda media palabra de la misma palabra no es otro acceso.
/// El flujo (§2.6.3.4): STREAM_CTR es lo que le queda por traer y baja de uno en uno; lo traído espera en una FIFO de dos palabras que se
/// lee por STREAM_FIFO o por XIP_AUX (0x50400000, el DMA con DREQ 37); escribir 0 en STREAM_CTR para el flujo y lo traído se queda.
/// </summary>
public sealed class RpXip(Rp2040Chip chip)
{
    private readonly uint[] _tag = new uint[2048];
    private readonly byte[] _data = new byte[2048 * 8];
    private readonly bool[] _way1Last = new bool[1024];
    private readonly Queue<uint> _fifo = new();
    private uint _lastWord = uint.MaxValue, _lastValue, _ctrl = 3, _hit, _acc, _streamAddr, _streamCtr;

    private bool Enabled => (_ctrl & 1) != 0 && (_ctrl & 8) == 0;

    /// <summary>ERR_BADWRITE: escribir en los alias 0x11–0x13 es un fallo de bus.</summary>
    public bool BadWrite(uint a) => a >> 24 is 0x11 or 0x12 or 0x13 && (_ctrl & 2) != 0;

    private int Index(uint a) => (int)((a & 0xFFFFFF) % (uint)chip.Flash.Length);

    /// <summary>Una media palabra de instrucción de la flash y los ciclos que espera (0 si es la palabra de antes).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ushort Fetch16(uint pc, out int stall)
    {
        if (pc >> 2 == _lastWord)
        {
            stall = 0;
            return (ushort)(_lastValue >> (int)(8 * (pc & 2)));
        }
        uint w = Load(pc, out stall);
        return (ushort)(w >> (int)(8 * (pc & 2)));
    }

    /// <summary>La palabra de la flash en <paramref name="a"/> por XIP (de la caché si la tiene) y los ciclos de espera de un fallo.</summary>
    public uint Load(uint a, out int stall)
    {
        uint alias = a >> 24 & 3;
        bool lookup = Enabled && alias < 2, allocate = Enabled && (alias & 1) == 0;
        if (_acc != uint.MaxValue) _acc++;
        uint line = (uint)Index(a) >> 3;
        int set = (int)(line & 1023), i = set * 2, offset = (int)(a & 4);
        int way = !lookup ? -1 : _tag[i] == line + 1 ? 0 : _tag[i + 1] == line + 1 ? 1 : -1;
        uint value;
        if (way >= 0)
        {
            if (_hit != uint.MaxValue) _hit++;
            _way1Last[set] = way == 1;
            stall = 0;
            value = BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan((i + way) * 8 + offset));
        }
        else
        {
            stall = chip.Ssi.XipMissCycles;
            var flashLine = chip.Flash.AsSpan((int)(line << 3), 8);
            value = BinaryPrimitives.ReadUInt32LittleEndian(flashLine[offset..]);
            if (allocate)
            {
                int victim = _way1Last[set] ? 0 : 1;
                _tag[i + victim] = line + 1;
                flashLine.CopyTo(_data.AsSpan((i + victim) * 8));
                _way1Last[set] = victim == 1;
            }
        }
        (_lastWord, _lastValue) = lookup && (way >= 0 || allocate) ? (a >> 2, value) : (uint.MaxValue, 0);
        return value;
    }

    /// <summary>Una escritura en el alias 0x10000000 quita la línea si estaba (la flash no se escribe así); gdb, igual al cargar.</summary>
    public void Written(uint a)
    {
        if (a >> 24 != 0x10) return;
        uint line = (uint)Index(a) >> 3;
        int i = (int)(line & 1023) * 2;
        if (_tag[i] == line + 1) _tag[i] = 0;
        if (_tag[i + 1] == line + 1) _tag[i + 1] = 0;
        _lastWord = uint.MaxValue;
    }

    public void Reset()
    {
        Flush();
        _fifo.Clear();
        (_ctrl, _hit, _acc, _streamAddr, _streamCtr) = (3, 0, 0, 0, 0);
    }

    /// <summary>FLUSH (y flash_flush_cache de la ROM).</summary>
    public void Flush()
    {
        Array.Clear(_tag);
        Array.Clear(_way1Last);
        _lastWord = uint.MaxValue;
    }

    /// <summary>DREQ del flujo: hay palabras en la FIFO.</summary>
    public bool StreamReady => _fifo.Count > 0;

    /// <summary>El flujo trae palabras mientras le quedan y cabe alguna en la FIFO.</summary>
    private void Stream()
    {
        while (_streamCtr > 0 && _fifo.Count < 2)
        {
            _fifo.Enqueue(BinaryPrimitives.ReadUInt32LittleEndian(chip.Flash.AsSpan(Index(_streamAddr) & ~3)));
            _streamAddr += 4;
            _streamCtr--;
        }
    }

    /// <summary>STREAM_FIFO (y XIP_AUX): la palabra más antigua de la FIFO, y el flujo sigue.</summary>
    public uint PopStream()
    {
        if (_fifo.Count == 0) return 0;
        uint v = _fifo.Dequeue();
        Stream();
        return v;
    }

    public uint Read(uint offset)
    {
        switch (offset & 0xFF)
        {
            case 0x00: return _ctrl;
            case 0x08: return 1 | (_fifo.Count == 0 ? 2u : 0) | (_fifo.Count == 2 ? 4u : 0);   // FLUSH_READY, FIFO_EMPTY, FIFO_FULL
            case 0x0C: return _hit;
            case 0x10: return _acc;
            case 0x14: return _streamAddr;
            case 0x18: return _streamCtr;
            case 0x1C: return PopStream();
            default: return 0;
        }
    }

    public void Write(uint offset, uint value)
    {
        switch (offset & 0xFF)
        {
            case 0x00: _ctrl = value & 0xB; break;
            case 0x04: Flush(); break;
            case 0x0C: _hit = 0; break;
            case 0x10: _acc = 0; break;
            case 0x14: _streamAddr = value & ~3u; break;
            case 0x18:
                _streamCtr = value & 0x3FFFFF;
                Stream();
                chip.Dma.Poll();
                break;
        }
    }
}

/// <summary>XIP_AUX (0x50400000): la FIFO del flujo de XIP por el AHB rápido, para el DMA (§2.6.3.4).</summary>
public sealed class RpXipAux(Rp2040Chip chip) : RpPeripheral(chip)
{
    public override void Reset() { }

    public override uint Read(uint offset) => Chip.Xip.PopStream();

    public override uint Peek(uint offset) => 0;

    public override void Write(uint offset, uint value, uint mask) { }
}
