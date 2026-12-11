// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Rodaje.Core.Serialization;
using Rodaje.Core.Timing;
using Unicomp.App.Gpu;
using Unicomp.App.Services.Thumbnails;
using Unicomp.Core.Animation;
using Unicomp.Core.Catalog;
using Unicomp.Core.Editor;

namespace Unicomp.App.Services.Animation;

internal enum AnimationExportFormat { Png, Mp4, Hevc, Gif, Rodaje, ProRes, Av1 }

internal sealed record AnimationExportRequest
{
    public string Snapshot { get; init; } = "";
    public string Library { get; init; } = "";
    public string Output { get; init; } = "";
    public AnimationExportFormat Format { get; init; }
    public int Width { get; init; } = 1920;
    public int Height { get; init; } = 1080;
    public bool Mechanics { get; init; }
    public bool Trails { get; init; }
    public bool Transparent { get; init; } = true;
    public FinalRenderSettings? FinalRender { get; init; }
    public float[]? Camera { get; init; }
    public string? PublicationJournal { get; init; }
}

internal sealed record AnimationExportProgress(long Frames, long Total, double Fps, TimeSpan Remaining, byte[] Thumbnail,
    int Samples = 0, int TotalSamples = 0);

internal static class AnimationExporter
{
    internal static FinalRenderSettings FinalOptions(AnimationExportRequest request) =>
        (request.FinalRender ?? new()) with { Transparent = request.Format == AnimationExportFormat.Png && request.Transparent };

    public static void Preview(Action<Stream> snapshot, AnimationExportRequest request, long ticks,
        Action<int, int, byte[]> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(progress);
        cancellationToken.ThrowIfCancellationRequested();
        var settings = FinalOptions(request);
        settings.Validate();
        var library = LibrarySet.Load(AppDataPaths.LibraryLocations(request.Library));
        var session = new EditorSession(library.Catalog);
        using var live = session.Live;
        using (var saved = new MemoryStream()) { snapshot(saved); saved.Position = 0; session.Load(saved); }
        using var gpu = GpuDevice.Create();
        using var renderer = new SceneRenderer(gpu);
        using var scene = new AnimationRenderScene(session, renderer, request, cancellationToken: cancellationToken);
        void Report(int samples, byte[] pixels) => progress(samples, settings.Samples, PngWriter.Encode(pixels, request.Width, request.Height));
        renderer.RenderOffline(request.Width, request.Height, 0, 1, _ => scene.Prepare(ticks), _ => scene.Draw(),
            (_, pixels) => Report(settings.Samples, pixels), cancellationToken, settings, (_, samples, pixels) => Report(samples, pixels));
    }

    public static void Export(AnimationExportRequest request, Action<AnimationExportProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        string output = Path.GetFullPath(request.Output);
        string parent = Path.GetDirectoryName(output)!;
        Directory.CreateDirectory(parent);
        string journal = request.PublicationJournal ?? output + ".unicomp-publication.json";
        using var ownership = LockOutput(request);
        if (!File.Exists(journal)) AnimationPublication.CleanupStaging(journal, request);
        if (!AnimationPublication.Recover(journal, request))
        {
            if (request.Format == AnimationExportFormat.Png)
            {
                ExportCore(request, progress, cancellationToken);
                AnimationPublication.Prepare(journal, null);
            }
            else
            {
                string staging = AnimationPublication.CreateStaging(journal, request);
                try
                {
                    string stagedOutput = Path.Combine(staging, Path.GetFileName(output));
                    if (request.Format == AnimationExportFormat.Rodaje && Directory.Exists(Path.Combine(parent, "video")))
                        throw new InvalidOperationException("La carpeta ya contiene video/. Exporta el proyecto Rodaje a una carpeta nueva.");
                    ExportCore(request with { Output = stagedOutput }, progress, cancellationToken);
                    foreach (string file in Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories))
                    {
                        using var stream = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                        stream.Flush(flushToDisk: true);
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    var moves = new List<AnimationPublicationMove>();
                    if (request.Format == AnimationExportFormat.Rodaje)
                        moves.Add(AnimationPublication.Move(Path.Combine(staging, "video"), Path.Combine(parent, "video"), directory: true));
                    moves.Add(AnimationPublication.Move(stagedOutput, output));
                    AnimationPublication.Prepare(journal, staging, [.. moves]);
                    AnimationPublication.Recover(journal, request);
                }
                finally
                {
                    // Desde la intención durable la recuperación es dueña de los archivos preparados.
                    if (!File.Exists(journal)) AnimationPublication.CleanupStaging(journal, request);
                }
            }
        }
        if (request.PublicationJournal is null) File.Delete(journal);
    }

