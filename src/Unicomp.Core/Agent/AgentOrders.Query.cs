// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using Unicomp.Core.Catalog;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Agent;

public static partial class AgentOrders
{
    private static void CatalogSearch(AgentCall call, AgentDispatcher dispatcher)
    {
        int limit = call.Whole("limit", 50);
        if (limit is < 1 or > 50) throw new AgentException("limit", "El catálogo admite entre 1 y 50 resultados.");
        string text = call.TextOrNull("text") ?? "";
        call.Result.WriteStartArray("components");
        foreach (var definition in call.Session.Views.Catalog.Components.Where(d => d.Id.Contains(text, StringComparison.OrdinalIgnoreCase) || d.Name.Contains(text, StringComparison.OrdinalIgnoreCase)).Take(limit))
        {
            call.Result.WriteStartObject();
            call.Result.WriteString("id", definition.Id);
            call.Result.WriteString("name", definition.Name);
            call.Result.WriteStartArray("pins");
            foreach (var pin in definition.Pins) call.Result.WriteStringValue(pin.Name);
            call.Result.WriteEndArray();
            call.Result.WriteEndObject();
        }
        call.Result.WriteEndArray();
    }

    private static void CatalogGet(AgentCall call, AgentDispatcher dispatcher)
    {
        string id = call.Text("id");
        var definition = call.Session.Views.Catalog.Find(id) ?? throw AgentException.NotFound("definition", id);
        using var json = JsonDocument.Parse(CatalogJson.Write(new ComponentCatalog(1, [definition])));
        call.Result.WritePropertyName("definition");
        json.RootElement.GetProperty("components")[0].WriteTo(call.Result);
    }

    private static void ProjectInfo(AgentCall call, AgentDispatcher dispatcher)
    {
        var views = call.Session.Views;
        using var json = JsonDocument.Parse(AssemblyJson.Write(views.Assembly));
        var root = json.RootElement;
        var w = call.Result;
        w.WriteString("name", views.Circuit.Name);
        foreach (string field in new[] { "student", "subject", "notes", "reportDate" })
        {
            w.WritePropertyName(field);
            root.GetProperty(field).WriteTo(w);
        }
        w.WriteStartArray("components");
        foreach (var component in root.GetProperty("circuit").GetProperty("components").EnumerateArray())
        {
            w.WriteStartObject();
            foreach (var property in component.EnumerateObject()) property.WriteTo(w);
            if (views.Layout.PlacementOf(component.GetProperty("reference").GetString()!) is { } placement)
            {
                w.WriteStartObject("placement");
                w.WriteStartArray("position");
                w.WriteNumberValue(placement.Position.X);
                w.WriteNumberValue(placement.Position.Y);
                w.WriteNumberValue(placement.Position.Z);
                w.WriteEndArray();
                w.WriteNumber("rotation", placement.RotationDegrees);
                if (placement.Anchor is { } anchor) w.WriteString("hole", anchor.ToString());
                w.WriteEndObject();
            }
            w.WriteEndObject();
        }
        w.WriteEndArray();
        foreach (string field in new[] { "wires", "boards" })
        {
            w.WritePropertyName(field);
            root.GetProperty("layout3D").GetProperty(field).WriteTo(w);
        }
        w.WriteStartArray("nets");
        foreach (var net in views.Nets())
        {
            w.WriteStartObject();
            w.WriteNumber("id", net.Id);
            w.WriteStartArray("pins");
            foreach (var pin in net.Pins) w.WriteStringValue(pin.ToString());
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    private static void WarningsList(AgentCall call, AgentDispatcher dispatcher)
    {
        var w = call.Result;
        w.WriteStartArray("warnings");
        foreach (var warning in call.Session.AllWarnings)
        {
            w.WriteStartObject();
            w.WriteString("code", warning.Code);
            w.WriteString("component", warning.ComponentId);
            w.WriteString("message", warning.Message);
            w.WriteString("severity", warning.Severity.ToString());
            if (warning.PinId is { } pin) w.WriteString("pin", pin);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }
}
