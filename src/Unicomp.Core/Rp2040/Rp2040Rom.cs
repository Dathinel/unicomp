// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers.Binary;
using System.Numerics;

namespace Unicomp.Core.Rp2040;

/// <summary>
/// Una bootrom mínima para el RP2040 (§2.8 de la hoja, versión 3 de la ROM del B2): la cabecera de 0x10 («Mu», versión), las tablas de
/// funciones y de datos con la búsqueda <c>rom_table_lookup</c>, y en lugar del código de la ROM, trozos que atiende este emulador:
/// los de bits (popcount, reverse, clz, ctz), memset y memcpy, la flash (connect_internal_flash, flash_exit_xip, flash_range_erase,
/// flash_range_program, flash_flush_cache, flash_enter_cmd_xip) con los tiempos típicos de la W25Q16JV (45 ms por sector de 4 KiB,
/// 150 ms por bloque de 64 KiB, 0,4 ms por página), reset_usb_boot y las tablas de coma flotante simple y doble ('SF' y 'SD', §2.8.3.2)
/// con la semántica de la hoja: desnormales a cero, conversiones a entero redondeando hacia −∞ y saturando, fsin que deja también el
/// coseno en r1. También hace de bootrom del núcleo 1: espera en su buzón la secuencia 0, 0, 1, VTOR, SP, entrada (§2.8.2), devuelve
/// cada palabra y lo lanza. Los trozos van en 0x100 + 2·n; la ROM no tiene más código.
/// </summary>
internal sealed class Rp2040Rom(Rp2040Chip chip)
{
    private const int StubBase = 0x100, FuncTable = 0x400, DataTable = 0x500, FloatTable = 0x600, DoubleTable = 0x700, Copyright = 0x800, GitRev = 0x880;
    private const int Lookup = 0, VectorFault = 1, Popcount = 2, Reverse = 3, Clz = 4, Ctz = 5, Memset = 6, Memset4 = 7, Memcpy = 8, Memcpy44 = 9,
        UsbBoot = 10, ConnectFlash = 11, ExitXip = 12, RangeErase = 13, RangeProgram = 14, FlushCache = 15, EnterXip = 16, DebugTrampoline = 17,
        DebugTrampolineEnd = 18, WaitForVector = 19, FloatBase = 32, DoubleBase = 64;

    private static ushort Code(char a, char b) => (ushort)(a | b << 8);

    private static uint Stub(int id) => (uint)(StubBase + 2 * id) | 1;

    private static readonly (ushort Code, int Id)[] Functions =
    [
        (Code('P', '3'), Popcount), (Code('R', '3'), Reverse), (Code('L', '3'), Clz), (Code('T', '3'), Ctz),
        (Code('M', 'S'), Memset), (Code('S', '4'), Memset4), (Code('M', 'C'), Memcpy), (Code('C', '4'), Memcpy44),
        (Code('U', 'B'), UsbBoot), (Code('I', 'F'), ConnectFlash), (Code('E', 'X'), ExitXip), (Code('R', 'E'), RangeErase),
        (Code('R', 'P'), RangeProgram), (Code('F', 'C'), FlushCache), (Code('C', 'X'), EnterXip),
        (Code('D', 'T'), DebugTrampoline), (Code('D', 'E'), DebugTrampolineEnd), (Code('W', 'V'), WaitForVector),
    ];

    /// <summary>La imagen de 16 KiB de la ROM: vectores, cabecera, tablas y textos (el código lo atiende <see cref="Call"/>).</summary>
    public static byte[] Build()
    {
        var rom = new byte[Rp2040Chip.RomSize];
        void W32(int a, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(a), v);
        void W16(int a, ushort v) => BinaryPrimitives.WriteUInt16LittleEndian(rom.AsSpan(a), v);
        W32(0x00, 0x20042000);
        W32(0x04, Stub(VectorFault));
        W32(0x08, Stub(VectorFault));
        W32(0x0C, Stub(VectorFault));
        (rom[0x10], rom[0x11], rom[0x12], rom[0x13]) = ((byte)'M', (byte)'u', 1, 3);
        W16(0x14, FuncTable);
        W16(0x16, DataTable);
        W16(0x18, (ushort)Stub(Lookup));
        int a = FuncTable;
        foreach (var (code, id) in Functions)
        {
            W16(a, code);
            W16(a + 2, (ushort)Stub(id));
            a += 4;
        }
        a = DataTable;
        foreach (var (code, ptr) in new[] { (Code('S', 'F'), FloatTable), (Code('S', 'D'), DoubleTable), (Code('C', 'R'), Copyright), (Code('G', 'R'), GitRev) })
        {
            W16(a, code);
            W16(a + 2, (ushort)ptr);
            a += 4;
        }
        // El número de entradas de cada tabla va dos bytes antes (el SDK lo comprueba con assert).
        rom[FloatTable - 2] = 32;
        rom[DoubleTable - 2] = 32;
        for (int i = 0; i < 32; i++)
        {
            W32(FloatTable + 4 * i, Stub(FloatBase + i));
            W32(DoubleTable + 4 * i, Stub(DoubleBase + i));
        }
        System.Text.Encoding.ASCII.GetBytes("(C) 2026 Unicomp: bootrom minima emulada\0").CopyTo(rom, Copyright);
        W32(GitRev, 0x7EA4D6B0);
        return rom;
    }

