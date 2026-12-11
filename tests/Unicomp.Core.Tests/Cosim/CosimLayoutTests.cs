// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers.Binary;
using Unicomp.Core.Cosim;

namespace Unicomp.Core.Tests.Cosim;

/// <summary>Las constantes del mapa contra las tablas y los vectores de conformidad de diseno-micros-fisica.md §2.4.6.</summary>
public class CosimLayoutTests
{
    private static byte[] Hex(string text) => Convert.FromHexString(string.Concat(text.Where(Uri.IsHexDigit)));

    [Fact]
    public void Cabecera_1_0_es_el_vector_de_conformidad()
    {
        var region = new byte[CosimLayout.RegionBytes];
        CosimLayout.WriteHeader(region);
        var expected = Hex("""
            55 43 4D 53 01 00 00 00 00 40 05 00 00 00 00 00   00 01 00 00 40 01 00 00 80 01 00 00 C0 01 00 00
            00 02 00 00 00 03 00 00 00 10 00 00 00 20 00 00   00 40 00 00 00 00 01 00 00 40 01 00 00 00 04 00
            40 00 00 00 12 00 00 00
            """);
        Assert.Equal(72, expected.Length);
        Assert.Equal(expected, region[..72]);
        Assert.All(region[72..0x100], b => Assert.Equal(0, b));
        Assert.Null(CosimLayout.ValidateHeader(region));
        Assert.Equal(0x54000, CosimLayout.RegionBytes);
        Assert.Equal(344_064, CosimLayout.RegionBytes);
    }

    [Fact]
    public void Las_secciones_de_la_tabla_cuadran_y_cada_control_tiene_su_linea_de_cache()
    {
        int[] controls = [CosimLayout.OffCtrlW, CosimLayout.OffCtrlM, CosimLayout.OffCallReq, CosimLayout.OffCallRsp];
        Assert.All(controls, o => Assert.Equal(0, o % 64));
        Assert.Equal(CosimLayout.OffCtrlW + 0x40, CosimLayout.OffCtrlM);
        Assert.Equal(CosimLayout.OffM2w + CosimLayout.M2wBytes, CosimLayout.RegionBytes);
        Assert.True(CosimLayout.AnalogBytes >= 0x40 + 18 * 64 * 4);
        Assert.Equal(0x30, CosimLayout.Micro.Heartbeat - CosimLayout.OffCtrlM);
        Assert.Equal(0x24, CosimLayout.World.WorldSleeping - CosimLayout.OffCtrlW);
        Assert.Equal(0x0C, CosimLayout.CallBlock.RspValue - CosimLayout.OffCallRsp);
        Assert.Equal(0x54, CosimLayout.Stats.UartRxDropped - CosimLayout.OffStats);
    }

    [Theory]
    [InlineData(0, 0x00000000u, "magia")]
    [InlineData(4, 0x00000002u, "layout 2.")]
    [InlineData(0x30, 0x00004010u, "alineada")]
    [InlineData(0x34, 0x00018000u, "potencia de dos")]
    [InlineData(0x44, 0x00000011u, "analogPins")]
    [InlineData(0x18, 0x00000140u, "solapan")]
    public void Una_cabecera_que_no_cuadra_se_rechaza_con_la_causa(int offset, uint value, string cause)
    {
        var region = new byte[CosimLayout.RegionBytes];
        CosimLayout.WriteHeader(region);
        if (offset == 4) BinaryPrimitives.WriteUInt16LittleEndian(region.AsSpan(4), (ushort)value);
        else BinaryPrimitives.WriteUInt32LittleEndian(region.AsSpan(offset), value);
        Assert.Contains(cause, CosimLayout.ValidateHeader(region), StringComparison.Ordinal);
    }

    [Fact]
    public void Un_menor_mas_nuevo_que_el_propio_se_rechaza()
    {
        var region = new byte[CosimLayout.RegionBytes];
        CosimLayout.WriteHeader(region);
        BinaryPrimitives.WriteUInt16LittleEndian(region.AsSpan(6), 1);
        Assert.Contains("más nuevo", CosimLayout.ValidateHeader(region), StringComparison.Ordinal);
        Assert.Null(CosimLayout.ValidateHeader(region, supportedMinor: 1));
    }

