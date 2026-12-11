// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.InteropServices;
using System.Text;
using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Devices.Wasm;

// Lo que se usa de la API en C de Wasmtime v50.0.1 (wasm.h y wasmtime/*.h), con LibraryImport propio (sin wasmtime-dotnet, §4.3).

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WasmByteVec
{
    public nuint Size;
    public byte* Data;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WasmValTypeVec
{
    public nuint Size;
    public nint* Data;
}

[StructLayout(LayoutKind.Sequential)]
internal struct WasmInstance
{
    public ulong StoreId;
    public nuint Private;
}

[StructLayout(LayoutKind.Sequential)]
internal struct WasmFunc
{
    public ulong StoreId;
    public nint Private;
}

[StructLayout(LayoutKind.Sequential)]
internal struct WasmMemory
{
    public ulong StoreId;
    public uint Private1;
    public uint Private2;
}

/// <summary>wasmtime_extern_t: tipo (uint8) y una unión de 24 bytes alineada a 8.</summary>
[StructLayout(LayoutKind.Explicit, Size = 32)]
internal struct WasmExtern
{
    public const byte KindFunc = 0, KindMemory = 3;
    [FieldOffset(0)] public byte Kind;
    [FieldOffset(8)] public WasmFunc Func;
    [FieldOffset(8)] public WasmMemory Memory;
}

/// <summary>wasmtime_val_t con WASMTIME_FEATURE_GC (conf.h de la versión publicada): tipo y una unión de 24 bytes.</summary>
[StructLayout(LayoutKind.Explicit, Size = 32)]
internal struct WasmVal
{
    public const byte I32 = 0, I64 = 1, F32 = 2, F64 = 3;
    [FieldOffset(0)] public byte Kind;
    [FieldOffset(8)] public int AsI32;
    [FieldOffset(8)] public long AsI64;
    [FieldOffset(8)] public double AsF64;

    public static WasmVal Int(int v) => new() { Kind = I32, AsI32 = v };

    public static WasmVal Long(long v) => new() { Kind = I64, AsI64 = v };

    public static WasmVal Double(double v) => new() { Kind = F64, AsF64 = v };
}

internal static unsafe partial class WasmApi
{
    private const string Lib = NativeLibraries.Wasmtime;

    /// <summary>WASMTIME_TRAP_CODE_OUT_OF_FUEL.</summary>
    public const byte TrapOutOfFuel = 11;

    /// <summary>Valores de wasm_valkind_t (wasm.h).</summary>
    public const byte KindI32 = 0, KindI64 = 1, KindF32 = 2, KindF64 = 3;

    [LibraryImport(Lib, EntryPoint = "wasm_config_new")] internal static partial nint ConfigNew();
    [LibraryImport(Lib, EntryPoint = "wasmtime_config_consume_fuel_set")] internal static partial void ConfigConsumeFuelSet(nint config, [MarshalAs(UnmanagedType.U1)] bool enable);
    [LibraryImport(Lib, EntryPoint = "wasmtime_config_cranelift_nan_canonicalization_set")] internal static partial void ConfigNanCanonicalizationSet(nint config, [MarshalAs(UnmanagedType.U1)] bool enable);
    [LibraryImport(Lib, EntryPoint = "wasmtime_config_max_wasm_stack_set")] internal static partial void ConfigMaxWasmStackSet(nint config, nuint size);
    [LibraryImport(Lib, EntryPoint = "wasm_engine_new_with_config")] internal static partial nint EngineNewWithConfig(nint config);
    [LibraryImport(Lib, EntryPoint = "wasmtime_store_new")] internal static partial nint StoreNew(nint engine, nint data, nint finalizer);
    [LibraryImport(Lib, EntryPoint = "wasmtime_store_context")] internal static partial nint StoreContext(nint store);
    [LibraryImport(Lib, EntryPoint = "wasmtime_store_limiter")] internal static partial void StoreLimiter(nint store, long memorySize, long tableElements, long instances, long tables, long memories);
    [LibraryImport(Lib, EntryPoint = "wasmtime_store_delete")] internal static partial void StoreDelete(nint store);
    [LibraryImport(Lib, EntryPoint = "wasmtime_context_get_data")] internal static partial nint ContextGetData(nint context);
    [LibraryImport(Lib, EntryPoint = "wasmtime_context_set_fuel")] internal static partial nint ContextSetFuel(nint context, ulong fuel);
    [LibraryImport(Lib, EntryPoint = "wasmtime_context_get_fuel")] internal static partial nint ContextGetFuel(nint context, ulong* fuel);
    [LibraryImport(Lib, EntryPoint = "wasmtime_wat2wasm")] internal static partial nint Wat2Wasm(byte* wat, nuint watLen, WasmByteVec* result);
    [LibraryImport(Lib, EntryPoint = "wasm_byte_vec_delete")] internal static partial void ByteVecDelete(WasmByteVec* vec);
    [LibraryImport(Lib, EntryPoint = "wasmtime_module_new")] internal static partial nint ModuleNew(nint engine, byte* wasm, nuint wasmLen, nint* module);
    [LibraryImport(Lib, EntryPoint = "wasmtime_module_delete")] internal static partial void ModuleDelete(nint module);
    [LibraryImport(Lib, EntryPoint = "wasmtime_linker_new")] internal static partial nint LinkerNew(nint engine);
    [LibraryImport(Lib, EntryPoint = "wasmtime_linker_delete")] internal static partial void LinkerDelete(nint linker);
    [LibraryImport(Lib, EntryPoint = "wasmtime_linker_define_func")]
    internal static partial nint LinkerDefineFunc(nint linker, byte* module, nuint moduleLen, byte* name, nuint nameLen, nint type,
        delegate* unmanaged[Cdecl]<nint, nint, WasmVal*, nuint, WasmVal*, nuint, nint> callback, nint data, nint finalizer);
    [LibraryImport(Lib, EntryPoint = "wasmtime_linker_instantiate")] internal static partial nint LinkerInstantiate(nint linker, nint context, nint module, WasmInstance* instance, nint* trap);
    [LibraryImport(Lib, EntryPoint = "wasm_valtype_new")] internal static partial nint ValTypeNew(byte kind);
    [LibraryImport(Lib, EntryPoint = "wasm_valtype_vec_new")] internal static partial void ValTypeVecNew(WasmValTypeVec* vec, nuint size, nint* data);
    [LibraryImport(Lib, EntryPoint = "wasm_valtype_vec_new_empty")] internal static partial void ValTypeVecNewEmpty(WasmValTypeVec* vec);
    [LibraryImport(Lib, EntryPoint = "wasm_functype_new")] internal static partial nint FuncTypeNew(WasmValTypeVec* parameters, WasmValTypeVec* results);
    [LibraryImport(Lib, EntryPoint = "wasm_functype_delete")] internal static partial void FuncTypeDelete(nint type);
    [LibraryImport(Lib, EntryPoint = "wasmtime_instance_export_get")][return: MarshalAs(UnmanagedType.U1)] internal static partial bool InstanceExportGet(nint context, WasmInstance* instance, byte* name, nuint nameLen, WasmExtern* item);
    [LibraryImport(Lib, EntryPoint = "wasmtime_func_call")] internal static partial nint FuncCall(nint context, WasmFunc* func, WasmVal* args, nuint nargs, WasmVal* results, nuint nresults, nint* trap);
    [LibraryImport(Lib, EntryPoint = "wasmtime_caller_context")] internal static partial nint CallerContext(nint caller);
    [LibraryImport(Lib, EntryPoint = "wasmtime_caller_export_get")][return: MarshalAs(UnmanagedType.U1)] internal static partial bool CallerExportGet(nint caller, byte* name, nuint nameLen, WasmExtern* item);
    [LibraryImport(Lib, EntryPoint = "wasmtime_memory_data")] internal static partial byte* MemoryData(nint context, WasmMemory* memory);
    [LibraryImport(Lib, EntryPoint = "wasmtime_memory_data_size")] internal static partial nuint MemoryDataSize(nint context, WasmMemory* memory);
    [LibraryImport(Lib, EntryPoint = "wasmtime_trap_new")] internal static partial nint TrapNew(byte* message, nuint length);
    [LibraryImport(Lib, EntryPoint = "wasmtime_trap_code")][return: MarshalAs(UnmanagedType.U1)] internal static partial bool TrapCode(nint trap, byte* code);
    [LibraryImport(Lib, EntryPoint = "wasm_trap_message")] internal static partial void TrapMessage(nint trap, WasmByteVec* message);
    [LibraryImport(Lib, EntryPoint = "wasm_trap_delete")] internal static partial void TrapDelete(nint trap);
    [LibraryImport(Lib, EntryPoint = "wasmtime_error_message")] internal static partial void ErrorMessage(nint error, WasmByteVec* message);
    [LibraryImport(Lib, EntryPoint = "wasmtime_error_delete")] internal static partial void ErrorDelete(nint error);

    /// <summary>Lanza con el mensaje del error de Wasmtime (y lo libera).</summary>
    public static void Check(nint error)
    {
        if (error == 0) return;
        WasmByteVec m;
        ErrorMessage(error, &m);
        string text = Encoding.UTF8.GetString(m.Data, (int)m.Size);
        ByteVecDelete(&m);
        ErrorDelete(error);
        throw new InvalidDataException(text);
    }

    /// <summary>El texto de una trampa (y la libera); <paramref name="outOfFuel"/> si fue por combustible.</summary>
    public static string TakeTrap(nint trap, out bool outOfFuel)
    {
        byte code = 255;
        outOfFuel = TrapCode(trap, &code) && code == TrapOutOfFuel;
        WasmByteVec m;
        TrapMessage(trap, &m);
        string text = Encoding.UTF8.GetString(m.Data, (int)m.Size).TrimEnd('\0');
        ByteVecDelete(&m);
        TrapDelete(trap);
        return text.Split('\n')[0];
    }

    public static nint NewTrap(string message)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(message);
        fixed (byte* p = bytes) return TrapNew(p, (nuint)bytes.Length);
    }

    public static nint FuncType(ReadOnlySpan<byte> parameters, ReadOnlySpan<byte> results)
    {
        WasmValTypeVec ps, rs;
        Vec(&ps, parameters);
        Vec(&rs, results);
        return FuncTypeNew(&ps, &rs);

        static void Vec(WasmValTypeVec* vec, ReadOnlySpan<byte> kinds)
        {
            if (kinds.Length == 0)
            {
                ValTypeVecNewEmpty(vec);
                return;
            }
            nint* types = stackalloc nint[kinds.Length];
            for (int i = 0; i < kinds.Length; i++) types[i] = ValTypeNew(kinds[i]);
            ValTypeVecNew(vec, (nuint)kinds.Length, types);
        }
    }

    /// <summary>De WAT (texto) a Wasm binario, para las pruebas y para los módulos que se escriben a mano.</summary>
    public static byte[] Wat(string wat)
    {
        ArgumentNullException.ThrowIfNull(wat);
        WasmEngine.EnsureLoaded();
        byte[] text = Encoding.UTF8.GetBytes(wat);
        WasmByteVec v;
        fixed (byte* p = text) Check(Wat2Wasm(p, (nuint)text.Length, &v));
        byte[] result = new ReadOnlySpan<byte>(v.Data, (int)v.Size).ToArray();
        ByteVecDelete(&v);
        return result;
    }
}
