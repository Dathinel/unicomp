// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cosim;
using Unicomp.Core.Radio;

namespace Unicomp.Core.Devices.BuiltIn;

/// <summary>
/// Transceptor nRF24L01+ (Nordic, product specification v1.0) en su módulo E01-ML01DP5 (Ebyte: amplificador de potencia y LNA, 20 dBm).
/// Habla SPI con el mapa de registros y las órdenes de la hoja (§8 y §9: R/W_REGISTER, R_RX_PAYLOAD, W_TX_PAYLOAD, FLUSH, REUSE_TX_PL,
/// R_RX_PL_WID, W_ACK_PAYLOAD, W_TX_PAYLOAD_NO_ACK, NOP; el primer byte de MISO es siempre STATUS), CE y CSN por sus pines y la línea
/// IRQ (activa en bajo, con las máscaras de CONFIG), y por radio con Enhanced ShockBurst (§7) sobre el concentrador del montaje:
/// canal, velocidad (250 kbps, 1 y 2 Mbps), direcciones de 3 a 5 bytes en seis tuberías, CRC, identificador de paquete de dos bits
/// para descartar duplicados, ACK automático por tubería, retransmisiones con su retardo (<c>SETUP_RETR</c>), cargas útiles en el ACK,
/// <c>OBSERVE_TX</c>, <c>RPD</c> (&gt; −64 dBm) y las FIFO de 3 niveles de cada lado. Tiempos de la hoja: 1,5 ms de apagado a espera,
/// 130 µs de espera a transmisión o recepción y el tiempo en el aire que sale de los bits del paquete (8 de preámbulo, la dirección,
/// 9 de control, la carga y el CRC) a la velocidad elegida.
/// <para>
/// Lo que no se modela (<c>shortcut</c>): el modo de portadora continua y la onda de prueba, el límite de 5 retransmisiones por
/// ráfaga de la hoja ni las colisiones entre transmisiones simultáneas en el mismo canal (cada trama llega o se pierde por separado), y los registros
/// solo se escriben en cualquier modo (la hoja pide apagado o espera para los de configuración).
/// </para>
/// </summary>
public sealed class Nrf24 : IDeviceModel, IRadioDevice
{
    private enum Ev { TxStart, TxEnd, AckTimeout, Rx }

    // Registros (§9).
    private const int Config = 0x00, EnAa = 0x01, EnRxAddr = 0x02, SetupAw = 0x03, SetupRetr = 0x04, RfCh = 0x05, RfSetup = 0x06, Status = 0x07,
        ObserveTx = 0x08, Rpd = 0x09, RxAddrP0 = 0x0A, TxAddr = 0x10, RxPwP0 = 0x11, FifoStatus = 0x17, Dynpd = 0x1C, Feature = 0x1D;

    private const double PowerDownToStandby = 1.5e-3, StandbyToActive = 130e-6;
    private const int RxDr = 0x40, TxDs = 0x20, MaxRt = 0x10;
    private const double RpdThresholdDbm = -64;

    private static readonly double[] ChipPower = [-18, -12, -6, 0];

    private readonly byte[] _reg = new byte[0x20];
    private readonly byte[][] _addr = [[0xE7, 0xE7, 0xE7, 0xE7, 0xE7], [0xC2, 0xC2, 0xC2, 0xC2, 0xC2], [0xC3], [0xC4], [0xC5], [0xC6]];
    private byte[] _txAddr = [0xE7, 0xE7, 0xE7, 0xE7, 0xE7];
    private readonly List<(byte[] Data, bool NoAck)> _txFifo = [];
    private readonly List<(int Pipe, byte[] Data)> _rxFifo = [];
    private readonly List<(int Pipe, byte[] Data)> _ackPayloads = [];
    private readonly PriorityQueue<(Ev Kind, int Gen, RadioDelivery Delivery), (double At, long Seq)> _events = new();
    private readonly int[] _lastPid = [-1, -1, -1, -1, -1, -1];
    private readonly byte[]?[] _lastData = new byte[6][];
    private readonly (int Pid, byte[] Data)?[] _ackSent = new (int, byte[])?[6];
    private readonly List<byte> _write = [];
    private IDeviceHost? _host;
    private double _now, _readyAt, _listenFrom = double.PositiveInfinity, _armed = double.PositiveInfinity;
    private long _seq;
    private int _gen, _pid, _attempts, _readBytes;
    private bool _ce, _first = true, _txBusy, _awaitAck, _irqLow, _reuse, _csHigh = true;
    private byte _cmd;
    private int _cmdIndex;

