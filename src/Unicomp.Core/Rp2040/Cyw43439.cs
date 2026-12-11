// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers.Binary;
using System.Text;

namespace Unicomp.Core.Rp2040;

/// <summary>
/// El CYW43439 de la Pico W visto desde los pines del RP2040: WL_REG_ON en GP23, el DATA bidireccional del gSPI (y su interrupción con
/// CS alto) en GP24, CS en GP25 y CLK en GP29. Sin hoja del chip, el oráculo es el cyw43-driver: lo que espera leer es lo que contesta.
/// El bus lee DATA en cada subida de CLK y, en una lectura, pone cada bit de la respuesta en la subida (el PIO del driver muestrea antes
/// de la bajada); arranca en palabras de 16 bits (medias palabras con su byte alto primero) y pasa a 32 bits al escribir
/// SPI_BUS_CONTROL. Atiende la función 0 (registros del bus, el patrón 0xFEEDBEAD), la 1 (los registros del SDIO, el reloj ALP/HT, el
/// KSO y el backplane con su ventana: reset de los núcleos, la RAM en la que se descarga el firmware, que se cuenta y se descarta) y la
/// 2 (SDPCM: ioctls e iovars con su respuesta, créditos y eventos asíncronos). WL_GPIO0 (iovar «gpioout») es el LED de la placa. El
/// Wi-Fi es un aire sin redes: un escaneo acaba sin resultados y unirse a una red da «no hay red».
/// </summary>
public sealed class Cyw43439
{
    public const int PinRegOn = 23, PinData = 24, PinCs = 25, PinClk = 29;

    private const int WlcSetSsid = 26, WlcGetVar = 262, WlcSetVar = 263;
    private const int EvSetSsid = 0, EvEscanResult = 69, StatusNoNetworks = 3;
    private const uint ArmWrapper = 0x18003000 + 0x100000, RamWrapper = 0x18004000 + 0x100000, RamSize = 512 * 1024;

    // La MAC de la OTP (con el OUI de Raspberry Pi): el driver la lee con «cur_etheraddr».
    private static readonly byte[] OtpMac = [0x28, 0xCD, 0xC1, 0x43, 0x43, 0x9A];

    // shortcut: no hay escaneo de verdad y el aire vacío contesta tras un tiempo fijo, no el de recorrer los canales; cambiarlo si un
    // programa necesita el tiempo real de un escaneo o de un intento de conexión.
    private const ulong AirPs = 300_000_000_000;

    private readonly Rp2040Chip _chip;
    private readonly byte[] _f0 = new byte[0x20], _f1 = new byte[0x20];
    private readonly byte[] _in = new byte[4 + 2048];
    private readonly Queue<byte[]> _rx = new();
    private readonly Dictionary<string, byte[]> _iovars = new(StringComparer.Ordinal);
    private readonly Dictionary<uint, byte[]> _ioctls = [];
    private bool _on, _selected, _clk, _armReset, _ramReset, _reading;
    private byte _armIoctrl, _ramIoctrl, _bits, _hostSeq, _rxSeq;
    private int _count, _expected, _outBit, _power;
    private uint _command, _gpio;
    private byte[] _out = [];
    private byte[] _mac = [.. OtpMac];

    public Cyw43439(Rp2040Chip chip)
    {
        _chip = chip;
        chip.Gpio.Internal |= 1u << PinRegOn | 1u << PinData | 1u << PinCs | 1u << PinClk;
        chip.Gpio.PadChanged += PadChanged;
    }

    /// <summary>El nivel de salida de WL_GPIO<paramref name="n"/> (el 0 lleva el LED de la placa).</summary>
    public bool Gpio(int n) => (uint)n < 32 && (_gpio >> n & 1) != 0;

    /// <summary>Cambió la salida de un WL_GPIO (número, nivel), en el instante del chip.</summary>
    public event Action<int, bool>? GpioChanged;

    /// <summary>Bytes de firmware y NVRAM que el driver escribió en la RAM del chip por el backplane.</summary>
    public long DownloadedBytes { get; private set; }

    private bool Word32 => (_f0[0] & 1) != 0;

    /// <summary>El núcleo ARM del WLAN fuera de reset, con reloj y sin parar: el firmware corre (HT y F2 listos).</summary>
    private bool Running => !_armReset && (_armIoctrl & 0x21) == 0x01;

    private ushort IntStatus => (ushort)(_f0[4] | _f0[5] << 8 | (_rx.Count > 0 ? 0x20 : 0));

