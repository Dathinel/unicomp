// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Net;
using System.Text;
using Rodaje.App.Services.Shortcuts;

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

    /// <summary>
    /// La hoja de atajos imprimible (Ayuda › Hoja de atajos): un HTML autocontenido con las teclas vigentes del
    /// <paramref name="registry"/> (las de fábrica más los cambios de la persona), una tabla por grupo.
    /// </summary>
    public static string ToHtml(ShortcutRegistry registry, string subtitle)
    {
        ArgumentNullException.ThrowIfNull(registry);
        var html = new StringBuilder();
        html.Append("<!DOCTYPE html>\n<html lang=\"es\">\n<head>\n<meta charset=\"utf-8\">\n");
        html.Append("<title>Atajos de Unicomp</title>\n<style>\n");
        html.Append("body{font-family:Segoe UI,sans-serif;max-width:44em;margin:2em auto;padding:0 1em;color:#1b1b1b}\n");
        html.Append("h1{font-size:1.4em;margin-bottom:.2em}p.sub{color:#666;margin-top:0}\n");
        html.Append("h2{font-size:1em;margin:1.4em 0 .3em;border-bottom:1px solid #ccc;padding-bottom:.2em}\n");
        html.Append("table{border-collapse:collapse;width:100%}td{padding:.15em .5em .15em 0;vertical-align:top}\n");
        html.Append("td.k{white-space:nowrap;font-family:Consolas,monospace;text-align:right}\n");
        html.Append("@media print{body{margin:0}}\n</style>\n</head>\n<body>\n");
        html.Append("<h1>Atajos de Unicomp</h1>\n<p class=\"sub\">").Append(WebUtility.HtmlEncode(subtitle)).Append("</p>\n");

        foreach (string group in ShortcutGroups.Order)
        {
            var rows = registry.Actions.Where(a => a.Group == group).Select(a => (a.Label, Keys: registry.GetKeys(a.Id))).ToList();
            if (rows.Count == 0)
            {
                continue;
            }

            html.Append("<h2>").Append(WebUtility.HtmlEncode(ShortcutGroups.Display(group))).Append("</h2>\n<table>\n");
            foreach ((string label, IReadOnlyList<KeyChord> keys) in rows)
            {
                html.Append("<tr><td>").Append(WebUtility.HtmlEncode(label)).Append("</td><td class=\"k\">")
                    .Append(WebUtility.HtmlEncode(keys.Count == 0 ? "—" : string.Join(", ", keys.Select(k => k.ToString())))).Append("</td></tr>\n");
            }

            html.Append("</table>\n");
        }

        html.Append("</body>\n</html>\n");
        return html.ToString();
    }
}
