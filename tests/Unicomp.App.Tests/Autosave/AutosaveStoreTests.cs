// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.IO.Compression;
using System.Text;
using Rodaje.App.Tests.Support;
using Unicomp.App.Services.Autosave;
using Unicomp.App.Views.Start.Logic;

namespace Unicomp.App.Tests.Autosave;

public sealed class AutosaveStoreTests
{
    [Fact]
    public void Copies_live_under_the_folder_and_two_files_with_the_same_name_do_not_collide()
    {
        using var dir = new TempDirectory();
        var store = new AutosaveStore(dir.File("autoguardado"));

        string a = store.PathFor(dir.File(@"a\montaje.unicomp"));
        string b = store.PathFor(dir.File(@"b\montaje.unicomp"));
        string unsaved = store.PathFor(null);

        Assert.All(new[] { a, b, unsaved }, p => Assert.StartsWith(store.Folder + Path.DirectorySeparatorChar, p, StringComparison.Ordinal));
        Assert.StartsWith("montaje-", Path.GetFileName(a), StringComparison.Ordinal);
        Assert.NotEqual(a, b);
        Assert.Equal(a, store.PathFor(dir.File(@"a\MONTAJE.unicomp")), ignoreCase: true);
        Assert.Equal("montaje-sin-guardar.unicomp", Path.GetFileName(unsaved));
    }

    [Fact]
    public void Write_is_atomic_and_newer_copy_is_offered_only_when_it_beats_the_document()
    {
        using var dir = new TempDirectory();
        var store = new AutosaveStore(dir.File("autoguardado"));
        string document = dir.File("mi montaje.unicomp");
        Assert.Null(store.NewerCopy(document));
        Assert.Null(store.NewerCopy(null));

        File.WriteAllText(document, "viejo");
        File.SetLastWriteTimeUtc(document, DateTime.UtcNow.AddMinutes(-5));
        store.Write(document, s => s.Write("copia"u8));
        store.Write(null, s => s.Write("sin guardar"u8));

        Assert.Empty(Directory.GetFiles(store.Folder, "*.tmp"));
        Assert.Equal("copia", File.ReadAllText(store.PathFor(document)));
        Assert.NotNull(store.NewerCopy(document));
        Assert.NotNull(store.NewerCopy(null));

        // Guardado desde otro programa después de la copia: la copia ya no vale.
        File.SetLastWriteTimeUtc(document, DateTime.UtcNow.AddMinutes(5));
        Assert.Null(store.NewerCopy(document));

        store.Discard(document);
        store.Discard(null);
        store.Discard(document);
        Assert.Empty(Directory.GetFiles(store.Folder));
    }

    [Fact]
    public void Recent_list_marks_missing_files_reads_thumbnails_and_recoverable_copies()
    {
        using var dir = new TempDirectory();
        var store = new AutosaveStore(dir.File("autoguardado"));
        string withThumbnail = dir.File("con miniatura.unicomp");
        using (var zip = new ZipArchive(File.Create(withThumbnail), ZipArchiveMode.Create))
        {
            using var entry = zip.CreateEntry("miniatura.png").Open();
            entry.Write("PNG"u8);
        }

        string broken = dir.File("roto.unicomp");
        File.WriteAllText(broken, "esto no es un zip");
        File.SetLastWriteTimeUtc(broken, DateTime.UtcNow.AddMinutes(-5));
        store.Write(broken, s => s.Write("copia"u8));
        string missing = dir.File("ya no está.unicomp");

        var entries = RecentList.Build([withThumbnail, broken, missing], store);

        Assert.Equal(["con miniatura", "roto", "ya no está"], entries.Select(e => e.Name));
        Assert.Equal([true, true, false], entries.Select(e => e.Exists));
        Assert.Equal("PNG", Encoding.ASCII.GetString(entries[0].Thumbnail!));
        Assert.Null(entries[1].Thumbnail);
        Assert.Null(entries[2].Thumbnail);
        Assert.Equal([false, true, false], entries.Select(e => e.Recoverable is not null));
    }

    [Fact]
    public void Held_copy_survives_later_writes_until_recovered_or_discarded()
    {
        using var dir = new TempDirectory();
        var store = new AutosaveStore(dir.File("autoguardado"));
        string document = dir.File("montaje.unicomp");
        File.WriteAllText(document, "viejo");
        File.SetLastWriteTimeUtc(document, DateTime.UtcNow.AddMinutes(-5));
        store.Write(document, s => s.Write("ofrecida"u8));

        // Al abrir se ofrece y se aparta; el temporizador sigue escribiendo lo editado después sin pisarla.
        store.Hold(document);
        store.Write(document, s => s.Write("editado despues"u8));
        Assert.Equal("ofrecida", File.ReadAllText(store.HeldPathFor(document)));
        Assert.Equal("editado despues", File.ReadAllText(store.PathFor(document)));
        Assert.NotNull(store.NewerCopy(document));

        // Recuperar: la apartada vuelve a ser la viva.
        Assert.Equal("ofrecida", File.ReadAllText(store.Restore(document)));
        Assert.False(File.Exists(store.HeldPathFor(document)));
        Assert.Equal("ofrecida", File.ReadAllText(store.PathFor(document)));

        // Descartar la oferta deja la viva; Discard se lleva las dos.
        store.Hold(document);
        store.Write(document, s => s.Write("viva"u8));
        store.DiscardHeld(document);
        Assert.False(File.Exists(store.HeldPathFor(document)));
        Assert.Equal("viva", File.ReadAllText(store.PathFor(document)));
        store.Hold(document);
        Assert.NotNull(store.NewerCopy(document));
        store.Discard(document);
        Assert.Empty(Directory.GetFiles(store.Folder));
        Assert.Null(store.NewerCopy(document));
    }

    [Fact]
    public void Interval_comes_from_the_minutes_setting_clamped_like_Normalize()
    {
        Assert.Equal(TimeSpan.FromMinutes(2), AutosaveStore.Interval(2));
        Assert.Equal(TimeSpan.FromMinutes(1), AutosaveStore.Interval(0));
        Assert.Equal(TimeSpan.FromMinutes(30), AutosaveStore.Interval(99));
    }
}
