// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Report;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Agent;

/// <summary>Lo que el despachador necesita de quien lo aloja (proceso sin ventana o la ventana): el documento y el permiso de la persona.</summary>
public sealed class AgentHost
{
    public required Func<EditorSession> Session { get; init; }
    public required AgentPolicy Policy { get; init; }
    public AgentLog? Log { get; init; }

    /// <summary>Permiso para lo irreversible (sobrescribir un archivo, descartar cambios): qué se pide y a qué afecta. Sin él, se niega.</summary>
    public Func<string, IReadOnlyList<string>, Task<bool>> AuthorizeAsync { get; init; } = (_, _) => Task.FromResult(false);

    /// <summary>Tras una orden que editó: la ventana repinta y anota quién fue.</summary>
    public Action<string> Changed { get; init; } = _ => { };

    /// <summary>La persona está en mitad de un diálogo o un arrastre: no se le mueve el documento debajo.</summary>
    public Func<bool> Busy { get; init; } = () => false;

    public Func<bool> HasChanges { get; init; } = () => false;
    public Func<string?> DocumentPath { get; init; } = () => null;
    public Func<string?, Task> NewDocumentAsync { get; init; } = _ => throw new AgentException("invalid_state", "Este anfitrión no crea documentos.");
    public Func<string, Task> OpenAsync { get; init; } = _ => throw new AgentException("invalid_state", "Este anfitrión no abre documentos.");
    /// <summary>El anfitrión ejecuta la comprobación recibida justo antes de escribir y sustituir el destino.</summary>
    public Func<string?, Action<string>?, Task> SaveAsync { get; init; } = (_, _) => throw new AgentException("invalid_state", "Este anfitrión no guarda documentos.");

    public Func<EditorSession, Task<ReportModel>> ReportAsync { get; init; } = session => Task.FromResult(ReportModel.From(session));

    /// <summary>Segundos simulados que admite un <c>sim.advance</c>: la puerta lo baja para no congelar la ventana.</summary>
    public double MaxAdvanceSeconds { get; init; } = 60;

    /// <summary>Todo el proceso en simulación (<c>--simular</c>): cada orden corre como <c>dryRun</c> sobre la misma copia.</summary>
    public bool AlwaysDryRun { get; init; }
}

/// <summary>Una llamada en curso: la sesión sobre la que actúa (la real o la copia de la simulación), sus argumentos y dónde escribe el resultado.</summary>
public sealed class AgentCall(AgentHost host, EditorSession session, JsonElement args, Utf8JsonWriter result, bool dryRun, bool confirm)
{
    public AgentHost Host { get; } = host;
    public EditorSession Session { get; } = session;
    public JsonElement Args { get; } = args;

    /// <summary>Colocado dentro del objeto <c>result</c>: el manejador escribe propiedades.</summary>
    public Utf8JsonWriter Result { get; } = result;

    public bool DryRun { get; } = dryRun;
    public bool Confirm { get; } = confirm;

    public bool Has(string name) => Args.ValueKind == JsonValueKind.Object && Args.TryGetProperty(name, out JsonElement value) && value.ValueKind != JsonValueKind.Null;

    public string Text(string name) => Args.GetProperty(name).GetString()!;
    public string? TextOrNull(string name) => Has(name) ? Text(name) : null;
    public double Number(string name) =>
        Args.GetProperty(name).GetDouble() is var number && double.IsFinite(number) && float.IsFinite((float)number)
            ? number : throw new AgentException("bad_args", $"«{name}» debe ser un número finito.");
    public double? NumberOrNull(string name) => Has(name) ? Number(name) : null;
    public int Whole(string name, int fallback) => Has(name) ? Args.GetProperty(name).GetInt32() : fallback;
    public bool Flag(string name) => Has(name) && Args.GetProperty(name).GetBoolean();

