// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Runtime.Versioning;
using Unicomp.Core.Cosim;
using Unicomp.Core.Debug;
using Unicomp.Core.Editor;

namespace Unicomp.App.Services.Micros;

/// <summary>Un punto de parada por pin: el GPIO y en qué flanco para (bajada, subida o los dos).</summary>
public sealed record PinBreakpoint(int Gpio, bool Fall, bool Rise)
{
    /// <summary>«G27 baja», «D13 sube»: el pin con el nombre de su familia.</summary>
    public string Describe(McuFamily? family = null) => $"{(family ?? McuFamily.Esp32).Label(Gpio)} {(Fall && Rise ? "cambia" : Fall ? "baja" : "sube")}";
}

/// <summary>
/// Una sesión de depuración de un micro emulado (F3): el gdb de Espressif conectado al gdbstub de su módulo, los puntos de parada
/// por pin del coordinador y lo que hace falta para pararla limpia. Al pararse el micro (por gdb o por un pin) el mundo se congela
/// en ese instante (el coordinador no avanza) y <see cref="LiveSimulation.Halt"/> lo dice.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class McuDebugSession : IDisposable
{
    private readonly Process _gdb;
    private readonly List<PinBreakpoint> _pins = [];
    private bool _disposed;

    private McuDebugSession(string reference, LiveSimulation live, ModuleMcuHost host, McuDebugger debugger, Process gdb, string elf, McuFamily family)
    {
        (Reference, Live, Host, Debugger, _gdb, Elf, Family) = (reference, live, host, debugger, gdb, elf, family);
    }

    public string Reference { get; }

    /// <summary>La familia del micro depurado: qué pines admiten punto de parada y cómo se llaman (G27, D13, A10).</summary>
    public McuFamily Family { get; }

    public LiveSimulation Live { get; }

    public ModuleMcuHost Host { get; }

    public McuDebugger Debugger { get; }

    /// <summary>El ELF con los símbolos de la imagen que corre.</summary>
    public string Elf { get; }

    public IReadOnlyList<PinBreakpoint> PinBreakpoints => _pins;

    /// <summary>La última parada la pidió «Pausar» (F6), no un punto de parada de gdb ni de un pin.</summary>
    public bool PauseRequested { get; private set; }

    /// <summary>
    /// Se conecta al micro que el anfitrión abrió con su gdbstub (<see cref="ModuleMcuHost.DebugReference"/>). La simulación tiene que
    /// estar corriendo (en su hilo): al conectar, QEMU para la VM en la corrida siguiente, y esa la suelta el mundo.
    /// </summary>
    public static async Task<McuDebugSession> StartAsync(ModuleMcuHost host, LiveSimulation live, string reference, string elf, string? sketchFolder = null, Unicomp.Core.Progress.IOperationReporter? progress = null, ModuleMcu? previous = null, Core.Avr.AvrMcu? previousAvr = null, Core.Rp2040.Rp2040Mcu? previousRp2040 = null, Core.Stm32.RenodeMcu? previousStm32 = null, Func<bool>? emulated = null, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(live);
        try
        {
            cancel.ThrowIfCancellationRequested();
            return await StartCoreAsync(host, live, reference, elf, sketchFolder, progress, previous, previousAvr, previousRp2040, previousStm32, emulated, cancel).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (host.DebugReference == reference)
            {
                host.DebugReference = null;
                live.Reset();
            }
            throw;
        }
    }

    private static async Task<McuDebugSession> StartCoreAsync(ModuleMcuHost host, LiveSimulation live, string reference, string elf, string? sketchFolder = null, Unicomp.Core.Progress.IOperationReporter? progress = null, ModuleMcu? previous = null, Core.Avr.AvrMcu? previousAvr = null, Core.Rp2040.Rp2040Mcu? previousRp2040 = null, Core.Stm32.RenodeMcu? previousStm32 = null, Func<bool>? emulated = null, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(live);
        if (!File.Exists(elf)) throw new FileNotFoundException("Falta el ELF con los símbolos del programa (vuelve a compilar).", elf);
        // Un STM32 (F11) corre en Renode: arm-none-eabi-gdb contra el gdbstub de Renode (para la CPU al conectar, y el mundo con ella).
        if (host.IsStm32(reference))
        {
            string armGdb = ArmGdb.Find(ArduinoToolchain.Detect()?.ConfigFile)
                ?? throw new InvalidOperationException("Falta arm-none-eabi-gdb: viene con el núcleo STMicroelectronics:stm32 (Herramientas › Gestor de placas).");
            var stm = await WaitForStm32Async(() => host.Stm32(reference), reference, previousStm32, emulated, cancel).ConfigureAwait(false);
            progress?.Phase("depurar.gdb");
            var (stmSession, stmProcess) = AvrGdb.Start(armGdb, host.Job);
            var stmDebugger = new McuDebugger(stmSession);
            try
            {
                await stmDebugger.ConnectAsync(elf, "127.0.0.1", stm.GdbPort, progress, cancel).WaitAsync(TimeSpan.FromMinutes(2), cancel).ConfigureAwait(false);
                if (sketchFolder is not null && ArduinoCli.ElfSource(Path.ChangeExtension(elf, ".bin")) is { } stmBuilt && !string.Equals(Path.GetFullPath(stmBuilt), Path.GetFullPath(sketchFolder), StringComparison.OrdinalIgnoreCase))
                    await stmDebugger.SubstitutePathAsync(stmBuilt, sketchFolder, cancel).ConfigureAwait(false);
            }
            catch
            {
                try { stmProcess.Kill(); } catch (InvalidOperationException) { }
                stmDebugger.Dispose();
                throw;
            }
            return new McuDebugSession(reference, live, host, stmDebugger, stmProcess, elf, stm.Family);
        }
        // Un RP2040 (F10) también corre en el proceso con su gdbstub: arm-none-eabi-gdb de la cadena de Arduino-Pico.
        if (host.IsRp2040(reference))
        {
            string armGdb = ArmGdb.Find(ArduinoToolchain.Detect()?.ConfigFile)
                ?? throw new InvalidOperationException("Falta arm-none-eabi-gdb: viene con el núcleo rp2040:rp2040 de Arduino-Pico (Herramientas › Gestor de placas).");
            var rp = await WaitForRp2040Async(() => host.Rp2040(reference), reference, previousRp2040, emulated, cancel).ConfigureAwait(false);
            progress?.Phase("depurar.gdb");
            var (rpSession, rpProcess) = AvrGdb.Start(armGdb, host.Job);
            var rpDebugger = new McuDebugger(rpSession);
            try
            {
                await rpDebugger.ConnectAsync(elf, "127.0.0.1", rp.GdbPort, progress, cancel).WaitAsync(TimeSpan.FromMinutes(2), cancel).ConfigureAwait(false);
                if (sketchFolder is not null && ArduinoCli.ElfSource(Path.ChangeExtension(elf, ".bin")) is { } rpBuilt && !string.Equals(Path.GetFullPath(rpBuilt), Path.GetFullPath(sketchFolder), StringComparison.OrdinalIgnoreCase))
                    await rpDebugger.SubstitutePathAsync(rpBuilt, sketchFolder, cancel).ConfigureAwait(false);
            }
            catch
            {
                try { rpProcess.Kill(); } catch (InvalidOperationException) { }
                rpDebugger.Dispose();
                throw;
            }
            return new McuDebugSession(reference, live, host, rpDebugger, rpProcess, elf, McuFamily.Rp2040);
        }
        // Un AVR (F9) corre en el proceso con su gdbstub propio: avr-gdb en lugar del gdb de Espressif.
        if (host.IsAvr(reference))
        {
            string avrGdb = AvrGdb.Find() ?? throw new InvalidOperationException("Falta avr-gdb (.entorno\\avr-gcc o UNICOMP_AVR_GDB): el núcleo arduino:avr no lo trae.");
            var avr = await WaitForAvrAsync(() => host.Avr(reference), reference, previousAvr, emulated, cancel).ConfigureAwait(false);
            progress?.Phase("depurar.gdb");
            var (avrSession, avrProcess) = AvrGdb.Start(avrGdb, host.Job);
            var avrDebugger = new McuDebugger(avrSession);
            try
            {
                await avrDebugger.ConnectAsync(elf, "127.0.0.1", avr.GdbPort, progress, cancel).WaitAsync(TimeSpan.FromMinutes(2), cancel).ConfigureAwait(false);
                if (sketchFolder is not null && ArduinoCli.ElfSource(Path.ChangeExtension(elf, ".bin")) is { } avrBuilt && !string.Equals(Path.GetFullPath(avrBuilt), Path.GetFullPath(sketchFolder), StringComparison.OrdinalIgnoreCase))
                    await avrDebugger.SubstitutePathAsync(avrBuilt, sketchFolder, cancel).ConfigureAwait(false);
            }
            catch
            {
                try { avrProcess.Kill(); } catch (InvalidOperationException) { }
                avrDebugger.Dispose();
                throw;
            }
            return new McuDebugSession(reference, live, host, avrDebugger, avrProcess, elf, McuFamily.OfAvrChip(avr.Chip.Name));
        }
        string gdbFolder = XtensaGdb.Find(ArduinoToolchain.Detect()?.ConfigFile)
            ?? throw new InvalidOperationException("Falta xtensa-esp-elf-gdb: viene con el núcleo esp32 de Arduino (Herramientas › Gestor de placas › esp32).");
        var micro = await WaitForMicroAsync(() => host.Micro(reference), reference, previous, emulated, cancel).ConfigureAwait(false);
        await Task.Run(micro.WaitReady, cancel).ConfigureAwait(false);
        if (micro.Fault is { } f) throw new InvalidOperationException(f.Message);
        if (!micro.SupportsDebug) throw new InvalidOperationException("El módulo del ESP32 es anterior al depurador (le falta el parche 0005): recompílalo con build\\compilar-qemu-esp32.ps1.");
        progress?.Phase("depurar.gdb");
        var (session, process) = XtensaGdb.Start(gdbFolder, host.Job);
        var debugger = new McuDebugger(session);
        try
        {
            await debugger.ConnectAsync(elf, "127.0.0.1", micro.GdbPort!.Value, progress, cancel).WaitAsync(TimeSpan.FromMinutes(2), cancel).ConfigureAwait(false);
            // La imagen de la caché pudo salir de una copia del sketch en otra carpeta: gdb busca los fuentes donde están ahora.
            if (sketchFolder is not null && ArduinoCli.ElfSource(Path.ChangeExtension(elf, ".bin")) is { } built && !string.Equals(Path.GetFullPath(built), Path.GetFullPath(sketchFolder), StringComparison.OrdinalIgnoreCase))
                await debugger.SubstitutePathAsync(built, sketchFolder, cancel).ConfigureAwait(false);
        }
        catch
        {
            try { process.Kill(); } catch (InvalidOperationException) { }
            debugger.Dispose();
            throw;
        }
        return new McuDebugSession(reference, live, host, debugger, process, elf, McuFamily.Esp32);
    }

    /// <summary>
    /// Espera al micro nuevo con su gdbstub. <paramref name="previous"/> es el que había antes de rearmar: tras <c>Reset</c> sigue siendo el
    /// de <c>host.Micro</c> (ya cerrado, con su <see cref="ModuleMcu.Fault"/>, y en un reinicio con el puerto de la sesión anterior) hasta
    /// que el hilo del mundo abre el nuevo, y con la CPU cargada esa ventana dura segundos: no se toma por el micro de ahora.
    /// </summary>
    public static async Task<ModuleMcu> WaitForMicroAsync(Func<ModuleMcu?> current, string reference, ModuleMcu? previous, Func<bool>? emulated = null, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(current);
        var clock = Stopwatch.StartNew();
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            if (emulated?.Invoke() == false) throw new InvalidOperationException($"El micro {reference} ya no se emula en el montaje.");
            if (current() is { } micro && !ReferenceEquals(micro, previous))
            {
                if (micro.Fault is { } fault) throw new InvalidOperationException(fault.Message + (fault.Detail is { } d ? ": " + d : ""));
                if (micro.GdbPort is not null) return micro;
            }

            if (clock.Elapsed > ModuleMcu.OpenTimeout * 2) throw new TimeoutException($"El micro {reference} no abrió su gdbstub.");
            await Task.Delay(50, cancel).ConfigureAwait(false);
        }
    }

    /// <summary>El AVR nuevo con su gdbstub (el de antes de rearmar no vale, como en <see cref="WaitForMicroAsync"/>).</summary>
    public static async Task<Core.Avr.AvrMcu> WaitForAvrAsync(Func<Core.Avr.AvrMcu?> current, string reference, Core.Avr.AvrMcu? previous, Func<bool>? emulated = null, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(current);
        var clock = Stopwatch.StartNew();
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            if (emulated?.Invoke() == false) throw new InvalidOperationException($"El micro {reference} ya no se emula en el montaje.");
            if (current() is { } micro && !ReferenceEquals(micro, previous))
            {
                if (micro.Fault is { } fault) throw new InvalidOperationException(fault.Message + (fault.Detail is { } d ? ": " + d : ""));
                if (micro.GdbPort != 0) return micro;
            }

            if (clock.Elapsed > TimeSpan.FromSeconds(60)) throw new TimeoutException($"El micro {reference} no abrió su gdbstub.");
            await Task.Delay(50, cancel).ConfigureAwait(false);
        }
    }

    /// <summary>El STM32 nuevo con Renode ya conectado y su gdbstub abierto (el de antes de rearmar no vale).</summary>
    public static async Task<Core.Stm32.RenodeMcu> WaitForStm32Async(Func<Core.Stm32.RenodeMcu?> current, string reference, Core.Stm32.RenodeMcu? previous, Func<bool>? emulated = null, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(current);
        var clock = Stopwatch.StartNew();
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            if (emulated?.Invoke() == false) throw new InvalidOperationException($"El micro {reference} ya no se emula en el montaje.");
            if (current() is { } micro && !ReferenceEquals(micro, previous))
            {
                if (micro.Fault is { } fault) throw new InvalidOperationException(fault.Message + (fault.Detail is { } d ? ": " + d : ""));
                if (micro.GdbPort != 0 && micro.Ready) return micro;
            }

            // Renode tarda en arrancar (compila el puente): con el equipo cargado, más de un minuto.
            if (clock.Elapsed > TimeSpan.FromSeconds(150)) throw new TimeoutException($"El micro {reference} no abrió su gdbstub.");
            await Task.Delay(50, cancel).ConfigureAwait(false);
        }
    }

    /// <summary>El RP2040 nuevo con su gdbstub (el de antes de rearmar no vale, como en <see cref="WaitForMicroAsync"/>).</summary>
    public static async Task<Core.Rp2040.Rp2040Mcu> WaitForRp2040Async(Func<Core.Rp2040.Rp2040Mcu?> current, string reference, Core.Rp2040.Rp2040Mcu? previous, Func<bool>? emulated = null, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(current);
        var clock = Stopwatch.StartNew();
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            if (emulated?.Invoke() == false) throw new InvalidOperationException($"El micro {reference} ya no se emula en el montaje.");
            if (current() is { } micro && !ReferenceEquals(micro, previous))
            {
                if (micro.Fault is { } fault) throw new InvalidOperationException(fault.Message + (fault.Detail is { } d ? ": " + d : ""));
                if (micro.GdbPort != 0) return micro;
            }

            if (clock.Elapsed > TimeSpan.FromSeconds(60)) throw new TimeoutException($"El micro {reference} no abrió su gdbstub.");
            await Task.Delay(50, cancel).ConfigureAwait(false);
        }
    }

    /// <summary>Un punto de parada por pin más (o el mismo GPIO con otro flanco).</summary>
    public bool AddPinBreakpoint(PinBreakpoint pin)
    {
        ArgumentNullException.ThrowIfNull(pin);
        if (!Family.IsBoundary(pin.Gpio)) return false;
        _pins.RemoveAll(p => p.Gpio == pin.Gpio);
        _pins.Add(pin);
        return PushPins();
    }

    public bool RemovePinBreakpoint(int gpio)
    {
        _pins.RemoveAll(p => p.Gpio == gpio);
        return PushPins();
    }

    private bool PushPins()
    {
        UInt128 fall = 0, rise = 0;
        foreach (var p in _pins)
        {
            if (p.Fall) fall |= UInt128.One << p.Gpio;
            if (p.Rise) rise |= UInt128.One << p.Gpio;
        }
        return Live.SetPinBreaks(Reference, fall, rise);
    }

    /// <summary>«Pausar» (F6): el micro para al principio de su próxima corrida, en un instante exacto del mundo.</summary>
    public bool Pause()
    {
        PauseRequested = Live.RequestBreak(Reference);
        return PauseRequested;
    }

    /// <summary>Antes de seguir (continuar o un paso): la parada siguiente aún no es una pausa.</summary>
    public void Resuming() => PauseRequested = false;

    /// <summary>
    /// Para la sesión: quita los puntos de parada, suelta el micro (gdb se desconecta y QEMU deja correr la VM) y cierra gdb. La
    /// simulación sigue; el micro, sin gdbstub, desde el próximo rearmado.
    /// </summary>
    public async Task StopAsync()
    {
        if (_disposed) return;
        _pins.Clear();
        PushPins();
        try
        {
            foreach (var bp in Debugger.Breakpoints) await Debugger.Session.TrySendAsync("-break-delete " + bp.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)).ConfigureAwait(false);
            await Debugger.Session.TrySendAsync("-target-detach", TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            await Debugger.Session.TrySendAsync("-gdb-exit", TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (Exception e) when (e is MiException or ObjectDisposedException or TimeoutException)
        {
        }
        Dispose();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (Host.DebugReference == Reference) Host.DebugReference = null;
        Debugger.Dispose();
        try
        {
            if (!_gdb.WaitForExit(1000)) _gdb.Kill();
        }
        catch (InvalidOperationException)
        {
        }
        _gdb.Dispose();
    }
}
