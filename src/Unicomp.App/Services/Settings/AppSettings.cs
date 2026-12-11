// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Unicomp.App.Services.Settings;

/// <summary>Qué se ve en el lienzo (diseno.md §3.2).</summary>
public enum CanvasView
{
    Assembly,
    Schematic,
    Split,

    /// <summary>La pestaña Mecánica (diseno-mecanica.md §9): la escena de Mechanics con su panel de piezas, comprobaciones y Fabricar, y el contexto Boceto del CAD (diseno-cad.md §8.1, C1).</summary>
    Mechanics,

    /// <summary>La pestaña Código (diseno-micros-fisica.md §3.1, F2.4): el programa de cada micro con su editor.</summary>
    Code,
}

/// <summary>Preferencias de la persona que sobreviven entre sesiones (<c>ajustes.json</c>; contenido en diseno.md §3.9).</summary>
public sealed class AppSettings
{
    /// <summary>1: primera versión de la fase 4. Al subirla, <see cref="Normalize"/> migra lo viejo por tramos de versión.</summary>
    public const int CurrentVersion = 1;

    public const double DefaultWindowWidth = 1440;
    public const double DefaultWindowHeight = 900;
    public const double DefaultCatalogWidth = 280;
    public const double DefaultRightPanelWidth = 320;
    public const double DefaultBenchShare = 0.25;
    public const double DefaultTimelineHeight = 240;
    public const int MaxRecentFiles = 10;
    public const int MaxRecentComponents = 8;

    public const string GraphiteTheme = "grafito";
    public const string LightTheme = "claro";
    public const string FollowWindowsTheme = "windows";
    public const string HighContrastTheme = "contraste";
    public const string CreamTheme = "crema";
    public const string MidnightTheme = "medianoche";
    public static IReadOnlyList<string> Themes { get; } = [GraphiteTheme, LightTheme, FollowWindowsTheme, HighContrastTheme, CreamTheme, MidnightTheme];

    /// <summary>Escalas de la interfaz, en por ciento.</summary>
    public static IReadOnlyList<int> Scales { get; } = [90, 100, 110, 125];

    public int Version { get; set; } = CurrentVersion;

    // Ventana, en DIP; 0 (tamaño) o nulo (posición) para el de fábrica.
    public double WindowWidth { get; set; }
    public double WindowHeight { get; set; }
    public double? WindowX { get; set; }
    public double? WindowY { get; set; }
    public bool WindowMaximized { get; set; }

    // Paneles acoplables.
    public double CatalogWidth { get; set; } = DefaultCatalogWidth;
    public double RightPanelWidth { get; set; } = DefaultRightPanelWidth;
    /// <summary>Alto del banco como parte del alto de la ventana.</summary>
    public double BenchShare { get; set; } = DefaultBenchShare;
    /// <summary>Alto del panel de animación (A1) en píxeles independientes del DPI.</summary>
    public double TimelineHeight { get; set; } = DefaultTimelineHeight;
    public bool CatalogCollapsed { get; set; }
    public bool RightPanelCollapsed { get; set; }
    /// <summary>Banco cerrado del todo (sin fila ni separador); Ctrl+B, la × y el separador hasta abajo (B13).</summary>
    public bool BenchCollapsed { get; set; } = true;
    public string RightPanelTab { get; set; } = "inspector";
    public string BenchTab { get; set; } = "multimetro";
    public CanvasView DefaultView { get; set; } = CanvasView.Assembly;

    // Catálogo.
    public bool CatalogGrid { get; set; } = true;
    /// <summary>Secciones abiertas (true) o plegadas (false), del catálogo y del inspector; las que faltan siguen su valor de fábrica.</summary>
    public Dictionary<string, bool> Sections { get; set; } = [];
    public List<string> Favorites { get; set; } = [];
    public List<string> RecentComponents { get; set; } = [];

