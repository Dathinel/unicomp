// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers.Binary;
using System.Text;

namespace Unicomp.Core.Cosim;

/// <summary>Argumentos y cargas de cada tipo de registro (§2.4.6, tablas W2M y M2W), en un solo sitio para los dos lados.</summary>
public static class CosimRecords
{
    public const int MaxUartRx = 4080;
    public const int MaxUartTx = 4064;
    public const int MaxNoticeBytes = 240;
    public const int PwmPayload = 32;
    public const int UartTxHeader = 16;
    public const int AdcPayload = 16;

    public static uint PinLevelA(int gpio, bool level) => (uint)gpio | (level ? 1u << 8 : 0);

    public static (int Gpio, bool Level) PinLevel(uint a) => ((int)(a & 0xFF), (a & 0x100) != 0);

    public static uint UartA(int uart, int count) => (uint)uart | (uint)count << 8;

    public static (int Uart, int Count) Uart(uint a) => ((int)(a & 0xFF), (int)((a >> 8) & 0xFFF));

    public static uint PwmA(int gpio, int channel, bool lowSpeed) => (uint)gpio | (uint)channel << 8 | (lowSpeed ? 1u << 12 : 0);

    public static void WritePwm(Span<byte> payload, in PwmDescriptor d)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(payload, d.PeriodPs);
        BinaryPrimitives.WriteUInt64LittleEndian(payload[8..], d.HighPs);
        BinaryPrimitives.WriteUInt64LittleEndian(payload[16..], d.PhasePs);
        BinaryPrimitives.WriteUInt32LittleEndian(payload[24..], d.Bits);
        BinaryPrimitives.WriteUInt32LittleEndian(payload[28..], d.Flags);
    }

    public static PwmDescriptor ReadPwm(uint a, ReadOnlySpan<byte> payload)
    {
        if (payload.Length < PwmPayload) throw new CosimProtocolException("PWM sin su carga de 32 B");
        return new PwmDescriptor((int)(a & 0xFF), (int)((a >> 8) & 0xF), (a & 0x1000) != 0, BinaryPrimitives.ReadUInt64LittleEndian(payload),
            BinaryPrimitives.ReadUInt64LittleEndian(payload[8..]), BinaryPrimitives.ReadUInt64LittleEndian(payload[16..]),
            BinaryPrimitives.ReadUInt32LittleEndian(payload[24..]), BinaryPrimitives.ReadUInt32LittleEndian(payload[28..]));
    }

    /// <summary>Duración de un carácter de 10 bits a ese baudio, redondeada al ns (<c>round(10·10⁹/baud)</c>).</summary>
    public static uint FrameNs(uint baud) => baud == 0 ? 0 : (uint)Math.Round(1e10 / baud, MidpointRounding.ToEven);

    public static void WriteUartTxHeader(Span<byte> payload, uint baud, uint frameNs)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(payload, baud);
        BinaryPrimitives.WriteUInt32LittleEndian(payload[4..], frameNs);
        payload[8..16].Clear();
    }

    public static uint AdcA(int row, int atten, int count) => (uint)row | (uint)atten << 8 | (uint)count << 16;

    /// <summary><c>DEBUG</c> (layout 1.1): parar el micro en el sello del registro.</summary>
    public const uint DebugBreak = 1;

    /// <summary><c>DEBUG</c> (layout 1.1): puntos de parada por pin; carga de 16 B, u64 de bajadas y u64 de subidas (bit = GPIO).</summary>
    public const uint DebugPinMasks = 2;

    /// <summary><c>BUS_PINS</c> (layout 1.2): los GPIO con 1-Wire, que el módulo atiende por llamadas.</summary>
    public const uint BusOneWire = 1;

    /// <summary><c>BUS_PINS</c> (layout 1.2): los GPIO que hacen de CS de un dispositivo SPI.</summary>
    public const uint BusSpiCs = 2;

    /// <summary>Llamadas síncronas (§2.4.6): I²C, SPI (1.2) y 1-Wire (1.2).</summary>
    public const uint CallI2c = 1, CallSpi = 2, CallOneWire = 3;

    /// <summary>
    /// Ruta opcional del I²C en b: bit 31 presente, SDA+1 en bits 8–15, SCL+1 en 16–23; cero significa pin ausente.
    /// El byte de datos sigue en 0–7. Se usa dentro del proceso (STM32); no cambia el layout de los módulos externos.
    /// </summary>
    public const uint I2cExplicitPins = 0x80000000;

    public static void WritePinMasks(Span<byte> payload, ulong fall, ulong rise)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(payload, fall);
        BinaryPrimitives.WriteUInt64LittleEndian(payload[8..], rise);
    }

    /// <summary>Cabecera de la carga de <c>NET_RX</c> y <c>NET_TX</c>: i32 RSSI (dBm), u32 bytes de la trama y 8 B reservados.</summary>
    public const int NetHeader = 16;

    public const int MinNetFrame = 14, MaxNetFrame = 1518;

    public static void WriteNetRx(Span<byte> payload, int rssiDbm, ReadOnlySpan<byte> frame)
    {
        BinaryPrimitives.WriteInt32LittleEndian(payload, rssiDbm);
        BinaryPrimitives.WriteUInt32LittleEndian(payload[4..], (uint)frame.Length);
        payload[8..NetHeader].Clear();
        frame.CopyTo(payload[NetHeader..]);
    }

    public static ReadOnlySpan<byte> ReadNetFrame(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < NetHeader) throw new CosimProtocolException("NET_TX sin su cabecera");
        uint n = BinaryPrimitives.ReadUInt32LittleEndian(payload[4..]);
        if (n is < MinNetFrame or > MaxNetFrame || NetHeader + n > payload.Length) throw new CosimProtocolException($"NET_TX de {n} bytes");
        return payload.Slice(NetHeader, (int)n);
    }

    public static void WriteNotice(Span<byte> into, string text, out int bytes)
    {
        ArgumentNullException.ThrowIfNull(text);
        int chars = Math.Min(text.Length, MaxNoticeBytes);
        while (Encoding.UTF8.GetByteCount(text.AsSpan(0, chars)) > MaxNoticeBytes) chars--;
        bytes = Encoding.UTF8.GetBytes(text.AsSpan(0, chars), into);
    }

    /// <summary>El texto de un NOTICE: UTF-8 estricto hasta el primer cero.</summary>
    public static string ReadNotice(ReadOnlySpan<byte> payload)
    {
        int end = payload.IndexOf((byte)0);
        var text = end < 0 ? payload : payload[..end];
        if (text.Length > MaxNoticeBytes) throw new CosimProtocolException("NOTICE de más de 240 B");
        try
        {
            return new UTF8Encoding(false, true).GetString(text);
        }
        catch (DecoderFallbackException)
        {
            throw new CosimProtocolException("NOTICE con UTF-8 inválido");
        }
    }
}
