// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests.Collab;

public sealed class CollabReviewTests9 : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "unicomp-e1r9-" + Guid.NewGuid().ToString("N") + UnicompFolder.Extension);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void N9_un_fuente_creado_por_un_guardado_fallido_se_elimina_en_el_siguiente(bool failsIndex)
    {
        const string sketch = "codigo/U1/sk/sk.ino", obsolete = "codigo/U1/sk/obsoleto.cpp", added = "codigo/U1/sk/nuevo.cpp";
        Save(sketch, obsolete);
        string index = Path.Combine(_folder, UnicompFolder.IndexFile);
        byte[] before = File.ReadAllBytes(index);
        Exception? failure;
        using (new FileStream(failsIndex ? index : Path.Combine(_folder, obsolete), FileMode.Open, FileAccess.Read, FileShare.Read))
            failure = Record.Exception(() => Save(sketch, added));
        Assert.True(failure is IOException or UnauthorizedAccessException);
        Assert.Equal(before, File.ReadAllBytes(index));
        Assert.True(File.Exists(Path.Combine(_folder, added)));
        string external = Path.Combine(_folder, "codigo/U1/sk/externo.h");
        File.WriteAllText(external, "// externo");
        Save(sketch);
        Assert.False(File.Exists(Path.Combine(_folder, added)));
        Assert.False(File.Exists(Path.Combine(_folder, obsolete)));
        Assert.Equal("// externo", File.ReadAllText(external));
        File.Delete(external);
        Assert.Contains(UnicompFolder.Read(_folder), e => e.Key == sketch);
        Assert.False(File.Exists(Path.Combine(_folder, ".unicomp-pendientes.json")));
    }

    [Fact]
    public void N9_el_primer_guardado_fallido_tambien_conserva_la_propiedad()
    {
        string index = Path.Combine(_folder, UnicompFolder.IndexFile);
        Directory.CreateDirectory(index); // Impide publicar el índice después de escribir los fuentes.
        string blocker = Path.Combine(index, ".bloqueo");
        File.WriteAllText(blocker, "Impide que la limpieza retire el directorio vacío.");
        var failure = Record.Exception(() => Save("codigo/U1/sk/nuevo.cpp"));
        Assert.True(failure is IOException or UnauthorizedAccessException);
        File.Delete(blocker);
        Directory.Delete(index);
        Save("codigo/U1/sk/sk.ino");
        Assert.False(File.Exists(Path.Combine(_folder, "codigo/U1/sk/nuevo.cpp")));
        Assert.Contains(UnicompFolder.Read(_folder), e => e.Key == "codigo/U1/sk/sk.ino");
    }

    [Theory]
    [InlineData("{roto")]
    [InlineData("null")]
    [InlineData("[\"codigo/../externo.h\"]")]
    public void N9_un_inventario_pendiente_ilegible_no_autoriza_a_escribir(string broken)
    {
        Save("codigo/U1/sk/sk.ino");
        string sketch = Path.Combine(_folder, "codigo/U1/sk/sk.ino");
        string index = Path.Combine(_folder, UnicompFolder.IndexFile);
        byte[] before = File.ReadAllBytes(index);
        File.WriteAllText(Path.Combine(_folder, ".unicomp-pendientes.json"), broken);
        Assert.Throws<InvalidDataException>(() => Save());
        Assert.True(File.Exists(sketch));
        Assert.Equal(before, File.ReadAllBytes(index));
    }

    private void Save(params string[] files) => UnicompFolder.Save(_folder, new Assembly(), null,
        files.ToDictionary(f => f, f => Encoding.UTF8.GetBytes("// " + f)));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }
}
