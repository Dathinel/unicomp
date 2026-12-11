// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;

namespace Unicomp.App.Services.Animation;

/// <summary>GIF a 15 cuadros/s con paleta RGB 3:3:2 y LZW acotado; no requiere un códec instalado.</summary>
internal sealed partial class AnimationGifWriter : IDisposable
{
    private readonly BinaryWriter _writer;
    private readonly int _pixels;
    private readonly ushort _width;
    private readonly ushort _height;
    private int _frame;
    private bool _closed;

    public AnimationGifWriter(Stream output, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (width is < 1 or > 640) throw new ArgumentOutOfRangeException(nameof(width));
        if (height is < 1 or > 640) throw new ArgumentOutOfRangeException(nameof(height));
        _width = (ushort)width;
        _height = (ushort)height;
        _pixels = width * height;
        _writer = new BinaryWriter(output, Encoding.ASCII, leaveOpen: true);
        _writer.Write("GIF89a"u8);
        _writer.Write(_width);
        _writer.Write(_height);
        _writer.Write(new byte[] { 0xf7, 0, 0 });
        for (int i = 0; i < 256; i++)
            _writer.Write(new byte[] { (byte)(((i >> 5) & 7) * 255 / 7), (byte)(((i >> 2) & 7) * 255 / 7), (byte)((i & 3) * 85) });
        _writer.Write(new byte[] { 0x21, 0xff, 11 });
        _writer.Write("NETSCAPE2.0"u8);
        _writer.Write(new byte[] { 3, 1, 0, 0, 0 });
    }

    public void WriteFrame(byte[] bgra)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        ArgumentNullException.ThrowIfNull(bgra);
        if (bgra.Length != _pixels * 4) throw new ArgumentException("El cuadro no tiene el tamaño del GIF.", nameof(bgra));
        int delay = (int)(((long)_frame + 1) * 100 / 15 - (long)_frame * 100 / 15);
        _frame++;
        _writer.Write(new byte[] { 0x21, 0xf9, 4, 4 });
        _writer.Write((ushort)delay);
        _writer.Write((ushort)0);
        _writer.Write((byte)0x2c);
        _writer.Write(0);
        _writer.Write(_width);
        _writer.Write(_height);
        _writer.Write((byte)0);
        _writer.Write((byte)8);
        using var codes = new MemoryStream();
        uint bits = 0;
        int count = 0;
        void Code(int value)
        {
            bits |= (uint)value << count;
            count += 9;
            while (count >= 8) { codes.WriteByte((byte)bits); bits >>= 8; count -= 8; }
        }
        for (int i = 0; i < _pixels; i++)
        {
            // Reiniciar antes de que el diccionario alcance 512 mantiene los códigos en 9 bits.
            if (i % 126 == 0) Code(256);
            int p = i * 4;
            Code((bgra[p + 2] & 0xe0) | ((bgra[p + 1] >> 3) & 0x1c) | (bgra[p] >> 6));
        }
        Code(257);
        if (count > 0) codes.WriteByte((byte)bits);
        byte[] bytes = codes.ToArray();
        for (int i = 0; i < bytes.Length; i += 255)
        {
            int n = Math.Min(255, bytes.Length - i);
            _writer.Write((byte)n);
            _writer.Write(bytes, i, n);
        }
        _writer.Write((byte)0);
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        _writer.Write((byte)0x3b);
        _writer.Dispose();
    }
}