    public Nrf24()
    {
        Info = new DeviceInfo("nrf24-e01", "nRF24L01+ (E01-ML01DP5)", 1, DeviceLevel.CSharp,
            [new("VCC", DevicePinRole.Power), new("GND", DevicePinRole.Ground), new("CE", DevicePinRole.Input), new("CSN", DevicePinRole.SpiCs),
             new("SCK", DevicePinRole.SpiSck), new("MOSI", DevicePinRole.SpiMosi), new("MISO", DevicePinRole.SpiMiso), new("IRQ", DevicePinRole.Output)])
        {
            Supply = new DeviceSupply(1.9, 3.6),
            Source = "Nordic nRF24L01+ Product Specification v1.0: §6 (modos y tiempos), §7 (Enhanced ShockBurst), §8 (SPI y órdenes), §9 (registros); Ebyte E01-ML01DP5 (PA y LNA, 20 dBm)",
        };
        Reset();
    }

    public DeviceInfo Info { get; }

    public RadioTech Tech => RadioTech.Nrf24;

    /// <summary>Potencia mínima que oye con la velocidad elegida: 250 kbps −96 dBm, 1 Mbps −87, 2 Mbps −84 (el chip de la hoja más el LNA del módulo; <em>inferido</em> de los −94, −85 y −82 del chip).</summary>
    public double SensitivityDbm => Rate switch { RateCode.Kbps250 => -96, RateCode.Mbps1 => -87, _ => -84 };

    /// <summary>Instante (s) hasta el que el modelo ha procesado sus eventos.</summary>
    public double Now => _now;

    private enum RateCode { Mbps1 = 0, Mbps2 = 1, Kbps250 = 2 }

    private RateCode Rate => (_reg[RfSetup] & 0x20) != 0 ? RateCode.Kbps250 : (_reg[RfSetup] & 0x08) != 0 ? RateCode.Mbps2 : RateCode.Mbps1;

    private double BitsPerSecond => Rate switch { RateCode.Kbps250 => 250e3, RateCode.Mbps2 => 2e6, _ => 1e6 };

    private bool PowerUp => (_reg[Config] & 0x02) != 0;

    private bool PrimRx => (_reg[Config] & 0x01) != 0;

    private int AddressWidth => Math.Clamp(_reg[SetupAw] & 3, 1, 3) + 2;

    private void Reset()
    {
        Array.Clear(_reg);
        _reg[Config] = 0x08; _reg[EnAa] = 0x3F; _reg[EnRxAddr] = 0x03; _reg[SetupAw] = 0x03; _reg[SetupRetr] = 0x03; _reg[RfCh] = 0x02;
        _reg[RfSetup] = 0x0E; _reg[Status] = 0x0E;
    }

    public void Attach(IDeviceHost host)
    {
        _host = host;
        host.SetPin("IRQ", true);
    }

    // -- Pines ---------------------------------------------------------------------------------------------------------------------

    public void OnPin(PinEvent e)
    {
        Sync(e.Time);
        if (e.Pin == "CSN")
        {
            if (e.Level) EndTransaction();
            else { _first = true; _csHigh = false; }
            return;
        }
        if (e.Pin != "CE" || e.Level == _ce) return;
        _ce = e.Level;
        if (_ce)
        {
            if (PowerUp && PrimRx) StartListening();
            else TryStartTx();
        }
        else _listenFrom = double.PositiveInfinity;
        Arm();
    }

    private void StartListening()
    {
        _listenFrom = Math.Max(_now, _readyAt) + StandbyToActive;
        _reg[Rpd] = 0;
    }

    private bool Listening => PowerUp && PrimRx && _ce && _now >= _listenFrom;

    // -- SPI -----------------------------------------------------------------------------------------------------------------------

    public byte OnSpi(byte mosi, double time)
    {
        Sync(time);
        if (_first)
        {
            _first = false;
            _csHigh = false;
            byte status = StatusByte();
            _cmd = mosi;
            _cmdIndex = 0;
            _readBytes = 0;
            _write.Clear();
            Command(mosi);
            return status;
        }
        return DataByte(mosi);
    }

    private void Command(byte cmd)
    {
        switch (cmd)
        {
            case 0xE1: FlushTx(); break;
            case 0xE2: _rxFifo.Clear(); UpdateIrq(); break;
            case 0xE3: _reuse = true; break;
        }
    }

