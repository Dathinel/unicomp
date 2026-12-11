// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Rodaje.App.Tests.Support;
using Unicomp.App.Services.Capture;
using Unicomp.App.Tests.Theme;
using Unicomp.Core.Catalog;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;

namespace Unicomp.App.Tests.Capture;

/// <summary><c>--capturar</c> sin WinUI: argumentos, encuadre de las cámaras y lo que se abre, se mide y se resume.</summary>
public sealed class CaptureTests
{
    private const string Resistor = """{ "kind": "Place", "text": "resistencia", "reference": "R1", "definitionId": "Resistencia_1k", "suggestedHole": "c10" }""";
    private const string Led = """{ "kind": "Place", "text": "led", "reference": "D1", "definitionId": "LED_5mm_Rojo", "suggestedHole": "c20" }""";
    private const string Supply = """{ "kind": "Place", "text": "fuente", "reference": "V1", "definitionId": "Fuente_12V_5A" }""";

    private static readonly string Root = NoLooseColorsTest.RepositoryRoot();

    private static EditorSession NewSession() =>
        new(CatalogJson.ReadFile(Path.Combine(Root, "tests", "Unicomp.Core.Tests", "Datos", "catalogo.json")));

    private static string GuidePath(string name) => Path.Combine(Root, "guias", name);

    private static string Wire(string from, string to) => $$"""{ "kind": "Connect", "text": "cable", "from": "{{from}}", "to": "{{to}}" }""";

    private static string WriteGuide(TempDirectory dir, params string[] steps)
    {
        string file = dir.File("guia.json");
        File.WriteAllText(file, $$"""{ "version": 1, "title": "Prueba", "steps": [ {{string.Join(", ", steps)}} ] }""");
        return file;
    }

    [Fact]
    public void Parse_without_the_flag_asks_for_nothing()
    {
        Assert.Null(CaptureOptions.Parse(["--autoprueba"], out string? error));
        Assert.Null(error);
    }

    [Fact]
    public void Parse_reads_the_paths_and_every_option()
    {
        var options = CaptureOptions.Parse(["--CAPTURAR", "guia.json", "salida", "--vista", "120,45.5", "--acercar", "U1", "--simular", "0,25"], out string? error);
        Assert.Null(error);
        Assert.NotNull(options);
        Assert.Equal(Path.GetFullPath("guia.json"), options.Input);
        Assert.Equal(Path.GetFullPath("salida"), options.Output);
        Assert.True(options.IsGuide);
        Assert.Equal((120f, 45.5f, "U1", 0.25), (options.Azimuth, options.Elevation, options.ZoomTo, options.Seconds));

        var plain = CaptureOptions.Parse(["--capturar", "montaje.unicomp", "salida"], out error);
        Assert.Null(error);
        Assert.Equal((false, null, null, null, 0.5), (plain!.IsGuide, plain.Azimuth, plain.Elevation, plain.ZoomTo, plain.Seconds));

        // --visible es de Program, no de la captura: no sobra.
        Assert.NotNull(CaptureOptions.Parse(["--visible", "--capturar", "montaje.unicomp", "salida"], out error));
        Assert.Null(error);
    }

    [Theory]
    [InlineData("10,120", 10f, 89f, "0", 0)]
    [InlineData("-370,-120", -370f, -89f, "60", 60)]
    public void Parse_clamps_the_elevation_and_takes_the_limits_of_the_simulated_time(string view, float azimuth, float elevation, string seconds, double simulated)
    {
        var options = CaptureOptions.Parse(["--capturar", "guia.json", "salida", "--vista", view, "--simular", seconds], out string? error);
        Assert.Null(error);
        Assert.Equal((azimuth, elevation, simulated), (options!.Azimuth, options.Elevation, options.Seconds));
    }

