// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;

namespace Unicomp.Core.Animation;

/// <summary>Una clave concreta: el objeto, el canal (propiedad e índice) y el tick. Es lo que guarda la selección de la hoja de claves.</summary>
public readonly record struct KeyRef(string Target, string Property, int Index, long Time);

/// <summary>Una clave copiada: el canal, cuánto después de la primera copiada cae (ticks) y la clave.</summary>
public sealed record ClipKey(string Target, string Property, int Index, long Offset, AnimKey Key);

/// <summary>
/// Las ediciones de la animación con las reglas de Blender (ronda A1): insertar, reemplazar, borrar, mover y escalar claves en el
/// tiempo, tipos de interpolación y de manejador, marcadores y cámaras. Todo opera sobre el <see cref="AnimationModel"/> y deja los
/// manejadores al día (<see cref="FCurveEvaluator.RecalculateHandles"/>); deshacer lo pone <see cref="Sync.CircuitViews.EditAnimation"/>.
/// Probado contra <c>keyframe_points.insert</c>, <c>remove</c> y las transformaciones de Blender 5.1 (<c>build\blender-edicion.py</c>).
/// </summary>
public static class AnimationEdit
{
    public static AnimChannel? Channel(AnimationModel model, string target, string property, int index)
    {
        ArgumentNullException.ThrowIfNull(model);
        foreach (var action in model.Actions)
        {
            if (action.Target != target) continue;
            foreach (var channel in action.Channels) if (channel.Property == property && channel.Index == index) return channel;
        }
        return null;
    }

    public static AnimAction? ActionOf(AnimationModel model, string target) => model.Actions.Find(a => a.Target == target);

