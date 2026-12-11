// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Unicomp.App.Views.Canvas;

/// <summary>PNG de un cuadro BGRA con el codificador de WinRT (limpio bajo Native AOT).</summary>
internal static class PngImage
{
    /// <summary>
    /// <paramref name="alpha"/> dice qué es el cuarto byte (<c>Ignore</c> para el búfer trasero, opaco; <c>Premultiplied</c>
    /// para un render fuera de pantalla) y <paramref name="maxSide"/> lo reduce para que el lado mayor mida eso (miniatura).
    /// </summary>
    public static async Task<byte[]> EncodeAsync(byte[] bgra, int width, int height, BitmapAlphaMode alpha = BitmapAlphaMode.Ignore, int maxSide = 0)
    {
        using var stream = new InMemoryRandomAccessStream();
        BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, alpha, (uint)width, (uint)height, 96, 96, bgra);
        if (maxSide > 0 && Math.Max(width, height) > maxSide)
        {
            double k = (double)maxSide / Math.Max(width, height);
            encoder.BitmapTransform.ScaledWidth = (uint)Math.Max(1, Math.Round(width * k));
            encoder.BitmapTransform.ScaledHeight = (uint)Math.Max(1, Math.Round(height * k));
            encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
        }

        await encoder.FlushAsync();
        stream.Seek(0);
        using var memory = new MemoryStream();
        await stream.AsStreamForRead().CopyToAsync(memory);
        return memory.ToArray();
    }
}
