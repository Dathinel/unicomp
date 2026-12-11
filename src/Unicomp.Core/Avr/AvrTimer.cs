// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cosim;

namespace Unicomp.Core.Avr;

/// <summary>
/// Un temporizador de los megaAVR (0 y 2 de 8 bits, 1 de 16), exacto por tic: los modos normal, CTC, PWM rápido, de fase correcta y
/// de fase y frecuencia correctas con su TOP (fijo, OCRnA o ICRn), las comparaciones A y B con sus banderas, el desborde y la
/// salida por los pines OCnA y OCnB. El preescalador es el común desde el reinicio: un tic cada N ciclos, en los ciclos múltiplos de
/// N. En los modos PWM los OCR van con doble búfer (se cargan en TOP o en BOTTOM, como dice la hoja) y la salida se publica como un
/// descriptor de PWM; en normal y CTC cada comparación cambia el pin en su ciclo. Simplificaciones declaradas: sin captura de
/// entrada ni reloj externo (T0, T1), sin el bloqueo de la comparación tras escribir TCNT y sin FOCnx.
/// </summary>
public sealed class AvrTimer : AvrPeripheral
{
    /// <summary>Las direcciones y vectores de un temporizador concreto.</summary>
    public sealed record Spec(
        string Name, bool Wide, int[] Prescalers, int Tccra, int Tccrb, int Tcnt, int Ocra, int Ocrb, int Timsk, int Tifr,
        int VectorCompA, int VectorCompB, int VectorOvf, int OcA, int OcB, int Icr = 0, int Tccrc = 0, int VectorCapt = -1,
        int Ocrc = 0, int VectorCompC = -1, int OcC = -1, int Assr = 0);

    private enum Kind { Normal, Ctc, Fast, PhaseCorrect, PhaseFrequency }

    private enum TopFrom { Fixed, Ocra, Icr }

    private readonly Spec _s;
    private readonly AvrPorts _pins;
    private readonly Action<ulong, PwmDescriptor> _pwm;
    private readonly Action<string> _notice;
    private byte _tccra, _tccrb, _timsk, _tifr, _temp;
    // Los OCR en uso y los del búfer, por canal (A, B y, en los de 16 bits del ATmega2560, C).
    private readonly int[] _ocr = new int[3], _ocrBuf = new int[3];
    private int _icr;
    private int Channels => _s.Ocrc != 0 ? 3 : 2;
    private int _ocra => _ocr[0];
    // El contador como fase de su ciclo: subiendo, fase = cuenta; bajando (doble pendiente), fase = 2·TOP − cuenta.
    private int _count;
    private bool _down;
    private ulong _base;
    private readonly bool[] _oc = new bool[3];

