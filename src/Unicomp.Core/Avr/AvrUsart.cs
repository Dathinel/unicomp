// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Avr;

/// <summary>
/// La USART en modo asíncrono (UDRn, UCSRnA/B/C, UBRRn): la trama dura (1 + datos + paridad + parada) bits de 16·(UBRR+1) ciclos
/// (8 con U2X). Al escribir UDR con el registro de desplazamiento libre la trama empieza en el acto y UDRE sigue a 1; si no, espera
/// en el búfer y UDRE baja. TXC sube al acabar la última. Cada byte sale al mundo al empezar su trama, con su baudio y su
/// duración. Lo que llega del mundo se recibe trama a trama en su ciclo, con una FIFO de dos bytes y la bandera DOR si se pierde
/// uno. Interrupciones RX, UDRE y TX. Simplificaciones declaradas: sin modo síncrono, sin 9 bits ni detección de errores de trama
/// o paridad (lo que llega del mundo siempre está bien formado).
/// </summary>
public sealed class AvrUsart : AvrPeripheral
{
    public sealed record Spec(int Udr, int Ucsra, int Ucsrb, int Ucsrc, int Ubrrl, int Ubrrh, int VectorRx, int VectorUdre, int VectorTx, int TxGpio, int RxGpio, int Index);

    /// <summary>Señal de la frontera del TX y del RX de la UART0 (la misma que entiende <see cref="Cosim.CircuitMcuPort"/>: U0TXD/U0RXD).</summary>
    public const int Signal = 14;

    private readonly Spec _s;
    private readonly AvrPorts _pins;
    private readonly Action<ulong, uint, uint, byte> _tx;
    private byte _a = 0x20, _b, _c = 0x06, _ubrrh, _ubrrl;
    private int? _buffer;
    private ulong _txEnd = ulong.MaxValue;
    private readonly Queue<byte> _fifo = new();
    private readonly Queue<(ulong At, byte Value, bool Start)> _incoming = new();
    private int _rxShift = -1;
    private byte _rxMask;

    // tx: (ciclo, baudio, ns de la trama, byte) al empezar cada trama.
    public AvrUsart(AvrCore core, Spec spec, AvrPorts pins, Action<ulong, uint, uint, byte> tx, Action<string>? notice = null) : base(core)
    {
        (_s, _pins, _tx) = (spec, pins, tx);
        core.MapIo(spec.Udr, _ => ReadData(), (_, v) => WriteData(v));
        core.MapPeek(spec.Udr, () => _fifo.TryPeek(out byte head) ? head : (byte)0);
        core.MapIo(spec.Ucsra, _ => _a, (_, v) => { _a = (byte)((_a & ~0x03 & ~(v & 0x40)) | (v & 0x03)); Irqs(); });
        core.MapIo(spec.Ucsrb, _ => _b, (_, v) => WriteControl(v));
        core.MapIo(spec.Ucsrc, _ => _c, (_, v) =>
        {
            _c = v;
            if ((v & 0xC0) != 0) notice?.Invoke("USART: el modo síncrono y el de SPI maestro (UMSEL) no están emulados; sigue como asíncrona");
        });
        core.MapIo(spec.Ubrrl, _ => _ubrrl, (_, v) => _ubrrl = v);
        core.MapIo(spec.Ubrrh, _ => _ubrrh, (_, v) => _ubrrh = (byte)(v & 0x0F));
        core.OnAcknowledge(spec.VectorTx, _ => { _a &= unchecked((byte)~0x40); Irqs(); });
    }

    public int Index => _s.Index;

    public void Reset()
    {
        (_a, _b, _c, _ubrrh, _ubrrl, _buffer, _txEnd) = (0x20, 0, 0x06, 0, 0, null, ulong.MaxValue);
        _fifo.Clear();
        _incoming.Clear();
        _rxShift = -1;
        Pins();
        Irqs();
        Reschedule(ulong.MaxValue);
    }

    /// <summary>Ciclos por bit con la configuración de ahora.</summary>
    public int BitCycles => ((_a & 0x02) != 0 ? 8 : 16) * ((_ubrrh << 8 | _ubrrl) + 1);

    /// <summary>Bits por trama: arranque, datos (5–9), paridad y parada.</summary>
    public int FrameBits
    {
        get
        {
            int size = (_c >> 1) & 3, data = (_b & 0x04) != 0 && size == 3 ? 9 : 5 + size;
            return 1 + data + (((_c >> 4) & 3) >= 2 ? 1 : 0) + ((_c & 0x08) != 0 ? 2 : 1);
        }
    }

    public uint Baud => (uint)Math.Round(AvrChip.ClockHz / BitCycles);

    private byte DataMask => (byte)((1 << (5 + ((_c >> 1) & 3))) - 1);

    private ulong FrameCycles => (ulong)(BitCycles * FrameBits);

    private uint FrameNs => (uint)Math.Round(FrameCycles * 1e9 / AvrChip.ClockHz);

    /// <summary>Bytes que llegan del mundo: el primero empieza en <paramref name="cycle"/> y cada uno ocupa una trama.</summary>
    public void Receive(ulong cycle, ReadOnlySpan<byte> bytes)
    {
        // Con clkI/O parado (dormido) el receptor no muestrea: esos bytes no llegan (sin DOR).
        if (Frozen)
        {
            Dropped += bytes.Length;
            return;
        }
        ulong at = Math.Max(cycle, _incoming.Count > 0 ? _lastIncoming : 0);
        foreach (byte b in bytes)
        {
            _incoming.Enqueue((at, b, true));
            at += FrameCycles;
            _incoming.Enqueue((at, b, false));
        }
        _lastIncoming = at;
        Plan();
    }

