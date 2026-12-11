// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Rodaje.App.Services.Crashes;
using Unicomp.App.Theme;
using Unicomp.App.Views.Canvas.Logic;
using Unicomp.App.Views.Mechanics.Logic;
using Unicomp.Core.Cad;
using Unicomp.Core.Geometry;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Mechanics.Fem;

namespace Unicomp.App.Views.Mechanics;

/// <summary>
/// Esfuerzos de nivel 2 en la pestaña Mecánica (diseno-mecanica.md §5.2–5.3, rondas M4.3 y M4.4): un estudio por pieza con sus apoyos y
/// cargas sobre caras elegidas en el 3D (K), calculado en otro hilo sobre una copia del modelo; el 3D pinta la pieza con el mapa de von
/// Mises o de desplazamiento (con la deformada si se pide), marca el peor nodo y deja el resto en fantasma. No bloquea Fabricar.
/// </summary>
internal sealed partial class MechanicsView
{
    private static readonly (FemConditionKind Kind, string Text, string Unit)[] FemKinds =
    [
        (FemConditionKind.Fixed, "Empotrado", ""), (FemConditionKind.Slider, "Apoyo deslizante", ""), (FemConditionKind.Force, "Fuerza", "N"),
        (FemConditionKind.Pressure, "Presión", "MPa"), (FemConditionKind.Bearing, "Perno en agujero", "N"),
    ];

    private static readonly (string Text, Vector3 Direction)[] FemDirections =
    [
        ("−Y (abajo)", new(0, -1, 0)), ("+Y", new(0, 1, 0)), ("−X", new(-1, 0, 0)), ("+X", new(1, 0, 0)), ("−Z", new(0, 0, -1)), ("+Z", new(0, 0, 1)),
    ];

    private bool _femPick;
    private string? _femStudy;
    private FemRun? _fem;
    // El estudio y la pieza del montaje vivo con que se calculó _fem (el resultado trae los de la copia): si cambian, ya no vale.
    private (FemStudy Study, MechPart? Part)? _femOf;
    private bool _femShown;
    private bool _femFilling;
    // Cancela el cálculo en curso (el CancellationTokenSource vive y se libera en RunFemAsync).
    private Action? _cancelFem;

    /// <summary>¿Se está eligiendo en el 3D la cara de una condición?</summary>
    public bool PickingFem => _femPick;

    /// <summary>El último cálculo (la autoprueba lo mira).</summary>
    public FemRun? Fem => _fem;

    /// <summary>El mapa que pinta el 3D en lugar de la pieza del estudio, con el marcador del peor nodo; null sin mapa.</summary>
    public (string PartId, TriangleMesh Map, TriangleMesh Marker)? FemOverlay { get; private set; }

    /// <summary>El estudio elegido en la lista.</summary>
    public FemStudy? ChosenFemStudy => _services?.Session.Views.Assembly.Mechanics.FemStudies.FirstOrDefault(s => s.Id == _femStudy);

    private void AttachFem()
    {
        foreach (var k in FemKinds) FemKind.Items.Add(k.Unit.Length > 0 ? $"{k.Text} ({k.Unit})" : k.Text);
        FemKind.SelectedIndex = 0;
        foreach (var d in FemDirections) FemDirection.Items.Add(d.Text);
        FemDirection.SelectedIndex = 0;
        FemDuration.Items.Add("Sostenida");
        FemDuration.Items.Add("Corta");
        FemFieldBox.Items.Add("von Mises (MPa)");
        FemFieldBox.Items.Add("Desplazamiento (mm)");
        FemFieldBox.SelectedIndex = 0;
    }