    /// <summary>La línea de interrupción (DATA con CS alto): F2_PACKET_AVAILABLE u otra habilitada, con la polaridad del bus.</summary>
    private bool Irq => _on && (_f0[0] & 0x20) != 0 && (IntStatus & (_f0[6] | _f0[7] << 8)) != 0;

    private void PadChanged(int pin, bool oe, bool level)
    {
        switch (pin)
        {
            case PinRegOn:
                if ((oe && level) != _on) Power(oe && level);
                break;
            case PinCs:
                bool selected = _on && oe && !level;
                if (selected == _selected) break;
                _selected = selected;
                if (selected) (_count, _bits, _reading, _expected) = (0, 0, false, 4);
                else _chip.Gpio.Input(PinData, Irq);
                break;
            case PinClk:
                bool clk = oe && level;
                if (clk && !_clk && _selected) Rise();
                _clk = clk;
                break;
        }
    }

    private void Power(bool on)
    {
        _on = on;
        _power++;
        _selected = _reading = false;
        Array.Clear(_f0);
        Array.Clear(_f1);
        (_armReset, _ramReset, _armIoctrl, _ramIoctrl, _hostSeq, _rxSeq) = (true, true, 0, 0, 0, 0);
        _rx.Clear();
        _iovars.Clear();
        _ioctls.Clear();
        _mac = [.. OtpMac];
        SetGpio(uint.MaxValue, 0);
        _chip.Gpio.Input(PinData, false);
    }

    // ── El bus gSPI ─────────────────────────────────────────────────────────────────────────────────────────────────────

    private void Rise()
    {
        if (_reading)
        {
            int i = _outBit++;
            _chip.Gpio.Input(PinData, i < _out.Length * 8 && (_out[i >> 3] >> (7 - (i & 7)) & 1) != 0);
            return;
        }
        if (_count >= _expected) return;
        _in[_count] = (byte)(_in[_count] << 1 | (int)(_chip.Gpio.PadOut >> PinData & 1));
        if (++_bits < 8) return;
        _bits = 0;
        if (++_count == 4) Command();
        else if (_count == _expected) Written();
    }

    /// <summary>La palabra del cable: en 32 bits, los 4 bytes en little endian; en 16, dos medias palabras con su byte alto primero.</summary>
    private void Swap16(Span<byte> bytes)
    {
        if (Word32) return;
        for (int i = 0; i + 1 < bytes.Length; i += 2) (bytes[i], bytes[i + 1]) = (bytes[i + 1], bytes[i]);
    }

    private void Command()
    {
        Swap16(_in.AsSpan(0, 4));
        _command = BinaryPrimitives.ReadUInt32LittleEndian(_in);
        int fn = (int)(_command >> 28 & 3), address = (int)(_command >> 11 & 0x1FFFF), length = (int)(_command & 0x7FF);
        if (length == 0) length = 2048;
        if ((_command >> 31) != 0)
        {
            _expected = 4 + ((length + 3) & ~3);
            return;
        }
        // F1 contesta tras los bytes de espera de SPI_RESP_DELAY_F1 (el relleno que lee el driver).
        int delay = fn == 1 ? _f0[0x1D] : 0;
        var data = new byte[(length + 3) & ~3];
        if (fn == 2)
        {
            if (_rx.TryDequeue(out var packet))
            {
                // El crédito va con lo último que mandó el anfitrión: siempre unos paquetes por delante de su secuencia.
                packet[4] = _rxSeq++;
                packet[9] = (byte)(_hostSeq + 8);
                packet.AsSpan(0, Math.Min(packet.Length, data.Length)).CopyTo(data);
            }
        }
        else for (int i = 0; i < length; i++) data[i] = Read(fn, address + i);
        Swap16(data);
        _out = new byte[delay + data.Length];
        data.CopyTo(_out, delay);
        (_outBit, _reading) = (0, true);
    }

    private void Written()
    {
        var data = _in.AsSpan(4, _expected - 4);
        Swap16(data);
        int fn = (int)(_command >> 28 & 3), address = (int)(_command >> 11 & 0x1FFFF), length = Math.Min((int)(_command & 0x7FF), data.Length);
        if (length == 0) length = data.Length;
        if (fn == 2) Sdpcm(data[..length]);
        else if (fn == 1 && address < 0x10000 && Backplane(address) < RamSize) DownloadedBytes += length;
        else for (int i = 0; i < length; i++) Write(fn, address + i, data[i]);
    }

    private uint Backplane(int address) => ((uint)(_f1[0xA] << 8 | _f1[0xB] << 16 | _f1[0xC] << 24) & ~0x7FFFu) | (uint)(address & 0x7FFF);

