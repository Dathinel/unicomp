// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Rodaje.App.Services.Crashes;
using Unicomp.Core.Report;
using Windows.Storage.Streams;

namespace Unicomp.App.Views.Report;

/// <summary>La página Informe (D1): formulario de portada y casillas de sección a la izquierda, la vista previa a la derecha.</summary>
internal sealed partial class ReportView : UserControl
{
    // Tinta sobre el «papel» de la vista previa: fija como el HTML exportado, pero pasa por la paleta (regla §3.9).
    private static readonly Brush Ink = Theme.ThemeResources.Brush("PaperInkBrush");
    private static readonly Brush InkSoft = Theme.ThemeResources.Brush("PaperInkSoftBrush");
    private ReportModel _model = new();
    private bool _loading;

    public ReportView() => InitializeComponent();

    public ReportModel Model => _model;
    public Logic.AuthorshipLoader? AuthorshipLoader { get; set; }

    public event Action? SaveRequested;
    public event Action? SaveWordRequested;

    public void Show(ReportModel model, bool word = false)
    {
        _model = model;
        _loading = true;
        if (word) (model.Student, model.Subject, model.Date) = ("", "", "");
        StudentBox.Text = model.Student;
        SubjectBox.Text = model.Subject;
        TitleBox.Text = model.Title;
        DateBox.Text = model.Date;
        NotesBox.Text = model.Notes;
        ConnectionsBox.IsChecked = Has(ReportSections.Connections);
        CommentsBox.IsChecked = Has(ReportSections.Comments);
        AuthorshipBox.IsChecked = Has(ReportSections.Authorship);
        AuthorshipBox.Visibility = model.Authorship is null && AuthorshipLoader is null ? Visibility.Collapsed : Visibility.Visible;
        // Sin proyecto en carpeta no hay comentarios que anexar.
        CommentsBox.Visibility = model.Comments is null ? Visibility.Collapsed : Visibility.Visible;
        (TopViewBox.IsChecked, PerspectiveBox.IsChecked, SchematicBox.IsChecked, MaterialsBox.IsChecked, MeasurementsBox.IsChecked) =
            (Has(ReportSections.TopView), Has(ReportSections.Perspective), Has(ReportSections.Schematic), Has(ReportSections.Materials), Has(ReportSections.Measurements));
        (ScopeBox.IsChecked, WarningsBox.IsChecked, GuideBox.IsChecked, NotesBoxSection.IsChecked) =
            (Has(ReportSections.Scope), Has(ReportSections.Warnings), Has(ReportSections.Guide), Has(ReportSections.Notes));
        _loading = false;
        StudentBox.Visibility = SubjectBox.Visibility = DateBox.Visibility = word ? Visibility.Collapsed : Visibility.Visible;
        WordFieldsHint.Visibility = word ? Visibility.Visible : Visibility.Collapsed;
        SaveButton.Visibility = word ? Visibility.Collapsed : Visibility.Visible;
        RebuildPreview();
        bool Has(ReportSections section) => model.Sections.HasFlag(section);
    }