    private byte DataByte(byte mosi)
    {
        int i = _cmdIndex++;
        if ((_cmd & 0xE0) == 0x00) return ReadRegister(_cmd & 0x1F, i);
        if ((_cmd & 0xE0) == 0x20) { WriteRegister(_cmd & 0x1F, i, mosi); return 0; }
        switch (_cmd)
        {
            case 0x61:
                _readBytes++;
                return _rxFifo.Count > 0 && i < _rxFifo[0].Data.Length ? _rxFifo[0].Data[i] : (byte)0;
            case 0x60: return _rxFifo.Count > 0 ? (byte)_rxFifo[0].Data.Length : (byte)0;
            case 0xA0 or 0xB0 or >= 0xA8 and <= 0xAD:
                if (_write.Count < 32) _write.Add(mosi);
                return 0;
            default: return 0;
        }
    }

    /// <summary>CSN sube: se cierra la orden. Las cargas útiles entran en su FIFO y la que se leyó sale de la FIFO de recepción.</summary>
    private void EndTransaction()
    {
        if (_csHigh && _first) return;
        _first = true;
        _csHigh = true;
        if (_cmd == 0x61 && _readBytes > 0 && _rxFifo.Count > 0) { _rxFifo.RemoveAt(0); UpdateIrq(); }
        else if ((_cmd is 0xA0 or 0xB0) && _write.Count > 0 && _txFifo.Count < 3)
        {
            _txFifo.Add(([.. _write], _cmd == 0xB0));
            TryStartTx();
        }
        else if (_cmd >= 0xA8 && _cmd <= 0xAD && _write.Count > 0 && (_reg[Feature] & 0x02) != 0 && _ackPayloads.Count < 3)
            _ackPayloads.Add((_cmd & 7, [.. _write]));
        _cmd = 0xFF;
        _write.Clear();
        Arm();
    }

    private void FlushTx()
    {
        _txFifo.Clear();
        _reuse = false;
        if (_txBusy) { _gen++; _txBusy = _awaitAck = false; }
    }

    private byte StatusByte()
    {
        int pipe = _rxFifo.Count > 0 ? _rxFifo[0].Pipe : 7;
        return (byte)((_reg[Status] & 0x70) | pipe << 1 | (_txFifo.Count >= 3 ? 1 : 0));
    }

    private byte ReadRegister(int reg, int i)
    {
        switch (reg)
        {
            case Status: return StatusByte();
            case FifoStatus:
                return (byte)((_rxFifo.Count == 0 ? 1 : 0) | (_rxFifo.Count >= 3 ? 2 : 0) | (_txFifo.Count == 0 ? 0x10 : 0) | (_txFifo.Count >= 3 ? 0x20 : 0) | (_reuse ? 0x40 : 0));
            case >= RxAddrP0 and <= RxAddrP0 + 5:
                var a = _addr[reg - RxAddrP0];
                return i < a.Length ? a[i] : (byte)0;
            case TxAddr: return i < _txAddr.Length ? _txAddr[i] : (byte)0;
            case < 0x20: return reg is Config or EnAa or EnRxAddr or SetupAw or SetupRetr or RfCh or RfSetup or ObserveTx or Rpd or Dynpd or Feature or (>= RxPwP0 and < FifoStatus)
                    ? _reg[reg] : (byte)0;
            default: return 0;
        }
    }

