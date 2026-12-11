// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Avr;

public sealed partial class AvrCore
{
    private enum Op : byte
    {
        Illegal, Nop, Movw, Muls, Mulsu, Fmul, Fmuls, Fmulsu, Cpc, Sbc, Add, Cpse, Cp, Sub, Adc, And, Eor, Or, Mov,
        Cpi, Sbci, Subi, Ori, Andi, Ldd, Std, Lds, Sts, LdZinc, LdZdec, Lpm, LpmInc, Elpm, ElpmInc, LdYinc, LdYdec, LdX, LdXinc, LdXdec, Pop,
        StZinc, StZdec, StYinc, StYdec, StX, StXinc, StXdec, Push, Com, Neg, Swap, Inc, Asr, Lsr, Ror, Dec, Bset, Bclr, Ret, Reti,
        Sleep, Break, Wdr, Lpm0, Elpm0, Spm, Ijmp, Eijmp, Icall, Eicall, Jmp, Call, Adiw, Sbiw, Cbi, Sbic, Sbi, Sbis, Mul, In, Out,
        Rjmp, Rcall, Ldi, Brbs, Brbc, Bld, Bst, Sbrc, Sbrs,
    }

    /// <summary>Una palabra de la flash decodificada: operación y operandos (d, r o el bit; K, la constante, el salto o la 2.ª palabra).</summary>
    private struct Inst
    {
        public Op Op;
        public byte D;
        public byte R;
        public int K;
    }

    private void Decode()
    {
        for (int i = 0; i < Flash.Length; i++) _code[i] = DecodeWord(Flash[i], i + 1 < Flash.Length ? Flash[i + 1] : (ushort)0);
    }

    internal void DecodeFlashPage(int first, int words)
    {
        // La palabra anterior puede ser JMP/CALL/LDS/STS y guardar el segundo operando de esta página.
        for (int n = Math.Max(0, first - 1); n < Math.Min(Flash.Length, first + words); n++)
            _code[n] = DecodeWord(Flash[n], n + 1 < Flash.Length ? Flash[n + 1] : (ushort)0);
    }

    /// <summary>La instrucción en <paramref name="pc"/> ocupa dos palabras (LDS, STS, JMP, CALL): un salto condicional la salta entera.</summary>
    private bool TwoWords(int pc) => (uint)pc < (uint)_code.Length && _code[pc].Op is Op.Lds or Op.Sts or Op.Jmp or Op.Call;

    /// <summary>Si la instrucción en <paramref name="pc"/> es de dos palabras.</summary>
    public bool IsTwoWord(int pc) => TwoWords(pc);

    private static Inst I(Op op, int d = 0, int r = 0, int k = 0) => new() { Op = op, D = (byte)d, R = (byte)r, K = k };

