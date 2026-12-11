// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cosim;

namespace Unicomp.Core.Rp2040;

/// <summary>
/// Un SPI PL022 (§4.4): FIFO de 8 en cada sentido, tramas de 4 a 16 bits a clk_peri / (CPSDVSR·(1 + SCR)). Como maestro, cada trama
/// la contesta el dispositivo del mundo (o el micro esclavo) con el CS bajo por la llamada de SPI (<see cref="CosimRecords.CallSpi"/>,
/// con los pines SCK, TX y RX para comprobar el cableado y el CSn propio si lo lleva el SPI) al empezar, y su respuesta entra en la FIFO
/// de recepción al acabar; las de más de 8 bits van en dos llamadas (primero el byte alto). Formatos (CR0.FRF): Motorola; TI, con el
/// FSS bajo en reposo y un pulso alto de un bit antes de cada trama; Microwire, semidúplex: la orden de 8 bits y después DSS bits del
/// esclavo. Como esclavo (CR1.MS) es un <see cref="ISpiTarget"/>: el maestro cambia cada byte por el de su FIFO de envío (0 si está
/// vacía; con SOD, 0xFF porque no saca nada) y el suyo entra en la de recepción, con el tiempo de espera de 32 bits (RTRIS).
/// </summary>
public sealed class RpSpi : RpPeripheral, ISpiTarget
{
    private readonly int _index;
    private readonly Queue<ushort> _tx = new(), _rx = new();
    private uint _cr0, _cr1, _cpsr, _imsc, _ris, _dmacr;
    private bool _busy;
    private ushort _reply;
    private readonly RpEvent _done, _fssEnd, _rxTimeout;
    private bool _fss;
    private int _slaveHigh = -1;

    public RpSpi(Rp2040Chip chip, int index) : base(chip)
    {
        _index = index;
        _done = new RpEvent(chip, _ => Done());
        _fssEnd = new RpEvent(chip, _ =>
        {
            _fss = false;
            Chip.Gpio.Refresh();
        });
        _rxTimeout = new RpEvent(chip, _ =>
        {
            if (_rx.Count == 0) return;
            _ris |= 2;
            Irq();
        });
    }

    public int Transfers { get; private set; }

    public override void Reset()
    {
        _tx.Clear();
        _rx.Clear();
        _done.Cancel();
        _fssEnd.Cancel();
        _rxTimeout.Cancel();
        (_cr0, _cr1, _cpsr, _imsc, _ris, _dmacr, _busy, _fss, _slaveHigh) = (0, 0, 0, 0, 0, 0, false, false, -1);
        // TXRIS es de nivel (cuatro o menos en la FIFO de envío): con la FIFO vacía está puesto desde el reinicio.
        Levels();
        Chip.Gpio.Refresh();
    }

    private bool Enabled => (_cr1 & 2) != 0;

    private bool Master => (_cr1 & 4) == 0;

    private int Bits => (int)(_cr0 & 0xF) + 1;

    private int Format => (int)(_cr0 >> 4 & 3);

    /// <summary>En modo esclavo y encendido.</summary>
    public bool SlaveOn => Enabled && !Master;

    public bool TxReady => _tx.Count < 8;

    public bool RxReady => _rx.Count > 0;

    // CSn: en Motorola, bajo mientras hay trama; en TI es el FSS (bajo en reposo, el pulso alto antes de cada trama); en Microwire, bajo
    // mientras dura. TX: el maestro siempre; el esclavo, salvo con SOD.
    public RpPinDrive PinDrive(int role) => role switch
    {
        1 => new RpPinDrive(Format == 1 ? _fss : !_busy, Enabled && Master),
        2 => new RpPinDrive((_cr0 & 0x40) != 0 && Format == 0, Enabled && Master),
        3 => new RpPinDrive(false, Enabled && (Master || (_cr1 & 8) == 0)),
        _ => default,
    };