    /// <summary>
    /// Escribe el archivo de una orden. Sin <c>path</c> no toca disco: devuelve el texto. Sobrescribir es irreversible: pide
    /// <c>confirm</c> en la petición y además el permiso del anfitrión. En simulación solo dice lo que haría.
    /// </summary>
    public async Task WriteFileAsync(string text, params string[] extensions)
    {
        byte[] bytes = new UTF8Encoding(false).GetBytes(text);
        Result.WriteString("sha256", Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)));
        if (!Has("path"))
        {
            Result.WriteString("text", text);
            return;
        }

        string full = Host.Policy.Resolve(Text("path"), extensions);
        bool exists = File.Exists(full);
        if (exists) await AuthorizeAsync("sobrescribir", [full]).ConfigureAwait(true);
        Result.WriteString("path", full);
        Result.WriteNumber("bytes", bytes.Length);
        if (DryRun)
        {
            Result.WriteBoolean("wouldWrite", true);
            Result.WriteBoolean("exists", exists);
            return;
        }

        Host.Policy.Write(full, bytes, overwrite: exists);
    }

    /// <summary>Nivel 2 de confirmación: <c>confirm</c> en la petición y el sí del anfitrión. Un agente no se confirma a sí mismo.</summary>
    public async Task AuthorizeAsync(string what, IReadOnlyList<string> affects)
    {
        void Detail(Utf8JsonWriter w, string needs)
        {
            w.WriteString("needs", needs);
            w.WriteStartArray("affects");
            foreach (string a in affects) w.WriteStringValue(a);
            w.WriteEndArray();
        }

        if (!Confirm) throw new AgentException("confirmation_required", $"Hace falta confirmar para {what}: repite con confirm.", w => Detail(w, "host"));
        // En simulación no se molesta a la persona: se informa de que haría falta su permiso.
        if (DryRun) return;
        if (!await Host.AuthorizeAsync(what, affects).ConfigureAwait(true)) throw new AgentException("confirmation_denied", $"No se permitió {what}.", w => Detail(w, "host"));
    }
}

/// <summary>
/// Entrada única de la API para agentes: una línea JSON de petición, una de respuesta. La usan <c>--cli</c>, <c>--mcp</c> y la
/// puerta de la app. Orden fijo de comprobaciones: tamaño, versión, orden, argumentos, ocupado, confirmación, registro, ejecución.
/// </summary>
public sealed class AgentDispatcher(AgentHost host, ComponentCatalog catalog)
{
    public const int Version = 1;
    public const string SchemaVersion = "1.0";
    public const int MaxLineBytes = 1024 * 1024;
    public const int MaxBatch = 500;
    private static readonly JsonDocumentOptions Parsing = new() { MaxDepth = 32 };
    private static readonly JsonElement NoArgs = JsonDocument.Parse("{}").RootElement.Clone();
    private EditorSession? _rehearsal;
    private readonly List<object> _own = [];
    private readonly List<object> _ownUndone = [];

    /// <summary>El montaje que abrió el agente con <c>project.open</c>: guardarlo encima sin ruta también es sobrescribir.</summary>
    public string? OpenedPath { get; set; }

    /// <summary>¿El paso de arriba del historial lo empujó este agente? Deshacer lo de la persona pide su permiso.</summary>
    internal bool OwnsTop(EditHistory history) => history.Top is { } top && _own.Exists(o => ReferenceEquals(o, top));

    /// <summary>El paso propio de arriba se va a deshacer: si se rehace, vuelve a ser propio.</summary>
    internal void ForgetOwn(EditHistory history)
    {
        if (history.Top is not { } top || _own.RemoveAll(o => ReferenceEquals(o, top)) == 0) return;
        _ownUndone.Add(top);
        if (_ownUndone.Count > 1000) _ownUndone.RemoveAt(0);
    }

    /// <summary>Tras rehacer: el paso de arriba solo es del agente si fue él quien lo deshizo.</summary>
    internal void OwnRedone(EditHistory history)
    {
        if (history.Top is { } top && _ownUndone.RemoveAll(o => ReferenceEquals(o, top)) > 0) _own.Add(top);
    }

