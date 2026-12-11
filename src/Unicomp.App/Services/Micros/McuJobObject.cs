// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Unicomp.App.Services.Micros;

/// <summary>
/// Job Object con «matar al cerrar» para los procesos de los micros (el mismo patrón que <c>ModuleJobObject</c> de Rodaje, escrito
/// propio): si Unicomp termina, aunque sea de golpe, Windows mata los emuladores que quedaron dentro.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class McuJobObject : IDisposable
{
    // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE de winnt.h y JobObjectExtendedLimitInformation.
    private const uint KillOnJobClose = 0x2000;
    private const int ExtendedLimitInformation = 9;

    private nint _handle;

    public McuJobObject()
    {
        nint job = CreateJobObjectW(0, null);
        if (job == 0) return;
        var limits = new ExtendedLimits { Basic = new BasicLimits { LimitFlags = KillOnJobClose } };
        if (!SetInformationJobObject(job, ExtendedLimitInformation, ref limits, (uint)Marshal.SizeOf<ExtendedLimits>()))
        {
            CloseHandle(job);
            return;
        }
        _handle = job;
    }

    /// <summary>Windows dio el Job Object (si no, los micros funcionan igual, sin esa garantía).</summary>
    public bool IsAvailable => _handle != 0;

    public bool TryAssign(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);
        nint job = _handle;
        try
        {
            return job != 0 && AssignProcessToJobObject(job, process.Handle);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>El proceso está dentro de este Job Object (y morirá con Unicomp).</summary>
    public bool Contains(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);
        return _handle != 0 && IsProcessInJob(process.Handle, _handle, out bool inside) && inside;
    }

    public void Dispose()
    {
        nint job = Interlocked.Exchange(ref _handle, 0);
        if (job != 0) CloseHandle(job);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public BasicLimits Basic;
        public IoCounters Io;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateJobObjectW(nint attributes, string? name);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetInformationJobObject(nint job, int infoClass, ref ExtendedLimits info, uint length);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(nint job, nint process);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsProcessInJob(nint process, nint job, [MarshalAs(UnmanagedType.Bool)] out bool result);
}
