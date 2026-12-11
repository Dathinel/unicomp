// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cosim;

namespace Unicomp.Core.Avr;

/// <summary>Lo que un periférico impone a un pin por encima de DDR y PORT (TX de la USART, SDA de la TWI, la salida de un temporizador).</summary>
public readonly record struct PinOverride(bool? Output, bool? Level, bool OpenDrain = false, int Signal = PinState.SimpleGpio, bool Peripheral = true);

/// <summary>
/// Los puertos de E/S (PINx, DDRx, PORTx), las interrupciones externas (INT0/INT1 por EICRA, EIMSK, EIFR) y las de cambio de
/// pin (PCICR, PCIFR, PCMSKn) de un megaAVR. Cada pin del chip tiene su número de la frontera (el de Arduino: D0–D13 son 0–13,
/// A0–A5 14–19). Las salidas salen como <see cref="PinState"/> con el ciclo exacto en que cambiaron; las entradas que manda el
/// mundo entran en su ciclo (<see cref="Input"/>). El nivel que lee PINx es el de la red; un pin en salida se lee a sí mismo
/// hasta que el mundo diga otra cosa (un corto). Simplificación declarada: sin el sincronizador de 1,5 ciclos de PINx.
/// </summary>
public sealed class AvrPorts : AvrPeripheral
{
    /// <summary>Un puerto: letra, direcciones de PINx (las otras dos son +1 y +2) y el número de frontera de cada bit (−1 si no sale).</summary>
    // PcintBits: el bit de PCMSKn de cada bit del puerto cuando no es el mismo (PCINT1 de la Mega: PE0 es el 0 y PJ0–PJ6 del 1 al 7); −1, sin PCINT.
    public sealed record PortSpec(char Letter, int PinAddress, int[] Gpios, int PcintGroup = -1, int PcintMaskAddress = 0, int[]? PcintBits = null);

    private readonly PortSpec[] _ports;
    private readonly byte[] _ddr, _port;
    private readonly int[] _portOf, _bitOf;
    private readonly bool[] _level;
    private readonly PinOverride?[] _override;
    private readonly PinState?[] _emitted;
    private readonly Action<ulong, PinState> _emit;
    private readonly (int Gpio, int Vector)[] _external;
    private readonly int[] _pcintVector;
    private readonly int _mcucr, _eicra, _eimsk, _eifr, _pcicr, _pcifr;
    private readonly SortedList<(ulong Cycle, long Seq), (int Gpio, bool Level)> _inputs = [];
    private long _seq;
    private byte _eicrbValue;

    private int Sense(int i) => (i < 4 ? _eicraValue >> (2 * i) : _eicrbValue >> (2 * (i - 4))) & 3;

    private byte _eicraValue, _eimskValue, _eifrValue, _pcicrValue, _pcifrValue;
    private readonly byte[] _pcmsk;

    public AvrPorts(AvrCore core, PortSpec[] ports, int gpioCount, (int Gpio, int Vector)[] external, int[] pcintVectors, Action<ulong, PinState> emit,
        int mcucr = 0x55, int eicra = 0x69, int eimsk = 0x3D, int eifr = 0x3C, int pcicr = 0x68, int pcifr = 0x3B, int eicrb = 0) : base(core)
    {
        (_ports, _emit, _external, _pcintVector) = (ports, emit, external, pcintVectors);
        (_mcucr, _eicra, _eimsk, _eifr, _pcicr, _pcifr) = (mcucr, eicra, eimsk, eifr, pcicr, pcifr);
        _ddr = new byte[ports.Length];
        _port = new byte[ports.Length];
        _pcmsk = new byte[pcintVectors.Length];
        _portOf = new int[gpioCount];
        _bitOf = new int[gpioCount];
        Array.Fill(_portOf, -1);
        _level = new bool[gpioCount];
        _override = new PinOverride?[gpioCount];
        _emitted = new PinState?[gpioCount];
        for (int p = 0; p < ports.Length; p++)
        {
            var spec = ports[p];
            for (int b = 0; b < 8; b++)
                if (spec.Gpios[b] >= 0) (_portOf[spec.Gpios[b]], _bitOf[spec.Gpios[b]]) = (p, b);
            int pin = spec.PinAddress, index = p;
            core.MapIo(pin, _ => ReadPin(index), (_, v) => WritePort(index, (byte)(_port[index] ^ v)), writeOneSemantics: true);
            core.MapIo(pin + 1, _ => _ddr[index], (_, v) => WriteDdr(index, v));
            core.MapIo(pin + 2, _ => _port[index], (_, v) => WritePort(index, v));
            if (spec.PcintGroup >= 0)
            {
                int g = spec.PcintGroup;
                core.MapIo(spec.PcintMaskAddress, _ => _pcmsk[g], (_, v) => _pcmsk[g] = v);
            }
        }
        core.MapIo(_eicra, _ => _eicraValue, (_, v) => { _eicraValue = v; LevelIrqs(); });
        // INT4–INT7 del ATmega2560 se configuran en EICRB.
        if (eicrb != 0) core.MapIo(eicrb, _ => _eicrbValue, (_, v) => { _eicrbValue = v; LevelIrqs(); });
        core.MapIo(_eimsk, _ => _eimskValue, (_, v) => { _eimskValue = v; Irqs(); });
        core.MapIo(_eifr, _ => _eifrValue, (_, v) => { _eifrValue &= (byte)~v; Irqs(); }, writeOneSemantics: true);
        core.MapIo(_pcicr, _ => _pcicrValue, (_, v) => { _pcicrValue = v; Irqs(); });
        core.MapIo(_pcifr, _ => _pcifrValue, (_, v) => { _pcifrValue &= (byte)~v; Irqs(); }, writeOneSemantics: true);
        core.MapIo(_mcucr, _ => core.ReadMcuControl(), (_, v) => { core.WriteMcuControl(v); RefreshAll(); });
        for (int i = 0; i < external.Length; i++)
        {
            int bit = i;
            // Por nivel bajo no hay bandera: entrar en el vector no borra nada.
            core.OnAcknowledge(external[i].Vector, _ => { if (Sense(bit) != 0) _eifrValue &= (byte)~(1 << bit); Irqs(); });
        }
        for (int i = 0; i < pcintVectors.Length; i++)
        {
            int bit = i;
            core.OnAcknowledge(pcintVectors[i], _ => { _pcifrValue &= (byte)~(1 << bit); Irqs(); });
        }
    }

