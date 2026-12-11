// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Rp2040;

/// <summary>
/// Una UART PL011 (§4.2): FIFO de 32 en cada sentido (o de 1 sin FEN), baudios = clk_peri·4 / (64·IBRD + FBRD) tomados al escribir
/// LCR_H, trama de 1 + 5–8 + paridad + 1–2 bits; interrupciones de recepción por umbral (IFLS), de tiempo de espera (32 bits sin datos),
/// de envío por umbral y de desbordamiento. Cada byte sale hacia el mundo al empezar su trama, como la frontera de F1 (UART 1 y 2 del
/// monitor: la 0 es el USB). Control de flujo (§4.2.4.5): con CTSEN no empieza ninguna trama con nCTS alto (en su pin de función UART;
/// sin pin, como si estuviera bajo) y cada cambio de nCTS pone CTSRMIS; con RTSEN, nRTS baja mientras la FIFO de recepción no llega a su
/// umbral (IFLS) y sube al llegar. Simplificación declarada: sin errores de trama ni de paridad en recepción.
/// </summary>
public sealed class RpUart : RpPeripheral
{
    private readonly int _index;
    private readonly Queue<byte> _tx = new();
    private readonly Queue<ushort> _rx = new();
    private readonly Queue<(ulong Ps, byte Value)> _incoming = new();
    private uint _ibrd, _fbrd, _latchedDiv, _lcrh, _cr = 0x300, _ifls = 0x12, _imsc, _ris, _dmacr, _rsr, _ilpr;
    private bool _sending;
    private readonly RpEvent _txDone, _rxArrive, _rxTimeout;

    public RpUart(Rp2040Chip chip, int index) : base(chip)
    {
        _index = index;
        _txDone = new RpEvent(chip, _ => TxDone());
        _rxArrive = new RpEvent(chip, _ => RxArrive());
        _rxTimeout = new RpEvent(chip, _ => { if (_rx.Count > 0) { _ris |= 1u << 6; Irq(); } });
    }

    /// <summary>La señal de la frontera de su TX y su RX (las de la UART 1 y 2 del ESP32 que entiende <see cref="Cosim.CircuitMcuPort"/>).</summary>
    public int Signal => _index == 0 ? 17 : 198;

    /// <summary>El número de la UART en el monitor serie (0 es el USB).</summary>
    public int MonitorIndex => _index + 1;

    public override void Reset()
    {
        _tx.Clear();
        _rx.Clear();
        _incoming.Clear();
        _txDone.Cancel();
        _rxArrive.Cancel();
        _rxTimeout.Cancel();
        (_ibrd, _fbrd, _latchedDiv, _lcrh, _cr, _ifls, _imsc, _ris, _dmacr, _rsr, _ilpr, _sending) = (0, 0, 0, 0, 0x300, 0x12, 0, 0, 0, 0, 0, false);
        Irq();
        Chip.Gpio.Refresh();
    }

    private bool Enabled => (_cr & 1) != 0;

    private bool Fifo => (_lcrh & 0x10) != 0;

    private int Depth => Fifo ? 32 : 1;

    public uint Baud => _latchedDiv == 0 ? 0 : (uint)(Chip.Clocks.PeriHz * 4 / _latchedDiv);

    private int FrameBits => 1 + 5 + (int)(_lcrh >> 5 & 3) + ((_lcrh & 2) != 0 ? 1 : 0) + ((_lcrh & 8) != 0 ? 2 : 1);

    private ulong FramePs => _latchedDiv == 0 || Chip.Clocks.PeriHz == 0 ? 1_000_000_000 : RpClocks.Ps((ulong)_latchedDiv * 16 * (ulong)FrameBits / 64, Chip.Clocks.PeriHz);

    public bool TxReady => _tx.Count < Depth;

    public bool RxReady => _rx.Count > 0;

    public RpPinDrive PinDrive(int role) => role switch
    {
        0 => new RpPinDrive((_lcrh & 1) == 0, Enabled && (_cr & 0x100) != 0, Signal),
        1 => new RpPinDrive(false, false, Signal),
        3 => new RpPinDrive((_cr & 1u << 14) != 0 ? _rx.Count >= Threshold(_ifls >> 3 & 7, Depth) : (_cr & 0x800) == 0, Enabled),
        _ => default,
    };