    private void WriteRegister(int reg, int i, byte value)
    {
        switch (reg)
        {
            case Config:
                bool wasUp = PowerUp, wasRx = PrimRx;
                _reg[Config] = (byte)(value & 0x7F);
                if (!wasUp && PowerUp) _readyAt = _now + PowerDownToStandby;
                if (wasUp && !PowerUp) { _gen++; _txBusy = _awaitAck = false; _listenFrom = double.PositiveInfinity; }
                if (PowerUp && PrimRx && !wasRx && _ce) StartListening();
                if (!PrimRx) _listenFrom = double.PositiveInfinity;
                UpdateIrq();
                TryStartTx();
                break;
            case Status:
                if (i != 0) break;
                _reg[Status] = (byte)(_reg[Status] & ~(value & 0x70));
                UpdateIrq();
                TryStartTx();
                break;
            case SetupAw: if ((value & 3) != 0) _reg[SetupAw] = (byte)(value & 3); break;
            case RfCh: _reg[RfCh] = (byte)(value & 0x7F); _reg[ObserveTx] &= 0x0F; break;
            case RfSetup: _reg[RfSetup] = (byte)(value & 0x3F); break;
            case EnAa or EnRxAddr: _reg[reg] = (byte)(value & 0x3F); break;
            case SetupRetr: _reg[SetupRetr] = value; break;
            case Dynpd: _reg[Dynpd] = (byte)(value & 0x3F); break;
            case Feature: _reg[Feature] = (byte)(value & 0x07); break;
            case >= RxAddrP0 and <= RxAddrP0 + 5:
                var a = _addr[reg - RxAddrP0];
                if (i < a.Length) a[i] = value;
                break;
            case TxAddr:
                if (i < _txAddr.Length) _txAddr[i] = value;
                break;
            case >= RxPwP0 and < FifoStatus: _reg[reg] = (byte)(value & 0x3F); break;
        }
    }

    // -- Tiempo y eventos ----------------------------------------------------------------------------------------------------------

    private void Enqueue(Ev kind, double at, RadioDelivery delivery = default) =>
        _events.Enqueue((kind, _gen, delivery), (Math.Max(at, _now), _seq++));

    /// <summary>Procesa lo agendado hasta <paramref name="time"/>; el reloj del modelo nunca retrocede.</summary>
    private void Sync(double time)
    {
        while (_events.TryPeek(out var ev, out var p) && p.At <= time)
        {
            _events.Dequeue();
            _now = Math.Max(_now, p.At);
            if (ev.Gen == _gen || ev.Kind == Ev.Rx) Handle(ev.Kind, ev.Delivery);
        }
        _now = Math.Max(_now, time);
    }

    public void OnTimer(int tag, double time)
    {
        _armed = double.PositiveInfinity;
        Sync(time);
        Arm();
    }

    /// <summary>Un aviso al banco para la hora del próximo evento: lo que pasa sin que nadie llame (el final de una trama, un ACK que no llega).</summary>
    private void Arm()
    {
        if (!_events.TryPeek(out _, out var p) || p.At >= _armed && _armed > _now) return;
        _armed = p.At;
        _host!.Schedule(p.At, 0);
    }

    private void Handle(Ev kind, RadioDelivery delivery)
    {
        switch (kind)
        {
            case Ev.TxStart: StartPacket(); break;
            case Ev.TxEnd: EndPacket(); break;
            case Ev.AckTimeout: AckTimeout(); break;
            case Ev.Rx: Receive(delivery); break;
        }
    }

    // -- Transmisión ---------------------------------------------------------------------------------------------------------------

    private void TryStartTx()
    {
        if (!PowerUp || PrimRx || !_ce || _txBusy || _txFifo.Count == 0 || (_reg[Status] & MaxRt) != 0) return;
        _txBusy = true;
        _attempts = 0;
        _pid = (_pid + 1) & 3;
        _reg[ObserveTx] &= 0xF0;
        Enqueue(Ev.TxStart, Math.Max(_now, _readyAt) + StandbyToActive);
    }

    private double Airtime(int payloadBytes)
    {
        int crcBytes = (_reg[EnAa] & 0x3F) != 0 || (_reg[Config] & 0x08) != 0 ? ((_reg[Config] & 0x04) != 0 ? 2 : 1) : 0;
        return (8 + 8 * AddressWidth + 9 + 8 * payloadBytes + 8 * crcBytes) / BitsPerSecond;
    }

    /// <summary>Formato del paquete en el aire para el concentrador: [flags: PID (2 bits), sin ACK, es ACK, velocidad], ancho de dirección, longitud, dirección, carga.</summary>
    private static byte[] Pack(int pid, bool noAck, bool ack, RateCode rate, byte[] addr, byte[] payload)
    {
        var data = new byte[3 + addr.Length + payload.Length];
        data[0] = (byte)(pid & 3 | (noAck ? 4 : 0) | (ack ? 8 : 0) | (int)rate << 4);
        data[1] = (byte)addr.Length;
        data[2] = (byte)payload.Length;
        addr.CopyTo(data, 3);
        payload.CopyTo(data, 3 + addr.Length);
        return data;
    }

