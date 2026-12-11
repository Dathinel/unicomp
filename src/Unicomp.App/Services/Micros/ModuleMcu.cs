// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text.Json;
using Rodaje.Modules.Protocol;
using Unicomp.Core.Cosim;

namespace Unicomp.App.Services.Micros;

/// <summary>Lo que lleva el <c>open</c> del módulo (§2.4.6): imagen, icount, semilla, MAC, ADC y red.</summary>
public sealed record McuOpenOptions(string Flash)
{
    public int IcountShift { get; init; } = 2;
    public ulong Seed { get; init; } = 1234;
    public string Mac { get; init; } = "24:0A:C4:00:00:01";
    public int AdcVrefMv { get; init; } = 1100;
    public double AdcNoiseCounts { get; init; }
    public bool TraceAdc { get; init; }

    /// <summary><c>isolated</c>, <c>forward</c> o <c>internet</c>.</summary>
    public string NetworkMode { get; init; } = "isolated";

    /// <summary>Puertos del invitado que se reenvían a uno libre de 127.0.0.1 (el servidor de la estación en el 3333).</summary>
    public IReadOnlyList<int> ForwardGuestPorts { get; init; } = [3333];

    /// <summary>El SHA-256 de todo lo que llega por M2W (<see cref="ModuleMcu.TraceHash"/>), para las pruebas de determinismo.</summary>
    public bool TraceM2W { get; init; }

    /// <summary>La clave WPA2 del softAP del firmware (la que pasa a <c>WiFi.softAP</c>): con ella el PC entra en su red y el 3333 responde. Null, solo un AP abierto.</summary>
    public string? SoftApPassword { get; init; }

    /// <summary>
    /// El nombre de la red Wi-Fi del montaje (de 1 a 32 caracteres ASCII): la única que ve la estación del firmware, que se une a ella con
    /// <c>WiFi.begin("nombre", …)</c>; la red es abierta y la clave no se comprueba. Null, las tres redes de ejemplo de PICSimLab.
    /// </summary>
    public string? WifiSsid { get; init; }

    /// <summary>
    /// Cuánto espera el Wi-Fi del micro el ACK de un envío de ESP-NOW a una MAC antes de darlo por perdido (ms, en tiempo virtual). El ACK vuelve
    /// por el concentrador (como mínimo un cuanto de ida y otro de vuelta más la latencia configurada): con la latencia, sube.
    /// </summary>
    public int EspNowAckTimeoutMs { get; init; } = 40;

    /// <summary>Con true, el gdbstub de QEMU escucha en un puerto libre de 127.0.0.1 (<see cref="ModuleMcu.GdbPort"/>) para el depurador (F3).</summary>
    public bool Debug { get; init; }

    public const long FlashBytes = 4 * 1024 * 1024;
}