    [Theory]
    [InlineData(false, "--capturar", "montaje.unicomp")]
    [InlineData(false, "--capturar,montaje.unicomp,salida")]
    [InlineData(false, "--capturar", "montaje.unicomp", "--vista", "1,2")]
    [InlineData(false, "--capturar", "notas.txt", "salida")]
    [InlineData(false, "--capturar", "D:\\mi", "montaje.unicomp")]
    [InlineData(true, "--capturar", "guia.json", "salida", "--vista", "120")]
    [InlineData(true, "--capturar", "guia.json", "salida", "--vista", "a,b")]
    [InlineData(true, "--capturar", "guia.json", "salida", "--simular", "-1")]
    [InlineData(true, "--capturar", "guia.json", "salida", "--simular", "1000")]
    [InlineData(true, "--capturar", "guia.json", "salida", "--acercar")]
    [InlineData(false, "--capturar", "montaje.unicomp", "D:\\Programas", "de", "uso", "libre\\salida")]
    [InlineData(false, "--capturar", "D:\\Programas", "de", "uso", "libre\\montaje.unicomp", "salida")]
    [InlineData(false, "--capturar", "montaje.unicomp", "salida", "--simula", "5")]
    [InlineData(false, "--capturar", "montaje.unicomp", "salida", "--simular,5")]
    [InlineData(false, "--capturar", "montaje.unicomp", "salida", "--vista", "1,2", "--vista", "3,4")]
    [InlineData(false, "--capturar", "montaje.unicomp", "salida", "--autoprueba")]
    [InlineData(false, "--capturar", "", "salida")]
    [InlineData(false, "--capturar", "montaje.unicomp", " ")]
    public void Parse_says_what_is_wrong_and_keeps_the_folder_when_it_is_known(bool folderKnown, params string[] args)
    {
        var options = CaptureOptions.Parse(args, out string? error);
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.Equal(folderKnown, options is not null);
    }