    // ── Llamadas ───────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Atiende el trozo de la ROM en <paramref name="pc"/> como lo haría su código y vuelve por LR; devuelve los ciclos.</summary>
    public int Call(CortexM0 c, uint pc)
    {
        int id = ((int)pc - StubBase) / 2;
        if (pc < StubBase || (pc & 1) != 0 || id >= DoubleBase + 32)
        {
            c.Lock($"el programa saltó a la ROM en 0x{pc:X4}, donde la bootrom mínima no tiene código");
            return 1;
        }
        int cycles = id switch
        {
            Lookup => DoLookup(c),
            VectorFault => Fault(c),
            Popcount => Ret(c, (uint)BitOperations.PopCount(c[0]), 10),
            Reverse => Ret(c, BitOps.Reverse(c[0]), 10),
            Clz => Ret(c, (uint)BitOperations.LeadingZeroCount(c[0]), 10),
            Ctz => Ret(c, c[0] == 0 ? 32u : (uint)BitOperations.TrailingZeroCount(c[0]), 10),
            Memset or Memset4 => DoMemset(c),
            Memcpy or Memcpy44 => DoMemcpy(c),
            UsbBoot => DoUsbBoot(c),
            FlushCache => FlushXip(c),
            ConnectFlash or ExitXip or EnterXip => Ret(c, c[0], 50),
            RangeErase => DoErase(c),
            RangeProgram => DoProgram(c),
            DebugTrampoline => DoTrampoline(c),
            DebugTrampolineEnd => Ret(c, c[0], 1),
            WaitForVector => DoWaitForVector(c),
            >= DoubleBase => Double(c, id - DoubleBase),
            >= FloatBase => Float(c, id - FloatBase),
            _ => Unknown(c, pc),
        };
        return cycles;
    }

    private static int Unknown(CortexM0 c, uint pc)
    {
        c.Lock($"el programa llamó a la ROM en 0x{pc:X4}, una función que la bootrom mínima no tiene");
        return 1;
    }

    /// <summary>flash_flush_cache: vacía la caché de XIP (tras borrar o programar la flash).</summary>
    private int FlushXip(CortexM0 c)
    {
        chip.Xip.Flush();
        return Ret(c, c[0], 50);
    }

    private static int Ret(CortexM0 c, uint r0, int cycles)
    {
        c[0] = r0;
        c.ReturnFromRom();
        return cycles;
    }

    private static int Fault(CortexM0 c)
    {
        c.Lock("una excepción saltó con VTOR en la ROM (antes de que el programa ponga su tabla de vectores)");
        return 1;
    }

    private int DoLookup(CortexM0 c)
    {
        uint table = c[0], code = c[1] & 0xFFFF;
        for (uint a = table; a < Rp2040Chip.RomSize; a += 4)
        {
            ushort k = BinaryPrimitives.ReadUInt16LittleEndian(chip.Rom.AsSpan((int)a));
            if (k == 0) break;
            if (k == code) return Ret(c, BinaryPrimitives.ReadUInt16LittleEndian(chip.Rom.AsSpan((int)a + 2)), 30);
        }
        return Ret(c, 0, 30);
    }

    private int DoMemset(CortexM0 c)
    {
        uint ptr = c[0], n = c[2];
        byte v = (byte)c[1];
        if (ptr - Rp2040Chip.SramBase < Rp2040Chip.SramSize && ptr - Rp2040Chip.SramBase + n <= Rp2040Chip.SramSize)
            chip.Sram.AsSpan((int)(ptr - Rp2040Chip.SramBase), (int)n).Fill(v);
        else
            for (uint i = 0; i < n; i++) chip.Write8(c, ptr + i, v);
        return Ret(c, ptr, 10 + (int)Math.Min(n / 4, int.MaxValue / 2));
    }

