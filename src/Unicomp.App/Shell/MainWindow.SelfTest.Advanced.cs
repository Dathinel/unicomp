using System.Diagnostics;
using System.Globalization;
using Unicomp.App.Services.Settings;
using Unicomp.App.Views.Canvas;
using Unicomp.Core.Cad;
using Unicomp.Core.Cad.Kernel;

namespace Unicomp.App.Shell;

/// <summary>
/// Autoprueba de las operaciones avanzadas, ronda C3 (diseno-cad.md §10): con las acciones del contexto Pieza dibuja un muelle
/// por barrido helicoidal, una tobera hueca por recubrimiento de tres secciones y una caja cerrada partida en base y tapa por un
/// plano, con un M3 roscado modelado del asistente en la tapa y la tapa separada con «Mover cuerpo»; comprueba cada volumen
/// contra su valor analítico (sacado de la geometría que quedó en los bocetos), deja <c>autoprueba-avanzadas.png</c> (la
/// ventana) y <c>autoprueba-avanzadas-3d.png</c> (las tres piezas a 1920 × 1080) y deshace todo.
/// </summary>
internal sealed partial class MainWindow
{
    private async Task<string> SelfTestAdvancedAsync(string dist)
    {
        var session = Session!;
        var part = session.Part;
        var sketch = session.Sketch;
        var view = Canvas.Part;
        var clock = Stopwatch.StartNew();
        if (part.Service.Kernel is null) throw new InvalidDataException("Autoprueba (avanzadas): sin kernel: " + part.Service.KernelMissing);

        void Need(bool ok, string what)
        {
            if (!ok) throw new InvalidDataException($"Autoprueba (avanzadas): {what}. Estado: {(part.Definition is { } d ? Views.Mechanics.Logic.PartPanel.Status(d, view.Result) : "sin pieza")}. Aviso: {part.Notice}");
        }

        async Task<PartResult> Settled(string what)
        {
            Refresh();
            var r = await view.SettleAsync() ?? throw new InvalidDataException($"Autoprueba (avanzadas): no regeneró tras {what}.");
            Need(r.FirstError is null && !r.Blocks, $"{what} dejó algo en rojo o en ámbar: " + string.Join("; ", r.Features.Where(x => x.Message is not null).Select(x => $"{x.FeatureId}: {x.Message}")));
            return r;
        }

        double Vol(PartResult r) => part.Service.Use(part.Definition!.Id, k => k.MassProperties(r.Body!.Shape).Volume);
        int SolidCount(PartResult r) => part.Service.Use(part.Definition!.Id, k => k.Count(r.Body!.Shape, SubshapeKind.Solid));
        void Close(double expected, double actual, double relative, string what) =>
            Need(Math.Abs(actual - expected) <= relative * Math.Abs(expected), string.Create(CultureInfo.InvariantCulture, $"{what}: {actual:0.###} mm3 y se esperaban {expected:0.###}"));

        // Un boceto nuevo en el plano dado (o el elegido), dibujado con las herramientas, y vuelta a la pieza.
        string Draw(TopoRef? plane, Action draw)
        {
            Invoke("part.sketch");
            Need(Canvas.SketchOpen, "S no abrió el boceto");
            draw();
            Invoke("view.part");
            string id = part.Definition!.Features.Last(f => f.Kind == FeatureKinds.Sketch).Id;
            if (plane is not null) part.Update(id, f => f.WithRefs("plane", plane));
            part.Select(id);
            return id;
        }

        void Circle(double cx, double cy, double r)
        {
            Invoke("sketch.circle");
            sketch.Click(cx, cy, noInference: true);
            sketch.Click(cx + r, cy, noInference: true);
        }

        void Rectangle(double x0, double y0, double x1, double y1)
        {
            Invoke("sketch.rectangle");
            sketch.Click(x0, y0, noInference: true);
            sketch.Click(x1, y1, noInference: true);
        }

        // Las circunferencias del boceto (centro y radio) tal como quedaron: el valor analítico sale de ellas.
        List<(double X, double Y, double R)> Circles(string id)
        {
            var s = part.Definition!.Find(id)!.Sketch!;
            return [.. s.Entities.Where(e => e.Kind == SketchEntityKind.Circle).Select(e => { var (x, y) = s.PointOf(e.A!); return (x, y, e.Radius); }).OrderByDescending(c => c.Radius)];
        }

        string Plane(double z)
        {
            part.Select(null);
            Invoke("part.plane");
            string id = part.Selected!;
            Need(part.SetParam(id, "distance", z.ToString(CultureInfo.InvariantCulture)), "distancia del plano");
            return id;
        }

        void Place(PartDefinition def, double x)
        {
            var model = session.Views.Assembly.Mechanics;
            session.Views.EditCad("colocar", () =>
            {
                int i = model.Parts.FindIndex(p => p.DefinitionId == def.Id);
                model.Parts[i] = model.Parts[i] with { Pose = new Core.Mechanics.Pose(new Core.Geometry.Vector3((float)x, 0, 0)) };
            });
        }

        Invoke("view.mechanics");

        // 1. Muelle: alambre en el plano XZ barrido por una hélice alrededor de Z (paso 4, 6 vueltas).
        Invoke("part.new");
        await Task.Delay(50);
        var spring = part.Definition!;
        string wire = Draw(TopoRef.Origin("xz"), () => Circle(12, 0, 1.2));
        Invoke("part.helix");
        string helix = part.Selected!;
        Need(part.Definition!.Find(helix)!.Param("mode") == "helix", "«Hélice» no creó un barrido helicoidal");
        part.Update(helix, f => f.With("pitch", "4").With("turns", "6"));
        var r = await Settled("el muelle");
        var c0 = Circles(wire)[0];
        double springVolume = Vol(r);
        Close(Math.PI * c0.R * c0.R * 2 * Math.PI * c0.X * 6, springVolume, 1e-3, "el muelle");
        double springMs = r.Elapsed.TotalMilliseconds;

        // 2. Tobera hueca de pared 2: tres secciones de dos circunferencias, reglada (dos troncos de cono) y luego suave.
        Invoke("part.new");
        await Task.Delay(50);
        var nozzle = part.Definition!;
        string inlet = Draw(null, () => { Circle(0, 0, 20); Circle(0, 0, 18); });
        string p30 = Plane(30);
        part.Select(p30);
        string throat = Draw(null, () => { Circle(0, 0, 8); Circle(0, 0, 6); });
        string p50 = Plane(50);
        part.Select(p50);
        string outlet = Draw(null, () => { Circle(0, 0, 14); Circle(0, 0, 12); });
        Invoke("part.loft");
        string loft = part.Selected!;
        Need(part.Definition!.Find(loft)!.Param("sections") == $"{throat},{outlet}", "«Recubrir» no tomó los dos últimos bocetos");
        part.Update(loft, f => f.With("sections", $"{inlet},{throat},{outlet}").With("ruled", "true"));
        r = await Settled("la tobera reglada");
        static double Frustum(double h, double r1, double r2) => Math.PI * h / 3 * (r1 * r1 + r1 * r2 + r2 * r2);
        var (a, b, c) = (Circles(inlet), Circles(throat), Circles(outlet));
        double nozzleRuled = Frustum(30, a[0].R, b[0].R) + Frustum(20, b[0].R, c[0].R) - Frustum(30, a[1].R, b[1].R) - Frustum(20, b[1].R, c[1].R);
        Close(nozzleRuled, Vol(r), 1e-4, "la tobera reglada");
        Need(part.SetParam(loft, "ruled", "false"), "tobera suave");
        r = await Settled("la tobera suave");
        double nozzleSmooth = Vol(r);
        Need(nozzleSmooth > 0.7 * nozzleRuled && nozzleSmooth < 1.3 * nozzleRuled, $"la tobera suave dio {nozzleSmooth:0} mm³");

        // 3. Caja cerrada 80 × 60 × 30 de pared 2, partida a 20 mm: base y tapa; M3 roscado modelado en la tapa; la tapa, 15 mm arriba.
        Invoke("part.new");
        await Task.Delay(50);
        var box = part.Definition!;
        Draw(null, () => Rectangle(0, 0, 80, 60));
        Invoke("part.extrude");
        string outer = part.Selected!;
        Need(part.SetParam(outer, "distance", "30"), "alto de la caja");
        string p2 = Plane(2);
        part.Select(p2);
        Draw(null, () => Rectangle(2, 2, 78, 58));
        Invoke("part.extrude");
        string pocket = part.Selected!;
        part.Update(pocket, f => f.With("op", "cut").With("distance", "26"));
        string p20 = Plane(20);
        part.Select(p20);
        Invoke("part.split");
        string split = part.Selected!;
        r = await Settled("partir la caja");
        Need(SolidCount(r) == 2, $"partir dejó {SolidCount(r)} cuerpos");
        double baseVolume = 80 * 60 * 20 - 76 * 56 * 18, lidVolume = 80 * 60 * 10 - 76 * 56 * 8;
        var halves = part.Service.Use(box.Id, k => Enumerable.Range(1, k.Count(r.Body!.Shape, SubshapeKind.Solid)).Select(i =>
        {
            using var s = k.Subshape(r.Body!.Shape, SubshapeKind.Solid, i);
            return k.MassProperties(s).Volume;
        }).Order().ToList());
        Close(lidVolume, halves[0], 1e-6, "la tapa");
        Close(baseVolume, halves[1], 1e-6, "la base");

        string holes = Draw(new TopoRef { Feature = outer, Role = "cap-end" }, () => { Invoke("sketch.point"); sketch.Click(40, 30, noInference: true); });
        Invoke("part.hole");
        string hole = part.Selected!;
        part.Update(hole, f => f.With("size", "M3").With("type", "tapped").With("thread", "modeled").With("end", "blind").With("depth", "4"));
        r = await Settled("el M3 roscado modelado");
        Need(r.Of(hole)!.Notes.Any(n => n.Contains("modelada", StringComparison.Ordinal)) && r.Body!.Names.Any(n => n.Feature == hole && n.Role == "thread"), "el asistente no cortó la rosca modelada");
        double threaded = Vol(r);
        Need(threaded < baseVolume + lidVolume - Math.PI * 1.25 * 1.25 * 2, "la rosca no quitó material");

        part.Select(null);
        Invoke("part.moveBody");
        string move = part.Selected!;
        part.Update(move, f => f.With("dz", "15").WithRefs("bodies", TopoRef.OfBody(new TopoRef { Feature = split, Role = "split", Entity = "above" })));
        r = await Settled("separar la tapa");
        var lifted = part.Service.Use(box.Id, k => k.Bounds(r.Body!.Shape));
        Need(Math.Abs(lifted.Max.Z - 45) < 1e-6, $"la tapa no subió 15 mm (arriba en {lifted.Max.Z:0.###})");
        // Mover no cambia el volumen; la integración de las caras B-spline de la rosca varía en el sexto dígito al moverlas.
        Close(threaded, Vol(r), 1e-5, "la caja con la tapa subida");
        double boxMs = r.Elapsed.TotalMilliseconds;
        Need(Canvas.Part.Result?.Of(split) is not null, "el árbol no muestra la operación de partir");

        // Las tres piezas en fila para la captura.
        Place(spring, -160);
        Place(nozzle, -80);
        Place(box, 0);
        // El muelle y la tobera ya no están abiertos: se regeneran en segundo plano antes de la captura.
        await part.RegenerateStaleAsync();
        if (Canvas.Mechanics.RegeneratingModeled is { } regenerating) await regenerating;
        Canvas.Assembly.Invalidate();
        Refresh();
        await Task.Delay(300);
        byte[] pixels = CaptureWindow(out int w, out int h);
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-avanzadas.png"), await PngImage.EncodeAsync(pixels, w, h));
        // Fuera del contexto Pieza la escena de Mecánica enseña todas las piezas modeladas, no solo la abierta.
        Invoke("part.close");
        var scene = Canvas.ModeledItems();
        Need(scene.Count >= 3 && scene.All(i => !i.Stale), $"{scene.Count} piezas modeladas en la escena 3D ({scene.Count(i => i.Stale)} sin regenerar); se esperaban las 3 al día");
        Canvas.Assembly.ShowMechanics(scene);
        var camera = Services.Capture.CaptureCamera.Perspective(Views.Mechanics.Logic.MechanicsPanel.Bounds(scene), 1920f / 1080f, 35, 25);
        byte[] render = Canvas.Assembly.RenderScene(1920, 1080, camera);
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-avanzadas-3d.png"), await PngImage.EncodeAsync(render, 1920, 1080));

        // Deshacer todo: el montaje vuelve sin piezas.
        int undos = 0;
        while (session.Views.Assembly.Mechanics.PartDefinitions.Count > 0 && session.Views.History.CanUndo && undos < 300)
        {
            Invoke("edit.undo");
            undos++;
        }
        Need(session.Views.Assembly.Mechanics.PartDefinitions.Count == 0 && session.Views.Assembly.Mechanics.Parts.Count == 0, "deshacer todo no dejó el montaje sin piezas");
        Invoke("part.close");
        Invoke("view.assembly");
        return string.Create(CultureInfo.InvariantCulture,
            $"avanzadas: muelle por barrido helicoidal (alambre r {c0.R:0.##} a {c0.X:0.##} del eje, paso 4, 6 vueltas) {springVolume:0.0} mm3 = pi r2 2pi R n en {springMs:0} ms; tobera hueca por recubrimiento de 3 secciones, reglada {nozzleRuled:0.0} mm3 = dos troncos de cono, suave {nozzleSmooth:0.0} mm3; caja 80x60x30 de pared 2 partida a 20 mm en base {halves[1]:0} y tapa {halves[0]:0} mm3, M3 roscado modelado del asistente ({threaded:0.0} mm3) y tapa subida 15 mm con Mover cuerpo, regenerada en {boxMs:0} ms; {undos} deshacer lo dejan sin piezas; {clock.Elapsed.TotalSeconds:0.0} s; capturas autoprueba-avanzadas.png {w}x{h} y autoprueba-avanzadas-3d.png\n");
    }
}
