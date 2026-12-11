// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.RegularExpressions;
using System.Xml.Linq;
using Unicomp.App.Services.Shortcuts;
using Unicomp.App.Tests.Theme;

namespace Unicomp.App.Tests.Shell;

/// <summary>Barra de herramientas de diseno.md §3.3 (A6): solo glifos, y cada botón con nombre accesible y pista (del registro por su Tag, fija en el XAML o puesta por su nombre en el código).</summary>
public sealed class ToolbarTests
{
    [Theory]
    [InlineData("mode.hand")]
    [InlineData("view.pinLabels")]
    public void Canvas_actions_have_an_implementation(string id)
    {
        string code = File.ReadAllText(Path.Combine(NoLooseColorsTest.AppDirectory(), "Shell", "MainWindow.Actions.cs"));
        Assert.Contains($"case \"{id}\":", code, StringComparison.Ordinal);
    }

    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly Regex ToolStyle = new("Tool(Toggle)?ButtonStyle|ToolTabStyle", RegexOptions.CultureInvariant);

    [Fact]
    public void Every_tool_button_is_an_icon_with_a_name_and_a_tooltip()
    {
        string shell = Path.Combine(NoLooseColorsTest.AppDirectory(), "Shell");
        string code = string.Concat(Directory.EnumerateFiles(shell, "MainWindow*.cs").Select(File.ReadAllText));
        ShortcutRegistry registry = ShortcutCatalog.CreateRegistry();
        var buttons = XElement.Load(Path.Combine(shell, "MainWindow.xaml")).Descendants()
            .Where(e => ToolStyle.IsMatch((string?)e.Attribute("Style") ?? string.Empty))
            .ToList();
        Assert.True(buttons.Count >= 20, $"solo {buttons.Count} botones de herramienta");
        Assert.All(buttons, button =>
        {
            string who = (string?)button.Attribute(X + "Name") ?? (string?)button.Attribute("Tag") ?? button.Name.LocalName;
            string? content = (string?)button.Attribute("Content");
            Assert.True(content is null || content.StartsWith("{StaticResource ", StringComparison.Ordinal), $"{who}: botón con texto «{content}»");
            Assert.False(string.IsNullOrWhiteSpace((string?)button.Attribute("AutomationProperties.Name")), $"{who}: sin AutomationProperties.Name");
            bool tooltip = button.Attribute("ToolTipService.ToolTip") is not null
                || ((string?)button.Attribute("Tag") is { } id && registry.Find(id) is not null)
                || ((string?)button.Attribute(X + "Name") is { } name && code.Contains($"SetToolTip({name},", StringComparison.Ordinal));
            Assert.True(tooltip, $"{who}: sin pista");
        });
    }
}