    private static Inst DecodeWord(ushort w, ushort next)
    {
        int d5 = (w >> 4) & 0x1F, r5 = (w & 0xF) | ((w >> 5) & 0x10), d4 = 16 + ((w >> 4) & 0xF), k8 = (w & 0xF) | ((w >> 4) & 0xF0);
        switch (w >> 12)
        {
            case 0x0:
                switch ((w >> 10) & 3)
                {
                    case 0:
                        if (w == 0) return I(Op.Nop);
                        switch ((w >> 8) & 3)
                        {
                            case 1: return I(Op.Movw, ((w >> 4) & 0xF) * 2, (w & 0xF) * 2);
                            case 2: return I(Op.Muls, d4, 16 + (w & 0xF));
                            case 3:
                                int d3 = 16 + ((w >> 4) & 7), r3 = 16 + (w & 7);
                                return ((w >> 7) & 1, (w >> 3) & 1) switch
                                {
                                    (0, 0) => I(Op.Mulsu, d3, r3),
                                    (0, 1) => I(Op.Fmul, d3, r3),
                                    (1, 0) => I(Op.Fmuls, d3, r3),
                                    _ => I(Op.Fmulsu, d3, r3),
                                };
                            default: return I(Op.Illegal);
                        }
                    case 1: return I(Op.Cpc, d5, r5);
                    case 2: return I(Op.Sbc, d5, r5);
                    default: return I(Op.Add, d5, r5);
                }
            case 0x1: return I(((w >> 10) & 3) switch { 0 => Op.Cpse, 1 => Op.Cp, 2 => Op.Sub, _ => Op.Adc }, d5, r5);
            case 0x2: return I(((w >> 10) & 3) switch { 0 => Op.And, 1 => Op.Eor, 2 => Op.Or, _ => Op.Mov }, d5, r5);
            case 0x3: return I(Op.Cpi, d4, 0, k8);
            case 0x4: return I(Op.Sbci, d4, 0, k8);
            case 0x5: return I(Op.Subi, d4, 0, k8);
            case 0x6: return I(Op.Ori, d4, 0, k8);
            case 0x7: return I(Op.Andi, d4, 0, k8);
            case 0x8:
            case 0xA:
            {
                int q = (w & 7) | ((w >> 7) & 0x18) | ((w >> 8) & 0x20);
                bool y = (w & 8) != 0;
                return I((w & 0x200) != 0 ? Op.Std : Op.Ldd, d5, y ? 28 : 30, q);
            }
            case 0x9: return Decode9(w, next, d5, r5);
            case 0xB: return I((w & 0x800) != 0 ? Op.Out : Op.In, d5, 0, (w & 0xF) | ((w >> 5) & 0x30));
            case 0xC: return I(Op.Rjmp, 0, 0, (w & 0x800) != 0 ? (w & 0xFFF) - 0x1000 : w & 0xFFF);
            case 0xD: return I(Op.Rcall, 0, 0, (w & 0x800) != 0 ? (w & 0xFFF) - 0x1000 : w & 0xFFF);
            case 0xE: return I(Op.Ldi, d4, 0, k8);
            default:
            {
                int b = w & 7;
                switch ((w >> 9) & 7)
                {
                    case 0:
                    case 1:
                    case 2:
                    case 3:
                        int k7 = (w >> 3) & 0x7F;
                        return I((w & 0x400) != 0 ? Op.Brbc : Op.Brbs, b, 0, k7 >= 64 ? k7 - 128 : k7);
                    case 4: return (w & 8) == 0 ? I(Op.Bld, d5, b) : I(Op.Illegal);
                    case 5: return (w & 8) == 0 ? I(Op.Bst, d5, b) : I(Op.Illegal);
                    case 6: return (w & 8) == 0 ? I(Op.Sbrc, d5, b) : I(Op.Illegal);
                    default: return (w & 8) == 0 ? I(Op.Sbrs, d5, b) : I(Op.Illegal);
                }
            }
        }
    }

