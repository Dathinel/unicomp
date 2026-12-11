// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests.Collab;

/// <summary>Octava revisión de E1/E2: lecturas incompletas y guardados que deben poder reintentarse.</summary>
public sealed class CollabReviewTests8 : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "unicomp-e1r8-" + Guid.NewGuid().ToString("N"));
    private const string Sketch = "codigo/U1/sk/sk.ino";
    private const string Header = "codigo/U1/sk/pines.h";

    private string Saved(string name, params string[] sources)
    {
        string folder = Path.Combine(_root, name + UnicompFolder.Extension);
        UnicompFolder.Save(folder, new Assembly { Notes = name }, null,
            sources.ToDictionary(s => s, s => Encoding.UTF8.GetBytes("// " + name + " " + s)));
        return folder;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void N2_un_fuente_adelantado_no_autoriza_una_mezcla(bool git)
    {
        string a = Saved("A", Sketch), b = Saved("B", Sketch, Header);
        if (git) Directory.CreateDirectory(Path.Combine(a, ".git"));
        File.Copy(Path.Combine(b, Header), Path.Combine(a, Header));
        var error = Assert.Throws<ProjectMismatchException>(() => UnicompFolder.Read(a));
        Assert.Contains(Header, error.Files);
        // La decisión explícita conserva el archivo externo y el siguiente guardado lo inventaría.
        var accepted = UnicompFolder.Read(a, acceptDisk: true);
        Assert.Contains(accepted, e => e.Key == Header);
        UnicompFolder.Write(a, accepted);
        Assert.Contains(UnicompFolder.Read(a), e => e.Key == Header);
    }

    [Fact]
    public void N2_un_fuente_pendiente_de_borrar_no_resucita_sin_confirmacion()
    {
        string a = Saved("A", Sketch, Header);
        byte[] obsolete = File.ReadAllBytes(Path.Combine(a, Header));
        UnicompFolder.Save(a, new Assembly { Notes = "B" }, null,
            new Dictionary<string, byte[]> { [Sketch] = Encoding.UTF8.GetBytes("// B") });
        // Simula que la sincronización recibió el índice nuevo antes del borrado.
        File.WriteAllBytes(Path.Combine(a, Header), obsolete);
        var error = Assert.Throws<ProjectMismatchException>(() => UnicompFolder.Read(a));
        Assert.Contains(Header, error.Files);
    }

    [Theory]
    [InlineData("{roto")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"huellas\": null}")]
    [InlineData("{\"huellas\": []}")]
    public void N3_un_indice_ilegible_no_da_permiso_para_borrar_fuentes_externos(string broken)
    {
        string folder = Saved("A", Sketch);
        File.WriteAllText(Path.Combine(folder, Header), "// externo");
        File.WriteAllText(Path.Combine(folder, UnicompFolder.IndexFile), broken);
        byte[] sketch = File.ReadAllBytes(Path.Combine(folder, Sketch));
        Assert.Throws<InvalidDataException>(() => UnicompFolder.Save(folder, new Assembly(), null));
        Assert.Equal("// externo", File.ReadAllText(Path.Combine(folder, Header)));
        Assert.Equal(broken, File.ReadAllText(Path.Combine(folder, UnicompFolder.IndexFile)));
        Assert.Equal(sketch, File.ReadAllBytes(Path.Combine(folder, Sketch)));
    }

    [Fact]
    public void N4_reintentar_un_borrado_fallido_elimina_el_fuente_obsoleto()
    {
        string folder = Saved("A", Sketch, Header);
        string obsolete = Path.Combine(folder, Header);
        byte[] index = File.ReadAllBytes(Path.Combine(folder, UnicompFolder.IndexFile));
        using (new FileStream(obsolete, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<IOException>(() => UnicompFolder.Save(folder, new Assembly { Notes = "B" }, null));
        Assert.Equal(index, File.ReadAllBytes(Path.Combine(folder, UnicompFolder.IndexFile)));
        UnicompFolder.Save(folder, new Assembly { Notes = "B" }, null);
        Assert.False(File.Exists(obsolete));
        Assert.DoesNotContain(UnicompFolder.Read(folder), e => e.Key == Header);
    }

    [Fact]
    public void N5_renombrar_solo_mayusculas_permite_abrir_y_volver_a_guardar()
    {
        string folder = Saved("A", Sketch, Header);
        string renamed = "codigo/U1/sk/Pines.h";
        File.Move(Path.Combine(folder, Header), Path.Combine(folder, renamed));
        var entries = UnicompFolder.Read(folder);
        Assert.Single(entries, e => e.Key.Equals(Header, StringComparison.OrdinalIgnoreCase));
        UnicompFolder.Write(folder, entries);
        Assert.Single(UnicompFolder.Read(folder), e => e.Key.Equals(Header, StringComparison.OrdinalIgnoreCase));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
