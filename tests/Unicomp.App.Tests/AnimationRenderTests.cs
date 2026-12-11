// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Services.Animation;
using System.Diagnostics;
using System.Text.Json;

namespace Unicomp.App.Tests;

public class AnimationRenderTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public void Encoder_probe_reports_what_this_machine_can_really_write()
    {
        var availability = AnimationEncoderAvailability.Check();
        foreach (var (format, problem) in availability) output.WriteLine($"{format}: {problem ?? "disponible"}");
        Assert.Null(availability[AnimationExportFormat.Mp4]);
        Assert.Equal(availability[AnimationExportFormat.Mp4], availability[AnimationExportFormat.Rodaje]);
        Assert.Equal(5, availability.Count);
    }

    [Fact]
    public void Gif_contains_all_frames_with_fifteen_fps_timing()
    {
        using var output = new MemoryStream();
        using (var gif = new AnimationGifWriter(output, 2, 2))
        {
            for (int i = 0; i < 15; i++) gif.WriteFrame(Enumerable.Repeat((byte)255, 16).ToArray());
        }
        byte[] data = output.ToArray();
        Assert.Equal("GIF89a", System.Text.Encoding.ASCII.GetString(data, 0, 6));
        Assert.Equal(0x3b, data[^1]);
        var delays = new List<int>();
        for (int i = 0; i + 7 < data.Length; i++)
            if (data[i] == 0x21 && data[i + 1] == 0xf9 && data[i + 2] == 4)
                delays.Add(data[i + 4] | (data[i + 5] << 8));
        Assert.Equal(15, delays.Count);
        Assert.Equal(100, delays.Sum());
        string path = Path.Combine(Path.GetTempPath(), "uca3-" + Guid.NewGuid().ToString("N") + ".gif");
        try
        {
            File.WriteAllBytes(path, data);
            using var probe = Probe(path);
            Assert.Equal("15", probe.RootElement.GetProperty("streams")[0].GetProperty("nb_read_frames").GetString());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Media_foundation_writes_and_finalizes_a_real_mp4()
    {
        string path = Path.Combine(Path.GetTempPath(), "uca3-" + Guid.NewGuid().ToString("N") + ".mp4");
        try
        {
            using (var writer = new AnimationMp4Writer(path, 1920, 1080, 30, 1))
            {
                var pixels = new byte[1920 * 1080 * 4];
                for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
                for (int i = 0; i < 30; i++) writer.WriteFrame(pixels);
                writer.Complete();
            }
            byte[] data = File.ReadAllBytes(path);
            Assert.True(data.Length > 1000);
            string boxes = System.Text.Encoding.Latin1.GetString(data);
            Assert.Contains("ftyp", boxes, StringComparison.Ordinal);
            Assert.Contains("moov", boxes, StringComparison.Ordinal);
            Assert.Contains("avc1", boxes, StringComparison.Ordinal);
            using var probe = Probe(path);
            var stream = probe.RootElement.GetProperty("streams")[0];
            Assert.Equal("30", stream.GetProperty("nb_read_frames").GetString());
            Assert.Equal(1920, stream.GetProperty("width").GetInt32());
            Assert.Equal(1080, stream.GetProperty("height").GetInt32());
            Assert.Equal("30/1", stream.GetProperty("r_frame_rate").GetString());
        }
        finally { File.Delete(path); }
    }

    internal static JsonDocument Probe(string path)
    {
        var info = new ProcessStartInfo(Environment.GetEnvironmentVariable("UNICOMP_FFPROBE") ?? "ffprobe")
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in new[] { "-v", "error", "-count_frames", "-select_streams", "v:0", "-show_entries", "stream=width,height,nb_read_frames,r_frame_rate", "-of", "json", path })
            info.ArgumentList.Add(argument);
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(30000)) { process.Kill(entireProcessTree: true); process.WaitForExit(); Assert.Fail("ffprobe no respondió en 30 s."); }
        Assert.True(process.ExitCode == 0, error.GetAwaiter().GetResult());
        return JsonDocument.Parse(output.GetAwaiter().GetResult());
    }
}
