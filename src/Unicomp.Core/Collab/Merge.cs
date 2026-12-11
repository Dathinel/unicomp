// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json.Nodes;

namespace Unicomp.Core.Collab;

public enum MergeChoice { Mine, Theirs }
public sealed record MergeConflict(string Id, string Message, JsonNode? Base, JsonNode? Mine, JsonNode? Theirs);

/// <summary>La propuesta nunca modifica las entradas. Aceptar solo se habilita después de resolver cada conflicto.</summary>
public sealed class MergeResult
{
    private readonly JsonNode? _base, _mine, _theirs;
    private readonly JsonNode? _working, _workingBase;
    private readonly bool _hasWorking;
    private readonly string _domain;
    private readonly Dictionary<string, MergeChoice> _choices = new(StringComparer.Ordinal);
    public JsonNode? Value { get; private set; }
    public List<MergeConflict> Conflicts { get; } = [];
    public List<string> Notices { get; } = [];
    public bool CanAccept => Conflicts.Count == 0;

    internal MergeResult(JsonNode? original, JsonNode? mine, JsonNode? theirs, string domain, JsonNode? working = null, bool hasWorking = false)
    {
        (_base, _mine, _theirs, _domain) = (original?.DeepClone(), mine?.DeepClone(), theirs?.DeepClone(), domain);
        Rebuild();
        if (hasWorking)
        {
            (_workingBase, _working, _hasWorking) = (Value?.DeepClone(), working?.DeepClone(), true);
            Rebuild();
        }
    }

    public void Resolve(string id, MergeChoice choice)
    {
        if (!Conflicts.Any(c => c.Id == id)) throw new KeyNotFoundException("No existe ese conflicto.");
        _choices[id] = choice;
        Rebuild();
    }

    private void Rebuild()
    {
        Conflicts.Clear(); Notices.Clear();
        Value = Merge.Walk(_base, _mine, _theirs, _domain, _choices, Conflicts, Notices);
        if (_hasWorking)
            Value = Merge.Walk(_workingBase, _working, Value, _domain + "/trabajo", _choices, Conflicts, Notices);
    }
}

/// <summary>Unión por identidad y propiedad; las listas sin identidad se tratan como un valor indivisible.</summary>
public static class Merge
{
    public static MergeResult Json(JsonNode? original, JsonNode? mine, JsonNode? theirs, string domain) => new(original, mine, theirs, domain);

    /// <summary>Un árbol proporcionado como null representa el borrado del documento.</summary>
    public static MergeResult Json(JsonNode? original, JsonNode? mine, JsonNode? theirs, string domain, JsonNode? working) => new(original, mine, theirs, domain, working, hasWorking: true);