    public AvrTimer(AvrCore core, Spec spec, AvrPorts pins, Action<ulong, PwmDescriptor> pwm, Action<string> notice) : base(core)
    {
        (_s, _pins, _pwm, _notice) = (spec, pins, pwm, notice);
        core.MapIo(spec.Tccra, _ => { Sync(); return _tccra; }, (_, v) => Change(1, () => _tccra = v));
        core.MapIo(spec.Tccrb, _ => { Sync(); return _tccrb; }, (_, v) => Change(0, () => _tccrb = (byte)(v & (spec.Wide ? 0xDF : 0x0F))));
        if (spec.Assr != 0) core.MapIo(spec.Assr, _ => AssrValue(), (_, v) => Configure(() => SetAssr(v)));
        if (spec.Tccrc != 0) core.MapIo(spec.Tccrc, _ => 0, null);
        core.MapIo(spec.Timsk, _ => _timsk, (_, v) => { _timsk = v; Irqs(); });
        core.MapIo(spec.Tifr, _ => { Sync(); return _tifr; }, (_, v) => { Sync(); _tifr &= (byte)~v; Irqs(); }, writeOneSemantics: true);
        if (spec.Wide)
        {
            Map16(spec.Tcnt, () => { Sync(); return _count; }, v => Configure(() => SetCount(v)));
            Map16(spec.Ocra, () => _ocrBuf[0], v => Configure(() => SetOcr(0, v)), latchRead: false);
            Map16(spec.Ocrb, () => _ocrBuf[1], v => Configure(() => SetOcr(1, v)), latchRead: false);
            if (spec.Ocrc != 0) Map16(spec.Ocrc, () => _ocrBuf[2], v => Configure(() => SetOcr(2, v)), latchRead: false);
            Map16(spec.Icr, () => _icr, v => Configure(() => _icr = v));
        }
        else
        {
            core.MapIo(spec.Tcnt, _ => { Sync(); return (byte)_count; }, (_, v) => Change(4, () => SetCount(v)));
            core.MapIo(spec.Ocra, _ => { Sync(); return (byte)_ocrBuf[0]; }, (_, v) => Change(3, () => SetOcr(0, v)));
            core.MapIo(spec.Ocrb, _ => { Sync(); return (byte)_ocrBuf[1]; }, (_, v) => Change(2, () => SetOcr(1, v)));
        }
        core.OnAcknowledge(spec.VectorCompA, _ => { _tifr &= unchecked((byte)~2); Irqs(); });
        core.OnAcknowledge(spec.VectorCompB, _ => { _tifr &= unchecked((byte)~4); Irqs(); });
        if (spec.VectorCompC >= 0) core.OnAcknowledge(spec.VectorCompC, _ => { _tifr &= unchecked((byte)~8); Irqs(); });
        core.OnAcknowledge(spec.VectorOvf, _ => { _tifr &= unchecked((byte)~1); Irqs(); });
        if (spec.VectorCapt >= 0) core.OnAcknowledge(spec.VectorCapt, _ => { _tifr &= unchecked((byte)~0x20); Irqs(); });
    }

    /// <summary>La cuenta ahora (TCNT).</summary>
    public int Count
    {
        get
        {
            Sync();
            return _count;
        }
    }

    public void Reset()
    {
        (_tccra, _tccrb, _timsk, _tifr, _temp, _skew, _assr, _prescalerHeld) = (0, 0, 0, 0, 0, 0, 0, false);
        Array.Clear(_busyUntil);
        Array.Clear(_pendingWrites);
        _asyncSkew = Now;
        Array.Clear(_ocr);
        Array.Clear(_ocrBuf);
        (_icr, _count, _down) = (0, 0, false);
        _base = Now;
        Array.Clear(_oc);
        Decode();
        Outputs();
        Irqs();
        Plan();
    }

    // Registros de 16 bits: el alto pasa por TEMP (se escribe primero y se lee después del bajo), como en el chip.
    private void Map16(int low, Func<int> read, Action<int> write, bool latchRead = true)
    {
        Core.MapIo(low, _ => { int v = read(); if (latchRead) _temp = (byte)(v >> 8); return (byte)v; }, (_, v) => write(_temp << 8 | v));
        Core.MapIo(low + 1, _ => latchRead ? _temp : (byte)(read() >> 8), (_, v) => _temp = v);
        Core.MapPeek(low, () => (byte)read());
        Core.MapPeek(low + 1, () => (byte)(read() >> 8));
    }

    private int Max => _s.Wide ? 0xFFFF : 0xFF;

    private int Prescale => _prescale;

    private int Wgm => _s.Wide ? (_tccra & 3) | ((_tccrb >> 1) & 0xC) : (_tccra & 3) | ((_tccrb >> 1) & 4);

    // El modo y el preescalador se recalculan al escribir TCCRnA/B (lo que se lee en cada TCNT tiene que ser barato).
    private (Kind Kind, TopFrom From, int Fixed) _mode = (Kind.Normal, TopFrom.Fixed, 0xFF);
    private int _prescale;

    private (Kind Kind, TopFrom From, int Fixed) Mode() => _mode;

