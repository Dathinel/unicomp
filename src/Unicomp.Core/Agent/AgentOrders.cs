// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Unicomp.Core.Bom;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Nets;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Agent;

[Flags]
public enum OrderTraits
{
    None = 0,

    /// <summary>Cambia el documento con un paso de deshacer.</summary>
    Edits = 1,
    ReadsFile = 2,
    WritesFile = 4,

    /// <summary>Quita algo del documento (se deshace): pide <c>confirm</c> en la petición.</summary>
    Deletes = 8,

    /// <summary>Puede descartar cambios sin guardar: irreversible, pide además el permiso del anfitrión.</summary>
    DiscardsDocument = 16,
}

public enum ArgKind { Text, Number, Whole, Boolean, Array, Map, Any }

public sealed record ArgSpec(string Name, ArgKind Kind, bool Required = false, string Summary = "");

/// <summary>Una orden del esquema. De esta tabla salen <c>schema</c>, las herramientas de MCP y la tabla de docs\api-agentes.md.</summary>
public sealed record OrderSpec(string Name, string Summary, OrderTraits Flags, ArgSpec[] Args,
    Action<AgentCall, AgentDispatcher>? Run = null, Func<AgentCall, AgentDispatcher, Task>? RunAsync = null, string Since = "1.0");

/// <summary>
/// Tabla cerrada de órdenes: lo que no está aquí no existe para un agente. Cada manejador traduce JSON a un método que ya usa la
/// interfaz (<c>CircuitViews</c>, <c>EditorSession</c>, exportadores); ninguno lanza procesos, compila ni toca los ajustes.
/// </summary>
public static partial class AgentOrders
{
    private static readonly ArgSpec Path = new("path", ArgKind.Text, Summary: "Ruta completa dentro de una carpeta autorizada; sin ella, el texto vuelve en la respuesta.");

    public static IReadOnlyList<OrderSpec> All { get; } = Build();

    private static readonly Dictionary<string, OrderSpec> ByName = All.ToDictionary(o => o.Name, StringComparer.Ordinal);

    public static OrderSpec? Find(string name) => ByName.GetValueOrDefault(name);

