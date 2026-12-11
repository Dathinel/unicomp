// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;

namespace Unicomp.App.Views.Canvas.Logic;

internal readonly record struct LabelRect(float Left, float Top, float Width, float Height)
{
    public Vector2 Center => new(Left + Width / 2, Top + Height / 2);
    public bool Overlaps(LabelRect other) => Left < other.Left + other.Width && other.Left < Left + Width && Top < other.Top + other.Height && other.Top < Top + Height;
}

internal sealed record LabelCandidate(int Id, Vector2 Center, Vector2 Size, int Priority, Vector2 Outward, float Spacing = 0);
internal sealed record PlacedLabel(int Id, LabelRect Bounds);

internal enum LabelPriority { Pin = 1, Reference, ConnectedPin, Focused, Status }

internal sealed record OverlayLabel(string Text, Vector3 Position, float Width, LabelPriority Priority,
    Vector3 Outward = default, float Spacing = 0, bool Icon = false, Vector4? Color = null, bool Reference = false);

internal static class LabelLayout
{
    public static IEnumerable<OverlayLabel> Pins(EditorSession session, string? hovered, bool show = true)
    {
        if (!show) yield break;
        var views = session.Views;
        var identity = new PinIdentity(views.Circuit, views.Catalog);
        var connected = views.Circuit.Wires.SelectMany(w => new[] { identity.Of(w.A), identity.Of(w.B) }).ToHashSet();
        foreach (var placed in views.Layout.Placements)
        {
            if (views.Catalog.Find(views.Circuit.Component(placed.Reference).DefinitionId) is not { } definition) continue;
            var center = AutoPlace3D.CenterOf(definition, placed).ToNumerics();
            foreach (var pin in definition.Pins)
            {
                var terminal = new PinRef(placed.Reference, pin.Name);
                if (session.TerminalPosition(Terminal.Of(terminal)) is not { } position) continue;
                var direction = position - center;
                direction.Y = 0;
                direction = direction.LengthSquared() > 1e-6f ? Vector3.Normalize(direction) : Vector3.UnitY;
                var priority = placed.Reference == hovered || session.Selection.Contains(placed.Reference) ? LabelPriority.Focused
                    : connected.Contains(identity.Of(terminal)) ? LabelPriority.ConnectedPin : LabelPriority.Pin;
                yield return new(pin.Name, position, 0.012f, priority, direction, Breadboard.Pitch);
            }
        }
    }

    /// <summary>Lo más que un rótulo se aparta de lado de su sitio, en anchos de rótulo.</summary>
    public const int MaxSideSteps = 2;

    /// <summary>Lo más que sube un rótulo sin paso de pines (una referencia), en altos de rótulo.</summary>
    public const int MaxLooseLevels = 2;

    public static IReadOnlyList<PlacedLabel> Place(IReadOnlyList<LabelCandidate> labels, Vector2 viewport)
    {
        var placed = new List<PlacedLabel>();
        foreach (var label in labels.OrderByDescending(l => l.Priority))
        {
            var direction = label.Outward.LengthSquared() > 1e-6f ? Vector2.Normalize(label.Outward) : Vector2.Zero;
            // Los pines de un header (con paso) se escalonan lo que haga falta; una referencia, como mucho unos rótulos: más arriba ya no se sabe de qué pieza es.
            int levels = direction == Vector2.Zero ? 0 : label.Spacing > 0 ? Math.Clamp((int)MathF.Ceiling(label.Size.X / label.Spacing), 2, 12) : MaxLooseLevels;
            float step = MathF.Abs(direction.X) * label.Size.X + MathF.Abs(direction.Y) * label.Size.Y + 2;
            // De lado: con el sitio de fuera ocupado o fuera de la imagen, el rótulo busca el lado libre antes de ocultarse.
            var side = new Vector2(-direction.Y, direction.X);
            float sideStep = MathF.Abs(side.X) * label.Size.X + MathF.Abs(side.Y) * label.Size.Y + 2;
            // De lado, como mucho dos pasos: más lejos caería sobre otra pieza y diría que es suyo.
            var offsets = Enumerable.Range(0, levels + 1).SelectMany(level => level == 0 ? [Vector2.Zero]
                : level <= MaxSideSteps ? new[] { direction * (step * level), side * (sideStep * level), -side * (sideStep * level) } : [direction * (step * level)]);
            foreach (var offset in offsets)
            {
                var center = label.Center + offset;
                var rect = new LabelRect(center.X - label.Size.X / 2, center.Y - label.Size.Y / 2, label.Size.X, label.Size.Y);
                if (rect.Left < 0 || rect.Top < 0 || rect.Left + rect.Width > viewport.X || rect.Top + rect.Height > viewport.Y) continue;
                var padded = new LabelRect(rect.Left - 1, rect.Top - 1, rect.Width + 2, rect.Height + 2);
                if (placed.Any(p => padded.Overlaps(p.Bounds))) continue;
                placed.Add(new(label.Id, rect));
                break;
            }
        }
        return placed;
    }
}