    private void Decode()
    {
        _mode = ComputeMode();
        int cs = _tccrb & 7;
        _prescale = cs < _s.Prescalers.Length ? _s.Prescalers[cs] : 0;
        // Ciclos de CPU por tic, como fracción: N con clkI/O; con el cristal de 32,768 kHz (AS2), N · 16 MHz / 32 768 = N · 15 625 / 32.
        (_num, _den) = Asynchronous ? ((ulong)_prescale * 15_625, 32ul) : ((ulong)_prescale, 1ul);
    }

    private ulong _num = 1, _den = 1;

    // Los tics hechos hasta el ciclo c (en el tiempo del preescalador, sin lo que estuvo parado) y el ciclo del tic k.
    private ulong AsyncTicks(ulong c) => (c - _asyncSkew) * 32 / 15_625;

    private ulong TickOf(ulong c) => Asynchronous
        ? (AsyncTicks(c) - AsyncTicks(_skew)) / (ulong)Prescale
        : (c - _skew) * _den / _num;

    private ulong CycleOfTick(ulong k) => Asynchronous
        ? ((AsyncTicks(_skew) + k * (ulong)Prescale) * 15_625 + 31) / 32 + _asyncSkew
        : (k * _num + _den - 1) / _den + _skew;

    // ── Timer2 asíncrono (ASSR): AS2 lo pasa al cristal de 32,768 kHz de TOSC1/TOSC2, que sigue en Power-save y Extended Standby ──
    private byte _assr;
    private readonly ulong[] _busyUntil = new ulong[5];
    private readonly Action?[] _pendingWrites = new Action?[5];
    private ulong _asyncSkew, _counterNext = ulong.MaxValue;
    private bool _applying;

    /// <summary>Cuenta con el cristal de TOSC (AS2): su reloj (clkASY) no es clkI/O y sigue en Power-save.</summary>
    public bool Asynchronous => (_assr & 0x20) != 0;

    private void SetAssr(byte v)
    {
        bool was = Asynchronous;
        _assr = (byte)(v & 0x60);
        if (was != Asynchronous)
        {
            Array.Clear(_pendingWrites);
            Array.Clear(_busyUntil);
            _asyncSkew = _skew = Now;
        }
        if (Asynchronous && !was)
            _notice($"{_s.Name}: asíncrono (AS2) con un cristal de 32,768 kHz supuesto en TOSC1/TOSC2 (en las placas Uno, Nano y Mega esos pines no lo llevan)");
        if ((_assr & 0x40) != 0) _notice($"{_s.Name}: EXCLK (reloj externo en TOSC1) se trata como el cristal de 32,768 kHz");
        _base = Now;
    }

    // Escribir TCNT2, OCR2A/B o TCCR2A/B en modo asíncrono pone su bit de ocupado hasta que el valor pasa al dominio del cristal (dos
    // flancos de TOSC1, hoja «Asynchronous Operation of Timer/Counter2»).
    // En el tiempo del temporizador (Now): con clkASY parada (Power-down) no caducan; Shift los corre al volver.
    private void Change(int bit, Action change)
    {
        Sync();
        if (_s.Assr == 0 || !Asynchronous) { Configure(change); return; }
        ulong edge = (Now - _asyncSkew) * 32 / 15_625 + 2;
        _busyUntil[bit] = (edge * 15_625 + 31) / 32 + _asyncSkew;
        _pendingWrites[bit] = change;
        Plan();
    }

    private byte AssrValue()
    {
        Sync();
        int busy = 0;
        for (int b = 0; b < _busyUntil.Length; b++) if (_pendingWrites[b] is not null) busy |= 1 << b;
        return (byte)(_assr | busy);
    }

    // GTCCR: con TSM el preescalador queda en reinicio (los tics con N > 1 no llegan) hasta que se suelta.
    private bool _prescalerHeld;

    /// <summary>PSRSYNC/PSRASY: el preescalador vuelve a empezar desde ahora; con <paramref name="hold"/> (TSM) se queda parado.</summary>
    public void ResetPrescaler(bool hold)
    {
        Sync();
        (_base, _skew, _prescalerHeld) = (Now, Now, hold);
        Plan();
    }

