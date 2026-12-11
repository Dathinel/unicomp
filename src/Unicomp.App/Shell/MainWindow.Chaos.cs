// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Rodaje.App.Services;
using Rodaje.App.Services.Crashes;
using Rodaje.App.Services.Shortcuts;
using Unicomp.App.Services;
using Unicomp.App.Services.Chaos;
using Unicomp.App.Services.Micros;
using Unicomp.App.Services.Shortcuts;
using Unicomp.Core.Guides;
using Unicomp.Core.Serialization;
using Unicomp.Core.Sync;
using Windows.Foundation;
using Windows.Graphics;

namespace Unicomp.App.Shell;

/// <summary>
/// <c>--caos semilla minutos [--proyecto ruta|estacion]</c> (docs\caos.md): una persona errática con la app real y de fondo. Elige con
/// <see cref="Random"/> de esa semilla entre teclas y atajos, acciones del catálogo de atajos, controles a la vista y en menús y
/// diálogos (por sus <see cref="AutomationPeer"/>), piezas del catálogo, clics y arrastres en el 3D y el esquema, vistas, tamaños de
/// ventana, código, deshacer en ráfaga, simular, compilar, depurar, animar, exportar, archivos del corpus hostil, cancelar a mitad y
/// matar procesos hijos. Tras cada paso comprueba los invariantes (docs\caos.md) y cada fallo va a <c>caos.log</c> con una etiqueta en
/// mayúsculas; sale con 0 si no hubo ninguno y con 2 si los hubo. Diálogos de archivo, portapapeles y programas externos simulados.
/// </summary>
internal sealed partial class MainWindow
{
    private static string? s_chaosLogPath;
    private ChaosDriver? _chaos;

    /// <summary>Marca una etapa del cierre en <c>caos.log</c> (solo en el modo caos): un cierre nativo deja así la última a la que llegó.</summary>
    internal static void ChaosMark(string stage)
    {
        if (s_chaosLogPath is not { } path) return;
        try
        {
            using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            stream.Write(System.Text.Encoding.UTF8.GetBytes("cierre\t" + stage + "\n"));
            stream.Flush(flushToDisk: true);
        }
        catch (IOException)
        {
        }
    }

    private void SetUpChaos(ChaosOptions? options)
    {
        if (options is null) return;
        string root = AppDataPaths.Root;
        s_chaosLogPath = Path.Combine(root, "caos.log");
        var log = new ChaosLog(s_chaosLogPath);
        var chaos = new ChaosDriver(this, options, root, log);
        _chaos = chaos;
        // Nunca suena (alguien usa el equipo) ni sale nada de la carpeta de la corrida.
        _settings.Current.Sound = false;
        SystemAccess.Sandbox = text => log.Line($"{chaos.Step}\t  {text}");
        FileDialogs.FakeOpen = chaos.FakeOpen;
        FileDialogs.FakeSave = chaos.FakeSave;
        App.UnexpectedReported += chaos.Unexpected;
        // Si la ventana se cierra antes de tiempo, el bucle no vuelve: la salida queda en 4.
        Program.ExitCode = 4;
        Closed += (_, _) => chaos.WindowClosed();
        var start = UiTimers.Create(DispatcherQueue);
        start.Interval = TimeSpan.FromMilliseconds(500);
        start.Tick += (_, _) =>
        {
            if (!_firstFrame || Session is null) return;
            start.Stop();
            UiTask.Run(chaos.RunAsync());
        };
        start.Start();
    }