    public override uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x000: return _cr0;
            case 0x004: return _cr1;
            case 0x008:
            {
                if (_rx.Count == 0) return 0;
                ushort v = _rx.Dequeue();
                Levels();
                return v;
            }
            case 0x00C:
                return (_tx.Count == 0 ? 1u : 0) | (_tx.Count < 8 ? 2u : 0) | (_rx.Count > 0 ? 4u : 0) | (_rx.Count >= 8 ? 8u : 0) | (_busy || _tx.Count > 0 ? 16u : 0);
            case 0x010: return _cpsr;
            case 0x014: return _imsc;
            case 0x018: return _ris;
            case 0x01C: return _ris & _imsc;
            case 0x024: return _dmacr;
            case 0xFE0: return 0x22;
            case 0xFE4: return 0x10;
            case 0xFE8: return 0x34;
            case 0xFF0: return 0x0D;
            case 0xFF4: return 0xF0;
            case 0xFF8: return 0x05;
            case 0xFFC: return 0xB1;
            default: return 0;
        }
    }

    public override uint Peek(uint offset) => offset == 8 ? (_rx.Count > 0 ? _rx.Peek() : 0u) : Read(offset);

    public override void Write(uint offset, uint value, uint mask)
    {
        switch (offset)
        {
            case 0x000:
                _cr0 = Merge(_cr0, value, mask) & 0xFFFF;
                Chip.Gpio.Refresh();
                break;
            case 0x004:
                _cr1 = Merge(_cr1, value, mask) & 0xF;
                Chip.Gpio.Refresh();
                Kick();
                break;
            case 0x008:
                if (_tx.Count < 8) _tx.Enqueue((ushort)(value & ((1u << Bits) - 1)));
                Levels();
                Kick();
                break;
            case 0x010: _cpsr = Merge(_cpsr, value, mask) & 0xFE; break;
            case 0x014: _imsc = Merge(_imsc, value, mask) & 0xF; Irq(); break;
            case 0x020: _ris = ClearOnOne(_ris, value & 3, mask) & 0xF; Irq(); break;
            case 0x024: _dmacr = Merge(_dmacr, value, mask) & 3; break;
        }
    }

    private ulong BitPs => RpClocks.Ps(Math.Max(2u, _cpsr) * (1 + (_cr0 >> 8 & 0xFF)), Math.Max(1, Chip.Clocks.PeriHz));

    // Microwire: la orden (8), el bit de vuelta y los DSS del esclavo; TI, un bit más del pulso de FSS.
    private ulong FramePs => BitPs * (ulong)(Format switch { 2 => 8 + 1 + Bits, 1 => Bits + 1, _ => Bits });

    private int RolePin(int role)
    {
        for (int pin = 0; pin < RpGpio.Pins; pin++)
            if (Chip.Gpio.Function(pin) == RpGpio.FuncSpi && (pin >> 3 & 1) == _index && (pin & 3) == role) return pin;
        return -1;
    }

    private void Kick()
    {
        if (_busy || _tx.Count == 0 || !Enabled || !Master) return;
        ushort word = _tx.Dequeue();
        _busy = true;
        int sck = RolePin(2), mosi = RolePin(3), miso = RolePin(0), cs = Format != 1 ? RolePin(1) : -1;
        // El CSn del propio SPI (si lo lleva) va en la llamada: el mundo lo da por bajo durante la trama (en Microwire también, §4.4.3.13;
        // en TI es el pulso de FSS, que no selecciona).
        uint Call(byte b) => Chip.Host.BusCall(Chip.NowNs, CosimRecords.CallSpi, (uint)(cs + 1) << 16, b | (uint)(sck + 1) << 8 | (uint)(mosi + 1) << 16 | (uint)(miso + 1) << 24);
        ushort Frame(ushort w) => Bits > 8
            ? (ushort)(((Call((byte)(w >> 8)) & 0xFF) << 8 | (Call((byte)w) & 0xFF)) & ((1 << Bits) - 1))
            : (ushort)(Call((byte)w) & 0xFF & ((1 << Bits) - 1));
        if (Format == 2)
        {
            // Microwire: la orden son los 8 bits de abajo; el esclavo contesta después, con el maestro callado.
            Call((byte)word);
            _reply = Frame(0);
        }
        else _reply = Frame(word);
        if (Format == 1)
        {
            _fss = true;
            Chip.Gpio.Refresh();
            _fssEnd.Arm(Chip.NowPs + BitPs);
        }
        Transfers++;
        Levels();
        _done.Arm(Chip.NowPs + FramePs);
    }

    private void Done()
    {
        _busy = false;
        if (_rx.Count < 8) _rx.Enqueue(_reply);
        else _ris |= 1;
        Levels();
        Kick();
    }

    private void Levels()
    {
        // El tiempo de espera de recepción se va al vaciarse la FIFO (el manejador de SPISlave lee hasta vaciarla).
        if (_rx.Count == 0) _ris &= ~2u;
        if (_rx.Count >= 4) _ris |= 4; else _ris &= ~4u;
        if (_tx.Count <= 4) _ris |= 8; else _ris &= ~8u;
        Irq();
        if ((_dmacr & 3) != 0) Chip.Dma.Poll();
    }

    private void Irq() => Chip.SetIrq(Rp2040Chip.IrqSpi0 + _index, (_ris & _imsc) != 0);

    // ── Esclavo ──

    public int CsGpio => SlaveOn ? RolePin(1) : -1;

    public int SckGpio => SlaveOn ? RolePin(2) : -1;

    public int RxGpio => SlaveOn ? RolePin(0) : -1;

    public int TxGpio => SlaveOn ? RolePin(3) : -1;

    /// <summary>Los CSn de este SPI en la matriz de pines (§2.19.2).</summary>
    public IReadOnlyList<int> CsCandidates => _index == 0 ? [1, 5, 17, 21] : [9, 13, 25, 29];

    /// <summary>
    /// Un byte del maestro: entra en la FIFO de recepción (llena, RORRIS) y sale el de la de envío (vacía, 0; con SOD la línea no la
    /// mueve y queda 0xFF). Con tramas de más de 8 bits, el primer byte es el alto y la palabra entra al llegar el segundo.
    /// </summary>
    public byte Exchange(byte fromMaster)
    {
        lock (Chip.Sync)
        {
            if (!SlaveOn) return 0xFF;
            ushort current = _tx.Count > 0 ? _tx.Peek() : (ushort)0;
            byte reply;
            if (Bits > 8 && _slaveHigh < 0)
            {
                _slaveHigh = fromMaster;
                reply = (byte)(current >> 8);
            }
            else
            {
                ushort word = (ushort)((Bits > 8 ? _slaveHigh << 8 | fromMaster : fromMaster) & ((1 << Bits) - 1));
                _slaveHigh = -1;
                reply = (byte)current;
                if (_tx.Count > 0) _tx.Dequeue();
                if (_rx.Count < 8) _rx.Enqueue(word);
                else _ris |= 1;
                Transfers++;
                _rxTimeout.Arm(Chip.NowPs + 32 * BitPs);
                Levels();
            }
            return (_cr1 & 8) != 0 ? (byte)0xFF : reply;
        }
    }
}
