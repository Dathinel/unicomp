// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using System.Text.Json.Serialization;
using Rodaje.App.Services.Shortcuts;

namespace Unicomp.App.Services.Shortcuts;

/// <summary>
/// Guarda los cambios de atajos de la persona en <c>atajos.json</c> (teclas en el formato estable «Ctrl+Shift+Z»). Solo
/// las diferencias con los de fábrica, así un atajo nuevo de fábrica llega solo. Mismo patrón que <c>SettingsStore</c>.
/// </summary>
public sealed class ShortcutStore(string path)
{
    public const string FileName = "atajos.json";
    public const int CurrentVersion = 1;

    private string? _written;

    public static string DefaultPath => System.IO.Path.Combine(AppDataPaths.Root, FileName);

    public string Path { get; } = System.IO.Path.GetFullPath(path);

    /// <summary>
    /// Aplica al registro los cambios guardados. Devuelve <c>null</c> si todo fue bien (o no había archivo); si estaba
    /// dañado, lo aparta como <c>atajos.dañado.json</c> y devuelve el aviso en español.
    /// </summary>
    public string? Load(ShortcutRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        if (!File.Exists(Path))
        {
            return null;
        }

        try
        {
            string text = File.ReadAllText(Path);
            ShortcutFile? file = JsonSerializer.Deserialize(text, ShortcutJsonContext.Default.ShortcutFile);
            if (file?.Actions is not null)
            {
                registry.ResetAll();
                foreach ((string id, List<string>? texts) in file.Actions)
                {
                    if (registry.Find(id) is not null)
                    {
                        registry.SetKeys(id, (texts ?? []).Select(t => KeyChord.TryParse(t, out KeyChord chord) ? chord : (KeyChord?)null).OfType<KeyChord>());
                    }
                }

                _written = text;
                return null;
            }
        }
        catch (JsonException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"No se pudieron leer los atajos personalizados ({Notifications.ErrorText.Of(ex)}); se usan los de fábrica.";
        }

        string? aside = AppDataPaths.SetAside(Path, ".dañado");
        return "El archivo de atajos personalizados estaba dañado; se usan los de fábrica" + (aside is null ? "." : $" y el archivo quedó en {aside}.");
    }

    /// <summary>Escribe las diferencias si cambiaron; sin cambios y sin archivo, no crea nada.</summary>
    public void Save(ShortcutRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        var file = new ShortcutFile();
        foreach ((string id, IReadOnlyList<KeyChord> keys) in registry.Overrides.OrderBy(o => o.Key, StringComparer.Ordinal))
        {
            file.Actions[id] = [.. keys.Select(k => k.ToInvariantString())];
        }

        string text = JsonSerializer.Serialize(file, ShortcutJsonContext.Default.ShortcutFile);
        if (text == _written || (_written is null && file.Actions.Count == 0 && !File.Exists(Path)))
        {
            return;
        }

        AppDataPaths.WriteAllTextAtomic(Path, text);
        _written = text;
    }
}

internal sealed class ShortcutFile
{
    public int Version { get; set; } = ShortcutStore.CurrentVersion;

    public Dictionary<string, List<string>> Actions { get; set; } = new(StringComparer.Ordinal);
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ShortcutFile))]
internal sealed partial class ShortcutJsonContext : JsonSerializerContext;
