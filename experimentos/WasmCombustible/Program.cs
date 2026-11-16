using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace WasmCombustible;

// Un módulo WAT con una suma acotada y un bucle infinito: con combustible, la suma termina y el bucle se corta con OUT_OF_FUEL.
internal static unsafe class Program
{
    private const string Wat = """
        (module
          (func (export "suma") (result i32)
            (local $i i32) (local $s i32)
            (loop $l
              (local.set $i (i32.add (local.get $i) (i32.const 1)))
              (local.set $s (i32.add (local.get $s) (local.get $i)))
              (br_if $l (i32.lt_u (local.get $i) (i32.const 1000))))
            (local.get $s))
          (func (export "infinito")
            (loop $l (br $l))))
        """;
    private const byte TrapOutOfFuel = 11; // WASMTIME_TRAP_CODE_OUT_OF_FUEL
    private const ulong FuelSuma = 100_000, FuelInfinito = 10_000_000;

    private static int Main()
    {
        var total = Stopwatch.StartNew();
        nint config = Wasmtime.ConfigNew(); // la primera llamada carga wasmtime.dll
        Wasmtime.ConfigConsumeFuelSet(config, true);
        nint engine = Wasmtime.EngineNewWithConfig(config); // se queda con config
        double loadMs = total.Elapsed.TotalMilliseconds;
        nint store = Wasmtime.StoreNew(engine, 0, 0);
        nint ctx = Wasmtime.StoreContext(store);

        var compile = Stopwatch.StartNew();
        ByteVec wasm;
        byte[] wat = Encoding.UTF8.GetBytes(Wat);
        fixed (byte* p = wat) Check(Wasmtime.Wat2Wasm(p, (nuint)wat.Length, &wasm));
        nint module;
        Check(Wasmtime.ModuleNew(engine, wasm.Data, wasm.Size, &module));
        int wasmBytes = (int)wasm.Size;
        Wasmtime.ByteVecDelete(&wasm);
        Instance instance;
        nint trap;
        Check(Wasmtime.InstanceNew(ctx, module, null, 0, &instance, &trap));
        if (trap != 0) throw new InvalidOperationException("trampa al instanciar");
        double compileMs = compile.Elapsed.TotalMilliseconds;

        Check(Wasmtime.ContextSetFuel(ctx, FuelSuma));
        Val result = default;
        nint trapSuma = Call(ctx, &instance, "suma", &result, 1);
        ulong left;
        Check(Wasmtime.ContextGetFuel(ctx, &left));
        int suma = result.I32;

        Check(Wasmtime.ContextSetFuel(ctx, FuelInfinito));
        var loop = Stopwatch.StartNew();
        nint trapLoop = Call(ctx, &instance, "infinito", null, 0);
        double loopMs = loop.Elapsed.TotalMilliseconds;
        byte code = 255;
        bool hasCode = trapLoop != 0 && Wasmtime.TrapCode(trapLoop, &code);
        string message = trapLoop != 0 ? TrapMessage(trapLoop) : "(sin trampa)";

        var c = CultureInfo.InvariantCulture;
        Console.WriteLine(string.Create(c, $"carga dll + engine {loadMs:0.00} ms; wat2wasm + compilar + instanciar {compileMs:0.00} ms ({wasmBytes} bytes de wasm)"));
        Console.WriteLine(string.Create(c, $"suma(1..1000) = {suma}, trampa {(trapSuma != 0 ? "SI" : "no")}, combustible gastado {FuelSuma - left} de {FuelSuma}"));
        Console.WriteLine(string.Create(c, $"infinito con {FuelInfinito} de combustible: trampa {(trapLoop != 0 ? "SI" : "no")}, codigo {(hasCode ? code : -1)} (OUT_OF_FUEL = {TrapOutOfFuel}) en {loopMs:0.00} ms"));
        Console.WriteLine($"mensaje: {message.Split('\n')[0]}");
        Console.WriteLine(string.Create(c, $"total {total.Elapsed.TotalMilliseconds:0.00} ms"));

        if (trapSuma != 0) Wasmtime.TrapDelete(trapSuma);
        if (trapLoop != 0) Wasmtime.TrapDelete(trapLoop);
        Wasmtime.ModuleDelete(module);
        Wasmtime.StoreDelete(store);
        Wasmtime.EngineDelete(engine);

        bool ok = suma == 500_500 && trapSuma == 0 && hasCode && code == TrapOutOfFuel;
        Console.WriteLine(ok ? "OK" : "FALLA");
        return ok ? 0 : 1;
    }

    private static nint Call(nint ctx, Instance* instance, string name, Val* results, nuint nresults)
    {
        Extern item;
        byte[] n = Encoding.UTF8.GetBytes(name);
        fixed (byte* p = n)
            if (!Wasmtime.InstanceExportGet(ctx, instance, p, (nuint)n.Length, &item) || item.Kind != 0)
                throw new InvalidOperationException($"no se exporta la función {name}");
        nint trap;
        Check(Wasmtime.FuncCall(ctx, &item.Func, null, 0, results, nresults, &trap));
        return trap;
    }