    /// <summary>Lo que tardó cada fase de las operaciones largas en las últimas ejecuciones (segundos, hasta 5 por clave): de ahí salen el porcentaje y el «quedan ~6 s» de la barra de progreso (diseno-progreso.md).</summary>
    public Dictionary<string, List<double>> PhaseDurations { get; set; } = [];

    // Archivos y última carpeta por diálogo.
    public List<string> RecentFiles { get; set; } = [];
    public string? LastOpenFolder { get; set; }
    public string? LastSaveFolder { get; set; }
    public string? LastGuideFolder { get; set; }
    public string? LastExportFolder { get; set; }
    public string? LastReportFolder { get; set; }

    // Apariencia.
    public string Theme { get; set; } = GraphiteTheme;
    /// <summary>Acento propio en <c>#RRGGBB</c>; nulo, el del tema.</summary>
    public string? AccentColor { get; set; }
    public int UiScale { get; set; } = 100;
    /// <summary>Trazos del esquema ×2, cables 3D más gruesos y texto +2 pt (diseno.md §3.2).</summary>
    public bool Presentation { get; set; }

    /// <summary>El acento como ARGB opaco, o nulo si se usa el del tema.</summary>
    [JsonIgnore]
    public uint? Accent => ParseRgb(AccentColor) is { } rgb ? 0xFF000000 | rgb : null;

    // Lienzo.
    public bool ShowGrid { get; set; } = true;
    public bool ShowPinLabels { get; set; }
    /// <summary>Capas visibles (<see cref="LayerWires"/>, <see cref="LayerLabels"/>, <see cref="LayerWarnings"/>, <see cref="LayerGuide"/>); las que faltan se ven.</summary>
    public Dictionary<string, bool> Layers { get; set; } = [];

    public const string LayerWires = "cables";
    public const string LayerLabels = "etiquetas";
    public const string LayerWarnings = "avisos";
    public const string LayerComments = "comentarios";
    public const string LayerGuide = "guia";
    /// <summary>Tensión de cada red y corriente de cada pieza sobre el esquema mientras se simula.</summary>
    public const string LayerLive = "simulacion";

    /// <summary>La capa se ve (de fábrica, todas).</summary>
    public bool LayerVisible(string layer) => !Layers.TryGetValue(layer, out bool visible) || visible;

    /// <summary>Oculta la capa o la vuelve a mostrar; devuelve si queda visible.</summary>
    public bool ToggleLayer(string layer) => Layers[layer] = !LayerVisible(layer);
    public bool AnimateFlow { get; set; } = true;
    public bool Sound { get; set; }
    /// <summary>Las cámaras del montaje por MJPEG local en 127.0.0.1 (F6); solo se abre un puerto si el montaje tiene una pieza con cámara.</summary>
    public bool CameraServer { get; set; } = true;
    /// <summary>Puerto del MJPEG local; si está ocupado, uno libre (se ve en el inspector de la cámara).</summary>
    public int CameraPort { get; set; } = 8090;
    /// <summary>La puerta para agentes con la app abierta (docspi-agentes.md §4): apagada de fábrica.</summary>
    public bool AgentGate { get; set; }
    /// <summary>SHA-256 del token de la puerta: el token solo se enseña al generarlo y no se guarda.</summary>
    public string? AgentTokenHash { get; set; }
    /// <summary>Carpetas donde un agente puede leer y escribir por la puerta; vacía de fábrica.</summary>
    public List<string> AgentFolders { get; set; } = [];
    /// <summary>Medir reabre el banco si está cerrado (B13).</summary>
    public bool OpenBenchOnMeasure { get; set; } = true;

    // Simulación.
    /// <summary>Paso del integrador en microsegundos (<c>LiveSimulation.StepSeconds</c> de fábrica).</summary>
    public int SimulationStepMicros { get; set; } = 100;
    /// <summary>Tiempo simulado por tiempo real: 1 es tiempo real, 0,1 lento; 0, lo más rápido posible.</summary>
    public double SimulationSpeed { get; set; } = 1;