    private byte Read(int fn, int a)
    {
        if (fn == 0)
        {
            uint status = (Running ? 0x20u : 0) | (_rx.TryPeek(out var p) ? 0x100u | (uint)(p.Length & 0x7FF) << 9 : 0);
            return a switch
            {
                4 => (byte)IntStatus,
                5 => (byte)(IntStatus >> 8),
                >= 8 and <= 11 => (byte)(status >> (8 * (a - 8))),
                // SPI_FUNCTION1_INFO y F2: habilitada y lista.
                0xC => 3,
                0xE => (byte)(Running ? 3 : 1),
                >= 0x14 and <= 0x17 => (byte)(0xFEEDBEAD >> (8 * (a - 0x14))),
                < 0x20 => _f0[a],
                _ => 0,
            };
        }
        if (a >= 0x10000)
        {
            return a switch
            {
                // SDIO_CHIP_CLOCK_CSR: ALP siempre disponible; HT cuando corre el firmware.
                0x1000E => (byte)((_f1[0xE] & 0x3F) | 0x40 | (Running ? 0x80 : 0)),
                // SDIO_SLEEP_CSR: con KSO el dispositivo está encendido (DEVICE_ON).
                0x1001F => (byte)(_f1[0x1F] | (_f1[0x1F] & 1) << 1),
                < 0x10020 => _f1[a - 0x10000],
                _ => 0,
            };
        }
        return Backplane(a) switch
        {
            ArmWrapper + 0x800 => (byte)(_armReset ? 1 : 0),
            RamWrapper + 0x800 => (byte)(_ramReset ? 1 : 0),
            ArmWrapper + 0x408 => _armIoctrl,
            RamWrapper + 0x408 => _ramIoctrl,
            _ => 0,
        };
    }

    private void Write(int fn, int a, byte v)
    {
        if (fn == 0)
        {
            // SPI_INTERRUPT_REGISTER: los bits se borran escribiendo un 1.
            if (a is 4 or 5) _f0[a] &= (byte)~v;
            else if (a < 0x20 && a is not (>= 8 and <= 0x17)) _f0[a] = v;
            return;
        }
        if (fn != 1) return;
        if (a >= 0x10000)
        {
            if (a == 0x1000D && (v & 1) != 0) _rx.TryDequeue(out _);
            else if (a < 0x10020) _f1[a - 0x10000] = v;
            return;
        }
        switch (Backplane(a))
        {
            case ArmWrapper + 0x800: _armReset = (v & 1) != 0; break;
            case RamWrapper + 0x800: _ramReset = (v & 1) != 0; break;
            case ArmWrapper + 0x408: _armIoctrl = v; break;
            case RamWrapper + 0x408: _ramIoctrl = v; break;
        }
    }

    // ── SDPCM: ioctls, iovars y eventos ────────────────────────────────────────────────────────────────────────────────