    internal static JsonNode? Walk(JsonNode? b, JsonNode? m, JsonNode? t, string path, IReadOnlyDictionary<string, MergeChoice> choices, List<MergeConflict> conflicts, List<string> notices)
    {
        if (JsonNode.DeepEquals(m, t)) return m?.DeepClone();
        if (JsonNode.DeepEquals(b, m)) return t?.DeepClone();
        if (JsonNode.DeepEquals(b, t)) return m?.DeepClone();
        if (b is JsonObject bo && m is JsonObject mo && t is JsonObject to)
        {
            var value = new JsonObject();
            foreach (string key in bo.Select(p => p.Key).Concat(mo.Select(p => p.Key)).Concat(to.Select(p => p.Key)).Distinct(StringComparer.Ordinal))
            {
                // Las huellas son del conjunto final de archivos, nunca las de una de las ramas.
                if (key is "huellas" or "active") continue;
                var merged = Walk(bo[key], mo[key], to[key], path + "/" + Escape(key), choices, conflicts, notices);
                if (merged is not null || mo.ContainsKey(key) && to.ContainsKey(key)) value[key] = merged;
            }
            return value;
        }
        if (b is JsonArray ba && m is JsonArray ma && t is JsonArray ta && CanKey(ba) && CanKey(ma) && CanKey(ta))
        {
            var bm = Index(ba); var mm = Index(ma); var tm = Index(ta);
            var keys = bm.Keys.Concat(mm.Keys).Concat(tm.Keys).Distinct(StringComparer.Ordinal).ToList();
            var merged = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
            foreach (string key in keys)
            {
                var item = Walk(bm.GetValueOrDefault(key), mm.GetValueOrDefault(key), tm.GetValueOrDefault(key), path + "/" + Escape(key), choices, conflicts, notices);
                if (item is not null) merged.Add(key, item);
            }
            var common = bm.Keys.Where(k => mm.ContainsKey(k) && tm.ContainsKey(k)).ToHashSet(StringComparer.Ordinal);
            var orderB = bm.Keys.Where(common.Contains).ToList();
            var orderM = mm.Keys.Where(common.Contains).ToList();
            var orderT = tm.Keys.Where(common.Contains).ToList();
            var order = orderM;
            if (orderM.SequenceEqual(orderB)) order = orderT;
            else if (!orderT.SequenceEqual(orderB) && !orderM.SequenceEqual(orderT))
            {
                var chosen = Conflict(path + "/orden", "Ambos cambiaron el orden", ba, ma, ta, choices, conflicts);
                order = ((JsonArray)chosen!).Select(Key).Where(common.Contains).ToList();
            }
            // Inserciones en su hueco; fecha si existe, Id como desempate estable para archivos antiguos.
            var inserts = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            void Insertions(Dictionary<string, JsonNode?> side)
            {
                string after = "";
                foreach (string key in side.Keys)
                {
                    if (common.Contains(key)) { after = key; continue; }
                    if (!merged.ContainsKey(key)) continue;
                    if (!inserts.TryGetValue(after, out var list)) inserts[after] = list = [];
                    if (!list.Contains(key, StringComparer.Ordinal)) list.Add(key);
                }
            }
            Insertions(bm); Insertions(mm); Insertions(tm);
            var result = new JsonArray();
            var emitted = new HashSet<string>(StringComparer.Ordinal);
            void Emit(string key) { if (merged.TryGetValue(key, out var node) && emitted.Add(key)) result.Add(node); }
            void Gap(string key)
            {
                if (!inserts.TryGetValue(key, out var list)) return;
                if (list.Count > 1 && list.Any(k => !bm.ContainsKey(k) && mm.ContainsKey(k)) && list.Any(k => !bm.ContainsKey(k) && tm.ContainsKey(k)))
                    notices.Add($"{path}: inserciones en el mismo sitio, ordenadas por fecha e identificador.");
                // Solo se desempatan las cabezas disponibles; cada rama conserva su secuencia interna.
                var sequences = new[] { mm, tm }.Select(side => side.Keys.Where(list.Contains).ToList()).ToArray();
                var remaining = list.ToHashSet(StringComparer.Ordinal);
                while (remaining.Count > 0)
                {
                    var heads = remaining.Where(k => sequences.All(s => !s.Contains(k, StringComparer.Ordinal) || s.First(remaining.Contains) == k)).ToArray();
                    if (heads.Length == 0)
                    {
                        var chosen = Conflict(path + "/inserciones/" + Escape(key), "Ambos ordenaron las inserciones de forma incompatible", ba, ma, ta, choices, conflicts);
                        foreach (string item in ((JsonArray)chosen!).Select(Key).Where(remaining.Contains)) Emit(item);
                        foreach (string item in list.Where(remaining.Contains)) Emit(item);
                        break;
                    }
                    string next = heads.OrderBy(k => merged[k]["createdAt"]?.ToString() ?? "", StringComparer.Ordinal).ThenBy(k => k, StringComparer.Ordinal).First();
                    Emit(next); remaining.Remove(next);
                }
            }
            Gap("");
            foreach (string key in order) { Emit(key); Gap(key); }
            foreach (string key in keys) Emit(key);
            if (path.EndsWith("/keys", StringComparison.Ordinal))
                return new JsonArray(result.OrderBy(n => n!["time"]!.GetValue<long>()).Select(n => n!.DeepClone()).ToArray());
            return result;
        }
        return Conflict(path, m is null || t is null ? "Borrado frente a edición" : "La misma propiedad tiene dos valores", b, m, t, choices, conflicts);
    }

