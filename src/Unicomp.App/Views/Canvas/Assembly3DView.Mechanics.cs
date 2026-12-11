// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Unicomp.App.Gpu;
using Unicomp.App.Views.Canvas.Logic;
using Unicomp.App.Views.Mechanics.Logic;
using Unicomp.Core.Mechanics;
using Windows.Foundation;

namespace Unicomp.App.Views.Canvas;

/// <summary>
/// La escena de la pestaña Mecánica (diseno-mecanica.md §9): en vez de la protoboard, las piezas de <c>Mechanics</c> con sus mallas
/// (láminas extruidas, perfiles y comerciales), teñidas de rojo las que bloquean y de ámbar las de material aproximado. Con el búfer
/// de identificadores de cara (diseno-cad.md §8.5) resalta la cara bajo el ratón, elige por caja (Mayús + arrastre) y arrastra piezas.
/// </summary>
internal sealed partial class Assembly3DView
{
    private static readonly Vector4 FailTint = new(1.6f, 0.45f, 0.4f, 1f);
    private static readonly Vector4 WarnTint = new(1.5f, 1.15f, 0.4f, 1f);
    // Una pieza modelada que se está regenerando: su última forma buena, en gris.
    private static readonly Vector4 StaleTint = new(0.55f, 0.55f, 0.6f, 1f);
    private static readonly Vector4 HoverTint = new(0.45f, 0.75f, 1.6f, 1f);
    private IReadOnlyList<MechanicsSceneItem>? _mechanics;
    private readonly Dictionary<Core.Geometry.TriangleMesh, GpuMesh> _mechanicsMeshes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Core.Geometry.TriangleMesh, GpuMesh> _idMeshes = new(ReferenceEqualityComparer.Instance);
    private (Core.Geometry.TriangleMesh Mesh, int Face, GpuMesh Gpu)? _hoverMesh;
    // El búfer de ids vale mientras no cambien la cámara (vista y proyección), la escena ni el tamaño.
    private (Matrix4x4 ViewProjection, int Scene, int Width, int Height, long Pose)? _idsKey;
    private int _sceneVersion;
    private Point? _boxStart;
    private (IdHit Hit, Vector3 Grab, Vector3 Normal)? _dragging;

    /// <summary>Clic izquierdo sin arrastre sobre la escena mecánica, con el rayo del visor (metros, y arriba).</summary>
    public event Action<Core.Geometry.Ray>? MechanicsClicked;

    /// <summary>Clic izquierdo sin arrastre: lo que hay bajo el ratón (pieza y cara del búfer), su rayo y si iba Ctrl.</summary>
    public event Action<IdHit, Core.Geometry.Ray, bool>? MechanicsPicked;

    /// <summary>Caja con Mayús: lo que se ve dentro, con un rayo por un píxel de cada cara, y si es ventana (de izquierda a derecha) o cruce.</summary>
    public event Action<IReadOnlyList<(IdHit Hit, Core.Geometry.Ray Ray)>, bool, Rect>? MechanicsBoxed;

    /// <summary>¿Se puede arrastrar lo que hay bajo el ratón? (La pestaña dice qué cuerpos tienen grados libres.)</summary>
    public Func<IdHit, bool>? CanDragPart { get; set; }

    /// <summary>Arrastrando una pieza: lo agarrado (mm, ensamble, al empezar) y adónde va ahora (mm); al soltar, null.</summary>
    public event Action<IdHit, Vector3, Vector3?>? MechanicsDragged;

    /// <summary>La pieza elegida en el árbol de la pestaña Mecánica (se pinta resaltada).</summary>
    public string? SelectedMechanicsPart { get; set; }

    /// <summary>Las demás piezas elegidas (Ctrl+clic o caja), también resaltadas.</summary>
    public IReadOnlySet<string> SelectedMechanicsParts { get; set; } = new HashSet<string>();

    /// <summary>La cara bajo el ratón en el último movimiento (la autoprueba la comprueba).</summary>
    public IdHit Hovered { get; private set; }

