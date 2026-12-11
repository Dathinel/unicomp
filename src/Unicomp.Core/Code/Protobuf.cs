// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers.Binary;
using System.Text;

namespace Unicomp.Core.Code;

/// <summary>
/// Lo mínimo de protobuf (formato de cable 3) para hablar con <c>arduino-cli daemon</c> sin generador ni reflexión: escribir campos
/// varint, de longitud y anidados, y leer un mensaje campo a campo. Los números de campo salen del <c>.proto</c> de arduino-cli 1.x.
/// </summary>
public sealed class ProtoWriter
{
    private readonly List<byte> _bytes = [];

    public byte[] ToArray() => [.. _bytes];

    private void Varint(ulong v)
    {
        while (v >= 0x80) { _bytes.Add((byte)(v | 0x80)); v >>= 7; }
        _bytes.Add((byte)v);
    }

    private void Tag(int field, int wire) => Varint((ulong)((field << 3) | wire));

    public ProtoWriter Number(int field, long value)
    {
        if (value == 0) return this;
        Tag(field, 0);
        Varint((ulong)value);
        return this;
    }

    public ProtoWriter Flag(int field, bool value) => value ? Number(field, 1) : this;

    public ProtoWriter Text(int field, string? value)
    {
        if (string.IsNullOrEmpty(value)) return this;
        return Bytes(field, Encoding.UTF8.GetBytes(value));
    }

    public ProtoWriter Bytes(int field, ReadOnlySpan<byte> value)
    {
        Tag(field, 2);
        Varint((ulong)value.Length);
        foreach (byte b in value) _bytes.Add(b);
        return this;
    }

    public ProtoWriter Message(int field, ProtoWriter message) => Bytes(field, message.ToArray());
}

/// <summary>Un campo leído: número, tipo de cable, el entero (varint o fijo) o los bytes (longitud).</summary>
public readonly record struct ProtoField(int Number, int Wire, ulong Value, ReadOnlyMemory<byte> Data)
{
    public string Text => Encoding.UTF8.GetString(Data.Span);
}

public static class ProtoReader
{
    /// <summary>Los campos de un mensaje en orden; un mensaje mal formado lanza <see cref="FormatException"/>.</summary>
    public static IEnumerable<ProtoField> Fields(ReadOnlyMemory<byte> message)
    {
        int pos = 0;
        while (pos < message.Length)
        {
            ulong key = Varint(message.Span, ref pos);
            int field = (int)(key >> 3), wire = (int)(key & 7);
            switch (wire)
            {
                case 0:
                    yield return new ProtoField(field, wire, Varint(message.Span, ref pos), default);
                    break;
                case 1:
                    if (pos + 8 > message.Length) throw new FormatException("protobuf: fijo de 64 bits cortado");
                    yield return new ProtoField(field, wire, BinaryPrimitives.ReadUInt64LittleEndian(message.Span[pos..]), default);
                    pos += 8;
                    break;
                case 2:
                    ulong len = Varint(message.Span, ref pos);
                    if (len > (ulong)(message.Length - pos)) throw new FormatException("protobuf: campo más largo que el mensaje");
                    yield return new ProtoField(field, wire, len, message.Slice(pos, (int)len));
                    pos += (int)len;
                    break;
                case 5:
                    if (pos + 4 > message.Length) throw new FormatException("protobuf: fijo de 32 bits cortado");
                    yield return new ProtoField(field, wire, BinaryPrimitives.ReadUInt32LittleEndian(message.Span[pos..]), default);
                    pos += 4;
                    break;
                default:
                    throw new FormatException($"protobuf: tipo de cable {wire}");
            }
        }
    }

    private static ulong Varint(ReadOnlySpan<byte> data, ref int pos)
    {
        ulong v = 0;
        for (int shift = 0; shift < 64; shift += 7)
        {
            if (pos >= data.Length) throw new FormatException("protobuf: varint cortado");
            byte b = data[pos++];
            v |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return v;
        }
        throw new FormatException("protobuf: varint demasiado largo");
    }
}
