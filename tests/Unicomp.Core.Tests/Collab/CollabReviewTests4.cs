// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using Unicomp.Core.Collab;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests.Collab;

/// <summary>Cuarta revisión de Devin sobre E1 y E2 (23-nov): lo de Core, cada prueba vista fallar con el código de antes del arreglo.</summary>
public sealed class CollabReviewTests4 : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "unicomp-e1r4-" + Guid.NewGuid().ToString("N"));
    private static readonly TeamIdentity Ana = TeamIdentity.From("Ana", null, null)!;

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private string Project()
    {
        string folder = Path.Combine(_root, Guid.NewGuid().ToString("N")[..8] + UnicompFolder.Extension);
        UnicompFolder.Save(folder, new Assembly(), null);
        return folder;
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void An_unreadable_lock_is_answered_at_once()
    {
        string folder = Project();
        Assert.Null(ProjectLock.Acquire(folder, Ana, "a", DateTimeOffset.Now));
        var file = new FileInfo(Path.Combine(folder, "equipo", "abierto-por.json"));
        var deny = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ReadData, AccessControlType.Deny);
        var security = file.GetAccessControl();
        security.AddAccessRule(deny);
        file.SetAccessControl(security);
        try
        {
            var clock = Stopwatch.StartNew();
            Assert.Null(ProjectLock.Read(folder));
            Assert.True(clock.ElapsedMilliseconds < 200, $"tardó {clock.ElapsedMilliseconds} ms");
        }
        finally
        {
            security.RemoveAccessRule(deny);
            file.SetAccessControl(security);
        }
    }

    [Fact]
    public async Task Opening_while_another_instance_saves_never_reads_a_mix()
    {
        string folder = Project();
        Assembly Version(string name, int boards)
        {
            var a = new Assembly { Notes = name };
            a.Circuit.Name = name;
            for (int i = 1; i < boards; i++) a.Layout3D.Boards.Add(a.Layout3D.Boards[0] with { });
            return a;
        }
        var first = Version("A", 1);
        var second = Version("B", 3);
        using var stop = new CancellationTokenSource();
        var saving = Task.Run(() =>
        {
            for (int i = 0; !stop.IsCancellationRequested && i < 2000; i++) UnicompFolder.Save(folder, i % 2 == 0 ? first : second, null);
        });
        try
        {
            for (int round = 0; round < 300; round++)
            {
                var back = UnicompFolder.Load(folder);
                Assert.Equal(back.Circuit.Name, back.Notes);
                Assert.Equal(back.Circuit.Name == "B" ? 3 : 1, back.Layout3D.Boards.Count);
            }
        }
        finally
        {
            stop.Cancel();
            await saving;
        }
    }

    [Fact]
    public void The_gitignore_also_leaves_out_the_save_lock_and_temporary_files()
    {
        string folder = Project();
        var lines = File.ReadAllLines(Path.Combine(folder, ".gitignore"));
        Assert.Contains(".unicomp-guardar.lock", lines);
        Assert.Contains("*.unicomp-tmp", lines);
    }

    [Fact]
    public void Save_as_onto_a_folder_another_instance_has_open_sees_its_holder()
    {
        string folder = Project();
        var now = DateTimeOffset.Now;
        Assert.Null(ProjectLock.Acquire(folder, Ana, "ana", now));
        Assert.Equal("Ana", ProjectLock.HeldByOther(folder, "luis", now)?.Alias);
        Assert.Null(ProjectLock.HeldByOther(folder, "ana", now));
        Assert.Null(ProjectLock.HeldByOther(folder, "luis", now.AddSeconds(120)));
        Assert.Null(ProjectLock.HeldByOther(Path.Combine(_root, "otra" + UnicompFolder.Extension), "luis", now));
    }
}
