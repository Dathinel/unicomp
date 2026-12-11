// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Unicomp.App.Services.Chaos;

/// <summary>
/// Los procesos que cuelgan de uno (hijos, nietos…) por la instantánea de Toolhelp, que da el padre de cada proceso: el caos
/// mata solo los suyos (QEMU, Renode, gdb, arduino-cli, clangd, OpenSCAD), nunca los de otra tanda con el mismo nombre.
/// </summary>
[SupportedOSPlatform("windows")]
public static unsafe partial class ProcessTree
{
    public readonly record struct Entry(int Id, int Parent, string Name);

    /// <summary>Todos los procesos del equipo con su padre.</summary>
    public static List<Entry> Snapshot()
    {
        var result = new List<Entry>();
        nint snapshot = CreateToolhelp32Snapshot(SnapProcess, 0);
        if (snapshot == -1) return result;
        try
        {
            var entry = new ProcessEntry { Size = (uint)sizeof(ProcessEntry) };
            for (bool ok = Process32FirstW(snapshot, ref entry); ok; ok = Process32NextW(snapshot, ref entry))
            {
                result.Add(new Entry((int)entry.ProcessId, (int)entry.ParentProcessId, new string(entry.ExeFile)));
            }
        }
        finally
        {
            CloseHandle(snapshot);
        }

        return result;
    }

    /// <summary>Los descendientes de <paramref name="root"/> (sin él), de padres a hijos.</summary>
    public static List<Entry> Descendants(int root) => Descendants(Snapshot(), root);

    /// <summary>Lo mismo sobre una instantánea dada (las pruebas la arman a mano). Un identificador reutilizado por Windows con un ciclo no se recorre dos veces.</summary>
    public static List<Entry> Descendants(IReadOnlyList<Entry> all, int root)
    {
        ArgumentNullException.ThrowIfNull(all);
        var result = new List<Entry>();
        var seen = new HashSet<int> { root };
        var pending = new Queue<int>();
        pending.Enqueue(root);
        while (pending.TryDequeue(out int parent))
        {
            foreach (Entry e in all)
            {
                if (e.Parent == parent && seen.Add(e.Id))
                {
                    result.Add(e);
                    pending.Enqueue(e.Id);
                }
            }
        }

        return result;
    }

    /// <summary>Escribe un minivolcado del proceso (hilos y pilas, sin la memoria entera); <c>false</c> si Windows no pudo.</summary>
    public static bool WriteMinidump(string path, Process process)
    {
        ArgumentNullException.ThrowIfNull(process);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        SafeFileHandle handle = file.SafeFileHandle;
        // MiniDumpWithHandleData | MiniDumpWithUnloadedModules | MiniDumpWithThreadInfo.
        return MiniDumpWriteDump(process.Handle, (uint)process.Id, handle.DangerousGetHandle(), 0x4 | 0x20 | 0x1000, 0, 0, 0);
    }

    private const uint SnapProcess = 0x2;

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessEntry
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public nint DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;
        public fixed char ExeFile[260];
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint CreateToolhelp32Snapshot(uint flags, uint processId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32FirstW(nint snapshot, ref ProcessEntry entry);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32NextW(nint snapshot, ref ProcessEntry entry);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [LibraryImport("dbghelp.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool MiniDumpWriteDump(nint process, uint processId, nint file, int type, nint exception, nint userStream, nint callback);
}