    /// <summary>El canal, y su acción si hacía falta, creados en orden estable (propiedad e índice) para que el JSON no baile.</summary>
    public static AnimChannel EnsureChannel(AnimationModel model, string target, string property, int index)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentException.ThrowIfNullOrEmpty(target);
        ArgumentException.ThrowIfNullOrEmpty(property);
        if (index is < 0 or > AnimationModel.MaxChannelIndex) throw new ArgumentOutOfRangeException(nameof(index), $"El índice de canal va de 0 a {AnimationModel.MaxChannelIndex}.");
        var action = ActionOf(model, target);
        if (action is null)
        {
            action = new AnimAction { Id = NextId(model.Actions.Select(a => a.Id), "accion"), Target = target };
            model.Actions.Add(action);
        }
        if (action.Channels.Find(c => c.Property == property && c.Index == index) is { } found) return found;
        var channel = new AnimChannel { Property = property, Index = index };
        int at = action.Channels.FindIndex(c => string.CompareOrdinal(c.Property, property) > 0 || c.Property == property && c.Index > index);
        action.Channels.Insert(at < 0 ? action.Channels.Count : at, channel);
        return channel;
    }

    /// <summary>
    /// Inserta una clave (como <c>keyframe_points.insert</c>): en un tick que ya tiene clave, la reemplaza llevándose sus manejadores; en
    /// uno nuevo, con manejadores auto-limitados y la interpolación de la clave anterior (la siguiente si es la primera) cuando el canal ya
    /// tenía al menos dos; con menos, Bézier. <paramref name="interp"/> la fuerza.
    /// </summary>
    public static AnimKey InsertKey(AnimationModel model, string target, string property, int index, long time, double value, KeyInterpolation? interp = null)
    {
        var channel = EnsureChannel(model, target, property, index);
        var keys = channel.Keys;
        int at = keys.FindIndex(k => k.Time >= time);
        AnimKey key;
        if (at >= 0 && keys[at].Time == time)
        {
            double dv = value - keys[at].Value;
            var old = keys[at];
            key = old with { Value = value, HandleL = old.HandleL with { Value = old.HandleL.Value + dv }, HandleR = old.HandleR with { Value = old.HandleR.Value + dv } };
            if (interp is { } forced) key = key with { Interp = forced };
            keys[at] = key;
        }
        else
        {
            int index0 = at < 0 ? keys.Count : at;
            var inherited = KeyInterpolation.Bezier;
            if (keys.Count >= 2) inherited = keys[index0 > 0 ? index0 - 1 : 0].Interp;
            key = new AnimKey(time, value, interp ?? inherited) { HandleL = new Handle(time, value), HandleR = new Handle(time, value) };
            keys.Insert(index0, key);
        }
        FCurveEvaluator.RecalculateHandles(channel, model.FrameRate);
        return channel.Keys.Find(k => k.Time == time)!;
    }

    /// <summary>Quita las claves; un canal que se queda sin claves desaparece, y su acción si era el último canal. Devuelve cuántas quitó.</summary>
    public static int DeleteKeys(AnimationModel model, IEnumerable<KeyRef> keys)
    {
        ArgumentNullException.ThrowIfNull(model);
        int removed = 0;
        foreach (var byChannel in keys.GroupBy(k => (k.Target, k.Property, k.Index)))
        {
            var channel = Channel(model, byChannel.Key.Target, byChannel.Key.Property, byChannel.Key.Index);
            if (channel is null) continue;
            var times = byChannel.Select(k => k.Time).ToHashSet();
            removed += channel.Keys.RemoveAll(k => times.Contains(k.Time));
            FCurveEvaluator.RecalculateHandles(channel, model.FrameRate);
        }
        Prune(model);
        return removed;
    }

    public static bool DeleteKey(AnimationModel model, KeyRef key) => DeleteKeys(model, [key]) > 0;

    /// <summary>Quita los canales sin claves y las acciones sin canales (las de un objeto borrado se quedan: el panel las marca «falta»).</summary>
    public static void Prune(AnimationModel model)
    {
        foreach (var action in model.Actions) action.Channels.RemoveAll(c => c.Keys.Count == 0);
        model.Actions.RemoveAll(a => a.Channels.Count == 0);
    }

    /// <summary>
    /// Mueve las claves <paramref name="dt"/> ticks y <paramref name="dv"/> en valor, con sus manejadores. Una clave que cae sobre otra
    /// no elegida la reemplaza, como al transformar en Blender. Devuelve dónde quedaron.
    /// </summary>
    public static IReadOnlyList<KeyRef> MoveKeys(AnimationModel model, IReadOnlyCollection<KeyRef> selection, long dt, double dv = 0) =>
        Transform(model, selection, t => t + dt, v => v + dv, scaleHandlesTime: 1, dt);

    /// <summary>Escala el tiempo de las claves respecto a <paramref name="pivot"/> (Blender: S en la hoja de claves); los tiempos se redondean al tick.</summary>
    public static IReadOnlyList<KeyRef> ScaleKeys(AnimationModel model, IReadOnlyCollection<KeyRef> selection, long pivot, double factor)
    {
        if (!double.IsFinite(factor) || factor <= 0) throw new ArgumentOutOfRangeException(nameof(factor), "El factor de escala debe ser positivo.");
        return Transform(model, selection, t => pivot + (long)Math.Round((t - pivot) * factor), v => v, factor, 0, pivot);
    }

    private static List<KeyRef> Transform(AnimationModel model, IReadOnlyCollection<KeyRef> selection, Func<long, long> time, Func<double, double> value, double scaleHandlesTime, long shift, long pivot = 0)
    {
        ArgumentNullException.ThrowIfNull(model);
        var moved = new List<KeyRef>();
        foreach (var byChannel in selection.GroupBy(k => (k.Target, k.Property, k.Index)))
        {
            var channel = Channel(model, byChannel.Key.Target, byChannel.Key.Property, byChannel.Key.Index);
            if (channel is null) continue;
            var chosen = byChannel.Select(k => k.Time).ToHashSet();
            var kept = new List<AnimKey>();
            var carried = new List<AnimKey>();
            foreach (var key in channel.Keys)
            {
                if (!chosen.Contains(key.Time)) { kept.Add(key); continue; }
                long to = time(key.Time);
                Handle Shifted(Handle h) => scaleHandlesTime == 1 ? new Handle(h.Time + shift, value(h.Value)) : new Handle(pivot + (h.Time - pivot) * scaleHandlesTime, value(h.Value));
                carried.Add(key with { Time = to, Value = value(key.Value), HandleL = Shifted(key.HandleL), HandleR = Shifted(key.HandleR) });
            }
            // Lo movido gana a lo que había en el mismo tick; entre dos movidos al mismo tick, el último.
            var landed = carried.Select(k => k.Time).ToHashSet();
            kept.RemoveAll(k => landed.Contains(k.Time));
            kept.AddRange(carried.GroupBy(k => k.Time).Select(g => g.Last()));
            kept.Sort((a, b) => a.Time.CompareTo(b.Time));
            channel.Keys = kept;
            FCurveEvaluator.RecalculateHandles(channel, model.FrameRate);
            moved.AddRange(carried.Select(k => new KeyRef(byChannel.Key.Target, byChannel.Key.Property, byChannel.Key.Index, k.Time)).Distinct());
        }
        return moved;
    }

    /// <summary>Cambia la interpolación de las claves (Blender: T).</summary>
    public static void SetInterpolation(AnimationModel model, IEnumerable<KeyRef> selection, KeyInterpolation interp) =>
        Modify(model, selection, k => k with { Interp = interp });

    /// <summary>Cambia el tipo de los dos manejadores de las claves (Blender: V). Un manejador que deja de ser automático conserva donde estaba.</summary>
    public static void SetHandleType(AnimationModel model, IEnumerable<KeyRef> selection, HandleType type) =>
        Modify(model, selection, k => k with { HandleTypeL = type, HandleTypeR = type });

    /// <summary>Cambia el valor de la clave (el arrastre vertical en Curvas), llevándose sus manejadores.</summary>
    public static void SetValue(AnimationModel model, KeyRef key, double value)
    {
        if (Channel(model, key.Target, key.Property, key.Index)?.Keys.Exists(k => k.Time == key.Time) != true) throw new ArgumentException("La clave no existe.", nameof(key));
        InsertKey(model, key.Target, key.Property, key.Index, key.Time, value);
    }

    /// <summary>
    /// Arrastra un manejador. Uno automático, vectorial o alineado pasa a alineado en los dos lados (la otra mitad gira con él y
    /// conserva su largo, como Blender); si el otro es libre, solo cambia este. El manejador no pasa de su clave en el tiempo.
    /// </summary>
    public static void SetHandle(AnimationModel model, KeyRef key, bool left, long time, double value)
    {
        var channel = Channel(model, key.Target, key.Property, key.Index) ?? throw new ArgumentException("La clave no existe.", nameof(key));
        int i = channel.Keys.FindIndex(k => k.Time == key.Time);
        if (i < 0) throw new ArgumentException("La clave no existe.", nameof(key));
        var k = channel.Keys[i];
        time = left ? Math.Min(time, k.Time) : Math.Max(time, k.Time);
        static bool Soft(HandleType t) => t is HandleType.Auto or HandleType.AutoClamped or HandleType.Vector or HandleType.Aligned;
        var own = new Handle(time, value);
        if (left) k = k with { HandleL = own }; else k = k with { HandleR = own };
        bool otherFree = (left ? k.HandleTypeR : k.HandleTypeL) == HandleType.Free;
        if (!otherFree)
        {
            k = k with { HandleTypeL = HandleType.Aligned, HandleTypeR = HandleType.Aligned };
            // La otra mitad en la misma recta, al otro lado, con su largo.
            var other = left ? k.HandleR : k.HandleL;
            double ox = other.Time - k.Time, oy = other.Value - k.Value, lenOther = Math.Sqrt(ox * ox + oy * oy);
            double dx = time - k.Time, dy = value - k.Value, len = Math.Sqrt(dx * dx + dy * dy);
            if (len > 0)
            {
                if (lenOther == 0) lenOther = len;
                var mirrored = new Handle(k.Time - dx / len * lenOther, k.Value - dy / len * lenOther);
                k = left ? k with { HandleR = mirrored } : k with { HandleL = mirrored };
            }
        }
        else if (left) k = k with { HandleTypeL = Soft(k.HandleTypeL) ? HandleType.Free : k.HandleTypeL };
        else k = k with { HandleTypeR = Soft(k.HandleTypeR) ? HandleType.Free : k.HandleTypeR };
        channel.Keys[i] = k;
        FCurveEvaluator.RecalculateHandles(channel, model.FrameRate);
    }

    public static void SetExtrapolation(AnimationModel model, string target, string property, Extrapolation extrapolation)
    {
        ArgumentNullException.ThrowIfNull(model);
        foreach (var channel in ActionOf(model, target)?.Channels ?? [])
            if (channel.Property == property)
            {
                channel.Extrapolation = extrapolation;
                FCurveEvaluator.RecalculateHandles(channel, model.FrameRate);
            }
    }

    private static void Modify(AnimationModel model, IEnumerable<KeyRef> selection, Func<AnimKey, AnimKey> change)
    {
        ArgumentNullException.ThrowIfNull(model);
        foreach (var byChannel in selection.GroupBy(k => (k.Target, k.Property, k.Index)))
        {
            var channel = Channel(model, byChannel.Key.Target, byChannel.Key.Property, byChannel.Key.Index);
            if (channel is null) continue;
            var times = byChannel.Select(k => k.Time).ToHashSet();
            for (int i = 0; i < channel.Keys.Count; i++) if (times.Contains(channel.Keys[i].Time)) channel.Keys[i] = change(channel.Keys[i]);
            FCurveEvaluator.RecalculateHandles(channel, model.FrameRate);
        }
    }

    // --- Portapapeles ---

    /// <summary>Copia las claves (Ctrl+C): los canales y los tiempos relativos a la primera.</summary>
    public static IReadOnlyList<ClipKey> Copy(AnimationModel model, IReadOnlyCollection<KeyRef> selection)
    {
        ArgumentNullException.ThrowIfNull(model);
        var clip = new List<ClipKey>();
        long first = selection.Count == 0 ? 0 : selection.Min(k => k.Time);
        foreach (var r in selection)
            if (Channel(model, r.Target, r.Property, r.Index)?.Keys.Find(k => k.Time == r.Time) is { } key)
                clip.Add(new ClipKey(r.Target, r.Property, r.Index, r.Time - first, key));
        return clip;
    }

    /// <summary>Pega con la primera clave en <paramref name="at"/>; con <paramref name="toTarget"/> las claves de un solo objeto se pasan a otro. Devuelve dónde quedaron.</summary>
    public static IReadOnlyList<KeyRef> Paste(AnimationModel model, IReadOnlyList<ClipKey> clip, long at, string? toTarget = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(clip);
        bool retarget = toTarget is not null && clip.Select(c => c.Target).Distinct().Count() == 1;
        var pasted = new List<KeyRef>();
        foreach (var c in clip)
        {
            string target = retarget ? toTarget! : c.Target;
            long time = at + c.Offset;
            var channel = EnsureChannel(model, target, c.Property, c.Index);
            long shift = time - c.Key.Time;
            var key = c.Key with { Time = time, HandleL = c.Key.HandleL with { Time = c.Key.HandleL.Time + shift }, HandleR = c.Key.HandleR with { Time = c.Key.HandleR.Time + shift } };
            int existing = channel.Keys.FindIndex(k => k.Time == time);
            if (existing >= 0) channel.Keys[existing] = key;
            else
            {
                channel.Keys.Add(key);
                channel.Keys.Sort((a, b) => a.Time.CompareTo(b.Time));
            }
            FCurveEvaluator.RecalculateHandles(channel, model.FrameRate);
            pasted.Add(new KeyRef(target, c.Property, c.Index, time));
        }
        return pasted;
    }

    // --- Consultas ---

    /// <summary>Todas las claves (de los objetos dados, o de todos si es null).</summary>
    public static IEnumerable<KeyRef> Keys(AnimationModel model, ISet<string>? targets = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        foreach (var action in model.Actions)
        {
            if (targets is not null && !targets.Contains(action.Target)) continue;
            foreach (var channel in action.Channels)
                foreach (var key in channel.Keys) yield return new KeyRef(action.Target, channel.Property, channel.Index, key.Time);
        }
    }

    /// <summary>El tick de la clave siguiente (estrictamente después de <paramref name="from"/>), o null. ↑ en la hoja de claves.</summary>
    public static long? NextKeyTime(AnimationModel model, long from, ISet<string>? targets = null)
    {
        long? best = null;
        foreach (var k in Keys(model, targets)) if (k.Time > from && (best is null || k.Time < best)) best = k.Time;
        return best;
    }

    /// <summary>El tick de la clave anterior, o null. ↓ en la hoja de claves.</summary>
    public static long? PreviousKeyTime(AnimationModel model, long from, ISet<string>? targets = null)
    {
        long? best = null;
        foreach (var k in Keys(model, targets)) if (k.Time < from && (best is null || k.Time > best)) best = k.Time;
        return best;
    }

    // --- Marcadores y cámaras ---

    /// <summary>Un marcador en ese tick (M): si ya hay uno, solo cambia su nombre. Los marcadores quedan ordenados por tiempo.</summary>
    public static AnimMarker AddMarker(AnimationModel model, long time, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        int at = model.Markers.FindIndex(m => m.Time == time);
        var marker = at >= 0 ? model.Markers[at] with { Name = name ?? model.Markers[at].Name } : new AnimMarker(time, name ?? NextName(model.Markers.Select(m => m.Name), "Marcador"));
        if (at >= 0) model.Markers[at] = marker;
        else
        {
            model.Markers.Add(marker);
            model.Markers.Sort((a, b) => a.Time.CompareTo(b.Time));
        }
        return marker;
    }

    public static bool RemoveMarker(AnimationModel model, long time) => model.Markers.RemoveAll(m => m.Time == time) > 0;

    public static void RenameMarker(AnimationModel model, long time, string name)
    {
        int at = model.Markers.FindIndex(m => m.Time == time);
        if (at >= 0) model.Markers[at] = model.Markers[at] with { Name = name };
    }

    /// <summary>Mueve un marcador; si había otro en el destino, ese se va. Devuelve su tick nuevo.</summary>
    public static long MoveMarker(AnimationModel model, long time, long to)
    {
        int at = model.Markers.FindIndex(m => m.Time == time);
        if (at < 0 || time == to) return time;
        var marker = model.Markers[at] with { Time = to };
        model.Markers.RemoveAt(at);
        model.Markers.RemoveAll(m => m.Time == to);
        model.Markers.Add(marker);
        model.Markers.Sort((a, b) => a.Time.CompareTo(b.Time));
        return to;
    }

    public static AnimCamera AddCamera(AnimationModel model, string? name = null, CameraLens? lens = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        var camera = new AnimCamera
        {
            Id = NextId(model.Cameras.Select(c => c.Id), "camara"),
            Name = name ?? NextName(model.Cameras.Select(c => c.Name), "Cámara"),
            Lens = lens ?? new CameraLens(),
        };
        model.Cameras.Add(camera);
        return camera;
    }

    /// <summary>Quita la cámara, su acción y la ligadura de los marcadores que la usaban.</summary>
    public static bool RemoveCamera(AnimationModel model, string cameraId)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (model.Cameras.RemoveAll(c => c.Id == cameraId) == 0) return false;
        model.Actions.RemoveAll(a => a.Target == cameraId);
        for (int i = 0; i < model.Markers.Count; i++) if (model.Markers[i].CameraId == cameraId) model.Markers[i] = model.Markers[i] with { CameraId = null };
        return true;
    }

    /// <summary>Ctrl+B: liga la cámara al marcador de ese tick (lo crea con el nombre de la cámara si no había) o, con <paramref name="cameraId"/> null, la suelta.</summary>
    public static AnimMarker BindCamera(AnimationModel model, long time, string? cameraId)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (cameraId is not null && model.Cameras.All(c => c.Id != cameraId)) throw new ArgumentException($"No hay una cámara «{cameraId}».", nameof(cameraId));
        var marker = model.Markers.Find(m => m.Time == time) ?? AddMarker(model, time, cameraId is null ? null : model.Cameras.First(c => c.Id == cameraId).Name);
        marker = marker with { CameraId = cameraId };
        model.Markers[model.Markers.FindIndex(m => m.Time == time)] = marker;
        return marker;
    }

    /// <summary>
    /// La cámara que manda en ese tick: la del último marcador ligado en o antes de él; antes del primero, la del primero (como
    /// <c>BKE_scene_camera_switch_find</c> de Blender). Null si ningún marcador tiene cámara.
    /// </summary>
    public static AnimCamera? ActiveCamera(AnimationModel model, long time)
    {
        ArgumentNullException.ThrowIfNull(model);
        AnimMarker? chosen = null, first = null;
        foreach (var marker in model.Markers)
        {
            if (marker.CameraId is null || model.Cameras.All(c => c.Id != marker.CameraId)) continue;
            first ??= marker;
            if (marker.Time <= time) chosen = marker;
        }
        chosen ??= first;
        return chosen is null ? null : model.Cameras.First(c => c.Id == chosen.CameraId);
    }

    private static string NextId(IEnumerable<string> existing, string stem)
    {
        var taken = existing.ToHashSet(StringComparer.Ordinal);
        for (int n = 1; ; n++)
        {
            string id = stem + n.ToString(CultureInfo.InvariantCulture);
            if (!taken.Contains(id)) return id;
        }
    }

    private static string NextName(IEnumerable<string> existing, string stem)
    {
        var taken = existing.ToHashSet(StringComparer.Ordinal);
        for (int n = 1; ; n++)
        {
            string name = $"{stem} {n.ToString(CultureInfo.InvariantCulture)}";
            if (!taken.Contains(name)) return name;
        }
    }
}
