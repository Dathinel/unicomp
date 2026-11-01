using System.Text.Json;
using Unicomp.Core.Guides;

namespace Unicomp.App.Views.Catalog.Logic;

/// <summary>Qué guías de la carpeta de guías colocan un componente (la Ficha lo lista); una guía que no se puede leer se salta.</summary>
public static class GuideIndex
{
    public static IReadOnlyList<string> TitlesUsing(string directory, string definitionId)
    {
        if (!Directory.Exists(directory)) return [];
        var titles = new List<string>();
        foreach (string path in Directory.EnumerateFiles(directory, "*.json").Order(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var guide = GuideJson.ReadFile(path);
                if (guide.Steps.Any(s => s.DefinitionId == definitionId)) titles.Add(guide.Title);
            }
            catch (Exception ex) when (ex is IOException or JsonException or FormatException)
            {
            }
        }

        return titles;
    }
}
