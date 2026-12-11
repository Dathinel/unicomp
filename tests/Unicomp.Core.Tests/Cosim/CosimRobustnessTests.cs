// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;
using Unicomp.Core.Simulation;
using Unicomp.Core.Warnings;

namespace Unicomp.Core.Tests.Cosim;

/// <summary>
/// Lo que no puede tumbar ni colgar la simulación (revisión de F1): un módulo que no es de confianza (cortes sin avanzar,
/// <c>doneSeq</c> adelantado, avisos sin fin), una llamada larga que no es un cuelgue y un error de Unicomp en la ruta del micro.
/// </summary>
public class CosimRobustnessTests
{
    private static ComponentCatalog Catalog => EstacionMeteoTests.Catalog;

    private static PinRef Pin(string text) => GuideStep.ParsePin(text);

    [Fact]
    public void Un_modulo_que_corta_sin_avanzar_se_suelta_en_vez_de_colgar_el_mundo()
    {
        var engine = new StuckEngine();
        using var coordinator = new CosimCoordinator(new ClockWorld());
        coordinator.Attach(engine, new ScriptPort());
        coordinator.Advance(3_000_000);
        var fault = Assert.Single(coordinator.Faults);
        Assert.Equal(McuFaultKind.InvalidData, fault.Kind);
        Assert.Contains("sin avanzar", fault.Detail, StringComparison.Ordinal);
        Assert.Equal(CosimCoordinator.MaxStalledRests + 1, engine.Awaits);
        Assert.True(engine.Disposed);
        Assert.Equal(3_000_000ul, coordinator.WorldNs);
    }

    [Fact]
    public void Un_doneSeq_adelantado_es_un_dato_invalido()
    {
        using var rig = new BareRegion(TimeSpan.FromSeconds(5));
        rig.Engine.Release(1_000_000, CosimLayout.WorldBits.None);
        rig.Memory.WriteU64(CosimLayout.Micro.DoneSeq, 5);
        Assert.Null(rig.Engine.Await(new NoCalls()));
        Assert.Equal(McuFaultKind.InvalidData, rig.Engine.Fault!.Kind);
        Assert.Contains("doneSeq 5", rig.Engine.Fault.Detail, StringComparison.Ordinal);
        Assert.True(rig.Process.Killed);
    }

    [Fact]
    public void Una_llamada_larga_no_cuenta_como_micro_colgado()
    {
        using var rig = new BareRegion(TimeSpan.FromMilliseconds(500));
        rig.Engine.Release(1_000_000, CosimLayout.WorldBits.None);
        rig.Memory.WriteU32(CosimLayout.CallBlock.ReqKind, 1);
        rig.Memory.ExchangeU64(CosimLayout.CallBlock.ReqSeq, 1);
        // El mundo tarda 800 ms en contestar (un descriptor lento) y el micro acaba 50 ms después, sin latir en ningún momento.
        var calls = new SlowCall(() =>
        {
            Thread.Sleep(800);
            new Thread(() =>
            {
                Thread.Sleep(50);
                rig.Memory.WriteU64(CosimLayout.Micro.ReachedNs, 1_000_000);
                rig.Memory.ExchangeU64(CosimLayout.Micro.DoneSeq, 1);
            }) { IsBackground = true }.Start();
        });
        var end = rig.Engine.Await(calls);
        Assert.Null(rig.Engine.Fault);
        Assert.Equal(new McuRunEnd(1_000_000, false), end);
    }

    [Fact]
    public void Los_avisos_del_micro_tienen_tope()
    {
        using var rig = new CosimRig(new LambdaFirmware(start: m =>
        {
            for (int i = 0; i < 100; i++)
            {
                int n = i;
                m.At((ulong)(10_000 + 1000 * i), x => x.Notice(2, $"aviso {n}"));
                m.At((ulong)(200_000 + 1000 * i), x => x.Notice(5, $"otro {n}"));
            }
        }));
        rig.Run(0.003);
        Assert.Empty(rig.Coordinator.Faults);
        Assert.Equal(CosimCoordinator.MaxNoticesPerCode, rig.Coordinator.Warnings.Count(w => w.Contains("aviso", StringComparison.Ordinal)));
        Assert.Equal(CosimCoordinator.MaxNotices, rig.Coordinator.Warnings.Count(w => w.StartsWith("U1: ", StringComparison.Ordinal)));
    }

