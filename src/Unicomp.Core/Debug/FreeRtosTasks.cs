// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;

namespace Unicomp.Core.Debug;

/// <summary>Estado de una tarea de FreeRTOS según la lista en la que está.</summary>
public enum RtosTaskState { Running, Ready, Blocked, Suspended, Deleted }

/// <summary>
/// Una tarea de FreeRTOS: nombre, estado, prioridad, núcleo, pila libre (el mínimo desde que arrancó: los bytes 0xA5 que nunca se
/// pisaron) y dónde está: la que corre en una CPU tiene su pila completa en el hilo de gdb de esa CPU; la que espera, el punto donde
/// se quedó (el PC guardado en su marco de cambio de contexto).
/// </summary>
public sealed record RtosTask(string Name, RtosTaskState State, int Priority, int? Core, ulong Tcb, int? StackBytes, int? StackFree, int? RunningOnCpu, DebugFrame? Where);

/// <summary>
/// Las tareas de FreeRTOS del firmware leídas por gdb (diseno-micros-fisica.md §3.6, «pila por hilo de FreeRTOS»): el gdbstub de
/// QEMU solo enseña las dos CPU como hilos, así que las listas del planificador (<c>pxReadyTasksLists</c>, las de retraso, la de
/// suspendidas y la de borradas) se recorren con expresiones sobre los símbolos del ELF, como hace OpenOCD con su soporte de RTOS.
/// Sirve para el FreeRTOS de ESP-IDF 5 (<c>pxCurrentTCBs</c>) y el de antes (<c>pxCurrentTCB</c>).
/// </summary>
public static class FreeRtosTasks
{
    private const string Tcb = "struct tskTaskControlBlock";
    private const string Item = "struct xLIST_ITEM";
    private const int MaxTasks = 64;

    public static async Task<IReadOnlyList<RtosTask>> ReadAsync(McuDebugger gdb, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(gdb);
        // Las que corren ahora, una por CPU.
        var running = new Dictionary<ulong, int>();
        for (int cpu = 0; cpu < 2; cpu++)
        {
            ulong? current = await gdb.EvaluateNumberAsync($"pxCurrentTCBs[{cpu}]", cancel).ConfigureAwait(false);
            if (current is null or 0) current = await gdb.EvaluateNumberAsync($"pxCurrentTCB[{cpu}]", cancel).ConfigureAwait(false);
            if (current is { } c and not 0) running.TryAdd(c, cpu);
        }

        var found = new List<(ulong Tcb, RtosTaskState State)>();
        int priorities = (int)(await gdb.EvaluateNumberAsync("sizeof(pxReadyTasksLists)/sizeof(pxReadyTasksLists[0])", cancel).ConfigureAwait(false) ?? 25);
        for (int p = 0; p < Math.Min(priorities, 32); p++) await Walk(gdb, $"pxReadyTasksLists[{p}]", RtosTaskState.Ready, found, cancel).ConfigureAwait(false);
        await Walk(gdb, "xDelayedTaskList1", RtosTaskState.Blocked, found, cancel).ConfigureAwait(false);
        await Walk(gdb, "xDelayedTaskList2", RtosTaskState.Blocked, found, cancel).ConfigureAwait(false);
        await Walk(gdb, "xSuspendedTaskList", RtosTaskState.Suspended, found, cancel).ConfigureAwait(false);
        await Walk(gdb, "xTasksWaitingTermination", RtosTaskState.Deleted, found, cancel).ConfigureAwait(false);
        for (int cpu = 0; cpu < 2; cpu++) await Walk(gdb, $"xPendingReadyList[{cpu}]", RtosTaskState.Ready, found, cancel).ConfigureAwait(false);
        // Una tarea que corre está también en su lista de listas: cuenta como «corriendo».
        foreach (var (tcb, cpu) in running) if (!found.Exists(f => f.Tcb == tcb)) found.Add((tcb, RtosTaskState.Running));

        var tasks = new List<RtosTask>();
        foreach (var (tcb, listed) in found.DistinctBy(f => f.Tcb).Take(MaxTasks))
        {
            string t = $"(({Tcb} *)0x{tcb:X})";
            string name = Name(await gdb.EvaluateAsync($"{t}->pcTaskName", cancel).ConfigureAwait(false));
            int prio = (int)(await gdb.EvaluateNumberAsync($"{t}->uxPriority", cancel).ConfigureAwait(false) ?? 0);
            ulong? coreRaw = await gdb.EvaluateNumberAsync($"{t}->xCoreID", cancel).ConfigureAwait(false);
            int? core = coreRaw is { } c && c < 2 ? (int)c : null;   // 0x7FFFFFFF = sin afinidad
            ulong? stack = await gdb.EvaluateNumberAsync($"{t}->pxStack", cancel).ConfigureAwait(false);
            ulong? end = await gdb.EvaluateNumberAsync($"{t}->pxEndOfStack", cancel).ConfigureAwait(false);
            int? size = stack is { } s && end is { } e && e > s && e - s < 1 << 20 ? (int)(e - s) + 4 : null;
            int? free = stack is { } s2 && size is { } n ? await FreeBytes(gdb, s2, n, cancel).ConfigureAwait(false) : null;
            bool isRunning = running.TryGetValue(tcb, out int onCpu);
            DebugFrame? where = null;
            if (!isRunning && await gdb.EvaluateNumberAsync($"{t}->pxTopOfStack", cancel).ConfigureAwait(false) is { } top and not 0)
            {
                // El marco de cambio de contexto del puerto Xtensa (XtExcFrame o XtSolFrame) guarda el PC en +4; con la ventana de
                // registros, los dos bits altos de una dirección de vuelta son el tamaño de la llamada: se ponen los de la zona de código.
                if (await gdb.EvaluateNumberAsync($"*(unsigned int *)0x{top + 4:X}", cancel).ConfigureAwait(false) is { } pc and not 0)
                    where = await gdb.LocateAsync((pc & 0x3FFF_FFFF) | 0x4000_0000, cancel).ConfigureAwait(false);
            }
            tasks.Add(new RtosTask(name, isRunning ? RtosTaskState.Running : listed, prio, core, tcb, size, free, isRunning ? onCpu : null, where));
        }
        return [.. tasks.OrderBy(t => t.RunningOnCpu ?? 9).ThenBy(t => t.State).ThenByDescending(t => t.Priority)];
    }

