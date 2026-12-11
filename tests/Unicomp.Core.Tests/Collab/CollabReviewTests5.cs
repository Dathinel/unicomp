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

/// <summary>Quinta revisión de Devin sobre E1 y E2 (23-nov): abrir sin el cerrojo de escritura y escribir con paciencia. Vistas fallar antes del arreglo.</summary>
public sealed class CollabReviewTests5 : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "unicomp-e1r5-" + Guid.NewGuid().ToString("N"));
    private static readonly TeamIdentity Ana = TeamIdentity.From("Ana", null, null)!;

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private string Project(string name = "A")
    {
        string folder = Path.Combine(_root, Guid.NewGuid().ToString("N")[..8] + UnicompFolder.Extension);
        var a = new Assembly();
        a.Circuit.Name = name;
        UnicompFolder.Save(folder, a, null);
        return folder;
    }

    [Fact]
    public void Opening_does_not_wait_for_the_lock_of_writers_when_nobody_is_writing()
    {
        string folder = Project();
        using var held = new FileStream(Path.Combine(folder, ".unicomp-guardar.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var clock = Stopwatch.StartNew();
        Assert.Equal("A", UnicompFolder.Load(folder).Circuit.Name);
        Assert.True(clock.ElapsedMilliseconds < 1000, $"tardó {clock.ElapsedMilliseconds} ms");
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void A_project_in_a_read_only_folder_opens_and_nothing_is_created()
    {
        string folder = Project();
        var before = Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories).Order().ToList();
        var dir = new DirectoryInfo(folder);
        var deny = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.CreateFiles | FileSystemRights.CreateDirectories | FileSystemRights.WriteData,
            InheritanceFlags.None, PropagationFlags.None, AccessControlType.Deny);
        var security = dir.GetAccessControl();
        security.AddAccessRule(deny);
        dir.SetAccessControl(security);
        try
        {
            Assert.Equal("A", UnicompFolder.Load(folder).Circuit.Name);
        }
        finally
        {
            security.RemoveAccessRule(deny);
            dir.SetAccessControl(security);
        }
        Assert.Equal(before, Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories).Order().ToList());
    }

    [Fact]
    public async Task Writing_waits_for_a_reader_that_holds_the_file_for_a_while()
    {
        string folder = Project();
        ProjectComments.Change(folder, f => f.Add(CommentAnchor.Project, "Proyecto", "uno", Ana, DateTimeOffset.Now));
        using var reader = new FileStream(Path.Combine(folder, "equipo", "comentarios.json"), FileMode.Open, FileAccess.Read, FileShare.Read);
        using var writing = new ManualResetEventSlim();
        int released = 0;
        var release = Task.Factory.StartNew(() =>
        {
            try
            {
                Assert.True(writing.Wait(TimeSpan.FromSeconds(30)));
                // Un hilo dedicado libera al lector aun cuando el pool esté saturado por las demás pruebas.
                Thread.Sleep(1500);
            }
            finally { Volatile.Write(ref released, 1); reader.Dispose(); }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            ProjectComments.Change(folder, f =>
            {
                writing.Set();
                return f.Add(CommentAnchor.Project, "Proyecto", "dos", Ana, DateTimeOffset.Now);
            });
            Assert.Equal(1, Volatile.Read(ref released));
        }
        finally { writing.Set(); await release; }
        Assert.Equal(2, ProjectComments.Load(folder).Threads.Count);
    }
}