    public int GpioCount => _level.Length;

    /// <summary>El pin existe en algún puerto.</summary>
    public bool Exists(int gpio) => (uint)gpio < (uint)_portOf.Length && _portOf[gpio] >= 0;

    /// <summary>El nivel que ve ahora la entrada del pin (lo que lee PINx).</summary>
    public bool Level(int gpio) => (uint)gpio < (uint)_level.Length && _level[gpio];

    /// <summary>El pin sale (DDR a 1 o lo fuerza un periférico).</summary>
    public bool IsOutput(int gpio) => Exists(gpio) && Direction(gpio);

    /// <summary>El valor de PORTx del pin: el nivel de salida o, en entrada, el pull-up.</summary>
    public bool PortBit(int gpio) => Exists(gpio) && (_port[_portOf[gpio]] >> _bitOf[gpio] & 1) != 0;

    /// <summary>El último estado que salió del pin (null si aún no salió ninguno).</summary>
    public PinState? Emitted(int gpio) => (uint)gpio < (uint)_emitted.Length ? _emitted[gpio] : null;

    /// <summary>Alguien de fuera (un periférico, una espera de 1-Wire) quiere saber cuándo cambia la salida de un pin.</summary>
    public event Action<ulong, int, bool>? OutputChanged;

    /// <summary>Un pin que salía pasa a entrada (suelta la línea): el 1-Wire mide cuánto la tuvo baja.</summary>
    public event Action<ulong, int>? Released;

    /// <summary>Cambió el nivel que ve el chip en un pin (de entrada por el mundo o de salida por sí mismo): los puntos de parada por flanco.</summary>
    public event Action<int, bool>? LevelChanged;

    /// <summary>Una entrada del mundo en el ciclo <paramref name="cycle"/> (ya pasado o futuro): se aplica en ese ciclo, en orden.</summary>
    public void Input(ulong cycle, int gpio, bool level)
    {
        if (!Exists(gpio)) return;
        if (cycle <= Core.Cycle && _inputs.Count == 0)
        {
            SetLevel(gpio, level);
            return;
        }
        _inputs.Add((cycle, _seq++), (gpio, level));
        Reschedule(_inputs.Keys[0].Cycle);
    }

    public override void OnEvent(ulong cycle)
    {
        while (_inputs.Count > 0 && _inputs.Keys[0].Cycle <= cycle)
        {
            var (gpio, level) = _inputs.Values[0];
            _inputs.RemoveAt(0);
            SetLevel(gpio, level);
        }
        Next = _inputs.Count > 0 ? _inputs.Keys[0].Cycle : ulong.MaxValue;
    }

    /// <summary>Un periférico toma el pin (o lo suelta con null).</summary>
    public void SetOverride(int gpio, PinOverride? value)
    {
        if (!Exists(gpio) || _override[gpio] == value) return;
        _override[gpio] = value;
        Refresh(gpio);
    }

    public PinOverride? Override(int gpio) => Exists(gpio) ? _override[gpio] : null;