    private int DoMemcpy(CortexM0 c)
    {
        uint dest = c[0], src = c[1], n = c[2];
        static bool InSram(uint a, uint n) => a - Rp2040Chip.SramBase < Rp2040Chip.SramSize && a - Rp2040Chip.SramBase + n <= Rp2040Chip.SramSize;
        if (InSram(dest, n) && InSram(src, n))
            chip.Sram.AsSpan((int)(src - Rp2040Chip.SramBase), (int)n).CopyTo(chip.Sram.AsSpan((int)(dest - Rp2040Chip.SramBase)));
        else
            for (uint i = 0; i < n; i++) chip.Write8(c, dest + i, chip.Read8(c, src + i));
        return Ret(c, dest, 10 + (int)Math.Min(n / 2, int.MaxValue / 2));
    }

    private int DoUsbBoot(CortexM0 c)
    {
        chip.Notice("El programa pidió reiniciar en modo BOOTSEL (reset_usb_boot): la placa se queda esperando un UF2 y no corre nada");
        c.Lock("reiniciado en modo BOOTSEL");
        return 1;
    }

    private int Cycles(double seconds) => (int)Math.Min(int.MaxValue, seconds * chip.Clocks.SysHz);

    private int DoErase(CortexM0 c)
    {
        uint addr = c[0], count = c[1], block = c[2];
        var flash = chip.Flash;
        double seconds = 0;
        for (uint a = addr; a < addr + count && a < flash.Length;)
        {
            bool big = block >= 0x10000 && a % 0x10000 == 0 && addr + count - a >= 0x10000;
            uint size = big ? 0x10000u : 0x1000u;
            flash.AsSpan((int)a, (int)Math.Min(size, (uint)flash.Length - a)).Fill(0xFF);
            seconds += big ? 0.150 : 0.045;
            a += size;
        }
        FlashWritten?.Invoke();
        return Ret(c, c[0], Cycles(seconds) + 100);
    }

    private int DoProgram(CortexM0 c)
    {
        uint addr = c[0], data = c[1], count = c[2];
        var flash = chip.Flash;
        for (uint i = 0; i < count && addr + i < flash.Length; i++)
            flash[addr + i] &= chip.Read8(c, data + i);
        FlashWritten?.Invoke();
        return Ret(c, c[0], Cycles(0.0004 * Math.Ceiling(count / 256.0)) + 100);
    }

    /// <summary>La flash cambió (para guardar el sistema de archivos de MicroPython entre corridas).</summary>
    public event Action? FlashWritten;

    private static int DoTrampoline(CortexM0 c)
    {
        // debug_trampoline(func): llama a func con r0–r3 tal cual y vuelve a quien llamó.
        uint func = c[0];
        c.Pc = func & ~1u;
        return 3;
    }

    // ── El núcleo 1 en la ROM ───────────────────────────────────────────────────────────────────────────────────────

    private bool _waiting;
    private int _step;
    private uint _vtor, _sp;

    public void ResetLauncher() => (_waiting, _step) = (true, 0);

    public void Core1Off()
    {
        chip.Core1.ClearState();
        chip.Core1.Off = true;
        _waiting = false;
    }

    /// <summary>Al soltar el núcleo 1: vacía su buzón, manda un 0 al núcleo 0 y espera la secuencia de lanzamiento.</summary>
    public void Core1Restart()
    {
        chip.Core1.ClearState();
        chip.Core1.Off = true;
        chip.Sio.Drain(1);
        (_waiting, _step) = (true, 0);
        chip.Sio.Push(1, 0);
    }

    private int DoWaitForVector(CortexM0 c)
    {
        // La función del núcleo 1 volvió: a esperar otra secuencia.
        c.Off = true;
        (_waiting, _step) = (true, 0);
        return 1;
    }

