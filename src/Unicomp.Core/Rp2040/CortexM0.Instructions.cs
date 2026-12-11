// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using System.Runtime.CompilerServices;

namespace Unicomp.Core.Rp2040;

/// <summary>Las instrucciones Thumb de ARMv6-M (A5 y A6 de DDI 0419), con los ciclos de la tabla 3-1 de DDI 0484.</summary>
public sealed partial class CortexM0
{
    /// <summary>Direcciones de la ROM por debajo de esta son de la bootrom mínima: el bus las atiende en C# (ver <see cref="IArmBus.RomCall"/>).</summary>
    public const uint RomEnd = 0x4000;

    /// <summary>Para depurar el emulador: se llama antes de cada instrucción con su dirección y su código.</summary>
    public Action<CortexM0, uint, ushort>? Tracer { get; set; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Nz(uint v)
    {
        _n = (int)v < 0;
        _z = v == 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private uint AddWithCarry(uint x, uint y, bool carry)
    {
        ulong r = (ulong)x + y + (carry ? 1u : 0u);
        uint result = (uint)r;
        _c = (r >> 32) != 0;
        _v = ((x ^ result) & (y ^ result)) >> 31 != 0;
        Nz(result);
        return result;
    }

    private void Undefined(ushort op) => Fault($"instrucción indefinida 0x{op:X4} en 0x{_r[15]:X8}");

    /// <summary>Escribe el PC por BX, BLX, POP o LDM (con el cambio de estado: sin el bit 0 es un fallo; una EXC_RETURN vuelve de la excepción).</summary>
    private void BxWritePc(uint target)
    {
        if (_ipsr != 0 && target >= 0xFFFFFFF0)
        {
            ExceptionReturn(target);
            return;
        }
        if ((target & 1) == 0)
        {
            Fault($"salto a 0x{target:X8} sin el bit Thumb");
            return;
        }
        _r[15] = target & ~1u;
    }

    /// <summary>La instrucción de la flash por la caché de XIP: lo que espera un fallo va aparte de lo que cuesta la instrucción.</summary>
    private ushort FetchFlash(uint pc)
    {
        ushort op = _bus.FetchFlash(this, pc, out int stall);
        Cycle += (ulong)stall;
        return op;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Step()
    {
        uint pc = _r[15];
        _instructionPc = pc;
        if (pc < RomEnd)
        {
            // La bootrom mínima: lo que llama a la ROM lo hace el chip, y vuelve como un BX LR.
            int cost = _bus.RomCall(this, pc);
            RomCycles += cost;
            Cycle += (ulong)cost;
            Instructions++;
            return;
        }
        // La búsqueda de instrucciones va directa a la SRAM y a la flash (lo de cada ciclo); el resto, por el bus.
        ushort op = pc - 0x20000000u < (uint)Sram.Length ? System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(Sram.AsSpan((int)(pc - 0x20000000u)))
            : pc - 0x10000000u < 0x01000000u ? FetchFlash(pc)
            : pc >= 0x40000000u ? (ushort)0xDEFE : _bus.Read16(this, pc);
        // Las zonas de periféricos, SIO y PPB son XN (B3.1): buscar ahí una instrucción es un UDF, un HardFault.
        Tracer?.Invoke(this, pc, op);
        uint next = pc + 2;
        _r[15] = next;
        Instructions++;
        ulong cycles = 1;
        // R15 leído en una instrucción vale la dirección de la instrucción + 4.
        uint pcRead = pc + 4;
        switch (op >> 11)
        {
            case 0b00000: // LSL imm
            {
                int imm = op >> 6 & 31, m = op >> 3 & 7, d = op & 7;
                uint x = _r[m];
                if (imm != 0)
                {
                    _c = (x >> (32 - imm) & 1) != 0;
                    x <<= imm;
                }
                _r[d] = x;
                Nz(x);
                break;
            }
            case 0b00001: // LSR imm
            {
                int imm = op >> 6 & 31, m = op >> 3 & 7, d = op & 7;
                uint x = _r[m];
                if (imm == 0)
                {
                    _c = (x >> 31) != 0;
                    x = 0;
                }
                else
                {
                    _c = (x >> (imm - 1) & 1) != 0;
                    x >>= imm;
                }
                _r[d] = x;
                Nz(x);
                break;
            }
            case 0b00010: // ASR imm
            {
                int imm = op >> 6 & 31, m = op >> 3 & 7, d = op & 7;
                int x = (int)_r[m];
                if (imm == 0)
                {
                    _c = x < 0;
                    x >>= 31;
                }
                else
                {
                    _c = (x >> (imm - 1) & 1) != 0;
                    x >>= imm;
                }
                _r[d] = (uint)x;
                Nz((uint)x);
                break;
            }
            case 0b00011: // ADD/SUB reg/imm3
            {
                int d = op & 7, n = op >> 3 & 7, m = op >> 6 & 7;
                uint y = (op & 0x400) != 0 ? (uint)m : _r[m];
                _r[d] = (op & 0x200) != 0 ? AddWithCarry(_r[n], ~y, true) : AddWithCarry(_r[n], y, false);
                break;
            }
            case 0b00100: // MOV imm8
            {
                uint v = (uint)(op & 0xFF);
                _r[op >> 8 & 7] = v;
                Nz(v);
                break;
            }
            case 0b00101: // CMP imm8
                AddWithCarry(_r[op >> 8 & 7], ~(uint)(op & 0xFF), true);
                break;
            case 0b00110: // ADD imm8
            {
                int d = op >> 8 & 7;
                _r[d] = AddWithCarry(_r[d], (uint)(op & 0xFF), false);
                break;
            }
            case 0b00111: // SUB imm8
            {
                int d = op >> 8 & 7;
                _r[d] = AddWithCarry(_r[d], ~(uint)(op & 0xFF), true);
                break;
            }
            case 0b01000:
                if ((op & 0x400) == 0) DataProcessing(op);
                else cycles = SpecialData(op, pcRead);
                break;
            case 0b01001: // LDR literal
            {
                uint a = (pcRead & ~3u) + (uint)(op & 0xFF) * 4;
                _r[op >> 8 & 7] = Load32(a);
                cycles = 2;
                break;
            }
            case 0b01010:
            case 0b01011: // load/store con registro
            {
                uint a = _r[op >> 3 & 7] + _r[op >> 6 & 7];
                int t = op & 7;
                switch (op >> 9 & 7)
                {
                    case 0: Store32(a, _r[t]); break;
                    case 1: Store16(a, _r[t]); break;
                    case 2: Store8(a, _r[t]); break;
                    case 3: _r[t] = (uint)(sbyte)Load8(a); break;
                    case 4: _r[t] = Load32(a); break;
                    case 5: _r[t] = Load16(a); break;
                    case 6: _r[t] = Load8(a); break;
                    default: _r[t] = (uint)(short)Load16(a); break;
                }
                cycles = 2;
                break;
            }
            case 0b01100: Store32(_r[op >> 3 & 7] + (uint)(op >> 6 & 31) * 4, _r[op & 7]); cycles = 2; break;
            case 0b01101: _r[op & 7] = Load32(_r[op >> 3 & 7] + (uint)(op >> 6 & 31) * 4); cycles = 2; break;
            case 0b01110: Store8(_r[op >> 3 & 7] + (uint)(op >> 6 & 31), _r[op & 7]); cycles = 2; break;
            case 0b01111: _r[op & 7] = Load8(_r[op >> 3 & 7] + (uint)(op >> 6 & 31)); cycles = 2; break;
            case 0b10000: Store16(_r[op >> 3 & 7] + (uint)(op >> 6 & 31) * 2, _r[op & 7]); cycles = 2; break;
            case 0b10001: _r[op & 7] = Load16(_r[op >> 3 & 7] + (uint)(op >> 6 & 31) * 2); cycles = 2; break;
            case 0b10010: Store32(_r[13] + (uint)(op & 0xFF) * 4, _r[op >> 8 & 7]); cycles = 2; break;
            case 0b10011: _r[op >> 8 & 7] = Load32(_r[13] + (uint)(op & 0xFF) * 4); cycles = 2; break;
            case 0b10100: _r[op >> 8 & 7] = (pcRead & ~3u) + (uint)(op & 0xFF) * 4; break; // ADR
            case 0b10101: _r[op >> 8 & 7] = _r[13] + (uint)(op & 0xFF) * 4; break; // ADD Rd, SP, imm
            case 0b10110:
            case 0b10111:
                cycles = Misc(op, next);
                break;
            case 0b11000: // STM
            {
                int n = op >> 8 & 7;
                uint a = _r[n], list = (uint)(op & 0xFF);
                if ((a & 3) != 0) { Fault($"STM desalineado en 0x{a:X8}"); break; }
                for (int i = 0; i < 8; i++)
                    if ((list >> i & 1) != 0)
                    {
                        Store32(a, _r[i]);
                        a += 4;
                        cycles++;
                    }
                _r[n] = a;
                break;
            }
            case 0b11001: // LDM
            {
                int n = op >> 8 & 7;
                uint a = _r[n], list = (uint)(op & 0xFF);
                if ((a & 3) != 0) { Fault($"LDM desalineado en 0x{a:X8}"); break; }
                for (int i = 0; i < 8; i++)
                    if ((list >> i & 1) != 0)
                    {
                        _r[i] = Load32(a);
                        a += 4;
                        cycles++;
                    }
                if ((list >> n & 1) == 0) _r[n] = a;
                break;
            }
            case 0b11010:
            case 0b11011: // B cond, UDF, SVC
            {
                int cond = op >> 8 & 0xF;
                if (cond == 0xE)
                {
                    _r[15] = pc;
                    Undefined(op);
                    break;
                }
                if (cond == 0xF)
                {
                    // Un SVC que no puede tomarse ya (PRIMASK o una prioridad que no es mayor) sube a HardFault (B1.5.12).
                    if (Priority(ExcSvc) >= ExecutionPriority())
                    {
                        Fault("SVC sin poder tomarse (PRIMASK o prioridad)");
                        break;
                    }
                    _pending |= 1ul << ExcSvc;
                    _attention = true;
                    break;
                }
                if (Condition(cond))
                {
                    _r[15] = pcRead + (uint)((sbyte)(op & 0xFF) << 1);
                    cycles = 2;
                }
                break;
            }
            case 0b11100: // B
                _r[15] = pcRead + (uint)((op & 0x7FF) << 21 >> 20);
                cycles = 2;
                break;
            case 0b11110: // 32 bits: BL, MSR, MRS, barreras
            {
                ushort op2 = _bus.Read16(this, next);
                _r[15] = next + 2;
                cycles = Wide(op, op2, pc);
                break;
            }
            default: // 0b11101, 0b11111: 32 bits sin definir en ARMv6-M
                _r[15] = pc;
                Undefined(op);
                break;
        }
        Cycle += cycles;
    }

    private bool Condition(int cond) => cond switch
    {
        0 => _z,
        1 => !_z,
        2 => _c,
        3 => !_c,
        4 => _n,
        5 => !_n,
        6 => _v,
        7 => !_v,
        8 => _c && !_z,
        9 => !_c || _z,
        10 => _n == _v,
        11 => _n != _v,
        12 => !_z && _n == _v,
        13 => _z || _n != _v,
        _ => true,
    };

    private void DataProcessing(ushort op)
    {
        int d = op & 7, m = op >> 3 & 7;
        uint x = _r[d], y = _r[m];
        switch (op >> 6 & 15)
        {
            case 0: Nz(_r[d] = x & y); break;
            case 1: Nz(_r[d] = x ^ y); break;
            case 2: _r[d] = ShiftLeft(x, (int)(y & 0xFF)); break;
            case 3: _r[d] = ShiftRight(x, (int)(y & 0xFF)); break;
            case 4: _r[d] = ShiftArith(x, (int)(y & 0xFF)); break;
            case 5: _r[d] = AddWithCarry(x, y, _c); break;
            case 6: _r[d] = AddWithCarry(x, ~y, _c); break;
            case 7: _r[d] = Rotate(x, (int)(y & 0xFF)); break;
            case 8: Nz(x & y); break;
            case 9: _r[d] = AddWithCarry(~y, 0, true); break; // RSB #0
            case 10: AddWithCarry(x, ~y, true); break;
            case 11: AddWithCarry(x, y, false); break;
            case 12: Nz(_r[d] = x | y); break;
            case 13: Nz(_r[d] = x * y); break;
            case 14: Nz(_r[d] = x & ~y); break;
            default: Nz(_r[d] = ~y); break;
        }
    }

    private uint ShiftLeft(uint x, int s)
    {
        if (s == 0) { }
        else if (s < 32) { _c = (x >> (32 - s) & 1) != 0; x <<= s; }
        else if (s == 32) { _c = (x & 1) != 0; x = 0; }
        else { _c = false; x = 0; }
        Nz(x);
        return x;
    }

    private uint ShiftRight(uint x, int s)
    {
        if (s == 0) { }
        else if (s < 32) { _c = (x >> (s - 1) & 1) != 0; x >>= s; }
        else if (s == 32) { _c = (x >> 31) != 0; x = 0; }
        else { _c = false; x = 0; }
        Nz(x);
        return x;
    }

    private uint ShiftArith(uint x, int s)
    {
        if (s == 0) { }
        else if (s < 32) { _c = ((int)x >> (s - 1) & 1) != 0; x = (uint)((int)x >> s); }
        else { _c = (int)x < 0; x = (uint)((int)x >> 31); }
        Nz(x);
        return x;
    }

    private uint Rotate(uint x, int s)
    {
        if (s != 0)
        {
            int r = s & 31;
            if (r != 0) x = BitOperations.RotateRight(x, r);
            _c = (x >> 31) != 0;
        }
        Nz(x);
        return x;
    }

    private ulong SpecialData(ushort op, uint pcRead)
    {
        int m = op >> 3 & 15;
        uint y = m == 15 ? pcRead : _r[m];
        switch (op >> 8 & 3)
        {
            case 0: // ADD (alto)
            {
                int d = (op & 7) | (op >> 4 & 8);
                uint x = d == 15 ? pcRead : _r[d];
                if (d == 15)
                {
                    _r[15] = (x + y) & ~1u;
                    return 2;
                }
                _r[d] = d == 13 ? (x + y) & ~3u : x + y;
                return 1;
            }
            case 1: // CMP (alto)
            {
                int n = (op & 7) | (op >> 4 & 8);
                AddWithCarry(n == 15 ? pcRead : _r[n], ~y, true);
                return 1;
            }
            case 2: // MOV (alto)
            {
                int d = (op & 7) | (op >> 4 & 8);
                if (d == 15)
                {
                    _r[15] = y & ~1u;
                    return 2;
                }
                _r[d] = d == 13 ? y & ~3u : y;
                return 1;
            }
            default: // BX, BLX
                if ((op & 0x80) != 0)
                {
                    _r[14] = (pcRead - 2) | 1;
                    BxWritePc(y);
                }
                else BxWritePc(y);
                return 2;
        }
    }

    private ulong Misc(ushort op, uint next)
    {
        switch (op >> 8 & 0xF)
        {
            case 0x0: // ADD/SUB SP, imm7
            {
                uint imm = (uint)(op & 0x7F) * 4;
                _r[13] = (op & 0x80) != 0 ? _r[13] - imm : _r[13] + imm;
                return 1;
            }
            case 0x2:
            {
                int d = op & 7;
                uint m = _r[op >> 3 & 7];
                _r[d] = (op >> 6 & 3) switch
                {
                    0 => (uint)(short)m,
                    1 => (uint)(sbyte)m,
                    2 => m & 0xFFFF,
                    _ => m & 0xFF,
                };
                return 1;
            }
            case 0x4:
            case 0x5: // PUSH
            {
                uint list = (uint)(op & 0xFF);
                int count = BitOperations.PopCount(list) + ((op & 0x100) != 0 ? 1 : 0);
                uint a = _r[13] - (uint)count * 4;
                if (_bus.Faults(a)) { Fault($"PUSH a 0x{a:X8}, que no es memoria"); return 1; }
                uint at = a;
                for (int i = 0; i < 8; i++)
                    if ((list >> i & 1) != 0) { Store32(at, _r[i]); at += 4; }
                if ((op & 0x100) != 0) Store32(at, _r[14]);
                _r[13] = a;
                return 1 + (ulong)count;
            }
            case 0x6: // CPS
                if ((op & 0xFFEF) == 0xB662)
                {
                    // Sin privilegio, CPS no hace nada (B4.2.1).
                    if (_ipsr != 0 || !_npriv) _primask = (op & 0x10) != 0;
                    _attention = true;
                    return 1;
                }
                break;
            case 0xA: // REV, REV16, REVSH
            {
                int d = op & 7;
                uint m = _r[op >> 3 & 7];
                switch (op >> 6 & 3)
                {
                    case 0: _r[d] = BinaryPrimitivesReverse(m); return 1;
                    case 1: _r[d] = (m >> 8 & 0x00FF00FF) | (m << 8 & 0xFF00FF00); return 1;
                    case 3: _r[d] = (uint)(short)(((m & 0xFF) << 8) | (m >> 8 & 0xFF)); return 1;
                }
                break;
            }
            case 0xC:
            case 0xD: // POP
            {
                uint list = (uint)(op & 0xFF);
                uint a = _r[13];
                if ((a & 3) != 0) { Fault($"POP desalineado en 0x{a:X8}"); return 1; }
                ulong cycles = 1;
                for (int i = 0; i < 8; i++)
                    if ((list >> i & 1) != 0) { _r[i] = Load32(a); a += 4; cycles++; }
                if ((op & 0x100) != 0)
                {
                    uint target = Load32(a);
                    a += 4;
                    _r[13] = a;
                    BxWritePc(target);
                    return cycles + 2;
                }
                _r[13] = a;
                return cycles;
            }
            case 0xE: // BKPT
                _r[15] = next - 2;
                if (DebuggerAttached)
                {
                    AtBreak = true;
                    _stop = true;
                    _attention = true;
                }
                else Fault($"BKPT #{op & 0xFF} sin depurador");
                return 1;
            case 0xF: // pistas: NOP, YIELD, WFE, WFI, SEV
                switch (op & 0xFF)
                {
                    case 0x00: case 0x10: return 1;
                    case 0x20: Sleep(false); return 2;
                    case 0x30: Sleep(true); return 2;
                    case 0x40: SendEvent?.Invoke(this); return 1;
                }
                if ((op & 0xF) == 0) return 1;
                break;
        }
        _r[15] = next - 2;
        Undefined(op);
        return 1;
    }

    /// <summary>SEV: el evento llega a los dos núcleos (el chip lo reparte).</summary>
    public Action<CortexM0>? SendEvent { get; set; }

    /// <summary>Quien ejecutó SEV también ve su evento (B1.5.18: SEV pone el registro de eventos de todos los procesadores).</summary>
    public void SetOwnEvent() => _event = true;

    private static uint BinaryPrimitivesReverse(uint v) => System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(v);

    private ulong Wide(ushort op, ushort op2, uint pc)
    {
        // BL
        if ((op2 & 0xD000) == 0xD000)
        {
            uint s = (uint)(op >> 10 & 1), j1 = (uint)(op2 >> 13 & 1), j2 = (uint)(op2 >> 11 & 1);
            uint i1 = ~(j1 ^ s) & 1, i2 = ~(j2 ^ s) & 1;
            uint imm = s << 24 | i1 << 23 | i2 << 22 | (uint)(op & 0x3FF) << 12 | (uint)(op2 & 0x7FF) << 1;
            int offset = (int)(imm << 7) >> 7;
            _r[14] = (pc + 4) | 1;
            _r[15] = (uint)(pc + 4 + offset);
            return 3;
        }
        // MSR
        if ((op & 0xFFF0) == 0xF380 && (op2 & 0xFF00) == 0x8800)
        {
            WriteSpecial(op2 & 0xFF, _r[op & 0xF]);
            return 3;
        }
        // MRS
        if (op == 0xF3EF && (op2 & 0xF000) == 0x8000)
        {
            _r[op2 >> 8 & 0xF] = ReadSpecial(op2 & 0xFF);
            return 3;
        }
        // DSB, DMB, ISB
        if (op == 0xF3BF && (op2 & 0xFF00) == 0x8F00 && (op2 >> 4 & 0xF) is 4 or 5 or 6) return 3;
        _r[15] = pc;
        Undefined(op);
        return 1;
    }

    // Sin privilegio, MSP, PSP y PRIMASK se leen como 0 (B4.2.2).
    private uint ReadSpecial(int sysm) => sysm switch
    {
        0 or 1 or 2 or 3 => (Xpsr & 0xF0000000u) | ((sysm & 1) != 0 ? (uint)_ipsr : 0),
        5 => (uint)_ipsr,
        6 => 0,
        7 => (uint)_ipsr,
        8 => _ipsr != 0 || !_npriv ? Msp : 0,
        9 => _ipsr != 0 || !_npriv ? Psp : 0,
        16 => (_ipsr != 0 || !_npriv) && _primask ? 1u : 0,
        20 => Control,
        _ => 0,
    };

    private void WriteSpecial(int sysm, uint v)
    {
        bool privileged = _ipsr != 0 || !_npriv;
        switch (sysm)
        {
            case 0 or 1 or 2 or 3:
                (_n, _z, _c, _v) = ((v & 1u << 31) != 0, (v & 1u << 30) != 0, (v & 1u << 29) != 0, (v & 1u << 28) != 0);
                break;
            case 8 when privileged:
                if (_ipsr == 0 && _spsel) _msp = v & ~3u;
                else _r[13] = v & ~3u;
                break;
            case 9 when privileged:
                if (_ipsr == 0 && _spsel) _r[13] = v & ~3u;
                else _psp = v & ~3u;
                break;
            case 16 when privileged:
                _primask = (v & 1) != 0;
                _attention = true;
                break;
            case 20 when privileged:
            {
                bool spsel = (v & 2) != 0;
                if (_ipsr == 0 && spsel != _spsel)
                {
                    if (spsel) (_msp, _r[13]) = (_r[13], _psp);
                    else (_psp, _r[13]) = (_r[13], _msp);
                }
                if (_ipsr == 0) _spsel = spsel;
                _npriv = (v & 1) != 0;
                break;
            }
        }
    }
}