    private static Inst Decode9(ushort w, ushort next, int d5, int r5)
    {
        switch ((w >> 8) & 0xF)
        {
            case 0x0:
            case 0x1:
                return (w & 0xF) switch
                {
                    0x0 => I(Op.Lds, d5, 0, next),
                    0x1 => I(Op.LdZinc, d5),
                    0x2 => I(Op.LdZdec, d5),
                    0x4 => I(Op.Lpm, d5),
                    0x5 => I(Op.LpmInc, d5),
                    0x6 => I(Op.Elpm, d5),
                    0x7 => I(Op.ElpmInc, d5),
                    0x9 => I(Op.LdYinc, d5),
                    0xA => I(Op.LdYdec, d5),
                    0xC => I(Op.LdX, d5),
                    0xD => I(Op.LdXinc, d5),
                    0xE => I(Op.LdXdec, d5),
                    0xF => I(Op.Pop, d5),
                    _ => I(Op.Illegal),
                };
            case 0x2:
            case 0x3:
                return (w & 0xF) switch
                {
                    0x0 => I(Op.Sts, d5, 0, next),
                    0x1 => I(Op.StZinc, d5),
                    0x2 => I(Op.StZdec, d5),
                    0x9 => I(Op.StYinc, d5),
                    0xA => I(Op.StYdec, d5),
                    0xC => I(Op.StX, d5),
                    0xD => I(Op.StXinc, d5),
                    0xE => I(Op.StXdec, d5),
                    0xF => I(Op.Push, d5),
                    _ => I(Op.Illegal),
                };
            case 0x4:
            case 0x5:
                switch (w & 0xF)
                {
                    case 0x0: return I(Op.Com, d5);
                    case 0x1: return I(Op.Neg, d5);
                    case 0x2: return I(Op.Swap, d5);
                    case 0x3: return I(Op.Inc, d5);
                    case 0x5: return I(Op.Asr, d5);
                    case 0x6: return I(Op.Lsr, d5);
                    case 0x7: return I(Op.Ror, d5);
                    case 0xA: return I(Op.Dec, d5);
                    case 0xC:
                    case 0xD: return I(Op.Jmp, 0, 0, (((w >> 3) & 0x3E) | (w & 1)) << 16 | next);
                    case 0xE:
                    case 0xF: return I(Op.Call, 0, 0, (((w >> 3) & 0x3E) | (w & 1)) << 16 | next);
                    case 0x8:
                        if ((w & 0x100) == 0) return I((w & 0x80) != 0 ? Op.Bclr : Op.Bset, (w >> 4) & 7);
                        return w switch
                        {
                            0x9508 => I(Op.Ret),
                            0x9518 => I(Op.Reti),
                            0x9588 => I(Op.Sleep),
                            0x9598 => I(Op.Break),
                            0x95A8 => I(Op.Wdr),
                            0x95C8 => I(Op.Lpm0),
                            0x95D8 => I(Op.Elpm0),
                            0x95E8 => I(Op.Spm),
                            0x95F8 => I(Op.Spm, 1),
                            _ => I(Op.Illegal),
                        };
                    case 0x9:
                        return w switch
                        {
                            0x9409 => I(Op.Ijmp),
                            0x9419 => I(Op.Eijmp),
                            0x9509 => I(Op.Icall),
                            0x9519 => I(Op.Eicall),
                            _ => I(Op.Illegal),
                        };
                    default: return I(Op.Illegal);
                }
            case 0x6: return I(Op.Adiw, 24 + ((w >> 4) & 3) * 2, 0, (w & 0xF) | ((w >> 2) & 0x30));
            case 0x7: return I(Op.Sbiw, 24 + ((w >> 4) & 3) * 2, 0, (w & 0xF) | ((w >> 2) & 0x30));
            case 0x8: return I(Op.Cbi, (w >> 3) & 0x1F, w & 7);
            case 0x9: return I(Op.Sbic, (w >> 3) & 0x1F, w & 7);
            case 0xA: return I(Op.Sbi, (w >> 3) & 0x1F, w & 7);
            case 0xB: return I(Op.Sbis, (w >> 3) & 0x1F, w & 7);
            default: return I(Op.Mul, d5, r5);
        }
    }

    // ── Banderas ──────────────────────────────────────────────────────────────────────────────────────────────────────────────

    private const byte Arith = FlagH | FlagS | FlagV | FlagN | FlagZ | FlagC;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private void FlagsAdd(int d, int r, int res)
    {
        int carries = (d & r) | (r & ~res) | (~res & d);
        int over = ((d & r & ~res) | (~d & ~r & res)) & 0x80;
        int f = _sreg & ~Arith;
        if ((carries & 0x08) != 0) f |= FlagH;
        if ((carries & 0x80) != 0) f |= FlagC;
        if (over != 0) f |= FlagV;
        if ((res & 0x80) != 0) f |= FlagN;
        if ((res & 0xFF) == 0) f |= FlagZ;
        _sreg = (byte)(Signed(f));
    }

    /// <summary>Resta; con <paramref name="keepZ"/> (SBC, SBCI, CPC) Z solo sigue a 1 si ya lo estaba.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private void FlagsSub(int d, int r, int res, bool keepZ)
    {
        int borrows = (~d & r) | (r & res) | (res & ~d);
        int over = ((d & ~r & ~res) | (~d & r & res)) & 0x80;
        int f = _sreg & ~Arith;
        if ((borrows & 0x08) != 0) f |= FlagH;
        if ((borrows & 0x80) != 0) f |= FlagC;
        if (over != 0) f |= FlagV;
        if ((res & 0x80) != 0) f |= FlagN;
        if ((res & 0xFF) == 0 && (!keepZ || (_sreg & FlagZ) != 0)) f |= FlagZ;
        _sreg = (byte)Signed(f);
    }