    internal void Own(EditHistory history)
    {
        if (history.Top is not { } top) return;
        _own.Add(top);
        if (_own.Count > 1000) _own.RemoveAt(0);
    }

    public AgentHost Host { get; } = host;

    public async Task<string> ExecuteAsync(string line, string origin)
    {
        ArgumentNullException.ThrowIfNull(line);
        var clock = Stopwatch.StartNew();
        JsonElement id = default;
        string order = "";
        JsonElement args = NoArgs;
        bool dryRun = Host.AlwaysDryRun;
        var buffer = new ArrayBufferWriter<byte>();
        string code = "ok";
        AgentException? failure = null;
        JsonDocument? document = null;
        try
        {
            if (Encoding.UTF8.GetByteCount(line) > MaxLineBytes) throw new AgentException("bad_request", "La petición pasa de 1 MiB.");
            try
            {
                document = JsonDocument.Parse(line, Parsing);
            }
            catch (JsonException)
            {
                throw new AgentException("bad_request", "La petición no es JSON válido.");
            }

            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new AgentException("bad_request", "La petición debe ser un objeto JSON.");
            if (root.TryGetProperty("id", out JsonElement given) && given.ValueKind is JsonValueKind.String or JsonValueKind.Number) id = given;
            if (!root.TryGetProperty("v", out JsonElement v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out int version) || version != Version)
                throw new AgentException("unsupported_version", $"Esta app habla la versión {Version} del esquema.");
            if (!root.TryGetProperty("op", out JsonElement op) || op.ValueKind != JsonValueKind.String) throw new AgentException("bad_request", "Falta «op».");
            order = op.GetString()!;
            if (root.TryGetProperty("args", out JsonElement a)) args = a;
            dryRun |= IsTrue(root, "dryRun");
            bool confirm = IsTrue(root, "confirm");
            foreach (JsonProperty p in root.EnumerateObject())
            {
                if (p.Name is not ("v" or "id" or "op" or "args" or "dryRun" or "confirm")) throw new AgentException("bad_request", $"Campo desconocido: {p.Name}");
            }

            OrderSpec spec = AgentOrders.Find(order) ?? throw new AgentException("unknown_order", $"Orden desconocida: {order}");
            AgentOrders.Validate(spec, args);
            bool mutates = (spec.Flags & (OrderTraits.Edits | OrderTraits.WritesFile | OrderTraits.DiscardsDocument)) != 0 && !dryRun;
            if (mutates && Host.Busy()) throw new AgentException("busy", "La persona está en mitad de una acción: reintenta en un momento.");
            if ((spec.Flags & OrderTraits.Deletes) != 0 && !confirm) throw ConfirmFirst(order);
            if (mutates)
            {
                try
                {
                    Host.Log?.Append(origin, order, args, dryRun, "start", 0);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException or InvalidOperationException)
                {
                    throw new AgentException("log_failed", "No se puede escribir el registro de llamadas: la orden no se ejecuta.");
                }
            }

            using (var w = new Utf8JsonWriter(buffer))
            {
                w.WriteStartObject();
                w.WriteNumber("v", Version);
                if (id.ValueKind != JsonValueKind.Undefined)
                {
                    w.WritePropertyName("id");
                    id.WriteTo(w);
                }

                w.WriteBoolean("ok", true);
                w.WriteStartObject("result");
                EditorSession session = dryRun ? Rehearsal() : Host.Session();
                // El giro o el estímulo que la persona tiene a medias entra antes al historial, como paso suyo:
                // si no, la orden lo confirmaría por dentro y el agente lo contaría (o lo desharía) como propio.
                if (!dryRun && (spec.Flags & OrderTraits.Edits) != 0)
                {
                    session.CommitTurn();
                    session.CommitStimulus();
                }

                object? topBefore = session.Views.History.Top;
                var call = new AgentCall(Host, session, args, w, dryRun, confirm);
                if (spec.RunAsync is { } runAsync) await runAsync(call, this).ConfigureAwait(true);
                else spec.Run!(call, this);
                if (dryRun) w.WriteBoolean("dryRun", true);
                w.WriteEndObject();
                // Tras RunAsync la sesión del anfitrión puede ser otra (project.new, project.open).
                session = dryRun ? Rehearsal() : Host.Session();
                if (!dryRun && (spec.Flags & OrderTraits.DiscardsDocument) != 0)
                {
                    _own.Clear();
                    _ownUndone.Clear();
                }

                if ((spec.Flags & OrderTraits.Edits) != 0)
                {
                    if (!dryRun && order is not ("edit.undo" or "edit.redo") && !ReferenceEquals(session.Views.History.Top, topBefore)) Own(session.Views.History);
                    session.ViewsChanged();
                    await session.Analysis.ConfigureAwait(true);
                    if (!dryRun)
                    {
                        if (session.Views.History.UndoLabel is { } undo) w.WriteString("undo", undo);
                        Host.Changed(order);
                    }
                }

                // Una copia de simulación por orden, salvo en --simular, que ensaya la secuencia entera.
                if (dryRun && !Host.AlwaysDryRun) _rehearsal = null;
                WriteState(w, Host.Session());
                w.WriteEndObject();
            }
        }
        catch (AgentException ex)
        {
            failure = ex;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            failure = new AgentException("io_error", ex.Message);
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or ArgumentException or FormatException or JsonException)
        {
            // El núcleo rechaza así una edición imposible (referencia que no existe, hueco ocupado): el documento queda como estaba.
            failure = new AgentException(ex is KeyNotFoundException ? "not_found" : "invalid_state", ex.Message);
        }
#pragma warning disable CA1031 // Frontera con el agente: nada de lo que mande puede tumbar el proceso ni dejar la llamada sin respuesta ni registro.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            failure = new AgentException("internal", ex.Message);
        }