    private void FillFem(MechanicsModel model)
    {
        _femFilling = true;
        try
        {
            FemConditions.Children.Clear();
            FemStudyBox.Items.Clear();
            if (model.FemStudies.All(s => s.Id != _femStudy))
                _femStudy = (model.FemStudies.FirstOrDefault(s => s.PartId == SelectedPart) ?? model.FemStudies.FirstOrDefault())?.Id;
            foreach (var s in model.FemStudies) FemStudyBox.Items.Add(s.Name);
            int at = model.FemStudies.FindIndex(s => s.Id == _femStudy);
            FemStudyBox.SelectedIndex = at;
            var study = at >= 0 ? model.FemStudies[at] : null;
            RemoveFemStudy.IsEnabled = FemCalculate.IsEnabled = study is not null;
            FemSelfWeight.IsChecked = study?.SelfWeight ?? true;
            FemDuration.SelectedIndex = study?.Duration == LoadDuration.ShortTerm ? 1 : 0;
            FemNodes.Text = (study?.MaxNodes ?? Voxelizer.DefaultMaxNodes).ToString(CultureInfo.InvariantCulture);
            if (study is not null)
                foreach (var c in study.Conditions) FemConditions.Children.Add(ConditionRow(model, study, c));

            // Un resultado de otro estudio, o del mismo pero con la pieza o las condiciones cambiadas, ya no vale.
            if (_fem is { } run && (study is null || _femOf is not { } of || !SameSetup(of.Study, study) || !Equals(of.Part, model.Parts.FirstOrDefault(p => p.Id == run.Part.Id))))
            {
                _fem = null;
                FemText.Text = study is null ? "" : "El estudio o la pieza cambió: pulse Calcular.";
                ShowFemMap(false);
            }
            else if (_fem is null && study is null)
                FemText.Text = model.Parts.Count == 0 ? "" : "Elija una pieza y pulse «Nuevo estudio»; luego ponga apoyos y cargas con «Cara en el 3D (K)».";
            else if (_fem is null) FemText.Text = study!.Conditions.Count == 0 ? "Añada apoyos y cargas: elija el tipo y pulse «Cara en el 3D (K)»." : "Pulse Calcular.";
        }
        finally
        {
            _femFilling = false;
        }
    }

    /// <summary>
    /// ¿Calcula lo mismo? Lo que cuenta del estudio comparado campo a campo (no la referencia: un deshacer o MateRefresh pueden poner una
    /// copia igual). El plano o eje de la cara sí cuenta: si la cara se movió, el resultado ya no es de esta pieza.
    /// </summary>
    private static bool SameSetup(FemStudy a, FemStudy b) =>
        a.Id == b.Id && a.PartId == b.PartId && a.SelfWeight == b.SelfWeight && a.Duration == b.Duration && a.MaxNodes == b.MaxNodes && a.Conditions.Count == b.Conditions.Count
        && a.Conditions.Zip(b.Conditions).All(p => p.First.Id == p.Second.Id && p.First.Kind == p.Second.Kind && p.First.Value == p.Second.Value && p.First.Direction == p.Second.Direction
            && p.First.Face.PartId == p.Second.Face.PartId && p.First.Face.MeshFace == p.Second.Face.MeshFace && p.First.Face.Face == p.Second.Face.Face && p.First.Face.Lost == p.Second.Face.Lost
            && p.First.Face.Origin == p.Second.Face.Origin && p.First.Face.Direction == p.Second.Face.Direction);

