// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using Unicomp.Core.Code;
using Unicomp.Core.Code.MicroPython;

namespace Unicomp.Core.Tests.Code.MicroPython;

public class ReplConsoleTests
{
    [Fact]
    public void Intro_manda_la_linea_con_retorno_y_la_guarda_sin_repetir()
    {
        var console = new ReplConsole();
        Assert.Equal("print(1)\r", Encoding.UTF8.GetString(console.Submit("print(1)")));
        console.Submit("print(1)");
        console.Submit("");
        console.Submit("x = 2");
        Assert.Equal(["print(1)", "x = 2"], console.History);
    }

    [Fact]
    public void Flechas_recorren_el_historial_y_vuelven_a_lo_que_se_escribia()
    {
        var console = new ReplConsole();
        console.Submit("uno");
        console.Submit("dos");
        Assert.Equal("dos", console.Previous("medio"));
        Assert.Equal("uno", console.Previous("dos"));
        Assert.Equal("uno", console.Previous("uno"));
        Assert.Equal("dos", console.Next("uno"));
        Assert.Equal("medio", console.Next("dos"));
        Assert.Equal("medio", console.Next("medio"));
    }

    [Fact]
    public void Tab_Ctrl_C_y_Ctrl_D_son_los_bytes_del_REPL()
    {
        Assert.Equal("machine.P\t", Encoding.UTF8.GetString(ReplConsole.Tab("machine.P")));
        Assert.Equal([3], ReplConsole.Interrupt);
        Assert.Equal([4], ReplConsole.SoftReset);
    }

    [Fact]
    public void El_historial_tiene_tope()
    {
        var console = new ReplConsole();
        for (int i = 0; i < ReplConsole.MaxHistory + 20; i++) console.Submit("x" + i);
        Assert.Equal(ReplConsole.MaxHistory, console.History.Count);
        Assert.Equal("x20", console.History[0]);
    }

    [Fact]
    public void Los_py_son_codigo_del_proyecto_con_main_py_primero()
    {
        string folder = Path.Combine(Path.GetTempPath(), "unicomp-py-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "util.py"), "X = 1\n");
            File.WriteAllText(Path.Combine(folder, "main.py"), "import util\n");
            File.WriteAllText(Path.Combine(folder, "notas.txt"), "n");
            Assert.True(MicroPythonProject.IsProject(folder));
            Assert.Equal(["main.py", "util.py"], SketchFiles.CodeFiles(folder).Select(Path.GetFileName));
            File.WriteAllText(Path.Combine(folder, "folder.ino"), "void setup(){}");
            Assert.False(MicroPythonProject.IsProject(folder));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Un_proyecto_nuevo_trae_main_py_con_una_plantilla_que_compila_en_python()
    {
        string folder = Path.Combine(Path.GetTempPath(), "unicomp-py-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            MicroPythonProject.Create(folder);
            string text = File.ReadAllText(Path.Combine(folder, "main.py"));
            Assert.Contains("from machine import Pin", text, StringComparison.Ordinal);
            Assert.True(MicroPythonProject.IsProject(folder));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }
}