    // Micros y física.
    /// <summary>Carpeta del módulo del ESP32 (<c>unicomp-mcu-esp32.exe</c>); nula, se busca en <c>UNICOMP_ENTORNO</c> y en el <c>.entorno</c> del árbol.</summary>
    public string? Esp32ModuleFolder { get; set; }

    /// <summary><c>arduino-cli.exe</c> (o su carpeta) para compilar el firmware; nulo, el del Arduino IDE instalado o el del PATH.</summary>
    public string? ArduinoCli { get; set; }

    /// <summary><c>openscad.exe</c> (o su carpeta) para las piezas de .scad (diseno-cad.md §7.1); nulo, el de Program Files o el del PATH.</summary>
    public string? OpenScad { get; set; }
    public string? Blender { get; set; }

    public int AutosaveMinutes { get; set; } = 2;
    public bool CheckForUpdates { get; set; } = true;
    public DateTimeOffset? LastUpdateCheck { get; set; }
    public string? DismissedUpdateVersion { get; set; }

    /// <summary>«No volver a mostrar» del aviso de un firmware que no duerme (§2.4.5): el micro emulado va a ×0,15.</summary>
    public bool HideSlowFirmwareNotice { get; set; }

    // Primer arranque.
    public string? AcceptedMicrosoftTermsVersion { get; set; }
    public bool ShowStartPage { get; set; } = true;
    public bool TutorialSeen { get; set; }
    public bool HintsEnabled { get; set; } = true;
    public List<string> HintsShown { get; set; } = [];

    // Informe y montajes nuevos.
    public string? StudentName { get; set; }
    public string? Subject { get; set; }
    public string DefaultBoard { get; set; } = "Protoboard_830";

    // Equipo (ronda E0): alias, color e iniciales con que se firman comentarios y versiones; sin correo ni cuenta.
    public string? TeamAlias { get; set; }
    public string? TeamColor { get; set; }
    public string? TeamInitials { get; set; }

    /// <summary>
    /// Cuántas versiones automáticas (al exportar, al entregar el informe, al restaurar) guarda el historial de cada proyecto; las
    /// que el alumno guarda con nombre se quedan siempre (E2). 0: ninguna automática.
    /// </summary>
    public int HistoryKeep { get; set; } = 20;

    /// <summary>La identidad en el grupo, o null si no se ha puesto alias.</summary>
    [JsonIgnore]
    public Core.Collab.TeamIdentity? Team => Core.Collab.TeamIdentity.From(TeamAlias, TeamColor, TeamInitials);

    /// <summary>Pone el archivo el primero de los recientes, sin repetirlo y con un máximo.</summary>
    public void AddRecentFile(string path) => Push(RecentFiles, path, MaxRecentFiles);

    public void AddRecentComponent(string id) => Push(RecentComponents, id, MaxRecentComponents);

    /// <summary>Una copia independiente (por el mismo JSON con que se guarda): Preferencias trabaja sobre ella hasta Guardar.</summary>
    public AppSettings Clone() =>
        JsonSerializer.Deserialize(JsonSerializer.Serialize(this, SettingsJsonContext.Default.AppSettings), SettingsJsonContext.Default.AppSettings)
        ?? throw new InvalidOperationException("No se pudieron copiar los ajustes.");