    [Fact]
    public void Un_aviso_del_bus_con_una_tension_que_cambia_es_uno_solo()
    {
        // El AHT20+BMP280 alimentado por una fuente de 0,7 a 1,3 V: cada transacción mide otra tensión.
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("U3", "ESP32_DevKit_38P"));
        c.Components.Add(new ComponentInstance("U4", "AHT20_BMP280"));
        c.Components.Add(new ComponentInstance("V1", "Bateria_9V_clip", 1.0) { Signal = new SignalSpec(SignalShape.Sine, 0.3, 1.0, 50) });
        c.Connect(Pin("V1.VCC"), Pin("U4.VDD"));
        c.Connect(Pin("V1.GND"), Pin("U3.GND"));
        c.Connect(Pin("U4.GND"), Pin("U3.GND"));
        c.Connect(Pin("U3.G21"), Pin("U4.SDA"));
        c.Connect(Pin("U3.G22"), Pin("U4.SCL"));
        static void Probe(FakeMicro m)
        {
            m.I2c(0, 0x38, 1);
            m.I2c(0, 0x38, 3);
            m.After(3_000_000, Probe);
        }
        var host = new FakeHost().With("U3", () => new LambdaFirmware(start: m => m.After(1_000_000, Probe)));
        using var live = new LiveSimulation(Catalog) { Micros = host };
        live.Set(c);
        var snap = live.Advance(0.2);
        var w = Assert.Single(snap.Warnings, w => w.Code == "MICRO_BUS");
        Assert.Contains("no tiene alimentación", w.Message, StringComparison.Ordinal);
        Assert.Single(live.Bus("U3")!.Warnings);
    }

    /// <summary>El ESP32 con un LED en G2.</summary>
    private static Circuit.Circuit Blink()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("U1", "ESP32_DevKit_38P"));
        c.Components.Add(new ComponentInstance("R1", "Resistencia_10k", 220));
        c.Components.Add(new ComponentInstance("D1", "LED_5mm_Rojo"));
        c.Connect(Pin("U1.G2"), Pin("R1.1"));
        c.Connect(Pin("R1.2"), Pin("D1.A"));
        c.Connect(Pin("D1.K"), Pin("U1.GND"));
        return c;
    }

    [Fact]
    public void Un_error_interno_en_la_ruta_del_micro_no_tumba_la_simulacion()
    {
        var host = new DelegateHost(reference => new ThrowingEngine(new FakeMicroEngine(reference, new LambdaFirmware()), releasesBeforeThrow: 5));
        using var live = new LiveSimulation(Catalog) { Micros = host };
        live.Set(Blink());
        var snap = live.Advance(0.02);
        var w = Assert.Single(snap.Warnings, w => w.Code == "MICRO_CERRADO");
        Assert.Equal(("U1", Severity.Error), (w.ComponentId, w.Severity));
        Assert.StartsWith("Error interno del micro U1: InvalidOperationException: falla a propósito", w.Message, StringComparison.Ordinal);
        Assert.Equal(0.02, snap.Time, 9);
        Assert.Equal(0.03, live.Advance(0.01).Time, 9);
        Assert.True(host.Engines.Single().Disposed);
    }

    [Fact]
    public void Un_micro_que_no_se_puede_unir_queda_en_rojo_y_el_circuito_sigue()
    {
        // Una granularidad de 3 ns no divide el instante del mundo (100 µs): Attach lanza.
        var host = new DelegateHost(reference => new ThrowingEngine(new FakeMicroEngine(reference, new LambdaFirmware()), releasesBeforeThrow: int.MaxValue, granularity: 3));
        using var live = new LiveSimulation(Catalog) { Micros = host };
        live.Set(Blink());
        var snap = live.Advance(0.01);
        var w = Assert.Single(snap.Warnings, w => w.Code == "MICRO_CERRADO");
        Assert.StartsWith("Error interno del micro U1: InvalidOperationException", w.Message, StringComparison.Ordinal);
        Assert.Equal(0.01, snap.Time, 9);
    }

    [Fact]
    public void Una_excepcion_en_el_hilo_de_la_simulacion_la_para_con_el_aviso_sin_tumbar_el_proceso()
    {
        // WaitReady queda fuera de la ruta que Advance ya protege: sin el try/catch del hilo, la excepción tumbaba el proceso.
        var host = new DelegateHost(reference => new ThrowingEngine(new FakeMicroEngine(reference, new LambdaFirmware()), releasesBeforeThrow: int.MaxValue, readiesBeforeThrow: 3));
        using var live = new LiveSimulation(Catalog) { Micros = host };
        live.Set(Blink());
        live.Run();
        Assert.True(SpinWait.SpinUntil(() => !live.Running, TimeSpan.FromSeconds(20)), "la simulación sigue en marcha");
        Assert.IsType<InvalidOperationException>(live.Failure);
        var w = Assert.Single(live.Snapshot!.Warnings, w => w.Code == "SIMULACION_ERROR");
        Assert.Equal(Severity.Error, w.Severity);
        Assert.Contains("InvalidOperationException: no está listo", w.Message, StringComparison.Ordinal);
        live.Pause();
        live.Reset();
        Assert.Null(live.Failure);
    }

    /// <summary>Un módulo roto: corta siempre en el mismo instante (y, para que la prueba no cuelgue sin el arreglo, para a las 10 000).</summary>
    private sealed class StuckEngine : IMcuEngine
    {
        private ulong _target;

        public int Awaits { get; private set; }
        public bool Disposed { get; private set; }
        public string Reference => "U1";
        public uint GranularityNs => 4;
        public ulong ReachedNs { get; private set; }
        public ulong DoneRuns => 0;
        public McuFault? Fault => null;
        public McuCounters Counters => default;
        public ulong IdleVirtualNs => 0;
        public TimeSpan LastRunWall => TimeSpan.Zero;
        public bool HasRoom(int records) => true;
        public bool PostPinLevel(ulong t, int gpio, bool level) => true;
        public bool PostEnLevel(ulong t, bool level) => true;
        public bool PostUartRx(ulong t, int uart, ReadOnlySpan<byte> bytes) => true;
        public void WriteAnalog(ulong t0Ns, uint dtNs, int count, ReadOnlySpan<int> microvolts) { }
        public void Release(ulong targetNs, CosimLayout.WorldBits flags) => _target = targetNs;

        public McuRunEnd? Await(IMcuCallHandler calls)
        {
            if (++Awaits <= 10_000) return new McuRunEnd(ReachedNs, true);
            ReachedNs = _target;
            return new McuRunEnd(_target, false);
        }

        public bool ReadOutputs(IMcuOutputSink sink) => true;
        public void Dispose() => Disposed = true;
    }

    /// <summary>Un micro falso que lanza en su Release número N (o con otra granularidad), como un error de Unicomp.</summary>
    private sealed class ThrowingEngine(FakeMicroEngine inner, int releasesBeforeThrow, uint? granularity = null, int readiesBeforeThrow = int.MaxValue) : IMcuEngine
    {
        private int _releases, _readies;

        public bool WaitReady() => ++_readies > readiesBeforeThrow ? throw new InvalidOperationException("no está listo") : true;

        public bool Disposed { get; private set; }
        public string Reference => inner.Reference;
        public uint GranularityNs => granularity ?? inner.GranularityNs;
        public ulong ReachedNs => inner.ReachedNs;
        public ulong DoneRuns => inner.DoneRuns;
        public McuFault? Fault => inner.Fault;
        public McuCounters Counters => inner.Counters;
        public ulong IdleVirtualNs => inner.IdleVirtualNs;
        public TimeSpan LastRunWall => inner.LastRunWall;
        public bool HasRoom(int records) => inner.HasRoom(records);
        public bool PostPinLevel(ulong t, int gpio, bool level) => inner.PostPinLevel(t, gpio, level);
        public bool PostEnLevel(ulong t, bool level) => inner.PostEnLevel(t, level);
        public bool PostUartRx(ulong t, int uart, ReadOnlySpan<byte> bytes) => inner.PostUartRx(t, uart, bytes);
        public void WriteAnalog(ulong t0Ns, uint dtNs, int count, ReadOnlySpan<int> microvolts) => inner.WriteAnalog(t0Ns, dtNs, count, microvolts);

        public void Release(ulong targetNs, CosimLayout.WorldBits flags)
        {
            if (++_releases > releasesBeforeThrow) throw new InvalidOperationException("falla a propósito");
            inner.Release(targetNs, flags);
        }

        public McuRunEnd? Await(IMcuCallHandler calls) => inner.Await(calls);
        public bool ReadOutputs(IMcuOutputSink sink) => inner.ReadOutputs(sink);

        public void Dispose()
        {
            Disposed = true;
            inner.Dispose();
        }
    }

    private sealed class DelegateHost(Func<string, ThrowingEngine> open) : IMcuHost
    {
        public List<ThrowingEngine> Engines { get; } = [];

        public IReadOnlySet<string> Emulated(Circuit.Circuit circuit, ComponentCatalog catalog) =>
            circuit.Components.Where(c => c.DefinitionId.StartsWith("ESP32", StringComparison.Ordinal)).Select(c => c.Reference).ToHashSet();

        public IMcuEngine Open(string reference, ComponentDefinition board)
        {
            var engine = open(reference);
            Engines.Add(engine);
            return engine;
        }
    }

    /// <summary>Una región con su cabecera y el lado del mundo, sin micro: la prueba escribe lo que «haría» el módulo.</summary>
    private sealed class BareRegion : IDisposable
    {
        private readonly AutoResetEvent _micro = new(false), _world = new(false);

        public BareRegion(TimeSpan hung)
        {
            CosimLayout.WriteHeader(Memory.Bytes);
            Engine = new SharedMemoryMcu("U1", Memory, _micro, _world, Process, 4, hung);
        }

        public ArrayCosimMemory Memory { get; } = new();

        public StubProcess Process { get; } = new();

        public SharedMemoryMcu Engine { get; }

        public void Dispose()
        {
            Engine.Dispose();
            _micro.Dispose();
            _world.Dispose();
            Process.Dispose();
        }
    }

    private sealed class StubProcess : IMcuProcess, IDisposable
    {
        private readonly ManualResetEvent _exited = new(false);

        public bool Killed { get; private set; }
        public WaitHandle Exited => _exited;
        public int? ExitCode => Killed ? -1 : null;
        public string ErrorTail => "";

        public void Kill()
        {
            Killed = true;
            _exited.Set();
        }

        public void Dispose() => _exited.Dispose();
    }

    private sealed class NoCalls : IMcuCallHandler
    {
        public (uint Status, uint Value) OnCall(ulong t, uint kind, uint a, uint b) => (1, 0);
    }

    private sealed class SlowCall(Action during) : IMcuCallHandler
    {
        public (uint Status, uint Value) OnCall(ulong t, uint kind, uint a, uint b)
        {
            during();
            return (0, 0);
        }
    }
}