    private static OrderSpec[] Build() =>
    [
        new("schema", "Versión del esquema y tabla de órdenes.", OrderTraits.None, [], Schema),
        new("status", "Documento abierto, cambios sin guardar, deshacer y recuentos.", OrderTraits.None, [], Status),
        new("catalog.search", "Busca definiciones del catálogo.", OrderTraits.None, [new("text", ArgKind.Text), new("limit", ArgKind.Whole)], CatalogSearch),
        new("catalog.get", "Definición completa del catálogo.", OrderTraits.None, [new("id", ArgKind.Text, true)], CatalogGet),
        new("project.info", "Datos y conexiones del montaje.", OrderTraits.None, [], ProjectInfo),
        new("warnings.list", "Avisos del montaje.", OrderTraits.None, [], WarningsList),
        new("project.new", "Crea un montaje vacío.", OrderTraits.DiscardsDocument, [new("board", ArgKind.Text)], RunAsync: ProjectNew),
        new("project.open", "Abre un montaje.", OrderTraits.ReadsFile | OrderTraits.DiscardsDocument, [new("path", ArgKind.Text, true)], RunAsync: ProjectOpen),
        new("project.save", "Guarda el montaje.", OrderTraits.WritesFile, [Path], RunAsync: ProjectSave),
        new("project.setInfo", "Datos del montaje y del informe.", OrderTraits.Edits,
            [new("name", ArgKind.Text), new("student", ArgKind.Text), new("subject", ArgKind.Text), new("notes", ArgKind.Text), new("date", ArgKind.Text)], ProjectSetInfo),
        new("board.add", "Añade una protoboard.", OrderTraits.Edits, [new("kind", ArgKind.Text, true), new("splitRails", ArgKind.Boolean)], BoardAdd),
        new("board.remove", "Quita una protoboard vacía.", OrderTraits.Edits | OrderTraits.Deletes, [new("index", ArgKind.Whole, true)], BoardRemove),
        new("project.fingerprint", "Huella SHA-256 del montaje con los Uid normalizados: igual entre corridas.", OrderTraits.None, [], Fingerprint),
        new("component.add", "Coloca una pieza del catálogo en un hueco o suelta en la mesa.", OrderTraits.Edits,
        [
            new("definition", ArgKind.Text, true, "Id del catálogo."), new("reference", ArgKind.Text, Summary: "Referencia propia (RT1); si no, la asigna la app."),
            new("value", ArgKind.Any, Summary: "Número o texto con unidad («4k7»)."), new("hole", ArgKind.Text, Summary: "Hueco de anclaje («c10», «top+5», «2:j30»)."),
            new("rotation", ArgKind.Number, Summary: "Grados."), new("free", ArgKind.Array, Summary: "Posición suelta [x,y,z] en metros."), new("legSpan", ArgKind.Whole),
        ], ComponentAdd),
        new("component.remove", "Quita piezas con sus cables.", OrderTraits.Edits | OrderTraits.Deletes, [new("references", ArgKind.Array, true)], ComponentRemove),
        new("component.place", "Mueve una pieza.", OrderTraits.Edits,
            [new("reference", ArgKind.Text, true), new("hole", ArgKind.Text), new("free", ArgKind.Array), new("rotation", ArgKind.Number)], ComponentPlace),
        new("component.set", "Edita las propiedades de una pieza.", OrderTraits.Edits,
            [new("reference", ArgKind.Text, true), new("value", ArgKind.Any), new("newReference", ArgKind.Text), new("closed", ArgKind.Boolean),
             new("position", ArgKind.Number), new("stimulus", ArgKind.Number), new("notes", ArgKind.Text), new("legSpan", ArgKind.Whole)], ComponentSet),
        new("component.replace", "Cambia el modelo de una pieza.", OrderTraits.Edits,
            [new("reference", ArgKind.Text, true), new("definition", ArgKind.Text, true)], ComponentReplace),
        new("wire.connect", "Tiende un cable entre dos terminales (pin «R1.1» o hueco «c10»).", OrderTraits.Edits,
            [new("a", ArgKind.Text, true), new("b", ArgKind.Text, true), new("color", ArgKind.Text), new("shape", ArgKind.Text)], WireConnect),
        new("wire.remove", "Quita un cable del montaje.", OrderTraits.Edits | OrderTraits.Deletes, [new("id", ArgKind.Text, true)], WireRemove),
        new("wire.set", "Color y forma de un cable.", OrderTraits.Edits, [new("id", ArgKind.Text, true), new("color", ArgKind.Text), new("shape", ArgKind.Text)], WireSet),
        new("schematic.arrange", "Ordena el esquema.", OrderTraits.Edits, [new("all", ArgKind.Boolean)], SchematicArrange),
        new("sim.reset", "Reinicia la simulación.", OrderTraits.None, [], (c, _) => { NoMicros(c); c.Session.Live.Reset(); }),
        new("sim.advance", "Avanza la simulación pausada.", OrderTraits.None, [new("seconds", ArgKind.Number, true)], SimAdvance),
        new("sim.read", "Tensiones de los pines.", OrderTraits.None, [new("pins", ArgKind.Array, true)], SimRead),
        new("meter.read", "Mide entre terminales.", OrderTraits.None, [new("function", ArgKind.Text, true), new("a", ArgKind.Text, true), new("b", ArgKind.Text)], MeterRead),
        new("measurement.note", "Anota la medida actual.", OrderTraits.Edits, [new("label", ArgKind.Text, true)], MeasurementNote),
        new("edit.undo", "Deshace pasos del agente; los de la persona piden confirm y su permiso.", OrderTraits.Edits, [new("count", ArgKind.Whole)], RunAsync: UndoAsync),
        new("edit.redo", "Rehace pasos.", OrderTraits.Edits, [new("count", ArgKind.Whole)], Redo),
        new("batch", "Varias órdenes de edición como un solo paso de deshacer; si una falla, no queda ninguna.", OrderTraits.Edits,
            [new("label", ArgKind.Text, true), new("orders", ArgKind.Array, true)], Batch),
        new("bom.get", "Lista de materiales.", OrderTraits.None, [], BomGet),
        new("export.report", "Informe HTML autocontenido.", OrderTraits.WritesFile, [Path], RunAsync: ExportReport),
        new("export.bom", "Lista de materiales en CSV.", OrderTraits.WritesFile, [Path], RunAsync: (c, _) => c.WriteFileAsync(BillOfMaterials.Csv(Bom(c)), ".csv")),
        new("export.schematic", "Esquema en SVG.", OrderTraits.WritesFile, [Path], RunAsync: ExportSchematic),
        new("export.spice", "Circuito en SPICE.", OrderTraits.WritesFile, [Path], RunAsync: ExportSpice),
        new("export.measurements", "Medidas en CSV.", OrderTraits.WritesFile, [Path], RunAsync: ExportMeasurements),
    ];

