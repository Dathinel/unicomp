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
        int VectorCompA, int VectorCompB, int VectorOvf, int OcA, int OcB, int Icr = 0, int Tccrc = 0, int VectorCapt = -1);

    private enum Kind { Normal, Ctc, Fast, PhaseCorrect, PhaseFrequency }

    private enum TopFrom { Fixed, Ocra, Icr }

    private readonly Spec _s;
    private readonly AvrPorts _pins;
    private readonly Action<ulong, PwmDescriptor> _pwm;
    private readonly Action<string> _notice;
    private byte _tccra, _tccrb, _timsk, _tifr, _temp;
    private int _ocra, _ocrb, _ocraBuf, _ocrbBuf, _icr;
    // El contador como fase de su ciclo: subiendo, fase = cuenta; bajando (doble pendiente), fase = 2·TOP − cuenta.
    private int _count;
    private bool _down;
    private ulong _base;
    private readonly bool[] _oc = new bool[2];
    private readonly PwmDescriptor?[] _pwmSent = new PwmDescriptor?[2];

    public AvrTimer(AvrCore core, Spec spec, AvrPorts pins, Action<ulong, PwmDescriptor> pwm, Action<string> notice) : base(core)
    {
        (_s, _pins, _pwm, _notice) = (spec, pins, pwm, notice);
        core.MapIo(spec.Tccra, _ => _tccra, (_, v) => Configure(() => _tccra = v));
        core.MapIo(spec.Tccrb, _ => _tccrb, (_, v) => Configure(() => _tccrb = (byte)(v & (spec.Wide ? 0xDF : 0x0F))));
        if (spec.Tccrc != 0) core.MapIo(spec.Tccrc, _ => 0, null);
        core.MapIo(spec.Timsk, _ => _timsk, (_, v) => { _timsk = v; Irqs(); });
        core.MapIo(spec.Tifr, _ => { Sync(); return _tifr; }, (_, v) => { Sync(); _tifr &= (byte)~v; Irqs(); }, writeOneSemantics: true);
        if (spec.Wide)
        {
            Map16(spec.Tcnt, () => { Sync(); return _count; }, v => Configure(() => SetCount(v)));
            Map16(spec.Ocra, () => _ocraBuf, v => Configure(() => SetOcr(0, v)));
            Map16(spec.Ocrb, () => _ocrbBuf, v => Configure(() => SetOcr(1, v)));
            Map16(spec.Icr, () => _icr, v => Configure(() => _icr = v));
        }
        else
        {
            core.MapIo(spec.Tcnt, _ => { Sync(); return (byte)_count; }, (_, v) => Configure(() => SetCount(v)));
            core.MapIo(spec.Ocra, _ => (byte)_ocraBuf, (_, v) => Configure(() => SetOcr(0, v)));
            core.MapIo(spec.Ocrb, _ => (byte)_ocrbBuf, (_, v) => Configure(() => SetOcr(1, v)));
        }
        core.OnAcknowledge(spec.VectorCompA, _ => { _tifr &= unchecked((byte)~2); Irqs(); });
        core.OnAcknowledge(spec.VectorCompB, _ => { _tifr &= unchecked((byte)~4); Irqs(); });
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
        (_tccra, _tccrb, _timsk, _tifr, _temp) = (0, 0, 0, 0, 0);
        (_ocra, _ocrb, _ocraBuf, _ocrbBuf, _icr, _count, _down) = (0, 0, 0, 0, 0, 0, false);
        _base = Core.Cycle;
        _oc[0] = _oc[1] = false;
        Decode();
        Outputs();
        Irqs();
        Plan();
    }

    // Registros de 16 bits: el alto pasa por TEMP (se escribe primero y se lee después del bajo), como en el chip.
    private void Map16(int low, Func<int> read, Action<int> write)
    {
        Core.MapIo(low, _ => { int v = read(); _temp = (byte)(v >> 8); return (byte)v; }, (_, v) => write(_temp << 8 | v));
        Core.MapIo(low + 1, _ => _temp, (_, v) => _temp = v);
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
        // Todos los preescaladores del AVR son potencias de 2: los tics se cuentan con desplazamientos.
        _shift = _prescale > 0 ? System.Numerics.BitOperations.Log2((uint)_prescale) : 0;
    }

    private int _shift;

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
        _base = Core.Cycle;
    }

    private void SetOcr(int which, int v)
    {
        v &= Max;
        if (which == 0) _ocraBuf = v;
        else _ocrbBuf = v;
        // Sin PWM, OCR se escribe al momento; con PWM, en TOP o en BOTTOM.
        if (!Pwm)
        {
            if (which == 0) _ocra = v;
            else _ocrb = v;
        }
    }

    private void Configure(Action change)
    {
        Sync();
        int before = Prescale;
        change();
        Decode();
        if (Prescale == 0 && (_tccrb & 7) >= 6 && !_s.Name.EndsWith('2')) _notice($"{_s.Name}: el reloj externo (pin T) no está emulado; el temporizador queda parado");
        if (!Pwm) (_ocra, _ocrb) = (_ocraBuf, _ocrbBuf);
        if (before != Prescale) _base = Core.Cycle;
        if (Top < 1 && Dual) _notice($"{_s.Name}: TOP vale 0 en un modo de doble pendiente");
        Outputs();
        Plan();
    }

    private void Sync()
    {
        ulong now = Core.Cycle;
        while (Next <= now) Fire(Next);
        Ticks(now);
    }

    public override void OnEvent(ulong cycle)
    {
        while (Next <= cycle) Fire(Next);
        Ticks(cycle);
        Plan();
    }

    /// <summary>Tics entre <see cref="_base"/> y <paramref name="now"/>: sin cruzar ningún evento (los eventos van antes).</summary>
    private void Ticks(ulong now)
    {
        if (_prescale == 0 || now <= _base)
        {
            if (now > _base) _base = now;
            return;
        }
        long ticks = (long)(now >> _shift) - (long)(_base >> _shift);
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

    private void Plan()
    {
        int n = Prescale;
        if (n == 0)
        {
            Reschedule(ulong.MaxValue);
            return;
        }
        int period = Period(out int top), phase = Phase(top);
        long best = long.MaxValue;
        foreach (int t in Targets(top, period)) best = Math.Min(best, Until(phase, t, period));
        // La fase está al día en _base: el próximo evento cuenta los tics desde ahí.
        Reschedule((_base / (ulong)n + (ulong)best) * (ulong)n);
    }

    /// <summary>Las fases donde pasa algo: el paso por BOTTOM y por TOP, y las comparaciones (al dejar OCR subiendo; al llegar en doble pendiente).</summary>
    private IEnumerable<int> Targets(int top, int period)
    {
        yield return 0;
        if (Dual)
        {
            yield return top;
            foreach (int ocr in new[] { _ocra, _ocrb })
                if (ocr <= top)
                {
                    yield return ocr;
                    if (ocr > 0 && ocr < top) yield return 2 * top - ocr;
                }
        }
        else
        {
            foreach (int ocr in new[] { _ocra, _ocrb })
                if (ocr < period) yield return (ocr + 1) % period;
        }
    }

    /// <summary>El tic del evento: lleva la cuenta hasta él y hace lo que toque en esa fase.</summary>
    private void Fire(ulong cycle)
    {
        int n = Prescale;
        int period = Period(out int top);
        long before = Phase(top);
        // La fase justo antes del tic del evento y, tras moverla, la nueva.
        long ticks = (long)(cycle / (ulong)n) - (long)(_base / (ulong)n);
        _base = cycle;
        long phase = (before + ticks) % period;
        SetPhase(phase, top);
        var kind = Mode().Kind;
        bool matchA = false, matchB = false, bottom = phase == 0, atTop = Dual && phase == top;
        if (Dual)
        {
            matchA = _ocra <= top && (phase == _ocra || phase == 2 * top - _ocra);
            matchB = _ocrb <= top && (phase == _ocrb || phase == 2 * top - _ocrb);
        }
        else
        {
            int left = (int)((phase - 1 + period) % period);
            matchA = left == _ocra;
            matchB = left == _ocrb;
        }
        if (matchA) Compare(0, cycle);
        if (matchB) Compare(1, cycle);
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
    }

    /// <summary>Carga los OCR del búfer (PWM): si cambia el ciclo de trabajo, sale el PWM nuevo.</summary>
    private void Load()
    {
        if (_ocra == _ocraBuf && _ocrb == _ocrbBuf) return;
        (_ocra, _ocrb) = (_ocraBuf, _ocrbBuf);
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

    private int Com(int which) => (_tccra >> (which == 0 ? 6 : 4)) & 3;

    private void Compare(int which, ulong cycle)
    {
        _tifr |= (byte)(which == 0 ? 2 : 4);
        if (Pwm) return;
        int com = Com(which);
        if (com == 0) return;
        _oc[which] = com switch { 1 => !_oc[which], 2 => false, _ => true };
        int gpio = which == 0 ? _s.OcA : _s.OcB;
        ulong now = Core.Cycle;
        Core.Cycle = cycle;
        _pins.SetOverride(gpio, new PinOverride(null, _oc[which], Peripheral: false));
        Core.Cycle = now;
    }

    /// <summary>Lo que sacan OCnA y OCnB con la configuración de ahora (descriptor de PWM o el nivel del registro OC).</summary>
    private void Outputs()
    {
        for (int which = 0; which < 2; which++)
        {
            int gpio = which == 0 ? _s.OcA : _s.OcB;
            if (gpio < 0) continue;
            int com = Com(which);
            var (kind, from, _) = Mode();
            bool pwm = Pwm && com >= 2 && Prescale > 0;
            // En PWM con TOP = OCRnA, COM = 01 conmuta OCnA en cada comparación: una onda cuadrada de periodo 2·(TOP+1).
            bool toggle = Pwm && com == 1 && which == 0 && from == TopFrom.Ocra && Prescale > 0;
            if (pwm || toggle)
            {
                int top = Top, n = Prescale;
                ulong tickPs = (ulong)n * AvrChip.CyclePs;
                ulong periodTicks, highTicks;
                int ocr = which == 0 ? _ocra : _ocrb;
                if (toggle) (periodTicks, highTicks) = (Dual ? 4ul * (ulong)top : 2ul * ((ulong)top + 1), Dual ? 2ul * (ulong)top : (ulong)top + 1);
                else if (kind == Kind.Fast) (periodTicks, highTicks) = ((ulong)top + 1, (ulong)Math.Min(ocr + 1, top + 1));
                else (periodTicks, highTicks) = (2ul * (ulong)top, 2ul * (ulong)Math.Min(ocr, top));
                if (!toggle && com == 3) highTicks = periodTicks - highTicks;
                // OCR = 0 en PWM rápido no inversor deja un pico de un tic: lo que cuenta para el MNA es su valor medio.
                var d = new PwmDescriptor(gpio, which, false, periodTicks * tickPs, highTicks * tickPs, 0, (uint)Math.Max(1, (int)Math.Ceiling(Math.Log2(top + 1))), 1);
                _pins.SetOverride(gpio, new PinOverride(null, highTicks * 2 >= periodTicks));
                if (_pwmSent[which] != d)
                {
                    _pwmSent[which] = d;
                    _pwm(Core.Cycle, d);
                }
                continue;
            }
            if (_pwmSent[which] is { } sent)
            {
                _pwmSent[which] = null;
                _pwm(Core.Cycle, sent with { Flags = 0, HighPs = 0 });
            }
            _pins.SetOverride(gpio, com != 0 && !Pwm ? new PinOverride(null, _oc[which], Peripheral: false) : null);
        }
    }

    private void Irqs()
    {
        Core.SetIrq(_s.VectorOvf, (_tifr & _timsk & 1) != 0);
        Core.SetIrq(_s.VectorCompA, (_tifr & _timsk & 2) != 0);
        Core.SetIrq(_s.VectorCompB, (_tifr & _timsk & 4) != 0);
        if (_s.VectorCapt >= 0) Core.SetIrq(_s.VectorCapt, (_tifr & _timsk & 0x20) != 0);
    }
}