    private void OnFieldChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        _model.Student = StudentBox.Text.Trim();
        _model.Subject = SubjectBox.Text.Trim();
        _model.Title = TitleBox.Text.Trim();
        _model.Date = DateBox.Text.Trim();
        _model.Notes = NotesBox.Text.Trim();
        RebuildPreview();
    }

    private void OnSectionChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not CheckBox box) return;
        var section = box switch
        {
            _ when box == TopViewBox => ReportSections.TopView,
            _ when box == PerspectiveBox => ReportSections.Perspective,
            _ when box == SchematicBox => ReportSections.Schematic,
            _ when box == MaterialsBox => ReportSections.Materials,
            _ when box == ConnectionsBox => ReportSections.Connections,
            _ when box == MeasurementsBox => ReportSections.Measurements,
            _ when box == ScopeBox => ReportSections.Scope,
            _ when box == WarningsBox => ReportSections.Warnings,
            _ when box == GuideBox => ReportSections.Guide,
            _ when box == CommentsBox => ReportSections.Comments,
            _ when box == AuthorshipBox => ReportSections.Authorship,
            _ => ReportSections.Notes,
        };
        _model.Sections = box.IsChecked == true ? _model.Sections | section : _model.Sections & ~section;
        if (section == ReportSections.Authorship && box.IsChecked == true && _model.Authorship is null && AuthorshipLoader is not null)
        {
            _model.Sections &= ~ReportSections.Authorship;
            UiTask.Run(LoadAuthorshipAsync());
            return;
        }
        RebuildPreview();
    }

    private async Task LoadAuthorshipAsync()
    {
        var model = _model;
        var loader = AuthorshipLoader!;
        AuthorshipBox.IsEnabled = SaveButton.IsEnabled = SaveWordButton.IsEnabled = false;
        AuthorshipStatus.Text = "Leyendo el historial…";
        try
        {
            var table = await loader.LoadAsync(true);
            if (!ReferenceEquals(model, _model)) return;
            model.Authorship = table;
            if (table is not null) model.Sections |= ReportSections.Authorship;
            else AuthorshipBox.IsChecked = false;
            AuthorshipStatus.Text = loader.Error ?? "";
            RebuildPreview();
        }
        finally
        {
            if (ReferenceEquals(model, _model)) AuthorshipBox.IsEnabled = SaveButton.IsEnabled = SaveWordButton.IsEnabled = true;
        }
    }

    private void OnSave(object sender, RoutedEventArgs e) => SaveRequested?.Invoke();

    private void OnSaveWord(object sender, RoutedEventArgs e) => SaveWordRequested?.Invoke();

    /// <summary>Las mismas secciones del HTML como elementos XAML sobre fondo blanco; las imágenes se decodifican en segundo plano.</summary>
    private void RebuildPreview()
    {
        Preview.Children.Clear();
        var model = _model;
        Preview.Children.Add(Block(model.Title.Length > 0 ? model.Title : "Informe", 22, bold: true));
        string meta = string.Join(" · ", new[] { model.Student, model.Subject, model.Date, model.BoardName }.Where(t => t.Length > 0));
        Preview.Children.Add(Block(meta, 12, brush: InkSoft));
        var s = model.Sections;
        if (s.HasFlag(ReportSections.TopView) || s.HasFlag(ReportSections.Perspective))
        {
            Section("Montaje");
            if (s.HasFlag(ReportSections.TopView) && model.TopViewPng is { } top)
            {
                AddImage(top, "Vista cenital");
            }

            if (s.HasFlag(ReportSections.Perspective) && model.PerspectivePng is { } perspective)
            {
                AddImage(perspective, "Vista en perspectiva");
            }
        }

        if (s.HasFlag(ReportSections.Schematic) && model.SchematicSvg is { } svg)
        {
            Section("Esquema");
            AddSvg(svg);
        }

        if (s.HasFlag(ReportSections.Materials))
        {
            Section("Lista de materiales");
            AddTable(model.Materials, "El montaje no tiene piezas ni cables.");
        }

        if (s.HasFlag(ReportSections.Connections))
        {
            Section("Tabla de conexiones");
            AddTable(model.Connections, "El montaje no tiene conexiones.");
        }

        if (s.HasFlag(ReportSections.Measurements))
        {
            Section("Medidas");
            AddTable(model.Measurements, "No hay medidas anotadas.");
        }

        if (s.HasFlag(ReportSections.Scope))
        {
            Section("Osciloscopio");
            if (model.ScopeCaptures.Count == 0)
            {
                Preview.Children.Add(Block("Sin capturas del osciloscopio.", 12, brush: InkSoft));
            }

            foreach (var capture in model.ScopeCaptures)
            {
                AddImage(capture, "Captura del osciloscopio");
            }
        }

        if (s.HasFlag(ReportSections.Warnings))
        {
            Section("Avisos pendientes");
            if (model.Warnings.Count == 0)
            {
                Preview.Children.Add(Block("Sin avisos: el montaje está limpio.", 12, brush: InkSoft));
            }

            foreach (var warning in model.Warnings)
            {
                Preview.Children.Add(Block("· " + warning, 12));
            }
        }

        if (s.HasFlag(ReportSections.Guide))
        {
            Section("Guía");
            Preview.Children.Add(Block(model.GuideLine ?? "Sin guía abierta.", 12));
        }

        if (s.HasFlag(ReportSections.Notes))
        {
            Section("Notas");
            Preview.Children.Add(Block(model.Notes.Length > 0 ? model.Notes : "Sin notas.", 12, wrap: true));
        }

        if (s.HasFlag(ReportSections.Authorship))
        {
            Section("Quién hizo qué");
            AddTable(model.Authorship, "No hay partes ni historial declarados.");
            Preview.Children.Add(Block(Unicomp.Core.Collab.ProjectTeam.AuthorshipNote, 12, wrap: true));
        }
        if (s.HasFlag(ReportSections.Comments))
        {
            Section("Anexo: comentarios resueltos");
            AddTable(model.Comments, "No hay comentarios resueltos.");
        }
    }

    private void Section(string title)
    {
        var block = Block(title, 15, bold: true);
        block.Foreground = Theme.ThemeResources.Brush("PaperAccentBrush");
        Preview.Children.Add(block);
    }

    private static TextBlock Block(string text, double size, bool bold = false, bool wrap = false, Brush? brush = null) =>
        new()
        {
            Text = text,
            FontSize = size,
            Foreground = brush ?? Ink,
            FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        };

    private void AddImage(byte[] png, string caption)
    {
        var image = new Image { Stretch = Stretch.Uniform, MaxHeight = 360 };
        Preview.Children.Add(image);
        UiTask.Run(async () =>
        {
            var source = new BitmapImage();
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(png.AsBuffer());
            stream.Seek(0);
            await source.SetSourceAsync(stream);
            image.Source = source;
        });
        Preview.Children.Add(Block(caption, 11, brush: InkSoft));
    }

    private void AddSvg(string svg)
    {
        var image = new Image { Stretch = Stretch.Uniform, MaxHeight = 360 };
        Preview.Children.Add(image);
        UiTask.Run(async () =>
        {
            var source = new SvgImageSource { RasterizePixelWidth = 900 };
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(svg).AsBuffer());
            stream.Seek(0);
            await source.SetSourceAsync(stream);
            image.Source = source;
        });
    }

    private void AddTable(ReportTable? table, string empty)
    {
        if (table is null || table.Rows.Count == 0)
        {
            Preview.Children.Add(Block(empty, 12, brush: InkSoft));
            return;
        }

        var grid = new Grid { ColumnSpacing = 16 };
        for (int i = 0; i < table.Header.Count; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        }

        grid.RowDefinitions.Add(new RowDefinition());
        for (int i = 0; i < table.Header.Count; i++)
        {
            var cell = Block(table.Header[i], 12, bold: true);
            Grid.SetColumn(cell, i);
            grid.Children.Add(cell);
        }

        foreach (var row in table.Rows)
        {
            grid.RowDefinitions.Add(new RowDefinition());
            for (int i = 0; i < row.Count && i < table.Header.Count; i++)
            {
                var cell = Block(row[i], 12);
                Grid.SetRow(cell, grid.RowDefinitions.Count - 1);
                Grid.SetColumn(cell, i);
                grid.Children.Add(cell);
            }
        }

        Preview.Children.Add(grid);
    }
}