    private void StartPacket()
    {
        if (_txFifo.Count == 0) { _txBusy = false; return; }
        var (payload, noAck) = _txFifo[0];
        double airtime = Airtime(payload.Length);
        double power = ChipPower[(_reg[RfSetup] >> 1) & 3] + _host!.Param("paGainDb", 20);
        _host.Radio!.Transmit(_host.Component, RadioTech.Nrf24, _reg[RfCh], Pack(_pid, noAck, false, Rate, _txAddr[..AddressWidth], payload), _now, airtime, power);
        Enqueue(Ev.TxEnd, _now + airtime);
    }

    private void EndPacket()
    {
        if (_txFifo.Count == 0) { _txBusy = false; return; }
        bool wantsAck = !_txFifo[0].NoAck && (_reg[EnAa] & 1) != 0;
        if (!wantsAck) { Complete(null); return; }
        _awaitAck = true;
        int ard = ((_reg[SetupRetr] >> 4) & 0xF) + 1;
        Enqueue(Ev.AckTimeout, _now + ard * 250e-6);
    }

    private void AckTimeout()
    {
        if (!_awaitAck) return;
        _awaitAck = false;
        int arc = _reg[SetupRetr] & 0xF;
        if (_attempts >= arc)
        {
            _reg[Status] |= MaxRt;
            int plos = Math.Min(15, (_reg[ObserveTx] >> 4) + 1);
            _reg[ObserveTx] = (byte)(plos << 4 | _reg[ObserveTx] & 0x0F);
            _txBusy = false;
            UpdateIrq();
            return;
        }
        _attempts++;
        _reg[ObserveTx] = (byte)(_reg[ObserveTx] & 0xF0 | _attempts);
        Enqueue(Ev.TxStart, _now + StandbyToActive);
    }

    /// <summary>La trama salió (sin ACK) o llegó su ACK: TX_DS, sale de la FIFO y, con CE alto, la siguiente.</summary>
    private void Complete(byte[]? ackPayload)
    {
        _awaitAck = false;
        _txBusy = false;
        if (_reuse) { /* REUSE_TX_PL: la misma carga se manda otra vez mientras CE siga alto */ }
        else if (_txFifo.Count > 0) _txFifo.RemoveAt(0);
        _reg[Status] |= TxDs;
        if (ackPayload is { Length: > 0 } && _rxFifo.Count < 3)
        {
            _rxFifo.Add((0, ackPayload));
            _reg[Status] |= RxDr;
        }
        UpdateIrq();
        TryStartTx();
    }

    // -- Recepción -----------------------------------------------------------------------------------------------------------------

    public bool Wants(RadioPacket packet)
    {
        if (packet.Tech != RadioTech.Nrf24 || !PowerUp || packet.Channel != _reg[RfCh] || packet.Data.Length < 3) return false;
        bool ack = (packet.Data[0] & 8) != 0;
        return ack ? _awaitAck : PrimRx && _ce;
    }

    public void OnRadio(in RadioDelivery delivery)
    {
        var d = delivery;
        Enqueue(Ev.Rx, d.Time, d);
        Sync(d.Time);
        Arm();
    }

    private void Receive(RadioDelivery d)
    {
        var data = d.Packet.Data;
        int flags = data[0], aw = data[1], len = data[2];
        if (3 + aw + len > data.Length || !PowerUp || d.Packet.Channel != _reg[RfCh] || (RateCode)((flags >> 4) & 3) != Rate) return;
        var addr = data.AsSpan(3, aw);
        var payload = data[(3 + aw)..];
        if ((flags & 8) != 0)
        {
            // Un ACK: solo lo oye quien lo espera, en la dirección de su tubería 0.
            if (_awaitAck && addr.SequenceEqual(_addr[0].AsSpan(0, Math.Min(aw, _addr[0].Length))) && aw == AddressWidth)
            {
                _gen++;
                Complete(payload);
            }
            return;
        }
        if (!Listening || aw != AddressWidth) return;
        int pipe = MatchPipe(addr);
        if (pipe < 0) return;
        bool dynamic = (_reg[Feature] & 0x04) != 0 && ((_reg[Dynpd] >> pipe) & 1) != 0;
        if (!dynamic && len != _reg[RxPwP0 + pipe]) return;
        bool duplicate = _lastPid[pipe] == (flags & 3) && _lastData[pipe] is { } last && last.AsSpan().SequenceEqual(payload);
        if (!duplicate)
        {
            if (_rxFifo.Count >= 3) return;
            _lastPid[pipe] = flags & 3;
            _lastData[pipe] = payload;
            _rxFifo.Add((pipe, payload));
            _reg[Status] |= RxDr;
            _reg[Rpd] = (byte)(d.RssiDbm > RpdThresholdDbm ? 1 : 0);
            UpdateIrq();
        }
        if ((flags & 4) != 0 || ((_reg[EnAa] >> pipe) & 1) == 0) return;
        // §7.6.3: la carga del ACK se retiene hasta un paquete con PID nuevo: si el ACK se perdió y llega la retransmisión (mismo PID), se manda la misma.
        byte[] ackPayload = [];
        if (duplicate && _ackSent[pipe] is { } sent && sent.Pid == (flags & 3)) ackPayload = sent.Data;
        else
        {
            int k = _ackPayloads.FindIndex(a => a.Pipe == pipe);
            if (k >= 0) { ackPayload = _ackPayloads[k].Data; _ackPayloads.RemoveAt(k); }
            _ackSent[pipe] = (flags & 3, ackPayload);
        }
        double airtime = Airtime(ackPayload.Length);
        double power = ChipPower[(_reg[RfSetup] >> 1) & 3] + _host!.Param("paGainDb", 20);
        _host.Radio!.Transmit(_host.Component, RadioTech.Nrf24, _reg[RfCh], Pack(flags & 3, false, true, Rate, addr.ToArray(), ackPayload), _now + StandbyToActive, airtime, power);
    }