    private static JsonNode? Conflict(string path, string message, JsonNode? b, JsonNode? m, JsonNode? t, IReadOnlyDictionary<string, MergeChoice> choices, List<MergeConflict> conflicts)
    {
        if (choices.TryGetValue(path, out var choice)) return (choice == MergeChoice.Mine ? m : t)?.DeepClone();
        conflicts.Add(new(path, message, b?.DeepClone(), m?.DeepClone(), t?.DeepClone()));
        return m?.DeepClone();
    }

    private static string Escape(string key) => key.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);
    private static string Key(JsonNode? node)
    {
        if (node is not JsonObject obj) return "";
        if (obj["property"] is { } property) return "property:" + property + ":" + obj["index"];
        foreach (string key in new[] { "uid", "id", "reference", "name", "time" })
            if (obj[key] is JsonValue value) return key + ":" + value.ToJsonString();
        if (obj["path"] is { } p) return "path:" + p + ":" + obj["index"];
        if (obj["identity"]?["alias"] is { } alias) return "alias:" + alias.ToString().ToUpperInvariant();
        return "";
    }
    private static bool CanKey(JsonArray array) => array.All(n => Key(n).Length > 0) && array.Select(Key).Distinct(StringComparer.Ordinal).Count() == array.Count;
    private static Dictionary<string, JsonNode?> Index(JsonArray array) => array.ToDictionary(Key, n => n, StringComparer.Ordinal);

    public sealed record CodeResult(string Text, bool Clean);
    private sealed record Hunk(int Start, int Count, List<string> Lines);
    public static CodeResult Code(string original, string mine, string theirs)
    {
        ArgumentNullException.ThrowIfNull(original); ArgumentNullException.ThrowIfNull(mine); ArgumentNullException.ThrowIfNull(theirs);
        if (mine == theirs || original == theirs) return new(mine, true);
        if (original == mine) return new(theirs, true);
        var left = Hunks(original, mine); var right = Hunks(original, theirs);
        foreach (var a in left)
            foreach (var b in right)
                if (a.Start == b.Start || a.Start < b.Start + b.Count && b.Start < a.Start + a.Count)
                {
                    if (a.Start == b.Start && a.Count == b.Count && a.Lines.SequenceEqual(b.Lines)) continue;
                    return new($"<<<<<<< Mío\n{mine.TrimEnd('\n')}\n||||||| Base\n{original.TrimEnd('\n')}\n=======\n{theirs.TrimEnd('\n')}\n>>>>>>> Suyo\n", false);
                }
        var source = original.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n').Split('\n').ToList();
        if (original.Length == 0) source.Clear();
        var edits = left.Concat(right).DistinctBy(h => (h.Start, h.Count, string.Join('\n', h.Lines))).OrderByDescending(h => h.Start);
        foreach (var edit in edits) { source.RemoveRange(edit.Start, edit.Count); source.InsertRange(edit.Start, edit.Lines); }
        bool newline = mine.EndsWith('\n') == original.EndsWith('\n') ? theirs.EndsWith('\n') : mine.EndsWith('\n');
        return new(string.Join('\n', source) + (newline && source.Count > 0 ? "\n" : ""), true);
    }

    private static List<Hunk> Hunks(string before, string after)
    {
        var result = new List<Hunk>();
        int position = 0;
        Hunk? current = null;
        foreach (var line in ProjectDiff.Lines(before, after))
        {
            if (line.Kind == ' ') { if (current is not null) result.Add(current); current = null; position++; }
            else
            {
                current ??= new(position, 0, []);
                if (line.Kind == '-') { current = current with { Count = current.Count + 1 }; position++; }
                else current.Lines.Add(line.Text);
            }
        }
        if (current is not null) result.Add(current);
        return result;
    }
}