    /// <summary>TSM a 0: el preescalador parado arranca desde ahora.</summary>
    public void ReleasePrescaler()
    {
        if (!_prescalerHeld) return;
        _prescalerHeld = false;
        ResetPrescaler(false);
    }

    private bool Counting => _prescale > 0 && !(_prescalerHeld && _prescale > 1);

    private (Kind Kind, TopFrom From, int Fixed) ComputeMode()
    {
        if (!_s.Wide)
            return Wgm switch
            {
                1 => (Kind.PhaseCorrect, TopFrom.Fixed, 0xFF),
                2 => (Kind.Ctc, TopFrom.Ocra, 0),
                3 => (Kind.Fast, TopFrom.Fixed, 0xFF),
                5 => (Kind.PhaseCorrect, TopFrom.Ocra, 0),
                7 => (Kind.Fast, TopFrom.Ocra, 0),
                _ => (Kind.Normal, TopFrom.Fixed, 0xFF),
            };
        return Wgm switch
        {
            1 => (Kind.PhaseCorrect, TopFrom.Fixed, 0xFF),
            2 => (Kind.PhaseCorrect, TopFrom.Fixed, 0x1FF),
            3 => (Kind.PhaseCorrect, TopFrom.Fixed, 0x3FF),
            4 => (Kind.Ctc, TopFrom.Ocra, 0),
            5 => (Kind.Fast, TopFrom.Fixed, 0xFF),
            6 => (Kind.Fast, TopFrom.Fixed, 0x1FF),
            7 => (Kind.Fast, TopFrom.Fixed, 0x3FF),
            8 => (Kind.PhaseFrequency, TopFrom.Icr, 0),
            9 => (Kind.PhaseFrequency, TopFrom.Ocra, 0),
            10 => (Kind.PhaseCorrect, TopFrom.Icr, 0),
            11 => (Kind.PhaseCorrect, TopFrom.Ocra, 0),
            12 => (Kind.Ctc, TopFrom.Icr, 0),
            14 => (Kind.Fast, TopFrom.Icr, 0),
            15 => (Kind.Fast, TopFrom.Ocra, 0),
            _ => (Kind.Normal, TopFrom.Fixed, 0xFFFF),
        };
    }

    private int Top => _mode.From switch { TopFrom.Ocra => _ocra, TopFrom.Icr => _icr, _ => _mode.Fixed };

    private bool Dual => _mode.Kind is Kind.PhaseCorrect or Kind.PhaseFrequency;

    private bool Pwm => _mode.Kind is not (Kind.Normal or Kind.Ctc);

    private void SetCount(int v)
    {
        _count = v & Max;
        // shortcut: en doble pendiente una cuenta escrita por encima de TOP se queda en TOP (el chip sigue hasta MAX y da la vuelta).
        if (Dual && _count > Top)
        {
            _count = Top;
            _down = false;
        }
        _base = Now;
    }

    private void SetOcr(int which, int v)
    {
        v &= Max;
        _ocrBuf[which] = v;
        // Sin PWM, OCR se escribe al momento; con PWM, en TOP o en BOTTOM.
        if (!Pwm)
        {
            _ocr[which] = v;
        }
    }

    private void Configure(Action change)
    {
        Sync();
        int before = Prescale;
        change();
        Decode();
        if (Prescale == 0 && (_tccrb & 7) >= 6 && !_s.Name.EndsWith('2')) _notice($"{_s.Name}: el reloj externo (pin T) no está emulado; el temporizador queda parado");
        if (!Pwm) Array.Copy(_ocrBuf, _ocr, 3);
        if (before != Prescale) _base = Now;
        if (Top < 1 && Dual) _notice($"{_s.Name}: TOP vale 0 en un modo de doble pendiente");
        Outputs();
        Plan();
    }