    [Theory]
    [InlineData(null, null, false)]
    [InlineData(200f, 10f, false)]
    [InlineData(-45f, 80f, false)]
    [InlineData(null, null, true)]
    public void Cameras_fill_the_image_with_the_box_without_cutting_it(float? azimuth, float? elevation, bool top)
    {
        var box = new Aabb(new Core.Geometry.Vector3(-0.08f, -0.01f, -0.03f), new Core.Geometry.Vector3(0.09f, 0.04f, 0.03f));
        foreach (float aspect in new[] { 16f / 9, 1f, 0.5f })
        {
            var camera = top ? CaptureCamera.Top(box, aspect) : CaptureCamera.Perspective(box, aspect, azimuth, elevation);
            Assert.Equal(top, camera.Orthographic);
            var projection = camera.View * camera.Projection(aspect);
            float reach = 0;
            for (int i = 0; i < 8; i++)
            {
                var corner = new Vector4((i & 1) == 0 ? box.Min.X : box.Max.X, (i & 2) == 0 ? box.Min.Y : box.Max.Y, (i & 4) == 0 ? box.Min.Z : box.Max.Z, 1);
                var clip = Vector4.Transform(corner, projection);
                Assert.True(clip.W > 0 && clip.Z > 0, $"La esquina {i} queda detrás del plano cercano.");
                reach = MathF.Max(reach, MathF.Max(MathF.Abs(clip.X / clip.W), MathF.Abs(clip.Y / clip.W)));
            }

            Assert.InRange(reach, CaptureCamera.Fill - 0.01f, CaptureCamera.Fill + 0.01f);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cameras_centre_what_the_boxes_project_so_a_tall_antenna_does_not_leave_the_board_small(bool top)
    {
        Aabb[] boxes = [
            new(new Core.Geometry.Vector3(0, -0.01f, 0), new Core.Geometry.Vector3(0.165f, 0, 0.055f)),
            new(new Core.Geometry.Vector3(-0.1f, -0.01f, -0.06f), new Core.Geometry.Vector3(-0.09f, 0.1f, -0.05f)),
        ];
        const float aspect = 16f / 9;
        var camera = top ? CaptureCamera.Top(boxes, aspect) : CaptureCamera.Perspective(boxes, aspect);
        var projection = camera.View * camera.Projection(aspect);
        var ndc = boxes.SelectMany(b => Enumerable.Range(0, 8).Select(i => new Vector4((i & 1) == 0 ? b.Min.X : b.Max.X, (i & 2) == 0 ? b.Min.Y : b.Max.Y, (i & 4) == 0 ? b.Min.Z : b.Max.Z, 1)))
            .Select(c => Vector4.Transform(c, projection)).Select(c => new Vector2(c.X / c.W, c.Y / c.W)).ToList();
        var (min, max) = (ndc.Aggregate(Vector2.Min), ndc.Aggregate(Vector2.Max));
        Assert.InRange((min.X + max.X) / 2, -0.02f, 0.02f);
        Assert.InRange((min.Y + max.Y) / 2, -0.02f, 0.02f);
        Assert.InRange(MathF.Max(MathF.Max(-min.X, max.X), MathF.Max(-min.Y, max.Y)), CaptureCamera.Fill - 0.01f, CaptureCamera.Fill + 0.01f);
    }

    [Fact]
    public void A_guide_is_replayed_whole_and_measured_net_by_net()
    {
        var session = NewSession();
        var options = new CaptureOptions(GuidePath("led-basico.json"), "salida");
        Assert.Null(CaptureRun.Open(session, options));
        Assert.Null(session.Selected);
        var snapshot = session.Live.Advance(options.Seconds);
        var views = session.Views;

        string[] measures = CaptureRun.Measurements(views.Circuit, views.Catalog, snapshot).Split('\n');
        string supply = Assert.Single(measures, l => l.StartsWith("red ", StringComparison.Ordinal) && l.Contains(".+V1", StringComparison.Ordinal));
        Assert.Contains("12,00 V", supply, StringComparison.Ordinal);
        Assert.Equal(2, supply.Split('|')[1].Split(',').Length);
        Assert.StartsWith("red 0: 0,00 V", Assert.Single(measures, l => l.Contains(".-V1", StringComparison.Ordinal)), StringComparison.Ordinal);
        string led = Assert.Single(measures, l => l.Contains("(LED_5mm_Rojo)", StringComparison.Ordinal));
        Assert.Contains("mA", led, StringComparison.Ordinal);
        Assert.EndsWith("LED encendido", led, StringComparison.Ordinal);
        // Sueltos solo quedan los bornes de la fuente que la guía no usa (-V2 va unido por dentro a -V1).
        int loose = Array.IndexOf(measures, "# Pines sin conectar: 4");
        Assert.True(loose > 0, string.Join(Environment.NewLine, measures));
        Assert.Equal("V1.+V2, V1.L, V1.N, V1.PE", measures[loose + 1]);

        Assert.Equal("sin avisos\n", CaptureRun.Warnings(session.Warnings));
        string summary = CaptureRun.Summary(session, options, snapshot, null, null, 12);
        Assert.StartsWith("resultado: correcto\n", summary, StringComparison.Ordinal);
        Assert.Contains("\npiezas: 3 (", summary, StringComparison.Ordinal);
        Assert.Contains("\nerrores_al_abrir: ninguno\n", summary, StringComparison.Ordinal);
        Assert.Contains("\nguia: «LED básico», paso 7 de 7, completa sí\n", summary, StringComparison.Ordinal);
        Assert.Contains("\nredes: 3 que unen dos o más piezas; 4 pines sin conectar\n", summary, StringComparison.Ordinal);
        Assert.Contains("\navisos: 0 (0 errores)\n", summary, StringComparison.Ordinal);
        Assert.DoesNotContain("\nacercar:", summary, StringComparison.Ordinal);
        Assert.StartsWith("resultado: con problemas\n", CaptureRun.Summary(session, options, snapshot, "se quitó 1 pieza", null, 12), StringComparison.Ordinal);

        // Sin converger las cifras no valen (matriz singular: todo a cero): no es una captura correcta.
        var diverged = snapshot with { Converged = false };
        Assert.StartsWith("resultado: con problemas\n", CaptureRun.Summary(session, options, diverged, null, null, 12), StringComparison.Ordinal);
        Assert.Equal((true, false, false, false), (CaptureRun.Clean(snapshot, null, null), CaptureRun.Clean(diverged, null, null), CaptureRun.Clean(snapshot, "x", null), CaptureRun.Clean(snapshot, null, "x")));

        var zoomed = options with { ZoomTo = "D1" };
        Assert.Contains("\nacercar: D1\n", CaptureRun.Summary(session, zoomed, snapshot, null, null, 12), StringComparison.Ordinal);
        string lost = CaptureRun.Summary(session, zoomed, snapshot, null, "«D1» no está en el montaje: se capturó entero.", 12);
        Assert.StartsWith("resultado: con problemas\n", lost, StringComparison.Ordinal);
        Assert.Contains("\nacercar: «D1» no está en el montaje: se capturó entero.\n", lost, StringComparison.Ordinal);
    }

    [Fact]
    public void Pins_that_reach_no_other_piece_count_as_unconnected()
    {
        using var dir = new TempDirectory();
        var session = NewSession();
        const string button = """{ "kind": "Place", "text": "pulsador", "reference": "S1", "definitionId": "Pulsador_6x6" }""";
        var options = new CaptureOptions(WriteGuide(dir, Resistor, Led, Supply, button, Wire("V1.+V1", "R1.1"), Wire("R1.2", "D1.A")), dir.Path);
        Assert.Null(CaptureRun.Open(session, options));
        var snapshot = session.Live.Advance(options.Seconds);
        var views = session.Views;

        // Falta el cable de vuelta: la masa de la fuente y el cátodo quedan al aire, y las patas del pulsador solo se unen entre sí
        // por dentro (1 con 3, 2 con 4). Con los cinco bornes sin usar de la fuente son once.
        string[] measures = CaptureRun.Measurements(views.Circuit, views.Catalog, snapshot).Split('\n');
        int at = Array.IndexOf(measures, "# Pines sin conectar: 11");
        Assert.True(at > 0, string.Join('\n', measures));
        Assert.Equal(["D1.K", "S1.1", "S1.2", "S1.3", "S1.4", "V1.+V2", "V1.-V1", "V1.-V2", "V1.L", "V1.N", "V1.PE"], measures[at + 1].Split(", ").Order(StringComparer.Ordinal));
        Assert.Equal(["red 0: 0,00 V | V1.-V1, V1.-V2 (sin conectar)", "red", "red"], measures.Where(l => l.StartsWith("red ", StringComparison.Ordinal)).Select(l => l.StartsWith("red 0:", StringComparison.Ordinal) ? l : "red"));
        Assert.Contains("\nredes: 2 que unen dos o más piezas; 11 pines sin conectar\n", CaptureRun.Summary(session, options, snapshot, null, null, 12), StringComparison.Ordinal);
    }

    [Fact]
    public void A_led_without_its_resistor_is_reported_in_the_warnings_and_in_its_line()
    {
        using var dir = new TempDirectory();
        var session = NewSession();
        var options = new CaptureOptions(WriteGuide(dir, Led, Supply, Wire("V1.+V1", "D1.A"), Wire("D1.K", "V1.-V1")), dir.Path);
        Assert.Null(CaptureRun.Open(session, options));
        var snapshot = session.Live.Advance(options.Seconds);
        var views = session.Views;

        string[] warnings = CaptureRun.Warnings(session.Warnings).Split('\n');
        Assert.Contains(warnings, l => l.StartsWith("error LED_SIN_RESISTENCIA D1", StringComparison.Ordinal) && l.Contains(": ", StringComparison.Ordinal));
        string led = Assert.Single(CaptureRun.Measurements(views.Circuit, views.Catalog, snapshot).Split('\n'), l => l.StartsWith("D1 (LED_5mm_Rojo): ", StringComparison.Ordinal));
        Assert.Contains("LED quemado", led, StringComparison.Ordinal);
        string summary = CaptureRun.Summary(session, options, snapshot, null, null, 12);
        Assert.Matches(@"\navisos: [1-9]\d* \([1-9]\d* errores\)\n", summary);
        Assert.Contains("\npiezas_sin_sitio: ninguna\n", summary, StringComparison.Ordinal);
    }

    [Fact]
    public void A_guide_that_cannot_be_finished_says_where_it_stopped()
    {
        using var dir = new TempDirectory();
        const string check = """{ "kind": "Check", "text": "sin avisos" }""";
        string? problem = CaptureRun.Open(NewSession(), new CaptureOptions(WriteGuide(dir, Led, Supply, Wire("V1.+V1", "D1.A"), Wire("D1.K", "V1.-V1"), check, Resistor), dir.Path));
        Assert.StartsWith("La guía «Prueba» se quedó en el paso 5 de 6 (falta: ", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_saved_assembly_opens_with_its_pieces_and_a_piece_can_be_framed()
    {
        using var dir = new TempDirectory();
        var original = NewSession();
        Assert.Null(CaptureRun.Open(original, new CaptureOptions(GuidePath("esp32-fc51.json"), dir.Path)));
        string file = dir.File("montaje.unicomp");
        using (var stream = File.Create(file))
        {
            original.Save(stream, null);
        }

        var session = NewSession();
        Assert.Null(CaptureRun.Open(session, new CaptureOptions(file, dir.Path)));
        Assert.Equal(original.Views.Circuit.Components.Select(c => c.Reference), session.Views.Circuit.Components.Select(c => c.Reference));
        Assert.Equal(original.Views.Layout.Wires.Count, session.Views.Layout.Wires.Count);

        string reference = session.Views.Circuit.Components[0].Reference;
        var piece = CaptureRun.BoundsOf(session, reference.ToLowerInvariant());
        var scene = session.SceneBounds();
        Assert.NotNull(piece);
        Assert.True(piece.Value.Max.X - piece.Value.Min.X < scene.Max.X - scene.Min.X);
        Assert.Null(CaptureRun.BoundsOf(session, "NO_ESTA"));

        // La caja es la de la pieza colocada más el margen a los lados, no hacia arriba.
        var instance = session.Instances().First(i => i.Reference == reference);
        var bare = session.Views.Catalog.Get(instance.DefinitionId).Bounds!.Value.Placed(instance.Position, instance.RotationDegrees);
        Assert.Equal(bare.Max.X - bare.Min.X + 2 * CaptureRun.ZoomMargin, piece.Value.Max.X - piece.Value.Min.X, 5);
        Assert.Equal(bare.Max.Z - bare.Min.Z + 2 * CaptureRun.ZoomMargin, piece.Value.Max.Z - piece.Value.Min.Z, 5);
        Assert.Equal(bare.Max.Y - bare.Min.Y, piece.Value.Max.Y - piece.Value.Min.Y, 5);

        // P0.5: con un catálogo que ya no trae una de las piezas, el montaje abre con ella desde su definición de respaldo.
        // (Quitar la pieza y avisar queda para montajes sin respaldo; lo prueban AuditRegresionTests y StudentSerializationTests.)
        var full = session.Views.Catalog;
        string missing = session.Views.Circuit.Components[^1].DefinitionId;
        var smaller = new EditorSession(full with { Components = [.. full.Components.Where(c => c.Id != missing)] });
        CaptureRun.Open(smaller, new CaptureOptions(file, dir.Path));
        Assert.Equal(session.Views.Circuit.Components.Select(c => c.Reference), smaller.Views.Circuit.Components.Select(c => c.Reference));
        Assert.NotNull(smaller.Views.Catalog.Find(missing));
    }

    [Fact]
    public void What_cannot_be_opened_throws_and_the_reason_reaches_the_summary()
    {
        using var dir = new TempDirectory();
        var missing = Assert.Throws<FileNotFoundException>(() => CaptureRun.Open(NewSession(), new CaptureOptions(dir.File("no-esta.unicomp"), dir.Path)));
        string broken = dir.File("rota.json");
        File.WriteAllText(broken, "{ esto no es una guía");
        var unreadable = Assert.ThrowsAny<System.Text.Json.JsonException>(() => CaptureRun.Open(NewSession(), new CaptureOptions(broken, dir.Path)));

        // Lo previsible deja su mensaje en una línea; solo lo inesperado lleva el tipo y la pila.
        Assert.Equal($"No existe {dir.File("no-esta.unicomp")}.", CaptureRun.Reason(missing));
        Assert.DoesNotContain("JsonException", CaptureRun.Reason(unreadable), StringComparison.Ordinal);
        Assert.DoesNotContain('\n', CaptureRun.Reason(unreadable));
        Assert.StartsWith("System.InvalidOperationException: algo raro", CaptureRun.Reason(new InvalidOperationException("algo raro")), StringComparison.Ordinal);

        string output = dir.File("salida nueva");
        CaptureRun.WriteFailure(output, "No existe el montaje.");
        Assert.Equal("resultado: error\nmotivo: No existe el montaje.\n", File.ReadAllText(Path.Combine(output, CaptureRun.SummaryFile)));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "version": 1, "theme": "grafito", "defaultView": "Montaje" }""")]
    [InlineData("""{ "version": 1, "title": "Vacía", "steps": [] }""")]
    public void A_json_without_steps_is_not_a_guide(string json)
    {
        using var dir = new TempDirectory();
        string file = dir.File("ajustes.json");
        File.WriteAllText(file, json);
        // Sin «steps» ya lo rechaza GuideJson; con la lista vacía lo leía como guía y la daba por terminada (o no, según una carrera).
        var ex = Assert.ThrowsAny<Exception>(() => CaptureRun.Open(NewSession(), new CaptureOptions(file, dir.Path)));
        Assert.True(ex is InvalidDataException or System.Text.Json.JsonException, ex.ToString());
    }

    [Fact]
    public void A_failure_leaves_nothing_from_the_previous_capture()
    {
        using var dir = new TempDirectory();
        foreach (string name in new[] { "perspectiva.png", "cenital.png", "esquema.svg", "avisos.txt", "medidas.txt", "resumen.txt", "notas.txt" })
        {
            File.WriteAllText(dir.File(name), "de la captura anterior");
        }

        CaptureRun.WriteFailure(dir.Path, "No existe el montaje.");
        Assert.Equal(["notas.txt", "resumen.txt"], Directory.GetFiles(dir.Path).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal("resultado: error\nmotivo: No existe el montaje.\n", File.ReadAllText(dir.File(CaptureRun.SummaryFile)));
    }
}