    private static void Check(nint error)
    {
        if (error == 0) return;
        ByteVec m;
        Wasmtime.ErrorMessage(error, &m);
        string text = Encoding.UTF8.GetString(m.Data, (int)m.Size);
        Wasmtime.ByteVecDelete(&m);
        Wasmtime.ErrorDelete(error);
        throw new InvalidOperationException(text);
    }

    private static string TrapMessage(nint trap)
    {
        ByteVec m;
        Wasmtime.TrapMessage(trap, &m);
        string text = Encoding.UTF8.GetString(m.Data, (int)m.Size).TrimEnd('\0');
        Wasmtime.ByteVecDelete(&m);
        return text;
    }
}

[StructLayout(LayoutKind.Sequential)]
internal struct ByteVec
{
    public nuint Size;
    public unsafe byte* Data;
}

[StructLayout(LayoutKind.Sequential)]
internal struct Instance
{
    public ulong StoreId;
    public nuint Private;
}

[StructLayout(LayoutKind.Sequential)]
internal struct Func
{
    public ulong StoreId;
    public nint Private;
}

// wasmtime_extern_t: kind (uint8) y una unión de 24 bytes alineada a 8.
[StructLayout(LayoutKind.Explicit, Size = 32)]
internal struct Extern
{
    [FieldOffset(0)] public byte Kind;
    [FieldOffset(8)] public Func Func;
}

// wasmtime_val_t con WASMTIME_FEATURE_GC (conf.h de la versión publicada): kind y una unión de 24 bytes.
[StructLayout(LayoutKind.Explicit, Size = 32)]
internal struct Val
{
    [FieldOffset(0)] public byte Kind;
    [FieldOffset(8)] public int I32;
}

// Lo que se usa de la API en C de Wasmtime v50.0.1 (wasm.h y wasmtime/*.h).
internal static unsafe partial class Wasmtime
{
    private const string Lib = "wasmtime";

    [LibraryImport(Lib, EntryPoint = "wasm_config_new")] internal static partial nint ConfigNew();
    [LibraryImport(Lib, EntryPoint = "wasmtime_config_consume_fuel_set")] internal static partial void ConfigConsumeFuelSet(nint config, [MarshalAs(UnmanagedType.U1)] bool enable);
    [LibraryImport(Lib, EntryPoint = "wasm_engine_new_with_config")] internal static partial nint EngineNewWithConfig(nint config);
    [LibraryImport(Lib, EntryPoint = "wasm_engine_delete")] internal static partial void EngineDelete(nint engine);
    [LibraryImport(Lib, EntryPoint = "wasmtime_store_new")] internal static partial nint StoreNew(nint engine, nint data, nint finalizer);
    [LibraryImport(Lib, EntryPoint = "wasmtime_store_context")] internal static partial nint StoreContext(nint store);
    [LibraryImport(Lib, EntryPoint = "wasmtime_store_delete")] internal static partial void StoreDelete(nint store);
    [LibraryImport(Lib, EntryPoint = "wasmtime_context_set_fuel")] internal static partial nint ContextSetFuel(nint context, ulong fuel);
    [LibraryImport(Lib, EntryPoint = "wasmtime_context_get_fuel")] internal static partial nint ContextGetFuel(nint context, ulong* fuel);
    [LibraryImport(Lib, EntryPoint = "wasmtime_wat2wasm")] internal static partial nint Wat2Wasm(byte* wat, nuint watLen, ByteVec* result);
    [LibraryImport(Lib, EntryPoint = "wasm_byte_vec_delete")] internal static partial void ByteVecDelete(ByteVec* vec);
    [LibraryImport(Lib, EntryPoint = "wasmtime_module_new")] internal static partial nint ModuleNew(nint engine, byte* wasm, nuint wasmLen, nint* module);
    [LibraryImport(Lib, EntryPoint = "wasmtime_module_delete")] internal static partial void ModuleDelete(nint module);
    [LibraryImport(Lib, EntryPoint = "wasmtime_instance_new")] internal static partial nint InstanceNew(nint context, nint module, Extern* imports, nuint nimports, Instance* instance, nint* trap);
    [LibraryImport(Lib, EntryPoint = "wasmtime_instance_export_get")][return: MarshalAs(UnmanagedType.U1)] internal static partial bool InstanceExportGet(nint context, Instance* instance, byte* name, nuint nameLen, Extern* item);
    [LibraryImport(Lib, EntryPoint = "wasmtime_func_call")] internal static partial nint FuncCall(nint context, Func* func, Val* args, nuint nargs, Val* results, nuint nresults, nint* trap);
    [LibraryImport(Lib, EntryPoint = "wasmtime_trap_code")][return: MarshalAs(UnmanagedType.U1)] internal static partial bool TrapCode(nint trap, byte* code);
    [LibraryImport(Lib, EntryPoint = "wasm_trap_message")] internal static partial void TrapMessage(nint trap, ByteVec* message);
    [LibraryImport(Lib, EntryPoint = "wasm_trap_delete")] internal static partial void TrapDelete(nint trap);
    [LibraryImport(Lib, EntryPoint = "wasmtime_error_message")] internal static partial void ErrorMessage(nint error, ByteVec* message);
    [LibraryImport(Lib, EntryPoint = "wasmtime_error_delete")] internal static partial void ErrorDelete(nint error);
}
