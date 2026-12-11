// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Unicomp.App.Services.Thumbnails;
using Unicomp.Core.Animation;

namespace Unicomp.App.Services.Animation;

internal sealed partial class AnimationPngSequence : IDisposable
{
    private readonly string _folder;
    private readonly string _journal;
    private readonly AnimationRenderPlan _plan;
    private readonly AnimationPngJournal _state;
    private readonly FileStream _lock;

    public AnimationPngSequence(AnimationRenderPlan plan, string folder, string identity)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        _plan = plan;
        _folder = Path.GetFullPath(folder);
        Directory.CreateDirectory(_folder);
        _journal = Path.Combine(_folder, ".unicomp-render.json");
        _lock = new FileStream(Path.Combine(_folder, ".unicomp-render.lock"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        try
        {
            string settings = string.Create(CultureInfo.InvariantCulture, $"1|{identity}|{plan.Width}|{plan.Height}|{plan.Start}|{plan.FrameCount}|{plan.Rate.Num}|{plan.Rate.Den}");
            string signature = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(settings)));
            if (File.Exists(_journal))
            {
                if (new FileInfo(_journal).Length > 128L * 1024 * 1024) throw new InvalidDataException("El registro de cuadros es demasiado grande.");
                _state = JsonSerializer.Deserialize(File.ReadAllText(_journal), AnimationPngJson.Default.AnimationPngJournal)
                    ?? throw new InvalidDataException("El registro de cuadros está vacío.");
                if (_state.Signature != signature) throw new InvalidOperationException("Esta carpeta contiene otro render. Elige otra carpeta o reanuda el trabajo original.");
                if (_state.Frames is null || _state.Frames.Keys.Any(n => n < 0 || n >= plan.FrameCount)) throw new InvalidDataException("El registro de cuadros está dañado.");
            }
            else
            {
                if (Directory.EnumerateFiles(_folder, "cuadro_*.png").Any()) throw new InvalidOperationException("La carpeta ya contiene imágenes sin registro de render; elige otra para conservarlas.");
                _state = new AnimationPngJournal { Signature = signature };
                Save();
            }
        }
        catch { _lock.Dispose(); throw; }
    }

    public string PathOf(long frame) => Path.Combine(_folder, "cuadro_" + (frame + 1).ToString("D6", CultureInfo.InvariantCulture) + ".png");

    public IReadOnlyList<long> MissingFrames(CancellationToken cancellationToken)
    {
        var missing = new List<long>();
        for (long n = 0; n < _plan.FrameCount; n++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string path = PathOf(n);
            bool valid = false;
            if (_state.Frames.TryGetValue(n, out string? hash) && File.Exists(path))
            {
                using var input = File.OpenRead(path);
                valid = hash == Convert.ToHexString(SHA256.HashData(input));
            }
            if (!valid) missing.Add(n);
        }
        return missing;
    }

    public void Write(long frame, byte[] pixels, CancellationToken cancellationToken)
    {
        _ = _plan.TicksAt(frame);
        ArgumentNullException.ThrowIfNull(pixels);
        if (pixels.Length != checked(_plan.Width * _plan.Height * 4)) throw new ArgumentException("El cuadro PNG tiene un tamaño incorrecto.", nameof(pixels));
        cancellationToken.ThrowIfCancellationRequested();
        byte[] png = PngWriter.Encode(pixels, _plan.Width, _plan.Height);
        cancellationToken.ThrowIfCancellationRequested();
        AtomicWrite(PathOf(frame), png);
        _state.Frames[frame] = Convert.ToHexString(SHA256.HashData(png));
        Save();
    }

    private void Save() => AtomicWrite(_journal, JsonSerializer.SerializeToUtf8Bytes(_state, AnimationPngJson.Default.AnimationPngJournal));

    internal static void AtomicWrite(string path, byte[] bytes)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + ".tmp";
        bool owned = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { owned = true; stream.Write(bytes); stream.Flush(flushToDisk: true); }
            File.Move(temp, path, overwrite: true);
        }
        finally { if (owned) File.Delete(temp); }
    }

    public static void Run(AnimationRenderPlan plan, string folder, string identity, Func<long, byte[]> render, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(render);
        using var sequence = new AnimationPngSequence(plan, folder, identity);
        foreach (long n in sequence.MissingFrames(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            sequence.Write(n, render(plan.TicksAt(n)), cancellationToken);
        }
    }

    public void Dispose() => _lock.Dispose();
}

internal sealed class AnimationPngJournal
{
    public string Signature { get; set; } = "";
    public Dictionary<long, string> Frames { get; set; } = [];
}

[JsonSerializable(typeof(AnimationPngJournal))]
internal sealed partial class AnimationPngJson : JsonSerializerContext;