    /// <summary>Llegó algo al buzón del núcleo 1 mientras espera en la ROM: lo lee, lo devuelve y avanza la secuencia.</summary>
    public void LauncherPoll()
    {
        while (_waiting && chip.Sio.TryPop(1, out uint v))
        {
            chip.Sio.Push(1, v);
            switch (_step)
            {
                case 0 or 1: _step = v == 0 ? _step + 1 : 0; break;
                case 2: _step = v == 1 ? 3 : v == 0 ? 1 : 0; break;
                case 3: (_vtor, _step) = (v, 4); break;
                case 4: (_sp, _step) = (v, 5); break;
                default:
                    _waiting = false;
                    _step = 0;
                    var core1 = chip.Core1;
                    core1.Vtor = _vtor;
                    core1.Cycle = Math.Max(core1.Cycle, chip.NowCycle);
                    core1.Start(v, _sp, Stub(WaitForVector));
                    break;
            }
        }
    }

    // ── Coma flotante ──────────────────────────────────────────────────────────────────────────────────────────────

    private static float F(uint u) => BitConverter.UInt32BitsToSingle((u & 0x7F800000) == 0 ? u & 0x80000000 : u);

    private static uint U(float f)
    {
        uint u = BitConverter.SingleToUInt32Bits(f);
        return (u & 0x7F800000) == 0 ? u & 0x80000000 : u;
    }

    private static double D(uint lo, uint hi)
    {
        ulong u = (ulong)hi << 32 | lo;
        return BitConverter.UInt64BitsToDouble((u & 0x7FF0000000000000) == 0 ? u & 0x8000000000000000 : u);
    }

    private static ulong UD(double d)
    {
        ulong u = BitConverter.DoubleToUInt64Bits(d);
        return (u & 0x7FF0000000000000) == 0 ? u & 0x8000000000000000 : u;
    }

    private static int FloorInt(double v) => double.IsNaN(v) ? 0 : v >= int.MaxValue ? int.MaxValue : v <= int.MinValue ? int.MinValue : (int)Math.Floor(v);

    private static uint FloorUint(double v) => double.IsNaN(v) || v <= 0 ? 0 : v >= uint.MaxValue ? uint.MaxValue : (uint)Math.Floor(v);

    private static long FloorLong(double v) => double.IsNaN(v) ? 0 : v >= 9.2233720368547758e18 ? long.MaxValue : v <= -9.2233720368547758e18 ? long.MinValue : (long)Math.Floor(v);

    private static ulong FloorUlong(double v) => double.IsNaN(v) || v <= 0 ? 0 : v >= 1.8446744073709552e19 ? ulong.MaxValue : (ulong)Math.Floor(v);

    private static int Compare(double a, double b) => a < b ? -1 : a > b ? 1 : a == b ? 0 : 1;

    private static void CompareFlags(CortexM0 c, double a, double b)
    {
        if (double.IsNaN(a) || double.IsNaN(b)) c.SetFlags(false, false, true, true);
        else if (a < b) c.SetFlags(true, false, false, false);
        else if (a == b) c.SetFlags(false, true, true, false);
        else c.SetFlags(false, false, true, false);
    }

    private static void Set64(CortexM0 c, ulong v, int reg = 0)
    {
        c[reg] = (uint)v;
        c[reg + 1] = (uint)(v >> 32);
    }

    private static long L(CortexM0 c) => (long)((ulong)c[1] << 32 | c[0]);

