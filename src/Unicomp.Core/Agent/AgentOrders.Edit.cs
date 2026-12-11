// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using Unicomp.Core.Geometry;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;

namespace Unicomp.Core.Agent;

public static partial class AgentOrders
{
    private static BreadboardKind BoardKind(string text) => text switch
    {
        "400" => BreadboardKind.Points400,
        "830" => BreadboardKind.Points830,
        _ => throw new AgentException("bad_args", "La placa debe ser «400» o «830»."),
    };

    private static Vector3 FreeOf(AgentCall call)
    {
        JsonElement free = call.Args.GetProperty("free");
        if (free.GetArrayLength() != 3 || free.EnumerateArray().Any(n => n.ValueKind != JsonValueKind.Number))
            throw new AgentException("bad_args", "«free» es [x,y,z] en metros.");
        if (!free.EnumerateArray().All(n => n.TryGetSingle(out float value) && float.IsFinite(value))) throw new AgentException("bad_args", "«free» es [x,y,z] en metros.");
        return new Vector3(free[0].GetSingle(), free[1].GetSingle(), free[2].GetSingle());
    }

    private static void ProjectSetInfo(AgentCall call, AgentDispatcher dispatcher)
    {
        var views = call.Session.Views;
        views.Group("datos del montaje", () =>
        {
            if (call.TextOrNull("name") is { } name) views.SetName(name);
            views.SetInfo(call.TextOrNull("student"), call.TextOrNull("subject"), call.TextOrNull("notes"), call.TextOrNull("date"));
        });
    }

    private static void BoardAdd(AgentCall call, AgentDispatcher dispatcher) =>
        call.Result.WriteNumber("index", call.Session.Views.AddBoard(BoardKind(call.Text("kind")), call.Flag("splitRails")));

    private static void BoardRemove(AgentCall call, AgentDispatcher dispatcher)
    {
        var views = call.Session.Views;
        int index = call.Whole("index", -1);
        if (index < 0 || index >= views.Layout.Boards.Count) throw AgentException.NotFound("board", index.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (!views.RemoveBoard(index)) throw new AgentException("invalid_state", views.Notice ?? "No se puede quitar la placa.");
    }

    private static void ComponentPlace(AgentCall call, AgentDispatcher dispatcher)
    {
        string reference = Existing(call.Session, call.Text("reference"));
        if (call.Has("hole") == call.Has("free")) throw new AgentException("bad_args", "Indica «hole» o «free»." );
        float rotation = (float)(call.NumberOrNull("rotation") ?? 0);
        if (call.Has("hole")) call.Session.Views.Place3D(reference, HoleOf(call.Text("hole")), rotation);
        else call.Session.Views.PlaceFree(reference, FreeOf(call), rotation);
    }

    private static void ComponentSet(AgentCall call, AgentDispatcher dispatcher)
    {
        var views = call.Session.Views;
        string reference = Existing(call.Session, call.Text("reference"));
        string? wanted = call.TextOrNull("newReference");
        if (wanted is not null && !ReferencePattern().IsMatch(wanted)) throw new AgentException("bad_args", "La referencia debe empezar por una letra y tener hasta 32 caracteres sin puntos.");
        views.Group($"editar {reference}", () =>
        {
            if (call.Has("value") && !views.SetValue(reference, ValueOf(call, "value"))) throw new AgentException("invalid_state", views.Notice ?? "El valor no cabe.");
            if (call.Has("closed")) views.SetClosed(reference, call.Flag("closed"));
            if (call.Has("position")) views.SetPosition(reference, call.Number("position"));
            if (call.Has("stimulus")) views.SetStimulus(reference, call.Number("stimulus"));
            if (call.Has("notes")) views.SetNotes(reference, call.Text("notes"));
            if (call.Has("legSpan")) views.SetLegSpan(reference, call.Whole("legSpan", 0));
            if (wanted is not null && wanted != reference && !views.SetReference(reference, wanted)) throw new AgentException("invalid_state", "La referencia ya existe o no es válida.");
        });
    }

    private static void ComponentReplace(AgentCall call, AgentDispatcher dispatcher)
    {
        var views = call.Session.Views;
        string reference = Existing(call.Session, call.Text("reference"));
        string definition = call.Text("definition");
        if (views.Catalog.Find(definition) is null) throw AgentException.NotFound("definition", definition);
        if (!views.ReplaceDefinition(reference, definition)) throw new AgentException("invalid_state", views.Notice ?? "No se puede cambiar el modelo.");
    }

    private static WireShape? ShapeOf(AgentCall call) => call.TextOrNull("shape") switch
    {
        null => null,
        "arc" => WireShape.Arc,
        "bridge" => WireShape.Bridge,
        "straight" => WireShape.Straight,
        _ => throw new AgentException("bad_args", "La forma debe ser «arc», «bridge» o «straight»."),
    };

    private static string WireOf(AgentCall call)
    {
        string id = call.Text("id");
        return call.Session.Views.Layout.Wires.Any(w => w.Id == id) ? id : throw AgentException.NotFound("wire", id);
    }

    private static void WireRemove(AgentCall call, AgentDispatcher dispatcher) => call.Session.Views.Disconnect3D(WireOf(call));

    private static void WireSet(AgentCall call, AgentDispatcher dispatcher)
    {
        string id = WireOf(call);
        WireShape? shape = ShapeOf(call);
        var views = call.Session.Views;
        views.Group($"editar el cable {id}", () =>
        {
            if (call.TextOrNull("color") is { } color) views.SetWireColor(id, color);
            if (shape is { } value) views.SetWireShape(id, value);
        });
    }

    private static void SchematicArrange(AgentCall call, AgentDispatcher dispatcher)
    {
        if (call.Flag("all")) call.Session.Views.RelayoutSchematic();
        else call.Result.WriteNumber("arranged", call.Session.Views.ArrangeSchematic());
    }
}