    private void Sync()
    {
        // Parado, ni sus eventos vencen ni la cuenta corre aunque alguien la lea (el depurador, el panel).
        if (Frozen || _applying) return;
        ulong now = Core.Cycle;
        while (Next <= now) OnEvent(Next);
        Ticks(now);
    }

    public override void OnEvent(ulong cycle)
    {
        ulong caller = Core.Cycle;
        Core.Cycle = cycle;
        _applying = true;
        try
        {
            if (_counterNext <= cycle) Fire(_counterNext);
            Ticks(cycle);
            for (int b = 0; b < _pendingWrites.Length; b++)
                if (_pendingWrites[b] is { } change && _busyUntil[b] <= cycle)
                {
                    _pendingWrites[b] = null;
                    _busyUntil[b] = 0;
                    Configure(change);
                }
            Plan();
        }
        finally { _applying = false; Core.Cycle = caller; }
    }

    /// <summary>Tics entre <see cref="_base"/> y <paramref name="now"/>: sin cruzar ningún evento (los eventos van antes).</summary>
    private void Ticks(ulong now)
    {
        // Parado, la cuenta (y _base, el ciclo en que paró) no se mueve aunque alguien la lea.
        if (Frozen) return;
        if (!Counting || now <= _base)
        {
            if (now > _base) _base = now;
            return;
        }
        long ticks = (long)TickOf(now) - (long)TickOf(_base);
        _base = now;
        if (ticks != 0) Move(ticks);
    }

    private int Period(out int top)
    {
        top = Top;
        if (Dual) return Math.Max(2 * top, 1);
        // Una cuenta por encima de TOP (TCNT escrito alto o TOP bajado) sigue hasta MAX y vuelve a 0.
        if (_count > top) top = Max;
        return top + 1;
    }

    private int Phase(int top) => Dual && _down ? 2 * top - _count : _count;

    private void SetPhase(long phase, int top)
    {
        if (!Dual)
        {
            _count = (int)phase;
            return;
        }
        _down = phase > top;
        _count = (int)(_down ? 2 * top - phase : phase);
    }

    private void Move(long ticks)
    {
        int period = Period(out int top);
        long phase = Phase(top) + ticks;
        SetPhase(phase < period ? phase : phase % period, top);
    }

    /// <summary>Los tics hasta que la fase valga <paramref name="target"/> (al menos uno).</summary>
    private static long Until(int phase, int target, int period) => (((target - phase - 1) % period) + period) % period + 1;

    // Los ciclos que el preescalador estuvo parado: sus tics caen en múltiplos de N contados sin ellos, así la fase sigue donde quedó.
    // También con CS = 0: el preescalador corre aparte del CS (hoja del 328P, «Timer/Counter0 and Timer/Counter1 Prescalers») y para
    // con clkI/O.
    private ulong _skew;

    protected override void BeforeFreeze()
    {
        Sync();
        Outputs(stopped: true);
    }

    protected override void Resumed() => Outputs();

    protected override void Shift(ulong by)
    {
        _base += by;
        _skew += by;
        _asyncSkew += by;
        if (_counterNext != ulong.MaxValue) _counterNext += by;
        for (int b = 0; b < _busyUntil.Length; b++) if (_busyUntil[b] != 0) _busyUntil[b] += by;
    }

    private void Plan()
    {
        _counterNext = ulong.MaxValue;
        if (Counting)
        {
            int period = Period(out int top), phase = Phase(top);
            long best = long.MaxValue;
            foreach (int t in Targets(top, period)) best = Math.Min(best, Until(phase, t, period));
            _counterNext = CycleOfTick(TickOf(_base) + (ulong)best);
        }
        ulong next = _counterNext;
        for (int b = 0; b < _pendingWrites.Length; b++)
            if (_pendingWrites[b] is not null) next = Math.Min(next, _busyUntil[b]);
        Reschedule(next);
    }

