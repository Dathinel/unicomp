// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Unicomp.App.Services;
using Unicomp.App.Services.Micros;
using Unicomp.App.Services.Settings;
using Unicomp.App.Services.Shortcuts;
using Unicomp.App.Theme;
using Unicomp.App.Views.Preferences.Logic;
using Unicomp.App.Views.Shortcuts;

namespace Unicomp.App.Views.Preferences;

/// <summary>
/// Preferencias sobre un <see cref="AppSettings.Clone"/>: el tema y el acento se previsualizan al momento, Guardar copia
/// la copia a los ajustes vivos (<see cref="PreferencesDraft.Commit"/>) y Cancelar vuelve a aplicar los vivos.
/// </summary>
internal sealed partial class PreferencesView : UserControl
{
    private AppSettings? _live;
    private AppSettings _draft = new();
    private IReadOnlyList<string> _boards = [];
    private bool _loading;

    public PreferencesView()
    {
        InitializeComponent();
        foreach ((_, string label) in PreferencesDraft.ThemeChoices) ThemeBox.Items.Add(label);
        foreach (int scale in AppSettings.Scales) ScaleBox.Items.Add($"{scale} %");
        foreach ((string label, _) in PreferencesDraft.Views) ViewBox.Items.Add(label);
        foreach ((string label, _) in PreferencesDraft.Speeds) SpeedBox.Items.Add(label);
        DataFolderText.Text = AppDataPaths.Root;
        TeamColorBox.Items.Add("Automático (del alias)");
        foreach ((string name, _) in Core.Collab.TeamIdentity.Palette) TeamColorBox.Items.Add(name);
    }

    public void Attach(AppSettings live, ShortcutRegistry registry, IReadOnlyList<string> boards)
    {
        _live = live;
        _draft = live.Clone();
        _boards = boards.Contains(_draft.DefaultBoard) ? boards : [.. boards, _draft.DefaultBoard];
        ShortcutsTab.Content = new ShortcutsView(registry);
        _loading = true;
        AppSettings s = _draft;
        ThemeBox.SelectedIndex = Math.Max(0, PreferencesDraft.ThemeChoices.ToList().FindIndex(c => c.Setting == s.Theme));
        ScaleBox.SelectedIndex = Math.Max(0, AppSettings.Scales.ToList().IndexOf(s.UiScale));
        AccentPicker.Color = ThemeResources.ToColor(s.Accent ?? ThemeResources.Current["AccentColor"]);
        StudentBox.Text = s.StudentName ?? "";
        SubjectBox.Text = s.Subject ?? "";
        StartPageBox.IsChecked = s.ShowStartPage;
        ViewBox.SelectedIndex = Math.Max(0, PreferencesDraft.Views.ToList().FindIndex(v => v.View == s.DefaultView));
        GridBox.IsChecked = s.ShowGrid;
        PinLabelsBox.IsChecked = s.ShowPinLabels;
        FlowBox.IsChecked = s.AnimateFlow;
        PresentationBox.IsChecked = s.Presentation;
        BenchBox.IsChecked = s.OpenBenchOnMeasure;
        SpeedBox.SelectedIndex = PreferencesDraft.SpeedIndex(s.SimulationSpeed);
        StepBox.Value = s.SimulationStepMicros;
        SoundBox.IsChecked = s.Sound;
        CameraBox.IsChecked = s.CameraServer;
        CameraPortBox.Value = s.CameraPort;
        AutosaveBox.Value = s.AutosaveMinutes;
        UpdatesBox.IsChecked = s.CheckForUpdates;
        BoardBox.Items.Clear();
        foreach (string board in _boards) BoardBox.Items.Add(board.Replace('_', ' '));
        BoardBox.SelectedIndex = _boards.ToList().IndexOf(s.DefaultBoard);
        Esp32ModuleBox.Text = s.Esp32ModuleFolder ?? "";
        UpdateModuleStatus();
        ArduinoCliBox.Text = s.ArduinoCli ?? "";
        UpdateCliStatus();
        OpenScadBox.Text = s.OpenScad ?? "";
        BlenderBox.Text = s.Blender ?? "";
        TeamAliasBox.Text = s.TeamAlias ?? "";
        HistoryKeepBox.Value = s.HistoryKeep;
        TeamInitialsBox.Text = s.TeamInitials is { } initials && s.Team is { } team && initials != Core.Collab.TeamIdentity.InitialsOf(team.Alias) ? initials : "";
        int color = Core.Collab.TeamIdentity.Palette.ToList().FindIndex(c => c.Hex == s.TeamColor);
        TeamColorBox.SelectedIndex = s.Team is { } chosen && color >= 0 && s.TeamColor != Core.Collab.TeamIdentity.ColorFor(chosen.Alias) ? color + 1 : 0;
        AgentGateBox.IsChecked = s.AgentGate;
        AgentFoldersBox.Text = string.Join('\n', s.AgentFolders);
        UpdateTeam();
        UpdateOpenScadStatus();
        UpdateAccent();
        _loading = false;
    }