    /// <summary>Corrige lo que no tenga sentido (un archivo editado a mano, o de otra pantalla).</summary>
    public void Normalize()
    {
        Version = Math.Max(Version, CurrentVersion);
        PhaseDurations ??= [];
        AgentFolders ??= [];
        WindowWidth = WindowWidth == 0 ? 0 : Clamp(WindowWidth, 800, 10000, 0);
        WindowHeight = WindowHeight == 0 ? 0 : Clamp(WindowHeight, 500, 10000, 0);
        WindowX = WindowX is { } x && double.IsFinite(x) ? Math.Clamp(x, -20000, 20000) : null;
        WindowY = WindowY is { } y && double.IsFinite(y) ? Math.Clamp(y, -20000, 20000) : null;
        CatalogWidth = Clamp(CatalogWidth, 200, 600, DefaultCatalogWidth);
        RightPanelWidth = Clamp(RightPanelWidth, 240, 700, DefaultRightPanelWidth);
        BenchShare = Clamp(BenchShare, 0.1, 0.6, DefaultBenchShare);
        TimelineHeight = Clamp(TimelineHeight, 140, 900, DefaultTimelineHeight);
        RightPanelTab = Clean(RightPanelTab) ?? "inspector";
        BenchTab = Clean(BenchTab) ?? "multimetro";
        if (!Enum.IsDefined(DefaultView))
        {
            DefaultView = CanvasView.Assembly;
        }

        Sections ??= [];
        Layers ??= [];
        Favorites = CleanList(Favorites, int.MaxValue);
        RecentComponents = CleanList(RecentComponents, MaxRecentComponents);
        RecentFiles = CleanList(RecentFiles, MaxRecentFiles);
        LastOpenFolder = Folder(LastOpenFolder);
        LastSaveFolder = Folder(LastSaveFolder);
        LastGuideFolder = Folder(LastGuideFolder);
        LastExportFolder = Folder(LastExportFolder);
        LastReportFolder = Folder(LastReportFolder);
        Theme = Themes.Contains(Theme?.Trim().ToLowerInvariant() ?? "") ? Theme!.Trim().ToLowerInvariant() : GraphiteTheme;
        AccentColor = ParseRgb(AccentColor) is { } rgb ? $"#{rgb:X6}" : null;
        UiScale = Scales.Contains(UiScale) ? UiScale : 100;
        SimulationStepMicros = Math.Clamp(SimulationStepMicros, 1, 10000);
        SimulationSpeed = Clamp(SimulationSpeed, 0, 100, 1);
        Esp32ModuleFolder = Folder(Esp32ModuleFolder);
        ArduinoCli = Folder(ArduinoCli);
        OpenScad = Folder(OpenScad);
        Blender = Folder(Blender);
        AutosaveMinutes = Math.Clamp(AutosaveMinutes, 1, 30);
        HistoryKeep = Math.Clamp(HistoryKeep, 0, 1000);
        DismissedUpdateVersion = Clean(DismissedUpdateVersion);
        HintsShown = CleanList(HintsShown, int.MaxValue);
        StudentName = Clean(StudentName);
        Subject = Clean(Subject);
        DefaultBoard = Clean(DefaultBoard) ?? "Protoboard_830";
        var team = Core.Collab.TeamIdentity.From(TeamAlias, TeamColor, TeamInitials);
        (TeamAlias, TeamColor, TeamInitials) = (team?.Alias, team?.Color, team?.Initials);
    }

    /// <summary>El acento como RGB de 24 bits, o nulo si no es <c>#RRGGBB</c> (con o sin almohadilla).</summary>
    public static uint? ParseRgb(string? text)
    {
        string hex = (text ?? "").Trim().TrimStart('#');
        return hex.Length == 6 && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb) ? rgb : null;
    }

    private static void Push(List<string> list, string item, int max)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(item);
        list.RemoveAll(p => string.Equals(p, item, StringComparison.OrdinalIgnoreCase));
        list.Insert(0, item);
        if (list.Count > max)
        {
            list.RemoveRange(max, list.Count - max);
        }
    }

    private static double Clamp(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static List<string> CleanList(List<string>? list, int max) =>
        [.. (list ?? []).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Take(max)];

    // Una carpeta solo vale si es una ruta completa (un archivo externo no puede apuntar a una relativa).
    private static string? Folder(string? folder) =>
        Clean(folder) is { } f && f.IndexOfAny(Path.GetInvalidPathChars()) < 0 && Path.IsPathFullyQualified(f) ? f : null;
}
