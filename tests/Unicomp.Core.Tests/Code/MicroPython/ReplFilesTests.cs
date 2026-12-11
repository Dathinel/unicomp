// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using Unicomp.Core.Code.MicroPython;

namespace Unicomp.Core.Tests.Code.MicroPython;

/// <summary>Revisión ucrev4: bajar no da por bueno lo que llega dañado y subir no deja cortado el archivo de antes.</summary>
public class ReplFilesTests
{
    private static ReplFiles Files(FakeReplDevice device)
    {
        var repl = new RawRepl(device) { Timeout = 1 };
        repl.Enter();
        return new ReplFiles(repl);
    }

    // Un micro que tiene «hello» (5 bytes) y contesta a stat, a ilistdir y a la lectura con lo que se le dé.
    private static FakeReplDevice Holding(string read) => new(code =>
        code.Contains("os.stat", StringComparison.Ordinal) ? ("5\r\n", "")
        : code.Contains("ilistdir", StringComparison.Ordinal) ? ("0\t5\thola.txt\r\n", "")
        : code.Contains("hexlify", StringComparison.Ordinal) ? (read, "")
        : ("", ""));

    [Fact]
    public void Bajar_un_archivo_limpio_lo_da_entero_y_lo_que_imprime_de_fondo_el_micro_no_se_mezcla()
    {
        var progress = new List<double>();
        Assert.Equal("hello"u8.ToArray(), Files(Holding(":68656c\r\n1234\r\n:6c6f\r\n=5\r\n")).Get("/hola.txt", progress.Add));
        Assert.Equal(1, progress[^1]);
        // El avance llega mientras bajan los datos, no solo al final.
        Assert.Contains(progress, p => p > 0 && p < 1);
    }

    [Theory]
    [InlineData(":68656c6c\r\n=5\r\n")]          // falta un byte
    [InlineData(":68656c\r\n:6c6\r\n=5\r\n")]     // una línea de longitud impar
    [InlineData(":68656c\r\n:6x6f\r\n=5\r\n")]    // una cifra que no es hexadecimal
    [InlineData(":68656c6c6f\r\n")]               // no llegó el total
    public void Bajar_algo_dañado_o_incompleto_es_un_error_y_no_un_archivo_cortado(string read)
    {
        Assert.Throws<ReplException>(() => Files(Holding(read)).Get("/hola.txt"));
    }

    // Revisión de R4, N1: lo que imprime de fondo el micro durante el stat no puede dar una FormatException que cierre la App.
    [Fact]
    public void El_tamaño_con_ruido_de_fondo_se_lee_y_sin_tamaño_es_un_error_del_REPL()
    {
        static FakeReplDevice Stat(string stat) => new(code =>
            code.Contains("os.stat", StringComparison.Ordinal) ? (stat, "")
            : code.Contains("hexlify", StringComparison.Ordinal) ? (":68656c6c6f\r\n=5\r\n", "")
            : ("", ""));
        Assert.Equal("hello"u8.ToArray(), Files(Stat("temp: 23\r\n5\r\n")).Get("/hola.txt"));
        Assert.Throws<ReplException>(() => Files(Stat("temp: 23\r\n")).Get("/hola.txt"));
        Assert.Throws<ReplException>(() => Files(Stat("99999999999999999999999\r\n")).Get("/hola.txt"));
    }

    [Fact]
    public void Subir_escribe_en_un_temporal_crea_las_carpetas_y_renombra_al_final()
    {
        var device = new FakeReplDevice(_ => ("", ""));
        Files(device).Put("/src/sub/util.py", "VALOR = 42\n");
        string all = string.Join("\n---\n", device.Programs);
        Assert.Contains("os.mkdir(d)", all, StringComparison.Ordinal);
        Assert.Contains("['/src', '/src/sub']", all, StringComparison.Ordinal);
        Assert.DoesNotContain("open('/src/sub/util.py'", all, StringComparison.Ordinal);
        Assert.Contains("open('/src/sub/util.py.part', 'wb')", all, StringComparison.Ordinal);
        Assert.Contains("os.rename('/src/sub/util.py.part', '/src/sub/util.py')", device.Programs[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void Si_falla_un_trozo_el_archivo_de_antes_no_se_toca_y_el_temporal_se_borra()
    {
        int chunks = 0;
        var device = new FakeReplDevice(code => code.StartsWith("w(a(", StringComparison.Ordinal) && ++chunks == 2 ? ("", "OSError: [Errno 28] ENOSPC\r\n") : ("", ""));
        var files = Files(device);
        files.UploadChunk = 4;
        var e = Assert.Throws<ReplException>(() => files.Put("/main.py", "print('una version nueva')\n"));
        Assert.Contains("ENOSPC", e.Message, StringComparison.Ordinal);
        string all = string.Join("\n---\n", device.Programs);
        Assert.DoesNotContain("open('/main.py'", all, StringComparison.Ordinal);
        Assert.DoesNotContain("os.rename", all, StringComparison.Ordinal);
        Assert.Contains("os.remove('/main.py.part')", device.Programs[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void Los_py_de_lib_y_src_son_del_proyecto_y_suben_con_el()
    {
        string folder = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "py-lib-" + Guid.NewGuid().ToString("N"));
        try
        {
            MicroPythonProject.Create(folder);
            foreach (string f in new[] { "lib/sensores.py", "lib/notas.txt", "src/util.py", "otra/nada.py" })
            {
                string path = Path.Combine(folder, f.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "x = 1\n");
            }

            var names = Unicomp.Core.Code.SketchFiles.CodeFiles(folder).Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')).ToList();
            Assert.Equal(["main.py", "lib/sensores.py", "src/util.py"], names);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Un_archivo_vacio_tambien_sube()
    {
        var device = new FakeReplDevice(_ => ("", ""));
        Files(device).Put("/vacio.txt", Encoding.UTF8.GetBytes(""));
        Assert.Contains("os.rename('/vacio.txt.part', '/vacio.txt')", device.Programs[^1], StringComparison.Ordinal);
    }
}
