// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers.Binary;

namespace Unicomp.Core.Cosim;

/// <summary>El otro lado mandó algo que no cumple el protocolo (§2.4.6, «Validación»): el micro se cierra y queda en rojo.</summary>
public sealed class CosimProtocolException(string message) : Exception(message);

/// <summary>Cabecera de un registro de anillo: sello, tipo, tamaño total (múltiplo de 16, de 16 a 4096) y argumento corto.</summary>
public readonly record struct RingRecord(ulong T, RecordKind Kind, int Bytes, uint A)
{
    public const int HeaderBytes = 16;
    public const int MaxBytes = 4096;

    public static int SizeFor(int payload) => HeaderBytes + (payload + 15) / 16 * 16;
}

/// <summary>
/// Productor único de un anillo (§2.4.6, «Los anillos»): escribe registros que nunca cruzan el final (antes un <c>PAD</c> hasta
/// el final si no caben) y publica <c>head</c> con escritura de liberación en <see cref="Publish"/>. Los sellos no decrecen.
/// </summary>
public sealed class RingProducer(CosimMemory memory, int data, int capacity, int headField, int tailField)
{
    private ulong _head = memory.ReadU64(headField);
    private ulong _lastT;

    /// <summary>Bytes escritos desde el principio, publicados o no.</summary>
    public ulong Head => _head;

    public ulong Free => (ulong)capacity - (_head - memory.ReadU64(tailField));

    /// <summary>Cabe un registro de <paramref name="payload"/> bytes con el PAD que pueda necesitar.</summary>
    public bool Fits(int payload)
    {
        int size = RingRecord.SizeFor(payload);
        int toEnd = capacity - (int)(_head % (ulong)capacity);
        return Free >= (ulong)(toEnd < size ? toEnd + size : size);
    }

    /// <summary>Escribe el registro sin publicarlo; false (sin escribir nada) si no cabe.</summary>
    public bool TryWrite(ulong t, RecordKind kind, uint a, ReadOnlySpan<byte> payload = default)
    {
        int size = RingRecord.SizeFor(payload.Length);
        if (size > RingRecord.MaxBytes) throw new ArgumentOutOfRangeException(nameof(payload), payload.Length, "Un registro mide como mucho 4096 B.");
        if (t < _lastT) throw new ArgumentOutOfRangeException(nameof(t), t, "Los sellos de un anillo no decrecen.");
        if (!Fits(payload.Length)) return false;
        var bytes = memory.Bytes;
        int pos = (int)(_head % (ulong)capacity), toEnd = capacity - pos;
        if (toEnd < size)
        {
            WriteHeader(bytes[(data + pos)..], t, RecordKind.Pad, toEnd, 0);
            _head += (ulong)toEnd;
            pos = 0;
        }
        var record = bytes.Slice(data + pos, size);
        WriteHeader(record, t, kind, size, a);
        payload.CopyTo(record[RingRecord.HeaderBytes..]);
        record[(RingRecord.HeaderBytes + payload.Length)..].Clear();
        _head += (ulong)size;
        _lastT = t;
        return true;
    }

    public void Publish() => memory.WriteU64(headField, _head);

    private static void WriteHeader(Span<byte> at, ulong t, RecordKind kind, int size, uint a)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(at, t);
        BinaryPrimitives.WriteUInt16LittleEndian(at[8..], (ushort)kind);
        BinaryPrimitives.WriteUInt16LittleEndian(at[10..], (ushort)size);
        BinaryPrimitives.WriteUInt32LittleEndian(at[12..], a);
    }
}

/// <summary>
/// Consumidor único de un anillo: lee <c>head</c> con adquisición, valida cada registro (tamaño, que no cruce el final ni pase de
/// lo publicado, sellos que no decrecen y dentro de la ventana) y publica <c>tail</c> con liberación en <see cref="Commit"/>. Los
/// <c>PAD</c> se saltan solos. Lo que no cumple lanza <see cref="CosimProtocolException"/>.
/// </summary>
public sealed class RingConsumer(CosimMemory memory, int data, int capacity, int headField, int tailField)
{
    private ulong _tail = memory.ReadU64(tailField);
    private ulong _head;
    private ulong _lastT;