    /// <summary>Argumentos estrictos: una propiedad desconocida o de otro tipo es <c>bad_args</c>, no se ignora.</summary>
    public static void Validate(OrderSpec spec, JsonElement args)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (args.ValueKind != JsonValueKind.Object) throw new AgentException("bad_args", "«args» debe ser un objeto.");
        foreach (JsonProperty p in args.EnumerateObject())
        {
            ArgSpec arg = Array.Find(spec.Args, a => a.Name == p.Name) ?? throw new AgentException("bad_args", $"«{spec.Name}» no admite «{p.Name}».");
            bool fits = p.Value.ValueKind switch
            {
                JsonValueKind.Null => !arg.Required,
                JsonValueKind.String => arg.Kind is ArgKind.Text or ArgKind.Any,
                JsonValueKind.Number => arg.Kind is ArgKind.Number or ArgKind.Any || arg.Kind == ArgKind.Whole && p.Value.TryGetInt32(out _),
                JsonValueKind.True or JsonValueKind.False => arg.Kind is ArgKind.Boolean or ArgKind.Any,
                JsonValueKind.Array => arg.Kind is ArgKind.Array or ArgKind.Any,
                JsonValueKind.Object => arg.Kind is ArgKind.Map or ArgKind.Any,
                _ => false,
            };
            if (!fits) throw new AgentException("bad_args", $"«{p.Name}» de «{spec.Name}» no es del tipo esperado ({arg.Kind}).");
        }

