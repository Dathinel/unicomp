using Unicomp.App.Views.Canvas;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Mechanics;

namespace Unicomp.App.Shell;

/// <summary>
/// Autoprueba del organizador de monedas (ronda M2): abre guias\monedas-mecanica.unicomp en la pestaña Mecánica, comprueba que ninguna
/// comprobación está en rojo, exporta a dist\autoprueba-monedas\ (un STL por pieza impresa y un 3MF por tanda), pasa todo lo impreso
/// de PLA a PETG en cadena (la viga del pórtico flecta de más y Fabricar no exporta), lo deshace, elige el 623 de los rodillos guía y
/// deja <c>autoprueba-monedas.png</c> (la ventana con sus alternativas) y <c>autoprueba-monedas-3d.png</c> (la escena a 1920 × 1080).
/// </summary>
internal sealed partial class MainWindow
{
    private async Task<string> SelfTestCoinsAsync(string dist)
    {
        var session = Session!;
        string path = Path.Combine(EditorServices.GuidesDirectory, "monedas-mecanica.unicomp");
        using (var stream = File.OpenRead(path)) session.Load(stream);
        Invoke("view.mechanics");
        Refresh();
        var view = Canvas.Mechanics;
        await view.Ready;
        var panel = view.Panel ?? throw new InvalidDataException("Autoprueba: la pestaña Mecánica no cargó la biblioteca mecánica.");
        var model = panel.Model;
        int printed = model.Parts.Count(p => p.Kind == PartKind.Imported);
        int closed = model.Parts.Count(p => model.MeshOf(p)?.IsClosed == true);
        var failing = panel.Checks.Where(c => c.Blocks).Select(c => c.Summary).ToList();
        if (printed != 234 || closed != printed || failing.Count > 0)
            throw new InvalidDataException($"Autoprueba: monedas con {printed} piezas impresas, {closed} estancas; en rojo: {string.Join("; ", failing)}.");
        var beam = panel.Checks.Single(c => c.Id == "E1");

        string output = Path.Combine(dist, "autoprueba-monedas");
        if (Directory.Exists(output)) Directory.Delete(output, true);
        var (files, blocked) = view.ExportTo(output);
        int stls = files.Count(f => f.Kind == "STL binario"), batches = files.Count(f => f.Kind == "3MF por tanda");
        if (blocked.Count > 0 || stls != 234 || batches == 0)
            throw new InvalidDataException($"Autoprueba: Fabricar dejó {stls} STL y {batches} 3MF ({string.Join("; ", blocked)}).");
        int objects;
        using (var s = File.OpenRead(files.First(f => f.Kind == "3MF por tanda").Path)) objects = ThreeMf.Read(s).Count;

        var tube = model.Parts.Single(p => p.Name == "t_P1-P2_2");
        var report = view.ApplyChange(new PartChange(tube.Id, "petg-fdm"), ChangeScope.SameMaterial, "PETG impreso")
            ?? throw new InvalidDataException("Autoprueba: el cambio en cadena no corrió.");
        await view.Ready;
        var (none, reasons) = view.ExportTo(Path.Combine(dist, "autoprueba-monedas-bloqueada"));
        session.Undo();
        Refresh();
        await view.Ready;
        bool back = view.Panel!.Checks.All(c => !c.Blocks) && session.Views.Assembly.Mechanics.Parts.Count(p => p.MaterialId == "pla-fdm") == printed;
        if (report.Parts != printed || report.Blocking.Count == 0 || none.Count > 0 || reasons.Count == 0 || !back)
            throw new InvalidDataException($"Autoprueba: PLA → PETG cambió {report.Parts}, dejó {report.Blocking.Count} en rojo, bloqueó {reasons.Count > 0}; deshacer volvió {back}.");

        view.Select(session.Views.Assembly.Mechanics.Parts.Single(p => p.DefinitionId == "623-2Z").Id);
        await view.Ready;
        view.ShowAlternatives();
        await Task.Delay(400);
        var alternatives = view.Panel!.Alternatives(view.SelectedPart!);
        bool seat = alternatives.Any(a => a.Change.DefinitionId == "625-2Z" && !a.Ok);
        if (!seat) throw new InvalidDataException("Autoprueba: el 625 no sale tachado entre las alternativas del 623.");
        Canvas.Assembly.Invalidate();
        await Task.Delay(400);
        byte[] pixels = CaptureWindow(out int w, out int h);
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-monedas.png"), await PngImage.EncodeAsync(pixels, w, h));
        var scene = view.Panel.Scene();
        var camera = Services.Capture.CaptureCamera.Perspective(Views.Mechanics.Logic.MechanicsPanel.FocusBounds(scene), 1920f / 1080f, 35, 25);
        byte[] render = Canvas.Assembly.RenderScene(1920, 1080, camera);
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-monedas-3d.png"), await PngImage.EncodeAsync(render, 1920, 1080));

        session.Clear();
        Invoke("view.assembly");
        Refresh();
        string blockedBy = reasons[0][..Math.Min(90, reasons[0].Length)];
        return string.Create(Core.Mechanics.SpanishNumbers.Culture,
            $"monedas: {model.Parts.Count} referencias ({printed} impresas y estancas), {panel.Checks.Count} comprobaciones sin rojo (viga del pórtico {beam.Stress:0.##} MPa), {stls} STL + {batches} 3MF (la primera tanda con {objects} objetos); PLA → PETG cambió {report.Parts} piezas, recalculó {report.ChecksRecalculated} y bloqueó «{blockedBy}…»; Ctrl+Z volvió; el 625 sale tachado en las alternativas del 623; capturas autoprueba-monedas.png {w}x{h} y autoprueba-monedas-3d.png\n");
    }
}
