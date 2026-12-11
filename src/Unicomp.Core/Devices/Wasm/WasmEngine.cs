// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Devices.Wasm;

/// <summary>
/// El motor de Wasmtime de la app: uno solo, con combustible (corta por instrucciones, así que es determinista), NaN canónicos
/// y una pila acotada; el enlazador con las funciones del anfitrión de la ABI v1 (módulo <c>unicomp</c>) y la caché de módulos
/// compilados por su SHA-256. Las funciones del anfitrión encuentran su dispositivo por el dato del almacén.
/// </summary>
internal static unsafe class WasmEngine
{
    public const string HostModule = "unicomp";
    private static readonly Lock s_gate = new();
    private static readonly Dictionary<string, nint> s_modules = new(StringComparer.Ordinal);
    private static nint s_engine, s_linker;

    /// <summary>Null si Wasmtime está; el motivo si no (falta la DLL).</summary>
    public static string? Availability => NativeLibraries.Ensure(NativeLibraries.Wasmtime);

    public static void EnsureLoaded()
    {
        if (Availability is { } why) throw new InvalidOperationException(why);
        lock (s_gate)
        {
            if (s_engine != 0) return;
            nint config = WasmApi.ConfigNew();
            WasmApi.ConfigConsumeFuelSet(config, true);
            WasmApi.ConfigNanCanonicalizationSet(config, true);
            WasmApi.ConfigMaxWasmStackSet(config, 512 * 1024);
            s_engine = WasmApi.EngineNewWithConfig(config);
            s_linker = WasmApi.LinkerNew(s_engine);
            Define("host_time", [], [WasmApi.KindF64], &HostTime);
            Define("host_schedule", [WasmApi.KindF64, WasmApi.KindI32], [], &HostSchedule);
            Define("host_set_pin", [WasmApi.KindI32, WasmApi.KindI32], [], &HostSetPin);
            Define("host_param", [WasmApi.KindI32, WasmApi.KindI32, WasmApi.KindF64], [WasmApi.KindF64], &HostParam);
            Define("host_quantity", [WasmApi.KindI32, WasmApi.KindI32], [WasmApi.KindF64], &HostQuantity);
            Define("host_log", [WasmApi.KindI32, WasmApi.KindI32], [], &HostLog);
            Define("host_visual", [WasmApi.KindI32, WasmApi.KindI32, WasmApi.KindF64], [], &HostVisual);
            Define("host_text", [WasmApi.KindI32, WasmApi.KindI32], [], &HostText);
            Define("host_framebuffer", [WasmApi.KindI32, WasmApi.KindI32, WasmApi.KindI32], [], &HostFramebuffer);
        }
    }

    public static nint Engine
    {
        get
        {
            EnsureLoaded();
            return s_engine;
        }
    }

    public static nint Linker
    {
        get
        {
            EnsureLoaded();
            return s_linker;
        }
    }

    /// <summary>El módulo compilado de esos bytes (una sola compilación por contenido mientras viva la app).</summary>
    public static nint Module(byte[] wasm)
    {
        ArgumentNullException.ThrowIfNull(wasm);
        EnsureLoaded();
        string key = Convert.ToHexString(SHA256.HashData(wasm));
        lock (s_gate)
        {
            if (s_modules.TryGetValue(key, out nint known)) return known;
            nint module;
            fixed (byte* p = wasm) WasmApi.Check(WasmApi.ModuleNew(s_engine, p, (nuint)wasm.Length, &module));
            s_modules[key] = module;
            return module;
        }
    }

    private static void Define(string name, ReadOnlySpan<byte> parameters, ReadOnlySpan<byte> results,
        delegate* unmanaged[Cdecl]<nint, nint, WasmVal*, nuint, WasmVal*, nuint, nint> callback)
    {
        nint type = WasmApi.FuncType(parameters, results);
        byte[] m = Encoding.UTF8.GetBytes(HostModule), n = Encoding.UTF8.GetBytes(name);
        try
        {
            fixed (byte* pm = m)
            fixed (byte* pn = n)
                WasmApi.Check(WasmApi.LinkerDefineFunc(s_linker, pm, (nuint)m.Length, pn, (nuint)n.Length, type, callback, 0, 0));
        }
        finally
        {
            WasmApi.FuncTypeDelete(type);
        }
    }

    /// <summary>El dispositivo del almacén que llama; null si ya no existe.</summary>
    private static WasmDevice? Device(nint caller)
    {
        nint data = WasmApi.ContextGetData(WasmApi.CallerContext(caller));
        return data == 0 ? null : GCHandle.FromIntPtr(data).Target as WasmDevice;
    }