    private ulong _lastIncoming;

    /// <summary>Bytes que se perdieron por la FIFO llena o con el receptor apagado.</summary>
    public long Dropped { get; private set; }

    private byte ReadData()
    {
        if (_fifo.Count == 0) return 0;
        byte v = _fifo.Dequeue();
        if (_rxShift >= 0)
        {
            _fifo.Enqueue((byte)_rxShift);
            _rxShift = -1;
        }
        if (_fifo.Count == 0) _a &= unchecked((byte)~0x80);
        _a &= unchecked((byte)~0x08);
        Irqs();
        return v;
    }

    private void WriteData(byte v)
    {
        if ((_b & 0x08) == 0) return;
        // Parada (gdb con el micro dormido), el byte se queda en el búfer (UDRE a 0) y la trama sale al volver el reloj.
        if (_txEnd == ulong.MaxValue && !Frozen) StartFrame(Now, v);
        else if (_buffer is null)
        {
            _buffer = v;
            _a &= unchecked((byte)~0x20);
        }
        Irqs();
    }

    private void StartFrame(ulong cycle, byte v)
    {
        _txEnd = cycle + FrameCycles;
        _tx(cycle, Baud, FrameNs, (byte)(v & DataMask));
        Plan();
    }

    private void WriteControl(byte v)
    {
        bool wasTx = (_b & 0x08) != 0;
        _b = (byte)((v & ~0x02) | (_b & 0x02));
        // shortcut: apagar TXEN corta lo pendiente al momento (el chip acaba la trama en curso); UDRE vuelve a 1.
        if (wasTx && (v & 0x08) == 0)
        {
            (_buffer, _txEnd) = (null, ulong.MaxValue);
            _a |= 0x20;
        }
        if ((_b & 0x10) == 0)
        {
            _fifo.Clear();
            _rxShift = -1;
            _a &= unchecked((byte)~0x88);
        }
        Pins();
        Irqs();
        Plan();
    }

    private void Pins()
    {
        // La señal de la UART n de la frontera (U0, U1 y U2 del ESP32; 255 para la cuarta del 2560).
        int signal = _s.Index switch { 0 => Signal, 1 => 17, 2 => 198, _ => 255 };
        _pins.SetOverride(_s.TxGpio, (_b & 0x08) != 0 ? new PinOverride(true, true, Signal: signal) : null);
        _pins.SetOverride(_s.RxGpio, (_b & 0x10) != 0 ? new PinOverride(false, null, Signal: signal) : null);
    }

    protected override void Resumed()
    {
        if (_txEnd != ulong.MaxValue || _buffer is not int next) return;
        _buffer = null;
        _a |= 0x20;
        StartFrame(Core.Cycle, (byte)next);
        Irqs();
    }

    protected override void Shift(ulong by)
    {
        if (_txEnd != ulong.MaxValue) _txEnd += by;
        // Lo que estaba entrando al parar sigue entrando al volver.
        int n = _incoming.Count;
        for (int i = 0; i < n; i++)
        {
            var (at, value, start) = _incoming.Dequeue();
            _incoming.Enqueue((at + by, value, start));
        }
        if (n > 0) _lastIncoming += by;
    }

    private void Plan()
    {
        ulong next = _txEnd;
        if (_incoming.TryPeek(out var r)) next = Math.Min(next, r.At);
        Reschedule(next);
    }

    public override void OnEvent(ulong cycle)
    {
        if (_txEnd <= cycle)
        {
            ulong end = _txEnd;
            _txEnd = ulong.MaxValue;
            if (_buffer is int next)
            {
                _buffer = null;
                _a |= 0x20;
                StartFrame(end, (byte)next);
            }
            else _a |= 0x40;
        }
        while (_incoming.TryPeek(out var r) && r.At <= cycle)
        {
            _incoming.Dequeue();
            if (r.Start)
            {
                _rxMask = DataMask;
                // Dos bytes en FIFO y otro esperando en el desplazador: solo un START nuevo destruye ese tercero.
                if ((_b & 0x10) != 0 && _rxShift >= 0)
                {
                    _rxShift = -1;
                    _a |= 0x08;
                    Dropped++;
                }
            }
            else if ((_b & 0x10) == 0) Dropped++;
            else if (_fifo.Count >= 2) _rxShift = r.Value & _rxMask;
            else
            {
                _fifo.Enqueue((byte)(r.Value & _rxMask));
                _a |= 0x80;
            }
        }
        Irqs();
        ulong n = _txEnd;
        if (_incoming.TryPeek(out var q)) n = Math.Min(n, q.At);
        Next = n;
    }

    private void Irqs()
    {
        Core.SetIrq(_s.VectorRx, (_a & 0x80) != 0 && (_b & 0x80) != 0);
        Core.SetIrq(_s.VectorUdre, (_a & 0x20) != 0 && (_b & 0x20) != 0);
        Core.SetIrq(_s.VectorTx, (_a & 0x40) != 0 && (_b & 0x40) != 0);
    }
}