    private void OnAgentGateChecked(object sender, RoutedEventArgs e)
    {
        if (!_loading && _draft.AgentTokenHash is null) OnAgentToken(sender, e);
    }

    /// <summary>El token nuevo invalida el anterior al guardar; en los ajustes solo queda su hash.</summary>
    private void OnAgentToken(object sender, RoutedEventArgs e)
    {
        string token = Services.Agent.AgentPipe.NewToken();
        _draft.AgentTokenHash = Services.Agent.AgentPipe.HashOf(token);
        AgentTokenBox.Text = token;
    }

    /// <summary>Guardar: lo que muestran los controles a la copia y de ahí a los ajustes vivos; el tema queda aplicado.</summary>
    public void Apply()
    {
        if (_live is not { } live) return;
        AppSettings s = _draft;
        s.UiScale = AppSettings.Scales[Math.Max(0, ScaleBox.SelectedIndex)];
        s.StudentName = StudentBox.Text;
        s.Subject = SubjectBox.Text;
        s.ShowStartPage = StartPageBox.IsChecked == true;
        s.DefaultView = PreferencesDraft.Views[Math.Max(0, ViewBox.SelectedIndex)].View;
        s.ShowGrid = GridBox.IsChecked == true;
        s.ShowPinLabels = PinLabelsBox.IsChecked == true;
        s.AnimateFlow = FlowBox.IsChecked == true;
        s.Presentation = PresentationBox.IsChecked == true;
        s.OpenBenchOnMeasure = BenchBox.IsChecked == true;
        s.SimulationSpeed = PreferencesDraft.Speeds[Math.Max(0, SpeedBox.SelectedIndex)].Speed;
        s.SimulationStepMicros = double.IsFinite(StepBox.Value) ? (int)Math.Round(StepBox.Value) : s.SimulationStepMicros;
        s.Sound = SoundBox.IsChecked == true;
        s.CameraServer = CameraBox.IsChecked == true;
        s.CameraPort = double.IsFinite(CameraPortBox.Value) ? (int)Math.Round(CameraPortBox.Value) : s.CameraPort;
        s.AutosaveMinutes = double.IsFinite(AutosaveBox.Value) ? (int)Math.Round(AutosaveBox.Value) : s.AutosaveMinutes;
        s.CheckForUpdates = UpdatesBox.IsChecked == true;
        s.DefaultBoard = BoardBox.SelectedIndex >= 0 ? _boards[BoardBox.SelectedIndex] : s.DefaultBoard;
        s.Esp32ModuleFolder = Esp32ModuleBox.Text;
        s.ArduinoCli = ArduinoCliBox.Text;
        s.OpenScad = OpenScadBox.Text;
        s.Blender = BlenderBox.Text;
        s.TeamAlias = TeamAliasBox.Text;
        s.HistoryKeep = double.IsFinite(HistoryKeepBox.Value) ? (int)Math.Round(HistoryKeepBox.Value) : s.HistoryKeep;
        s.TeamInitials = TeamInitialsBox.Text;
        s.TeamColor = TeamColorBox.SelectedIndex > 0 ? Core.Collab.TeamIdentity.Palette[TeamColorBox.SelectedIndex - 1].Hex : null;
        s.AgentGate = AgentGateBox.IsChecked == true;
        s.AgentFolders = [.. AgentFoldersBox.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
        PreferencesDraft.Commit(s, live);
        ThemeResources.ApplyCurrent(live);
    }

    /// <summary>Cancelar: fuera la vista previa del tema y del acento.</summary>
    public void Discard()
    {
        if (_live is { } live) ThemeResources.ApplyCurrent(live);
    }

    /// <summary>Para la autoprueba: elige un tema en el desplegable (y con ello lo previsualiza).</summary>
    internal void SelectThemeForSelfTest(string theme) =>
        ThemeBox.SelectedIndex = PreferencesDraft.ThemeChoices.ToList().FindIndex(c => c.Setting == theme);

    private void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        _draft.Theme = PreferencesDraft.ThemeChoices[Math.Max(0, ThemeBox.SelectedIndex)].Setting;
        Preview();
    }