    private sealed record TimerPin(string Owner, PinOverride Value, PwmDescriptor? Pwm, Action<ulong, PwmDescriptor> Emit, Func<bool>? Level);
    private readonly Dictionary<int, List<TimerPin>> _timerPins = [];
    private readonly Dictionary<int, TimerPin> _timerPwm = [];

    public bool TimerModulated(int gpio) => Exists(gpio) && _ports[_portOf[gpio]].Letter == 'B' && _bitOf[gpio] == 7 &&
        _timerPins.TryGetValue(gpio, out var claims) && claims.Exists(p => p.Owner == "Timer0") && claims.Exists(p => p.Owner == "Timer1");

    /// <summary>Cada temporizador suelta solo su salida. OC0A conserva PB7 aunque OC1C esté desconectado.</summary>
    public bool SetTimerOutput(int gpio, string owner, PinOverride? value, PwmDescriptor? pwm, Action<ulong, PwmDescriptor> emit, Func<bool>? level = null)
    {
        if (!Exists(gpio)) return false;
        if (!_timerPins.TryGetValue(gpio, out var claims)) _timerPins[gpio] = claims = [];
        var before = claims.FirstOrDefault();
        claims.RemoveAll(p => p.Owner == owner);
        if (value is { } pin)
        {
            var claim = new TimerPin(owner, pin, pwm, emit, level);
            if (owner == "Timer0") claims.Insert(0, claim);
            else claims.Add(claim);
        }
        var after = claims.FirstOrDefault();
        if (before is null && after is null) return false;
        bool modulated = TimerModulated(gpio);
        var active = modulated ? null : after;
        if (_timerPwm.TryGetValue(gpio, out var previous) && previous.Pwm != active?.Pwm)
        {
            previous.Emit(Core.Cycle, previous.Pwm!.Value with { Flags = 0, HighPs = 0 });
            _timerPwm.Remove(gpio);
        }
        SetOverride(gpio, after?.Value);
        if (active?.Pwm is { } descriptor && !_timerPwm.ContainsKey(gpio))
        {
            active.Emit(Core.Cycle, descriptor);
            _timerPwm[gpio] = active;
        }
        Refresh(gpio);
        return modulated;
    }

    /// <summary>Al reiniciar: todo en entrada sin pull-up, sin interrupciones pedidas (los niveles del mundo se quedan).</summary>
    public void Reset()
    {
        foreach (var claims in _timerPins.Values)
            if (claims.FirstOrDefault() is { Pwm: { } pwm } pin) pin.Emit(Core.Cycle, pwm with { Flags = 0, HighPs = 0 });
        _timerPins.Clear();
        _timerPwm.Clear();
        Array.Clear(_ddr);
        Array.Clear(_port);
        Array.Clear(_pcmsk);
        Array.Clear(_override);
        (_eicraValue, _eicrbValue, _eimskValue, _eifrValue, _pcicrValue, _pcifrValue) = (0, 0, 0, 0, 0, 0);
        Core.Data[_mcucr] = 0;
        RefreshAll();
        _sampled = [.. _external.Select(e => _level[e.Gpio])];
        Irqs();
    }

    private bool PullUpDisabled => (Core.Data[_mcucr] & 0x10) != 0;

    private byte ReadPin(int p)
    {
        byte v = 0;
        for (int b = 0; b < 8; b++)
            if (_ports[p].Gpios[b] is int g and >= 0 && _level[g]) v |= (byte)(1 << b);
        return v;
    }

    private void WriteDdr(int p, byte v)
    {
        byte changed = (byte)(_ddr[p] ^ v);
        _ddr[p] = v;
        RefreshBits(p, changed);
    }

    private void WritePort(int p, byte v)
    {
        byte changed = (byte)(_port[p] ^ v);
        _port[p] = v;
        RefreshBits(p, changed);
    }

    private void RefreshBits(int p, byte changed)
    {
        for (int b = 0; b < 8; b++)
            if ((changed >> b & 1) != 0 && _ports[p].Gpios[b] is int g and >= 0) Refresh(g);
    }

    private void RefreshAll()
    {
        for (int g = 0; g < _portOf.Length; g++)
            if (_portOf[g] >= 0) Refresh(g);
    }

    private bool Direction(int g) => _override[g]?.Output ?? (_ddr[_portOf[g]] >> _bitOf[g] & 1) != 0;