    internal static bool Recover(AnimationExportRequest request)
    {
        if (request.PublicationJournal is not { } journal || !File.Exists(journal)) return false;
        using var ownership = LockOutput(request);
        return AnimationPublication.Recover(journal, request);
    }

    private static FileStream LockOutput(AnimationExportRequest request)
    {
        string output = Path.GetFullPath(request.Output);
        string path = request.Format == AnimationExportFormat.Rodaje
            ? Path.Combine(Path.GetDirectoryName(output)!, ".unicomp-video.lock") : output + ".unicomp.lock";
        return new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
    }

    private static void ExportCore(AnimationExportRequest request, Action<AnimationExportProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(request.Format)) throw new ArgumentException("Formato de render desconocido.", nameof(request));
        byte[] saved = File.ReadAllBytes(request.Snapshot);
        var library = LibrarySet.Load(AppDataPaths.LibraryLocations(request.Library));
        var session = new EditorSession(library.Catalog);
        using var live = session.Live;
        using (var input = new MemoryStream(saved, writable: false)) session.Load(input);
        var model = session.Views.Assembly.Animation ?? throw new InvalidOperationException("El montaje no contiene una animación.");
        int width = request.Width, height = request.Height;
        if (request.Format == AnimationExportFormat.Gif)
        {
            model.FrameRate = new Rational(15, 1);
            double scale = Math.Min(1, 640.0 / Math.Max(width, height));
            width = Math.Max(1, (int)(width * scale));
            height = Math.Max(1, (int)(height * scale));
        }
        var plan = new AnimationRenderPlan(model, width, height);
        string output = Path.GetFullPath(request.Output);
        Directory.CreateDirectory(request.Format == AnimationExportFormat.Png ? output : Path.GetDirectoryName(output)!);
        using var gpu = GpuDevice.Create();
        using var renderer = new SceneRenderer(gpu);
        using var scene = new AnimationRenderScene(session, renderer, request, cancellationToken: cancellationToken);
        var clock = Stopwatch.StartNew();
        long lastReport = -100, completed = 0;
        void Report(byte[] pixels)
        {
            completed++;
            if (progress is null || (clock.ElapsedMilliseconds - lastReport < 100 && completed < plan.FrameCount)) return;
            lastReport = clock.ElapsedMilliseconds;
            double fps = completed / Math.Max(0.001, clock.Elapsed.TotalSeconds);
            progress(new AnimationExportProgress(completed, plan.FrameCount, fps, TimeSpan.FromSeconds((plan.FrameCount - completed) / fps), Thumbnail(pixels, width, height)));
        }
        void Render(long first, long count, Action<long, byte[]> write) => renderer.RenderOffline(width, height, first, count,
            n => scene.Prepare(plan.TicksAt(n)), _ => scene.Draw(), (n, pixels) =>
            {
                if (request.Format != AnimationExportFormat.ProRes && (request.Format != AnimationExportFormat.Png || !request.Transparent)) Composite(pixels);
                write(n, pixels);
                Report(pixels);
            }, cancellationToken, request.FinalRender is not null ? FinalOptions(request) : null,
            (_, samples, pixels) =>
            {
                if (progress is null || clock.ElapsedMilliseconds - lastReport < 100) return;
                lastReport = clock.ElapsedMilliseconds;
                double fraction = completed + (double)samples / request.FinalRender!.Samples;
                double fps = fraction / Math.Max(.001, clock.Elapsed.TotalSeconds);
                progress(new AnimationExportProgress(completed, plan.FrameCount, fps,
                    TimeSpan.FromSeconds((plan.FrameCount - fraction) / Math.Max(.001, fps)), Thumbnail(pixels, width, height), samples, request.FinalRender.Samples));
            });
        if (request.Format == AnimationExportFormat.Png)
        {
            using var sequence = new AnimationPngSequence(plan, output, Identity(request, saved, library, session));
            var missing = sequence.MissingFrames(cancellationToken);
            completed = plan.FrameCount - missing.Count;
            // Tramos consecutivos: los cuadros que ya estaban no vuelven a pintarse ni codificarse.
            for (int i = 0; i < missing.Count;)
            {
                int end = i + 1;
                while (end < missing.Count && missing[end] == missing[end - 1] + 1) end++;
                Render(missing[i], end - i, (n, pixels) => sequence.Write(n, pixels, cancellationToken));
                i = end;
            }
            return;
        }
        if (request.Format == AnimationExportFormat.Rodaje)
        {
            string video = Path.Combine(Path.GetDirectoryName(output)!, "video");
            Directory.CreateDirectory(video);
            int shot = 0;
            foreach (var segment in plan.Shots)
            {
                string path = Path.Combine(video, "plano_" + (++shot).ToString("D2", CultureInfo.InvariantCulture) + ".mp4");
                using var writer = new AnimationMp4Writer(path, width, height, plan.Rate.Num, plan.Rate.Den);
                Render(segment.FirstFrame, segment.FrameCount, (_, pixels) => writer.WriteFrame(pixels));
                cancellationToken.ThrowIfCancellationRequested();
                writer.Complete();
            }
            var project = AnimationRodaje.Create(model, plan, Path.GetFileNameWithoutExtension(output));
            string json = ProjectSerializer.Serialize(project);
            _ = ProjectSerializer.Deserialize(json);
            cancellationToken.ThrowIfCancellationRequested();
            AnimationPngSequence.AtomicWrite(output, Encoding.UTF8.GetBytes(json));
            return;
        }
        if (request.Format is AnimationExportFormat.ProRes or AnimationExportFormat.Av1)
        {
            var executable = AnimationRodajeFormats.Locate(out string? problem) ?? throw new InvalidOperationException(problem);
            if (executable.ProbeEncoder(AnimationRodajeFormats.Encoder(request.Format).Id) is { } failure) throw new InvalidOperationException(failure);
            var sinkRequest = AnimationRodajeFormats.Request(request, plan);
            using var sink = new Rodaje.Media.Export.FfmpegPipeSink(executable);
            sink.Start(sinkRequest, cancellationToken);
            Render(0, plan.FrameCount, (n, pixels) =>
            {
                byte[] rgba = AnimationRodajeFormats.ToRgba(pixels);
                sink.WriteVideo(new Rodaje.Media.Export.ExportVideoFrame(n, sinkRequest.Video!, rgba, width * 4), cancellationToken);
            });
            sink.Complete(cancellationToken);
            return;
        }
        if (request.Format == AnimationExportFormat.Gif)
        {
            using var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var gif = new AnimationGifWriter(stream, width, height);
            Render(0, plan.FrameCount, (_, pixels) => gif.WriteFrame(pixels));
        }
        else
        {
            using var writer = new AnimationMp4Writer(output, width, height, plan.Rate.Num, plan.Rate.Den, request.Format == AnimationExportFormat.Hevc);
            Render(0, plan.FrameCount, (_, pixels) => writer.WriteFrame(pixels));
            cancellationToken.ThrowIfCancellationRequested();
            writer.Complete();
        }
    }

    private static string Identity(AnimationExportRequest request, byte[] saved, LibrarySet library, EditorSession session)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(saved);
        hash.AppendData(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{request.Mechanics}|{request.Trails}|{request.Transparent}|{string.Join(',', (request.Camera ?? []).Select(v => v.ToString("R", CultureInfo.InvariantCulture)))}")));
        var catalog = session.Views.Catalog;
        if (request.FinalRender is { } final)
            hash.AppendData(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture,
                $"A4-v2|{final.Samples}|{final.Exposure:R}|{final.EnvironmentStrength:R}|{final.EnvironmentRotation:R}|{final.Shadows}|{final.AmbientOcclusion}|{final.ShadowPlane}|{final.GroundY:R}")));
        var files = session.Views.Circuit.Components.Select(c => catalog.Get(c.DefinitionId).File)
            .Concat(new[] { catalog.Find("Protoboard_830")?.File, catalog.Find("Protoboard_400")?.File })
            .Concat(library.Scan.Packages.SelectMany(p => p.Manifest.Items
                .Where(i => i.File is not null && i.OtherKind is "component" or "part" or "material" or "commercial-table")
                .Select(i => LibrarySet.Inside(p.Directory, i.File!))))
            .Where(f => f is not null).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        foreach (string? file in files)
        {
            string path = Path.Combine(request.Library, file!);
            if (File.Exists(path)) hash.AppendData(SHA256.HashData(File.ReadAllBytes(path)));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void Composite(byte[] pixels)
    {
        for (int p = 0; p < pixels.Length; p += 4)
        {
            int background = (255 - pixels[p + 3]) * 32 / 255;
            for (int c = 0; c < 3; c++) pixels[p + c] = (byte)Math.Min(255, pixels[p + c] + background);
            pixels[p + 3] = 255;
        }
    }

    private static byte[] Thumbnail(byte[] pixels, int width, int height)
    {
        int w = Math.Min(160, width), h = Math.Max(1, height * w / width);
        var small = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++) pixels.AsSpan(((y * height / h) * width + x * width / w) * 4, 4).CopyTo(small.AsSpan((y * w + x) * 4));
        return PngWriter.Encode(small, w, h);
    }
}
