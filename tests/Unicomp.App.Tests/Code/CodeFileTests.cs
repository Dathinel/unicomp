// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using Unicomp.App.Views.Code.Logic;
using Unicomp.Core.Code;

namespace Unicomp.App.Tests.Code;

public sealed class CodeFileTests
{
    [Theory]
    [InlineData("escribir")]
    [InlineData("rehacer")]
    [InlineData("rama")]
    [InlineData("recargar")]
    public async Task La_marca_guardada_pertenece_al_texto_escrito(string action)
    {
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        byte[] written = [];
        var document = new CodeDocument("A");
        var file = new CodeFile("prueba.ino", document, write: (_, bytes) =>
        {
            entered.SetResult();
            if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("No se liberó el escritor de prueba.");
            written = bytes;
        });
        file.Editing.SetCaret(1);
        file.Editing.Type("B");
        var saving = file.SaveAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            switch (action)
            {
                case "escribir": file.Editing.Type("C"); break;
                case "rehacer": document.Undo(out _); document.Redo(out _); break;
                case "rama": document.Undo(out _); document.Insert(1, "C"); break;
                case "recargar": document.Reset("X"); break;
            }
        }
        finally { release.Set(); await saving; }
        Assert.Equal("AB", Encoding.UTF8.GetString(written));
        Assert.Equal(action != "rehacer", document.Modified);
        if (action == "escribir")
        {
            document.Undo(out _);
            Assert.Equal("AB", document.Text);
            Assert.False(document.Modified);
        }
        if (action == "recargar")
        {
            document.Insert(1, "Y");
            document.Undo(out _);
            Assert.Equal("X", document.Text);
            Assert.True(document.Modified);
        }
    }

    [Fact]
    public async Task Un_fallo_no_mueve_la_marca_y_el_reintento_guarda()
    {
        var document = new CodeDocument("A");
        document.Insert(1, "B");
        bool fail = true;
        var file = new CodeFile("prueba.ino", document, write: (_, _) =>
        {
            if (fail) throw new IOException("Fallo de escritura controlado.");
        });
        await Assert.ThrowsAsync<IOException>(file.SaveAsync);
        Assert.True(document.Modified);
        document.Undo(out _);
        Assert.False(document.Modified);
        document.Redo(out _);
        fail = false;
        await file.SaveAsync();
        Assert.False(document.Modified);
    }
}
