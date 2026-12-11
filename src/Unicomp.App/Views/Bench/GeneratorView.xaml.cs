// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Unicomp.App.Shell;
using Unicomp.App.Views.Bench.Logic;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;

namespace Unicomp.App.Views.Bench;

/// <summary>Generador de señales: edita <see cref="ComponentInstance.Signal"/> de una fuente con <see cref="EditorSession.SetSignal"/> (en caliente, un paso de deshacer por cambio).</summary>
internal sealed partial class GeneratorView : UserControl
{
    private EditorServices? _services;
    private IReadOnlyList<string> _sources = [];
    private string? _source;
    private string? _table;
    private bool _filling;
    private (object? Views, int Version) _listed;
    private (string? Source, ComponentInstance? Instance) _shown;

    public GeneratorView()
    {
        InitializeComponent();
        foreach (var (_, name) in GeneratorFields.Shapes) ShapeBox.Items.Add(name);
        // Enganchados tras InitializeComponent: el Value del XAML los dispararía antes de tener los demás campos.
        ShapeBox.SelectionChanged += (_, _) => ApplyFields();
        foreach (var box in new[] { AmplitudeBox, OffsetBox, FrequencyBox, DutyBox }) box.ValueChanged += (_, _) => ApplyFields();
    }

    public void Attach(EditorServices services) => _services = services;

    /// <summary>La fuente que se edita (su referencia) o null si el montaje no tiene ninguna.</summary>
    public string? Source => _source;

    public string TabText => GeneratorFields.Tab(_source, _source is null || _services is null ? null : Instance(_source)?.Signal);

    /// <summary>Lista de fuentes y campos según el montaje; la fuente seleccionada en el lienzo pasa a ser la del generador.</summary>
    public void Refresh()
    {
        if (_services?.Session is not { } session) return;
        var views = session.Views;
        if (_listed != (views, views.ElectricalVersion))
        {
            _listed = (views, views.ElectricalVersion);
            _sources = [.. views.Circuit.Components.Where(c => views.Catalog.Find(c.DefinitionId)?.Electrical.Model == ElectricalModel.Supply).Select(c => c.Reference)];
            _filling = true;
            SourceBox.Items.Clear();
            foreach (string reference in _sources) SourceBox.Items.Add($"{reference} · {views.Catalog.Get(views.Circuit.Component(reference).DefinitionId).Name}");
            _filling = false;
            if (_source is not null && !_sources.Contains(_source)) _source = null;
        }

        if (session.Selected is { } selected && _sources.Contains(selected)) _source = selected;
        _source ??= _sources.Count > 0 ? _sources[0] : null;
        // Solo al cambiar la fuente o su señal: rellenar en cada cuadro pisaría lo que se está tecleando.
        var shown = (_source, _source is null ? null : Instance(_source));
        if (shown == _shown) return;
        _shown = shown;
        Fill();
    }

    /// <summary>Elige la fuente por referencia (autoprueba).</summary>
    public void Select(string reference)
    {
        _source = reference;
        Refresh();
    }

    /// <summary>Pone la señal entera de una vez (autoprueba y «Cargar archivo…»).</summary>
    public void Apply(SignalSpec signal)
    {
        if (_services?.Session is not { } session || _source is null) return;
        _table = signal.Table;
        session.SetSignal(_source, signal);
        Fill();
        _services.Shell.Refresh($"{_source}: {signal.Label()}{(signal.Shape == SignalShape.File ? " (" + GeneratorFields.FileSummary(signal) + ")" : "")}.");
    }

    /// <summary>Lee un archivo de dos columnas y lo pone como señal de la fuente; devuelve el error para la barra si no se pudo.</summary>
    public string? LoadFile(string path)
    {
        if (_source is null) return "No hay ninguna fuente en el montaje: coloca una (una batería o el generador) para darle la señal.";
        try
        {
            Apply(SignalSpec.FromFile(path));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return $"No se pudo leer {Path.GetFileName(path)}: {Services.Notifications.ErrorText.Of(ex)}";
        }
    }

    private ComponentInstance? Instance(string reference) => _services!.Session.Views.Circuit.Components.FirstOrDefault(c => c.Reference == reference);

    private void Fill()
    {
        _filling = true;
        try
        {
            SourceBox.SelectedIndex = _source is null ? -1 : _sources.ToList().IndexOf(_source);
            Fields.Visibility = _source is null ? Visibility.Collapsed : Visibility.Visible;
            if (_source is null || Instance(_source) is not { } instance)
            {
                SignalText.Text = "Sin fuentes en el montaje";
                return;
            }

            double volts = _services!.Session.Views.Catalog.Get(instance.DefinitionId).Electrical.Value;
            var signal = instance.Signal ?? GeneratorFields.Default(instance.Value ?? volts);
            SignalText.Text = "Señal: " + signal.Label();
            ShapeBox.SelectedIndex = GeneratorFields.Shapes.ToList().FindIndex(s => s.Shape == signal.Shape);
            AmplitudeBox.Value = signal.Amplitude;
            OffsetBox.Value = signal.Offset;
            FrequencyBox.Value = signal.Frequency;
            DutyBox.Value = signal.Duty * 100;
            _table = signal.Table;
            ShowFields(signal.Shape);
            FileText.Text = GeneratorFields.FileSummary(signal);
        }
        finally
        {
            _filling = false;
        }
    }

    private void ShowFields(SignalShape shape)
    {
        var uses = GeneratorFields.Uses(shape);
        AmplitudeBox.Visibility = uses.Amplitude ? Visibility.Visible : Visibility.Collapsed;
        OffsetBox.Visibility = uses.Offset ? Visibility.Visible : Visibility.Collapsed;
        FrequencyBox.Visibility = uses.Frequency ? Visibility.Visible : Visibility.Collapsed;
        DutyBox.Visibility = uses.Duty ? Visibility.Visible : Visibility.Collapsed;
        FilePanel.Visibility = uses.File ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyFields()
    {
        if (_filling || ShapeBox.SelectedIndex < 0) return;
        var shape = GeneratorFields.Shapes[ShapeBox.SelectedIndex].Shape;
        ShowFields(shape);
        // Archivo sin tabla todavía: se espera a «Cargar archivo…» en vez de dejar la fuente a 0 V.
        if (shape == SignalShape.File && string.IsNullOrEmpty(_table))
        {
            FileText.Text = GeneratorFields.FileSummary(new SignalSpec(SignalShape.File));
            return;
        }

        Apply(GeneratorFields.Build(shape, AmplitudeBox.Value, OffsetBox.Value, FrequencyBox.Value, DutyBox.Value, _table));
    }

    private void OnSourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || SourceBox.SelectedIndex < 0 || SourceBox.SelectedIndex >= _sources.Count) return;
        _source = _sources[SourceBox.SelectedIndex];
        Fill();
    }

    private void OnActionClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id }) _services?.Shell.Invoke(id);
    }
}
