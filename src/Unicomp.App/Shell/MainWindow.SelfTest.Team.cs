using Rodaje.Core.Timing;
using Unicomp.App.Services;
using Unicomp.Core.Animation;
using Unicomp.Core.Collab;
using Unicomp.Core.Serialization;

namespace Unicomp.App.Shell;

/// <summary>
/// Autoprueba de las rondas E0 y A0 en el exe con Native AOT (JsonNode, el conversor de la tasa y el evaluador): la
/// estación de las guías va a carpeta .unicompdir y vuelve al mismo zip byte a byte con sus Uid, y una curva auto-limitada
/// con animación en montaje.json v5 se evalúa en los cuadros de 29,97 fps.
/// </summary>
internal sealed partial class MainWindow
{
    private string SelfTestTeam()
    {
        Core.Serialization.Assembly station;
        using (var s = File.OpenRead(Path.Combine(EditorServices.GuidesDirectory, "estacion-mecanica.unicomp"))) station = UnicompFile.Load(s);
        // La estación de las guías es solo mecánica: dos piezas del circuito, una colocada (Uid aleatorio) y otra como de un v4 (sin Uid).
        station.Circuit.Components.Add(new Core.Circuit.ComponentInstance("R1", "Resistencia_1k") { Uid = Core.Circuit.ComponentUid.New() });
        station.Circuit.Components.Add(new Core.Circuit.ComponentInstance("R2", "Resistencia_1k"));
        station.Circuit.EnsureUids();
        var uids = station.Circuit.Components.Select(c => c.Uid).ToList();
        station.Animation = new AnimationModel
        {
            FrameRate = Rational.Ntsc30,
            Actions =
            {
                new AnimAction
                {
                    Id = "a1", Target = uids[0],
                    Channels = { new AnimChannel { Property = AnimProperties.Location, Keys = { new AnimKey(0, 0), new AnimKey(Time.TicksPerSecond, 2), new AnimKey(2 * Time.TicksPerSecond, 1) } } },
                },
            },
        };
        byte[] zip;
        using (var memory = new MemoryStream())
        {
            UnicompFile.Save(memory, station, null);
            zip = memory.ToArray();
        }

        string folder = Path.Combine(AppDataPaths.Root, "autoprueba" + UnicompFolder.Extension);
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        using (var s = new MemoryStream(zip)) UnicompFolder.FromZip(s, folder);
        using var back = UnicompFolder.OpenAsZip(folder);
        if (!back.ToArray().AsSpan().SequenceEqual(zip)) throw new InvalidDataException("Autoprueba: la estación no volvió de la carpeta al mismo .unicomp.");
        var reopened = UnicompFolder.Load(folder);
        if (!reopened.Circuit.Components.Select(c => c.Uid).SequenceEqual(uids) || uids.Distinct().Count() != uids.Count || uids.Any(string.IsNullOrEmpty) || uids[^1] != Core.Circuit.ComponentUid.FromReference("R2"))
            throw new InvalidDataException("Autoprueba: los Uid de la estación cambiaron al pasar por la carpeta.");
        int files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Count();

        var animation = reopened.Animation ?? throw new InvalidDataException("Autoprueba: la animación no volvió de la carpeta.");
        var prepared = FCurveEvaluator.Prepare(animation.Actions[0].Channels[0], animation.FrameRate);
        double peak = Enumerable.Range(0, 61).Max(n => prepared.Evaluate(animation.FrameTicks(n)));
        if (animation.FrameTicks(30) != 30 * 23_543_520L || peak > 2 + 1e-6 || peak < 1.99)
            throw new InvalidDataException($"Autoprueba: a 29,97 fps el cuadro 30 cae en {animation.FrameTicks(30)} y el máximo auto-limitado es {peak}.");
        string collab = SelfTestCollab(folder, zip);
        return $"equipo: estación a .unicompdir ({files} archivos) y de vuelta al mismo zip de {zip.Length} bytes, {uids.Count} Uid iguales; {collab}\nanimacion: 3 claves auto-limitadas a 29,97 fps, máximo {peak:0.######} sin pasarse, cuadro 30 en el tick {animation.FrameTicks(30)}\n";
    }