    [Fact]
    public void Vectores_de_registro_byte_a_byte()
    {
        var m = new ArrayCosimMemory();
        CosimLayout.WriteHeader(m.Bytes);
        var ring = CosimRings.M2wProducer(m);
        var state = PinState.Create(27, PinMode.Input, pullUp: true, inputEnabled: true, drive: 2);
        Assert.Equal(0x0402501Bu, state.Raw);
        Assert.True(ring.TryWrite(1_000_000, RecordKind.PinState, state.Raw));
        Assert.True(ring.TryWrite(2_500_000, RecordKind.PinLevel, CosimRecords.PinLevelA(27, false)));
        var uart = new byte[CosimRecords.UartTxHeader + 2];
        Assert.Equal(86_806u, CosimRecords.FrameNs(115_200));
        CosimRecords.WriteUartTxHeader(uart, 115_200, CosimRecords.FrameNs(115_200));
        "A\n"u8.CopyTo(uart.AsSpan(CosimRecords.UartTxHeader));
        Assert.True(ring.TryWrite(5_000_000, RecordKind.UartTx, CosimRecords.UartA(0, 2), uart));
        var bytes = m.Bytes.Slice(CosimLayout.OffM2w, 80).ToArray();
        Assert.Equal(Hex("40 42 0F 00 00 00 00 00  01 02  10 00  1B 50 02 04"), bytes[..16]);
        Assert.Equal(Hex("A0 25 26 00 00 00 00 00  01 01  10 00  1B 00 00 00"), bytes[16..32]);
        Assert.Equal(Hex("""
            40 4B 4C 00 00 00 00 00  03 02  30 00  00 02 00 00
            00 C2 01 00  16 53 01 00  00 00 00 00 00 00 00 00
            41 0A 00 00 00 00 00 00  00 00 00 00 00 00 00 00
            """), bytes[32..80]);

        ring.Publish();
        var reader = CosimRings.M2wConsumer(m);
        reader.Refresh();
        Assert.True(reader.TryRead(out var r1, out _));
        Assert.Equal((1_000_000ul, RecordKind.PinState, 0x0402501Bu, 16), (r1.T, r1.Kind, r1.A, r1.Bytes));
        var read = new PinState(r1.A);
        Assert.Equal((27, PinMode.Input, true, true, 2, PinState.SimpleGpio), (read.Gpio, read.Mode, read.PullUp, read.InputEnabled, read.Drive, read.Signal));
        Assert.True(reader.TryRead(out var r2, out _));
        Assert.Equal((27, false), CosimRecords.PinLevel(r2.A));
        Assert.True(reader.TryRead(out var r3, out var payload));
        Assert.Equal((RecordKind.UartTx, 48), (r3.Kind, r3.Bytes));
        Assert.Equal("A\n"u8.ToArray(), payload.Slice(CosimRecords.UartTxHeader, 2).ToArray());
        Assert.False(reader.TryRead(out _, out _));
    }

    [Fact]
    public void Las_filas_analogicas_siguen_el_orden_del_ADC()
    {
        Assert.Equal(4, CosimLayout.AnalogRow(32));
        Assert.Equal(7, CosimLayout.AnalogRow(35));
        Assert.Equal(15, CosimLayout.AnalogRow(27));
        Assert.Equal(-1, CosimLayout.AnalogRow(21));
        Assert.False(CosimLayout.Exists(20));
        Assert.False(CosimLayout.Exists(28));
        Assert.True(CosimLayout.IsFlash(6));
        Assert.True(CosimLayout.IsBoundary(39));
    }

    [Fact]
    public void Un_registro_que_no_cabe_al_final_va_tras_un_PAD_y_el_lector_lo_salta()
    {
        var m = new ArrayCosimMemory();
        CosimLayout.WriteHeader(m.Bytes);
        var ring = CosimRings.W2mProducer(m);
        var reader = CosimRings.W2mConsumer(m);
        var payload = new byte[4000];
        ulong t = 0;
        int written = 0, read = 0;
        for (int round = 0; round < 40; round++)
        {
            while (ring.TryWrite(t++, RecordKind.UartRx, CosimRecords.UartA(0, 4000), payload)) written++;
            ring.Publish();
            reader.Refresh();
            while (reader.TryRead(out var r, out _)) { Assert.Equal(RecordKind.UartRx, r.Kind); read++; }
            reader.Commit();
        }
        Assert.Equal(written, read);
        Assert.True(written > 40);
    }

    [Theory]
    [InlineData(24, "múltiplo de 16")]
    [InlineData(0x1010, "múltiplo de 16")]
    public void El_lector_desconfia_de_un_tamano_malo(int size, string cause)
    {
        var m = new ArrayCosimMemory();
        CosimLayout.WriteHeader(m.Bytes);
        var at = m.Bytes[CosimLayout.OffM2w..];
        BinaryPrimitives.WriteUInt16LittleEndian(at[8..], (ushort)RecordKind.PinState);
        BinaryPrimitives.WriteUInt16LittleEndian(at[10..], (ushort)size);
        m.WriteU64(CosimLayout.Micro.M2wHead, 0x2000);
        var reader = CosimRings.M2wConsumer(m);
        reader.Refresh();
        var e = Assert.Throws<CosimProtocolException>(() => reader.TryRead(out _, out _));
        Assert.Contains(cause, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void El_lector_rechaza_un_sello_que_retrocede_o_que_sale_de_la_corrida()
    {
        var m = new ArrayCosimMemory();
        CosimLayout.WriteHeader(m.Bytes);
        var ring = CosimRings.M2wProducer(m);
        ring.TryWrite(500, RecordKind.PinState, PinState.Reset(2).Raw);
        ring.Publish();
        var reader = CosimRings.M2wConsumer(m);
        reader.Refresh();
        Assert.Contains("fuera de la corrida", Assert.Throws<CosimProtocolException>(() => reader.TryRead(out _, out _, 600, 900)).Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentOutOfRangeException>(() => ring.TryWrite(400, RecordKind.PinState, 0));
    }

    [Fact]
    public void PWM_ida_y_vuelta_y_ciclo_de_trabajo()
    {
        var d = new PwmDescriptor(18, 3, false, 20_000_000_000, 1_500_000_000, 0, 16, 1);
        var payload = new byte[CosimRecords.PwmPayload];
        CosimRecords.WritePwm(payload, d);
        Assert.Equal(d, CosimRecords.ReadPwm(CosimRecords.PwmA(18, 3, false), payload));
        Assert.Equal(0.075, d.Duty, 12);
        Assert.Equal(1, (d with { Flags = 2 }).Duty);
        Assert.Equal(0.925, (d with { Flags = 5 }).Duty, 12);
    }
}
