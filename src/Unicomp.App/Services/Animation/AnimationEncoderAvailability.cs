// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.App.Services.Animation;

internal static class AnimationEncoderAvailability
{
    public static IReadOnlyDictionary<AnimationExportFormat, string?> Check()
    {
        string? h264 = ProbeMediaFoundation(false), hevc = ProbeMediaFoundation(true);
        return new Dictionary<AnimationExportFormat, string?>
        {
            [AnimationExportFormat.Mp4] = h264, [AnimationExportFormat.Hevc] = hevc, [AnimationExportFormat.Rodaje] = h264,
            [AnimationExportFormat.ProRes] = AnimationRodajeFormats.Problem(AnimationExportFormat.ProRes),
            [AnimationExportFormat.Av1] = AnimationRodajeFormats.Problem(AnimationExportFormat.Av1),
        };
    }

    public static string? ProbeMediaFoundation(bool hevc)
    {
        string path = Path.Combine(Path.GetTempPath(), "unicomp-codec-" + Guid.NewGuid().ToString("N") + ".mp4");
        try
        {
            using var writer = new AnimationMp4Writer(path, 1920, 1080, 30, 1, hevc);
            writer.WriteFrame(new byte[1920 * 1080 * 4]);
            writer.Complete();
            return null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException or System.Runtime.InteropServices.ExternalException)
        { return ex.Message; }
        finally { File.Delete(path); }
    }
}