    private sealed partial class ChaosDriver(MainWindow w, ChaosOptions options, string root, ChaosLog log) : IDisposable
    {
        /// <summary>Lo que no se toca: sale del equipo (red, placa por USB, gestores que descargan), suena o cierra la app.</summary>
        private static readonly Regex Forbidden = new(
            @"sala|colabor|unirse|invita|anfitri|servidor|actualizaci|github|enviar|explorador|navegador|sitio web|placa real|usb|gestor de|instalar|descargar|sonido|altavoz|salir|informar de un fallo",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly HashSet<string> ForbiddenActions = new(StringComparer.Ordinal) { "file.exit", "help.updates", "sim.sound" };

        private static readonly string[] Absurd =
            ["-1", "0", "NaN", "1e9", "-1e9", "abc", "", "∞", "1,5", "1.5", "99999999999999999999", "-0", "0x10", "  7 ", new string('9', 400), "1e-30", "%", "ñandú 🌦️", "../../x", "C:\\", "<b>", "'; DROP"];

        private static readonly string[] CodeSnippets =
            ["\n", "}", "{", ";", "delay(-1);", "\nvoid loop() {\n", "#include <nada.h>\n", "int x = 1/0;", "\t", "Serial.println(\"ñ 🌦️\");", "/*", "*/", "//", "\"", "pinMode(99, OUTPUT);", new string('a', 3000)];

        private static readonly int[] RandomKeys =
        [
            .. Enumerable.Range(0x41, 26), .. Enumerable.Range(0x30, 10), .. Enumerable.Range(0x70, 12),
            0x20, 0x0D, 0x1B, 0x2E, 0x08, 0x24, 0x23, 0x21, 0x22, 0x25, 0x26, 0x27, 0x28, 0x09, 0xBB, 0xBD, 0xBC, 0xBE,
        ];

        // Los procesos hijos que se matan a mitad de trabajo (por su nombre de ejecutable).
        private static readonly Regex ChildNames = new(@"qemu|renode|gdb|arduino|clangd|openscad|language-server|jedi|python|unicomp-mcu|avr|ctags|xtensa|esptool", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // Los obreros del compilador: arduino-cli lanza uno por núcleo (g++ y cc1plus) y su número lo pone él, no la app.
        private static readonly Regex CompilerWorkers = new(@"g\+\+|gcc|cc1|collect2|ld\.exe|as\.exe|ar\.exe|conhost", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private const int MaxChildren = 24;
        private const long MaxPrivateBytes = 6L << 30;

        private readonly Random _random = new(options.Seed);
        private readonly List<(int Weight, string Name, Func<Task> Act)> _actions = [];
        private readonly Dictionary<string, DateTime> _verified = new(StringComparer.OrdinalIgnoreCase);
        private readonly string _corpusFolder = Path.Combine(root, "corpus");
        private readonly string _outputs = Path.Combine(root, "salidas");
        // Lo escrito después (no el corpus ni la copia del proyecto) es lo que tiene que leerse.
        private DateTime _started = DateTime.MaxValue;
        private IReadOnlyList<string> _corpus = [];
        private ChaosWatchdog? _watchdog;
        private CircuitViews? _baselineViews;
        private string? _baseline;
        private int _failures;
        private int _unexpected;
        private int _saved;
        private long _peakMemory;
        private int _peakChildren;
        private bool _finished;
        private bool _closed;

        public int Step { get; private set; }

        /// <summary>Lo que se está haciendo ahora (la acción o el control): el vigilante lo anota si la interfaz se cuelga.</summary>
        public string Doing { get; private set; } = "";

        public void Dispose() => _watchdog?.Dispose();

        public void Unexpected(string details)
        {
            Interlocked.Increment(ref _unexpected);
            // Desde cualquier hilo: el registro es seguro.
            string first = details.Split('\n', 2)[0];
            Fail("INESPERADO", first);
        }

        public void WindowClosed()
        {
            _closed = true;
            if (!_finished) log.Line($"{Step}\tCIERRE\tla ventana se cerró antes de tiempo");
            ChaosMark("ventana cerrada");
        }

        /// <summary>Cada aviso del InfoBar: tiene que decir la causa en español.</summary>
        public void Noticed(EditorNotification notification)
        {
            log.Line($"{Step}\t  aviso «{notification.Title}»: {Short(notification.Message, 160)}");
            if (ChaosChecks.LooksEnglish(notification.Title) || ChaosChecks.LooksEnglish(notification.Message))
            {
                Fail("INGLÉS", $"«{notification.Title}»: {notification.Message}");
            }
        }

        private void Fail(string tag, string detail)
        {
            Interlocked.Increment(ref _failures);
            log.Line($"{Step}\t{tag}\t{detail}");
        }

        private void Note(string detail) => log.Line($"{Step}\t  {detail}");

        private static string Short(string text, int max = 40) => text.Length > max ? text[..max] + "…" : text;

        private Unicomp.Core.Editor.EditorSession Session => w.Session!;

        // ---- La corrida ----

        public async Task RunAsync()
        {
            log.Line(string.Create(CultureInfo.InvariantCulture, $"caos: semilla {options.Seed}, {options.Minutes} min, proyecto {options.Project ?? "(vacío)"}, proceso {Environment.ProcessId}"));
            try
            {
                await PrepareAsync();
            }
#pragma warning disable CA1031 // Si no se puede preparar el proyecto, se anota y se sigue con lo que haya.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                Fail("PREPARAR", $"{ex.GetType().Name}: {ex.Message}");
            }

            // El vigilante, después de preparar: armar la estación de su guía (con una compilación en frío) no es un paso del caos.
            _watchdog = new ChaosWatchdog(w.DispatcherQueue, log, Path.Combine(root, "fallos"), () => Step, () => Doing);

            var clock = Stopwatch.StartNew();
            Build();
            while (clock.Elapsed.TotalMinutes < options.Minutes && !_closed)
            {
                Step++;
                _watchdog.StepStarted();
                try
                {
                    await StepAsync();
                    Check();
                    if (Step % 25 == 0) HeavyCheck();
                }
#pragma warning disable CA1031 // Lo que lanza una acción es lo que vería quien la hizo: se informa y se sigue.
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    Fail("EXCEPCIÓN", $"{ex.GetType().Name}: {ex.Message} @ {ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}");
                    App.WriteError($"caos (semilla {options.Seed}, paso {Step}): {ex}");
                }
            }

            if (_closed) return;
            log.Line(string.Create(CultureInfo.InvariantCulture, $"caos: fin tras {Step} pasos en {clock.Elapsed.TotalSeconds:0} s, {_failures} fallos, memoria máxima {_peakMemory >> 20} MB, {_peakChildren} hijos como mucho"));
            await FinishAsync();
        }

        private async Task FinishAsync()
        {
            Step++;
            _watchdog!.StepStarted();
            log.Line($"{Step}\tcierre");
            HeavyCheck();
            // Cerrar con trabajo pendiente: un guardado recién pedido y una ráfaga de deshacer y rehacer.
            for (int i = 0; i < 30; i++)
            {
                Doing = $"cierre: deshacer/rehacer {i + 1} de 30";
                w._router.Invoke(i % 3 == 2 ? "edit.redo" : "edit.undo");
                await Task.Delay(_random.Next(0, 34));
            }

            Note("30 deshacer/rehacer");
            if (_random.Next(2) == 0) Invoke("file.save");
            var children = ProcessTree.Descendants(Environment.ProcessId);
            log.Line("caos: hijos al cerrar\t" + string.Join(" ", children.Select(c => $"{c.Id}:{c.Name}")));
            _finished = true;
            Program.ExitCode = _failures == 0 && _unexpected == 0 ? 0 : 2;
            // Cerrar con cambios: Archivo › Salir pregunta y se contesta como una persona (casi siempre «No guardar»).
            var clock = Stopwatch.StartNew();
            w._router.Invoke("file.exit");
            while (!_closed && clock.Elapsed < TimeSpan.FromSeconds(40))
            {
                await Task.Delay(300);
                if (DialogGate.Current is { } dialog)
                {
                    string answer = _random.Next(10) < 8 ? "No guardar" : "Guardar";
                    Note($"al cerrar, «{dialog.Title}» → {answer}");
                    if (!PressIn(dialog, answer)) dialog.Hide();
                    await Task.Delay(300);
                    if (!_closed) w._router.Invoke("file.exit");
                }
                else if (clock.Elapsed > TimeSpan.FromSeconds(5))
                {
                    w._router.Invoke("file.exit");
                }
            }

            FileDialogs.FakeOpen = null;
            FileDialogs.FakeSave = null;
            Dispose();
            if (_closed) return;
            log.Line($"{Step}\tATASCADO\tla ventana no se cerró en 40 s con Archivo › Salir");
            Program.ExitCode = 2;
            w._allowClose = true;
            w.Close();
        }

        private static bool PressIn(DependencyObject root, string name)
        {
            var found = new List<FrameworkElement>();
            Collect(root, found);
            if (found.OfType<ButtonBase>().FirstOrDefault(b => NameOf(b).StartsWith(name, StringComparison.OrdinalIgnoreCase)) is not { } button) return false;
            if (FrameworkElementAutomationPeer.CreatePeerForElement(button)?.GetPattern(PatternInterface.Invoke) is not IInvokeProvider invoke) return false;
            invoke.Invoke();
            return true;
        }

        // ---- Preparación: el proyecto (una copia) y el corpus ----

        private async Task PrepareAsync()
        {
            var clock = Stopwatch.StartNew();
            string folder = Path.Combine(root, "proyecto");
            Directory.CreateDirectory(folder);
            string? path = options.Project switch
            {
                null => null,
                ChaosOptions.Station => await BuildStationAsync(folder),
                var given => CopyProject(given, folder),
            };
            if (path is not null && options.Project != ChaosOptions.Station) await w.OpenFileAsync(path);
            log.Line(string.Create(CultureInfo.InvariantCulture, $"caos: proyecto abierto en {clock.Elapsed.TotalSeconds:0.0} s"));
            byte[] template = path is null ? EmptyProject()
                : UnicompFolder.IsFolderPath(path) ? FolderBytes(path)
                : File.ReadAllBytes(path);
            _corpus = ChaosCorpus.Generate(_corpusFolder, template, Session.Views.Catalog, options.Seed);
            log.Line(string.Create(CultureInfo.InvariantCulture, $"caos: proyecto {(path is null ? "vacío" : Path.GetFileName(path))} listo en {clock.Elapsed.TotalSeconds:0.0} s, corpus de {_corpus.Count} archivos"));
            _started = DateTime.UtcNow;
            w.Refresh();
        }

        private static byte[] EmptyProject()
        {
            using var stream = new MemoryStream();
            UnicompFile.Save(stream, new Assembly(), null);
            return stream.ToArray();
        }

        private static byte[] FolderBytes(string path)
        {
            using var stream = new MemoryStream();
            UnicompFolder.ToZip(UnicompFolder.FolderOf(path), stream);
            return stream.ToArray();
        }

        /// <summary>Copia el proyecto dado a la carpeta de la corrida: el original nunca se toca.</summary>
        private static string CopyProject(string source, string folder)
        {
            string from = Path.GetFullPath(source);
            string to = Path.Combine(folder, Path.GetFileName(from.TrimEnd('\\', '/')));
            if (Directory.Exists(from)) CopyFolder(from, to);
            else File.Copy(from, to, overwrite: true);
            return to;
        }

        private static void CopyFolder(string from, string to)
        {
            foreach (string dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories)) Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
            Directory.CreateDirectory(to);
            foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories)) File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)), overwrite: true);
        }

        /// <summary>La estación de su guía, con una copia del sketch del entorno en su micro, guardada en la carpeta de la corrida y vuelta a abrir.</summary>
        private async Task<string> BuildStationAsync(string folder)
        {
            var session = Session;
            session.Clear();
            GuideReplay.Run(session, GuideJson.ReadFile(Path.Combine(EditorServices.GuidesDirectory, "estacion-meteorologica.json")));
            await session.Analysis;
            w.EnsureMicros(session);
            if (McuModuleLocator.StationSketch() is { } sketch && Directory.Exists(sketch)
                && MicroBench.Target(session.Views.Circuit, session.Views.Catalog, null, null) is { } micro)
            {
                string copy = Path.Combine(folder, Path.GetFileName(sketch.TrimEnd('\\', '/')));
                CopyFolder(sketch, copy);
                session.SetFirmware(micro, copy);
                await session.Analysis;
            }
            else
            {
                log.Line("caos: sin el sketch de la estación (UNICOMP_ESTACION_FIRMWARE o .entorno\\estacion): el micro va sin programa");
            }

            string path = Path.Combine(folder, "estacion.unicomp");
            await w._document!.SaveAsync(path, session.Views, () => Task.FromResult<byte[]?>(null));
            await w.OpenFileAsync(path);
            return path;
        }

        // ---- Los pasos ----

        private void Build()
        {
            Add(14, "tecla", PressKey);
            Add(12, "acción", InvokeAction);
            Add(20, "control", () => UseControlAsync(false));
            Add(6, "página y ráfaga de controles", PageBurstAsync);
            Add(5, "deshacer/rehacer en ráfaga", UndoBurst);
            Add(6, "pieza del catálogo", PlacePart);
            Add(7, "clic o arrastre en el 3D", Drag3D);
            Add(5, "clic o arrastre en el esquema", DragSchematic);
            Add(4, "vista o pestaña", SwitchView);
            Add(2, "tamaño de la ventana", ResizeWindow);
            Add(4, "editar el código", EditCodeAsync);
            Add(5, "simular", SimulateBurstAsync);
            Add(3, "compilar y cargar", () => Invoke("sim.compile"));
            Add(2, "depurar", Debug);
            Add(3, "animación", Animate);
            Add(3, "exportar", Export);
            Add(5, "archivo", FileAction);
            Add(2, "cancelar a mitad", CancelMidwayAsync);
            Add(2, "matar un proceso hijo", KillChild);
            Add(3, "cerrar a medias", CloseSomething);
            Add(2, "esperar", () => Task.Delay(_random.Next(500, 3000)));
        }

        private void Add(int weight, string name, Action act) => _actions.Add((weight, name, () => { act(); return Task.CompletedTask; }));

        private void Add(int weight, string name, Func<Task> act) => _actions.Add((weight, name, act));

        private async Task StepAsync()
        {
            int pick = _random.Next(_actions.Sum(a => a.Weight));
            foreach ((int weight, string name, Func<Task> act) in _actions)
            {
                if ((pick -= weight) >= 0) continue;
                log.Line($"{Step}\t{name}");
                await act();
                // Como una persona rápida: casi siempre sin respiro, a veces deja que la interfaz y el visor se pongan al día.
                int pause = _random.Next(10) switch { < 6 => _random.Next(0, 30), < 9 => _random.Next(30, 200), _ => _random.Next(200, 1200) };
                await Task.Delay(pause);
                return;
            }
        }

        private void Invoke(string id)
        {
            if (ForbiddenActions.Contains(id))
            {
                Note($"{id} no se usa");
                return;
            }

            Doing = id;
            Note($"{id}: {w._router.Invoke(id)}");
        }

        private void InvokeAny(params string[] ids) => Invoke(ids[_random.Next(ids.Length)]);

        private void PressKey()
        {
            IReadOnlyList<ShortcutAction> actions = w.Shortcuts.Actions;
            KeyChord chord;
            if (_random.Next(10) < 7 && actions.Count > 0)
            {
                ShortcutAction action = actions[_random.Next(actions.Count)];
                IReadOnlyList<KeyChord> keys = w.Shortcuts.GetKeys(action.Id);
                if (keys.Count == 0 || ForbiddenActions.Contains(action.Id))
                {
                    Note($"{action.Id} no tiene tecla o no se usa");
                    return;
                }

                chord = keys[_random.Next(keys.Count)];
            }
            else
            {
                var modifiers = (KeyModifiers)_random.Next(16) & (_random.Next(3) == 0 ? (KeyModifiers)7 : KeyModifiers.None);
                chord = new KeyChord(RandomKeys[_random.Next(RandomKeys.Length)], modifiers);
            }

            string? id = w.Shortcuts.FindAction(chord);
            if (id is not null && ForbiddenActions.Contains(id))
            {
                Note($"{chord.ToInvariantString()} ({id}) no se pulsa");
                return;
            }

            Doing = $"tecla {chord.ToInvariantString()} ({id})";
            Note($"{chord.ToInvariantString()} → {id ?? "(sin acción)"}: {w._keyboard?.Press(chord)}");
        }

        private void InvokeAction()
        {
            IReadOnlyList<ShortcutAction> actions = w.Shortcuts.Actions;
            Invoke(actions[_random.Next(actions.Count)].Id);
        }

        // Como la repetición del teclado (unas 30 por segundo): entre una y otra la interfaz atiende, que es lo que vigila el vigilante.
        // Todas seguidas en el mismo turno de la cola eran una ráfaga que nadie puede teclear.
        private async Task UndoBurst()
        {
            int count = _random.Next(5, 51);
            bool keys = _random.Next(2) == 0;
            Note($"{count} veces, {(keys ? "con teclas" : "con el menú")}");
            for (int i = 0; i < count; i++)
            {
                bool undo = _random.Next(3) > 0;
                Doing = $"ráfaga de deshacer/rehacer, {i + 1} de {count}";
                if (keys) w._keyboard?.Press(KeyChord.Parse(undo ? "Ctrl+Z" : "Ctrl+Y"));
                else w._router.Invoke(undo ? "edit.undo" : "edit.redo");
                await Task.Delay(_random.Next(0, 34));
            }
        }

        private void PlacePart()
        {
            var catalog = Session.Views.Catalog.Components;
            if (catalog.Count == 0) return;
            var part = catalog[_random.Next(catalog.Count)];
            Note($"{part.Id}");
            // El mismo camino que el clic en el catálogo; después un clic en el 3D (o en el esquema) lo deja donde caiga.
            w.OnCatalogPicked(part);
            if (_random.Next(4) > 0)
            {
                if (w.Canvas.ShowingSchematic) DragSchematic(clicks: true);
                else Drag3D(clicks: true);
            }
        }

        private Point RandomPoint(Size size) => _random.Next(12) switch
        {
            0 => new Point(-_random.Next(1, 500), -_random.Next(1, 500)),
            1 => new Point(size.Width + _random.Next(1, 500), size.Height + _random.Next(1, 500)),
            _ => new Point(_random.NextDouble() * Math.Max(1, size.Width), _random.NextDouble() * Math.Max(1, size.Height)),
        };

        private List<Point> RandomPath(Size size, bool click)
        {
            var path = new List<Point> { RandomPoint(size) };
            int moves = click ? 0 : _random.Next(1, 12);
            for (int i = 0; i < moves; i++) path.Add(_random.Next(3) == 0 ? RandomPoint(size) : new Point(path[^1].X + _random.Next(-80, 81), path[^1].Y + _random.Next(-80, 81)));
            return path;
        }

        private void Drag3D() => Drag3D(_random.Next(3) == 0);

        private void Drag3D(bool clicks)
        {
            Doing = "arrastre en el 3D";
            var view = w.Canvas.Assembly;
            var path = RandomPath(view.ViewportSize, clicks);
            bool right = _random.Next(8) == 0, extend = _random.Next(6) == 0;
            Note(string.Create(CultureInfo.InvariantCulture, $"{(right ? "derecho" : "izquierdo")}{(extend ? "+Ctrl" : "")} de ({path[0].X:0},{path[0].Y:0}) a ({path[^1].X:0},{path[^1].Y:0}) en {path.Count} puntos: {view.ChaosDrag(path, right, extend)}"));
        }

        private void DragSchematic() => DragSchematic(_random.Next(3) == 0);

        private void DragSchematic(bool clicks)
        {
            Doing = "arrastre en el esquema";
            var view = w.Canvas.Schematic;
            var path = RandomPath(new Size(view.ActualWidth, view.ActualHeight), clicks);
            bool right = _random.Next(8) == 0, ctrl = _random.Next(6) == 0;
            Note(string.Create(CultureInfo.InvariantCulture, $"{(right ? "derecho" : "izquierdo")}{(ctrl ? "+Ctrl" : "")} de ({path[0].X:0},{path[0].Y:0}) a ({path[^1].X:0},{path[^1].Y:0}) en {path.Count} puntos: {view.ChaosDrag(path, right, ctrl)}"));
        }

        private void SwitchView() => InvokeAny("view.assembly", "view.schematic", "view.split", "view.mechanics", "view.code", "view.sketch", "view.part", "view.drawing",
            "view.cycle", "view.bench", "view.timeline", "view.rightPanel", "view.catalog", "view.team", "help.shortcuts", "file.preferences", "file.report");

        private void ResizeWindow()
        {
            (int width, int height) = _random.Next(6) switch
            {
                0 => (800, 600),
                1 => (640, 480),
                2 => (2560, 1440),
                3 => (1920, 1040),
                4 => (_random.Next(200, 900), _random.Next(150, 700)),
                _ => (1440, 900),
            };
            Note($"{width}×{height}");
            // De fondo la ventana sigue fuera de la pantalla: solo cambia de tamaño.
            w.AppWindow.Resize(new SizeInt32(width, height));
        }

        private async Task EditCodeAsync()
        {
            if (w.Canvas.View != Services.Settings.CanvasView.Code) Invoke("view.code");
            await Task.Delay(_random.Next(50, 300));
            int count = _random.Next(1, 12);
            var typed = new List<string>();
            for (int i = 0; i < count; i++)
            {
                string text = CodeSnippets[_random.Next(CodeSnippets.Length)];
                if (!w.Canvas.Code.Editor.ChaosType(text))
                {
                    Note("no hay archivo de código abierto");
                    return;
                }

                typed.Add(Short(text.Replace("\n", "⏎", StringComparison.Ordinal), 20));
            }

            Note(string.Join(" · ", typed));
            if (_random.Next(3) == 0) PressKey();
        }

        private async Task SimulateBurstAsync()
        {
            int count = _random.Next(1, 8);
            for (int i = 0; i < count; i++)
            {
                InvokeAny("sim.toggle", "sim.toggle", "sim.pause", "sim.step", "sim.reset", "sim.retry", "sim.speedMax", "sim.speedReal", "sim.speedSlow", "sim.meter", "sim.scope", "sim.generator", "sim.flow", "sim.noteMeasurement");
                await Task.Delay(_random.Next(0, 400));
            }
        }

        private void Debug() => InvokeAny("debug.start", "debug.pause", "debug.stepOver", "debug.stepInto", "debug.stepOut", "debug.toggleBreakpoint", "debug.runToCursor", "debug.restart", "debug.stop");

        private void Animate() => InvokeAny("anim.generateTurntable", "anim.generateExplode", "anim.generateAssemble", "anim.generateGuide", "anim.play", "anim.insertKey", "anim.recordTake",
            "anim.addCamera", "anim.marker", "anim.selectAll", "anim.deleteSelected", "anim.copyKeys", "anim.pasteKeys", "anim.start", "anim.end", "anim.loop", "view.timeline", "anim.toggleView");

        private void Export() => InvokeAny("file.exportPng", "file.exportSvg", "file.exportSchematicPng", "file.exportBom", "file.copyBom", "file.exportMeasurements", "file.exportScopeCsv",
            "file.exportStep", "file.exportStep242", "file.exportObj", "file.exportWord", "file.report", "view.drawing");

        private void FileAction() => InvokeAny("file.save", "file.save", "file.saveAs", "file.open", "file.open", "file.new", "file.close", "file.importStep", "file.importMesh", "file.importScad", "guide.open", "sim.loadSignal");

        /// <summary>Lanza algo largo (con barra) y pulsa Cancelar a destiempo.</summary>
        private async Task CancelMidwayAsync()
        {
            InvokeAny("sim.compile", "file.exportStep", "assembly.femRun", "anim.generateTurntable", "assembly.motion", "assembly.interference", "file.report");
            await Task.Delay(_random.Next(0, 4000));
            var found = new List<FrameworkElement>();
            if (w.Content?.XamlRoot is { } xamlRoot)
            {
                foreach (Popup popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot))
                {
                    if (popup.Child is { } child) Collect(child, found);
                }
            }

            Collect(w.Content!, found);
            if (found.OfType<ButtonBase>().FirstOrDefault(b => NameOf(b).StartsWith("Cancelar", StringComparison.OrdinalIgnoreCase)) is { } cancel
                && FrameworkElementAutomationPeer.CreatePeerForElement(cancel)?.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke)
            {
                Note($"pulsa «{NameOf(cancel)}»");
                invoke.Invoke();
            }
            else
            {
                Note($"no hay Cancelar a la vista; Esc: {w._keyboard?.Press(KeyChord.Parse("Esc"))}");
            }
        }

        /// <summary>Mata un proceso hijo (o nieto) de los que trabajan para la app, como si se hubiera caído.</summary>
        private void KillChild()
        {
            var mine = ProcessTree.Descendants(Environment.ProcessId).Where(c => ChildNames.IsMatch(c.Name)).ToList();
            if (mine.Count == 0)
            {
                Note("no hay procesos hijos que matar");
                return;
            }

            var victim = mine[_random.Next(mine.Count)];
            try
            {
                using var process = Process.GetProcessById(victim.Id);
                process.Kill();
                Note($"mata {victim.Name} ({victim.Id})");
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                Note($"{victim.Name} ({victim.Id}) ya no estaba: {ex.GetType().Name}");
            }
        }

        private void CloseSomething()
        {
            XamlRoot? xamlRoot = w.Content?.XamlRoot;
            IReadOnlyList<Popup> popups = xamlRoot is null ? [] : VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot);
            if (popups.Count > 0 && _random.Next(3) > 0)
            {
                Popup popup = popups[_random.Next(popups.Count)];
                if (popup.Child is ContentDialog dialog)
                {
                    Note($"oculta el diálogo «{dialog.Title}»");
                    dialog.Hide();
                }
                else
                {
                    Note($"cierra un emergente ({popup.Child?.GetType().Name})");
                    popup.IsOpen = false;
                }

                return;
            }

            Note($"Esc: {w._keyboard?.Press(KeyChord.Parse("Esc"))}");
        }

        // ---- Controles por AutomationPeer ----

        private async Task PageBurstAsync()
        {
            InvokeAny("file.preferences", "help.shortcuts", "file.report", "file.exportWord", "help.about", "guide.validate", "view.drawing", "view.team", "edit.sheet");
            await Task.Delay(_random.Next(50, 400));
            int count = _random.Next(4, 20);
            for (int i = 0; i < count; i++)
            {
                await UseControlAsync(_random.Next(2) == 0);
                await Task.Delay(_random.Next(0, 120));
            }
        }

        private async Task UseControlAsync(bool preferCombo)
        {
            XamlRoot? xamlRoot = w.Content?.XamlRoot;
            if (xamlRoot is null) return;
            var found = new List<FrameworkElement>();
            foreach (Popup popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot))
            {
                if (popup.Child is { } child) Collect(child, found);
            }

            // Con un menú o un diálogo abierto, casi siempre se usa lo que hay en él.
            if (found.Count == 0 || _random.Next(5) == 0) Collect(w.Content!, found);
            if (found.Count == 0)
            {
                Note("no hay controles");
                return;
            }

            List<FrameworkElement> combos = preferCombo ? [.. found.Where(e => e is ComboBox)] : [];
            FrameworkElement element = combos.Count > 0 ? combos[_random.Next(combos.Count)] : found[_random.Next(found.Count)];
            string name = NameOf(element);
            if (Forbidden.IsMatch(name))
            {
                Note($"{element.GetType().Name} «{name}» no se toca");
                return;
            }

            try
            {
                await UseAsync(element, name);
            }
            catch (System.Runtime.InteropServices.COMException ex) when (ex.HResult == unchecked((int)0x80004005))
            {
                // E_FAIL del propio proveedor de automatización (el control dejó de estar a mitad): un clic de verdad no lanza.
                Note($"la automatización de {element.GetType().Name} falló (E_FAIL)");
            }
        }

        private static void Collect(DependencyObject node, List<FrameworkElement> found)
        {
            if (node is UIElement { Visibility: not Visibility.Visible } or UIElement { IsHitTestVisible: false }) return;
            if (node is FrameworkElement { ActualWidth: > 0, ActualHeight: > 0 } element
                && element is ButtonBase or ComboBox or Slider or TextBox or NumberBox or ToggleSwitch or MenuFlyoutItemBase or MenuBarItem or SelectorItem or AutoSuggestBox
                && element is not Control { IsEnabled: false })
            {
                found.Add(element);
                if (element is ComboBox or NumberBox or AutoSuggestBox) return;
            }

            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++) Collect(VisualTreeHelper.GetChild(node, i), found);
        }

        private static string NameOf(FrameworkElement element)
        {
            string name = Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(element);
            if (string.IsNullOrEmpty(name))
            {
                name = element switch
                {
                    ContentControl { Content: string text } => text,
                    MenuFlyoutItem item => item.Text,
                    MenuFlyoutSubItem sub => sub.Text,
                    MenuBarItem bar => bar.Title,
                    _ => FrameworkElementAutomationPeer.CreatePeerForElement(element)?.GetName() ?? "",
                };
            }

            return name + (string.IsNullOrEmpty(element.Name) ? "" : $" #{element.Name}");
        }

        private async Task UseAsync(FrameworkElement element, string name)
        {
            AutomationPeer? peer = FrameworkElementAutomationPeer.CreatePeerForElement(element);
            string what = $"{element.GetType().Name} «{Short(name, 60)}»";
            Doing = what;
            switch (element)
            {
                case ComboBox combo:
                    await ComboAsync(combo, peer, what);
                    break;
                case Slider slider:
                    double value = _random.Next(5) switch { 0 => slider.Minimum, 1 => slider.Maximum, _ => slider.Minimum + _random.NextDouble() * (slider.Maximum - slider.Minimum) };
                    Note(string.Create(CultureInfo.InvariantCulture, $"{what} = {value:0.###}"));
                    slider.Value = value;
                    break;
                case NumberBox number:
                    await TypeAsync(number, what, text => number.Text = text, () => number.Value = _random.Next(4) switch { 0 => double.NaN, 1 => 1e9, 2 => -1e9, _ => _random.NextDouble() * 200 - 100 });
                    break;
                case TextBox box:
                    await TypeAsync(box, what, text => box.Text = text, null);
                    break;
                case AutoSuggestBox suggest:
                    await TypeAsync(suggest, what, text => suggest.Text = text, null);
                    break;
                case ToggleSwitch toggle:
                    Note(what);
                    toggle.IsOn = !toggle.IsOn;
                    break;
                case MenuBarItem or MenuFlyoutSubItem when peer?.GetPattern(PatternInterface.ExpandCollapse) is IExpandCollapseProvider expand:
                    Note($"abre {what}");
                    expand.Expand();
                    break;
                case SelectorItem when peer?.GetPattern(PatternInterface.SelectionItem) is ISelectionItemProvider item:
                    Note($"elige {what}");
                    item.Select();
                    break;
                case SelectorItem selectorItem when ItemsControl.ItemsControlFromItemContainer(selectorItem) is Selector owner:
                    // La lista abierta de un desplegable: su elemento no da el patrón, se elige como lo haría el clic.
                    Note($"elige {what} en la lista abierta");
                    owner.SelectedIndex = owner.IndexFromContainer(selectorItem);
                    if (owner is ComboBox open) open.IsDropDownOpen = false;
                    break;
                default:
                    if (peer?.GetPattern(PatternInterface.Toggle) is IToggleProvider toggler && element is not Button)
                    {
                        Note($"alterna {what}");
                        toggler.Toggle();
                    }
                    else if (peer?.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoker)
                    {
                        Note($"pulsa {what}");
                        invoker.Invoke();
                    }
                    else if (peer?.GetPattern(PatternInterface.ExpandCollapse) is IExpandCollapseProvider opener)
                    {
                        Note($"despliega {what}");
                        opener.Expand();
                    }
                    else
                    {
                        Note($"{what} no tiene acción");
                    }

                    break;
            }
        }

        private async Task ComboAsync(ComboBox combo, AutomationPeer? peer, string what)
        {
            int count = combo.Items.Count;
            var expand = peer?.GetPattern(PatternInterface.ExpandCollapse) as IExpandCollapseProvider;
            if (count == 0)
            {
                Note($"{what} vacío");
                expand?.Expand();
                return;
            }

            int index = _random.Next(count);
            Note($"{what}: elige {index + 1} de {count} (estaba en {combo.SelectedIndex + 1})");
            expand?.Expand();
            await Task.Delay(_random.Next(0, 80));
            if (combo.ContainerFromIndex(index) is SelectorItem container
                && FrameworkElementAutomationPeer.CreatePeerForElement(container)?.GetPattern(PatternInterface.SelectionItem) is ISelectionItemProvider item)
            {
                item.Select();
            }
            else
            {
                combo.SelectedIndex = index;
            }

            if (_random.Next(5) > 0) combo.IsDropDownOpen = false;
        }

        private async Task TypeAsync(Control box, string what, Action<string> setText, Action? setValue)
        {
            if (setValue is not null && _random.Next(3) == 0)
            {
                Note($"{what}: valor absurdo");
                setValue();
                return;
            }

            string text = _random.Next(3) == 0 ? _random.Next(-1000, 1000).ToString(CultureInfo.InvariantCulture) : Absurd[_random.Next(Absurd.Length)];
            Note($"{what} ← «{Short(text, 20)}»");
            box.Focus(FocusState.Keyboard);
            setText(text);
            await Task.Delay(_random.Next(0, 50));
            // Confirmar como quien sale del campo (Intro unas veces, el foco al siguiente otras).
            if (_random.Next(2) == 0) w._keyboard?.Press(KeyChord.Parse("Enter"));
            if (box.XamlRoot is { } xamlRoot) _ = FocusManager.TryMoveFocus(FocusNavigationDirection.Next, new FindNextElementOptions { SearchRoot = xamlRoot.Content });
        }

        // ---- Diálogos de archivo simulados ----

        public string? FakeOpen(string title, string extensions)
        {
            string[] patterns = [.. extensions.Split(';').Select(p => p.Trim().TrimStart('*').ToLowerInvariant()).Where(p => p.Length > 0)];
            List<string> pool = [.. _corpus.Concat(Directory.Exists(_outputs) ? Directory.EnumerateFileSystemEntries(_outputs) : [])];
            bool Matches(string path) => patterns.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase)
                || e == UnicompFolder.IndexFile && path.EndsWith(UnicompFolder.Extension, StringComparison.OrdinalIgnoreCase));
            List<string> matching = [.. pool.Where(Matches)];
            string? picked = _random.Next(10) switch
            {
                0 => null,
                1 when pool.Count > 0 => pool[_random.Next(pool.Count)],
                _ when matching.Count > 0 => matching[_random.Next(matching.Count)],
                _ => null,
            };
            // Una carpeta .unicompdir se abre eligiendo su unicomp.json, como en el diálogo de verdad.
            if (picked is not null && Directory.Exists(picked)) picked = Path.Combine(picked, UnicompFolder.IndexFile);
            log.Line($"{Step}\t  diálogo «{title}» → {(picked is null ? "cancelado" : Path.GetRelativePath(root, picked))}");
            return picked;
        }

        public string? FakeSave(string title, string suggestedName, string defaultExtension, (string Name, string Spec)[] filters)
        {
            if (_random.Next(10) == 0)
            {
                log.Line($"{Step}\t  diálogo «{title}» → cancelado");
                return null;
            }

            // A veces en la carpeta larga con tildes y emojis del corpus, a veces encima de algo ya guardado.
            string folder = _random.Next(5) == 0 ? Path.GetDirectoryName(_corpus.FirstOrDefault(p => p.Length > 260) ?? _outputs)! : _outputs;
            Directory.CreateDirectory(folder);
            string name = _random.Next(6) == 0 && _saved > 0 ? $"guardado-{_random.Next(_saved)}" : $"guardado-{_saved++} ñ";
            string[] extensions = [.. filters.Select(f => f.Spec.Split(';')[0].Trim().TrimStart('*')).Where(e => e.StartsWith('.'))];
            string extension = extensions.Length > 1 && _random.Next(3) == 0 ? extensions[_random.Next(extensions.Length)]
                : string.IsNullOrWhiteSpace(defaultExtension) ? Path.GetExtension(suggestedName)
                : defaultExtension.StartsWith('.') ? defaultExtension : "." + defaultExtension;
            string path = Path.Combine(folder, name + extension);
            log.Line($"{Step}\t  diálogo «{title}» → {Path.GetRelativePath(root, path)}");
            return path;
        }

        // ---- Invariantes ----

        /// <summary>Tras cada paso: los proyectos que escribió la app se leen y lo guardado es lo que hay delante.</summary>
        private void Check()
        {
            if (w._document is not { } document || document.Busy) return;
            if (!ReferenceEquals(_baselineViews, Session.Views))
            {
                _baselineViews = Session.Views;
                _baseline = Session.Views.History.CanUndo ? null : Edited();
            }

            foreach (string path in WrittenProjects())
            {
                DateTime written = WriteTime(path);
                if (_verified.TryGetValue(path, out DateTime seen) && seen == written) continue;
                _verified[path] = written;
                string disk;
                try
                {
                    disk = ChaosChecks.ReadProject(path);
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or FormatException or KeyNotFoundException or UnauthorizedAccessException or ProjectMismatchException)
                {
                    Fail("ILEGIBLE", $"{Path.GetRelativePath(root, path)}: {ex.GetType().Name}: {ex.Message}");
                    continue;
                }

                // Lo que se acaba de guardar y no ha cambiado desde entonces tiene que ser lo que hay delante.
                if (string.Equals(path, document.Path, StringComparison.OrdinalIgnoreCase) && !document.HasChanges)
                {
                    string mine = ChaosChecks.Edited(ChaosChecks.Canonical(AssemblyJson.Write(Session.Views.Assembly)));
                    string saved = ChaosChecks.Edited(disk);
                    if (mine != saved) Fail("GUARDAR", $"{Path.GetFileName(path)} no es lo que hay delante: {ChaosChecks.FirstDifference(saved, mine)}");
                }
            }
        }

        private IEnumerable<string> WrittenProjects()
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
            foreach (string path in Directory.EnumerateFileSystemEntries(root, "*", options))
            {
                bool project = path.EndsWith(UnicompFile.Extension, StringComparison.OrdinalIgnoreCase) && File.Exists(path)
                    || path.EndsWith(UnicompFolder.Extension, StringComparison.OrdinalIgnoreCase) && Directory.Exists(path);
                if (project && WriteTime(path) > _started && !path.StartsWith(Path.Combine(root, "datos"), StringComparison.OrdinalIgnoreCase)) yield return path;
            }
        }

        private static DateTime WriteTime(string path) => Directory.Exists(path)
            ? Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Select(File.GetLastWriteTimeUtc).DefaultIfEmpty(Directory.GetLastWriteTimeUtc(path)).Max()
            : File.GetLastWriteTimeUtc(path);

        private string Edited() => ChaosChecks.Edited(AssemblyJson.Write(Session.Views.Assembly));

        /// <summary>Cada 25 pasos: deshacerlo todo vuelve al principio y rehacerlo todo a donde estaba; memoria y procesos hijos con tope.</summary>
        private void HeavyCheck()
        {
            using (var self = Process.GetCurrentProcess())
            {
                long memory = self.PrivateMemorySize64;
                _peakMemory = Math.Max(_peakMemory, memory);
                if (memory > MaxPrivateBytes) Fail("MEMORIA", $"{memory >> 20} MB de memoria privada (tope {MaxPrivateBytes >> 20} MB)");
            }

            var children = ProcessTree.Descendants(Environment.ProcessId).Where(c => !CompilerWorkers.IsMatch(c.Name)).ToList();
            _peakChildren = Math.Max(_peakChildren, children.Count);
            Note($"memoria {_peakMemory >> 20} MB como mucho; hijos (sin los del compilador): {string.Join(" ", children.Select(c => c.Name))}");
            if (children.Count > MaxChildren) Fail("HIJOS", $"{children.Count} procesos hijos (tope {MaxChildren}): {string.Join(" ", children.Select(c => c.Name))}");

            if (w._document is not { Busy: false }) return;
            var session = Session;
            var history = session.Views.History;
            if (history.Forgotten > 0)
            {
                Note($"la historia olvidó {history.Forgotten} pasos: deshacerlo todo no se comprueba");
                return;
            }

            Doing = "comprobación: deshacerlo todo";
            string before = Edited();
            int undone = 0;
            for (; history.CanUndo && undone < 20000; undone++) session.Undo();
            string start = Edited();
            if (_baseline is null || !ReferenceEquals(_baselineViews, session.Views))
            {
                _baselineViews = session.Views;
                _baseline = start;
            }
            else if (start != _baseline)
            {
                Fail("DESHACER", $"deshacer {undone} pasos no vuelve al principio ({ChaosChecks.Fingerprint(start)} ≠ {ChaosChecks.Fingerprint(_baseline)}): {ChaosChecks.FirstDifference(_baseline, start)}");
            }

            int redone = 0;
            // Solo lo deshecho aquí: lo que ya estaba por rehacer antes (tras una ráfaga de deshacer) se queda por rehacer.
            for (; history.CanRedo && redone < undone; redone++) session.Redo();
            string after = Edited();
            if (after != before || redone != undone)
            {
                Fail("REHACER", $"rehacer {redone} de {undone} pasos no vuelve a donde estaba: {ChaosChecks.FirstDifference(before, after)}");
            }

            Note($"deshacer y rehacer {undone} pasos: huella {ChaosChecks.Fingerprint(before)}");
            w.Refresh();
        }
    }

    /// <summary>Si el hilo de la interfaz no atiende en 10 s: lo anota, deja un minivolcado y termina el proceso; igual si un paso no acaba en 90 s.</summary>
    private sealed partial class ChaosWatchdog : IDisposable
    {
        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan StuckLimit = TimeSpan.FromSeconds(90);
        private readonly Microsoft.UI.Dispatching.DispatcherQueue _queue;
        private readonly ChaosLog _log;
        private readonly string _folder;
        private readonly Func<int> _step;
        private readonly Func<string> _doing;
        private long _lastPong = Stopwatch.GetTimestamp();
        private long _stepStarted = Stopwatch.GetTimestamp();
        private volatile bool _disposed;

        public ChaosWatchdog(Microsoft.UI.Dispatching.DispatcherQueue queue, ChaosLog log, string folder, Func<int> step, Func<string> doing)
        {
            _doing = doing;
            _queue = queue;
            _log = log;
            _folder = folder;
            _step = step;
            new Thread(Run) { IsBackground = true, Name = "Unicomp: vigilante del caos" }.Start();
        }

        public void StepStarted() => Interlocked.Exchange(ref _stepStarted, Stopwatch.GetTimestamp());

        public void Dispose() => _disposed = true;

        private void Run()
        {
            while (!_disposed)
            {
                Thread.Sleep(500);
                _queue.TryEnqueue(() => Interlocked.Exchange(ref _lastPong, Stopwatch.GetTimestamp()));
                TimeSpan silent = Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastPong));
                TimeSpan stuck = Stopwatch.GetElapsedTime(Interlocked.Read(ref _stepStarted));
                if (_disposed || silent <= Limit && stuck <= StuckLimit) continue;
                int step = _step();
                _log.Line(silent > Limit
                    ? string.Create(CultureInfo.InvariantCulture, $"{step}\tCUELGUE\tel hilo de la interfaz no responde desde hace {silent.TotalSeconds:0} s, en «{_doing()}»")
                    : string.Create(CultureInfo.InvariantCulture, $"{step}\tATASCADO\tel paso no termina desde hace {stuck.TotalSeconds:0} s, en «{_doing()}» (la interfaz sí responde: ¿un diálogo modal?)"));
                var writer = new Thread(() =>
                {
                    using var self = Process.GetCurrentProcess();
                    _ = ProcessTree.WriteMinidump(Path.Combine(_folder, $"cuelgue-paso-{step}.dmp"), self);
                }) { IsBackground = true };
                writer.Start();
                writer.Join(TimeSpan.FromSeconds(20));
                using var process = Process.GetCurrentProcess();
                process.Kill();
                return;
            }
        }
    }
}
