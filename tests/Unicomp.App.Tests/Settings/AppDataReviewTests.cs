// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.App.Tests.Support;
using Unicomp.App.Services;

namespace Unicomp.App.Tests.Settings;

public sealed class AppDataReviewTests
{
    [Fact]
    public void Locked_destination_keeps_both_versions_and_reports_the_recovery_path()
    {
        using var dir = new TempDirectory();
        string path = dir.File("proyecto.unicomp");
        File.WriteAllText(path, "anterior");
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var error = Assert.Throws<IOException>(() => AppDataPaths.WriteAllTextAtomic(path, "nueva completa"));
            Assert.Equal("anterior", File.ReadAllText(path));
            string temp = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp"));
            Assert.Equal("nueva completa", File.ReadAllText(temp));
            Assert.Contains(temp, error.Message, StringComparison.Ordinal);
        }
        AppDataPaths.WriteAllTextAtomic(path, "siguiente");
        Assert.Equal("siguiente", File.ReadAllText(path));
    }

    [Fact]
    public void Save_cleans_only_old_guid_temporaries_of_this_destination()
    {
        using var dir = new TempDirectory();
        string path = dir.File("proyecto.unicomp");
        string old = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        string recent = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        string locked = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        string other = dir.File("otro.unicomp." + Guid.NewGuid().ToString("N") + ".tmp");
        string unrelated = path + ".notas.tmp";
        foreach (string file in new[] { old, recent, locked, other, unrelated })
        {
            File.WriteAllText(file, "conservar salvo huérfano antiguo");
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-2));
        }
        File.SetLastWriteTimeUtc(recent, DateTime.UtcNow);
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            AppDataPaths.WriteAllTextAtomic(path, "guardado");
        Assert.False(File.Exists(old));
        Assert.All(new[] { recent, locked, other, unrelated }, file => Assert.True(File.Exists(file)));
        Assert.Equal("guardado", File.ReadAllText(path));
    }
}
