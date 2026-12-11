// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml;
using Rodaje.App.Services.Crashes;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Geometry;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Physics;

namespace Unicomp.App.Views.Mechanics;

/// <summary>
/// La física al simular (diseno-micros-fisica.md §5, ronda F5): con «Física al simular» marcado, al correr la simulación se arma la
/// escena de Jolt del montaje (<see cref="PhysicsScene"/>), se cuelga del reloj virtual de la simulación (<see cref="PhysicsClock"/>)
/// y el 3D pinta sus marcos 60 veces por segundo; arrastrar una pieza que se mueve tira de ella con un muelle, como en Blender.
/// Cambiar el montaje la vuelve a armar en la próxima marcha.
/// </summary>
internal sealed partial class MechanicsView
{
    private PhysicsScene? _physics;
    private (List<MechPart>, List<Mate>, List<MechJoint>, List<MechSupport>, List<object>, string)? _physicsKey;
    // Los avisos de los dispositivos acoplados (un servo bloqueado) que ya salen en el panel.
    private readonly HashSet<string> _deviceNotices = new(StringComparer.Ordinal);
    private DispatcherTimer? _physicsTimer;
    private bool _physicsBuilding;
    private bool _physicsFrames;

    /// <summary>La física armada para la simulación, o null (la autoprueba la mira).</summary>
    public PhysicsScene? Physics => _physics;

    private bool PhysicsOn => _services?.Session.Views.Assembly.Mechanics.Physics == true;