    /// <summary>Los bytes [ptr, ptr+len) de la memoria del módulo, o null si se salen (el anfitrión no confía en el módulo).</summary>
    private static byte[]? Bytes(nint caller, int ptr, int len)
    {
        byte[] name = "memory"u8.ToArray();
        WasmExtern item;
        fixed (byte* p = name)
            if (!WasmApi.CallerExportGet(caller, p, (nuint)name.Length, &item) || item.Kind != WasmExtern.KindMemory) return null;
        nint ctx = WasmApi.CallerContext(caller);
        ulong size = WasmApi.MemoryDataSize(ctx, &item.Memory);
        if (ptr < 0 || len < 0 || (ulong)ptr + (ulong)len > size) return null;
        return new ReadOnlySpan<byte>(WasmApi.MemoryData(ctx, &item.Memory) + ptr, len).ToArray();
    }

    private static string? Text(nint caller, int ptr, int len) => len > 4096 ? null : Bytes(caller, ptr, len) is { } b ? Encoding.UTF8.GetString(b) : null;

    /// <summary>Corre la llamada del anfitrión; un fallo es una trampa con su motivo, nunca una excepción que cruce a Wasmtime.</summary>
    private static nint Guard(nint caller, Func<WasmDevice, string?> body)
    {
        try
        {
            var device = Device(caller);
            if (device is null) return WasmApi.NewTrap("dispositivo sin anfitrión");
            return body(device) is { } error ? WasmApi.NewTrap(error) : 0;
        }
        catch (Exception e)
        {
            return WasmApi.NewTrap(e.Message);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint HostTime(nint env, nint caller, WasmVal* args, nuint nargs, WasmVal* results, nuint nresults)
    {
        double t = 0;
        nint trap = Guard(caller, d => { t = d.Host.Time; return null; });
        results[0] = WasmVal.Double(t);
        return trap;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint HostSchedule(nint env, nint caller, WasmVal* args, nuint nargs, WasmVal* results, nuint nresults)
    {
        double t = args[0].AsF64;
        int tag = args[1].AsI32;
        return Guard(caller, d => double.IsFinite(t) ? d.Schedule(t, tag) : "host_schedule con un instante que no es un número");
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint HostSetPin(nint env, nint caller, WasmVal* args, nuint nargs, WasmVal* results, nuint nresults)
    {
        int pin = args[0].AsI32, level = args[1].AsI32;
        return Guard(caller, d => d.SetPin(pin, level));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint HostParam(nint env, nint caller, WasmVal* args, nuint nargs, WasmVal* results, nuint nresults)
    {
        int ptr = args[0].AsI32, len = args[1].AsI32;
        double fallback = args[2].AsF64;
        double value = fallback;
        nint trap = Guard(caller, d =>
        {
            if (Text(caller, ptr, len) is not { } name) return "host_param fuera de la memoria";
            value = d.Host.Param(name, fallback);
            return null;
        });
        results[0] = WasmVal.Double(value);
        return trap;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint HostQuantity(nint env, nint caller, WasmVal* args, nuint nargs, WasmVal* results, nuint nresults)
    {
        int ptr = args[0].AsI32, len = args[1].AsI32;
        double value = double.NaN;
        nint trap = Guard(caller, d =>
        {
            if (Text(caller, ptr, len) is not { } name) return "host_quantity fuera de la memoria";
            value = d.Host.Quantities.TryGetValue(name, out double v) ? v : double.NaN;
            return null;
        });
        results[0] = WasmVal.Double(value);
        return trap;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint HostLog(nint env, nint caller, WasmVal* args, nuint nargs, WasmVal* results, nuint nresults)
    {
        int ptr = args[0].AsI32, len = args[1].AsI32;
        return Guard(caller, d =>
        {
            if (Text(caller, ptr, len) is not { } text) return "host_log fuera de la memoria";
            d.Host.Log("Wasm", text);
            return null;
        });
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint HostVisual(nint env, nint caller, WasmVal* args, nuint nargs, WasmVal* results, nuint nresults)
    {
        int ptr = args[0].AsI32, len = args[1].AsI32;
        double value = args[2].AsF64;
        return Guard(caller, d => Text(caller, ptr, len) is { } name ? d.SetVisual(name, value) : "host_visual fuera de la memoria");
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint HostText(nint env, nint caller, WasmVal* args, nuint nargs, WasmVal* results, nuint nresults)
    {
        int ptr = args[0].AsI32, len = args[1].AsI32;
        return Guard(caller, d =>
        {
            if (Text(caller, ptr, len) is not { } text) return "host_text fuera de la memoria";
            d.VisualText = text;
            return null;
        });
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint HostFramebuffer(nint env, nint caller, WasmVal* args, nuint nargs, WasmVal* results, nuint nresults)
    {
        int ptr = args[0].AsI32, w = args[1].AsI32, h = args[2].AsI32;
        return Guard(caller, d =>
        {
            if (w is < 1 or > 1024 || h is < 1 or > 1024) return "host_framebuffer con un tamaño fuera de 1–1024";
            if (Bytes(caller, ptr, w * h * 4) is not { } rgba) return "host_framebuffer fuera de la memoria";
            d.Framebuffer = new DeviceFramebuffer(w, h, rgba);
            return null;
        });
    }
}
