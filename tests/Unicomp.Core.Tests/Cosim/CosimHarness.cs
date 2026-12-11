// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cosim;

namespace Unicomp.Core.Tests.Cosim;

/// <summary>Mundo de prueba: solo el reloj, a pasos de 100 µs (o los que diga el coordinador).</summary>
internal sealed class ClockWorld(ulong stepNs = 100_000) : ICosimWorld
{
    public ulong NowNs { get; private set; }

    public ulong StepNs => stepNs;

    public List<(ulong From, ulong To)> Steps { get; } = [];

    public bool Record { get; set; }

    public void Advance(ulong dtNs)
    {
        if (Record) Steps.Add((NowNs, NowNs + dtNs));
        NowNs += dtNs;
    }
}

/// <summary>
/// Puerto de prueba: flancos guionados en instantes del mundo, una pista analógica constante por fila, un lazo opcional
/// (lo que el micro pone en un GPIO aparece como flanco en otro en el mismo instante) y todo lo que el mundo recibe, apuntado.
/// </summary>
internal sealed class ScriptPort : IMcuPort
{
    private readonly List<McuEdge> _pending = [];
    private readonly bool[] _levels = new bool[CosimLayout.Gpios];

    public string Board => "ESP32";

    public List<(ulong T, PinState State)> Pins { get; } = [];

    public List<(ulong T, PwmDescriptor Pwm)> Pwms { get; } = [];

    public List<(ulong T, string Text)> Uart { get; } = [];

    public List<(ulong T, uint Kind, uint A, uint B)> Calls { get; } = [];

    public Func<uint, uint, uint, (uint, uint)> Answer { get; set; } = (_, _, _) => (0, 0);

    public Dictionary<int, double> Slack { get; } = [];

    public (int From, int To)? Loop { get; set; }

    public int[] Analog { get; } = new int[CosimLayout.AnalogPins];

    public bool Detached { get; private set; }

    public ScriptPort Edge(ulong worldNs, int gpio, bool level)
    {
        _pending.Add(new McuEdge(worldNs, gpio, level));
        _pending.Sort((a, b) => a.WorldNs.CompareTo(b.WorldNs));
        return this;
    }

    public bool Level(int gpio) => gpio >= 0 && _levels[gpio];

    public void SetInitial(int gpio, bool level) => _levels[gpio] = level;

    public void ApplyPinState(ulong worldNs, PinState state)
    {
        Pins.Add((worldNs, state));
        if (Loop is var (from, to) && state.Gpio == from) Edge(worldNs, to, state.Level);
    }

    public void ApplyPwm(ulong worldNs, in PwmDescriptor pwm) => Pwms.Add((worldNs, pwm));

    public void UartTx(ulong worldNs, int uart, uint baud, uint frameNs, ReadOnlySpan<byte> bytes) =>
        Uart.Add((worldNs, System.Text.Encoding.UTF8.GetString(bytes)));

    public void Reset(ulong worldNs, int reason) { }

    public void Notice(ulong worldNs, int code, string text) { }

    public void CollectEdges(ulong fromNs, ulong toNs, List<McuEdge> into)
    {
        for (int i = 0; i < _pending.Count;)
        {
            var e = _pending[i];
            if (e.WorldNs >= fromNs && e.WorldNs < toNs)
            {
                into.Add(e);
                _pending.RemoveAt(i);
            }
            else i++;
        }
    }

    public void SampleAnalog(Span<int> microvolts) => Analog.CopyTo(microvolts);

    public double? SlackMicros(int gpio) => Slack.TryGetValue(gpio, out double h) ? h : null;

    public (uint Status, uint Value) ServeCall(ulong worldNs, uint kind, uint a, uint b)
    {
        Calls.Add((worldNs, kind, a, b));
        return Answer(kind, a, b);
    }

    public void Detach() => Detached = true;

    /// <summary>Tramas de radio que le llegan al micro en el próximo paso.</summary>
    public List<Unicomp.Core.Radio.McuNetFrame> Net { get; } = [];

    public void CollectNet(List<Unicomp.Core.Radio.McuNetFrame> into)
    {
        into.AddRange(Net);
        Net.Clear();
    }
}

/// <summary>Región, eventos, micro falso y su motor del lado del mundo, unidos como en la App pero en un solo proceso.</summary>
internal sealed class CosimRig : IDisposable
{
    public CosimRig(FakeFirmware firmware, ICosimWorld? world = null, int processors = 16, TimeSpan? hung = null, string reference = "U1", bool debug = false, bool net = false)
    {
        Memory = new ArrayCosimMemory();
        CosimLayout.WriteHeader(Memory.Bytes);
        Micro = new FakeMicro(Memory, MicroEvent, WorldEvent, firmware);
        Micro.Start();
        Engine = new SharedMemoryMcu(reference, Memory, MicroEvent, WorldEvent, Micro, Micro.GranularityNs, hung) { SupportsDebug = debug, SupportsNet = net };
        World = world ?? new ClockWorld();
        Coordinator = new CosimCoordinator(World, processors);
        Coordinator.Attach(Engine, Port);
    }

    public ArrayCosimMemory Memory { get; }

    public AutoResetEvent MicroEvent { get; } = new(false);

    public AutoResetEvent WorldEvent { get; } = new(false);

    public FakeMicro Micro { get; }

    public SharedMemoryMcu Engine { get; }

    public ICosimWorld World { get; }

    public ScriptPort Port { get; } = new();

    public CosimCoordinator Coordinator { get; }

    public void Run(double seconds) => Coordinator.Advance(World.NowNs + (ulong)Math.Round(seconds * 1e9));

    /// <summary>Sigue tras un punto de parada y espera a que el micro salga del estado 3 (como gdb al seguir: no es instantáneo).</summary>
    public void Resume()
    {
        Micro.Resume();
        SpinWait.SpinUntil(() => Memory.ReadU32(CosimLayout.Micro.State) != (uint)CosimLayout.MicroState.Debugger, 5000);
    }

    public void Dispose()
    {
        Micro.Close();
        Micro.Dispose();
        Coordinator.Dispose();
        MicroEvent.Dispose();
        WorldEvent.Dispose();
    }
}

/// <summary>Firmware de prueba armado con delegados.</summary>
internal sealed class LambdaFirmware(Action<FakeMicro>? start = null, Action<FakeMicro, int, bool>? pin = null, bool sleeps = true) : FakeFirmware
{
    public override void Start(FakeMicro mcu) => start?.Invoke(mcu);

    public override void OnPinLevel(FakeMicro mcu, int gpio, bool level) => pin?.Invoke(mcu, gpio, level);

    public override bool Sleeps => sleeps;
}