    private void AttachPhysics()
    {
        _physicsTimer = Shell.UiTimers.Track(new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000.0 / 60) });
        _physicsTimer.Tick += (_, _) => PhysicsTick();
    }

    /// <summary>El reloj de la vista solo corre con la casilla marcada (o mientras queda una escena por soltar).</summary>
    private void TimePhysics()
    {
        if (PhysicsOn || _physics is not null) _physicsTimer?.Start();
        else _physicsTimer?.Stop();
    }

    private void FillPhysics()
    {
        PhysicsBox.IsChecked = PhysicsOn;
        PhysicsBox.IsEnabled = PhysicsScene.Missing is null;
        if (PhysicsScene.Missing is { } missing) PhysicsText.Text = missing;
        TimePhysics();
    }

    private void OnPhysicsToggled(object sender, RoutedEventArgs e)
    {
        if (_services is null || (PhysicsBox.IsChecked == true) == PhysicsOn) return;
        bool on = PhysicsBox.IsChecked == true;
        _services.Session.Views.EditMechanics(on ? "física al simular" : "sin física al simular", m => m.Physics = on ? true : null);
        DropPhysics();
        PhysicsText.Text = on ? "La física arranca con la simulación (F5)." : "";
        TimePhysics();
        _services.Shell.Refresh(on ? "Física al simular: las piezas caen, giran y chocan con la marcha (Ctrl+Z lo quita)." : "Sin física al simular.");
    }

    // Lo que arma la escena: piezas, relaciones, uniones, apoyos, estudios (el viento de los rotores), materiales propios y mallas.
    private (List<MechPart>, List<Mate>, List<MechJoint>, List<MechSupport>, List<object>, string) PhysicsKey(MechanicsModel model) =>
        ([.. model.Parts], [.. model.Mates], [.. model.Joints], [.. model.Supports], [.. model.MotionStudies, .. model.Materials],
            string.Join(",", model.Parts.Where(p => p.Kind == PartKind.Modeled).Select(p => ModeledMesh?.Invoke(p) is { } m ? System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(m) : 0))
            + "|" + string.Join(",", model.Meshes.Select(kv => kv.Key + ":" + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(kv.Value))));

    private static bool SamePhysicsKey((List<MechPart> P, List<Mate> M, List<MechJoint> J, List<MechSupport> S, List<object> O, string Meshes) a,
        (List<MechPart> P, List<Mate> M, List<MechJoint> J, List<MechSupport> S, List<object> O, string Meshes) b) =>
        a.P.SequenceEqual(b.P) && a.M.SequenceEqual(b.M) && a.J.SequenceEqual(b.J) && a.S.SequenceEqual(b.S) && a.O.SequenceEqual(b.O) && a.Meshes == b.Meshes;

    /// <summary>Suelta la física: la simulación deja de moverla y el 3D vuelve a las Poses.</summary>
    private void DropPhysics()
    {
        if (_services is not null && _physics is not null && ReferenceEquals(_services.Session.Live.Physics?.Stepper, _physics)) _services.Session.Live.Physics = null;
        _physics?.Dispose();
        _physics = null;
        _physicsKey = null;
        if (_physicsFrames)
        {
            _physicsFrames = false;
            ShowFrames(null);
        }
    }

    private void PhysicsTick()
    {
        if (_services is null) return;
        var model = _services.Session.Views.Assembly.Mechanics;
        var live = _services.Session.Live;
        if (!PhysicsOn || model.Parts.Count == 0 || PhysicsScene.Missing is not null)
        {
            if (_physics is not null) DropPhysics();
            TimePhysics();
            return;
        }
        if (_physics is not null && _physicsKey is { } key && !SamePhysicsKey(key, PhysicsKey(model))) DropPhysics();
        if (_physics is null)
        {
            if (live.Running && !_physicsBuilding) UiTask.Run(BuildPhysicsAsync(model));
            return;
        }
        foreach (var n in _physics.Devices.SelectMany(d => d.Notices))
            if (_deviceNotices.Add(n.Text)) PhysicsText.Text += " " + n.Text;
        if (live.Running || _physics.Dragging || !_physicsFrames)
        {
            _physicsFrames = true;
            ShowFrames(_physics.Frames());
        }
    }

    /// <summary>Arma la escena fuera de la interfaz sobre una copia del montaje y la cuelga de la simulación.</summary>
    private async Task BuildPhysicsAsync(MechanicsModel model)
    {
        _physicsBuilding = true;
        try
        {
            var key = PhysicsKey(model);
            var snapshot = Logic.MechanicsPanel.Snapshot(model);
            var modeled = model.Parts.Where(p => p.Kind == PartKind.Modeled).ToDictionary(p => p.Id, p => ModeledMesh?.Invoke(p), StringComparer.Ordinal);
            var (materials, commercials) = (_materials?.With(model.Materials), _commercials);
            Func<MechPart, TriangleMesh?> mesh = p => p.Kind == PartKind.Modeled ? modeled.GetValueOrDefault(p.Id) : commercials is null ? null : MechanicsMesh.Build(p, snapshot, commercials);
            var start = AssemblySolver.Solve(snapshot, new AssemblySolveOptions { Analyze = false }).Frames;
            PhysicsScene scene;
            try
            {
                scene = await Task.Run(() => PhysicsScene.Build(snapshot, new PhysicsSceneOptions { Materials = materials, Commercials = commercials, Mesh = mesh, Frames = start }));
            }
            catch (PhysicsException ex)
            {
                PhysicsText.Text = ex.Message;
                return;
            }
            // El montaje pudo cambiar mientras se armaba: esa escena ya no vale (el próximo tic arma la buena).
            if (!PhysicsOn || _services is null || !SamePhysicsKey(key, PhysicsKey(_services.Session.Views.Assembly.Mechanics)))
            {
                scene.Dispose();
                return;
            }
            try
            {
                // Los actuadores y sensores que la pieza mecánica dice ser (MechPart.Device): la cara física de sus modelos; y el viento de los estudios.
                PhysicsCoupling.Attach(scene, snapshot, _services.Session.Views.Circuit, _services.Session.Views.Catalog, commercials);
            }
            catch
            {
                scene.Dispose();
                throw;
            }
            _physics = scene;
            _physicsKey = key;
            _deviceNotices.Clear();
            _services.Session.Live.Physics = new PhysicsClock(scene);
            var notes = scene.Notices.Select(n => n.Text).Distinct().ToList();
            PhysicsText.Text = $"{scene}." + (notes.Count == 0 ? "" : " " + string.Join(" ", notes.Take(3)) + (notes.Count > 3 ? $" (y {notes.Count - 3} avisos más)" : ""));
        }
        finally
        {
            _physicsBuilding = false;
        }
    }

    /// <summary>¿Se arrastra con la física? Mientras simula y la pieza se mueve.</summary>
    public bool PhysicsCanDrag(string partId) =>
        _physics is { } s && _services?.Session.Live.Running == true && s.BodyOf(partId) is { Motion: BodyMotion.Dynamic };

    /// <summary>
    /// Arrastre con la física: agarra la pieza por <paramref name="grab"/> (mm, la escena que se ve) y tira hacia <paramref name="target"/>
    /// con el muelle; null la suelta. false si no hay física en marcha (entonces arrastra el resolvedor).
    /// </summary>
    public bool PhysicsDrag(string partId, Point3d grab, Point3d? target)
    {
        if (_physics is not { } s) return false;
        if (target is not { } to)
        {
            bool was = s.Dragging;
            s.EndDrag();
            return was;
        }
        if (!s.Dragging && (!PhysicsCanDrag(partId) || !s.BeginDrag(partId, grab))) return false;
        s.MoveDrag(to);
        return true;
    }
}