    private Grid ConditionRow(MechanicsModel model, FemStudy study, FemCondition c)
    {
        var row = new Grid { ColumnSpacing = 4 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var kind = FemKinds.First(k => k.Kind == c.Kind);
        string value = kind.Unit.Length == 0 ? "" : string.Create(Es, $" {c.Value:0.###} {kind.Unit}");
        string dir = c.Kind is FemConditionKind.Force or FemConditionKind.Bearing ? " " + DirectionText(c.Direction) : "";
        string part = model.Parts.FirstOrDefault(p => p.Id == c.Face.PartId)?.Name ?? c.Face.PartId;
        var text = new TextBlock { Text = $"{kind.Text}{value}{dir} · {part} ({c.Face.Face}){(c.Face.Lost ? " — la cara ya no está" : "")}", Style = ThemeResources.Style("BodyTextStyle"), TextWrapping = TextWrapping.Wrap };
        if (c.Face.Lost) text.Foreground = ThemeResources.Brush("WarningErrorBrush");
        row.Children.Add(text);
        var remove = new Button { Content = "✕", Padding = new Thickness(6, 2, 6, 2) };
        AutomationProperties.SetName(remove, $"Quitar la condición {c.Id}");
        string id = c.Id, studyId = study.Id;
        remove.Click += (_, _) => EditFemStudy("quitar una condición", studyId, s => s with { Conditions = [.. s.Conditions.Where(x => x.Id != id)] });
        Grid.SetColumn(remove, 1);
        row.Children.Add(remove);
        return row;
    }

    private static string DirectionText(Vector3 d)
    {
        foreach (var (text, dir) in FemDirections)
            if (Math.Abs(d.X - dir.X) < 1e-6 && Math.Abs(d.Y - dir.Y) < 1e-6 && Math.Abs(d.Z - dir.Z) < 1e-6) return text;
        return string.Create(Es, $"({d.X:0.##}; {d.Y:0.##}; {d.Z:0.##})");
    }

    /// <summary>Cambia un estudio (un paso de deshacer) y rehace el panel.</summary>
    private void EditFemStudy(string label, string studyId, Func<FemStudy, FemStudy> change)
    {
        if (_services is null) return;
        _services.Session.Views.EditMechanics(label, m =>
        {
            int i = m.FemStudies.FindIndex(s => s.Id == studyId);
            if (i >= 0) m.FemStudies[i] = change(m.FemStudies[i]);
        });
        Refresh();
    }

    /// <summary>Un estudio nuevo para la pieza elegida (y lo elige).</summary>
    public FemStudy? NewFemStudy()
    {
        if (_services is null) return null;
        var model = _services.Session.Views.Assembly.Mechanics;
        if (SelectedPart is not { } partId || model.Parts.FirstOrDefault(p => p.Id == partId) is not { } part)
        {
            _services.Shell.Hint("Elija primero la pieza del estudio (en el árbol o con un clic en el 3D).");
            return null;
        }
        int n = 1;
        while (model.FemStudies.Any(s => s.Id == "FE" + n.ToString(CultureInfo.InvariantCulture))) n++;
        int ofPart = model.FemStudies.Count(s => s.PartId == partId) + 1;
        var study = new FemStudy("FE" + n.ToString(CultureInfo.InvariantCulture), $"Estudio {ofPart} de {part.Name}", partId);
        _services.Session.Views.EditMechanics("nuevo estudio de esfuerzos", m => m.FemStudies.Add(study));
        _femStudy = study.Id;
        Refresh();
        _services.Shell.Hint($"{study.Name}: elija el tipo de condición y pulse «Cara en el 3D (K)».");
        return study;
    }

    private void OnNewFemStudy(object sender, RoutedEventArgs e) => NewFemStudy();

    private void OnRemoveFemStudy(object sender, RoutedEventArgs e)
    {
        if (_services is null || ChosenFemStudy is not { } study) return;
        _cancelFem?.Invoke();
        _services.Session.Views.EditMechanics("quitar el estudio " + study.Name, m => m.FemStudies.RemoveAll(s => s.Id == study.Id));
        _femStudy = null;
        Refresh();
    }

    private void OnFemStudyChosen(object sender, SelectionChangedEventArgs e)
    {
        if (_femFilling || _services is null) return;
        var studies = _services.Session.Views.Assembly.Mechanics.FemStudies;
        if (FemStudyBox.SelectedIndex >= 0 && FemStudyBox.SelectedIndex < studies.Count && studies[FemStudyBox.SelectedIndex].Id != _femStudy)
        {
            _femStudy = studies[FemStudyBox.SelectedIndex].Id;
            Refresh();
        }
    }

    private void OnFemOptions(object sender, RoutedEventArgs e)
    {
        if (_femFilling || ChosenFemStudy is not { } study) return;
        bool weight = FemSelfWeight.IsChecked == true;
        var duration = FemDuration.SelectedIndex == 1 ? LoadDuration.ShortTerm : LoadDuration.Sustained;
        int nodes = int.TryParse(FemNodes.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? Math.Clamp(v, 1000, 1_000_000) : study.MaxNodes;
        if (weight == study.SelfWeight && duration == study.Duration && nodes == study.MaxNodes) return;
        EditFemStudy("opciones del estudio de esfuerzos", study.Id, s => s with { SelfWeight = weight, Duration = duration, MaxNodes = nodes });
    }

    /// <summary>Arma la elección en el 3D de la cara de una condición (K): el siguiente clic en una cara la añade al estudio elegido.</summary>
    public void ArmFemPick()
    {
        if (_services is null) return;
        if (ChosenFemStudy is not { } study)
        {
            _services.Shell.Hint("Primero cree un estudio («Nuevo estudio») con la pieza elegida.");
            return;
        }
        CancelMatePick();
        _femPick = true;
        ShowFemMap(false);
        var kind = FemKinds[Math.Max(0, FemKind.SelectedIndex)];
        _services.Shell.Hint($"{kind.Text}: haga clic en una cara de {_services.Session.Views.Assembly.Mechanics.Parts.FirstOrDefault(p => p.Id == study.PartId)?.Name ?? study.PartId} (Esc cancela).");
    }

    /// <summary>Como elegir en el panel el tipo, el valor y la dirección (índice de la lista: 0 es −Y) y pulsar K (la autoprueba lo usa).</summary>
    public void ArmFemPick(FemConditionKind kind, double value = 0, int direction = 0)
    {
        FemKind.SelectedIndex = Array.FindIndex(FemKinds, k => k.Kind == kind);
        FemValue.Text = value.ToString(CultureInfo.InvariantCulture);
        FemDirection.SelectedIndex = direction;
        ArmFemPick();
    }

    public void CancelFemPick() => _femPick = false;

    /// <summary>Lleva a la vista la sección de esfuerzos con su resultado.</summary>
    public void ShowFemResult() => FemStudyBox.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });

    /// <summary>Un clic en el 3D con la elección armada: añade la condición sobre esa cara (debe ser de la pieza del estudio). true si lo usó.</summary>
    public bool PickForFem(MechanicsSceneItem item, int face)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_services is null || !_femPick || ChosenFemStudy is not { } study) return false;
        if (item.PartId != study.PartId)
        {
            _services.Shell.Hint("Esa cara es de otra pieza: el estudio es de " + (_services.Session.Views.Assembly.Mechanics.Parts.FirstOrDefault(p => p.Id == study.PartId)?.Name ?? study.PartId) + ".");
            return true;
        }
        var r = RefOf(item, face);
        if (r is null)
        {
            _services.Shell.Hint("Ahí no hay una cara que sirva (ni plana ni cilíndrica); pruebe en otra.");
            return true;
        }
        var kind = FemKinds[Math.Max(0, FemKind.SelectedIndex)];
        double value = 0;
        if (kind.Unit.Length > 0 && (!double.TryParse(FemValue.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value) || !(value > 0)))
        {
            _services.Shell.Hint($"Escriba el valor de la {kind.Text.ToLowerInvariant()} en {kind.Unit} (mayor que cero).");
            return true;
        }
        if (kind.Kind == FemConditionKind.Bearing && r.Kind != MateGeometry.Axis)
        {
            _services.Shell.Hint("El perno va en una cara cilíndrica (un agujero).");
            return true;
        }
        _femPick = false;
        int n = 1;
        while (study.Conditions.Any(c => c.Id == "C" + n.ToString(CultureInfo.InvariantCulture))) n++;
        var condition = new FemCondition("C" + n.ToString(CultureInfo.InvariantCulture), kind.Kind, r)
        {
            Value = value,
            Direction = kind.Kind is FemConditionKind.Force or FemConditionKind.Bearing ? FemDirections[Math.Max(0, FemDirection.SelectedIndex)].Direction : default,
        };
        EditFemStudy($"{kind.Text.ToLowerInvariant()} en {r.Face}", study.Id, s => s with { Conditions = [.. s.Conditions, condition] });
        _services.Shell.Hint($"{kind.Text} en {r.Face}.");
        return true;
    }

    /// <summary>Calcula el estudio elegido en otro hilo; al terminar enseña el mapa. Devuelve el resultado (o null y lo dice).</summary>
    public async Task<FemRun?> RunFemAsync()
    {
        if (_services is null || _materials is not { } materials || _commercials is not { } commercials) return null;
        var model = _services.Session.Views.Assembly.Mechanics;
        if (ChosenFemStudy is not { } study)
        {
            FemText.Text = "Elija o cree un estudio.";
            return null;
        }
        var part = model.Parts.FirstOrDefault(p => p.Id == study.PartId);
        TriangleMesh? mesh = part?.Kind == PartKind.Modeled ? ModeledMesh?.Invoke(part) : null;
        // Las caras de una modelada salen de su consulta topológica en el cuerpo de ahora (el kernel, en este hilo).
        var faces = new Dictionary<MateRef, IReadOnlyList<int>>(ReferenceEqualityComparer.Instance);
        if (part is { Kind: PartKind.Modeled, DefinitionId: { } def } && mesh is not null && _services.Session.Part.ResultOf(part)?.Body is { } body)
        {
            var session = _services.Session.Part;
            var faceOf = IdBuffer.FacesOf(mesh);
            foreach (var c in study.Conditions.Where(c => c.Face.Topo is not null))
                if (session.Service.TryUse(def, k => new PartRegenerator(k, session.Service.Cache).FindFace(body, c.Face.Topo!), out var index) && index is int i)
                    faces[c.Face] = [.. Enumerable.Range(0, faceOf.Length).Where(t => faceOf[t] == i - 1)];
        }
        var snapshot = MechanicsPanel.Snapshot(model);
        _cancelFem?.Invoke();
        using var cancel = new CancellationTokenSource();
        _cancelFem = cancel.Cancel;
        var token = cancel.Token;
        FemCalculate.IsEnabled = false;
        FemText.Text = "Calculando…";
        try
        {
            // La barra de la ventana (fases y porcentaje del gradiente conjugado) con Cancelar, además de «Calcular otra vez».
            var run = await _services.Progress.RunAsync("Calculando los esfuerzos", Unicomp.App.Shell.MechanicsPlans.Fem,
                p => Task.Run(() => FemStudyRunner.Run(snapshot, study, materials, commercials, mesh, r => faces.GetValueOrDefault(r), p, p.Cancellation), p.Cancellation), outer: token);
            // Mientras calculaba se pudo quitar el estudio, elegir otro o cambiarlo: ese resultado ya no es de lo que se ve.
            var now = ChosenFemStudy;
            if (now is null || !SameSetup(study, now))
            {
                FemText.Text = now is null ? "" : "El estudio cambió mientras se calculaba: pulse Calcular.";
                return null;
            }
            _fem = run;
            _femOf = (study, part);
            ShowFemMap(true);
            _services.Shell.Refresh(string.Create(Es, $"{study.Name}: σ de von Mises máxima {run.MaxVonMises:0.##} MPa, FS {run.Fs:0.0}, desplazamiento {run.MaxDisplacement:0.###} mm."));
            return run;
        }
        // Cancelado por un cálculo nuevo; dentro de un Parallel.For (el voxelizado) la cancelación llega envuelta.
        catch (Exception ex) when (ex is OperationCanceledException || (ex is AggregateException ae && ae.Flatten().InnerExceptions.All(i => i is OperationCanceledException)))
        {
            // Cancelado desde la barra (no por un cálculo nuevo, que ya pone su texto): no se queda en «Calculando…».
            if (!token.IsCancellationRequested) FemText.Text = "Cálculo cancelado.";
            return null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or KeyNotFoundException or FormatException)
        {
            FemText.Text = "No se calculó: " + ex.Message + ".";
            return null;
        }
        finally
        {
            // Solo el último cálculo devuelve el botón (uno cancelado deja que lo haga el que lo sustituyó).
            if (_cancelFem == cancel.Cancel)
            {
                _cancelFem = null;
                FemCalculate.IsEnabled = ChosenFemStudy is not null;
            }
        }
    }

    private void OnFemView(object sender, RoutedEventArgs e)
    {
        if (!_femFilling && _fem is not null && _femShown) ShowFemMap(true);
    }

    private void OnFemHide(object sender, RoutedEventArgs e) => ShowFemMap(false);

    /// <summary>Pinta (o quita) el mapa en el 3D, la leyenda y las líneas del resultado.</summary>
    public void ShowFemMap(bool show)
    {
        _femShown = show && _fem is not null;
        FemHide.IsEnabled = _femShown;
        FemLegend.Visibility = _femShown ? Visibility.Visible : Visibility.Collapsed;
        if (_femShown && _fem is { } run)
        {
            var field = FemFieldBox.SelectedIndex == 1 ? FemField.Displacement : FemField.VonMises;
            double scale = FemDeformed.IsChecked == true ? run.AutoDeformScale() : 0;
            var (map, min, max) = run.ColoredMesh(field, scale);
            FemOverlay = (run.Part.Id, map, run.Marker());
            string unit = field == FemField.VonMises ? "MPa" : "mm";
            FemMin.Text = string.Create(Es, $"{min:0.###} {unit}");
            FemMax.Text = string.Create(Es, $"{max:0.###} {unit}");
            FemRamp.Fill = Theme.FemRamp.Brush();
            var lines = run.Lines();
            if (scale > 0) lines.Insert(2, string.Create(Es, $"Deformada exagerada ×{scale:0}."));
            FemText.Text = $"{run.Study.Name}: " + string.Join("\n", lines);
        }
        else FemOverlay = null;
        SceneChanged?.Invoke(_panel, SelectedPart);
    }
}
