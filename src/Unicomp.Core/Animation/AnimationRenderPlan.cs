// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.Core.Timing;

namespace Unicomp.Core.Animation;

public sealed record AnimationShot(long FirstFrame, long FrameCount);

/// <summary>Cuadros del rango semiabierto, relativos a su inicio; no usa el reloj de la interfaz.</summary>
public sealed class AnimationRenderPlan
{
    public AnimationRenderPlan(AnimationModel model, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (width is < 1 or > 8192) throw new ArgumentOutOfRangeException(nameof(width));
        if (height is < 1 or > 8192) throw new ArgumentOutOfRangeException(nameof(height));
        if (model.Problem() is { } problem) throw new ArgumentException(problem, nameof(model));
        if (model.FrameRate.Num <= 0 || model.FrameRate.Den <= 0 || model.FrameRate.ToDouble() is < 1 or > 120)
            throw new ArgumentException("La tasa de render debe estar entre 1 y 120 cuadros/s.", nameof(model));
        Width = width;
        Height = height;
        Rate = model.FrameRate;
        Start = model.Range.Start;
        long duration = checked(model.Range.End - Start);
        FrameCount = checked(new Time(duration - 1).ToFrames(Rate) + 1);
        if (FrameCount > 1_000_000) throw new ArgumentException("El render supera un millón de cuadros.", nameof(model));
        var cuts = new SortedSet<long> { 0, FrameCount };
        foreach (var marker in model.Markers.Where(m => m.CameraId is not null && m.Time > Start && m.Time < model.Range.End))
        {
            long at = new Time(marker.Time - Start).ToFrames(Rate);
            if (Time.FromFrames(at, Rate).Ticks < marker.Time - Start) at++;
            if (at < FrameCount) cuts.Add(at);
        }
        long[] frames = [.. cuts];
        Shots = frames.Zip(frames.Skip(1), (a, b) => new AnimationShot(a, b - a)).ToArray();
    }

    public int Width { get; }
    public int Height { get; }
    public long Start { get; }
    public Rational Rate { get; }
    public long FrameCount { get; }
    public IReadOnlyList<AnimationShot> Shots { get; }

    public long TicksAt(long frame)
    {
        if (frame < 0 || frame >= FrameCount) throw new ArgumentOutOfRangeException(nameof(frame));
        return checked(Start + Time.FromFrames(frame, Rate).Ticks);
    }
}
