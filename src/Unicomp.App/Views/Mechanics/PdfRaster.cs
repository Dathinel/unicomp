// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace Unicomp.App.Views.Mechanics;

/// <summary>
/// Una página de PDF a PNG con el lector de PDF de Windows (Windows.Data.Pdf): la vista previa de los planos y las capturas de la
/// autoprueba salen del mismo PDF que se exporta, no de otro dibujo.
/// </summary>
internal static class PdfRaster
{
    public static async Task<byte[]> RenderPngAsync(byte[] pdf, uint widthPixels, uint page = 0)
    {
        using var source = new InMemoryRandomAccessStream();
        await source.WriteAsync(pdf.AsBuffer());
        source.Seek(0);
        PdfDocument document = await PdfDocument.LoadFromStreamAsync(source);
        if (page >= document.PageCount) throw new InvalidDataException($"El PDF tiene {document.PageCount} páginas.");
        using PdfPage p = document.GetPage(page);
        using var target = new InMemoryRandomAccessStream();
        // El fondo de serie del lector es blanco: el papel.
        var options = new PdfPageRenderOptions { DestinationWidth = widthPixels };
        await p.RenderToStreamAsync(target, options);
        target.Seek(0);
        using var memory = new MemoryStream();
        await target.AsStreamForRead().CopyToAsync(memory);
        return memory.ToArray();
    }
}