    private void Sdpcm(ReadOnlySpan<byte> d)
    {
        if (d.Length < 12) return;
        int size = BinaryPrimitives.ReadUInt16LittleEndian(d), header = d[7];
        if ((size ^ BinaryPrimitives.ReadUInt16LittleEndian(d[2..])) != 0xFFFF || size > d.Length) return;
        _hostSeq = d[4];
        // Solo el canal de control: los datos (Ethernet) no tienen red a la que ir.
        if ((d[5] & 0xF) != 0 || size < header + 16) return;
        var ioctl = d[header..size];
        uint cmd = BinaryPrimitives.ReadUInt32LittleEndian(ioctl), flags = BinaryPrimitives.ReadUInt32LittleEndian(ioctl[8..]);
        int length = (int)(BinaryPrimitives.ReadUInt32LittleEndian(ioctl[4..]) & 0xFFFF);
        var payload = ioctl[16..];
        if (payload.Length > length) payload = payload[..length];
        var reply = Ioctl(cmd, (flags & 2) != 0, payload, length);
        var packet = new byte[12 + 16 + reply.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(12), cmd);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(16), (uint)length);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(20), flags);
        reply.CopyTo(packet, 28);
        Queue(packet, 0, 12);
    }

    /// <summary>La respuesta (de la longitud pedida) a un ioctl: lo leído en un GET, lo mismo que llegó en un SET.</summary>
    private byte[] Ioctl(uint cmd, bool set, ReadOnlySpan<byte> payload, int length)
    {
        var reply = new byte[length];
        if (set) payload.CopyTo(reply);
        if (cmd is WlcGetVar or WlcSetVar)
        {
            int end = payload.IndexOf((byte)0);
            if (end < 0) return reply;
            string name = Encoding.ASCII.GetString(payload[..end]);
            if (cmd == WlcSetVar) SetVar(name, payload[(end + 1)..]);
            else
            {
                var value = GetVar(name);
                value.AsSpan(0, Math.Min(length, value.Length)).CopyTo(reply);
            }
            return reply;
        }
        if (cmd == WlcSetSsid) Later(EvSetSsid, StatusNoNetworks);
        if (set) _ioctls[cmd] = payload.ToArray();
        // Un GET lee lo que dejó su SET (WLC_GET_PM y WLC_SET_PM, y así).
        else if (_ioctls.TryGetValue(cmd + 1, out var value)) value.AsSpan(0, Math.Min(length, value.Length)).CopyTo(reply);
        return reply;
    }

    private byte[] GetVar(string name) => name switch
    {
        "cur_etheraddr" => _mac,
        "ver" => Encoding.ASCII.GetBytes("wl0: CYW43439 emulado por Unicomp version 7.95.49 FWID 01-00000000\n\0"),
        "clmver" => Encoding.ASCII.GetBytes("API: 12.2 Data: Unicomp Compiler: 1.29.4 ClmImport: 1.36.3\0"),
        "ccgpioin" => BitConverter.GetBytes(_gpio),
        _ => _iovars.TryGetValue(name, out var v) ? v : [],
    };

    private void SetVar(string name, ReadOnlySpan<byte> value)
    {
        switch (name)
        {
            case "gpioout" when value.Length >= 8:
                SetGpio(BinaryPrimitives.ReadUInt32LittleEndian(value), BinaryPrimitives.ReadUInt32LittleEndian(value[4..]));
                return;
            case "cur_etheraddr" when value.Length >= 6:
                _mac = value[..6].ToArray();
                return;
            case "escan":
                Later(EvEscanResult, 0);
                return;
            case "join":
                Later(EvSetSsid, StatusNoNetworks);
                return;
        }
        _iovars[name] = value.ToArray();
    }

    private void SetGpio(uint mask, uint value)
    {
        uint before = _gpio;
        _gpio = (_gpio & ~mask) | (value & mask);
        for (int n = 0; n < 32; n++)
            if (((before ^ _gpio) >> n & 1) != 0) GpioChanged?.Invoke(n, (_gpio >> n & 1) != 0);
    }

    /// <summary>Un evento asíncrono de lo que no hay en el aire (sin redes): llega tras <see cref="AirPs"/>, si el chip sigue encendido.</summary>
    private void Later(int type, int status)
    {
        int power = _power;
        _chip.Schedule(_chip.NowPs + AirPs, _ =>
        {
            if (power == _power) Queue(Event(type, status), 1, 14);
        });
    }

    /// <summary>
    /// Un evento como lo manda el firmware: BDC, una trama Ethernet de tipo 0x886C con la cabecera de Broadcom (OUI 00:10:18) y el
    /// mensaje con sus campos en big endian (versión, flags, tipo, estado, razón, autenticación, longitud, dirección, interfaz).
    /// </summary>
    private byte[] Event(int type, int status)
    {
        // Como los datos, con 2 bytes tras la cabecera SDPCM: el driver copia el mensaje a palabras alineadas desde ahí.
        var p = new byte[14 + 4 + 14 + 10 + 48];
        p[14] = 0x20;
        var eth = p.AsSpan(18);
        _mac.CopyTo(eth);
        _mac.CopyTo(eth[6..]);
        BinaryPrimitives.WriteUInt16BigEndian(eth[12..], 0x886C);
        BinaryPrimitives.WriteUInt16BigEndian(eth[14..], 0x8001);
        BinaryPrimitives.WriteUInt16BigEndian(eth[16..], 10 + 48);
        eth[19] = 0x00;
        eth[20] = 0x10;
        eth[21] = 0x18;
        BinaryPrimitives.WriteUInt16BigEndian(eth[22..], 1);
        var msg = eth[24..];
        BinaryPrimitives.WriteUInt16BigEndian(msg, 2);
        BinaryPrimitives.WriteUInt32BigEndian(msg[4..], (uint)type);
        BinaryPrimitives.WriteUInt32BigEndian(msg[8..], (uint)status);
        return p;
    }

    /// <summary>Encola un paquete SDPCM del canal dado (completa su cabecera) y sube la interrupción si el bus está libre.</summary>
    private void Queue(byte[] packet, int channel, byte header)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(packet, (ushort)packet.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(2), (ushort)~packet.Length);
        packet[5] = (byte)channel;
        packet[7] = header;
        _rx.Enqueue(packet);
        if (!_selected) _chip.Gpio.Input(PinData, Irq);
    }
}
