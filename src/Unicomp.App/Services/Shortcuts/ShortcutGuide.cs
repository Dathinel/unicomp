using System.Text;

namespace Unicomp.App.Services.Shortcuts;

/// <summary>
/// La guía de atajos (<c>docs/guia/atajos.md</c>) generada desde <see cref="ShortcutCatalog.All"/>, así nunca se
/// desincroniza de la app. <c>ShortcutGuideTests</c> comprueba que la del repositorio sea exactamente <see cref="ToMarkdown"/>.
/// </summary>
public static class ShortcutGuide
{
    /// <summary>Dónde vive la guía en el repositorio, relativo a su raíz.</summary>
    public const string GuidePath = "docs/guia/atajos.md";

    /// <summary>La guía entera en Markdown, con saltos de línea LF.</summary>
    public static string ToMarkdown()
    {
        var md = new StringBuilder();
        md.Append("# Atajos de teclado\n\n");
        md.Append("<!-- Generado desde el catálogo de atajos de la app (ShortcutGuide.ToMarkdown); no se edita a mano. ");
        md.Append("Para regenerarlo: UNICOMP_ESCRIBIR_ATAJOS=1 y la prueba ShortcutGuideTests. -->\n\n");
        md.Append("Cada menú muestra su tecla junto a la acción y los botones la llevan en su pista. **Ayuda › Atajos** (F1) abre la lista con búsqueda. ");
        md.Append("Espacio, Intro y las flechas solo actúan con el foco en el lienzo (un clic en él se lo da); mientras se escribe en un cuadro de texto solo pasan Esc y, de Archivo, Ver, Simular y Ayuda, las combinaciones con Ctrl o con tecla de función; en una lista, Supr y las combinaciones con Ctrl. ");
        md.Append("Los cambios de la persona se guardan en `atajos.json` junto a los ajustes.\n");

        foreach (string group in ShortcutGroups.Order)
        {
            md.Append("\n## ").Append(ShortcutGroups.Display(group)).Append("\n\n| Acción | Tecla |\n|---|---|\n");
            var unbound = new List<string>();
            foreach (ShortcutAction action in ShortcutCatalog.All.Where(a => a.Group == group))
            {
                if (action.DefaultKeys.Count == 0)
                {
                    unbound.Add(action.Label);
                    continue;
                }

                md.Append("| ").Append(action.Label).Append(" | ").Append(string.Join(", ", action.DefaultKeys)).Append(" |\n");
            }

            if (unbound.Count > 0)
            {
                md.Append("\nSin tecla de fábrica: ").Append(string.Join(", ", unbound)).Append(".\n");
            }
        }

        return md.ToString();
    }
}