        if (failure is not null)
        {
            code = failure.Code;
            if (Host.AlwaysDryRun is false) _rehearsal = null;
            buffer.ResetWrittenCount();
            using var w = new Utf8JsonWriter(buffer);
            w.WriteStartObject();
            w.WriteNumber("v", Version);
            if (id.ValueKind != JsonValueKind.Undefined)
            {
                w.WritePropertyName("id");
                id.WriteTo(w);
            }

            w.WriteBoolean("ok", false);
            w.WriteStartObject("error");
            w.WriteString("code", failure.Code);
            w.WriteString("message", failure.Message);
            if (failure.Detail is { } detail)
            {
                w.WriteStartObject("detail");
                detail(w);
                w.WriteEndObject();
            }

            w.WriteEndObject();
            w.WriteEndObject();
        }

        string response = Encoding.UTF8.GetString(buffer.WrittenSpan);
        try
        {
            Host.Log?.Append(origin, order, args, dryRun, code, clock.ElapsedMilliseconds);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException or InvalidOperationException)
        {
            // Si cambió algo, queda la intención; una consulta puede quedar sin rastro.
        }

        document?.Dispose();
        return response;
    }

    internal static AgentException ConfirmFirst(string order) =>
        new("confirmation_required", $"«{order}» borra: repite con confirm.", w => w.WriteString("needs", "confirm"));

    private static bool IsTrue(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out JsonElement value)) return false;
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new AgentException("bad_request", $"«{name}» debe ser true o false."),
        };
    }

    /// <summary>Copia desechable del documento para <c>dryRun</c>: la sesión real no cambia de versión ni de historial.</summary>
    private EditorSession Rehearsal() =>
        _rehearsal ??= new EditorSession(catalog, AssemblyJson.Read(AssemblyJson.Write(Host.Session().Views.Assembly)));

    private void WriteState(Utf8JsonWriter w, EditorSession session)
    {
        w.WriteStartObject("state");
        w.WriteNumber("revision", session.Revision);
        w.WriteBoolean("hasChanges", Host.HasChanges());
        w.WriteBoolean("canUndo", session.Views.History.CanUndo);
        w.WriteBoolean("canRedo", session.Views.History.CanRedo);
        w.WriteEndObject();
    }
}
