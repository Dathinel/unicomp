// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Security.AccessControl;
using System.Security.Principal;
using Unicomp.Core.Collab;
using Unicomp.Core.Editor;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests.Collab;

/// <summary>Tercera revisión de Devin sobre E1 y E2 (22-nov): lo de Core, cada prueba vista fallar con el código de antes del arreglo.</summary>
public sealed class CollabReviewTests3 : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "unicomp-e1r3-" + Guid.NewGuid().ToString("N"));
    private static readonly TeamIdentity Ana = TeamIdentity.From("Ana", null, null)!;
    private static readonly TeamIdentity Luis = TeamIdentity.From("Luis", null, null)!;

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
    public async Task Two_instances_taking_the_lock_at_once_never_both_win()
    {
        var now = DateTimeOffset.Now;
        for (int round = 0; round < 60; round++)
        {
            string folder = Project();
            using var start = new Barrier(2);
            ProjectLockInfo? Take(TeamIdentity who, string instance)
            {
                start.SignalAndWait();
                return ProjectLock.Acquire(folder, who, instance, now);
            }
            var a = Task.Run(() => Take(Ana, "a"));
            var b = Task.Run(() => Take(Luis, "b"));
            var results = await Task.WhenAll(a, b);
            Assert.Equal(1, results.Count(r => r is null));
            Assert.Equal(results[0] is null ? "a" : "b", ProjectLock.Read(folder)?.Instance);
        }
    }

    [Fact]
    public async Task Two_saves_of_the_project_at_once_do_not_mix_their_files()
    {
        string folder = Project();
        Assembly Version(string name, int boards)
        {
            var a = new Assembly();
            a.Circuit.Name = name;
            for (int i = 1; i < boards; i++) a.Layout3D.Boards.Add(a.Layout3D.Boards[0] with { });
            a.Notes = name;
            return a;
        }
        var first = Version("A", 1);
        var second = Version("B", 3);
        for (int round = 0; round < 400; round++)
        {
            using var start = new Barrier(2);
            var a = Task.Run(() => { start.SignalAndWait(); UnicompFolder.Save(folder, first, null); });
            var b = Task.Run(() => { start.SignalAndWait(); UnicompFolder.Save(folder, second, null); });
            await Task.WhenAll(a, b);
            var back = UnicompFolder.Load(folder);
            Assert.Equal(back.Circuit.Name == "A" ? 1 : 3, back.Layout3D.Boards.Count);
            Assert.Equal(back.Circuit.Name, back.Notes);
        }
    }

    [Fact]
    public void Saving_without_the_guide_loaded_keeps_the_guide_of_the_file()
    {
        var assembly = new Assembly { GuidePath = Path.Combine(_root, "no-esta.json"), GuideStep = 3 };
        byte[] zip;
        using (var memory = new MemoryStream())
        {
            UnicompFile.Save(memory, assembly, null);
            zip = memory.ToArray();
        }
        var session = new EditorSession(EstacionMeteoTests.Catalog);
        using (var stream = new MemoryStream(zip)) session.Load(stream);
        Assert.Null(session.Guide);
        using var saved = new MemoryStream();
        session.Save(saved, null);
        saved.Position = 0;
        var back = UnicompFile.Load(saved);
        Assert.Equal((assembly.GuidePath, 3), (back.GuidePath, back.GuideStep));
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void A_lock_file_that_cannot_be_read_counts_as_unknown_instead_of_throwing()
    {
        string folder = Project();
        Assert.Null(ProjectLock.Acquire(folder, Ana, "a", DateTimeOffset.Now));
        var file = new FileInfo(Path.Combine(folder, "equipo", "abierto-por.json"));
        var me = WindowsIdentity.GetCurrent().User!;
        var deny = new FileSystemAccessRule(me, FileSystemRights.ReadData, AccessControlType.Deny);
        var security = file.GetAccessControl();
        security.AddAccessRule(deny);
        file.SetAccessControl(security);
        try
        {
            Assert.Null(ProjectLock.Read(folder));
        }
        finally
        {
            security.RemoveAccessRule(deny);
            file.SetAccessControl(security);
        }
    }
}
