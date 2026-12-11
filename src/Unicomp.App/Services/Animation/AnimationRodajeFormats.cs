// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.Media.Export;
using Rodaje.Media.Proxies;

namespace Unicomp.App.Services.Animation;

/// <summary>Formatos adicionales del Rodaje instalado: nunca se descarga ni se incluye FFmpeg.</summary>
internal static class AnimationRodajeFormats
{
    public static byte[] ToRgba(byte[] bgra)
    {
        var rgba = new byte[bgra.Length];
        for (int p = 0; p < bgra.Length; p += 4)
        {
            byte alpha = bgra[p + 3];
            for (int c = 0; c < 3; c++) rgba[p + c] = alpha == 0 ? (byte)0 : (byte)Math.Min(255, bgra[p + 2 - c] * 255 / alpha);
            rgba[p + 3] = alpha;
        }
        return rgba;
    }

    public static FfmpegExecutable? Locate(out string? problem) => FfmpegExecutable.TryLocate(out problem);

    public static string? Problem(AnimationExportFormat format)
    {
        var executable = Locate(out string? problem);
        if (executable is not null) return executable.ProbeEncoder(Encoder(format).Id);
        return problem?.Contains("Faltan las bibliotecas", StringComparison.Ordinal) == true
            ? "No se encontró FFmpeg LGPL de Rodaje. Comprueba su instalación o indica su carpeta con RODAJE_FFMPEG."
            : problem;
    }

    public static EncoderSpec Encoder(AnimationExportFormat format) => ExportEncoderCatalog.Find(format switch
    {
        AnimationExportFormat.ProRes => "prores_ks",
        AnimationExportFormat.Av1 => "libsvtav1",
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    })!;

    public static ExportSinkRequest Request(AnimationExportRequest request, Core.Animation.AnimationRenderPlan plan)
    {
        bool alpha = request.Format == AnimationExportFormat.ProRes;
        return new(request.Output, alpha ? ExportContainer.Mov : ExportContainer.Mp4,
            new ExportVideoFormat(plan.Width, plan.Height, plan.Rate, ExportPixelFormat.Rgba, ExportColor.Srgb),
            Encoder(request.Format), alpha ? ["-profile:v", "4444", "-pix_fmt", "yuva444p10le", "-alpha_bits", "16"]
                : ["-pix_fmt", "yuv420p", "-crf", "28", "-preset", "8"], null, null, null, [], plan.FrameCount)
        { VideoFilters = [alpha ? "format=yuva444p10le" : "format=yuv420p"] };
    }
}
