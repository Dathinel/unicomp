// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using Unicomp.App.Services.Chaos;
using Unicomp.App.Services.Notifications;
using Unicomp.Core.Guides;
using Unicomp.Core.Serialization;

namespace Unicomp.App.Tests.Notifications;

/// <summary>
/// Modo caos, semilla 1 (pasos 60 y 159): abrir una guía o un montaje con el JSON cortado avisaba con el mensaje en inglés de
/// System.Text.Json. La causa va en español; lo que ya está en español se queda como está.
/// </summary>
public sealed class ErrorTextTests
{
    private static Exception Thrown(Action act)
    {
        try
        {
            act();
        }
        catch (Exception ex)
        {
            return ex;
        }

        throw new InvalidOperationException("no lanzó");
    }

    public static TheoryData<string> Broken() => new()
    {
        "{\"title\": \"Guía rota\", \"steps\": [ {\"do\": ",
        "{\"version\": 5, \"circuit\": {\"components\": [",
        "\u0000\u0001",
        "",
    };

    [Theory]
    [MemberData(nameof(Broken))]
    public void Broken_json_is_explained_in_spanish(string json)
    {
        foreach (Exception ex in new[] { Thrown(() => GuideJson.Read(json)), Thrown(() => AssemblyJson.Read(json)) })
        {
            string text = ErrorText.Of(ex);
            Assert.False(ChaosChecks.LooksEnglish(text), $"{ex.GetType().Name}: {text}");
            Assert.NotEmpty(text);
        }
    }

    [Fact]
    public void Io_errors_are_explained_in_spanish()
    {
        string missing = Path.Combine(Path.GetTempPath(), "no-existe-" + Guid.NewGuid().ToString("N"), "montaje.unicomp");
        var cases = new[]
        {
            Thrown(() => File.ReadAllBytes(missing)),
            Thrown(() => File.ReadAllBytes(Path.Combine(Path.GetTempPath(), "no-existe-" + Guid.NewGuid().ToString("N") + ".unicomp"))),
            Thrown(() => UnicompFile.Load(new MemoryStream([1, 2, 3, 4]))),
            Thrown(() => UnicompFile.Load(new MemoryStream())),
            new UnauthorizedAccessException("Access to the path 'C:\\x' is denied."),
            new IOException("The process cannot access the file 'C:\\x' because it is being used by another process.", unchecked((int)0x80070020)),
            new IOException("There is not enough space on the disk.", unchecked((int)0x80070070)),
            new PathTooLongException(),
            new FormatException("Input string was not in a correct format."),
        };
        foreach (Exception ex in cases)
        {
            string text = ErrorText.Of(ex);
            Assert.False(ChaosChecks.LooksEnglish(text), $"{ex.GetType().Name}: {text}");
        }
    }

    [Fact]
    public void Spanish_messages_stay_as_they_are()
    {
        Assert.Equal("montaje.json versión 95; esta app lee hasta la 5.", ErrorText.Of(new JsonException("montaje.json versión 95; esta app lee hasta la 5.")));
        Assert.Equal("La carpeta no es un proyecto de Unicomp: falta unicomp.json.", ErrorText.Of(new FileNotFoundException("La carpeta no es un proyecto de Unicomp: falta unicomp.json.")));
    }
}