    private void OnAccentChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        if (_loading) return;
        _draft.AccentColor = ColorMath.ToHex(ThemeResources.ToArgb(args.NewColor));
        Preview();
    }

    private void OnAccentFromThemeClick(object sender, RoutedEventArgs e)
    {
        _draft.AccentColor = null;
        Preview();
    }

    private void OnModuleFolderChanged(object sender, TextChangedEventArgs e) => UpdateModuleStatus();

    // Dónde se encontraría el módulo con la carpeta escrita, sin esperar a Guardar.
    private void UpdateModuleStatus()
    {
        string folder = Esp32ModuleBox.Text;
        string? usable = !string.IsNullOrWhiteSpace(folder) && Path.IsPathFullyQualified(folder.Trim()) ? folder.Trim() : null;
        Esp32ModuleStatus.Text = PreferencesDraft.ModuleStatus(folder, McuModuleLocator.FindEsp32(usable));
    }

    private void OnArduinoCliChanged(object sender, TextChangedEventArgs e) => UpdateCliStatus();

    private void OnOpenScadChanged(object sender, TextChangedEventArgs e) => UpdateOpenScadStatus();

    private void UpdateOpenScadStatus()
    {
        string path = OpenScadBox.Text.Trim();
        string? usable = path.Length > 0 && Path.IsPathFullyQualified(path) ? path : null;
        string? found = usable is null ? Core.Mechanics.OpenScad.Find() : Core.Mechanics.OpenScad.Find(usable, programFiles: "", path: "");
        OpenScadStatus.Text = PreferencesDraft.OpenScadStatus(path, found);
    }

    private void UpdateCliStatus()
    {
        string path = ArduinoCliBox.Text.Trim();
        string? usable = path.Length > 0 && Path.IsPathFullyQualified(path) ? path : null;
        var found = usable is null ? ArduinoToolchain.Detect() : ArduinoToolchain.Detect(usable, programFiles: "", localAppData: "", path: "", packageFolders: []);
        ArduinoCliStatus.Text = PreferencesDraft.CliStatus(path, found);
    }

    private void OnTeamChanged(object sender, TextChangedEventArgs e) => UpdateTeam();

    private void OnTeamColorChanged(object sender, SelectionChangedEventArgs e) => UpdateTeam();

    // La chincheta de muestra con las iniciales y el color que verán los demás, o por qué el alias no vale.
    private void UpdateTeam()
    {
        string? color = TeamColorBox.SelectedIndex > 0 ? Core.Collab.TeamIdentity.Palette[TeamColorBox.SelectedIndex - 1].Hex : null;
        var (_, problem) = Core.Collab.TeamIdentity.CleanAlias(TeamAliasBox.Text);
        var team = Core.Collab.TeamIdentity.From(TeamAliasBox.Text, color, TeamInitialsBox.Text);
        TeamBadge.Visibility = team is null ? Visibility.Collapsed : Visibility.Visible;
        if (team is not null)
        {
            TeamBadge.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(ThemeResources.ToColor(0xFF000000 | AppSettings.ParseRgb(team.Color)!.Value));
            TeamBadgeText.Text = team.Initials;
        }
        TeamStatus.Text = problem ?? (team is null ? "Sin alias: Unicomp te lo pedirá la primera vez que comentes o guardes una versión." : $"Los demás te verán como «{team.Alias}».");
    }

    private void Preview()
    {
        ThemeResources.ApplyCurrent(_draft);
        UpdateAccent();
    }

    // La muestra lleva el acento aplicado (ya ajustado a 3:1 si hizo falta) y la nota dice cuándo se tocó.
    private void UpdateAccent()
    {
        AccentSwatch.Background = ThemeResources.Brush("AccentBrush");
        if (_draft.Accent is { } accent && Themes.FitAccent(Themes.Resolve(_draft.Theme, ThemeResources.WindowsIsLight()), accent) is (uint fitted, true))
        {
            AccentNote.Text = $"El acento no llega a 3:1 sobre los paneles; se usa {ColorMath.ToHex(fitted)}.";
            AccentNote.Visibility = Visibility.Visible;
        }
        else
        {
            AccentNote.Visibility = Visibility.Collapsed;
        }
    }
}
