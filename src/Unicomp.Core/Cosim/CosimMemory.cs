// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Unicomp.Core.Cosim;

/// <summary>
/// La región compartida con un micro, vista como bytes. En las pruebas es un arreglo (<see cref="ArrayCosimMemory"/>); en la App,
/// la memoria con nombre que crea <c>ModuleClient.CreateRegion</c>. Los campos de control se leen y escriben con las barreras del
/// §2.4.6: <c>Volatile</c> para publicar y leer lo publicado, intercambio atómico (barrera completa) antes de mirar si el otro duerme.
/// </summary>
public abstract class CosimMemory
{
    public abstract Span<byte> Bytes { get; }

    public int Length => Bytes.Length;

    private ref long Long(int offset) => ref Unsafe.As<byte, long>(ref Bytes[offset]);

    private ref int Int(int offset) => ref Unsafe.As<byte, int>(ref Bytes[offset]);

    public ulong ReadU64(int offset) => (ulong)Volatile.Read(ref Long(offset));

    public void WriteU64(int offset, ulong value) => Volatile.Write(ref Long(offset), (long)value);

    public void ExchangeU64(int offset, ulong value) => Interlocked.Exchange(ref Long(offset), (long)value);

    public uint ReadU32(int offset) => (uint)Volatile.Read(ref Int(offset));

    public void WriteU32(int offset, uint value) => Volatile.Write(ref Int(offset), (int)value);

    public void ExchangeU32(int offset, uint value) => Interlocked.Exchange(ref Int(offset), (int)value);

    /// <summary>Lectura simple, para campos ya publicados (registros de un anillo, la pista analógica).</summary>
    public int ReadI32(int offset) => BinaryPrimitives.ReadInt32LittleEndian(Bytes[offset..]);

    public void WriteI32(int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(Bytes[offset..], value);
}

/// <summary>Región en un arreglo propio: el micro falso en proceso y las pruebas.</summary>
public sealed class ArrayCosimMemory : CosimMemory
{
    private readonly byte[] _bytes;

    public ArrayCosimMemory(int bytes = CosimLayout.RegionBytes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(bytes, 0x100);
        _bytes = GC.AllocateArray<byte>(bytes, pinned: true);
    }

    public override Span<byte> Bytes => _bytes;

    /// <summary>Copia de los bytes, para comparar dos corridas.</summary>
    public byte[] Snapshot() => [.. _bytes];
}

/// <summary>Región sobre memoria no administrada (la vista de un archivo proyectado); quien la crea responde de su vida.</summary>
public sealed unsafe class PointerCosimMemory(nint address, int length) : CosimMemory
{
    public override Span<byte> Bytes => new((void*)address, length);

    public static PointerCosimMemory Of(Span<byte> pinned) => new((nint)Unsafe.AsPointer(ref MemoryMarshal.GetReference(pinned)), pinned.Length);
}