    private static async Task Walk(McuDebugger gdb, string list, RtosTaskState state, List<(ulong, RtosTaskState)> into, CancellationToken cancel)
    {
        if (await gdb.EvaluateNumberAsync($"{list}.uxNumberOfItems", cancel).ConfigureAwait(false) is not { } n || n == 0) return;
        ulong? item = await gdb.EvaluateNumberAsync($"{list}.xListEnd.pxNext", cancel).ConfigureAwait(false);
        for (ulong i = 0; i < Math.Min(n, MaxTasks) && item is { } it and not 0; i++)
        {
            if (await gdb.EvaluateNumberAsync($"(({Item} *)0x{it:X})->pvOwner", cancel).ConfigureAwait(false) is { } owner and not 0) into.Add((owner, state));
            item = await gdb.EvaluateNumberAsync($"(({Item} *)0x{it:X})->pxNext", cancel).ConfigureAwait(false);
        }
    }

    /// <summary>Bytes 0xA5 (tskSTACK_FILL_BYTE) desde el fondo de la pila: lo que nunca se usó.</summary>
    private static async Task<int?> FreeBytes(McuDebugger gdb, ulong stack, int size, CancellationToken cancel)
    {
        if (await gdb.ReadMemoryAsync(stack, Math.Min(size, 32 * 1024), cancel).ConfigureAwait(false) is not { } bytes) return null;
        int free = 0;
        while (free < bytes.Length && bytes[free] == 0xA5) free++;
        return free;
    }

    /// <summary>El nombre de <c>pcTaskName</c> tal como lo escribe gdb: <c>"loopTask\000\000…"</c> (o con <c>repeats</c>).</summary>
    internal static string Name(string? gdbValue)
    {
        if (string.IsNullOrEmpty(gdbValue)) return "?";
        int q = gdbValue.IndexOf('"');
        if (q < 0) return gdbValue.Trim();
        int end = q + 1;
        var sb = new System.Text.StringBuilder();
        while (end < gdbValue.Length && gdbValue[end] != '"')
        {
            if (gdbValue[end] == '\\' && end + 1 < gdbValue.Length)
            {
                if (gdbValue[end + 1] == '0') break;
                sb.Append(gdbValue[end + 1]);
                end += 2;
                continue;
            }
            sb.Append(gdbValue[end++]);
        }
        return sb.Length > 0 ? sb.ToString() : "?";
    }

    internal static string Hex(ulong v) => "0x" + v.ToString("X8", CultureInfo.InvariantCulture);
}
