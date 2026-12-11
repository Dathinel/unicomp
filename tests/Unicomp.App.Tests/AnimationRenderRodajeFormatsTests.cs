// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Services.Animation;
using Rodaje.Media;
using Rodaje.Media.Export;
using Rodaje.Media.Proxies;
using Unicomp.Core.Animation;

namespace Unicomp.App.Tests;

public class AnimationRenderRodajeFormatsTests
{
    [Fact]
    public void Alpha_is_straight_for_ProRes_and_the_thumbnail_buffer_is_unchanged()
    {
        byte[] bgra = [10, 20, 30, 128, 1, 2, 3, 0];
        Assert.Equal(new byte[] { 59, 39, 19, 128, 0, 0, 0, 0 }, AnimationRodajeFormats.ToRgba(bgra));
        Assert.Equal(new byte[] { 10, 20, 30, 128, 1, 2, 3, 0 }, bgra);
    }

    [Fact]
    public void Missing_installed_FFmpeg_is_rejected_without_falling_back_to_PATH() =>
        Assert.Throws<FfmpegNotFoundException>(() => FfmpegExecutable.Open(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "ffmpeg.exe")));

    [Theory]
    [InlineData(5, "prores_ks", ExportContainer.Mov, "yuva444p10le")]
    [InlineData(6, "libsvtav1", ExportContainer.Mp4, "yuv420p")]
    public void Extra_formats_use_Rodaje_catalog_and_preserve_ProRes_alpha(int format, string encoder, ExportContainer container, string pixels)
    {
        var plan = new AnimationRenderPlan(new() { Range = new(0, Rodaje.Core.Timing.Time.TicksPerSecond) }, 1920, 1080);
        var request = AnimationRodajeFormats.Request(new() { Format = (AnimationExportFormat)format, Output = "salida" }, plan);
        Assert.Equal(encoder, request.VideoEncoder!.Id);
        Assert.Equal(container, request.Container);
        Assert.Contains(pixels, request.VideoArguments);
        Assert.Contains("format=" + pixels, request.VideoFilters);
        Assert.Equal(30, request.FrameCount);
        Assert.Equal(ExportPixelFormat.Rgba, request.Video!.PixelFormat);
    }
}
