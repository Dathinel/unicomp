// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Avr;

/// <summary>
/// El ADC de 10 bits de los megaAVR (ADMUX, ADCSRA, ADCSRB, ADCL/ADCH): la conversión dura 13 ciclos de su reloj (25 la primera
/// tras ADEN) con el preescalador de ADPS; la muestra se toma a 1,5 ciclos de empezar (13,5 la primera) y vale
/// ⌊V·1024 / Vref⌋ entre 0 y 1023. Referencias AVcc (la tensión de la placa), 1,1 V interna y AREF (se toma AVcc y se avisa). Canales:
/// los ocho pines, la banda prohibida de 1,1 V y masa. Modo libre (ADATE con ADTS = 0) encadena conversiones. Simplificaciones
/// declaradas: sin el sensor de temperatura ni los demás disparos automáticos, y sin el bloqueo de ADCH tras leer ADCL.
/// </summary>
public sealed class AvrAdc : AvrPeripheral
{
    public const int Admux = 0x7C, Adcsra = 0x7A, Adcsrb = 0x7B, Adcl = 0x78, Adch = 0x79, Didr0 = 0x7E;

    private readonly Func<int, ulong, double> _sample;
    private readonly Func<double> _vcc;
    private readonly Action<string> _notice;
    private readonly int _vector;
    private readonly bool _mega;
    private byte _admux, _adcsra, _adcsrb;
    private byte _conversionMux, _conversionMux5;
    private int _result;
    private bool _first = true;
    private ulong _sampleAt;
    private double _held;

    // sample: La tensión (V, respecto a la masa) del canal en ese ciclo.
    // mega: el ADC del ATmega2560 (16 canales con MUX5 en ADCSRB, 1,1 y 2,56 V internas).
    public AvrAdc(AvrCore core, int vector, Func<int, ulong, double> sample, Func<double> vcc, Action<string> notice, bool mega = false) : base(core)
    {
        _mega = mega;
        (_vector, _sample, _vcc, _notice) = (vector, sample, vcc, notice);
        core.MapIo(Admux, _ => _admux, (_, v) => _admux = v);
        core.MapIo(Adcsrb, _ => _adcsrb, (_, v) => _adcsrb = v);
        core.MapIo(Adcsra, _ => _adcsra, (_, v) => WriteControl(v));
        core.MapIo(Adcl, _ => (byte)((_admux & 0x20) != 0 ? _result << 6 : _result), null);
        core.MapIo(Adch, _ => (byte)((_admux & 0x20) != 0 ? _result >> 2 : _result >> 8), null);
        core.MapIo(Didr0, a => core.Data[a], (a, v) => core.Data[a] = v);
        core.OnAcknowledge(vector, _ => { _adcsra &= unchecked((byte)~0x10); Irq(); });
    }

    /// <summary>Conversiones hechas desde el arranque (para la tarjeta del micro).</summary>
    public ulong Conversions { get; private set; }

    public void Reset()
    {
        (_admux, _adcsra, _adcsrb, _result, _first) = (0, 0, 0, 0, true);
        Next = ulong.MaxValue;
        Irq();
        Core.Reschedule();
    }

    private int Divider => Math.Max(2, 1 << (_adcsra & 7));

    private void WriteControl(byte v)
    {
        bool wasOn = (_adcsra & 0x80) != 0, busy = (_adcsra & 0x40) != 0;
        // ADIF se borra escribiendo un 1; ADSC no se puede borrar escribiendo 0 mientras convierte.
        byte flags = (byte)(_adcsra & 0x10 & ~v);
        _adcsra = (byte)((v & ~0x10 & ~0x40) | flags | (busy ? 0x40 : 0));
        if ((v & 0x80) == 0)
        {
            _adcsra &= unchecked((byte)~0x40);
            _first = true;
            Reschedule(ulong.MaxValue);
        }
        else if (!wasOn) _first = true;
        if ((v & 0x40) != 0 && (v & 0x80) != 0 && !busy) Start(Now);
        if ((v & 0x20) != 0 && (_adcsrb & 7) != 0) _notice("ADC: solo el modo libre (ADTS = 0) dispara solo; los demás disparos automáticos no están emulados");
        Irq();
    }