    public ulong Tail => _tail;

    /// <summary>Lee el <c>head</c> publicado; lo que haya hasta él es lo que <see cref="TryRead"/> entrega.</summary>
    public void Refresh()
    {
        ulong head = memory.ReadU64(headField);
        if (head < _tail || head - _tail > (ulong)capacity) throw new CosimProtocolException($"head {head} imposible con tail {_tail} y {capacity} B de anillo");
        _head = head;
    }

    /// <summary>El siguiente registro con sello en [<paramref name="from"/>, <paramref name="until"/>]; false si no quedan.</summary>
    public bool TryRead(out RingRecord record, out ReadOnlySpan<byte> payload, ulong from = 0, ulong until = ulong.MaxValue)
    {
        while (_tail < _head)
        {
            var bytes = memory.Bytes;
            int pos = (int)(_tail % (ulong)capacity);
            if (_head - _tail < RingRecord.HeaderBytes) throw new CosimProtocolException("registro cortado al final de lo publicado");
            var at = bytes[(data + pos)..];
            ulong t = BinaryPrimitives.ReadUInt64LittleEndian(at);
            var kind = (RecordKind)BinaryPrimitives.ReadUInt16LittleEndian(at[8..]);
            int size = BinaryPrimitives.ReadUInt16LittleEndian(at[10..]);
            uint a = BinaryPrimitives.ReadUInt32LittleEndian(at[12..]);
            if (size < RingRecord.HeaderBytes || size % 16 != 0 || (kind != RecordKind.Pad && size > RingRecord.MaxBytes))
                throw new CosimProtocolException($"registro de {size} B (debe ser múltiplo de 16, de 16 a 4096)");
            if (pos + size > capacity) throw new CosimProtocolException("un registro cruza el final del anillo");
            if ((ulong)size > _head - _tail) throw new CosimProtocolException("un registro pasa de lo publicado");
            if (kind == RecordKind.Pad)
            {
                if (pos + size != capacity) throw new CosimProtocolException("un PAD que no llega al final del anillo");
                _tail += (ulong)size;
                continue;
            }
            if (t < _lastT) throw new CosimProtocolException($"un sello retrocede ({t} tras {_lastT})");
            if (t < from || t > until) throw new CosimProtocolException($"sello {t} fuera de la corrida [{from}, {until}]");
            _lastT = t;
            _tail += (ulong)size;
            record = new RingRecord(t, kind, size, a);
            payload = at.Slice(RingRecord.HeaderBytes, size - RingRecord.HeaderBytes);
            return true;
        }
        record = default;
        payload = default;
        return false;
    }

    public void Commit() => memory.WriteU64(tailField, _tail);
}

/// <summary>Los cuatro extremos de los dos anillos de una región 1.0.</summary>
public static class CosimRings
{
    public static RingProducer W2mProducer(CosimMemory m) =>
        new(m, CosimLayout.OffW2m, CosimLayout.W2mBytes, CosimLayout.World.W2mHead, CosimLayout.Micro.W2mTail);

    public static RingConsumer W2mConsumer(CosimMemory m) =>
        new(m, CosimLayout.OffW2m, CosimLayout.W2mBytes, CosimLayout.World.W2mHead, CosimLayout.Micro.W2mTail);

    public static RingProducer M2wProducer(CosimMemory m) =>
        new(m, CosimLayout.OffM2w, CosimLayout.M2wBytes, CosimLayout.Micro.M2wHead, CosimLayout.World.M2wTail);

    public static RingConsumer M2wConsumer(CosimMemory m) =>
        new(m, CosimLayout.OffM2w, CosimLayout.M2wBytes, CosimLayout.Micro.M2wHead, CosimLayout.World.M2wTail);
}