    /// <summary>Las fases donde pasa algo: el paso por BOTTOM y por TOP, y las comparaciones (al dejar OCR subiendo; al llegar en doble pendiente).</summary>
    private IEnumerable<int> Targets(int top, int period)
    {
        yield return 0;
        if (Dual)
        {
            yield return top;
            for (int k = 0; k < Channels; k++)
                if (_ocr[k] is var ocr && ocr <= top)
                {
                    yield return ocr;
                    if (ocr > 0 && ocr < top) yield return 2 * top - ocr;
                }
        }
        else
        {
            for (int k = 0; k < Channels; k++)
                if (_ocr[k] is var ocr && ocr < period) yield return (ocr + 1) % period;
        }
    }

    /// <summary>El tic del evento: lleva la cuenta hasta él y hace lo que toque en esa fase.</summary>
    private void Fire(ulong cycle)
    {
        int n = Prescale;
        int period = Period(out int top);
        long before = Phase(top);
        // La fase justo antes del tic del evento y, tras moverla, la nueva.
        long ticks = (long)TickOf(cycle) - (long)TickOf(_base);
        _base = cycle;
        long phase = (before + ticks) % period;
        SetPhase(phase, top);
        var kind = Mode().Kind;
        bool bottom = phase == 0, atTop = Dual && phase == top;
        int left = (int)((phase - 1 + period) % period);
        for (int k = 0; k < Channels; k++)
        {
            int ocr = _ocr[k];
            bool match = Dual ? ocr <= top && (phase == ocr || phase == 2 * top - ocr) : left == ocr;
            if (match) Compare(k, cycle);
        }
        switch (kind)
        {
            case Kind.Normal:
            case Kind.Ctc:
                // TOV al pasar de MAX a 0 (en CTC solo si la cuenta llegó a MAX).
                if (bottom && (kind == Kind.Normal || period == Max + 1)) _tifr |= 1;
                if (kind == Kind.Ctc && bottom && Mode().From == TopFrom.Icr && period == _icr + 1) _tifr |= 0x20;
                break;
            case Kind.Fast:
                if (bottom)
                {
                    _tifr |= 1;
                    if (Mode().From == TopFrom.Icr) _tifr |= 0x20;
                    Load();
                }
                break;
            case Kind.PhaseCorrect:
                if (bottom) _tifr |= 1;
                if (atTop)
                {
                    if (Mode().From == TopFrom.Icr) _tifr |= 0x20;
                    Load();
                    TurnAtTop();
                }
                break;
            case Kind.PhaseFrequency:
                if (bottom)
                {
                    _tifr |= 1;
                    Load();
                }
                if (atTop && Mode().From == TopFrom.Icr) _tifr |= 0x20;
                break;
        }
        Irqs();
        Next = ulong.MaxValue;
        Plan();
        for (int k = 0; k < Channels; k++)
            if (_pins.TimerModulated(Oc(k))) _pins.Refresh(Oc(k));
    }

    /// <summary>Carga los OCR del búfer (PWM): si cambia el ciclo de trabajo, sale el PWM nuevo.</summary>
    private void Load()
    {
        if (_ocr.AsSpan().SequenceEqual(_ocrBuf)) return;
        Array.Copy(_ocrBuf, _ocr, 3);
        Outputs();
    }

    /// <summary>
    /// En TOP el contador siempre da la vuelta (§15.7.4), aunque la carga del búfer haya cambiado TOP: con uno mayor baja desde el viejo;
    /// con uno menor (shortcut) se queda en el nuevo TOP, que el chip alcanzaría bajando.
    /// </summary>
    private void TurnAtTop()
    {
        int top = Top;
        if (_count > top) _count = top;
        _down = _count < top;
    }

    private int Com(int which) => (_tccra >> (6 - 2 * which)) & 3;

    private int Oc(int which) => which switch { 0 => _s.OcA, 1 => _s.OcB, _ => _s.OcC };