    /// <summary>N, Z y S con V a 0 (las lógicas).</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private void FlagsLogic(int res)
    {
        int f = _sreg & ~(FlagS | FlagV | FlagN | FlagZ);
        if ((res & 0x80) != 0) f |= FlagN;
        if ((res & 0xFF) == 0) f |= FlagZ;
        _sreg = (byte)Signed(f);
    }

    /// <summary>S = N ⊕ V.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static int Signed(int f) => ((f & FlagN) != 0) ^ ((f & FlagV) != 0) ? f | FlagS : f & ~FlagS;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private void FlagsShift(int res, bool carry)
    {
        int f = _sreg & ~(FlagS | FlagV | FlagN | FlagZ | FlagC);
        if (carry) f |= FlagC;
        if ((res & 0x80) != 0) f |= FlagN;
        if ((res & 0xFF) == 0) f |= FlagZ;
        if (((f & FlagN) != 0) ^ carry) f |= FlagV;
        _sreg = (byte)Signed(f);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private void FlagsMul(int product)
    {
        int f = _sreg & ~(FlagZ | FlagC);
        if ((product & 0x8000) != 0) f |= FlagC;
        if ((product & 0xFFFF) == 0) f |= FlagZ;
        _sreg = (byte)f;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private void FlagsFmul(int product)
    {
        int f = _sreg & ~(FlagZ | FlagC);
        if ((product & 0x8000) != 0) f |= FlagC;
        if (((product << 1) & 0xFFFF) == 0) f |= FlagZ;
        _sreg = (byte)f;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private int Word(int r) => Data[r] | Data[r + 1] << 8;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private void SetWord(int r, int v)
    {
        Data[r] = (byte)v;
        Data[r + 1] = (byte)(v >> 8);
    }

    private byte FlashByte(int z) => SelfProgramming?.ReadSpecial(_pc - 1, z) ??
        ((uint)(z >> 1) < (uint)Flash.Length ? (byte)((z & 1) == 0 ? Flash[z >> 1] : Flash[z >> 1] >> 8) : (byte)0xFF);

    /// <summary>RAMPZ (0x5B) en los chips de más de 64 KiB; 0 en el resto.</summary>
    private int Rampz => _pc22 ? Data[0x5B] : 0;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private void Skip()
    {
        int n = TwoWords(_pc) ? 2 : 1;
        _pc += n;
        _cycle += (ulong)n;
    }

    // ── Ejecución ─────────────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Ejecuta instrucciones hasta <paramref name="limit"/> o hasta que algo pida atención (una interrupción, un evento antes, SLEEP, SEI,
    /// RETI, una parada); con <paramref name="single"/>, solo una. Todo en un método: el despacho es lo que más pesa del emulador.
    /// </summary>
    // Optimizado desde la primera llamada: con la compilación por niveles el despacho se quedaba en el código instrumentado y corría a la mitad.
    [System.Runtime.CompilerServices.SkipLocalsInit]
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    private void Execute(ulong limit, bool single)
    {
        byte[] r = Data;
        Inst[] code = _code;
        _attention = false;
        do
        {
        _irqBlock = false;
        // El PC tiene los bits justos de la flash: un salto o un RET fuera de ella da la vuelta, como en el chip.
        _pc &= code.Length - 1;
        if (SelfProgramming is { RwwBlocked: true } spm && _pc * 2 < spm.NrwwStart)
            throw new InvalidOperationException("La sección RWW de flash está bloqueada: el cargador debe ejecutar RWWSRE antes de leerla o saltar a ella.");
        ref readonly Inst i = ref code[_pc];
        int d = i.D;
        _pc++;
        _instructions++;
        switch (i.Op)
        {
            case Op.Nop: _cycle++; break;
            case Op.Movw:
                r[d] = r[i.R];
                r[d + 1] = r[i.R + 1];
                _cycle++;
                break;
            case Op.Muls:
            {
                int p = (sbyte)r[d] * (sbyte)r[i.R];
                SetWord(0, p);
                FlagsMul(p);
                _cycle += 2;
                break;
            }
            case Op.Mulsu:
            {
                int p = (sbyte)r[d] * r[i.R];
                SetWord(0, p);
                FlagsMul(p);
                _cycle += 2;
                break;
            }
            case Op.Fmul:
            {
                int p = r[d] * r[i.R];
                SetWord(0, p << 1);
                FlagsFmul(p);
                _cycle += 2;
                break;
            }
            case Op.Fmuls:
            {
                int p = (sbyte)r[d] * (sbyte)r[i.R];
                SetWord(0, p << 1);
                FlagsFmul(p);
                _cycle += 2;
                break;
            }
            case Op.Fmulsu:
            {
                int p = (sbyte)r[d] * r[i.R];
                SetWord(0, p << 1);
                FlagsFmul(p);
                _cycle += 2;
                break;
            }
            case Op.Cpc:
            {
                int a = r[d], b = r[i.R], res = a - b - (_sreg & FlagC);
                FlagsSub(a, b, res, true);
                _cycle++;
                break;
            }
            case Op.Sbc:
            {
                int a = r[d], b = r[i.R], res = a - b - (_sreg & FlagC);
                FlagsSub(a, b, res, true);
                r[d] = (byte)res;
                _cycle++;
                break;
            }
            case Op.Add:
            {
                int a = r[d], b = r[i.R], res = a + b;
                FlagsAdd(a, b, res);
                r[d] = (byte)res;
                _cycle++;
                break;
            }
            case Op.Adc:
            {
                int a = r[d], b = r[i.R], res = a + b + (_sreg & FlagC);
                FlagsAdd(a, b, res);
                r[d] = (byte)res;
                _cycle++;
                break;
            }
            case Op.Cpse:
                _cycle++;
                if (r[d] == r[i.R]) Skip();
                break;
            case Op.Cp:
            {
                int a = r[d], b = r[i.R];
                FlagsSub(a, b, a - b, false);
                _cycle++;
                break;
            }
            case Op.Sub:
            {
                int a = r[d], b = r[i.R], res = a - b;
                FlagsSub(a, b, res, false);
                r[d] = (byte)res;
                _cycle++;
                break;
            }
            case Op.And:
                r[d] &= r[i.R];
                FlagsLogic(r[d]);
                _cycle++;
                break;
            case Op.Eor:
                r[d] ^= r[i.R];
                FlagsLogic(r[d]);
                _cycle++;
                break;
            case Op.Or:
                r[d] |= r[i.R];
                FlagsLogic(r[d]);
                _cycle++;
                break;
            case Op.Mov:
                r[d] = r[i.R];
                _cycle++;
                break;
            case Op.Cpi:
            {
                int a = r[d];
                FlagsSub(a, i.K, a - i.K, false);
                _cycle++;
                break;
            }
            case Op.Sbci:
            {
                int a = r[d], res = a - i.K - (_sreg & FlagC);
                FlagsSub(a, i.K, res, true);
                r[d] = (byte)res;
                _cycle++;
                break;
            }
            case Op.Subi:
            {
                int a = r[d], res = a - i.K;
                FlagsSub(a, i.K, res, false);
                r[d] = (byte)res;
                _cycle++;
                break;
            }
            case Op.Ori:
                r[d] |= (byte)i.K;
                FlagsLogic(r[d]);
                _cycle++;
                break;
            case Op.Andi:
                r[d] &= (byte)i.K;
                FlagsLogic(r[d]);
                _cycle++;
                break;
            case Op.Ldd:
                _cycle += 2;
                r[d] = Read((Word(i.R) + i.K) & 0xFFFF);
                break;
            case Op.Std:
                _cycle += 2;
                Write((Word(i.R) + i.K) & 0xFFFF, r[d]);
                break;
            case Op.Lds:
                _pc++;
                _cycle += 2;
                r[d] = Read(i.K);
                break;
            case Op.Sts:
                _pc++;
                _cycle += 2;
                Write(i.K, r[d]);
                break;
            case Op.LdZinc: _cycle += 2; LoadPost(d, 30, 1); break;
            case Op.LdZdec: _cycle += 2; LoadPre(d, 30, -1); break;
            case Op.LdYinc: _cycle += 2; LoadPost(d, 28, 1); break;
            case Op.LdYdec: _cycle += 2; LoadPre(d, 28, -1); break;
            case Op.LdX: _cycle += 2; r[d] = Read(Word(26)); break;
            case Op.LdXinc: _cycle += 2; LoadPost(d, 26, 1); break;
            case Op.LdXdec: _cycle += 2; LoadPre(d, 26, -1); break;
            case Op.StZinc: _cycle += 2; StorePost(d, 30); break;
            case Op.StZdec: _cycle += 2; StorePre(d, 30); break;
            case Op.StYinc: _cycle += 2; StorePost(d, 28); break;
            case Op.StYdec: _cycle += 2; StorePre(d, 28); break;
            case Op.StX: _cycle += 2; Write(Word(26), r[d]); break;
            case Op.StXinc: _cycle += 2; StorePost(d, 26); break;
            case Op.StXdec: _cycle += 2; StorePre(d, 26); break;
            case Op.Lpm:
                r[d] = FlashByte(Word(30));
                _cycle += 3;
                break;
            case Op.LpmInc:
            {
                int z = Word(30);
                r[d] = FlashByte(z);
                SetWord(30, z + 1);
                _cycle += 3;
                break;
            }
            case Op.Lpm0:
                r[0] = FlashByte(Word(30));
                _cycle += 3;
                break;
            case Op.Elpm:
                r[d] = FlashByte(Rampz << 16 | Word(30));
                _cycle += 3;
                break;
            case Op.Elpm0:
                r[0] = FlashByte(Rampz << 16 | Word(30));
                _cycle += 3;
                break;
            case Op.ElpmInc:
            {
                int z = Rampz << 16 | Word(30);
                r[d] = FlashByte(z);
                z++;
                SetWord(30, z);
                if (_pc22) WriteIo(0x5B, (byte)(z >> 16));
                _cycle += 3;
                break;
            }
            case Op.Pop:
                _cycle += 2;
                r[d] = Pop();
                break;
            case Op.Push:
                _cycle += 2;
                Push(r[d]);
                break;
            case Op.Com:
            {
                int res = 0xFF - r[d];
                r[d] = (byte)res;
                int f = (_sreg & ~(FlagS | FlagV | FlagN | FlagZ)) | FlagC;
                if ((res & 0x80) != 0) f |= FlagN;
                if (res == 0) f |= FlagZ;
                _sreg = (byte)Signed(f);
                _cycle++;
                break;
            }
            case Op.Neg:
            {
                int a = r[d], res = (0 - a) & 0xFF;
                r[d] = (byte)res;
                int f = _sreg & ~Arith;
                if (((res | a) & 0x08) != 0) f |= FlagH;
                if (res == 0x80) f |= FlagV;
                if (res != 0) f |= FlagC;
                if ((res & 0x80) != 0) f |= FlagN;
                if (res == 0) f |= FlagZ;
                _sreg = (byte)Signed(f);
                _cycle++;
                break;
            }
            case Op.Swap:
                r[d] = (byte)((r[d] << 4) | (r[d] >> 4));
                _cycle++;
                break;
            case Op.Inc:
            {
                int res = (r[d] + 1) & 0xFF;
                r[d] = (byte)res;
                int f = _sreg & ~(FlagS | FlagV | FlagN | FlagZ);
                if (res == 0x80) f |= FlagV;
                if ((res & 0x80) != 0) f |= FlagN;
                if (res == 0) f |= FlagZ;
                _sreg = (byte)Signed(f);
                _cycle++;
                break;
            }
            case Op.Dec:
            {
                int res = (r[d] - 1) & 0xFF;
                r[d] = (byte)res;
                int f = _sreg & ~(FlagS | FlagV | FlagN | FlagZ);
                if (res == 0x7F) f |= FlagV;
                if ((res & 0x80) != 0) f |= FlagN;
                if (res == 0) f |= FlagZ;
                _sreg = (byte)Signed(f);
                _cycle++;
                break;
            }
            case Op.Asr:
            {
                int a = r[d], res = (a >> 1) | (a & 0x80);
                r[d] = (byte)res;
                FlagsShift(res, (a & 1) != 0);
                _cycle++;
                break;
            }
            case Op.Lsr:
            {
                int a = r[d], res = a >> 1;
                r[d] = (byte)res;
                FlagsShift(res, (a & 1) != 0);
                _cycle++;
                break;
            }
            case Op.Ror:
            {
                int a = r[d], res = (a >> 1) | ((_sreg & FlagC) << 7);
                r[d] = (byte)res;
                FlagsShift(res, (a & 1) != 0);
                _cycle++;
                break;
            }
            case Op.Bset:
                // Tras cada SEI va una instrucción más antes de la primera interrupción, aunque I ya estuviera a 1.
                if (d == 7) _irqBlock = _attention = true;
                _sreg |= (byte)(1 << d);
                _cycle++;
                break;
            case Op.Bclr:
                _sreg &= (byte)~(1 << d);
                _cycle++;
                break;
            case Op.Ret:
                _pc = PopPc();
                _cycle += _pc22 ? 5u : 4u;
                break;
            case Op.Reti:
                _pc = PopPc();
                _sreg |= FlagI;
                _irqBlock = _attention = true;
                _cycle += _pc22 ? 5u : 4u;
                break;
            case Op.Sleep:
                _cycle++;
                if (SleepEnabled())
                {
                    _sleeping = _attention = true;
                    _sleptAt = _cycle;
                    SleepChanged?.Invoke(true);
                }
                break;
            case Op.Break:
                // Sin depurador conectado, BREAK es un NOP (así lo hace el chip con OCDEN sin programar).
                _cycle++;
                break;
            case Op.Wdr:
                _cycle++;
                WatchdogReset?.Invoke();
                break;
            case Op.Spm:
            {
                int z = Rampz << 16 | Word(30);
                SelfProgramming?.Execute(_pc - 1, z, (ushort)Word(0));
                if (d != 0)
                {
                    z = (z + 2) & (Flash.Length * 2 - 1);
                    SetWord(30, z);
                    if (_pc22) WriteIo(0x5B, (byte)(z >> 16));
                }
                _cycle += 4;
                // NRWW detiene la CPU entre instrucciones, pero deja correr los periféricos.
                _attention = true;
                break;
            }
            case Op.Ijmp:
                _pc = Word(30);
                _cycle += 2;
                break;
            case Op.Eijmp:
                _pc = Data[0x5C] << 16 | Word(30);
                _cycle += 2;
                break;
            case Op.Icall:
                PushPc(_pc);
                _pc = Word(30);
                _cycle += _pc22 ? 4u : 3u;
                break;
            case Op.Eicall:
                PushPc(_pc);
                _pc = Data[0x5C] << 16 | Word(30);
                _cycle += 4;
                break;
            case Op.Jmp:
                _pc = i.K;
                _cycle += 3;
                break;
            case Op.Call:
                PushPc(_pc + 1);
                _pc = i.K;
                _cycle += _pc22 ? 5u : 4u;
                break;
            case Op.Adiw:
            {
                int a = Word(d), res = (a + i.K) & 0xFFFF;
                SetWord(d, res);
                int f = _sreg & ~(FlagS | FlagV | FlagN | FlagZ | FlagC);
                if ((a & 0x8000) == 0 && (res & 0x8000) != 0) f |= FlagV;
                if ((a & 0x8000) != 0 && (res & 0x8000) == 0) f |= FlagC;
                if ((res & 0x8000) != 0) f |= FlagN;
                if (res == 0) f |= FlagZ;
                _sreg = (byte)Signed(f);
                _cycle += 2;
                break;
            }
            case Op.Sbiw:
            {
                int a = Word(d), res = (a - i.K) & 0xFFFF;
                SetWord(d, res);
                int f = _sreg & ~(FlagS | FlagV | FlagN | FlagZ | FlagC);
                if ((a & 0x8000) != 0 && (res & 0x8000) == 0) f |= FlagV;
                if ((a & 0x8000) == 0 && (res & 0x8000) != 0) f |= FlagC;
                if ((res & 0x8000) != 0) f |= FlagN;
                if (res == 0) f |= FlagZ;
                _sreg = (byte)Signed(f);
                _cycle += 2;
                break;
            }
            case Op.Cbi:
            {
                int a = IoStart + d, bit = 1 << i.R;
                _cycle += 2;
                // Los registros de banderas y PINx: SBI y CBI tocan solo su bit (escribir 0 no hace nada).
                WriteIo(a, _writeOne[a] ? (byte)0 : (byte)(ReadIo(a) & ~bit));
                break;
            }
            case Op.Sbi:
            {
                int a = IoStart + d, bit = 1 << i.R;
                _cycle += 2;
                WriteIo(a, _writeOne[a] ? (byte)bit : (byte)(ReadIo(a) | bit));
                break;
            }
            case Op.Sbic:
                _cycle++;
                if ((ReadIo(IoStart + d) & (1 << i.R)) == 0) Skip();
                break;
            case Op.Sbis:
                _cycle++;
                if ((ReadIo(IoStart + d) & (1 << i.R)) != 0) Skip();
                break;
            case Op.Mul:
            {
                int p = r[d] * r[i.R];
                SetWord(0, p);
                FlagsMul(p);
                _cycle += 2;
                break;
            }
            case Op.In:
                _cycle++;
                r[d] = ReadIo(IoStart + i.K);
                break;
            case Op.Out:
                _cycle++;
                WriteIo(IoStart + i.K, r[d]);
                break;
            case Op.Rjmp:
                _pc = (_pc + i.K) & (Flash.Length - 1);
                _cycle += 2;
                break;
            case Op.Rcall:
                PushPc(_pc);
                _pc = (_pc + i.K) & (Flash.Length - 1);
                _cycle += _pc22 ? 4u : 3u;
                break;
            case Op.Ldi:
                r[d] = (byte)i.K;
                _cycle++;
                break;
            case Op.Brbs:
                if ((_sreg & (1 << d)) != 0)
                {
                    _pc += i.K;
                    _cycle += 2;
                }
                else _cycle++;
                break;
            case Op.Brbc:
                if ((_sreg & (1 << d)) == 0)
                {
                    _pc += i.K;
                    _cycle += 2;
                }
                else _cycle++;
                break;
            case Op.Bld:
                r[d] = (_sreg & FlagT) != 0 ? (byte)(r[d] | (1 << i.R)) : (byte)(r[d] & ~(1 << i.R));
                _cycle++;
                break;
            case Op.Bst:
                _sreg = (r[d] & (1 << i.R)) != 0 ? (byte)(_sreg | FlagT) : (byte)(_sreg & ~FlagT);
                _cycle++;
                break;
            case Op.Sbrc:
                _cycle++;
                if ((r[d] & (1 << i.R)) == 0) Skip();
                break;
            case Op.Sbrs:
                _cycle++;
                if ((r[d] & (1 << i.R)) != 0) Skip();
                break;
            default:
                IllegalCount++;
                _cycle++;
                break;
        }
        }
        while (!single && _cycle < limit && !_attention);
    }

    /// <summary>WDR: el perro guardián vuelve a empezar su cuenta.</summary>
    public Action? WatchdogReset { get; set; }

    private void LoadPost(int d, int ptr, int inc)
    {
        int a = Word(ptr);
        // Con d en el propio puntero el resultado no está definido; se hace lo que hace el chip (carga y luego incrementa).
        byte v = Read(a);
        SetWord(ptr, (a + inc) & 0xFFFF);
        Data[d] = v;
    }

    private void LoadPre(int d, int ptr, int inc)
    {
        int a = (Word(ptr) + inc) & 0xFFFF;
        SetWord(ptr, a);
        Data[d] = Read(a);
    }

    private void StorePost(int d, int ptr)
    {
        int a = Word(ptr);
        byte v = Data[d];
        SetWord(ptr, (a + 1) & 0xFFFF);
        Write(a, v);
    }

    private void StorePre(int d, int ptr)
    {
        int a = (Word(ptr) - 1) & 0xFFFF;
        byte v = Data[d];
        SetWord(ptr, a);
        Write(a, v);
    }
}