/// <summary>
/// Un micro en su proceso (§2.4.6): abre el módulo con el <c>ModuleProcess</c> de Rodaje dentro del Job Object, saluda, crea la
/// región (<c>ModuleClient.CreateRegion</c>) con su cabecera y los dos eventos <c>Local\…</c>, llama a <c>open</c> y, cuando el
/// micro está en la barrera 0, corre como <see cref="SharedMemoryMcu"/>. Todo eso pasa en segundo plano: el primer uso espera.
/// Si algo falla al abrir, el micro queda con <see cref="McuFaultKind.StartFailed"/> y la causa. Matar el proceso se ve en la
/// barrera (su salida está entre lo que espera) y deja el micro en <see cref="McuFaultKind.Closed"/> con el código y la cola de errores.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class ModuleMcu : IMcuEngine, IMcuProcess
{
    /// <summary>Lo más que se espera a que el módulo arranque y abra el micro (QEMU con la imagen: menos de 2 s en F0).</summary>
    public static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(30);

    private readonly Task _ready;
    private readonly List<string> _log = [];
    private ModuleProcess? _process;
    private SharedMemoryRegion? _region;
    private EventWaitHandle? _microEvent, _worldEvent;
    private SharedMemoryMcu? _engine;
    private McuFault? _startFault;
    private int _disposed;

    /// <param name="previous">El proceso anterior del mismo micro (rearmar): el nuevo arranca cuando ese soltó la imagen, sin bloquear a quien lo crea.</param>
    public ModuleMcu(string reference, string? moduleExe, McuOpenOptions options, McuJobObject? job = null, string appVersion = "0.1.0", ModuleMcu? previous = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(reference);
        ArgumentNullException.ThrowIfNull(options);
        Reference = reference;
        Mac = options.Mac;
        GranularityNs = 1u << options.IcountShift;
        _ready = Task.Run(() =>
        {
            // Sale en 8–32 ms tras «shutdown»; si no, el módulo no podrá abrir la imagen y lo dirá.
            previous?.WaitClosed(ClosePrevious);
            return OpenAsync(moduleExe, options, job, appVersion);
        });
    }

    /// <summary>Lo más que un micro nuevo espera a que el anterior del mismo componente suelte su imagen.</summary>
    public static readonly TimeSpan ClosePrevious = TimeSpan.FromSeconds(10);

    public string Reference { get; }

    public uint GranularityNs { get; }

    /// <summary>Puerto de 127.0.0.1 por el que se llega al 3333 del micro (null si no se reenvía).</summary>
    public int? ForwardedPort { get; private set; }

    /// <summary>Puerto de 127.0.0.1 del gdbstub del micro (con <see cref="McuOpenOptions.Debug"/>); null si no se depura.</summary>
    public int? GdbPort { get; private set; }

    /// <summary>Lo que devolvió <c>open</c> (versión del módulo, de QEMU y de los parches).</summary>
    public JsonElement? OpenResult { get; private set; }

    /// <summary>Espera a que el micro esté en la barrera 0 o a que falle (true si arrancó).</summary>
    public bool WaitReady()
    {
        // Ya falló (o venció el plazo): cada uso no vuelve a esperar 30 s.
        if (_startFault is not null) return false;
        try
        {
            _ready.Wait(OpenTimeout);
        }
        catch (AggregateException)
        {
            // OpenAsync ya dejó la causa en _startFault.
        }
        if (!_ready.IsCompleted) _startFault ??= new McuFault(McuFaultKind.StartFailed, $"El micro {Reference} no arrancó en {OpenTimeout.TotalSeconds:0} s");
        else if (_engine is null) _startFault ??= new McuFault(McuFaultKind.StartFailed, $"El micro {Reference} no se pudo abrir", _ready.Exception?.InnerException?.Message);
        return _engine is not null && _startFault is null;
    }

    private SharedMemoryMcu? Engine => WaitReady() ? _engine : null;

    private async Task OpenAsync(string? moduleExe, McuOpenOptions options, McuJobObject? job, string appVersion)
    {
        if (moduleExe is null || !File.Exists(moduleExe))
        {
            _startFault = new McuFault(McuFaultKind.StartFailed, "Falta el módulo del ESP32",
                "instálalo o indica su carpeta en Preferencias › Micros y física");
            return;
        }
        if (!File.Exists(options.Flash) || new FileInfo(options.Flash).Length != McuOpenOptions.FlashBytes)
        {
            _startFault = new McuFault(McuFaultKind.StartFailed, $"La imagen de {Reference} no vale", $"«{options.Flash}» debe existir y medir exactamente 4 MiB");
            return;
        }
        try
        {
            using var timeout = new CancellationTokenSource(OpenTimeout);
            var clientOptions = new ModuleClientOptions { App = "unicomp", AppVersion = appVersion, Culture = "es" };
            _process = await ModuleProcess.StartAsync(moduleExe, null, clientOptions, p => job?.TryAssign(p), timeout.Token).ConfigureAwait(false);
            var client = _process.Client;
            client.Log += m => { lock (_log) { _log.Add($"{m.Level}: {m.Text}"); if (_log.Count > 20) _log.RemoveAt(0); } };
            if (client.Module.Id != "unicomp-mcu-esp32" || client.Module.Functions.All(f => f.Id != "open"))
                throw new ModuleProtocolException($"«{client.Module.Id}» no es el módulo del ESP32.");
            _region = client.CreateRegion(CosimLayout.RegionBytes);
            CosimLayout.WriteHeader(_region.GetSpan(0, CosimLayout.RegionBytes));
            string microName = _region.Name + ".m", worldName = _region.Name + ".w";
            _microEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\" + microName);
            _worldEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\" + worldName);
            var forwards = options.NetworkMode == "internet" ? [] : options.ForwardGuestPorts.Select(g => (Host: FreePort(), Guest: g)).ToList();
            ForwardedPort = forwards.FirstOrDefault(f => f.Guest == 3333).Host is int p and > 0 ? p : null;
            GdbPort = options.Debug ? FreePort() : null;
            var result = await client.InvokeAsync("open", OpenParameters(options, _region, microName, worldName, forwards, GdbPort), cancellationToken: timeout.Token).ConfigureAwait(false);
            OpenResult = result.Value;
            // El módulo no es de confianza: cada campo se comprueba con su tipo antes de leerlo.
            if (result.Value is not { ValueKind: JsonValueKind.Object } value
                || !value.TryGetProperty("layoutMinor", out var minor) || minor.ValueKind != JsonValueKind.Number || !minor.TryGetInt32(out int m) || m < 0
                || !value.TryGetProperty("stopGranularityNs", out var g) || g.ValueKind != JsonValueKind.Number || !g.TryGetUInt32(out uint ns) || ns != GranularityNs)
                throw new ModuleProtocolException("El resultado de «open» no cuadra con el layout 1.0 o con el shift pedido.");
            // La vista del archivo proyectado no se mueve: la región vive hasta que el cliente se cierra.
            _engine = new SharedMemoryMcu(Reference, PointerCosimMemory.Of(_region.GetSpan(0, CosimLayout.RegionBytes)), _microEvent, _worldEvent, this, GranularityNs)
            {
                TraceM2W = options.TraceM2W,
                SupportsDebug = m >= CosimLayout.DebugMinor,
                SupportsBusCalls = m >= CosimLayout.BusMinor,
                SupportsNet = m >= CosimLayout.NetMinor,
                SupportsI2cStretch = value.TryGetProperty("i2cStretch", out var stretch) && stretch.ValueKind == JsonValueKind.True,
            };
        }
        catch (ModuleCallException e)
        {
            _startFault = new McuFault(McuFaultKind.StartFailed, $"El micro {Reference} no se pudo abrir ({e.Code})", e.Message);
            Kill();
        }
        catch (Exception e) when (e is ModuleException or OperationCanceledException or IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException
                                       or InvalidOperationException or ArgumentException)
        {
            _startFault = new McuFault(McuFaultKind.StartFailed, $"El micro {Reference} no se pudo abrir", e.Message);
            Kill();
        }
    }

    private static JsonElement OpenParameters(McuOpenOptions o, SharedMemoryRegion region, string microName, string worldName, List<(int Host, int Guest)> forwards, int? gdbPort)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteNumber("layoutMajor", CosimLayout.Major);
            w.WriteNumber("layoutMinor", CosimLayout.Minor);
            w.WriteString("region", region.Name);
            w.WriteNumber("regionBytes", CosimLayout.RegionBytes);
            w.WriteString("eventMicro", microName);
            w.WriteString("eventWorld", worldName);
            w.WriteString("flash", Path.GetFullPath(o.Flash));
            w.WriteNumber("icountShift", o.IcountShift);
            w.WriteString("seed", "0x" + o.Seed.ToString("x16", CultureInfo.InvariantCulture));
            w.WriteString("mac", o.Mac);
            w.WriteNumber("adcVrefMv", o.AdcVrefMv);
            w.WriteNumber("adcNoiseCounts", o.AdcNoiseCounts);
            w.WriteBoolean("traceAdc", o.TraceAdc);
            w.WriteStartObject("network");
            w.WriteString("mode", forwards.Count > 0 && o.NetworkMode == "isolated" ? "forward" : o.NetworkMode);
            if (o.SoftApPassword is { Length: >= 8 and <= 63 } password) w.WriteString("softApPassword", password);
            if (o.WifiSsid is { Length: >= 1 and <= 32 } ssid) w.WriteString("ssid", ssid);
            w.WriteNumber("ackTimeoutMs", Math.Clamp(o.EspNowAckTimeoutMs, 1, 10_000));
            w.WriteStartArray("forwards");
            foreach (var (host, guest) in forwards)
            {
                w.WriteStartObject();
                w.WriteNumber("host", host);
                w.WriteNumber("guest", guest);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
            if (gdbPort is { } port)
            {
                w.WriteStartObject("debug");
                w.WriteNumber("gdbPort", port);
                w.WriteEndObject();
            }
            w.WriteEndObject();
        }
        using var doc = JsonDocument.Parse(buffer.WrittenMemory);
        return doc.RootElement.Clone();
    }

    /// <summary>Un puerto TCP libre de 127.0.0.1 (lo deja libre al volver; QEMU lo toma enseguida).</summary>
    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    // ---------------------------------------------------------------- IMcuEngine

    public ulong ReachedNs => _engine?.ReachedNs ?? 0;
    public ulong DoneRuns => _engine?.DoneRuns ?? 0;
    public McuFault? Fault => _startFault ?? _engine?.Fault;
    public McuCounters Counters => _engine?.Counters ?? default;
    public ulong IdleVirtualNs => _engine?.IdleVirtualNs ?? 0;
    public TimeSpan LastRunWall => _engine?.LastRunWall ?? TimeSpan.Zero;
    public bool SupportsDebug => _engine?.SupportsDebug ?? false;
    public bool Halted => _engine?.Halted ?? false;
    public ulong HaltedNs => _engine?.HaltedNs ?? 0;
    public bool PostDebugBreak(ulong t) => Engine?.PostDebugBreak(t) ?? false;
    public bool PostPinBreaks(ulong t, ulong fall, ulong rise) => Engine?.PostPinBreaks(t, fall, rise) ?? false;

    public bool SupportsBusCalls => _engine?.SupportsBusCalls ?? false;

    public bool SupportsNet => _engine?.SupportsNet ?? false;

    public bool SupportsI2cStretch => _engine?.SupportsI2cStretch ?? false;

    /// <summary>La MAC del Wi-Fi del micro (la de su eFuse).</summary>
    public string? Mac { get; }

    public bool HasNetRoom(int frameBytes) => Engine?.HasNetRoom(frameBytes) ?? false;

    public bool PostNetRx(ulong t, int rssiDbm, ReadOnlySpan<byte> frame) => Engine?.PostNetRx(t, rssiDbm, frame) ?? false;

    public bool PostBusPins(ulong t, uint kind, ulong mask) => Engine?.PostBusPins(t, kind, mask) ?? false;

    /// <summary>El SHA-256 de lo leído de M2W, con <see cref="McuOpenOptions.TraceM2W"/>; null si no.</summary>
    public string? TraceHash => _engine?.TraceHash;

    /// <summary>Cuánto lleva sin latir con una corrida suelta (para ofrecer «Cerrarlo»); se lee desde la interfaz.</summary>
    public TimeSpan Silence => _engine?.Silence ?? TimeSpan.Zero;
    public bool HasRoom(int records) => Engine?.HasRoom(records) ?? false;
    public bool PostPinLevel(ulong t, int gpio, bool level) => Engine?.PostPinLevel(t, gpio, level) ?? false;
    public bool PostEnLevel(ulong t, bool level) => Engine?.PostEnLevel(t, level) ?? false;
    public bool PostUartRx(ulong t, int uart, ReadOnlySpan<byte> bytes) => Engine?.PostUartRx(t, uart, bytes) ?? false;
    public void WriteAnalog(ulong t0Ns, uint dtNs, int count, ReadOnlySpan<int> microvolts) => Engine?.WriteAnalog(t0Ns, dtNs, count, microvolts);
    public void Release(ulong targetNs, CosimLayout.WorldBits flags) => Engine?.Release(targetNs, flags);
    public McuRunEnd? Await(IMcuCallHandler calls) => Engine?.Await(calls);
    public bool ReadOutputs(IMcuOutputSink sink) => Engine?.ReadOutputs(sink) ?? false;

    // ---------------------------------------------------------------- IMcuProcess

    public WaitHandle Exited => ((IAsyncResult?)_process?.Exited)?.AsyncWaitHandle ?? s_never;

    private static readonly ManualResetEvent s_never = new(false);

    public int? ExitCode => _process?.Exited is { IsCompletedSuccessfully: true } t ? t.Result : null;

    /// <summary>Lo último que el módulo dijo por <c>log</c> y, si salió, la cola de su salida de errores.</summary>
    public string ErrorTail
    {
        get
        {
            string stderr = _process?.Client.Completion is { IsFaulted: true } c && c.Exception?.InnerException is ModuleExitedException x ? x.Message : "";
            lock (_log) return string.Join("\n", [.. _log, stderr]).Trim();
        }
    }

    public void Kill() => _process?.Kill();

    private Task? _closing;

    /// <summary>Espera a que el cierre de <see cref="Dispose"/> termine (el proceso salió y soltó la imagen); true si ya está.</summary>
    public bool WaitClosed(TimeSpan timeout)
    {
        try
        {
            return _closing?.Wait(timeout) ?? true;
        }
        catch (AggregateException)
        {
            return true;
        }
    }

    /// <summary>Cierra el micro: <c>shutdown</c> al módulo (que guarda la NVS en la imagen) y, si no sale, se mata; en segundo plano.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _engine?.Dispose();
        _closing = Task.Run(async () =>
        {
            try
            {
                await _ready.ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Trace.WriteLine($"Unicomp: el micro {Reference} falló al abrir: {e.Message}");
            }
            if (_process is { } p) await p.DisposeAsync().ConfigureAwait(false);
            _microEvent?.Dispose();
            _worldEvent?.Dispose();
        });
    }
}
