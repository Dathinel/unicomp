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
using Rodaje.App.Shell;
using Unicomp.App.Services;
using Unicomp.App.Services.Crashes;
using Rodaje.App.Services;
using Unicomp.App.Services.Notifications;
using Unicomp.App.Services.Settings;
using Unicomp.App.Services.Sound;
using Unicomp.App.Services.Thumbnails;
using Unicomp.App.Theme;
using Unicomp.App.Views.Canvas;
using Unicomp.App.Views.Canvas.Logic;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.App.Services.Capture;
using Unicomp.Core.Geometry;
using Unicomp.Core.Guides;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Unicomp.Core.Report;
using Unicomp.Core.Schematic;
using Unicomp.Core.Sync;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.App.Shell;

/// <summary>
/// Autoprueba (<c>--autoprueba</c>): arma LED + resistencia + fuente en la Protoboard_830, simula, vuelca el segundo cuadro a
/// <c>dist\autoprueba.png</c>, el esquema a <c>dist\autoprueba.svg</c> y sale. Medición (<c>--medir</c>): tras el primer cuadro
/// monta 20 piezas y 30 cables, mide y escribe <c>dist\medir.txt</c> (ver <see cref="Measure"/>).
/// </summary>
internal sealed partial class MainWindow
{
    private System.Diagnostics.Stopwatch? _selfTest;
    private bool _measure;
    private string _selfTestReport = "";

