// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.Packages;
using Rodaje.Packages.Download;

namespace Unicomp.Core.Catalog;

/// <summary>Instalación atómica de contenido y cliente del índice firmado de Unicomp.</summary>
public sealed class LibraryPackages
{
    public const long MaxBytes = 64L << 20;
    public PackageLocations Locations { get; }
    public PackageInstaller Installer { get; }

    public LibraryPackages(PackageLocations locations)
    {
        Locations = locations ?? throw new ArgumentNullException(nameof(locations));
        Installer = new PackageInstaller(locations, "unicomp", new InstallLimits { MaxTotalBytes = MaxBytes }, LibrarySet.ReadOptions)
        {
            ValidateContent = Validate,
        };
    }

    private static void Validate(InstalledPackage package)
    {
        if (package.Manifest.Kind != PackageKind.Content) throw new InvalidDataException("Esta biblioteca solo admite contenido, nunca módulos ejecutables.");
        foreach (var file in Directory.EnumerateFiles(package.Directory, "*", SearchOption.AllDirectories))
        {
            string extension = Path.GetExtension(file).ToLowerInvariant();
            if (Path.GetFileName(file) != "LICENSE" && extension is not (".json" or ".glb" or ".png" or ".pieza" or ".brep" or ".md" or ".txt"))
                throw new InvalidDataException($"El paquete contiene un archivo no permitido: {Path.GetFileName(file)}.");
        }
        try { _ = LibrarySet.ReadComponents(package); }
        catch (System.Text.Json.JsonException ex) { throw new InvalidDataException("El catálogo del paquete no es válido: " + ex.Message, ex); }
    }

    public InstallResult InstallFile(string path, string? expectedSha256 = null, CancellationToken cancellationToken = default)
    {
        if (new FileInfo(path).Length > MaxBytes) throw new InvalidDataException("El paquete supera 64 MB.");
        return Installer.Install(path, expectedSha256, cancellationToken: cancellationToken);
    }

    public async Task<InstallResult> InstallAsync(GitHubReleaseDownloader downloader, string id, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(downloader);
        var index = await downloader.GetIndexAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        var expected = index.Latest(id, PackageVersion.Parse("0.1.0"), IndexEntryKind.Content);
        if (expected is null || expected.Size > MaxBytes)
            throw new InvalidDataException("El índice no ofrece ese paquete de contenido de hasta 64 MB.");
        var entry = new CatalogEntry(id, PackageKind.Content, id, "", new Uri("https://github.com/Dathinel/unicomp-catalogo"), ["unicomp"], []);
        var downloaded = await downloader.DownloadAsync(entry, progress, cancellationToken).ConfigureAwait(false);
        if (new FileInfo(downloaded.Path).Length > MaxBytes) throw new InvalidDataException("El paquete supera 64 MB.");
        return Installer.Install(downloaded.Path, downloaded.ExpectedSha256, beforeCommit: manifest =>
        {
            if (manifest.Id != id || manifest.Version != expected.Version)
                throw new InvalidDataException("El manifiesto no corresponde al paquete y versión del índice firmado.");
        }, cancellationToken: cancellationToken);
    }
}
