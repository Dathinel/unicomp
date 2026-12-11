// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Runtime.Versioning;
using System.Text.Json;
using Rodaje.Modules.Protocol;
using Unicomp.Core.Cosim;

[assembly: SupportedOSPlatform("windows")]

namespace Unicomp.FakeMcuModule;

/// <summary>
/// El módulo falso: valida «open» como el de verdad (§2.4.6: layout, región, eventos, imagen de 4 MiB, shift, Vref) y deja el micro
/// falso en la barrera 0 antes de contestar. Su firmware parpadea G2 cada 50 ms y escribe «tic N» cada 100 ms. Con la variable
/// <c>UNICOMP_FAKE_MCU_CRASH_MS</c> sale con el código 3 pasado ese tiempo desde «open», como un emulador que se cae; con
/// <c>UNICOMP_FAKE_MCU_HANG_MS</c> deja de avanzar y de latir pasado ese tiempo, con el proceso vivo (una vCPU colgada); con
/// <c>UNICOMP_FAKE_MCU_OPEN</c>, el resultado de «open» es ese JSON (un módulo que contesta con tipos raros).
/// </summary>
internal static class Program
{
    private static FakeMicro? s_micro;
    private static SharedMemoryRegion? s_region;
    private static EventWaitHandle? s_microEvent, s_worldEvent;

    public static async Task<int> Main(string[] args)
    {
        var info = new ModuleInfo("unicomp-mcu-esp32", "0.1.0", "Micro falso (pruebas de Unicomp)",
            [new FunctionInfo("open", "Abrir el micro", Cancellable: false, ReportsProgress: false)], Device: "cpu");
        var host = new ModuleHost(info);
        host.Register("open", (call, _) => ValueTask.FromResult(Open(call.Parameters)));

        int code = await host.RunAsync(args).ConfigureAwait(false);
        s_micro?.Close();
        s_micro?.Dispose();
        s_region?.Dispose();
        s_microEvent?.Dispose();
        s_worldEvent?.Dispose();
        return code;
    }

    private static ModuleOutput Open(JsonElement? parameters)
    {
        if (s_micro is not null) throw new ModuleCallException(ErrorCodes.InvalidParameters, "«open» ya se llamó en este proceso.");
        if (parameters is not { ValueKind: JsonValueKind.Object } p) throw new ModuleCallException(ErrorCodes.InvalidParameters, "Faltan los parámetros.");
        string Text(string name) => p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : throw Missing(name);
        int Int(string name) => p.TryGetProperty(name, out var v) && v.TryGetInt32(out int i) ? i : throw Missing(name);
        if (Int("layoutMajor") != CosimLayout.Major || Int("layoutMinor") > CosimLayout.Minor)
            throw new ModuleCallException("layout-incompatible", "Layout de la región distinto del de este módulo.");
        if (Int("regionBytes") != CosimLayout.RegionBytes) throw new ModuleCallException("layout-incompatible", "regionBytes no cuadra.");
        int shift = Int("icountShift");
        if (shift is < 0 or > 10) throw new ModuleCallException(ErrorCodes.InvalidParameters, "icountShift fuera de 0–10.");
        if (Int("adcVrefMv") != 1100) throw new ModuleCallException(ErrorCodes.InvalidParameters, "F1 solo admite adcVrefMv = 1100.");
        if (!ulong.TryParse(Text("seed").AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _)) throw Missing("seed");
        string flash = Text("flash");
        if (!File.Exists(flash) || new FileInfo(flash).Length != 4 * 1024 * 1024) throw new ModuleCallException("flash-invalid", $"«{flash}» no mide 4 MiB.");
        s_region = SharedMemoryRegion.Open(Text("region"));
        var memory = PointerCosimMemory.Of(s_region.GetSpan(0, CosimLayout.RegionBytes));
        if (CosimLayout.ValidateHeader(memory.Bytes) is { } bad) throw new ModuleCallException("layout-incompatible", bad);
        s_microEvent = EventWaitHandle.OpenExisting(@"Local\" + Text("eventMicro"));
        s_worldEvent = EventWaitHandle.OpenExisting(@"Local\" + Text("eventWorld"));
        s_micro = new FakeMicro(memory, s_microEvent, s_worldEvent, new Blink(), 1u << shift);
        s_micro.Start();
        // Se cae ya abierto (con la carga del equipo, antes de «open» sería un fallo de arranque y no de marcha).
        if (Environment.GetEnvironmentVariable("UNICOMP_FAKE_MCU_CRASH_MS") is { } crash && int.TryParse(crash, CultureInfo.InvariantCulture, out int ms))
            _ = Task.Delay(ms).ContinueWith(_ => Environment.Exit(3), TaskScheduler.Default);
        // Se cuelga ya abierto: el proceso y su tubería siguen vivos, pero el micro no avanza ni late (una vCPU colgada).
        if (Environment.GetEnvironmentVariable("UNICOMP_FAKE_MCU_HANG_MS") is { } hang && int.TryParse(hang, CultureInfo.InvariantCulture, out int hangMs))
            _ = Task.Delay(hangMs).ContinueWith(_ => s_micro?.Hang(), TaskScheduler.Default);
        string result = Environment.GetEnvironmentVariable("UNICOMP_FAKE_MCU_OPEN") is { Length: > 0 } custom ? custom
            : $$"""{"layoutMinor":0,"module":"0.1.0","qemu":"falso","fork":"-","patches":"-","stopGranularityNs":{{1 << shift}},"adcTable":"ideal"}""";
        using var doc = JsonDocument.Parse(result);
        return new ModuleOutput(doc.RootElement.Clone());
    }

    private static ModuleCallException Missing(string name) => new(ErrorCodes.InvalidParameters, $"Falta o no vale «{name}».");

    private sealed class Blink : FakeFirmware
    {
        private int _tics;

        public override void Start(FakeMicro mcu)
        {
            mcu.After(50_000_000, Toggle);
            mcu.After(100_000_000, Tic);
        }

        private static void Toggle(FakeMicro m)
        {
            bool on = !m.Pin(2).Level;
            m.SetPin(PinState.Create(2, PinMode.GpioOutput, on));
            m.After(50_000_000, Toggle);
        }

        private void Tic(FakeMicro m)
        {
            m.Print($"tic {++_tics}\n");
            m.After(100_000_000, Tic);
        }
    }
}