    /// <summary>
    /// E1 y E2 en AOT (JSON con generador, archivos del equipo, comparador y restaurar): un comentario en el pin de R1 sigue a R1 al
    /// renombrarla y queda sin ancla con su texto al borrarla; dos versiones del historial con tres cambios sembrados (valor, pieza
    /// mecánica movida y programa) dan exactamente esos tres; devolver R1 la trae como estaba en un paso de deshacer.
    /// </summary>
    private string SelfTestCollab(string folder, byte[] zip)
    {
        var me = TeamIdentity.From("Autoprueba", null, null)!;
        var now = DateTimeOffset.Now;
        var views = new Core.Sync.CircuitViews(Session!.Views.Catalog, UnicompFolder.Load(folder));
        var (anchor, label) = CommentAnchors.ForSelection(views.Assembly, "R1", new Core.Circuit.PinRef("R1", "1"));
        string thread = ProjectComments.Change(folder, f => f.Add(anchor, label, "¿Este pin aguanta 5 V?", me, now, "montaje").Id);
        ProjectComments.Change(folder, f => f.Reply(thread, "Sí, @Autoprueba", me, now));
        if (!anchor.ShownIn("montaje") || !anchor.ShownIn("esquema") || !views.SetReference("R1", "R7"))
            throw new InvalidDataException("Autoprueba: el comentario del pin no se ve en Montaje y Esquema o R1 no se renombró.");
        var file = ProjectComments.Load(folder);
        if (CommentAnchors.Refresh(file, views.Assembly, null, out _).Count != 0 || file.Thread(thread).Label != "R7.1")
            throw new InvalidDataException($"Autoprueba: el comentario no siguió a R1 al renombrarla («{file.Thread(thread).Label}»).");
        views.RemoveComponent("R7");
        var lost = CommentAnchors.Refresh(file, views.Assembly, null, out _);
        if (lost.Count != 1 || lost[0].Messages.Count != 2 || lost[0].Messages[0].Text != "¿Este pin aguanta 5 V?")
            throw new InvalidDataException("Autoprueba: al borrar la pieza el comentario no quedó sin ancla con su texto.");

        var v1 = ProjectHistory.Create(folder, zip, "Antes", "", me, now);
        var before = UnicompFolder.Load(folder);
        var after = UnicompFolder.Load(folder);
        after.Circuit.Components[^1] = after.Circuit.Components[^1] with { Value = 4700 };
        var mech = after.Mechanics.Parts[0];
        after.Mechanics.Parts[0] = mech with { Pose = mech.Pose with { Position = mech.Pose.Position + new Core.Geometry.Vector3(10, 0, 0) } };
        var code = new Dictionary<string, byte[]> { ["codigo/U1/a/a.ino"] = System.Text.Encoding.UTF8.GetBytes("void loop() {}\n") };
        using (var memory = new MemoryStream())
        {
            UnicompFile.Save(memory, after, null, code);
            ProjectHistory.Create(folder, memory.ToArray(), "Después", "", me, now, ProjectHistory.Auto);
        }
        var changes = ProjectDiff.Compare(ProjectSnapshot.FromZip(ProjectHistory.Read(folder, v1.Number)), ProjectSnapshot.FromZip(ProjectHistory.Read(folder, v1.Number + 1)));
        if (changes.Count != 3) throw new InvalidDataException($"Autoprueba: el comparador dio {changes.Count} cambios y se sembraron 3: {string.Join(" | ", changes.Select(c => c.Text))}.");

        string uid = before.Circuit.Components[0].Uid;
        views.RestoreComponent(before, uid);
        if (views.Circuit.ByUid(uid)?.Reference != "R1") throw new InvalidDataException("Autoprueba: devolver R1 no la trajo como estaba.");
        views.Undo();
        if (views.Circuit.ByUid(uid) is not null) throw new InvalidDataException("Autoprueba: deshacer no quitó la R1 devuelta.");
        return $"comentario en R1.1 visto en montaje y esquema, sigue a R7 y queda sin ancla con sus 2 mensajes al borrarla; {ProjectHistory.List(folder).Count} versiones y el comparador da los {changes.Count} cambios sembrados; devolver R1 es un paso de deshacer";
    }
}