    /// <summary>La tubería cuya dirección es <paramref name="addr"/>: la 0 y la 1 completas; de la 2 a la 5, el byte bajo propio y el resto de la tubería 1.</summary>
    private int MatchPipe(ReadOnlySpan<byte> addr)
    {
        for (int p = 0; p < 6; p++)
        {
            if (((_reg[EnRxAddr] >> p) & 1) == 0) continue;
            if (p < 2)
            {
                if (addr.SequenceEqual(_addr[p].AsSpan(0, addr.Length))) return p;
                continue;
            }
            if (addr[0] == _addr[p][0] && addr[1..].SequenceEqual(_addr[1].AsSpan(1, addr.Length - 1))) return p;
        }
        return -1;
    }

    private void UpdateIrq()
    {
        int flags = _reg[Status] & 0x70, mask = _reg[Config] & 0x70;
        bool low = (flags & ~mask) != 0;
        if (low == _irqLow) return;
        _irqLow = low;
        _host?.SetPin("IRQ", !low);
    }

    // -- Inspección ----------------------------------------------------------------------------------------------------------------

    public IReadOnlyList<RegisterView> Registers
    {
        get
        {
            RegisterView Row(int a, string n, ulong v, params RegisterField[] f) => new(a, n, 1, "R/W", v, f);
            return
            [
                Row(Config, "CONFIG", _reg[Config], new("MASK_RX_DR", 6, 6), new("MASK_TX_DS", 5, 5), new("MASK_MAX_RT", 4, 4), new("EN_CRC", 3, 3), new("CRCO", 2, 2), new("PWR_UP", 1, 1), new("PRIM_RX", 0, 0)),
                Row(EnAa, "EN_AA", _reg[EnAa]), Row(EnRxAddr, "EN_RXADDR", _reg[EnRxAddr]), Row(SetupAw, "SETUP_AW", _reg[SetupAw]),
                Row(SetupRetr, "SETUP_RETR", _reg[SetupRetr], new("ARD", 7, 4), new("ARC", 3, 0)), Row(RfCh, "RF_CH", _reg[RfCh]),
                Row(RfSetup, "RF_SETUP", _reg[RfSetup], new("RF_DR_LOW", 5, 5), new("RF_DR_HIGH", 3, 3), new("RF_PWR", 2, 1)),
                Row(Status, "STATUS", StatusByte(), new("RX_DR", 6, 6), new("TX_DS", 5, 5), new("MAX_RT", 4, 4), new("RX_P_NO", 3, 1), new("TX_FULL", 0, 0)),
                Row(ObserveTx, "OBSERVE_TX", _reg[ObserveTx], new("PLOS_CNT", 7, 4), new("ARC_CNT", 3, 0)), Row(Rpd, "RPD", _reg[Rpd]),
                Row(RxPwP0, "RX_PW_P0", _reg[RxPwP0]), Row(Dynpd, "DYNPD", _reg[Dynpd]), Row(Feature, "FEATURE", _reg[Feature]),
            ];
        }
    }
}