    public override uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x000:
            {
                if (_rx.Count == 0) return 0;
                ushort v = _rx.Dequeue();
                _rsr = (uint)(v >> 8) & 0xF;
                RxLevel();
                return v;
            }
            case 0x004: return _rsr;
            case 0x018:
                return (_sending || _tx.Count > 0 ? 8u : 0) | (_rx.Count == 0 ? 0x10u : 0) | (_tx.Count >= Depth ? 0x20u : 0)
                    | (_rx.Count >= Depth ? 0x40u : 0) | (_tx.Count == 0 ? 0x80u : 0) | (CtsHigh ? 0 : 1u);
            case 0x020: return _ilpr;
            case 0x024: return _ibrd;
            case 0x028: return _fbrd;
            case 0x02C: return _lcrh;
            case 0x030: return _cr;
            case 0x034: return _ifls;
            case 0x038: return _imsc;
            case 0x03C: return _ris;
            case 0x040: return _ris & _imsc;
            case 0x048: return _dmacr;
            case 0xFE0: return 0x11;
            case 0xFE4: return 0x10;
            case 0xFE8: return 0x34;
            case 0xFEC: return 0x00;
            case 0xFF0: return 0x0D;
            case 0xFF4: return 0xF0;
            case 0xFF8: return 0x05;
            case 0xFFC: return 0xB1;
            default: return 0;
        }
    }

    public override uint Peek(uint offset) => offset == 0 ? (_rx.Count > 0 ? _rx.Peek() : 0u) : Read(offset);

    public override void Write(uint offset, uint value, uint mask)
    {
        switch (offset)
        {
            case 0x000:
                // Con la FIFO TX llena el dato se pierde sin bandera (OERIS es solo de recepción).
                if (_tx.Count >= Depth) return;
                _tx.Enqueue((byte)value);
                TxLevel();
                Kick();
                break;
            case 0x004: _rsr = 0; break;
            case 0x020: _ilpr = Merge(_ilpr, value, mask) & 0xFF; break;
            case 0x024: _ibrd = Merge(_ibrd, value, mask) & 0xFFFF; break;
            case 0x028: _fbrd = Merge(_fbrd, value, mask) & 0x3F; break;
            case 0x02C:
                _lcrh = Merge(_lcrh, value, mask) & 0xFF;
                _latchedDiv = 64 * _ibrd + _fbrd;
                Chip.Gpio.Refresh();
                break;
            case 0x030:
                _cr = Merge(_cr, value, mask) & 0xFF87;
                Chip.Gpio.Refresh();
                Kick();
                break;
            case 0x034: _ifls = Merge(_ifls, value, mask) & 0x3F; RxLevel(); TxLevel(); break;
            case 0x038: _imsc = Merge(_imsc, value, mask) & 0x7FF; Irq(); break;
            case 0x044: _ris = ClearOnOne(_ris, value, mask); Irq(); break;
            case 0x048: _dmacr = Merge(_dmacr, value, mask) & 7; break;
        }
    }

    private static int Threshold(uint sel, int depth) => depth == 1 ? 1 : sel switch { 0 => 4, 1 => 8, 2 => 16, 3 => 24, _ => 28 };

    private int CtsPin()
    {
        for (int pin = 0; pin < RpGpio.Pins; pin++)
            if ((pin & 3) == 2 && ((pin + 4) >> 3 & 1) == _index && Chip.Gpio.Function(pin) == RpGpio.FuncUart) return pin;
        return -1;
    }

    /// <summary>nCTS alto en su pin (el otro no deja mandar).</summary>
    private bool CtsHigh => CtsPin() is var p && p >= 0 && Chip.Gpio.Level(p);

    /// <summary>Cambió algún pin de entrada: si fue el de CTS, CTSRMIS y quizá vuelve a mandar.</summary>
    public void InputsChanged(uint changed)
    {
        // Los pines que pueden ser su CTS (GP2, 14, 18 la UART0; GP6, 10, 22, 26 la UART1): el resto ni se mira.
        if ((changed & (_index == 0 ? 0x00044004u : 0x04400440u)) == 0) return;
        int p = CtsPin();
        if (p < 0 || (changed >> p & 1) == 0) return;
        _ris |= 2;
        Irq();
        Kick();
    }

    private void RxLevel()
    {
        if ((_cr & 1u << 14) != 0) Chip.Gpio.Refresh();
        if (_rx.Count >= Threshold(_ifls >> 3 & 7, Depth)) _ris |= 1u << 4;
        else _ris &= ~(1u << 4);
        if (_rx.Count == 0) _ris &= ~(1u << 6);
        Irq();
        if ((_dmacr & 3) != 0) Chip.Dma.Poll();
    }

    private void TxLevel()
    {
        // TXRIS sube al bajar la FIFO hasta el umbral y baja al llenarla por encima (o con ICR).
        int threshold = Fifo ? Threshold(_ifls & 7, 32) : 0;
        if (_tx.Count > threshold) _ris &= ~(1u << 5);
        Irq();
        if ((_dmacr & 3) != 0) Chip.Dma.Poll();
    }

    private void Kick()
    {
        if (_sending || _tx.Count == 0 || !Enabled || (_cr & 0x100) == 0) return;
        if ((_cr & 1u << 15) != 0 && CtsHigh) return;
        byte b = _tx.Dequeue();
        _sending = true;
        ulong frame = FramePs;
        Chip.Host.UartByte(Chip.NowNs, MonitorIndex, Baud, (uint)Math.Min(frame / 1000, uint.MaxValue), b);
        int threshold = Fifo ? Threshold(_ifls & 7, 32) : 0;
        if (_tx.Count <= threshold) _ris |= 1u << 5;
        TxLevel();
        _txDone.Arm(Chip.NowPs + frame);
    }

    private void TxDone()
    {
        _sending = false;
        Kick();
    }

    /// <summary>Bytes que llegan del mundo a partir de <paramref name="ps"/>, uno por trama.</summary>
    public void Receive(ulong ps, ReadOnlySpan<byte> bytes)
    {
        ulong frame = FramePs;
        ulong t = Math.Max(ps, _incoming.Count > 0 ? _lastIncoming : 0);
        foreach (byte b in bytes)
        {
            t += frame;
            _incoming.Enqueue((t, b));
        }
        _lastIncoming = t;
        if (!_rxArrive.Armed && _incoming.Count > 0) _rxArrive.Arm(_incoming.Peek().Ps);
    }

    private ulong _lastIncoming;

    private void RxArrive()
    {
        if (_incoming.Count == 0) return;
        var (_, b) = _incoming.Dequeue();
        if (Enabled && (_cr & 0x200) != 0)
        {
            if (_rx.Count >= Depth)
            {
                _ris |= 1u << 10;
                _rsr |= 8;
            }
            else _rx.Enqueue(b);
            RxLevel();
            _rxTimeout.Arm(Chip.NowPs + FramePs * 32 / (ulong)FrameBits);
        }
        if (_incoming.Count > 0) _rxArrive.Arm(_incoming.Peek().Ps);
    }

    private void Irq() => Chip.SetIrq(Rp2040Chip.IrqUart0 + _index, (_ris & _imsc) != 0);
}