    /// <summary>Pinta la escena mecánica (o, con null, vuelve a la protoboard). Las mallas viejas se liberan.</summary>
    public void ShowMechanics(IReadOnlyList<MechanicsSceneItem>? items)
    {
        var keep = new HashSet<Core.Geometry.TriangleMesh>(items?.Select(i => i.Mesh) ?? [], ReferenceEqualityComparer.Instance);
        foreach (var cache in new[] { _mechanicsMeshes, _idMeshes })
            foreach (var stale in cache.Keys.Where(m => !keep.Contains(m)).ToList())
            {
                cache[stale].Dispose();
                cache.Remove(stale);
            }
        if (_hoverMesh is { } h && !keep.Contains(h.Mesh)) ClearHover();
        _mechanics = items;
        _sceneVersion++;
        Invalidate();
    }

    /// <summary>La escena mecánica que se está pintando.</summary>
    public IReadOnlyList<MechanicsSceneItem>? MechanicsItems => _mechanics;

    /// <summary>¿Se está enseñando la mecánica? Entonces el ratón solo mueve la cámara.</summary>
    public bool ShowingMechanics => _mechanics is not null;

    /// <summary>La pieza de la escena de un id (o null).</summary>
    public MechanicsSceneItem? ItemOf(IdHit hit) => _mechanics is { } items && hit.Item >= 1 && hit.Item <= items.Count ? items[hit.Item - 1] : null;

    /// <summary>Pinta la mecánica si está puesta; false si no (se pinta la protoboard).</summary>
    private bool DrawMechanics()
    {
        if (_mechanics is not { } items || _renderer is null) return false;
        if (!_drawingShadow && !_exporting && _services?.Settings.Current.ShowGrid == true)
        {
            _renderer.Draw(_grid ??= _renderer.Upload(GridMesh()), Matrix4x4.Identity, NoTint);
        }

        // Con un mapa de esfuerzos, lo demás va en gris apagado: el verde del fantasma se confundía con la escala de colores.
        bool map = items.Any(i => i.Map);
        DiffTinted = 0;
        foreach (var it in items)
        {
            var tint = it.Map ? NoTint : it.Ghost ? (map ? StaleTint : GhostTint) : it.Stale ? StaleTint : it.PartId == SelectedMechanicsPart || SelectedMechanicsParts.Contains(it.PartId) ? SelectedTint
                : it.Status switch { CheckStatus.Fail => FailTint, CheckStatus.Warning => WarnTint, _ => NoTint };
            // Comparar versiones: la pieza (o la del CAD que la modela) con el color de lo que le pasó.
            if (Diff is { } diff && !it.Ghost && (diff.Marks.TryGetValue(it.PartId, out var kind)
                || Session?.Views.Assembly.Mechanics.Parts.Find(p => p.Id == it.PartId)?.DefinitionId is { } definition && diff.Marks.TryGetValue(definition, out kind)))
            {
                tint *= DiffTint(kind);
                DiffTinted++;
            }
            _renderer.Draw(GpuOf(it.Mesh), WorldOf(it), tint);
        }

        if (Session?.Animation is { Open: true, ShowTrails: true, Model: { } animation })
        {
            foreach (var trail in Core.Animation.AnimationTrails.Build(animation, id =>
                Session.Views.Assembly.Mechanics.Parts.Find(p => p.Id == id)?.Pose.Position.ToNumerics() / 1000 ?? Vector3.Zero))
            {
                var points = trail.Points.Select(p => new Core.Geometry.Vector3(p.X, p.Y, p.Z)).ToArray();
                using var path = _renderer.Upload(Core.Geometry.TubeMesh.Build(new Core.Layout3D.WireRoute(Core.Layout3D.WireShape.Straight, points), 0.0002f, new Vector4(0.65f, 0.65f, 0.65f, 1)));
                _renderer.Draw(path, Matrix4x4.Identity, NoTint);
            }
        }

        if (_drawingShadow) return true;

        // La cara bajo el ratón, encima (no en las capturas).
        if (!_exporting && ItemOf(Hovered) is { Ghost: false } hovered && Hovered.Face > 0)
        {
            if (_hoverMesh is not { } h || !ReferenceEquals(h.Mesh, hovered.Mesh) || h.Face != Hovered.Face)
            {
                ClearHover();
                _hoverMesh = (hovered.Mesh, Hovered.Face, _renderer.Upload(IdBuffer.FaceMesh(hovered.Mesh, Hovered.Face - 1, Vector4.One)));
            }
            _renderer.DrawOver(_hoverMesh!.Value.Gpu, WorldOf(hovered), HoverTint);
        }

        // Las chinchetas de los comentarios de piezas y operaciones (§8.2), encima de la caja de su pieza.
        CommentPinsPainted = 0;
        if (_services?.Settings.Current.LayerVisible(Services.Settings.AppSettings.LayerComments) != false && CommentPins?.Invoke() is { Count: > 0 } pins)
        {
            var labels = new List<OverlayLabel>();
            foreach (var pin in pins)
            {
                if (pin.Part is not { } part || items.FirstOrDefault(i => i.PartId == part && !i.Ghost) is not { } it) continue;
                var top = new Vector3((it.Mesh.Min.X + it.Mesh.Max.X) / 2, it.Mesh.Max.Y, (it.Mesh.Min.Z + it.Mesh.Max.Z) / 2);
                labels.Add(new OverlayLabel(Theme.ThemeResources.Icon("CommentGlyph"), Vector3.Transform(top, WorldOf(it)) + Vector3.UnitY * 0.012f, WarningIconWidth, LabelPriority.Status,
                    Icon: true, Color: Theme.ThemeResources.TeamVector(pin.Color)));
            }
            CommentPinsPainted = labels.Count;
            if (labels.Count > 0) _renderer.DrawOverlays(labels);
        }

        return true;
    }

