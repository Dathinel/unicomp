// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Text;
using Unicomp.App.Services.Micros;

namespace Unicomp.App.Tests.Micros;

public sealed partial class CompilacionRapidaRevisionTests
{
    [ArduinoToolchainFact]
    public async Task Cambiar_las_particiones_cambia_la_tabla_de_la_imagen()
    {
        const string Ino = "void setup() { Serial.begin(115200); }\nvoid loop() { }\n";
        static string Csv(int app0) => "# Name,   Type, SubType, Offset,  Size, Flags\nnvs,      data, nvs,     0x9000,  0x5000,\notadata,  data, ota,     0xe000,  0x2000,\n" +
            $"app0,     app,  ota_0,   0x10000, 0x{app0:x},\napp1,     app,  ota_1,   0x{0x10000 + app0:x}, 0x140000,\nspiffs,   data, spiffs,  0x{0x10000 + app0 + 0x140000:x}, 0x{0x400000 - 0x10000 - app0 - 0x140000:x},\n";
        using var p = new Project("particiones", ("particiones.ino", Ino), ("partitions.csv", Csv(0x140000)));
        var (first, _) = await p.CompileAsync();
        Assert.True(first.Success && !first.Quick, first.Error);
        string image = Path.Combine(p.Build, "particiones.ino.merged.bin");
        Assert.Equal(0x140000, PartitionSize(image, "app0"));

        p.Write("partitions.csv", Csv(0x150000));
        // Con la fecha de antes de la imagen (un archivo restaurado de una copia): sin la huella de los datos de la receta, el
        // «ya está hecho» del replay (salida más nueva que sus entradas) se saltaría gen_esp32part y la tabla seguiría igual.
        File.SetLastWriteTimeUtc(p.PathOf("partitions.csv"), DateTime.UtcNow.AddDays(-1));
        var (second, log) = await p.CompileAsync();
        output.WriteLine(log);
        Assert.True(second.Success, second.Error);
        Assert.Equal(0x150000, PartitionSize(image, "app0"));
    }

    /// <summary>
    /// La revisión ucrev3 (20-nov), hallazgo 4, por <c>BuildAsync</c>: tras compilar, un <c>partitions.csv</c> distinto con la fecha de
    /// antes de la imagen (una copia restaurada) no hace que se sirva la imagen de antes: manda la huella del contenido, no las fechas.
    /// </summary>
    [ArduinoToolchainFact]
    public async Task BuildAsync_con_un_partitions_csv_restaurado_con_fecha_vieja_no_sirve_la_imagen_de_antes()
    {
        const string Ino = "void setup() { Serial.begin(115200); }\nvoid loop() { }\n";
        static string Csv(int app0) => "# Name,   Type, SubType, Offset,  Size, Flags\nnvs,      data, nvs,     0x9000,  0x5000,\notadata,  data, ota,     0xe000,  0x2000,\n" +
            $"app0,     app,  ota_0,   0x10000, 0x{app0:x},\napp1,     app,  ota_1,   0x{0x10000 + app0:x}, 0x140000,\nspiffs,   data, spiffs,  0x{0x10000 + app0 + 0x140000:x}, 0x{0x400000 - 0x10000 - app0 - 0x140000:x},\n";
        using var p = new Project("particiones_build", ("particiones_build.ino", Ino), ("partitions.csv", Csv(0x140000)));
        var first = await p.Cli.BuildAsync(p.Folder, Fqbn);
        Assert.True(first.Ok, first.Message);
        Assert.Equal(0x140000, PartitionSize(first.Image!, "app0"));

        p.Write("partitions.csv", Csv(0x150000));
        File.SetLastWriteTimeUtc(p.PathOf("partitions.csv"), DateTime.UtcNow.AddDays(-1));
        var second = await p.Cli.BuildAsync(p.Folder, Fqbn);
        output.WriteLine(second.Message);
        Assert.True(second.Ok, second.Message);
        Assert.Equal(0x150000, PartitionSize(second.Image!, "app0"));
    }

    /// <summary>El tamaño de una partición en la tabla que la imagen unida lleva en 0x8000 (entradas de 32 B: 0xAA 0x50, tipo, subtipo, posición, tamaño, nombre).</summary>
    private static int PartitionSize(string image, string name)
    {
        byte[] bytes = File.ReadAllBytes(image);
        for (int at = 0x8000; bytes[at] == 0xAA && bytes[at + 1] == 0x50; at += 32)
            if (Encoding.ASCII.GetString(bytes, at + 12, 16).TrimEnd('\0') == name) return BitConverter.ToInt32(bytes, at + 8);
        throw new InvalidOperationException($"No hay una partición «{name}» en la tabla de la imagen.");
    }
}
