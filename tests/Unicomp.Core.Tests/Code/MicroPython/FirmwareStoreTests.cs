// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Net;
using System.Security.Cryptography;
using Unicomp.Core.Code.MicroPython;
using Unicomp.Core.Progress;

namespace Unicomp.Core.Tests.Code.MicroPython;

public sealed class FirmwareStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(AppContext.BaseDirectory, "unicomp-fw-" + Guid.NewGuid().ToString("N")[..8]);
    private static readonly byte[] Data = [.. Enumerable.Range(0, 300_000).Select(i => (byte)(i * 31 + 7))];

    private static FirmwarePackage Package(byte[] data) =>
        new("fake", "FAKE_BOARD", "9.9", new Uri("https://example.test/FAKE.bin"), "FAKE.bin", Convert.ToHexString(SHA256.HashData(data)), data.Length, "MIT", 0x1000, 1);

    private static FirmwareStore Store(string folder, byte[] served, string? extra = null) =>
        new(folder, extra, () => new HttpClient(new Fixed(served)));

    private sealed class Fixed(byte[] body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
    }

    private sealed class Recorder : IOperationReporter
    {
        public List<string> Phases { get; } = [];

        public List<double> Advances { get; } = [];

        public CancellationToken Cancellation => CancellationToken.None;

        public void Phase(string key) => Phases.Add(key);

        public void Advance(double fractionInPhase) => Advances.Add(fractionInPhase);

        public void Activity() { }

        public void Detail(string text) { }

        public void Replan(string group, IReadOnlyList<ProgressPhase> phases) { }
    }

    [Fact]
    public async Task Instalar_baja_comprueba_el_SHA_y_deja_el_archivo_con_progreso_creciente()
    {
        var package = Package(Data);
        var store = Store(_root, Data);
        Assert.False(store.IsInstalled(package));
        var rec = new Recorder();
        string path = await store.InstallAsync(package, rec);
        Assert.Equal(Data, await File.ReadAllBytesAsync(path));
        Assert.True(store.IsInstalled(package));
        Assert.Equal(["download", "verify", "save"], rec.Phases);
        Assert.True(rec.Advances.Count >= 2);
        Assert.Equal(rec.Advances.Order(), rec.Advances);
        Assert.Equal(1, rec.Advances[^1], 6);
        Assert.Empty(Directory.GetFiles(_root, "*.part"));
    }

    [Fact]
    public async Task Un_archivo_con_otro_SHA_no_se_instala_ni_deja_restos()
    {
        var package = Package(Data);
        var bad = (byte[])Data.Clone();
        bad[1000] ^= 0xFF;
        var store = Store(_root, bad);
        var e = await Assert.ThrowsAsync<InvalidDataException>(() => store.InstallAsync(package));
        Assert.Contains("SHA-256", e.Message, StringComparison.Ordinal);
        Assert.False(store.IsInstalled(package));
        Assert.Empty(Directory.GetFiles(_root));
    }

    [Fact]
    public void Un_archivo_instalado_pero_cambiado_deja_de_contar_como_instalado()
    {
        var package = Package(Data);
        Directory.CreateDirectory(_root);
        string path = Path.Combine(_root, package.FileName);
        File.WriteAllBytes(path, Data);
        var store = new FirmwareStore(_root);
        Assert.Equal(path, store.Find(package));
        var tampered = (byte[])Data.Clone();
        tampered[5]++;
        File.WriteAllBytes(path, tampered);
        Assert.Null(store.Find(package));
    }

    [Fact]
    public void La_carpeta_de_desarrollo_se_lee_sin_copiarla()
    {
        var package = Package(Data);
        string dev = Path.Combine(_root, "dev");
        Directory.CreateDirectory(dev);
        File.WriteAllBytes(Path.Combine(dev, package.FileName), Data);
        var store = new FirmwareStore(Path.Combine(_root, "user"), dev);
        Assert.Equal(Path.Combine(dev, package.FileName), store.Find(package));
    }

    [Fact]
    public void La_flash_lleva_el_firmware_en_su_desplazamiento_y_0xFF_en_el_resto()
    {
        var package = Package(Data);
        Directory.CreateDirectory(_root);
        File.WriteAllBytes(Path.Combine(_root, package.FileName), Data);
        var store = new FirmwareStore(_root);
        string image = store.BuildFlashImage(package, Path.Combine(_root, "img"));
        byte[] flash = File.ReadAllBytes(image);
        Assert.Equal(1024 * 1024, flash.Length);
        Assert.All(flash.Take(0x1000), b => Assert.Equal(0xFF, b));
        Assert.Equal(Data, flash.Skip(0x1000).Take(Data.Length));
        Assert.All(flash.Skip(0x1000 + Data.Length), b => Assert.Equal(0xFF, b));
    }

    [Fact]
    public void FindUsesCachedFingerprintUntilSizeOrTimestampChanges()
    {
        var package = Package(Data);
        Directory.CreateDirectory(_root);
        string path = Path.Combine(_root, package.FileName);
        File.WriteAllBytes(path, Data);
        var store = new FirmwareStore(_root);
        Assert.Equal(path, store.Find(package));
        using (var blocked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Equal(path, store.Find(package));
        Assert.Null(store.Find(package with { Sha256 = new string('0', 64) }));

        DateTime stamp = File.GetLastWriteTimeUtc(path);
        var tampered = (byte[])Data.Clone();
        tampered[5]++;
        File.WriteAllBytes(path, tampered);
        File.SetLastWriteTimeUtc(path, stamp.AddSeconds(2));
        Assert.Null(store.Find(package));
        File.WriteAllBytes(path, Data);
        File.SetLastWriteTimeUtc(path, stamp.AddSeconds(4));
        Assert.Equal(path, store.Find(package));
        File.WriteAllBytes(path, [1]);
        File.SetLastWriteTimeUtc(path, stamp.AddSeconds(4));
        Assert.Null(store.Find(package));
    }

    [Fact]
    public async Task ConcurrentFlashBuildsPublishCompleteImageWhileOldImageIsRead()
    {
        var package = Package(Data);
        Directory.CreateDirectory(_root);
        File.WriteAllBytes(Path.Combine(_root, package.FileName), Data);
        string destination = Path.Combine(_root, "img");
        Directory.CreateDirectory(destination);
        string target = Path.Combine(destination, $"{package.Id}-{package.Version}-{package.FlashMiB}mb.bin");
        File.WriteAllBytes(target, new byte[1024 * 1024]);
        File.SetLastWriteTimeUtc(target, DateTime.UtcNow.AddDays(-1));
        using var oldImage = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var start = new Barrier(2);
        Task<string> Build() => Task.Run(() =>
        {
            Assert.True(start.SignalAndWait(TimeSpan.FromSeconds(10)));
            return new FirmwareStore(_root).BuildFlashImage(package, destination);
        });
        string[] images = await Task.WhenAll(Build(), Build());
        Assert.All(images, image => Assert.Equal(target, image));
        byte[] flash = await File.ReadAllBytesAsync(target);
        Assert.Equal(1024 * 1024, flash.Length);
        Assert.All(flash.Take(package.FlashOffset), b => Assert.Equal(0xFF, b));
        Assert.Equal(Data, flash.Skip(package.FlashOffset).Take(Data.Length));
        Assert.All(flash.Skip(package.FlashOffset + Data.Length), b => Assert.Equal(0xFF, b));
        Assert.Equal(0, oldImage.ReadByte());
        Assert.Single(Directory.GetFiles(destination));
    }

    [Fact]
    public void El_paquete_de_ESP32_trae_el_SHA_de_la_version_estable_y_su_licencia()
    {
        var p = FirmwareCatalog.Esp32Generic;
        Assert.Equal("ESP32_GENERIC", p.Board);
        Assert.Equal(64, p.Sha256.Length);
        Assert.Equal("MIT", p.License);
        Assert.Equal("micropython.org", p.Url.Host);
        Assert.Equal(0x1000, p.FlashOffset);
        Assert.Same(p, FirmwareCatalog.Find("micropython-esp32-generic"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }
}