    /// <summary>Recalcula el estado eléctrico del pin y lo saca si cambió.</summary>
    public void Refresh(int g)
    {
        int p = _portOf[g], b = _bitOf[g];
        bool portBit = (_port[p] >> b & 1) != 0, output = Direction(g);
        var o = _override[g];
        bool level = o?.Level ?? portBit;
        if (TimerModulated(g))
        {
            var claims = _timerPins[g];
            var a = claims.First(t => t.Owner == "Timer0");
            var c = claims.First(t => t.Owner == "Timer1");
            bool av = a.Level?.Invoke() ?? a.Value.Level ?? false, cv = c.Level?.Invoke() ?? c.Value.Level ?? false;
            level = portBit ? av || cv : av && cv;
            o = new PinOverride(null, level, Peripheral: false);
        }
        bool pull = portBit && !PullUpDisabled && (!output || o is { OpenDrain: true });
        var mode = !output ? PinMode.Input : o is { Peripheral: true } ? PinMode.PeripheralOutput : PinMode.GpioOutput;
        var state = PinState.Create(g, mode, level: output && level, pullUp: pull, inputEnabled: true, openDrain: output && o is { OpenDrain: true },
            signal: o?.Signal ?? PinState.SimpleGpio);
        if (_emitted[g] == state) return;
        var before = _emitted[g];
        _emitted[g] = state;
        _emit(Core.Cycle, state);
        if (output)
        {
            // En salida el pin se lee a sí mismo (drenador abierto suelto: alto, como lo deja el pull-up; si nada tira, el mundo lo dirá).
            SetLevel(g, level);
            if (before is not { } b0 || b0.Level != state.Level || b0.Mode != state.Mode) OutputChanged?.Invoke(Core.Cycle, g, level);
        }
        else if (before is { Mode: PinMode.GpioOutput or PinMode.PeripheralOutput }) Released?.Invoke(Core.Cycle, g);
    }

    private void SetLevel(int g, bool level)
    {
        bool before = _level[g];
        if (before == level) return;
        _level[g] = level;
        LevelChanged?.Invoke(g, level);
        for (int i = 0; i < _external.Length; i++)
        {
            if (_external[i].Gpio != g) continue;
            // El flanco se reconoce muestreando con clkI/O; sin él (dormido en un modo que lo para, o en reset) el detector se queda con
            // su última muestra y lo ve cuando vuelve el reloj (IoClockResumed). INT3:0 del 2560 son asíncronos: siempre.
            if (!InReset() && (i < AsyncEdgeInts || IoClock())) Sample(i, level);
        }
        int port = _portOf[g];
        int pcbit = _ports[port].PcintBits is { } bits ? bits[_bitOf[g]] : _bitOf[g];
        if (_ports[port].PcintGroup is int grp and >= 0 && pcbit >= 0 && (_pcmsk[grp] >> pcbit & 1) != 0) _pcifrValue |= (byte)(1 << grp);
        Irqs();
    }

    private void LevelIrqs() => Irqs();

    // La última muestra del detector de flanco de cada INT.
    private bool[] _sampled = [];

    private void Sample(int i, bool level)
    {
        if (_sampled.Length != _external.Length) _sampled = new bool[_external.Length];
        bool before = _sampled[i];
        _sampled[i] = level;
        if (before == level) return;
        int sense = Sense(i);
        if (sense == 1 || (sense == 2 && !level) || (sense == 3 && level)) _eifrValue |= (byte)(1 << i);
    }

    /// <summary>Vuelve clkI/O: los detectores de flanco muestrean el pin otra vez y ven lo que cambió mientras estaban parados.</summary>
    public void IoClockResumed()
    {
        for (int i = AsyncEdgeInts; i < _external.Length; i++) Sample(i, _level[_external[i].Gpio]);
        Irqs();
    }

    /// <summary>Cuántos INT (los primeros) reconocen el flanco sin reloj de E/S: ninguno en el 328P, INT3:0 en el 2560.</summary>
    public int AsyncEdgeInts { get; set; }

    /// <summary>Si clkI/O corre (lo da el chip según el modo de reposo): sin él, INTn solo despierta por nivel.</summary>
    public Func<bool> IoClock { get; set; } = () => true;

    /// <summary>Con RESET bajo nada se registra, tampoco los INT asíncronos del 2560.</summary>
    public Func<bool> InReset { get; set; } = () => false;

    /// <summary>Aplica en su ciclo las entradas encoladas hasta <paramref name="until"/> (con la CPU retenida en reset).</summary>
    public void ApplyInputs(ulong until)
    {
        OnEvent(until);
        Core.Reschedule();
    }

    private void Irqs()
    {
        for (int i = 0; i < _external.Length; i++)
        {
            bool enabled = (_eimskValue >> i & 1) != 0;
            // ISC = 00: interrupción mientras el pin esté bajo, sin bandera.
            bool low = Sense(i) == 0 && !_level[_external[i].Gpio];
            Core.SetIrq(_external[i].Vector, enabled && ((_eifrValue >> i & 1) != 0 || low));
        }
        for (int i = 0; i < _pcintVector.Length; i++)
            Core.SetIrq(_pcintVector[i], (_pcicrValue >> i & 1) != 0 && (_pcifrValue >> i & 1) != 0);
    }
}
