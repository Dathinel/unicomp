// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Unicomp.Core.Code.MicroPython;

namespace Unicomp.App.Services.Micros;

/// <summary>
/// El REPL de una placa real por su puerto COM (F7): el mismo <see cref="RawRepl"/> que usa el micro emulado, con las llamadas de
/// Win32 directas (sin <c>System.IO.Ports</c>: nada que añadir y sin reflexión). 115 200 baudios 8N1, lecturas que no esperan, y DTR y
/// RTS apagados para no reiniciar la placa al abrir el puerto (un CP210x o un CH340 la reinician con DTR/RTS por el circuito de
/// auto-reset; con las dos líneas altas no lo hace).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe partial class SerialPortLink : IReplLink, IDisposable
{
    private readonly SafeFileHandle _handle;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    public SerialPortLink(string port, int baud = 115200)
    {
        ArgumentException.ThrowIfNullOrEmpty(port);
        _handle = CreateFileW(@"\\.\" + port, 0xC0000000, 0, 0, 3, 0, 0);
        if (_handle.IsInvalid) throw new IOException($"No se pudo abrir {port}: {Marshal.GetLastPInvokeErrorMessage()}");
        try
        {
            var dcb = new Dcb { Length = (uint)sizeof(Dcb) };
            if (!GetCommState(_handle, ref dcb)) throw new IOException($"{port}: {Marshal.GetLastPInvokeErrorMessage()}");
            dcb.BaudRate = (uint)baud;
            dcb.Flags = 1; // binario; DTR y RTS en «desactivado»
            dcb.ByteSize = 8;
            dcb.Parity = 0;
            dcb.StopBits = 0;
            if (!SetCommState(_handle, ref dcb)) throw new IOException($"{port}: {Marshal.GetLastPInvokeErrorMessage()}");
            var timeouts = new CommTimeouts { ReadIntervalTimeout = uint.MaxValue };
            if (!SetCommTimeouts(_handle, ref timeouts)) throw new IOException($"{port}: {Marshal.GetLastPInvokeErrorMessage()}");
        }
        catch
        {
            _handle.Dispose();
            throw;
        }
    }

    /// <summary>Los puertos COM presentes ahora (los que Windows lista al enchufar la placa).</summary>
    public static IReadOnlyList<string> Ports()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM");
            if (key is null) return [];
            return [.. key.GetValueNames().Select(n => key.GetValue(n) as string).OfType<string>().Order(StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception e) when (e is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public double Now => _clock.Elapsed.TotalSeconds;

    public void Write(ReadOnlySpan<byte> bytes)
    {
        fixed (byte* p = bytes)
        {
            int done = 0;
            while (done < bytes.Length)
            {
                if (!WriteFile(_handle, p + done, (uint)(bytes.Length - done), out uint n, 0)) throw new IOException($"Escribiendo en el puerto: {Marshal.GetLastPInvokeErrorMessage()}");
                done += (int)n;
            }
        }
    }

    public int Read(Span<byte> buffer)
    {
        fixed (byte* p = buffer)
        {
            if (!ReadFile(_handle, p, (uint)buffer.Length, out uint n, 0)) throw new IOException($"Leyendo del puerto: {Marshal.GetLastPInvokeErrorMessage()}");
            return (int)n;
        }
    }

    public void Idle() => Thread.Sleep(2);

    public void Dispose() => _handle.Dispose();

    [StructLayout(LayoutKind.Sequential)]
    private struct Dcb
    {
        public uint Length, BaudRate, Flags;
        public ushort Reserved, XonLim, XoffLim;
        public byte ByteSize, Parity, StopBits;
        public sbyte XonChar, XoffChar, ErrorChar, EofChar, EvtChar;
        public ushort Reserved1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CommTimeouts
    {
        public uint ReadIntervalTimeout, ReadTotalTimeoutMultiplier, ReadTotalTimeoutConstant, WriteTotalTimeoutMultiplier, WriteTotalTimeoutConstant;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint creation, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCommState(SafeFileHandle handle, ref Dcb dcb);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetCommState(SafeFileHandle handle, ref Dcb dcb);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetCommTimeouts(SafeFileHandle handle, ref CommTimeouts timeouts);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ReadFile(SafeFileHandle handle, byte* buffer, uint count, out uint read, nint overlapped);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WriteFile(SafeFileHandle handle, byte* buffer, uint count, out uint written, nint overlapped);
}
