using Rodaje.Core.Timing;
using Unicomp.App.Services;
using Unicomp.Core.Animation;
using Unicomp.Core.Serialization;

namespace Unicomp.App.Shell;

/// <summary>
/// Autoprueba de las rondas E0 y A0 en el exe con Native AOT (JsonNode, el conversor de la tasa y el evaluador): la
/// estación de las guías va a carpeta .unicompdir y vuelve al mismo zip byte a byte con sus Uid, y una curva auto-limitada
/// con animación en montaje.json v5 se evalúa en los cuadros de 29,97 fps.
/// </summary>
internal sealed partial class MainWindow
{
    private static string SelfTestTeam()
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
        return $"equipo: estación a .unicompdir ({files} archivos) y de vuelta al mismo zip de {zip.Length} bytes, {uids.Count} Uid iguales\nanimacion: 3 claves auto-limitadas a 29,97 fps, máximo {peak:0.######} sin pasarse, cuadro 30 en el tick {animation.FrameTicks(30)}\n";
    }
}