    private void Start(ulong at)
    {
        (_conversionMux, _conversionMux5) = (_admux, (byte)(_adcsrb & 8));
        _adcsra |= 0x40;
        int clocks = _first ? 25 : 13;
        double sampleClocks = _first ? 13.5 : 1.5;
        _first = false;
        _sampleAt = at + (ulong)(sampleClocks * Divider);
        _held = double.NaN;
        Reschedule(Math.Min(_sampleAt, at + (ulong)(clocks * Divider)));
        _end = at + (ulong)(clocks * Divider);
    }

    private ulong _end;

    /// <summary>Al entrar en ADC Noise Reduction con el ADC encendido y parado, la conversión arranca sola (hoja, «ADC Noise Reduction Mode»).</summary>
    public void StartOnNoiseReduction()
    {
        if ((_adcsra & 0xC0) != 0x80) return;
        Start(Now);
        Irq();
    }

    protected override void Shift(ulong by) => (_sampleAt, _end) = (_sampleAt + by, _end + by);

    public override void OnEvent(ulong cycle)
    {
        if (double.IsNaN(_held) && cycle >= _sampleAt)
        {
            _held = Measure(cycle);
            if (cycle < _end)
            {
                Next = _end;
                return;
            }
        }
        if (cycle < _end) return;
        _result = (int)_held;
        Conversions++;
        _adcsra = (byte)((_adcsra & ~0x40) | 0x10);
        Next = ulong.MaxValue;
        if ((_adcsra & 0x20) != 0 && (_adcsrb & 7) == 0 && (_adcsra & 0x80) != 0) StartFree(cycle);
        Irq();
    }

    private void StartFree(ulong cycle)
    {
        Start(cycle);
        Next = Math.Min(_sampleAt, _end);
    }

    private double Measure(ulong cycle)
    {
        int refs = _conversionMux >> 6;
        double vref = refs switch { 3 => _mega ? 2.56 : 1.1, 2 when _mega => 1.1, _ => _vcc() };
        if (refs == 0) _notice("ADC: la referencia AREF no está conectada en el modelo; se toma AVcc");
        // El canal: en el 328P MUX3:0 (0–7 pines, 14 la banda prohibida de 1,1 V, 15 masa); en el 2560 MUX5:0 con MUX5 en ADCSRB
        // (0x00–0x07 y 0x20–0x27 los 16 pines, 0x1E la banda prohibida, 0x1F masa).
        int mux = _mega ? (_conversionMux & 0x1F) | (_conversionMux5 << 2) : _conversionMux & 0xF;
        int channel = _mega ? mux switch { < 8 => mux, >= 0x20 and < 0x28 => mux - 0x18, _ => -1 } : mux < 8 ? mux : -1;
        bool bandgap = _mega ? mux == 0x1E : mux == 14, ground = _mega ? mux == 0x1F : mux == 15;
        double vin;
        if (channel >= 0)
        {
            vin = _sample(channel, cycle);
            if (double.IsNaN(vin))
            {
                // shortcut: un pin al aire lee 0 (el chip real lee lo que quede en el condensador de muestreo).
                _notice($"ADC: el canal {channel} está al aire; lee 0");
                return 0;
            }
        }
        else if (bandgap) vin = 1.1;
        else if (ground) vin = 0;
        else
        {
            _notice($"ADC: el canal {mux} (sensor de temperatura, diferencial o reservado) no está emulado; lee 0");
            return 0;
        }
        if (vref <= 0) return 1023;
        return Math.Clamp(Math.Floor(vin * 1024 / vref), 0, 1023);
    }

    private void Irq() => Core.SetIrq(_vector, (_adcsra & 0x18) == 0x18);
}
