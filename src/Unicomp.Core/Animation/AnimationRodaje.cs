// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Rodaje.Core.Model;
using Rodaje.Core.Timing;

namespace Unicomp.Core.Animation;

/// <summary>Proyecto editable: un vídeo por plano y los rótulos de la guía sobre él.</summary>
public static class AnimationRodaje
{
    public static Project Create(AnimationModel model, AnimationRenderPlan plan, string name)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(plan);
        var video = new Track { Id = "planos", Name = "Planos", Kind = TrackKind.Video };
        var titles = new Track { Id = "rotulos", Name = "Rótulos", Kind = TrackKind.Video };
        var sequence = new Sequence { Id = "secuencia", Name = name, Width = plan.Width, Height = plan.Height, FrameRate = plan.Rate,
            VideoTracks = [titles, video] };
        var project = new Project { Id = "unicomp", Name = name, Sequences = [sequence] };
        int number = 0;
        foreach (var shot in plan.Shots)
        {
            number++;
            string id = "plano_" + number.ToString("D2", CultureInfo.InvariantCulture);
            var duration = Time.FromFrames(shot.FrameCount, plan.Rate);
            project.Media.Add(new MediaRef { Id = id, Name = id, Path = "video/" + id + ".mp4", Duration = duration,
                HasVideo = true, FrameRate = plan.Rate, Width = plan.Width, Height = plan.Height });
            video.Clips.Add(new Clip { Id = "clip_" + id, MediaId = id, SourceOut = duration, Start = Time.FromFrames(shot.FirstFrame, plan.Rate) });
        }
        long end = checked(plan.Start + Time.FromFrames(plan.FrameCount, plan.Rate).Ticks);
        foreach (var marker in model.Markers.Where(m => m.Time >= plan.Start && m.Time < end).OrderBy(m => m.Time))
            sequence.Markers.Add(new Marker { Id = "marca_" + sequence.Markers.Count.ToString(CultureInfo.InvariantCulture),
                Name = marker.Name, Time = new Time(marker.Time - plan.Start) });
        var owned = new HashSet<long>();
        foreach (var generated in model.Generated.Where(g => g.Kind == GeneratedKind.Assembly))
            foreach (string value in (generated.Params.GetValueOrDefault("markers") ?? "").Split('\n'))
                if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long ticks)) owned.Add(ticks);
        var labels = model.Markers.Where(m => owned.Contains(m.Time)).OrderBy(m => m.Time).ToArray();
        for (int i = 0; i < labels.Length; i++)
        {
            long start = Math.Max(plan.Start, labels[i].Time);
            long stop = Math.Min(end, i + 1 < labels.Length ? labels[i + 1].Time : model.Range.End);
            if (stop <= start) continue;
            titles.Clips.Add(new Clip { Id = "titulo_" + i.ToString(CultureInfo.InvariantCulture), Start = new Time(start - plan.Start),
                SourceOut = new Time(stop - start), Generator = new ClipGenerator { Text = labels[i].Name, Style = new TextStyle() } });
        }
        return project;
    }
}
