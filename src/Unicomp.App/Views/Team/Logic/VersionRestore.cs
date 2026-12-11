// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Collab;
using Unicomp.Core.Editor;

namespace Unicomp.App.Views.Team.Logic;

internal static class VersionRestore
{
    public static void Apply(EditorSession session, ProjectSnapshot old, string label, string? section, Action? codeReplaced)
    {
        var codeBefore = new Dictionary<string, byte[]>(session.Code.Entries, StringComparer.Ordinal);
        var viewsBefore = session.Views;
        var assemblyBefore = session.Views.Assembly;
        bool assembly = false;
        try
        {
            if (section is null) session.Views.RestoreAll(label, old.Assembly);
            else if (section != "codigo") session.Views.RestoreSection(label, old.Assembly, section);
            assembly = !ReferenceEquals(assemblyBefore, session.Views.Assembly);
            if (assembly) session.ViewsChanged();
            if (section is null or "codigo")
            {
                session.Code.Import(old.Code);
                codeReplaced?.Invoke();
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or InvalidOperationException or System.Text.Json.JsonException)
        {
            if (assembly && ReferenceEquals(viewsBefore, session.Views))
            {
                session.Views.Undo();
                session.ViewsChanged();
            }
            session.Code.Import(codeBefore);
            codeReplaced?.Invoke();
            throw;
        }
    }
}