    private static int Float(CortexM0 c, int index)
    {
        float a = F(c[0]), b = F(c[1]);
        int n = (int)c[1];
        int cycles = 60;
        switch (index)
        {
            case 0: c[0] = U(a + b); break;
            case 1: c[0] = U(a - b); break;
            case 2: c[0] = U(a * b); break;
            case 3: c[0] = U(a / b); cycles = 80; break;
            case 4 or 21: c[0] = (uint)Compare(a, b); cycles = 20; break;
            case 5: CompareFlags(c, a, b); cycles = 20; break;
            case 6: c[0] = U(MathF.Sqrt(a)); cycles = 80; break;
            case 7: c[0] = (uint)FloorInt(a); cycles = 30; break;
            case 8: c[0] = (uint)FloorInt(Math.ScaleB(a, n)); cycles = 30; break;
            case 9: c[0] = FloorUint(a); cycles = 30; break;
            case 10: c[0] = FloorUint(Math.ScaleB(a, n)); cycles = 30; break;
            case 11: c[0] = U((int)c[0]); cycles = 30; break;
            case 12: c[0] = U((float)Math.ScaleB((int)c[0], -n)); cycles = 30; break;
            case 13: c[0] = U(c[0]); cycles = 30; break;
            case 14: c[0] = U((float)Math.ScaleB(c[0], -n)); cycles = 30; break;
            case 15: c[0] = U((float)Math.Cos(a)); cycles = 400; break;
            case 16 or 18:
                c[0] = U((float)Math.Sin(a));
                c[1] = U((float)Math.Cos(a));
                cycles = 450;
                break;
            case 17: c[0] = U((float)Math.Tan(a)); cycles = 600; break;
            case 19: c[0] = U((float)Math.Exp(a)); cycles = 450; break;
            case 20: c[0] = U((float)Math.Log(a)); cycles = 450; break;
            case 22: c[0] = U((float)Math.Atan2(a, b)); cycles = 500; break;
            case 23: c[0] = U(L(c)); cycles = 40; break;
            case 24: c[0] = U((float)Math.ScaleB(L(c), -(int)c[2])); cycles = 40; break;
            case 25: c[0] = U((ulong)L(c)); cycles = 40; break;
            case 26: c[0] = U((float)Math.ScaleB((ulong)L(c), -(int)c[2])); cycles = 40; break;
            case 27: Set64(c, (ulong)FloorLong(a)); cycles = 40; break;
            case 28: Set64(c, (ulong)FloorLong(Math.ScaleB(a, n))); cycles = 40; break;
            case 29: Set64(c, FloorUlong(a)); cycles = 40; break;
            case 30: Set64(c, FloorUlong(Math.ScaleB(a, n))); cycles = 40; break;
            default: Set64(c, UD(a)); cycles = 20; break;
        }
        c.ReturnFromRom();
        return cycles;
    }

    private static int Double(CortexM0 c, int index)
    {
        double a = D(c[0], c[1]), b = D(c[2], c[3]);
        int n = (int)c[2];
        int cycles = 120;
        switch (index)
        {
            case 0: Set64(c, UD(a + b)); break;
            case 1: Set64(c, UD(a - b)); break;
            case 2: Set64(c, UD(a * b)); cycles = 150; break;
            case 3: Set64(c, UD(a / b)); cycles = 250; break;
            case 4 or 21: c[0] = (uint)Compare(a, b); cycles = 30; break;
            case 5: CompareFlags(c, a, b); cycles = 30; break;
            case 6: Set64(c, UD(Math.Sqrt(a))); cycles = 250; break;
            case 7: c[0] = (uint)FloorInt(a); cycles = 40; break;
            case 8: c[0] = (uint)FloorInt(Math.ScaleB(a, n)); cycles = 40; break;
            case 9: c[0] = FloorUint(a); cycles = 40; break;
            case 10: c[0] = FloorUint(Math.ScaleB(a, n)); cycles = 40; break;
            case 11: Set64(c, UD((int)c[0])); cycles = 40; break;
            case 12: Set64(c, UD(Math.ScaleB((int)c[0], -(int)c[1]))); cycles = 40; break;
            case 13: Set64(c, UD(c[0])); cycles = 40; break;
            case 14: Set64(c, UD(Math.ScaleB(c[0], -(int)c[1]))); cycles = 40; break;
            case 15: Set64(c, UD(Math.Cos(a))); cycles = 900; break;
            case 16 or 18:
                Set64(c, UD(Math.Sin(a)));
                Set64(c, UD(Math.Cos(a)), 2);
                cycles = 1000;
                break;
            case 17: Set64(c, UD(Math.Tan(a))); cycles = 1200; break;
            case 19: Set64(c, UD(Math.Exp(a))); cycles = 900; break;
            case 20: Set64(c, UD(Math.Log(a))); cycles = 900; break;
            case 22: Set64(c, UD(Math.Atan2(a, b))); cycles = 1100; break;
            case 23: Set64(c, UD(L(c))); cycles = 60; break;
            case 24: Set64(c, UD(Math.ScaleB(L(c), -n))); cycles = 60; break;
            case 25: Set64(c, UD((ulong)L(c))); cycles = 60; break;
            case 26: Set64(c, UD(Math.ScaleB((ulong)L(c), -n))); cycles = 60; break;
            case 27: Set64(c, (ulong)FloorLong(a)); cycles = 60; break;
            case 28: Set64(c, (ulong)FloorLong(Math.ScaleB(a, n))); cycles = 60; break;
            case 29: Set64(c, FloorUlong(a)); cycles = 60; break;
            case 30: Set64(c, FloorUlong(Math.ScaleB(a, n))); cycles = 60; break;
            default: c[0] = U((float)a); cycles = 40; break;
        }
        c.ReturnFromRom();
        return cycles;
    }
}
