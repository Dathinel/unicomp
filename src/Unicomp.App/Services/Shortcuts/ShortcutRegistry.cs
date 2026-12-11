// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.App.Services.Shortcuts;

namespace Unicomp.App.Services.Shortcuts;

/// <summary>Dos o más acciones con la misma combinación; la primera registrada es la que se lanza.</summary>
public sealed record ShortcutConflict(KeyChord Chord, IReadOnlyList<string> ActionIds);

/// <summary>
/// Catálogo de acciones y sus teclas: las de fábrica más los cambios de la persona. No ejecuta nada: eso lo hace
/// <see cref="ShortcutRouter"/>. Menús, botones y pistas leen de aquí la tecla que mostrar.
/// </summary>
public sealed class ShortcutRegistry
{
    private readonly List<ShortcutAction> _actions = [];
    private readonly Dictionary<string, ShortcutAction> _byId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, KeyChord[]> _overrides = new(StringComparer.Ordinal);
    private Dictionary<KeyChord, string>? _lookup;
    private Dictionary<KeyChord, List<string>>? _all;

    /// <summary>Cambió una tecla o el catálogo.</summary>
    public event EventHandler? Changed;

    public IReadOnlyList<ShortcutAction> Actions => _actions;

    /// <summary>Los cambios de la persona, por acción (lo que guarda <see cref="ShortcutStore"/>).</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<KeyChord>> Overrides =>
        _overrides.ToDictionary(o => o.Key, o => (IReadOnlyList<KeyChord>)o.Value, StringComparer.Ordinal);

    public void Register(ShortcutAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (!_byId.TryAdd(action.Id, action))
        {
            throw new InvalidOperationException($"La acción «{action.Id}» ya está registrada.");
        }

        _actions.Add(action);
        OnChanged();
    }

    public void RegisterRange(IEnumerable<ShortcutAction> actions)
    {
        ArgumentNullException.ThrowIfNull(actions);
        foreach (ShortcutAction action in actions)
        {
            Register(action);
        }
    }

    public ShortcutAction? Find(string actionId) => _byId.GetValueOrDefault(actionId);

    /// <summary>Las teclas de la acción, con los cambios de la persona; vacío si no existe o no tiene.</summary>
    public IReadOnlyList<KeyChord> GetKeys(string actionId) =>
        _overrides.TryGetValue(actionId, out KeyChord[]? custom) ? custom : Find(actionId)?.DefaultKeys ?? [];

    /// <summary>La primera tecla en español, para menús y botones («Ctrl+Z»), o vacío.</summary>
    public string GetKeyText(string actionId) => GetKeys(actionId) is [var first, ..] ? first.ToString() : "";

    /// <summary>«Guardar (Ctrl+S)» para las pistas de los botones; solo el texto si no hay tecla; vacío si no existe.</summary>
    public string Describe(string actionId)
    {
        if (Find(actionId) is not { } action)
        {
            return "";
        }

        string key = GetKeyText(actionId);
        return key.Length == 0 ? action.Label : $"{action.Label} ({key})";
    }

    public bool IsCustomized(string actionId) => _overrides.ContainsKey(actionId);

    /// <summary>La acción registrada que se lanza con esa combinación, o <c>null</c>.</summary>
    public string? FindAction(KeyChord chord)
    {
        _lookup ??= BuildLookup();
        return _lookup.GetValueOrDefault(chord);
    }

    /// <summary>Todas las acciones con esa combinación, en orden de registro (la de un contexto y la global pueden compartirla).</summary>
    public IReadOnlyList<string> FindActions(KeyChord chord)
    {
        if (_all is null)
        {
            _all = [];
            foreach (ShortcutAction action in _actions)
            {
                foreach (KeyChord key in GetKeys(action.Id))
                {
                    if (!_all.TryGetValue(key, out List<string>? list))
                    {
                        _all[key] = list = [];
                    }

                    list.Add(action.Id);
                }
            }
        }

        return _all.TryGetValue(chord, out List<string>? ids) ? ids : [];
    }

    /// <summary>Teclas repetidas dentro de un mismo contexto; una del boceto que tapa a una global no es conflicto.</summary>
    public IReadOnlyList<ShortcutConflict> FindConflicts()
    {
        var owners = new Dictionary<(KeyChord, string?), List<string>>();
        foreach (ShortcutAction action in _actions)
        {
            foreach (KeyChord chord in GetKeys(action.Id))
            {
                if (!owners.TryGetValue((chord, action.Context), out List<string>? list))
                {
                    owners[(chord, action.Context)] = list = [];
                }

                list.Add(action.Id);
            }
        }

        return [.. owners.Where(o => o.Value.Count > 1).Select(o => new ShortcutConflict(o.Key.Item1, o.Value))];
    }

    /// <summary>Deja a la acción con esas teclas (repetidas fuera); si son las de fábrica, borra el cambio.</summary>
    public void SetKeys(string actionId, IEnumerable<KeyChord> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (Find(actionId) is not { } action)
        {
            throw new ArgumentException($"No hay ninguna acción «{actionId}».", nameof(actionId));
        }

        KeyChord[] distinct = [.. keys.Distinct()];
        if (action.DefaultKeys.SequenceEqual(distinct))
        {
            _overrides.Remove(actionId);
        }
        else
        {
            _overrides[actionId] = distinct;
        }

        OnChanged();
    }

    /// <summary>Vuelve a las teclas de fábrica de la acción.</summary>
    public void Reset(string actionId)
    {
        if (_overrides.Remove(actionId))
        {
            OnChanged();
        }
    }

    public void ResetAll()
    {
        if (_overrides.Count > 0)
        {
            _overrides.Clear();
            OnChanged();
        }
    }

    /// <summary>Acciones cuyo texto, grupo o tecla contienen todas las palabras, sin mayúsculas ni tildes («mayus s» da Ctrl+Mayús+S).</summary>
    public IEnumerable<ShortcutAction> Search(string? text)
    {
        string[] words = KeyNames.Fold(text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0)
        {
            return _actions;
        }

        return _actions.Where(action =>
        {
            string haystack = KeyNames.Fold($"{action.Label} {ShortcutGroups.Display(action.Group)} {string.Join(' ', GetKeys(action.Id))}");
            return words.All(w => haystack.Contains(w, StringComparison.Ordinal));
        });
    }

    private Dictionary<KeyChord, string> BuildLookup()
    {
        var lookup = new Dictionary<KeyChord, string>();
        foreach (ShortcutAction action in _actions)
        {
            foreach (KeyChord chord in GetKeys(action.Id))
            {
                lookup.TryAdd(chord, action.Id);
            }
        }

        return lookup;
    }

    private void OnChanged()
    {
        _lookup = null;
        _all = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