        foreach (ArgSpec arg in spec.Args)
        {
            if (arg.Required && !args.TryGetProperty(arg.Name, out _)) throw new AgentException("bad_args", $"A «{spec.Name}» le falta «{arg.Name}».");
        }
    }

    // --- Lectura de referencias --------------------------------------------------------------------------------------------

    internal static Hole HoleOf(string text) =>
        Hole.TryParse(text, out Hole hole) ? hole : throw new AgentException("bad_args", $"«{text}» no es un hueco («c10», «top+5», «2:j30»).");

    /// <summary>Un pin «R1.GPIO32» si la referencia existe; si no, un hueco.</summary>
    internal static Terminal TerminalOf(EditorSession session, string text)
    {
        int dot = text.IndexOf('.', StringComparison.Ordinal);
        if (dot > 0 && session.Views.Circuit.Components.Any(c => c.Reference == text[..dot]))
        {
            // El nombre canónico del pin, y solo si la pieza lo tiene: un pin inventado se guardaría y rompería todo lo que lo resuelve después.
            var pin = session.Definition(text[..dot])?.Pins.FirstOrDefault(p => p.Matches(text[(dot + 1)..])) ?? throw AgentException.NotFound("pin", text);
            return Terminal.Of(new PinRef(text[..dot], pin.Name));
        }

        if (Hole.TryParse(text, out Hole hole)) return Terminal.Of(hole);
        throw AgentException.NotFound(dot > 0 ? "component" : "hole", text);
    }

    internal static double? ValueOf(AgentCall call, string name)
    {
        if (!call.Has(name)) return null;
        JsonElement value = call.Args.GetProperty(name);
        if (value.ValueKind == JsonValueKind.Number && value.GetDouble() is var number && double.IsFinite(number) && number > 0) return number;
        if (value.ValueKind == JsonValueKind.String && UnitValue.TryParse(value.GetString(), out double parsed) && double.IsFinite(parsed)) return parsed;
        throw new AgentException("bad_args", $"«{name}» debe ser un número positivo o un texto con unidad («4k7»).");
    }

    internal static string Existing(EditorSession session, string reference) =>
        session.Views.Circuit.Components.Any(c => c.Reference == reference) ? reference : throw AgentException.NotFound("component", reference);

    // --- Órdenes -----------------------------------------------------------------------------------------------------------

    private static void Schema(AgentCall call, AgentDispatcher dispatcher)
    {
        Utf8JsonWriter w = call.Result;
        w.WriteString("version", AgentDispatcher.SchemaVersion);
        w.WriteStartArray("orders");
        foreach (OrderSpec o in All)
        {
            w.WriteStartObject();
            w.WriteString("name", o.Name);
            w.WriteString("since", o.Since);
            w.WriteString("summary", o.Summary);
            w.WriteBoolean("edits", (o.Flags & OrderTraits.Edits) != 0);
            w.WriteBoolean("confirm", (o.Flags & (OrderTraits.Deletes | OrderTraits.DiscardsDocument)) != 0);
            WriteArgs(w, o);
            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    /// <summary>Los argumentos como JSON Schema: lo mismo sirve a <c>schema</c> y al <c>inputSchema</c> de MCP.</summary>
    public static void WriteArgs(Utf8JsonWriter w, OrderSpec order, string property = "args", bool callOptions = false)
    {
        ArgumentNullException.ThrowIfNull(w);
        ArgumentNullException.ThrowIfNull(order);
        w.WriteStartObject(property);
        w.WriteString("type", "object");
        w.WriteStartObject("properties");
        foreach (ArgSpec a in order.Args)
        {
            w.WriteStartObject(a.Name);
            if (a.Kind != ArgKind.Any)
            {
                w.WriteString("type", a.Kind switch
                {
                    ArgKind.Text => "string", ArgKind.Number => "number", ArgKind.Whole => "integer",
                    ArgKind.Boolean => "boolean", ArgKind.Array => "array", _ => "object",
                });
            }

            if (a.Summary.Length > 0) w.WriteString("description", a.Summary);
            w.WriteEndObject();
        }

        if (callOptions)
        {
            // En MCP las opciones de la llamada viajan junto a los argumentos.
            foreach ((string name, string summary) in new[] { ("dryRun", "Simula: dice lo que haría sin cambiar nada."), ("confirm", "Confirma una orden que borra o sobrescribe.") })
            {
                w.WriteStartObject(name);
                w.WriteString("type", "boolean");
                w.WriteString("description", summary);
                w.WriteEndObject();
            }
        }

        w.WriteEndObject();
        w.WriteStartArray("required");
        foreach (ArgSpec a in order.Args.Where(a => a.Required)) w.WriteStringValue(a.Name);
        w.WriteEndArray();
        w.WriteBoolean("additionalProperties", false);
        w.WriteEndObject();
    }

    private static void Status(AgentCall call, AgentDispatcher dispatcher)
    {
        Utf8JsonWriter w = call.Result;
        EditorSession s = call.Session;
        if (call.Host.DocumentPath() is { } path) w.WriteString("path", path);
        w.WriteString("name", s.Views.Circuit.Name);
        w.WriteNumber("components", s.Views.Circuit.Components.Count);
        w.WriteNumber("wires", s.Views.Layout.Wires.Count);
        w.WriteNumber("warnings", s.AllWarnings.Count);
        if (s.Views.History.UndoLabel is { } undo) w.WriteString("undoLabel", undo);
        if (s.Views.History.RedoLabel is { } redo) w.WriteString("redoLabel", redo);
        w.WriteBoolean("simulating", s.Live.Running);
        w.WriteStartArray("folders");
        foreach (string f in call.Host.Policy.Folders) w.WriteStringValue(f);
        w.WriteEndArray();
    }

    // El núcleo acepta cualquier texto como referencia; por la API no entra uno con puntos (rompería «R1.pin»), saltos de línea ni kilómetros.
    [GeneratedRegex(@"^\p{L}[\p{L}\p{Nd}_]{0,31}\z")]
    internal static partial Regex ReferencePattern();

    [GeneratedRegex("\"uid\": *\"([^\"]+)\"")]
    private static partial Regex UidPattern();

    /// <summary>SHA-256 del <c>montaje.json</c> canónico con cada Uid (aleatorio al colocar) cambiado por su ordinal de aparición.</summary>
    public static string FingerprintOf(Assembly assembly)
    {
        string json = AssemblyJson.Write(assembly);
        int next = 0;
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match m in UidPattern().Matches(json)) seen.TryAdd(m.Groups[1].Value, $"u{next++}");
        // Los más largos primero: un Uid que fuera prefijo de otro no lo parte.
        foreach ((string uid, string ordinal) in seen.OrderByDescending(p => p.Key.Length)) json = json.Replace($"\"{uid}\"", $"\"{ordinal}\"", StringComparison.Ordinal);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }

    private static void Fingerprint(AgentCall call, AgentDispatcher dispatcher)
    {
        // Guardar materializa el esquema pendiente: la huella lo hace igual, o cambiaría al guardar y abrir.
        _ = call.Session.Views.Schematic;
        call.Result.WriteString("sha256", FingerprintOf(call.Session.Views.Assembly));
    }

    private static void ComponentAdd(AgentCall call, AgentDispatcher dispatcher)
    {
        var views = call.Session.Views;
        string definition = call.Text("definition");
        if (views.Catalog.Find(definition) is null) throw AgentException.NotFound("definition", definition);
        Hole? hole = call.TextOrNull("hole") is { } h ? HoleOf(h) : null;
        Vector3? free = null;
        if (call.Has("free")) free = FreeOf(call);

        string? wanted = call.TextOrNull("reference");
        if (wanted is not null && !ReferencePattern().IsMatch(wanted)) throw new AgentException("bad_args", "Una referencia es una letra seguida de hasta 31 letras, cifras o «_».");
        if (wanted is not null && views.Circuit.Components.Any(c => c.Reference == wanted)) throw new AgentException("invalid_state", $"Ya existe {wanted}.");
        string reference = "";
        // Colocar y renombrar son un solo paso de deshacer.
        views.Group($"colocar {wanted ?? definition}", () =>
        {
            reference = views.AddComponent(definition, anchor3D: hole, value: ValueOf(call, "value"), rotation3D: (float)(call.NumberOrNull("rotation") ?? 0), free3D: free,
                legSpan: call.Has("legSpan") ? call.Whole("legSpan", 0) : null);
            if (wanted is not null && wanted != reference)
            {
                if (!views.SetReference(reference, wanted)) throw new AgentException("bad_args", $"«{wanted}» no vale como referencia.");
                reference = wanted;
            }
        });
        call.Result.WriteString("reference", reference);
    }

    private static void ComponentRemove(AgentCall call, AgentDispatcher dispatcher)
    {
        string[] references = [.. call.Args.GetProperty("references").EnumerateArray().Select(r => Existing(call.Session, r.GetString() ?? ""))];
        call.Session.Views.RemoveComponents(references);
        call.Result.WriteNumber("removed", references.Length);
    }

    private static void WireConnect(AgentCall call, AgentDispatcher dispatcher)
    {
        var views = call.Session.Views;
        var before = views.Layout.Wires.Select(w => w.Id).ToHashSet(StringComparer.Ordinal);
        views.Connect3D(TerminalOf(call.Session, call.Text("a")), TerminalOf(call.Session, call.Text("b")), call.TextOrNull("color"), ShapeOf(call));
        if (views.Layout.Wires.FirstOrDefault(w => !before.Contains(w.Id)) is { } wire) call.Result.WriteString("id", wire.Id);
    }

    private static async Task UndoAsync(AgentCall call, AgentDispatcher dispatcher)
    {
        int count = Math.Clamp(call.Whole("count", 1), 1, 100), done = 0;
        var history = call.Session.Views.History;
        // En simulación se deshace sobre la copia: no hay nada de la persona que perder.
        bool allowed = call.DryRun;
        for (; done < count && history.CanUndo; done++)
        {
            if (!allowed && !dispatcher.OwnsTop(history))
            {
                // Un paso de la persona: con la siguiente edición ya no podría rehacerlo. Lo propio ya deshecho se queda deshecho.
                if (done > 0) break;
                await call.AuthorizeAsync($"deshacer hasta {count} pasos que no hizo el agente, empezando por", [history.UndoLabel ?? ""]).ConfigureAwait(true);
                allowed = true;
            }

            if (!call.DryRun) dispatcher.ForgetOwn(history);
            call.Session.Undo();
        }

        call.Result.WriteNumber("done", done);
    }

    private static void Redo(AgentCall call, AgentDispatcher dispatcher)
    {
        int count = Math.Clamp(call.Whole("count", 1), 1, 100), done = 0;
        var history = call.Session.Views.History;
        for (; done < count && history.CanRedo; done++)
        {
            object? before = history.Top;
            call.Session.Redo();
            if (ReferenceEquals(history.Top, before)) break;
            if (!call.DryRun) dispatcher.OwnRedone(history);
        }

        call.Result.WriteNumber("done", done);
    }

    private static void Batch(AgentCall call, AgentDispatcher dispatcher)
    {
        JsonElement orders = call.Args.GetProperty("orders");
        if (orders.GetArrayLength() > AgentDispatcher.MaxBatch) throw new AgentException("limit", $"Un lote admite hasta {AgentDispatcher.MaxBatch} órdenes.");
        var steps = new List<(OrderSpec Spec, JsonElement Args)>();
        foreach (JsonElement item in orders.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("op", out JsonElement op) || op.ValueKind != JsonValueKind.String)
                throw new AgentException("bad_args", "Cada orden del lote es {\"op\":…,\"args\":{…}}.");
            if (item.EnumerateObject().Any(p => p.Name is not ("op" or "args"))) throw new AgentException("bad_args", "Cada orden del lote es {\"op\":…,\"args\":{…}}.");
            OrderSpec spec = Find(op.GetString()!) ?? throw new AgentException("unknown_order", $"Orden desconocida: {op.GetString()}");
            // Solo ediciones síncronas del documento: ni archivos, ni deshacer, ni otro lote dentro del grupo.
            if (spec.Run is null || spec.Flags != OrderTraits.Edits && spec.Flags != (OrderTraits.Edits | OrderTraits.Deletes) || spec.Name is "batch" or "edit.undo" or "edit.redo" or "project.setInfo")
                throw new AgentException("bad_args", $"«{spec.Name}» no puede ir en un lote.");
            if ((spec.Flags & OrderTraits.Deletes) != 0 && !call.Confirm) throw AgentDispatcher.ConfirmFirst(spec.Name);
            JsonElement args = item.TryGetProperty("args", out JsonElement a) ? a : default;
            if (args.ValueKind == JsonValueKind.Undefined) args = JsonDocument.Parse("{}").RootElement;
            Validate(spec, args);
            steps.Add((spec, args));
        }

        int index = 0;
        var results = new System.Buffers.ArrayBufferWriter<byte>();
        try
        {
            using var w = new Utf8JsonWriter(results);
            w.WriteStartArray();
            call.Session.Views.Group(call.Text("label"), () =>
            {
                for (; index < steps.Count; index++)
                {
                    w.WriteStartObject();
                    steps[index].Spec.Run!(new AgentCall(call.Host, call.Session, steps[index].Args, w, call.DryRun, call.Confirm), dispatcher);
                    w.WriteEndObject();
                }
            });
            w.WriteEndArray();
        }
        catch (Exception ex) when (ex is AgentException or KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            int failed = index;
            string code = ex is AgentException agent ? agent.Code : ex is KeyNotFoundException ? "not_found" : "invalid_state";
            throw new AgentException(code, $"Lote deshecho: falló la orden {failed} ({steps[failed].Spec.Name}): {ex.Message}", w => w.WriteNumber("index", failed));
        }

        call.Result.WritePropertyName("results");
        call.Result.WriteRawValue(results.WrittenSpan);
    }

    private static BomList Bom(AgentCall call) => BillOfMaterials.Build(call.Session.Views.Circuit, call.Session.Views.Layout, call.Session.Views.Catalog);

    private static void BomGet(AgentCall call, AgentDispatcher dispatcher) => call.Result.WriteString("csv", BillOfMaterials.Csv(Bom(call)));
}