    private void SetUpSelfTest(bool selfTest, bool measure)
    {
        if (!selfTest && !measure)
        {
            return;
        }

        _selfTest = System.Diagnostics.Stopwatch.StartNew();
        _measure = measure;
        Assembly3DView view = Canvas.Assembly;
        view.Failed += FailSelfTest;
        view.CaptureFrame = measure ? 1 : 2;
        if (!measure)
        {
            view.Started += LoadSelfTestScene;
        }

        view.FrameCaptured += (pixels, width, height) =>
        {
            if (!_measure)
            {
                FinishSelfTest(pixels, width, height);
                return;
            }

            // El primer cuadro es la protoboard vacía, lo que ve el usuario al abrir; lo demás se mide con el cuadro ya presentado.
            string firstFrame;
            using (var process = System.Diagnostics.Process.GetCurrentProcess())
            {
                firstFrame = $"{(DateTime.Now - process.StartTime).TotalMilliseconds:0} (desde el arranque del proceso; {_selfTest!.ElapsedMilliseconds} desde la ventana)";
            }

            // En baja prioridad, detrás de FinishStartup: se mide con el catálogo ya adjunto, como lo usa la persona.
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Measure(firstFrame));
        };
    }

    private void LoadSelfTestScene()
    {
        var session = Session ?? throw new InvalidDataException("No hay catálogo para la autoprueba.");
        // Resistencia de 1 kΩ en c10-c14 y LED rojo en c20-c21, clavados por el mismo camino que el ratón.
        foreach (var (id, column) in new[] { ("Resistencia_1k", 10), ("LED_5mm_Rojo", 20) })
        {
            var ray = new Ray(session.Board.Position(new Hole("c", column)).ToNumerics() + Vec3.UnitY * 0.1f, -Vec3.UnitY);
            session.BeginPlace(id);
            session.MoveCursor(ray);
            session.Click(ray);
        }

        // B1: soltar del catálogo sobre un hueco coloca (el camino de Drop, con el punto de pantalla del hueco c30); después se quita.
        session.BeginPlace("Resistencia_330");
        Canvas.Assembly.DropAt(Canvas.Assembly.ScreenPoint(session.Board.Position(new Hole("c", 30)).ToNumerics()));
        var dropped = session.Views.Layout.PlacementOf(session.Selected ?? "?");
        if (session.Mode != EditorMode.Select || session.Views.Circuit.Components.Count != 3 || dropped?.Anchor != new Hole("c", 30))
        {
            throw new InvalidDataException($"Autoprueba: soltar sobre c30 dejó {session.Views.Circuit.Components.Count} componentes en modo {session.Mode}, ancla {dropped?.Anchor} (se esperaban 3, Select y c30).");
        }

        session.DeleteSelected();

        // Fuente de 12 V fuera de la protoboard, a los rieles; los rieles a la resistencia y al LED.
        var views = session.Views;
        string supply = views.AddComponent("Fuente_12V_5A");
        views.Connect3D(Terminal.Of(new PinRef(supply, "+V1")), Terminal.Of(new Hole("top+", 5)), "rojo");
        views.Connect3D(Terminal.Of(new PinRef(supply, "-V1")), Terminal.Of(new Hole("top-", 5)), "negro");
        views.Connect3D(Terminal.Of(new Hole("top+", 8)), Terminal.Of(new Hole("a", 10)), "rojo");
        views.Connect3D(Terminal.Of(new Hole("e", 14)), Terminal.Of(new Hole("e", 20)), "amarillo");
        views.Connect3D(Terminal.Of(new Hole("a", 21)), Terminal.Of(new Hole("top-", 16)), "negro");
        session.ViewsChanged();
        session.Analysis.Wait();

        int symbols = views.Schematic.Symbols.Count;
        int schematicWires = views.Schematic.Wires.Count;
        if (views.Circuit.Components.Count != 3 || views.Layout.Wires.Count != 5 || symbols != 3 || schematicWires != 3)
        {
            throw new InvalidDataException($"Autoprueba: {views.Circuit.Components.Count} componentes, {views.Layout.Wires.Count} cables 3D, {symbols} símbolos, {schematicWires} cables de esquema (se esperaban 3, 5, 3, 3).");
        }

        var warnings = CircuitAnalysis.Warnings(views.Circuit, views.Catalog, views.Layout);
        if (warnings.Count != 0)
        {
            throw new InvalidDataException("Autoprueba: avisos inesperados: " + string.Join("; ", warnings.Select(w => w.Code)));
        }

        // Medio segundo de simulación en vivo: (12 V - 1,8 V) / 1 kΩ ≈ 10 mA y el LED encendido.
        var snapshot = session.Live.Advance(0.5);
        string led = views.Circuit.Components.First(c => c.DefinitionId == "LED_5mm_Rojo").Reference;
        double milliamps = snapshot.Current(led) * 1000;
        if (!snapshot.Converged || milliamps < 9 || milliamps > 11 || snapshot.Leds[led].State != LedState.On)
        {
            throw new InvalidDataException($"Autoprueba: el LED da {milliamps:0.00} mA y está {snapshot.Leds[led].State} (se esperaban ≈10 mA y On).");
        }

        // Multímetro entre los rieles: la tensión de la fuente.
        session.BeginMeasure();
        foreach (var rail in new[] { "top+", "top-" })
        {
            session.Click(new Ray(session.Board.Position(new Hole(rail, 10)).ToNumerics() + Vec3.UnitY * 0.1f, -Vec3.UnitY));
        }

        double volts = session.Reading?.Volts ?? double.NaN;
        if (Math.Abs(volts - 12) > 0.05)
        {
            throw new InvalidDataException($"Autoprueba: el multímetro lee {volts:0.00} V entre rieles (se esperaban 12).");
        }

        // La guía «LED básico» describe este mismo montaje: cada paso debe estar cumplido y «Siguiente» llegar al último.
        string dist = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
        var guide = GuideJson.ReadFile(Path.Combine(dist, "..", "guias", "led-basico.json"));
        session.OpenGuide(guide);
        session.Analysis.Wait();
        int advanced = 0;
        while (session.GuideNext())
        {
            advanced++;
        }

        var progress = session.GuideProgress!;
        if (!progress.Complete || advanced != guide.Steps.Count - 1 || progress.Extra.Count != 0)
        {
            throw new InvalidDataException($"Autoprueba: la guía avanzó {advanced} de {guide.Steps.Count - 1} pasos, completa {progress.Complete}, sobran {progress.Extra.Count}.");
        }

        var bom = Core.Bom.BillOfMaterials.Build(views.Circuit, views.Layout, views.Catalog);
        File.WriteAllText(Path.Combine(dist, "autoprueba-bom.csv"), Core.Bom.BillOfMaterials.Csv(bom), System.Text.Encoding.UTF8);
        if (bom.Components.Count != 3 || bom.Wires.Count != 3)
        {
            throw new InvalidDataException($"Autoprueba: la lista de materiales tiene {bom.Components.Count} filas de piezas y {bom.Wires.Count} de cables (se esperaban 3 y 3).");
        }

        // «Animar corriente» arranca desde los ajustes y cada cambio se guarda; la captura final la quiere encendida.
        if (Canvas.Assembly.AnimateFlow != _settings.Current.AnimateFlow)
        {
            throw new InvalidDataException($"Autoprueba: «Animar corriente» arrancó en {Canvas.Assembly.AnimateFlow} con los ajustes en {_settings.Current.AnimateFlow}.");
        }

        Invoke("sim.flow");
        if (Canvas.Assembly.AnimateFlow != _settings.Current.AnimateFlow)
        {
            throw new InvalidDataException("Autoprueba: «Animar corriente» no guardó el cambio en los ajustes.");
        }

        if (!Canvas.Assembly.AnimateFlow) Invoke("sim.flow");
        Refresh();

        string svg = SvgWriter.Write(views.Circuit, views.Schematic, views.Catalog);
        File.WriteAllText(Path.Combine(dist, "autoprueba.svg"), svg);
        _selfTestReport = $"estado: {session.Status}\nesquema: {symbols} simbolos, {schematicWires} cables, svg {svg.Length} caracteres\nled_mA: {milliamps:0.00}\nled: {snapshot.Leds[led].State}\nmultimetro_V: {volts:0.00}\nsimulados_s: {snapshot.Time:0.000}\navisos: 0\nguia: {guide.Title}, {advanced + 1}/{guide.Steps.Count} pasos cumplidos\nbom: {bom.Components.Count} filas de piezas, {bom.Wires.Count} de cables\n";
        Canvas.Assembly.Camera.Target = session.Board.Position(new Hole("c", 15)).ToNumerics();
        Canvas.Assembly.Camera.Distance = 0.09f;
        Canvas.Assembly.Invalidate();
    }

    private async void FinishSelfTest(byte[] bgra, int width, int height)
    {
        try
        {
            string dist = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
            File.WriteAllBytes(Path.Combine(dist, "autoprueba.png"), await PngImage.EncodeAsync(bgra, width, height));
            string alpha = await SelfTestOffscreenAsync(Path.Combine(dist, "autoprueba-alfa.png"));
            string notices = await SelfTestNotificationsAsync();
            string views = await SelfTestViewsAsync(Path.Combine(dist, "autoprueba-dividido.png"));
            string cad = await SelfTestSketchAsync(dist);
            string arrange = await SelfTestArrangeAsync(dist);
            string sheet = SelfTestSheet();
            string thumbnails = await SelfTestThumbnailsAsync();
            string catalog = await SelfTestCatalogAsync(Path.Combine(dist, "autoprueba-catalogo.png"));
            string autosave = await SelfTestAutosaveAsync(Path.Combine(dist, "autoprueba-inicio.png"));
            string fc51 = await SelfTestFc51Async(dist);
            string theme = await SelfTestThemeAsync(dist);
            string inspector = await SelfTestInspectorAsync(Path.Combine(dist, "autoprueba-inspector.png"));
            string wires = await SelfTestWiresAsync(dist);
            string legs = await SelfTestLegsAsync(dist);
            string bench = await SelfTestBenchAsync(Path.Combine(dist, "autoprueba-sin-banco.png"));
            string probe = await SelfTestProbeAsync(dist);
            string unplaced = await SelfTestUnplacedAsync();
            string boards = await SelfTestBoardsAsync(dist);
            string warnings = await SelfTestWarningsAsync(Path.Combine(dist, "autoprueba-avisos.png"));
            string live = await SelfTestLiveAsync(dist);
            string shortCircuit = await SelfTestShortAsync(dist);
            string mechanics = await SelfTestMechanicsAsync(dist);
            string part = await SelfTestPartAsync(dist);
            string advanced = await SelfTestAdvancedAsync(dist);
            string sheetMetal = await SelfTestSheetAsync();
            string assembly = await SelfTestAssemblyAsync(dist);
            string physics = await SelfTestPhysicsAsync();
            string coins = await SelfTestCoinsAsync(dist);
            string fem = await SelfTestFemAsync(dist);
            string printing = await SelfTestPrintingAsync(dist);
            string exchange = await SelfTestExchangeAsync(dist);
            string drawings = await SelfTestDrawingsAsync(dist);
            string instruments = await SelfTestInstrumentsAsync(dist);
            string micro = await SelfTestMicroAsync(dist);
            string progress = await SelfTestProgressAsync(dist);
            string cameraAudio = await SelfTestCameraAudioAsync();
            string code = await SelfTestCodeAsync(dist);
            string guides = SelfTestGuides();
            string informe = await SelfTestReportAsync(dist);
            string kernel = SelfTestKernel(dist);
            string team = SelfTestTeam();
            string animation = await SelfTestAnimationAsync(dist);
            string micropython = await SelfTestMicroPythonAsync(dist);
            string avr = await SelfTestAvrAsync(dist);
            string rp2040 = await SelfTestRp2040Async(dist);
            string stm32 = await SelfTestStm32Async(dist);
            string report = $"gpu: {Canvas.Assembly.AdapterName}\ncuadros: {Canvas.Assembly.FramesPainted}\ntriangulos: {Canvas.Assembly.Triangles}\nms: {_selfTest!.ElapsedMilliseconds}\npng: {width}x{height}\n{alpha}{notices}{views}{cad}{arrange}catalogo: {Catalog.ItemCount} celdas en {Catalog.SectionCount} secciones; soltar sobre c30 colocó y se deshizo\n{sheet}{thumbnails}{catalog}{autosave}{fc51}{theme}{inspector}{wires}{legs}{bench}{probe}{unplaced}{boards}{warnings}{live}{shortCircuit}{mechanics}{part}{advanced}{sheetMetal}{assembly}{physics}{coins}{fem}{printing}{exchange}{drawings}{instruments}{micro}{progress}{cameraAudio}{code}{guides}{informe}{kernel}{team}{micropython}{avr}{rp2040}{stm32}{animation}{_selfTestReport}";
            File.WriteAllText(Path.Combine(dist, "autoprueba.txt"), report);
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            FailSelfTest(ex);
        }
    }

    /// <summary>
    /// Render fuera de pantalla (tarea A7): la escena encuadrada a 64×64 y a 1920×1080 con fondo transparente; las esquinas
    /// quedan con alfa 0 y algo es opaco, también tras pasar por el PNG; deja el de 1080p en <paramref name="pngPath"/> y devuelve los tiempos.
    /// </summary>
    private async Task<string> SelfTestOffscreenAsync(string pngPath)
    {
        var camera = new OrbitCamera();
        camera.Frame(Session!.SceneBounds());
        const int small = 64, repeats = 10;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        byte[] pixels = [];
        for (int i = 0; i < repeats; i++)
        {
            pixels = Canvas.Assembly.RenderScene(small, small, camera);
        }

        double smallMs = clock.Elapsed.TotalMilliseconds / repeats;
        CheckAlpha(pixels, small, small, "64x64");
        clock.Restart();
        pixels = Canvas.Assembly.RenderScene(1920, 1080, camera);
        double largeMs = clock.Elapsed.TotalMilliseconds;
        CheckAlpha(pixels, 1920, 1080, "1920x1080");
        clock.Restart();
        byte[] png = await PngImage.EncodeAsync(pixels, 1920, 1080, BitmapAlphaMode.Premultiplied);
        double pngMs = clock.Elapsed.TotalMilliseconds;
        File.WriteAllBytes(pngPath, png);

        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(png.AsBuffer());
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, new BitmapTransform(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        CheckAlpha(data.DetachPixelData(), (int)decoder.PixelWidth, (int)decoder.PixelHeight, "PNG 1920x1080");
        return $"render_64_ms: {smallMs:0.00} (media de {repeats}, con lectura a CPU)\nrender_1080p_ms: {largeMs:0.0}\npng_1080p_ms: {pngMs:0}\n";
    }

    /// <summary>
    /// Tarea A4: una excepción forzada en una continuación del hilo de la interfaz deja informe en fallos\ y «Algo falló» en el
    /// InfoBar, y la app sigue; el informe se borra para que app.ps1 no lo tome por un fallo real. Después, el avance de una acción larga.
    /// </summary>
    private async Task<string> SelfTestNotificationsAsync()
    {
        string folder = App.Crashes.Folder;
        int before = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.txt").Length : 0;
        SynchronizationContext.Current!.Post(_ => throw new InvalidOperationException("Autoprueba: fallo forzado"), null);
        await Task.Yield();
        string[] reports = [.. Directory.GetFiles(folder, "*.txt").OrderDescending(StringComparer.Ordinal)];
        if (reports.Length != before + 1 || !File.ReadAllText(reports[0]).Contains("fallo forzado", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Autoprueba: la excepción forzada dejó {reports.Length - before} informes en {folder} (se esperaba 1 con «fallo forzado»).");
        }

        if (!Notification.IsOpen || Notification.Title != UnexpectedErrorNotice.Title || Notification.Severity != InfoBarSeverity.Error)
        {
            throw new InvalidDataException($"Autoprueba: el InfoBar dice «{Notification.Title}» (abierto: {Notification.IsOpen}); se esperaba «{UnexpectedErrorNotice.Title}» como error.");
        }

        File.Delete(reports[0]);
        // Una pista llega mientras el error está a la vista: espera; el avance tapa el error y al terminar lo devuelve; cerrado el error, sale la pista.
        Notify(NotificationSeverity.Informational, "Autoprueba", "pista en cola");
        bool queued = Notification.Title == UnexpectedErrorNotice.Title;
        ShowProgress(new LongActionStatus("Miniaturas", "Generando", 0.5));
        bool shown = Notification.IsOpen && NotificationProgress.Visibility == Visibility.Visible && NotificationProgressText.Text == "50 %";
        ShowProgress(null);
        bool resumed = Notification.IsOpen && Notification.Title == UnexpectedErrorNotice.Title && NotificationProgress.Visibility == Visibility.Collapsed;
        CloseNotification();
        bool next = Notification.IsOpen && Notification.Title == "Autoprueba";
        CloseNotification();
        if (!queued || !shown || !resumed || !next || Notification.IsOpen)
        {
            throw new InvalidDataException($"Autoprueba: cola del InfoBar: pista en espera {queued}, avance al 50 % {shown}, error de vuelta {resumed}, pista después {next}, cerrado {!Notification.IsOpen}.");
        }

        return "infobar: fallo forzado con informe y aviso «Algo falló», app sigue; la pista espera al error, el avance 50 % lo tapa y lo devuelve, y la cola se vacía\n";
    }

    /// <summary>
    /// Tarea A6 (fallo 3 del repaso): en Esquema el 3D no corre (<see cref="Assembly3DView.RenderingTicks"/> quieto y panel oculto),
    /// en Dividido vuelve a correr con las dos vistas; deja la captura de Dividido en <paramref name="pngPath"/>.
    /// </summary>
    private async Task<string> SelfTestViewsAsync(string pngPath)
    {
        const int waitMs = 250;
        Invoke("view.schematic");
        await Task.Delay(50);
        int before = Canvas.Assembly.RenderingTicks;
        await Task.Delay(waitMs);
        int inSchematic = Canvas.Assembly.RenderingTicks - before;
        if (inSchematic != 0 || Canvas.Assembly.Active || !Canvas.ShowingSchematic)
        {
            throw new InvalidDataException($"Autoprueba: en Esquema OnRendering corrió {inSchematic} veces en {waitMs} ms (activo: {Canvas.Assembly.Active}); se esperaba 0 y oculto.");
        }

        Invoke("view.split");
        before = Canvas.Assembly.RenderingTicks;
        await Task.Delay(waitMs);
        int inSplit = Canvas.Assembly.RenderingTicks - before;
        if (inSplit == 0 || Canvas.View != CanvasView.Split || !Canvas.Assembly.Active)
        {
            throw new InvalidDataException($"Autoprueba: en Dividido OnRendering corrió {inSplit} veces en {waitMs} ms (se esperaba > 0 con el 3D activo).");
        }

        byte[] pixels = CaptureWindow(out int w, out int h);
        File.WriteAllBytes(pngPath, await PngImage.EncodeAsync(pixels, w, h));
        Invoke("view.assembly");
        return $"vistas: en Esquema OnRendering corrió {inSchematic} veces en {waitMs} ms (0 esperado) y en Dividido {inSplit}; captura de Dividido {w}x{h}\n";
    }

    /// <summary>
    /// B11: el LED se lleva encima de la resistencia (captura <c>autoprueba-esquema-solapado.png</c>); Ordenar (Ctrl+L) recoloca
    /// solo el LED y vuelve a trazar sus cables sin tocar el cable ajeno (captura <c>autoprueba-esquema-ordenado.png</c>); dos
    /// Deshacer devuelven el esquema exacto de antes.
    /// </summary>
    private async Task<string> SelfTestArrangeAsync(string dist)
    {
        var session = Session!;
        var views = session.Views;
        string resistor = views.Circuit.Components.First(c => c.DefinitionId == "Resistencia_1k").Reference;
        string led = views.Circuit.Components.First(c => c.DefinitionId == "LED_5mm_Rojo").Reference;
        var before = views.Schematic.Wires.ToDictionary(w => w.WireId, w => w.Points);
        bool Touches(WireSegments w) => views.Circuit.Wires.First(c => c.Id == w.WireId) is { } c && (c.A.Component == led || c.B.Component == led);
        bool Kept(bool all) => views.Schematic.Wires.Where(w => all || !Touches(w)).All(w => before.TryGetValue(w.WireId, out var p) && p.SequenceEqual(w.Points));

        // BitBlt lee la pantalla: como en el tema, 400 ms para que la composición presente el esquema nuevo.
        async Task CaptureAsync(string name)
        {
            Canvas.Schematic.Fit();
            await Task.Delay(400);
            byte[] pixels = CaptureWindow(out int w, out int h);
            File.WriteAllBytes(Path.Combine(dist, name), await PngImage.EncodeAsync(pixels, w, h));
        }

        Invoke("view.schematic");
        views.MoveSymbol(led, views.Schematic.SymbolOf(resistor)!.Position);
        session.ViewsChanged();
        Refresh();
        int overlapping = AutoLayoutSchematic.Overlaps(views.Circuit, views.Schematic, views.Catalog).Symbols.Count;
        await CaptureAsync("autoprueba-esquema-solapado.png");
        Invoke("edit.arrange");
        await CaptureAsync("autoprueba-esquema-ordenado.png");
        // Exportar PNG del esquema: sale del lienzo (RenderTargetBitmap), al doble de su tamaño en pantalla.
        byte[]? exported = await Canvas.Schematic.CapturePngAsync(2);
        if (exported is not { Length: > 2000 })
        {
            throw new InvalidDataException($"Autoprueba: el PNG del esquema salió con {exported?.Length ?? 0} bytes.");
        }

        File.WriteAllBytes(Path.Combine(dist, "autoprueba-esquema-exportado.png"), exported);
        var (symbols, wires) = AutoLayoutSchematic.Overlaps(views.Circuit, views.Schematic, views.Catalog);
        bool othersKept = Kept(all: false);
        string label = views.History.UndoLabel ?? "";
        Invoke("edit.undo");
        Invoke("edit.undo");
        bool restored = Kept(all: true) && views.Schematic.SymbolOf(led)!.Position != views.Schematic.SymbolOf(resistor)!.Position;
        Invoke("view.assembly");
        if (overlapping != 1 || symbols.Count + wires.Count != 0 || label != "ordenar el esquema" || !othersKept || !restored)
        {
            throw new InvalidDataException($"Autoprueba: Ordenar con {overlapping} símbolo solapado dejó {symbols.Count} símbolos y {wires.Count} cables solapados (paso «{label}»), cables ajenos intactos {othersKept}, deshecho {restored}.");
        }

        return $"ordenar: 1 símbolo solapado antes y 0 después; el cable ajeno conserva sus puntos; dos Deshacer lo devuelven; capturas autoprueba-esquema-solapado.png y autoprueba-esquema-ordenado.png; PNG del esquema autoprueba-esquema-exportado.png ({exported.Length / 1024} KB)\n";
    }

    /// <summary>
    /// D1: el montaje de la autoprueba genera un informe HTML autocontenido (cenital + perspectiva 640×360, esquema SVG,
    /// materiales, medidas, avisos, guía) que debe pesar menos de 2 MB; queda en <c>dist\autoprueba-informe.html</c>.
    /// </summary>
    private async Task<string> SelfTestReportAsync(string dist)
    {
        var session = Session!;
        var views = session.Views;
        var top = CaptureCamera.Top(session.SceneBoxes(), 640f / 360);
        byte[] topPng = await PngImage.EncodeAsync(Canvas.Assembly.RenderScene(640, 360, top), 640, 360, BitmapAlphaMode.Premultiplied);
        byte[] perspectivePng = await PngImage.EncodeAsync(Canvas.Assembly.RenderScene(640, 360, null), 640, 360, BitmapAlphaMode.Premultiplied);
        var bom = Core.Bom.BillOfMaterials.Build(views.Circuit, views.Layout, views.Catalog);
        var model = new ReportModel
        {
            Title = "LED básico (autoprueba)",
            Student = "Autoprueba",
            Subject = "Unicomp",
            Date = "autoprueba",
            Notes = "Montaje generado por --autoprueba.",
            BoardName = "Protoboard 830",
            TopViewPng = topPng,
            PerspectivePng = perspectivePng,
            SchematicSvg = SvgWriter.Write(views.Circuit, views.Schematic, views.Catalog, "none"),
            Materials = new ReportTable(["Componente", "Cantidad", "Valor", "Referencias"],
                [.. bom.Lines.Select(l => (IReadOnlyList<string>)[l.Name, l.Quantity.ToString(System.Globalization.CultureInfo.InvariantCulture), l.Value, string.Join(" ", l.References)])]),
            Measurements = new ReportTable(["Etiqueta", "Punta +", "Punta −", "Lectura"],
                [.. views.Assembly.Measurements.Select(m => (IReadOnlyList<string>)[m.Note, m.A.ToString(), m.B.ToString(), m.Reading.Text])]),
            Warnings = [.. session.Warnings.Select(w => w.Message)],
            GuideLine = session.Guide is { } g ? $"{g.Title}: {session.GuideProgress?.Done.Count(d => d) ?? 0} de {g.Steps.Count} pasos cumplidos" : null,
        };
        string html = ReportWriter.ToHtml(model);
        string path = Path.Combine(dist, "autoprueba-informe.html");
        File.WriteAllText(path, html, System.Text.Encoding.UTF8);
        int bytes = System.Text.Encoding.UTF8.GetByteCount(html);
        if (bytes >= 2_000_000)
        {
            throw new InvalidDataException($"Autoprueba: el informe pesa {bytes} bytes (tope 2 MB).");
        }

        return $"informe: {bytes} bytes ({topPng.Length + perspectivePng.Length} bytes de capturas 640x360), todas las secciones, {path}\n";
    }

    /// <summary>B1: la Ficha se monta y se cierra bajo AOT (casts de recursos) y lista las guías que colocan el LED.</summary>
    private string SelfTestSheet()
    {
        var led = Session!.Views.Catalog.Get("LED_5mm_Rojo");
        OpenSheet(led);
        bool open = ModalLayer.Visibility == Visibility.Visible && ModalContent.Content is Views.Catalog.ComponentSheetView;
        ClosePage();
        int guides = Views.Catalog.Logic.GuideIndex.TitlesUsing(EditorServices.GuidesDirectory, led.Id).Count;
        if (!open || guides < 2)
        {
            throw new InvalidDataException($"Autoprueba: la ficha del LED {(open ? "se abrió" : "no se abrió")} y {guides} guías lo usan (se esperaban 2 o más en {EditorServices.GuidesDirectory}).");
        }

        return $"ficha: LED_5mm_Rojo abierta y cerrada; {guides} guías lo usan\n";
    }

    /// <summary>
    /// Tarea B2: las miniaturas de todo el catálogo en frío (caché borrada) por lotes entre cuadros, midiendo el hueco más largo
    /// entre tics de <c>CompositionTarget.Rendering</c> mientras tanto; después en caliente (servicio nuevo sobre los mismos PNG,
    /// sin pintar ninguna); un PNG por pieza y la del LED con esquinas transparentes y algo opaco.
    /// </summary>
    private async Task<string> SelfTestThumbnailsAsync()
    {
        var catalog = Session!.Views.Catalog.Components;
        var thumbnails = _services!.Thumbnails;
        string folder = thumbnails.Cache.Folder;
        // En frío el catálogo sigue pintando las suyas entre cuadros: si se borra la carpeta con lotes en marcha, los que caen
        // antes de contar dejan PNG que el tramo medido encuentra hechos y no cuenta como pintados. Se espera a que acaben.
        var startup = Task.WhenAll(catalog.Select(thumbnails.GetOrRender));
        int startupMs = Math.Max(10_000, catalog.Count * 100);
        if (await Task.WhenAny(startup, Task.Delay(startupMs)) != startup)
        {
            throw new InvalidDataException($"Autoprueba: las miniaturas del arranque no terminaron en {startupMs} ms ({thumbnails.Cache.Pending} pendientes).");
        }

        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }

        Canvas.Assembly.PreloadMeshes();
        await Task.Delay(50);
        // La primera pieza pintada por el dispositivo tras el reposo paga la cola de subidas y el arranque del
        // rasterizador (~80 ms medidos): una miniatura de calentamiento la deja fuera del tramo que se mide.
        _ = Canvas.Assembly.RenderComponent(catalog.First(c => c.File is not null), Thumbnails.Size, "calentar");
        // Y la basura de las fases anteriores se cobra antes: si no, un GC completo cae dentro del tramo (~50-90 ms).
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        // El catálogo ya pidió las suyas al abrirse: cuentan solo las pintadas desde aquí.
        int before = thumbnails.Cache.Rendered;
        long longestGap = 0, lastTick = 0;
        var gaps = new List<long>();
        void Tick(object? sender, object e)
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (lastTick != 0) { gaps.Add(now - lastTick); longestGap = Math.Max(longestGap, now - lastTick); }
            lastTick = now;
        }

        CompositionTarget.Rendering += Tick;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var cold = await Task.WhenAll(catalog.Select(thumbnails.GetOrRender));
        double coldMs = clock.Elapsed.TotalMilliseconds;
        CompositionTarget.Rendering -= Tick;
        double gapMs = longestGap * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        var orden = gaps.Select(g => g * 1000.0 / System.Diagnostics.Stopwatch.Frequency).OrderByDescending(g => g).ToList();
        double medianGapMs = orden.Count > 0 ? orden[orden.Count / 2] : 0;
        int pngs = Directory.GetFiles(folder, "*.png").Length;
        int rendered = thumbnails.Cache.Rendered - before;
        // El hueco suelto (una llegada de BitmapImage, el antivirus o el propio SO) no habla de los lotes: se pide la
        // mediana ≤ 40 ms y que ningún tic supere 250 (un cuadro congelado de verdad, lo que este chequeo nació a evitar).
        // Fuera de pantalla Windows baja el reloj de composición a unos 10 Hz cuando el escritorio está quieto: la mediana solo
        // habla de la app con la ventana a la vista (--visible).
        if (cold.Any(s => s is null) || pngs != catalog.Count || rendered != catalog.Count || (!Program.Background && medianGapMs > 40) || gapMs > 250)
        {
            App.WriteError($"Autoprueba: {gaps.Count} tics, mayores huecos (ms): {string.Join(", ", orden.Take(10).Select(g => g.ToString("0.0")))}; ítem más lento: {thumbnails.Cache.SlowestItem}");
            throw new InvalidDataException($"Autoprueba: en frío {cold.Count(s => s is not null)} miniaturas, {pngs} PNG, {rendered} pintadas, mediana de hueco {medianGapMs:0.0} ms y peor {gapMs:0.0} ms (se esperaban {catalog.Count}, {catalog.Count}, ≤ 40 y ≤ 250).");
        }

        var warm = new Thumbnails(Canvas.Assembly, folder);
        clock.Restart();
        var hot = await Task.WhenAll(catalog.Select(warm.GetOrRender));
        double warmMs = clock.Elapsed.TotalMilliseconds;
        if (hot.Any(s => s is null) || warm.Cache.Rendered != 0)
        {
            throw new InvalidDataException($"Autoprueba: en caliente {hot.Count(s => s is not null)} miniaturas y {warm.Cache.Rendered} pintadas (se esperaban {catalog.Count} y 0).");
        }

        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(File.ReadAllBytes(Directory.GetFiles(folder, "LED_5mm_Rojo-*.png").Single()).AsBuffer());
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, new BitmapTransform(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        CheckAlpha(data.DetachPixelData(), (int)decoder.PixelWidth, (int)decoder.PixelHeight, "miniatura del LED");
        return $"miniaturas_frio_ms: {coldMs:0} ({catalog.Count} PNG de {Thumbnails.Size}x{Thumbnails.Size} por lotes de {ThumbnailCache.BatchBudget.TotalMilliseconds} ms entre cuadros; mediana de hueco {medianGapMs:0.0} ms, peor {gapMs:0.0} ms)\n" +
            $"miniaturas_caliente_ms: {warmMs:0} ({catalog.Count} desde la caché, {warm.Cache.Rendered} pintadas)\n";
    }

    /// <summary>B1 + B2: cada celda del catálogo pidió su miniatura al abrirse; cuando todas llegaron, captura de la ventana con el catálogo a la vista.</summary>
    private async Task<string> SelfTestCatalogAsync(string pngPath)
    {
        int expected = Session!.Views.Catalog.Components.Count;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        // En frío se repinta la biblioteca entera (los PNG van por hash de GLB): el tope escala con las piezas.
        while (Catalog.ThumbnailsShown < expected && clock.ElapsedMilliseconds < Math.Max(10_000, expected * 100))
        {
            await Task.Delay(50);
        }

        if (Catalog.ThumbnailsShown < expected)
        {
            throw new InvalidDataException($"Autoprueba: el catálogo muestra {Catalog.ThumbnailsShown} miniaturas tras {clock.ElapsedMilliseconds} ms (se esperaban {expected} o más).");
        }

        // Unos cuadros más para que XAML decodifique los últimos PNG antes de la captura.
        await Task.Delay(300);
        byte[] pixels = CaptureWindow(out int w, out int h);
        File.WriteAllBytes(pngPath, await PngImage.EncodeAsync(pixels, w, h));
        return $"catalogo: {Catalog.ThumbnailsShown} celdas con miniatura ({expected} piezas); captura {w}x{h}\n";
    }

    /// <summary>
    /// B3: con el montaje cambiado, el temporizador escribe la copia (y no la repite sin cambios); vaciado el montaje, la lógica
    /// de arranque ofrece «Recuperable» con Recuperar / Descartar y Recuperar devuelve las piezas con cambios pendientes;
    /// después, la página Inicio se monta bajo AOT con las guías instaladas, un reciente con miniatura y otro ausente, y deja
    /// <c>autoprueba-inicio.png</c>.
    /// </summary>
    private async Task<string> SelfTestAutosaveAsync(string pngPath)
    {
        var session = Session!;
        _autosave.Discard(null);
        int components = session.Views.Circuit.Components.Count;
        if (!await AutosaveAsync() || !File.Exists(_autosave.PathFor(null)) || await AutosaveAsync())
        {
            throw new InvalidDataException($"Autoprueba: la copia de autoguardado no se escribió en {_autosave.PathFor(null)} (o se repitió sin cambios).");
        }

        ReplaceWithEmpty();
        OfferRecovery();
        if (!Notification.IsOpen || Notification.Title != "Recuperable" || NotificationButton.Content is not "Recuperar" || NotificationSecondaryButton.Content is not "Descartar")
        {
            throw new InvalidDataException($"Autoprueba: tras vaciar el montaje el InfoBar dice «{Notification.Title}» con «{NotificationButton.Content}» / «{NotificationSecondaryButton.Content}» (se esperaba «Recuperable» con Recuperar / Descartar).");
        }

        RunNotificationAction(_notificationAction);
        int recovered = session.Views.Circuit.Components.Count;
        if (recovered != components || !HasChanges || Notification.IsOpen)
        {
            throw new InvalidDataException($"Autoprueba: Recuperar dejó {recovered} piezas (se esperaban {components}), cambios {HasChanges}, InfoBar abierto {Notification.IsOpen}.");
        }

        _autosave.Discard(null);

        // Inicio con un reciente de verdad (zip con miniatura pintada aquí) y otro que ya no está (atenuado); captura y limpieza de la lista.
        string saved = Path.Combine(AppDataPaths.Root, "autoprueba.unicomp");
        string missing = Path.Combine(AppDataPaths.Root, "ya-no-esta.unicomp");
        using (var stream = File.Create(saved))
        {
            session.Save(stream, PngWriter.Encode(Canvas.Assembly.RenderScene(192, 128), 192, 128));
        }

        _settings.Current.AddRecentFile(missing);
        _settings.Current.AddRecentFile(saved);
        var recents = Views.Start.Logic.RecentList.Build(_settings.Current.RecentFiles, _autosave);
        OpenStart();
        bool open = ModalLayer.Visibility == Visibility.Visible && ModalContent.Content is Views.Start.StartView;
        await Task.Delay(300);
        byte[] pixels = CaptureWindow(out int w, out int h);
        File.WriteAllBytes(pngPath, await PngImage.EncodeAsync(pixels, w, h));
        ClosePage();
        _settings.Current.RecentFiles.RemoveAll(p => p == saved || p == missing);
        ShowRecentFiles();
        File.Delete(saved);
        int guides = Views.Catalog.Logic.GuideIndex.Installed(EditorServices.GuidesDirectory).Count;
        if (!open || guides < 4 || recents.Count < 2 || recents[0].Thumbnail is null || !recents[0].Exists || recents[1].Exists)
        {
            throw new InvalidDataException($"Autoprueba: la página Inicio {(open ? "se abrió" : "no se abrió")} con {recents.Count} recientes (miniatura del primero: {recents.ElementAtOrDefault(0)?.Thumbnail?.Length} bytes) y lista {guides} guías (se esperaban 4 o más).");
        }

        return $"autoguardado: copia con {components} piezas escrita una vez, «Recuperable» ofrecido tras vaciar y {recovered} piezas recuperadas con cambios pendientes\ninicio: abierto con {guides} guías, un reciente con miniatura de {recents[0].Thumbnail!.Length} bytes y otro ausente; captura {w}x{h}\n";
    }

    /// <summary>
    /// Tareas 0.1 y B4, en un paso aparte tras las comprobaciones de 3 piezas, BOM y guía: el FC-51 (header de lado) se coloca
    /// por el camino del ratón y queda apoyado por la base de su caja; deja <c>autoprueba-cenital.png</c> (vista 7, ortográfica,
    /// con los rótulos de la protoboard) y <c>autoprueba-fc51.png</c> (perspectiva sobre el módulo), ambas con fondo transparente.
    /// </summary>
    private async Task<string> SelfTestFc51Async(string dist)
    {
        var session = Session!;
        var hole = new Hole("h", 45);
        var ray = new Ray(session.Board.Position(hole).ToNumerics() + Vec3.UnitY * 0.1f, -Vec3.UnitY);
        session.BeginPlace("FC-51");
        session.MoveCursor(ray);
        session.Click(ray);
        Refresh();
        var placement = session.Views.Layout.Placements.LastOrDefault(p => session.Views.Circuit.Component(p.Reference).DefinitionId == "FC-51")
            ?? throw new InvalidDataException($"Autoprueba: el FC-51 no se colocó en {hole} ({session.Notice}).");
        float bottom = placement.Position.Y + session.Views.Catalog.Get("FC-51").Bounds!.Value.Min.Y;
        if (MathF.Abs(bottom) > 1e-4f)
        {
            throw new InvalidDataException($"Autoprueba: la base del FC-51 queda a {bottom * 1000:0.00} mm de la superficie (se esperaba apoyada).");
        }

        const int topWidth = 2560, topHeight = 1440;
        // Encuadra las piezas y las placas, no su caja común: así la protoboard sale grande y se leen letras y números.
        var top = CaptureCamera.Top(session.SceneBoxes(), (float)topWidth / topHeight);
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-cenital.png"), await PngImage.EncodeAsync(Canvas.Assembly.RenderScene(topWidth, topHeight, top), topWidth, topHeight, BitmapAlphaMode.Premultiplied));
        var side = new OrbitCamera { Target = placement.Position.ToNumerics(), Distance = 0.075f, Yaw = 0.9f, Pitch = 0.45f };
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-fc51.png"), await PngImage.EncodeAsync(Canvas.Assembly.RenderScene(1280, 720, side), 1280, 720, BitmapAlphaMode.Premultiplied));
        return $"fc51: apoyado en {hole} con la base a {bottom * 1000:0.00} mm ({session.Status}, {session.Warnings.Count} avisos); capturas cenital {topWidth}x{topHeight} y perspectiva 1280x720\n";
    }

    /// <summary>
    /// B7: el tema cambia en caliente (claves <c>*Color</c>, pinceles, tema de WinUI de la raíz) y la ventana se repinta en Claro
    /// (captura <c>autoprueba-claro.png</c>); la escala 125 % escala la raíz y desplaza la región de arrastre; el diálogo de
    /// Preferencias se monta bajo AOT, previsualiza Claro (captura <c>autoprueba-preferencias.png</c>) y Cancelar lo deshace.
    /// </summary>
    private async Task<string> SelfTestThemeAsync(string dist)
    {
        // Sobre una copia: el temporizador de ajustes no debe guardar el tema de la prueba (la siguiente autoprueba arrancaría en Claro).
        AppSettings probe = _settings.Current.Clone();
        void Switch(string theme)
        {
            probe.Theme = theme;
            ThemeResources.ApplyCurrent(probe);
        }

        uint Panel() => ThemeResources.ToArgb(ThemeResources.SolidColor("PanelBrush"));
        Switch(AppSettings.GraphiteTheme);
        Switch(AppSettings.LightTheme);
        int recolored = ThemeResources.LastRecolored;
        uint canvas = ThemeResources.ToArgb(ThemeResources.Color("CanvasColor"));
        if (Panel() != Themes.Light["PanelColor"] || canvas != Themes.Light["CanvasColor"] || Root.ActualTheme != ElementTheme.Light || recolored < 100)
        {
            throw new InvalidDataException($"Autoprueba: al pasar a Claro el panel es #{Panel():X8}, el lienzo #{canvas:X8}, la raíz {Root.ActualTheme} y se recolorearon {recolored} pinceles (se esperaban #{Themes.Light["PanelColor"]:X8}, #{Themes.Light["CanvasColor"]:X8}, Light y más de 100).");
        }

        await Task.Delay(400);
        byte[] pixels = CaptureWindow(out int w, out int h);
        // Un punto de la barra de título (fondo de la ventana, sin texto): en Claro es casi blanco.
        int at = ((4 * w) + (w / 2)) * 4;
        if (pixels[at + 1] < 0x80)
        {
            throw new InvalidDataException($"Autoprueba: la ventana sigue oscura tras pasar a Claro (verde {pixels[at + 1]} en la barra de título).");
        }

        File.WriteAllBytes(Path.Combine(dist, "autoprueba-claro.png"), await PngImage.EncodeAsync(pixels, w, h));

        double widthAt100 = Root.ActualWidth;
        _settings.Current.UiScale = 125;
        ApplyUiScale();
        Root.UpdateLayout();
        UpdateDragRegion();
        TitleBarDragRegion.Rect? at125 = _dragRegion;
        double widthAt125 = Root.ActualWidth;
        _settings.Current.UiScale = 100;
        ApplyUiScale();
        Root.UpdateLayout();
        UpdateDragRegion();
        TitleBarDragRegion.Rect? at100 = _dragRegion;
        if (at125 is not { } big || at100 is not { } normal || big.X <= normal.X || big.Width <= 0 || Math.Abs((widthAt125 * 1.25) - widthAt100) > 2)
        {
            throw new InvalidDataException($"Autoprueba: a 125 % la raíz mide {widthAt125} (100 %: {widthAt100}) y la región de arrastre es {at125} (100 %: {at100}); se esperaba la raíz dividida por 1,25 y la región desplazada a la derecha.");
        }

        ThemeResources.ApplyCurrent(_settings.Current);
        uint before = Panel();
        var view = new Views.Preferences.PreferencesView();
        view.Attach(_settings.Current, Shortcuts, BoardIds());
        var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, Title = "Preferencias", Content = view, PrimaryButtonText = "Guardar", CloseButtonText = "Cancelar" };
        Task<ContentDialogResult?> shown = DialogGate.ShowAsync(dialog);
        await Task.Delay(400);
        view.SelectThemeForSelfTest(AppSettings.LightTheme);
        await Task.Delay(400);
        // El título del diálogo lo pinta un pincel de fábrica puesto por un VisualState (WinUI no lo vuelve a resolver): tiene que haberse invertido.
        uint title = Descendants(dialog).OfType<TextBlock>().Where(b => b.Text == "Preferencias").Select(b => ThemeResources.ToArgb(WinRT.CastExtensions.As<SolidColorBrush>(b.Foreground).Color)).FirstOrDefault(0xFFFFFFFF);
        bool previewed = Panel() == Themes.Light["PanelColor"] && dialog.ActualTheme == ElementTheme.Light && ColorMath.Luminance(title) < 0.5;
        pixels = CaptureWindow(out w, out h);
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-preferencias.png"), await PngImage.EncodeAsync(pixels, w, h));
        dialog.Hide();
        await shown;
        view.Discard();
        if (!previewed || Panel() != before)
        {
            throw new InvalidDataException($"Autoprueba: Preferencias {(previewed ? "previsualizó" : "no previsualizó")} Claro (diálogo en {dialog.ActualTheme}, título #{title:X8}) y tras Cancelar el panel es #{Panel():X8} (se esperaba #{before:X8}).");
        }

        return $"tema: Claro en caliente ({recolored} pinceles recoloreados, raíz Light, captura {w}x{h}); escala 125 % con la región de arrastre en x={big.X} (100 %: x={normal.X}); Preferencias previsualiza Claro (diálogo en Light, título #{title:X8}) y Cancelar lo deshace\n";
    }

    /// <summary>
    /// B6: el inspector sobre una Resistencia 220 colocada por el camino del ratón enseña «220 Ω» y sus bandas; teclear un dígito abre el
    /// campo Valor con él y «4,7k» + Intro cambia valor y modelo (Resistencia_4k7, bandas amarillo · violeta · rojo · dorado) en un paso que
    /// Ctrl+Z y Ctrl+Y recorren (captura <c>autoprueba-inspector.png</c>); un valor sin modelo (390) conserva la pieza y el 3D tiñe sus
    /// bandas; con todo seleccionado el valor es «—»; «Ver en esquema» centra el símbolo y «Ver en montaje» vuelve con la pieza seleccionada.
    /// </summary>
    private async Task<string> SelfTestInspectorAsync(string pngPath)
    {
        var session = Session!;
        var hole = new Hole("g", 5);
        var ray = new Ray(session.Board.Position(hole).ToNumerics() + Vec3.UnitY * 0.1f, -Vec3.UnitY);
        session.BeginPlace("Resistencia_220");
        session.MoveCursor(ray);
        session.Click(ray);
        string reference = session.Selected ?? throw new InvalidDataException($"Autoprueba: la Resistencia_220 no se colocó en {hole} ({session.Notice}).");
        ShowInspectorTab();
        Refresh();
        if (!Inspector.CanType || Inspector.ValueText != "220 Ω" || Inspector.BandNames != "rojo · rojo · marrón · dorado")
        {
            throw new InvalidDataException($"Autoprueba: el inspector de {reference} dice «{Inspector.ValueText}» con bandas «{Inspector.BandNames}» (se esperaban «220 Ω» y rojo · rojo · marrón · dorado).");
        }

        Inspector.BeginTyping('4');
        string typed = Inspector.ValueText;
        Inspector.CommitValue("4,7k");
        var piece = session.Views.Circuit.Component(reference);
        if (typed != "4" || piece.DefinitionId != "Resistencia_4k7" || Inspector.ValueText != "4,7 kΩ" || Inspector.BandNames != "amarillo · violeta · rojo · dorado" || session.Views.History.UndoLabel != $"valor de {reference}")
        {
            throw new InvalidDataException($"Autoprueba: tras teclear «{typed}» y aplicar 4,7k la pieza es {piece.DefinitionId}, el inspector dice «{Inspector.ValueText}» con bandas «{Inspector.BandNames}» y Deshacer es «{session.Views.History.UndoLabel}».");
        }

        await Task.Delay(300);
        byte[] pixels = CaptureWindow(out int w, out int h);
        File.WriteAllBytes(pngPath, await PngImage.EncodeAsync(pixels, w, h));
        Invoke("edit.undo");
        string afterUndo = session.Views.Circuit.Component(reference).DefinitionId;
        Invoke("edit.redo");
        string afterRedo = session.Views.Circuit.Component(reference).DefinitionId;
        if (afterUndo != "Resistencia_220" || afterRedo != "Resistencia_4k7")
        {
            throw new InvalidDataException($"Autoprueba: Deshacer dejó {afterUndo} y Rehacer {afterRedo} (se esperaban Resistencia_220 y Resistencia_4k7).");
        }

        // Un valor sin modelo en el catálogo: la pieza conserva su geometría y el 3D tiñe las bandas del GLB con el valor nuevo.
        Inspector.CommitValue("390");
        Canvas.Assembly.Paint(read: false);
        piece = session.Views.Circuit.Component(reference);
        if (piece.DefinitionId != "Resistencia_4k7" || piece.Value != 390 || Canvas.Assembly.BandedPieces != 1 || Inspector.BandNames != "naranja · blanco · marrón · dorado")
        {
            throw new InvalidDataException($"Autoprueba: con 390 la pieza es {piece.DefinitionId} con valor {piece.Value}, el 3D tiñe {Canvas.Assembly.BandedPieces} piezas y las bandas son «{Inspector.BandNames}».");
        }

        session.SelectAll();
        Refresh();
        string common = Inspector.ValueText;
        session.SelectReference(reference);
        Refresh();
        Invoke("edit.viewInSchematic");
        var pixel = Canvas.Schematic.SymbolPixel(reference) ?? throw new InvalidDataException($"Autoprueba: {reference} no tiene símbolo en el esquema.");
        double dx = pixel.X - Canvas.Schematic.ActualWidth / 2, dy = pixel.Y - Canvas.Schematic.ActualHeight / 2;
        bool centered = Canvas.View == CanvasView.Schematic && session.Schematic.SelectedReference == reference && Math.Abs(dx) <= 1 && Math.Abs(dy) <= 1;
        Invoke("edit.viewInAssembly");
        bool back = Canvas.View == CanvasView.Assembly && session.Selected == reference;
        if (common != Views.Inspector.Logic.InspectorFields.Mixed || !centered || !back)
        {
            throw new InvalidDataException($"Autoprueba: con todo seleccionado el valor es «{common}» (se esperaba «—»); «Ver en esquema» {(centered ? "centró" : $"no centró ({dx:0.0}, {dy:0.0} px, vista {Canvas.View})")} y «Ver en montaje» {(back ? "volvió" : "no volvió")}.");
        }

        session.DeleteSelected();
        Refresh();
        var vertical = session.Views.AddComponent("Resistencia_330_vertical", anchor3D: new Hole("g", 5));
        session.SelectReference(vertical);
        Refresh();
        Inspector.CommitValue("10k");
        var changed = session.Views.Circuit.Component(vertical);
        if (changed.DefinitionId != "Resistencia_10k" || Inspector.ValueText != "10 kΩ")
        {
            throw new InvalidDataException($"Autoprueba: 10k en la vertical dejó {changed.DefinitionId} / «{Inspector.ValueText}».");
        }
        Invoke("edit.undo");
        if (session.Views.Circuit.Component(vertical).DefinitionId != "Resistencia_330_vertical")
        {
            throw new InvalidDataException("Autoprueba: deshacer 10k no recuperó la resistencia vertical.");
        }
        session.DeleteSelected();
        Refresh();
        return $"inspector: {reference} 220 → 4,7k (Resistencia_4k7, bandas amarillo · violeta · rojo · dorado, deshacer y rehacer), 390 sin modelo con bandas teñidas en 3D, vertical → 10k sin LDR y deshacer, varias piezas «—», Ver en esquema centra ({dx:0.0}, {dy:0.0} px) y Ver en montaje vuelve; captura {w}x{h}\n";
    }

    /// <summary>
    /// B8, al final y sobre un montaje vacío: un ESP32 y tres cables (arco de hueco a hueco por encima del módulo, jumper de 4 huecos
    /// que sale Puente solo, Recto a través del canal). Ningún punto del arco entra en la caja del ESP32 ni baja de la superficie, la
    /// paleta del desplegable tiene 12 colores con pincel propio y queda <c>autoprueba-cables.png</c> con las tres formas.
    /// </summary>
    private async Task<string> SelfTestWiresAsync(string dist)
    {
        var session = Session!;
        session.Clear();
        var views = session.Views;
        string esp = views.AddComponent("ESP32_DevKit_30P", anchor3D: new Hole("j", 47));
        var placement = views.Layout.PlacementOf(esp)!;
        Aabb box = views.Catalog.Get("ESP32_DevKit_30P").Bounds!.Value.Placed(placement.Position.ToNumerics(), placement.RotationDegrees);
        views.Connect3D(Terminal.Of(new Hole("f", 26)), Terminal.Of(new Hole("f", 50)), "verde");
        views.Connect3D(Terminal.Of(new Hole("d", 51)), Terminal.Of(new Hole("d", 55)), "naranja");
        views.Connect3D(Terminal.Of(new Hole("b", 24)), Terminal.Of(new Hole("i", 24)), "morado", WireShape.Straight);
        session.ViewsChanged();
        var shapes = views.Layout.Wires.Select(w => w.Shape).ToList();
        var arc = AutoPlace3D.Route(views.Layout.Wires[0], views.Circuit, views.Layout, views.Catalog)!;
        int inside = 0, under = 0;
        float apex = 0;
        for (int i = 0; i <= 400; i++)
        {
            var p = arc.At(i / 400f);
            apex = MathF.Max(apex, p.Y);
            if (p.X > box.Min.X && p.X < box.Max.X && p.Y > box.Min.Y && p.Y < box.Max.Y && p.Z > box.Min.Z && p.Z < box.Max.Z) inside++;
            if (p.Y < -1e-6f) under++;
        }

        int painted = Palette.Children.OfType<Button>().Count(b => !ReferenceEquals(b.Background, ThemeResources.Brush("TextMutedBrush")));
        if (!shapes.SequenceEqual([WireShape.Arc, WireShape.Bridge, WireShape.Straight]) || inside != 0 || under != 0 || painted != 12)
        {
            throw new InvalidDataException($"Autoprueba: cables {string.Join(", ", shapes)} (se esperaban Arc, Bridge, Straight); {inside} puntos del arco dentro del ESP32 y {under} bajo la superficie (se esperaban 0 y 0); {painted} colores con pincel en la paleta (se esperaban 12).");
        }

        Refresh();
        var camera = new OrbitCamera { Target = placement.Position.ToNumerics(), Distance = 0.17f, Yaw = 0.55f, Pitch = 0.5f };
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-cables.png"), await PngImage.EncodeAsync(Canvas.Assembly.RenderScene(1280, 720, camera), 1280, 720, BitmapAlphaMode.Premultiplied));
        return $"cables: arco de f26 a f50 a {apex * 1000:0.0} mm sobre el ESP32 (caja hasta {box.Max.Y * 1000:0.0} mm), puente d51-d55 por defecto, recto b24-i24; paleta de {painted} colores; captura 1280x720\n";
    }

    /// <summary>
    /// B9, sobre un montaje vacío: dos Resistencia_330 (huella de 4 huecos). A R1 se le arrastra la pata 2 por el camino del ratón
    /// de c24 a c23 (3 huecos) y a R2 se le teclea 7 en el inspector; PinHoles respeta la separación, el 3D pinta dos patas dobladas
    /// como tubo, Deshacer y Rehacer recorren el paso, la BOM no cambia y queda <c>autoprueba-patas.png</c>.
    /// </summary>
    private async Task<string> SelfTestLegsAsync(string dist)
    {
        var session = Session!;
        session.Clear();
        var views = session.Views;
        string r1 = views.AddComponent("Resistencia_330", anchor3D: new Hole("c", 20));
        string r2 = views.AddComponent("Resistencia_330", anchor3D: new Hole("c", 30));
        session.ViewsChanged();
        var def = views.Catalog.Get("Resistencia_330");
        string bom = Core.Bom.BillOfMaterials.Csv(Core.Bom.BillOfMaterials.Build(views.Circuit, views.Layout, views.Catalog));
        string Holes(string r) => string.Join(" ", AutoPlace3D.PinHoles(session.Board, views.Layout.PlacementOf(r)!, views.Circuit, views.Catalog).Select(x => x.Hole));

        // Arrastre de la pata 2 de R1 (clavada en c24) hasta c23.
        session.SelectReference(r1);
        var pin = new Ray(AutoPlace3D.PinPosition(views.Layout.PlacementOf(r1)!, def.Pin("2")).Position.ToNumerics() + Vec3.UnitY * 0.1f, -Vec3.UnitY);
        var target = new Ray(session.Board.Position(new Hole("c", 23)).ToNumerics() + Vec3.UnitY * 0.1f, -Vec3.UnitY);
        session.PressAt(pin, new Point2(100, 100));
        bool kept = session.MoveTo(target, new Point2(120, 100));
        bool dropped = session.ReleaseAt(target, new Point2(120, 100));
        if (!kept || !dropped || session.Notice is not null || views.Circuit.Component(r1).LegSpan != 3 || Holes(r1) != "c20 c23")
        {
            throw new InvalidDataException($"Autoprueba: arrastrar la pata 2 de {r1} a c23 dejó separación {views.Circuit.Component(r1).LegSpan} en {Holes(r1)} (gesto {kept}/{dropped}, aviso «{session.Notice}»; se esperaban 3 y c20 c23).");
        }

        // 7 huecos tecleados en el inspector para R2.
        ShowInspectorTab();
        session.SelectReference(r2);
        Refresh();
        double shown = Inspector.LegSpanValue;
        Inspector.CommitLegSpan(7);
        if (shown != 4 || views.Circuit.Component(r2).LegSpan != 7 || Holes(r2) != "c30 c37" || session.Views.History.UndoLabel != $"patas de {r2}")
        {
            throw new InvalidDataException($"Autoprueba: el inspector enseñaba {shown} huecos y tras teclear 7 {r2} tiene separación {views.Circuit.Component(r2).LegSpan} en {Holes(r2)} con Deshacer «{session.Views.History.UndoLabel}» (se esperaban 4, 7, c30 c37 y «patas de {r2}»).");
        }

        Invoke("edit.undo");
        string afterUndo = Holes(r2);
        Invoke("edit.redo");
        string afterRedo = Holes(r2);
        if (afterUndo != "c30 c34" || afterRedo != "c30 c37")
        {
            throw new InvalidDataException($"Autoprueba: Deshacer dejó {r2} en {afterUndo} y Rehacer en {afterRedo} (se esperaban c30 c34 y c30 c37).");
        }

        string bomAfter = Core.Bom.BillOfMaterials.Csv(Core.Bom.BillOfMaterials.Build(views.Circuit, views.Layout, views.Catalog));
        Refresh();
        Canvas.Assembly.Paint(read: false);
        if (bomAfter != bom || Canvas.Assembly.BentLegsPainted != 2)
        {
            throw new InvalidDataException($"Autoprueba: la BOM {(bomAfter == bom ? "no cambió" : "cambió")} y el 3D pintó {Canvas.Assembly.BentLegsPainted} patas dobladas (se esperaban igual y 2).");
        }

        var camera = new OrbitCamera { Target = session.Board.Position(new Hole("c", 28)).ToNumerics(), Distance = 0.075f, Yaw = 0.35f, Pitch = 0.55f };
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-patas.png"), await PngImage.EncodeAsync(Canvas.Assembly.RenderScene(1280, 720, camera), 1280, 720, BitmapAlphaMode.Premultiplied));
        return $"patas: {r1} a 3 huecos arrastrando la pata (c20 c23), {r2} a 7 desde el inspector (c30 c37) con deshacer y rehacer; 2 patas dobladas pintadas; BOM igual; captura 1280x720\n";
    }

    /// <summary>
    /// B13: Ver › Banco (Ctrl+B) abre el banco con su separador y lo cierra del todo (fila a 0 y separador oculto); soltar el separador
    /// abajo lo cierra conservando la proporción; Medir lo reabre solo si «Abrir el banco al medir» lo permite. Captura sin banco.
    /// </summary>
    private async Task<string> SelfTestBenchAsync(string pngPath)
    {
        AppSettings s = _settings.Current;
        bool Open() => !s.BenchCollapsed && Bench.Visibility == Visibility.Visible && BenchSplitter.Visibility == Visibility.Visible && BenchRow.Height.Value > 0;
        bool Closed() => s.BenchCollapsed && Bench.Visibility == Visibility.Collapsed && BenchSplitter.Visibility == Visibility.Collapsed && BenchRow.Height.Value == 0;
        if (!s.BenchCollapsed) Invoke("view.bench");
        Invoke("view.bench");
        bool opened = Open();
        double height = BenchRow.Height.Value;
        double share = s.BenchShare;
        OnBenchResized(0);
        bool closedByDrag = Closed() && s.BenchShare == share;
        OnBenchResized(height + 40);
        bool reopenedByDrag = Open() && BenchRow.Height.Value > height;
        OnBenchResized(0);
        Invoke("mode.measure");
        bool reopenedByMeasure = Open();
        Invoke("mode.cancel");
        Invoke("view.bench");
        s.OpenBenchOnMeasure = false;
        Invoke("mode.measure");
        bool keptClosed = Closed();
        s.OpenBenchOnMeasure = true;
        Invoke("mode.cancel");
        if (!opened || !closedByDrag || !reopenedByDrag || !reopenedByMeasure || !keptClosed)
        {
            throw new InvalidDataException($"Autoprueba: banco abierto con Ctrl+B {opened} ({height} px), cerrado al soltar abajo {closedByDrag} (proporción {s.BenchShare:0.00} de {share:0.00}), reabierto al soltar {reopenedByDrag}, reabierto por Medir {reopenedByMeasure}, cerrado con la preferencia apagada {keptClosed}.");
        }

        await Task.Delay(300);
        byte[] pixels = CaptureWindow(out int w, out int h);
        File.WriteAllBytes(pngPath, await PngImage.EncodeAsync(pixels, w, h));
        return $"banco: Ctrl+B lo abre a {height} px (proporción {share:0.00}) y soltar el separador abajo lo cierra del todo conservándola; Medir lo reabre y con «Abrir el banco al medir» apagado no; captura sin banco {w}x{h}\n";
    }

    /// <summary>
    /// C4: con instantánea de simulación, el cable bajo el ratón da V e I en el globo (captura con el banco en Multímetro y 12 V entre rieles);
    /// «Anotar medida» guarda 12 V con etiqueta y hora y sobrevive a guardar y abrir el .unicomp; la lista de materiales en TSV tiene tres columnas.
    /// </summary>
    private async Task<string> SelfTestProbeAsync(string dist)
    {
        var session = Session!;
        // Las fases de cables y patas dejan sus propios montajes: la sonda necesita un circuito alimentado
        // (12 V por los rieles y una 1 kΩ, como el de LoadSelfTestScene) para que los cables tengan V e I.
        session.Clear();
        var views = session.Views;
        string supply = views.AddComponent("Fuente_12V_5A");
        views.Connect3D(Terminal.Of(new PinRef(supply, "+V1")), Terminal.Of(new Hole("top+", 5)), "rojo");
        views.Connect3D(Terminal.Of(new PinRef(supply, "-V1")), Terminal.Of(new Hole("top-", 5)), "negro");
        views.AddComponent("Resistencia_1k", anchor3D: new Hole("c", 10));
        views.Connect3D(Terminal.Of(new Hole("top+", 8)), Terminal.Of(new Hole("a", 10)), "rojo");
        views.Connect3D(Terminal.Of(new Hole("e", 14)), Terminal.Of(new Hole("top-", 16)), "negro");
        session.ViewsChanged();
        session.Analysis.Wait();
        static Ray Down(Vec3 p) => new(p + Vec3.UnitY * 0.1f, -Vec3.UnitY);
        Invoke("view.assembly");
        if (_settings.Current.BenchCollapsed) Invoke("view.bench");
        Bench.ShowTab("multimetro");
        session.Live.Advance(0.1);
        Invoke("mode.measure");
        foreach (var rail in new[] { "top+", "top-" }) session.Click(Down(session.Board.Position(new Hole(rail, 10)).ToNumerics()));
        Measurement? probe = null;
        foreach (var w in session.Wires())
        {
            session.MoveCursor(Down(w.Route.At(0.5f).ToNumerics()));
            if (session.HoverProbe is { Volts: not null, Amps: not null } p) { probe = p; break; }
        }

        if (probe is null || session.Reading?.Volts is not double volts || Math.Abs(volts - 12) > 0.05)
        {
            throw new InvalidDataException($"Autoprueba: la sonda dio «{session.HoverProbe?.Text ?? "nada"}» sobre los cables y el multímetro {session.Reading?.Text ?? "nada"} entre rieles (se esperaban V e I, y 12 V).");
        }

        Canvas.Assembly.SyncHover();
        Refresh();
        await Task.Delay(300);
        byte[] pixels = CaptureWindow(out int width, out int height);
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-sonda.png"), await PngImage.EncodeAsync(pixels, width, height));

        string hint = Bench.NoteMeasurement("entre rieles");
        var noted = views.Assembly.Measurements.LastOrDefault();
        using var file = new MemoryStream();
        Core.Serialization.UnicompFile.Save(file, views.Assembly, null);
        file.Position = 0;
        var reopened = Core.Serialization.UnicompFile.Load(file).Measurements.LastOrDefault();
        string tsv = Core.Bom.BillOfMaterials.Tsv(Core.Bom.BillOfMaterials.Build(views.Circuit, views.Layout, views.Catalog));
        File.WriteAllText(Path.Combine(dist, "autoprueba-materiales.tsv"), tsv, System.Text.Encoding.UTF8);
        string[] rows = tsv.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        bool threeColumns = rows.Length > 1 && rows.All(r => r.Split('\t').Length == 3);
        if (noted is null || noted.Reading.Volts is not double v || Math.Abs(v - 12) > 0.05 || noted.Note != "entre rieles" || noted.Time is null || reopened != noted || !threeColumns)
        {
            throw new InvalidDataException($"Autoprueba: anotar dejó «{hint}» ({noted?.Reading.Text}, etiqueta «{noted?.Note}», hora {noted?.Time}), reabierta igual {reopened == noted}, TSV de tres columnas {threeColumns}.");
        }

        // Todo como estaba: sin la anotación, sin puntas, sin globo y con el banco cerrado.
        session.Undo();
        Invoke("mode.cancel");
        session.MoveCursor(new Ray(new Vec3(1, 1, 1), -Vec3.UnitY));
        Canvas.Assembly.SyncHover();
        Invoke("view.bench");
        return $"sonda: lectura «{probe.Text}» sobre un cable con instantánea (globo oculto en ejecución de fondo); «{hint}» con hora {noted.Time:HH:mm:ss}, reabierta igual desde .unicomp; materiales TSV de {rows.Length} filas × 3 columnas; captura {width}x{height}\n";
    }

    /// <summary>
    /// B10 con colocación libre: en la Protoboard 400, de tres ESP32 que vienen de Esquema → Montaje uno se clava y los otros dos quedan sueltos
    /// en la mesa (ya no hay «sin sitio» ni aviso de protoboard llena); uno de los sueltos se lleva con el fantasma (BeginMove) y sobre la placa se clava; después vuelve al montaje de siempre.
    /// </summary>
    private async Task<string> SelfTestUnplacedAsync()
    {
        var session = Session!;
        var savedAssembly = session.Views.Assembly;
        try
        {
            Invoke("view.schematic");
            session.Clear();
            session.Views.Layout.Board = BreadboardKind.Points400;
            session.ViewsChanged();
            string u1 = session.Views.AddComponent("ESP32_DevKit_30P");
            string u2 = session.Views.AddComponent("ESP32_DevKit_30P");
            string u3 = session.Views.AddComponent("ESP32_DevKit_30P");
            session.ViewsChanged();
            Invoke("view.assembly");
            await Task.Delay(100);
            var loose = new[] { u1, u2, u3 }.Where(r => session.Views.Layout.PlacementOf(r) is { Anchor: null }).ToList();
            bool full = Notification.IsOpen && Notification.Title == "Piezas sin colocar";
            if (session.Unplaced.Count != 0 || loose.Count != 2 || full)
            {
                throw new InvalidDataException($"Autoprueba: la 400 con 3 ESP32 dejó {session.Unplaced.Count} piezas sin sitio y {loose.Count} sueltas en la mesa, aviso de protoboard llena {full} (se esperaban 0, 2 y sin aviso).");
            }

            // El fantasma nace con el primer movimiento del ratón, como al colocar desde el catálogo; sobre la placa se clava.
            bool moving = session.BeginMove(loose[0]);
            session.MoveCursor(new Ray(session.Board.Position(new Hole("e", 10)).ToNumerics() + Vec3.UnitY * 0.1f, -Vec3.UnitY));
            bool placingGhost = moving && session.Mode == EditorMode.Move && session.Moving == loose[0] && session.Ghost is { Anchor: not null };
            if (!placingGhost)
            {
                throw new InvalidDataException($"Autoprueba: mover {loose[0]} dejó modo {session.Mode}, pieza {session.Moving}, fantasma clavado {session.Ghost?.Anchor is not null} (se esperaba Move, {loose[0]} y fantasma sobre un hueco).");
            }

            session.Cancel();
            return $"sin_sitio: Protoboard 400 con 3 ESP32 deja {loose.Count} sueltos en la mesa ({string.Join(", ", loose)}) y ninguno sin sitio; el fantasma de {loose[0]} se clava sobre la placa\n";
        }
        finally
        {
            session.Clear();
            // Load lee un .unicomp (zip), no el JSON suelto.
            var saved = new MemoryStream();
            Core.Serialization.UnicompFile.Save(saved, savedAssembly, null);
            saved.Position = 0;
            session.Load(saved);
            Invoke("view.assembly");
            Refresh();
        }
    }

    /// <summary>
    /// Varias protoboards y mesa, sobre el montaje de siempre: añade una 400 pegada a la 830, clava en ella una resistencia, tiende un cable de
    /// placa a placa, deja un ESP32 suelto en la mesa (con el ratón) con un cable a uno de sus pines y exige un rótulo de referencia por pieza;
    /// después lleva la segunda placa a otro sitio girada 90° con lo clavado en ella. Deja <c>autoprueba-placas.png</c> (cenital, pegadas),
    /// <c>autoprueba-placas-giradas.png</c> (cenital, tras moverla) y <c>autoprueba-placas-inspector.png</c> (la ventana con la sección Montaje
    /// y sus botones de placa), y lo deshace todo.
    /// </summary>
    private async Task<string> SelfTestBoardsAsync(string dist)
    {
        var session = Session!;
        int components = session.Views.Circuit.Components.Count, wires = session.Views.Layout.Wires.Count, steps = 0;
        int index = session.AddBoard(BreadboardKind.Points400);
        string resistor = session.Views.AddComponent("Resistencia_330", anchor3D: new Hole("c", 10, index));
        session.Views.Connect3D(Terminal.Of(new Hole("a", 30)), Terminal.Of(new Hole("a", 10, index)), "verde");
        session.ViewsChanged();
        steps += 3;
        var table = new Ray(new Vec3(-0.14f, 0.1f, 0.03f), -Vec3.UnitY);
        session.BeginPlace("ESP32_DevKit_30P");
        session.MoveCursor(table);
        session.Click(table);
        string micro = session.Selected ?? throw new InvalidDataException($"Autoprueba: el ESP32 no se dejó en la mesa ({session.Notice}).");
        session.Views.Connect3D(Terminal.Of(new PinRef(micro, "G23")), Terminal.Of(new Hole("a", 5)), "azul");
        session.ViewsChanged();
        steps += 2;
        session.SelectReference(null);
        ShowInspectorTab();
        // Un rótulo por pieza pide verlas todas: la cámara que dejó el paso anterior no tiene por qué encuadrar la segunda placa y la mesa.
        var camera = Canvas.Assembly.Camera;
        var (target, yaw, pitch, distance) = (camera.Target, camera.Yaw, camera.Pitch, camera.Distance);
        camera.Frame(session.SceneBounds());
        Refresh();
        Canvas.Assembly.Paint(read: false);
        var placed = session.Views.Layout.PlacementOf(resistor);
        var loose = session.Views.Layout.PlacementOf(micro);
        int pieces = session.Views.Layout.Placements.Count;
        if (session.Board.Boards.Count != 2 || session.Board.Boards[index].Kind != BreadboardKind.Points400 || placed?.Anchor?.Board != index || loose is not { Anchor: null }
            || Canvas.Assembly.ReferenceLabelsPainted != pieces)
        {
            throw new InvalidDataException($"Autoprueba: con la segunda placa hay {session.Board.Boards.Count} placas, la resistencia en {placed?.Anchor}, el ESP32 {(loose?.Anchor is null ? "suelto" : "clavado")} y {Canvas.Assembly.ReferenceLabelsPainted} rótulos de referencia para {pieces} piezas (se esperaban 2 placas, un hueco de la placa 2, suelto y un rótulo por pieza; {Canvas.Assembly.OverlayStats}).");
        }

        const int width = 2560, height = 1440;
        async Task TopAsync(string name)
        {
            var top = CaptureCamera.Top(session.SceneBoxes(), (float)width / height);
            File.WriteAllBytes(Path.Combine(dist, name), await PngImage.EncodeAsync(Canvas.Assembly.RenderScene(width, height, top), width, height, BitmapAlphaMode.Premultiplied));
        }

        await TopAsync("autoprueba-placas.png");
        await Task.Delay(300);
        byte[] pixels = CaptureWindow(out int w, out int h);
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-placas-inspector.png"), await PngImage.EncodeAsync(pixels, w, h));

        // La segunda placa, a la derecha y girada: la resistencia va con ella y sigue en sus huecos.
        var away = new Ray(new Vec3(0.2f, 0.1f, 0.02f), -Vec3.UnitY);
        bool carrying = session.BeginMoveBoard(index);
        session.MoveCursor(away);
        session.Rotate();
        session.Click(away);
        steps++;
        var moved = session.Views.Layout.Boards[index];
        var holes = AutoPlace3D.PinHoles(session.Board, session.Views.Layout.PlacementOf(resistor)!, session.Views.Circuit, session.Views.Catalog).Select(x => x.Hole).ToList();
        if (!carrying || moved.RotationDegrees != 90 || session.Mode != EditorMode.Select || holes.Count != 2 || !holes.All(x => x.Board == index && session.Board.IsValid(x)))
        {
            throw new InvalidDataException($"Autoprueba: tras mover la placa 2 quedó a {moved.RotationDegrees}° en modo {session.Mode} y la resistencia en {string.Join(", ", holes)} ({session.Notice}).");
        }

        Canvas.Assembly.Paint(read: false);
        await TopAsync("autoprueba-placas-giradas.png");
        (camera.Target, camera.Yaw, camera.Pitch, camera.Distance) = (target, yaw, pitch, distance);
        for (; steps > 0; steps--)
        {
            session.Undo();
        }

        Refresh();
        if (session.Board.Boards.Count != 1 || session.Views.Circuit.Components.Count != components || session.Views.Layout.Wires.Count != wires)
        {
            throw new InvalidDataException($"Autoprueba: deshacer las placas dejó {session.Board.Boards.Count} placas, {session.Views.Circuit.Components.Count} piezas y {session.Views.Layout.Wires.Count} cables (se esperaban 1, {components} y {wires}).");
        }

        return $"placas: segunda protoboard de 400 pegada a la 830 con {resistor} en {placed.Anchor}, un cable de placa a placa y {micro} suelto en la mesa; {pieces} rótulos de referencia; movida y girada 90° con lo clavado; todo deshecho\n";
    }

    /// <summary>
    /// C1, sobre un montaje vacío: LED directo a la fuente. Los avisos llegan del Task aparte, la pestaña y la barra de estado cuentan 1,
    /// la fila desplegada trae las tres frases y «Arreglar» mete una resistencia de ≈560 Ω en serie (0 avisos, el LED luce); «Solo errores» deja
    /// la lista como estaba porque es un error. Queda <c>autoprueba-avisos.png</c> con la pestaña abierta antes del arreglo.
    /// </summary>
    private async Task<string> SelfTestWarningsAsync(string pngPath)
    {
        var session = Session!;
        session.Clear();
        var views = session.Views;
        string led = views.AddComponent("LED_5mm_Rojo", anchor3D: new Hole("c", 20));
        string supply = views.AddComponent("Fuente_12V_5A");
        // El LED_5mm_Rojo real clava el ánodo en el ancla (c20) y el cátodo en c21.
        views.Connect3D(Terminal.Of(new PinRef(supply, "+V1")), Terminal.Of(new Hole("a", 20)), "rojo");
        views.Connect3D(Terminal.Of(new PinRef(supply, "-V1")), Terminal.Of(new Hole("a", 21)), "negro");
        session.ViewsChanged();
        session.Analysis.Wait();
        ShowWarnings(led);
        Refresh();
        var warning = session.Warnings.FirstOrDefault(w => w.Code == "LED_SIN_RESISTENCIA") ?? throw new InvalidDataException($"Autoprueba: sin LED_SIN_RESISTENCIA ({string.Join(", ", session.Warnings.Select(w => w.Code))}).");
        var text = Core.Warnings.WarningTexts.Explain(warning);
        if (session.Warnings.Count != 1 || WarningsTab.Content as string != "Avisos (1)" || WarningCountText.Text != "⚠ 1" || !Core.Warnings.WarningFixes.CanFix(views, warning))
        {
            throw new InvalidDataException($"Autoprueba: {session.Warnings.Count} avisos, pestaña «{WarningsTab.Content}», barra «{WarningCountText.Text}» (se esperaban 1, «Avisos (1)» y «⚠ 1» con arreglo).");
        }

        await Task.Delay(300);
        byte[] pixels = CaptureWindow(out int w, out int h);
        File.WriteAllBytes(pngPath, await PngImage.EncodeAsync(pixels, w, h));

        if (!session.Fix(warning))
        {
            throw new InvalidDataException($"Autoprueba: «Arreglar» falló: {session.Notice}");
        }

        session.Analysis.Wait();
        Refresh();
        // «Arreglar» mete la resistencia mínima calculada (560 Ω para el LED rojo a 12 V): sin modelo exacto en el catálogo
        // va sobre una resistencia fija (no el LDR, que también es Resistor) y el 3D tiñe sus bandas con el valor nuevo.
        var resistor = views.Circuit.Components.FirstOrDefault(c => views.Catalog.Get(c.DefinitionId).Electrical.Model == Core.Catalog.ElectricalModel.Resistor);
        var snapshot = session.Live.Advance(0.05);
        Canvas.Assembly.Paint(read: false);
        if (session.Warnings.Count != 0 || resistor is null || Math.Abs((resistor.Value ?? 0) - 560) > 1 || !resistor.DefinitionId.StartsWith("Resistencia_", StringComparison.Ordinal) || Canvas.Assembly.BandedPieces != 1
            || snapshot.Leds[led].State == LedState.Off || WarningsTab.Content as string != "Avisos")
        {
            throw new InvalidDataException($"Autoprueba: tras arreglar quedan {session.Warnings.Count} avisos, resistencia {resistor?.Reference ?? "ninguna"} ({resistor?.DefinitionId}) de {resistor?.Value?.ToString("0") ?? "—"} Ω, {Canvas.Assembly.BandedPieces} piezas con bandas teñidas, LED {snapshot.Leds[led].State} (se esperaban 0, una Resistencia_* de ≈560 Ω con sus bandas y el LED encendido).");
        }

        ShowInspectorTab();
        return $"avisos: «{text.Title}» con qué/por qué/cómo, arreglado con {resistor.Reference} en serie ({snapshot.Current(led) * 1000:0.0} mA, LED {snapshot.Leds[led].State}); captura {w}x{h}\n";
    }

    /// <summary>
    /// C3: el ciclo de la simulación por las acciones (F5 → Mayús+F5 → F6 → Ctrl+F5) con la barra de estado al día; paso,
    /// velocidad y sonido de Preferencias aplicados al vivo; después un montaje con el LED directo a 12 V (se quema, con
    /// humo y aviso con cifras), una 330 Ω al rojo por potencia y el zumbador con corriente marcado; captura
    /// <c>autoprueba-humo.png</c> y deja el montaje vacío para las guías.
    /// </summary>
    private async Task<string> SelfTestLiveAsync(string dist)
    {
        var session = Session!;
        Invoke("view.assembly");

        // El ciclo por las mismas acciones que la barra de título y el teclado (diseno.md §3.7).
        Invoke("sim.toggle");
        bool started = session.Live.Running;
        await Task.Delay(250); // El hilo avanza y Painted actualiza la barra de estado.
        double t1 = session.Live.Snapshot?.Time ?? 0;
        string running = SimulationText.Text;
        Invoke("sim.pause");
        bool paused = !session.Live.Running && SimulationText.Text.StartsWith('■');
        Invoke("sim.step");
        double t2 = session.Live.Snapshot?.Time ?? 0;
        Invoke("sim.toggle");
        bool resumed = session.Live.Running;
        Invoke("sim.toggle");
        Invoke("sim.reset");
        bool stopped = !session.Live.Running && session.Live.Snapshot is null && SimulationText.Text.Length == 0;
        if (!started || !(t1 > 0) || !paused || !(t2 > t1) || !resumed || !stopped || !running.Contains("Simulando", StringComparison.Ordinal) || !running.Contains('×'))
        {
            throw new InvalidDataException($"Autoprueba: el ciclo dio «{running}» en la barra, t {t1:0.000} → paso {t2:0.000}, pausa {paused}, reanudar {resumed}, reiniciar {stopped}.");
        }

        // En Esquema, + y − acercan y alejan y Ctrl+0 vuelve al 100 %.
        Invoke("view.schematic");
        float zoom = Canvas.Schematic.Zoom;
        Invoke("view.zoomIn");
        float zoomedIn = Canvas.Schematic.Zoom;
        Invoke("view.zoomOut");
        Invoke("view.zoomOut");
        float zoomedOut = Canvas.Schematic.Zoom;
        Invoke("view.zoom100");
        if (!(zoomedIn > zoom) || !(zoomedOut < zoom) || Math.Abs(Canvas.Schematic.Zoom - SchematicFit.DefaultZoom) > 0.01f)
        {
            throw new InvalidDataException($"Autoprueba: el zoom del esquema por teclado dio {zoom:0.0} → + {zoomedIn:0.0} → − − {zoomedOut:0.0} → Ctrl+0 {Canvas.Schematic.Zoom:0.0} (se esperaba subir, bajar y volver a {SchematicFit.DefaultZoom:0}).");
        }

        // En Esquema el 3D no pinta: el tiempo de la barra de estado avanza con el temporizador propio.
        Invoke("sim.toggle");
        await Task.Delay(300);
        string schematicFirst = SimulationText.Text;
        await Task.Delay(400);
        string schematicLater = SimulationText.Text;
        Invoke("sim.pause");
        Invoke("sim.reset");
        Invoke("view.assembly");
        if (schematicFirst == schematicLater || !schematicLater.Contains("Simulando", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Autoprueba: en Esquema el tiempo de la simulación no avanza en la barra de estado («{schematicFirst}» → «{schematicLater}»).");
        }

        // Preferencias › Simulación llega a la simulación viva; el menú Velocidad y Sonido escribe los ajustes.
        _settings.Current.SimulationStepMicros = 250;
        _settings.Current.SimulationSpeed = 0.1;
        ApplySimulationSettings();
        bool applied = Math.Abs(session.Live.Step - 250e-6) < 1e-9 && Math.Abs(session.Live.Speed - 0.1) < 1e-9;
        _settings.Current.SimulationStepMicros = 100;
        _settings.Current.SimulationSpeed = 1;
        ApplySimulationSettings();
        Invoke("sim.speedSlow");
        bool slowSpeed = Math.Abs(session.Live.Speed - 0.1) < 1e-9 && _settings.Current.SimulationSpeed == 0.1;
        Invoke("sim.speedReal");
        Invoke("sim.sound");
        bool soundOn = _settings.Current.Sound;
        Invoke("sim.sound");
        if (!applied || !slowSpeed || !soundOn || _settings.Current.Sound || session.Live.Speed != 1)
        {
            throw new InvalidDataException($"Autoprueba: ajustes al vivo dejaron paso {session.Live.Step}, velocidad {session.Live.Speed}, sonido {_settings.Current.Sound} (se esperaban 0,0001 s, 1 y desactivado).");
        }

        // El LED directo a 12 V se quema; la 330 Ω a los rieles se pone al rojo (0,44 W > 0,25 W); el zumbador suena tras su 330 Ω en serie (4,3 V < 5,5 V).
        session.Clear();
        var views = session.Views;
        string supply = views.AddComponent("Fuente_12V_5A");
        string led = views.AddComponent("LED_5mm_Rojo", anchor3D: new Hole("c", 20));
        string hot = views.AddComponent("Resistencia_330", anchor3D: new Hole("c", 30));
        views.AddComponent("Resistencia_330", anchor3D: new Hole("c", 40));
        string buzzer = views.AddComponent("Buzzer_12mm", anchor3D: new Hole("c", 50));
        views.Connect3D(Terminal.Of(new PinRef(supply, "+V1")), Terminal.Of(new Hole("top+", 5)), "rojo");
        views.Connect3D(Terminal.Of(new PinRef(supply, "-V1")), Terminal.Of(new Hole("top-", 5)), "negro");
        views.Connect3D(Terminal.Of(new Hole("top+", 8)), Terminal.Of(new Hole("a", 20)), "rojo");
        views.Connect3D(Terminal.Of(new Hole("a", 21)), Terminal.Of(new Hole("top-", 8)), "negro");
        views.Connect3D(Terminal.Of(new Hole("top+", 10)), Terminal.Of(new Hole("a", 30)), "rojo");
        views.Connect3D(Terminal.Of(new Hole("e", 34)), Terminal.Of(new Hole("top-", 10)), "negro");
        views.Connect3D(Terminal.Of(new Hole("top+", 12)), Terminal.Of(new Hole("a", 40)), "rojo");
        views.Connect3D(Terminal.Of(new Hole("e", 44)), Terminal.Of(new Hole("a", 50)), "amarillo");
        views.Connect3D(Terminal.Of(new Hole("a", 47)), Terminal.Of(new Hole("top-", 12)), "negro");
        session.ViewsChanged();
        session.Analysis.Wait();

        var snapshot = session.Live.Advance(0.05);
        bool burn = snapshot.Burns.ContainsKey(led) && snapshot.Leds[led].State == LedState.Burnt;
        bool heat = snapshot.Overheated.Contains(hot);
        var buzzing = SimulationSoundModel.Buzzing(snapshot, views.Circuit, views.Catalog);
        if (!burn || !heat || buzzing.Count != 1 || buzzing[0] != buzzer)
        {
            throw new InvalidDataException($"Autoprueba: instantánea con LED {snapshot.Leds.GetValueOrDefault(led).State}, quemados {string.Join(',', snapshot.Burns.Keys)}, calientes {string.Join(',', snapshot.Overheated)}, zumbadores {string.Join(',', buzzing)}.");
        }

        // El cuadro dibuja humo, calor y el altavoz; el aviso con cifras llega por el InfoBar al refrescar.
        _ = Canvas.Assembly.Paint(false);
        if (Canvas.Assembly.SmokePuffs != 1 || Canvas.Assembly.HeatTinted != 1 || Canvas.Assembly.BuzzerMarks != 1)
        {
            throw new InvalidDataException($"Autoprueba: el cuadro pintó {Canvas.Assembly.SmokePuffs} nubes, {Canvas.Assembly.HeatTinted} piezas al rojo y {Canvas.Assembly.BuzzerMarks} altavoces (se esperaban 1, 1 y 1).");
        }

        Refresh();
        bool noticeShown = Notification.IsOpen && Notification.Title == "LED quemado" && Notification.Message.Contains("más de 1 A con un máximo de 20,00 mA; le falta la resistencia en serie", StringComparison.Ordinal);
        string noticeText = Notification.Message;
        Canvas.Assembly.Camera.Target = session.Board.Position(new Hole("c", 32)).ToNumerics();
        Canvas.Assembly.Camera.Distance = 0.1f;
        Canvas.Assembly.Invalidate();
        await Task.Delay(300);
        byte[] pixels = CaptureWindow(out int w, out int h);
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-humo.png"), await PngImage.EncodeAsync(pixels, w, h));
        if (!noticeShown)
        {
            throw new InvalidDataException($"Autoprueba: el InfoBar dice «{Notification.Title}» / «{Notification.Message}» (se esperaba «LED quemado» con las cifras).");
        }

        CloseNotification();
        session.Clear();
        Refresh();
        return $"simulacion: F5 simula ({running.TrimStart('●').Trim()}), Mayús+F5 pausa en {t1:0.00} s, F6 da un paso a {t2:0.00} s y Ctrl+F5 reinicia; en Esquema el tiempo sigue ({schematicFirst.TrimStart('●').Trim()} → {schematicLater.TrimStart('●').Trim()}) y +/−/Ctrl+0 mueven el zoom; paso y velocidad de Preferencias al vivo; LED quemado con humo, aviso «{noticeText[..Math.Min(80, noticeText.Length)]}…», 330 Ω al rojo y altavoz sobre el zumbador; captura {w}x{h}\n";
    }

    /// <summary>
    /// C2, al final y sobre un montaje vacío por guía: cada una de las instaladas se termina haciendo solo lo que el panel
    /// ofrece («Colocar», cablear lo que el paso pide con su color, «Siguiente»), y el validador señala los 5 fallos de una
    /// guía sembrada con su línea (Guía › Validar guía…).
    /// </summary>
    private string SelfTestGuides()
    {
        var session = Session!;
        var installed = Views.Catalog.Logic.GuideIndex.Installed(EditorServices.GuidesDirectory);
        var titles = new List<string>();
        foreach (var entry in installed)
        {
            session.Clear();
            var guide = GuideJson.ReadFile(entry.Path);
            int reached = GuideReplay.Run(session, guide);
            var progress = session.GuideProgress;
            if (progress is null || !progress.Complete || reached != guide.Steps.Count - 1 || progress.Extra.Count != 0)
            {
                throw new InvalidDataException($"Autoprueba: «{guide.Title}» llegó al paso {reached + 1} de {guide.Steps.Count} siguiendo solo el panel (completa {progress?.Complete}, falta {string.Join("; ", progress?.Missing ?? [])}, sobra {string.Join("; ", progress?.Extra ?? [])}).");
            }

            titles.Add($"{guide.Title} ({guide.Steps.Count} pasos)");
        }

        var errors = GuideValidator.Validate(SeededBrokenGuide, session.Views.Catalog, session.Board);
        if (errors.Count != 5 || errors.Any(e => e.Line <= 0))
        {
            throw new InvalidDataException($"Autoprueba: el validador dio {errors.Count} fallos sobre la guía sembrada ({string.Join(" | ", errors)}): se esperaban 5 con línea.");
        }

        return $"guias: {installed.Count} instaladas terminadas siguiendo solo el panel ({string.Join(" · ", titles)}); validador: 5 fallos con línea\n";
    }

    // Guía rota a propósito contra el catálogo real: un componente que no existe, un hueco fuera de la 830, una referencia sin colocar, un pin inventado y un color fuera de la paleta.
    private const string SeededBrokenGuide = """
        {
          "title": "Rota a propósito",
          "steps": [
            { "kind": "Place", "text": "LED que no existe.", "reference": "D1", "definitionId": "led_inventado" },
            { "kind": "Place", "text": "Resistencia fuera.", "reference": "R1", "definitionId": "Resistencia_330", "suggestedHole": "c99" },
            { "kind": "Place", "text": "Fuente.", "reference": "V1", "definitionId": "Fuente_12V_5A" },
            { "kind": "Connect", "text": "Sin colocar.", "from": "R9.1", "to": "V1.+V1" },
            { "kind": "Connect", "text": "Pin inventado.", "from": "R1.2", "to": "V1.X" },
            { "kind": "Connect", "text": "Color raro.", "from": "R1.1", "to": "V1.-V1", "color": "fucsia" },
            { "kind": "Check", "text": "Fin." }
          ]
        }
        """;

    /// <summary>La ventana tal como la compone Windows (PrintWindow con el SwapChainPanel incluido): no depende de qué haya encima.</summary>
    private byte[] CaptureWindow(out int width, out int height)
    {
        var shot = Rodaje.App.Shell.WindowCapture.Client(_hwnd) ?? throw new InvalidOperationException("Autoprueba: Windows no dio la imagen de la ventana.");
        (width, height) = (shot.Width, shot.Height);
        for (int i = 3; i < shot.Bgra.Length; i += 4) shot.Bgra[i] = 255;
        return shot.Bgra;
    }

private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (DependencyObject grandchild in Descendants(child))
            {
                yield return grandchild;
            }
        }
    }

    private static void CheckAlpha(byte[] bgra, int width, int height, string what)
    {
        int opaque = 0;
        for (int i = 3; i < bgra.Length; i += 4)
        {
            if (bgra[i] == 255) opaque++;
        }

        foreach (int corner in new[] { 0, width - 1, (height - 1) * width, height * width - 1 })
        {
            if (bgra[corner * 4 + 3] != 0)
            {
                throw new InvalidDataException($"Autoprueba: {what} tiene alfa {bgra[corner * 4 + 3]} en una esquina (se esperaba 0).");
            }
        }

        if (opaque == 0)
        {
            throw new InvalidDataException($"Autoprueba: {what} no tiene ningún píxel opaco.");
        }
    }

    private static void FailSelfTest(Exception ex)
    {
        App.WriteError(ex.ToString());
        Environment.Exit(1);
    }

    /// <summary>
    /// --medir (tarea 0.2 de diseno.md): fuente, pulsador y 9 ramas de resistencia + LED (20 piezas, 30 cables) en la Protoboard_830;
    /// mide el coste por edición, el de alternar el pulsador (hoy reconstruye el simulador), los fps orbitando 5 s sin esperar al vsync
    /// (con y sin la animación de corriente) y la carga de las 131 mallas; escribe dist\medir.txt y sale.
    /// </summary>
    private void Measure(string firstFrame)
    {
        try
        {
            var session = Session ?? throw new InvalidDataException("No hay catálogo para medir.");
            Assembly3DView view = Canvas.Assembly;
            var views = session.Views;
            var board = session.Board;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            string supply = views.AddComponent("Fuente_12V_5A");
            // El pulsador cruza el canal girado 90° desde e32: contactos 1/3 en la columna 32 y 2/4 en la 30, columnas sin patas de las ramas.
            string button = views.AddComponent("Pulsador_6x6", anchor3D: new Hole("e", 32), rotation3D: 90);
            views.Connect3D(Terminal.Of(new PinRef(supply, "+V1")), Terminal.Of(new PinRef(button, "1")), "rojo");
            views.Connect3D(Terminal.Of(new PinRef(button, "2")), Terminal.Of(board.NearestRailHole("top+", 32)), "rojo");
            views.Connect3D(Terminal.Of(new PinRef(supply, "-V1")), Terminal.Of(board.NearestRailHole("top-", 3)), "negro");
            for (int k = 0; k < 9; k++)
            {
                int b = 7 * k + 1;
                views.AddComponent("Resistencia_1k", anchor3D: new Hole("c", b));
                views.AddComponent("LED_5mm_Rojo", anchor3D: new Hole("c", b + 5));
                views.Connect3D(Terminal.Of(board.NearestRailHole("top+", b)), Terminal.Of(new Hole("a", b)), "rojo");
                views.Connect3D(Terminal.Of(new Hole("e", b + 4)), Terminal.Of(new Hole("e", b + 5)), "amarillo");
                views.Connect3D(Terminal.Of(new Hole("a", b + 6)), Terminal.Of(board.NearestRailHole("top-", b + 6)), "negro");
            }

            session.ViewsChanged();
            int edits = views.Circuit.Components.Count + views.Layout.Wires.Count;
            double editMs = clock.Elapsed.TotalMilliseconds / edits;
            if (views.Circuit.Components.Count != 20 || views.Layout.Wires.Count != 30)
            {
                throw new InvalidDataException($"Medir: {views.Circuit.Components.Count} componentes y {views.Layout.Wires.Count} cables (se esperaban 20 y 30).");
            }

            const int toggles = 50;
            static int LedsOn(SimulationSnapshot s) => s.Leds.Count(l => l.Value.State == LedState.On);
            // Alternar el pulsador por el camino de la app: SetClosed (JSON de deshacer) → avisos → Live.Set → el siguiente paso rearma el MNA.
            bool closed = false;
            int onClosed = -1, onOpen = -1;
            clock.Restart();
            for (int i = 0; i < toggles; i++)
            {
                closed = !closed;
                views.SetClosed(button, closed);
                session.ViewsChanged();
                int on = LedsOn(session.Live.Advance(LiveSimulation.StepSeconds));
                if (closed) onClosed = on; else onOpen = on;
            }

            double toggleMs = clock.Elapsed.TotalMilliseconds / toggles;
            if (onClosed != 9 || onOpen != 0)
            {
                throw new InvalidDataException($"Medir: con el pulsador cerrado lucen {onClosed} LED y abierto {onOpen} (se esperaban 9 y 0).");
            }

            // Solo el rearmado del simulador (Live.Set + primer paso) y, para comparar, un paso con el simulador ya armado.
            clock.Restart();
            for (int i = 0; i < toggles; i++)
            {
                session.Live.Set(views.Circuit);
                session.Live.Advance(LiveSimulation.StepSeconds);
            }

            double rebuildMs = clock.Elapsed.TotalMilliseconds / toggles;
            clock.Restart();
            for (int i = 0; i < toggles; i++)
            {
                session.Live.Advance(LiveSimulation.StepSeconds);
            }

            double stepMs = clock.Elapsed.TotalMilliseconds / toggles;

            view.Camera.Frame(session.SceneBounds());
            var (fps, paintMs) = OrbitFor(5);
            view.AnimateFlow = true;
            var (fpsFlow, paintFlowMs) = OrbitFor(5);
            view.AnimateFlow = false;

            // A1: antes de leer todas las mallas: tras PreloadMeshes el mismo bucle de orbitar da 0,2 ms por cuadro en vez de 8 (medido; no se sabe por qué) y no mediría lo que pinta la escena.
            string animation = MeasureAnimation(session, view);
            // Lo que B2 necesita en frío: leer los 131 GLB y subirlos a la GPU.
            int sceneTriangles = view.Triangles;
            clock.Restart();
            view.PreloadMeshes();
            double meshesMs = clock.Elapsed.TotalMilliseconds;
            string report = $"gpu: {view.AdapterName}\nlienzo: {view.SurfaceWidth}x{view.SurfaceHeight}\n" +
                $"primer_cuadro_ms: {firstFrame}\n" +
                $"escena: {views.Circuit.Components.Count} componentes, {views.Layout.Wires.Count} cables, {sceneTriangles} triangulos\n" +
                $"edicion_ms: {editMs:0.00} (media de {edits} ediciones 3D)\n" +
                $"pulsador_ms: {toggleMs:0.00} (alternar por el camino de la app, media de {toggles})\n" +
                $"rearmar_mna_ms: {rebuildMs:0.00} (Live.Set + primer paso)\npaso_ms: {stepMs:0.000} (paso de {LiveSimulation.StepSeconds * 1000} ms simulados)\n" +
                $"fps: {fps:0} (5 s orbitando sin vsync; pintar {paintMs:0.00} ms por cuadro)\n" +
                $"fps_animacion: {fpsFlow:0} (igual, con la animación de corriente; pintar {paintFlowMs:0.00} ms)\n" +
                $"mallas_ms: {meshesMs:0} ({views.Catalog.Components.Count} GLB leídos y subidos, {view.Triangles} triangulos en total)\n" + animation +
                Program.Metrics.Report();
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "..", "medir.txt"), report);
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            FailSelfTest(ex);
        }
    }

    /// <summary>Orbita y presenta sin esperar al vsync durante los segundos dados; devuelve cuadros por segundo y ms de pintado por cuadro.</summary>
    private (double Fps, double PaintMs) OrbitFor(double seconds)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        int frames = 0;
        double painting = 0;
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            Canvas.Assembly.Camera.Orbit(0.01f, 0);
            long t = System.Diagnostics.Stopwatch.GetTimestamp();
            Canvas.Assembly.Paint(read: false);
            painting += System.Diagnostics.Stopwatch.GetElapsedTime(t).TotalMilliseconds;
            Canvas.Assembly.Present(0);
            frames++;
        }

        return (frames / clock.Elapsed.TotalSeconds, painting / frames);
    }
}