    /// <summary>
    /// Dónde se ve la pieza: con el panel de animación abierto, la pose de sus claves (ronda A1) en vez de la del montaje. Las copias
    /// de la misma pieza (Quantity &gt; 1) se llevan el mismo movimiento relativo. Nada cambia en el montaje.
    /// </summary>
    private Matrix4x4 WorldOf(MechanicsSceneItem item)
    {
        if (Session?.Animation is not { Evaluating: true } anim || anim.PoseOf(item.PartId) is not { } pose || !(pose.HasLocation || pose.HasRotation)) return item.World;
        if (Session.Views.Assembly.Mechanics.Parts.Find(p => p.Id == item.PartId) is not { } part || !Matrix4x4.Invert(MechanicsMesh.World(part.Pose), out var inverse)) return item.World;
        var rotation = pose.HasRotation ? pose.Rotation : new Quaternion(part.Pose.Qx, part.Pose.Qy, part.Pose.Qz, part.Pose.Qw);
        var position = pose.LocationOver(new Vector3(part.Pose.Position.X, part.Pose.Position.Y, part.Pose.Position.Z));
        return item.World * inverse * (Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rotation)) * Matrix4x4.CreateTranslation(position * 0.001f));
    }

    private GpuMesh GpuOf(Core.Geometry.TriangleMesh mesh)
    {
        if (!_mechanicsMeshes.TryGetValue(mesh, out var gpu)) _mechanicsMeshes[mesh] = gpu = _renderer!.Upload(mesh);
        return gpu;
    }

    private void ClearHover()
    {
        _hoverMesh?.Gpu.Dispose();
        _hoverMesh = null;
    }

    /// <summary>El búfer de ids al día con la cámara y la escena de ahora (se pinta solo si cambió algo; no se lee aquí). false si no hay.</summary>
    private bool Ids()
    {
        if (_mechanics is not { } items || _renderer is null) return false;
        int w = PixelWidth(), h = PixelHeight();
        if (w <= 0 || h <= 0) return false;
        var key = (Camera.View * Camera.Projection((float)w / h), _sceneVersion, w, h, Session?.Animation is { Evaluating: true } anim ? anim.EvaluatedTicks ^ ((long)anim.Version << 40) : 0L);
        if (_idsKey == key) return true;
        _renderer.RenderIds(w, h, Camera, () =>
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].Ghost) continue;
                if (!_idMeshes.TryGetValue(items[i].Mesh, out var gpu)) _idMeshes[items[i].Mesh] = gpu = _renderer.Upload(IdBuffer.IdMesh(items[i].Mesh));
                _renderer.DrawIds(gpu, WorldOf(items[i]), i + 1);
            }
        });
        _idsKey = key;
        return true;
    }

    /// <summary>Lo que hay bajo un punto del lienzo (DIP): se lee un píxel.</summary>
    public IdHit IdAt(Point p)
    {
        if (!Ids()) return default;
        int x = (int)(p.X * Viewport.CompositionScaleX), y = (int)(p.Y * Viewport.CompositionScaleY);
        var (pixels, _, _, w, h) = _renderer!.ReadIds(x, y, x + 1, y + 1);
        return w == 0 || h == 0 ? default : IdBuffer.At(pixels, w, h, 0, 0);
    }

    /// <summary>Lo que se ve dentro de un rectángulo del lienzo (DIP), con un rayo por un píxel de cada cosa: se lee solo ese rectángulo.</summary>
    public List<(IdHit Hit, Core.Geometry.Ray Ray)> IdsIn(Rect r)
    {
        if (!Ids()) return [];
        double sx = Viewport.CompositionScaleX, sy = Viewport.CompositionScaleY;
        var (pixels, x0, y0, w, h) = _renderer!.ReadIds((int)(r.Left * sx), (int)(r.Top * sy), (int)(r.Right * sx), (int)(r.Bottom * sy));
        var found = IdBuffer.Region(pixels, w, h, 0, 0, w, h);
        return [.. found.Select(f => (f.Key, RayAt(new Point((f.Value.X + x0) / sx, (f.Value.Y + y0) / sy))))];
    }

    /// <summary>¿Se están animando las piezas (estudio o explosionado)? Mientras, pasar el ratón no resalta (no se repinta el búfer de ids en cada cuadro).</summary>
    public Func<bool>? Animating { get; set; }

    /// <summary>Las piezas que caen enteras dentro del rectángulo (DIP): todas las esquinas de su caja proyectadas.</summary>
    public HashSet<string> PartsInside(Rect r)
    {
        var inside = new HashSet<string>(StringComparer.Ordinal);
        foreach (var it in _mechanics ?? [])
        {
            if (it.Ghost) continue;
            bool all = true;
            for (int i = 0; i < 8 && all; i++)
            {
                var corner = new Vector3((i & 1) == 0 ? it.Mesh.Min.X : it.Mesh.Max.X, (i & 2) == 0 ? it.Mesh.Min.Y : it.Mesh.Max.Y, (i & 4) == 0 ? it.Mesh.Min.Z : it.Mesh.Max.Z);
                var s = ScreenPoint(Vector3.Transform(corner, it.World));
                all = r.Contains(s);
            }
            if (all) inside.Add(it.PartId);
        }
        return inside;
    }

    /// <summary>Como pasar el ratón por <paramref name="at"/> (DIP): resalta la cara de debajo (la autoprueba lo usa).</summary>
    internal IdHit HoverAt(Point? at)
    {
        HoverMechanics(at);
        return Hovered;
    }

    /// <summary>Ratón sobre la mecánica sin botones: la cara bajo él se resalta.</summary>
    private void HoverMechanics(Point? at)
    {
        if (at is not null && Animating?.Invoke() == true) return;
        var hit = at is { } p ? IdAt(p) : default;
        if (hit == Hovered) return;
        Hovered = hit;
        Invalidate();
    }

    /// <summary>Pulsar en la mecánica: Mayús empieza una caja; sobre una pieza con grados libres, arrastrarla; si no, la cámara.</summary>
    private bool PressMechanics(PointerPoint point, PointerRoutedEventArgs e) =>
        point.Properties.IsLeftButtonPressed && PressMechanicsAt(point.Position, e.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Shift));

    private bool PressMechanicsAt(Point position, bool shift)
    {
        _dragging = null;
        if (shift)
        {
            _boxStart = position;
            return true;
        }
        var hit = IdAt(position);
        if (hit.IsEmpty || CanDragPart?.Invoke(hit) != true || ItemOf(hit) is not { } item) return false;
        var ray = RayAt(position);
        // El punto agarrado: donde el rayo corta la caja de la pieza (su centro si no); se arrastra en el plano de la pantalla que pasa por él.
        var center = Vector3.Transform((item.Mesh.Min + item.Mesh.Max) / 2, item.World);
        float t = Vector3.Dot(center - ray.Origin, ray.Direction);
        var grab = ray.Origin + ray.Direction * t;
        _dragging = (hit, grab, -ray.Direction);
        return true;
    }

    /// <summary>Mover con el botón pulsado: la caja crece o la pieza sigue al ratón. true si lo usó la mecánica.</summary>
    private bool MoveMechanics(Point at)
    {
        if (_boxStart is { } start)
        {
            var r = new Rect(start, at);
            Microsoft.UI.Xaml.Controls.Canvas.SetLeft(SelectionBox, r.Left);
            Microsoft.UI.Xaml.Controls.Canvas.SetTop(SelectionBox, r.Top);
            SelectionBox.Width = r.Width;
            SelectionBox.Height = r.Height;
            // De izquierda a derecha, ventana (línea continua); al revés, cruce (a trazos), como en SolidWorks.
            SelectionBox.StrokeDashArray = IdBuffer.Window((int)start.X, (int)at.X) ? null : [4, 3];
            SelectionBox.Visibility = Visibility.Visible;
            return true;
        }
        if (_dragging is not { } d) return false;
        // Hasta pasar el umbral es un clic (elegir la pieza), no un arrastre: como la sesión de Montaje.
        if (!_gestures.Dragged) return true;
        var ray = RayAt(at);
        float denom = Vector3.Dot(ray.Direction, d.Normal);
        if (MathF.Abs(denom) < 1e-6f) return true;
        var target = ray.Origin + ray.Direction * (Vector3.Dot(d.Grab - ray.Origin, d.Normal) / denom);
        MechanicsDragged?.Invoke(d.Hit, d.Grab * 1000, target * 1000);
        return true;
    }

    /// <summary>Soltar: cierra la caja o el arrastre. true si era de la mecánica; un arrastre que no pasó del umbral es un clic y sigue a elegir.</summary>
    private bool ReleaseMechanics(Point at, bool dragged)
    {
        if (_boxStart is { } start)
        {
            _boxStart = null;
            SelectionBox.Visibility = Visibility.Collapsed;
            var r = new Rect(start, at);
            if (r.Width >= 3 || r.Height >= 3) MechanicsBoxed?.Invoke(IdsIn(r), IdBuffer.Window((int)start.X, (int)at.X), r);
            return true;
        }
        if (_dragging is { } d)
        {
            _dragging = null;
            if (!dragged) return false;
            MechanicsDragged?.Invoke(d.Hit, d.Grab * 1000, null);
            return true;
        }
        return false;
    }

    /// <summary>Lo que hace soltar en la mecánica (también la autoprueba): cerrar la caja o el arrastre o, si no se arrastró, elegir.</summary>
    internal void ReleaseMechanicsAt(Point at, bool dragged, bool leftReleased, bool ctrl)
    {
        if (ReleaseMechanics(at, dragged)) return;
        // En la mecánica arrastrar orbita; un clic izquierdo sin arrastre es elegir (caras, aristas y vértices en el contexto Pieza).
        if (dragged || !leftReleased) return;
        var ray = RayAt(at);
        MechanicsClicked?.Invoke(ray);
        MechanicsPicked?.Invoke(IdAt(at), ray, ctrl);
    }

    /// <summary>Un clic sin mover en <paramref name="at"/> (DIP), como el del ratón: pulsar y soltar en el mismo punto (la autoprueba lo usa).</summary>
    internal void ClickMechanicsAt(Point at, bool ctrl = false)
    {
        _gestures.Press(Screen(at));
        PressMechanicsAt(at, shift: false);
        bool dragged = _gestures.Dragged;
        _gestures.Release();
        ReleaseMechanicsAt(at, dragged, leftReleased: true, ctrl);
    }

    private void ReleaseMechanicsMeshes()
    {
        foreach (var m in _mechanicsMeshes.Values) m.Dispose();
        _mechanicsMeshes.Clear();
        foreach (var m in _idMeshes.Values) m.Dispose();
        _idMeshes.Clear();
        ClearHover();
        _idsKey = null;
    }
}
