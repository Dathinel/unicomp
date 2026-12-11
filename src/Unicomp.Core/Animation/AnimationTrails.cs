// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;

namespace Unicomp.Core.Animation;

public sealed record AnimationTrail(string Target, IReadOnlyList<Vector3> Points);

/// <summary>Trayectorias del explosionado a partir de sus claves actuales, incluidas las retocadas por el alumno.</summary>
public static class AnimationTrails
{
    public static IReadOnlyList<AnimationTrail> Build(AnimationModel model, Func<string, Vector3>? baseline = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        var targets = model.Generated.Where(g => g.Kind == GeneratedKind.Explode)
            .SelectMany(g => (g.Params.GetValueOrDefault("targets") ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
            .ToHashSet(StringComparer.Ordinal);
        var trails = new List<AnimationTrail>();
        foreach (var action in model.Actions.Where(a => targets.Contains(a.Target)))
        {
            var channels = action.Channels.Where(c => c.Property == AnimProperties.Location && c.Index is >= 0 and < 3 && c.Keys.Count > 0).ToArray();
            var times = channels.SelectMany(c => c.Keys.Select(k => k.Time)).Distinct().Order().ToArray();
            if (times.Length < 2) continue;
            var curves = channels.ToDictionary(c => c.Index, c => FCurveEvaluator.Prepare(c, model.FrameRate));
            var points = new List<Vector3>();
            Vector3 origin = baseline?.Invoke(action.Target) ?? Vector3.Zero;
            void Add(long ticks)
            {
                var p = new Vector3(
                    curves.TryGetValue(0, out var x) ? (float)x.Evaluate(ticks) / 1000 : origin.X,
                    curves.TryGetValue(1, out var y) ? (float)y.Evaluate(ticks) / 1000 : origin.Y,
                    curves.TryGetValue(2, out var z) ? (float)z.Evaluate(ticks) / 1000 : origin.Z);
                if (points.Count == 0 || Vector3.DistanceSquared(points[^1], p) > 1e-14f) points.Add(p);
            }
            for (int i = 0; i + 1 < times.Length; i++)
                for (int sample = 0; sample < 16; sample++)
                    Add(times[i] + (long)(((Int128)times[i + 1] - times[i]) * sample / 16));
            Add(times[^1]);
            if (points.Count > 1) trails.Add(new AnimationTrail(action.Target, points));
        }
        return trails;
    }
}