    private void Compare(int which, ulong cycle)
    {
        _tifr |= (byte)(2 << which);
        if (Pwm)
        {
            if (Com(which) == 1 && which == 0 && Mode().From == TopFrom.Ocra) _oc[which] = !_oc[which];
            return;
        }
        int com = Com(which);
        if (com == 0) return;
        _oc[which] = com switch { 1 => !_oc[which], 2 => false, _ => true };
        int gpio = Oc(which);
        ulong now = Core.Cycle;
        Core.Cycle = cycle;
        Output(gpio, new PinOverride(null, _oc[which], Peripheral: false));
        Core.Cycle = now;
    }

    /// <summary>Lo que sacan OCnA y OCnB con la configuración de ahora (descriptor de PWM o el nivel del registro OC).</summary>
    private void Output(int gpio, PinOverride? value, PwmDescriptor? pwm = null)
    {
        int which = gpio == _s.OcA ? 0 : gpio == _s.OcB ? 1 : 2;
        _pins.SetTimerOutput(gpio, _s.Name, value, pwm, _pwm, () =>
        {
            Sync();
            return Pwm ? PwmLevel(which) : _oc[which];
        });
    }

    private bool PwmLevel(int which)
    {
        if (Com(which) == 1) return _oc[which];
        int ocr = _ocr[which];
        bool high = Dual ? ocr >= Top || _count < ocr || (_down && _count == ocr) : _count <= ocr;
        return Com(which) == 3 ? !high : high;
    }

    private void Outputs(bool stopped = false)
    {
        for (int which = 0; which < Channels; which++)
        {
            int gpio = Oc(which);
            if (gpio < 0) continue;
            int com = Com(which);
            var (kind, from, _) = Mode();
            bool halted = stopped || Frozen;
            bool connected = com != 0 && (!Pwm || com >= 2 || (which == 0 && from == TopFrom.Ocra));
            bool pwm = Pwm && com >= 2 && Prescale > 0 && !halted;
            // En PWM con TOP = OCRnA, COM = 01 conmuta OCnA en cada comparación: una onda cuadrada de periodo 2·(TOP+1).
            bool toggle = Pwm && com == 1 && which == 0 && from == TopFrom.Ocra && Prescale > 0 && !halted;
            if (pwm || toggle)
            {
                int top = Top, n = Prescale;
                ulong tickPs = _num * AvrChip.CyclePs / _den;
                ulong periodTicks, highTicks;
                int ocr = _ocr[which];
                if (toggle) (periodTicks, highTicks) = (Dual ? 4ul * (ulong)top : 2ul * ((ulong)top + 1), Dual ? 2ul * (ulong)top : (ulong)top + 1);
                else if (kind == Kind.Fast) (periodTicks, highTicks) = ((ulong)top + 1, (ulong)Math.Min(ocr + 1, top + 1));
                else (periodTicks, highTicks) = (2ul * (ulong)top, 2ul * (ulong)Math.Min(ocr, top));
                if (!toggle && com == 3) highTicks = periodTicks - highTicks;
                // OCR = 0 en PWM rápido no inversor deja un pico de un tic: lo que cuenta para el MNA es su valor medio.
                var d = new PwmDescriptor(gpio, which, false, periodTicks * tickPs, highTicks * tickPs, 0, (uint)Math.Max(1, (int)Math.Ceiling(Math.Log2(top + 1))), 1);
                Output(gpio, new PinOverride(null, highTicks * 2 >= periodTicks), d);
                continue;
            }
            Output(gpio, connected ? new PinOverride(null, Pwm ? PwmLevel(which) : _oc[which], Peripheral: false) : null);
        }
    }

    private void Irqs()
    {
        Core.SetIrq(_s.VectorOvf, (_tifr & _timsk & 1) != 0);
        Core.SetIrq(_s.VectorCompA, (_tifr & _timsk & 2) != 0);
        Core.SetIrq(_s.VectorCompB, (_tifr & _timsk & 4) != 0);
        if (_s.VectorCompC >= 0) Core.SetIrq(_s.VectorCompC, (_tifr & _timsk & 8) != 0);
        if (_s.VectorCapt >= 0) Core.SetIrq(_s.VectorCapt, (_tifr & _timsk & 0x20) != 0);
    }
}
