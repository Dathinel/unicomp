// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Xml.Linq;
using Rodaje.App.Services;
using Rodaje.App.Services.Crashes;
using Unicomp.App.Services.Notifications;
using Unicomp.App.Tests.Theme;

namespace Unicomp.App.Tests.Notifications;

/// <summary>Tarea A4: el InfoBar único y lo que decide sin WinUI (cuánto dura un aviso, el porcentaje, la red de continuaciones).</summary>
public sealed class NotificationTests
{
    [Fact]
    public void Progress_text_is_a_whole_percentage_or_empty()
    {
        Assert.Equal("42 %", new LongActionStatus("Miniaturas", "", 0.429).ProgressText);
        Assert.Equal("100 %", new LongActionStatus("Miniaturas", "", 1).ProgressText);
        Assert.Equal("", new LongActionStatus("Informe", "", null).ProgressText);
    }

    /// <summary>La barra de las operaciones largas (diseno-progreso.md): la línea, lo que lee el Narrador y el botón Cancelar salen de la foto del avance.</summary>
    [Fact]
    public void The_status_of_an_operation_carries_its_line_its_spoken_text_and_its_cancel()
    {
        using var progress = new Unicomp.Core.Progress.OperationProgress("Compilando", [new("a", "preparando", 2), new("b", "enlazando", 6)]);
        progress.Phase("b");
        bool cancelled = false;
        var status = LongActionStatus.From(progress.Snapshot(), () => cancelled = true);
        Assert.Equal("Compilando", status.Title);
        Assert.Equal("Paso 2 de 2: enlazando", status.Message);
        Assert.Contains(" % · enlazando · quedan ~", status.ProgressText, StringComparison.Ordinal);
        Assert.Contains("Compilando", status.Spoken, StringComparison.Ordinal);
        Assert.NotNull(status.Cancel);
        status.Cancel!();
        Assert.True(cancelled);
        progress.Finish(true);
        Assert.Null(LongActionStatus.From(progress.Snapshot(), () => { }).Cancel);
    }

    [Fact]
    public void A_notice_without_a_button_closes_alone_after_six_seconds()
    {
        var plain = new EditorNotification(NotificationSeverity.Error, "No se pudo abrir el montaje", "acceso denegado");
        var asking = plain with { Action = new NotificationAction("Recuperar", () => { }) };
        Assert.True(NotificationPolicy.ClosesAlone(plain));
        Assert.False(NotificationPolicy.ClosesAlone(asking));
        Assert.Equal(TimeSpan.FromSeconds(6), NotificationPolicy.AutoClose);
    }

    /// <summary>Revisión 0+A: App.OnLaunched ya no pisa «No está la biblioteca» con «Ajustes», y un aviso con botón espera a que lo decidan.</summary>
    [Fact]
    public void An_error_or_a_notice_with_a_button_is_not_replaced_and_the_rest_wait_by_priority()
    {
        var q = new PendingNotifications();
        var library = new EditorNotification(NotificationSeverity.Error, "No está la biblioteca", "falta catalogo.json");
        var settings = new EditorNotification(NotificationSeverity.Warning, "Ajustes", "ajustes.json estaba dañado");
        Assert.Same(library, q.Post(library));
        Assert.Same(library, q.Post(settings));
        Assert.Same(settings, q.Close());
        Assert.Null(q.Close());

        var asking = new EditorNotification(NotificationSeverity.Warning, "Recuperable", "", new NotificationAction("Recuperar", () => { }));
        var hintA = new EditorNotification(NotificationSeverity.Informational, "Guardado", "a");
        var hintB = new EditorNotification(NotificationSeverity.Informational, "Guardado", "b");
        Assert.Same(hintA, q.Post(hintA));
        Assert.Same(asking, q.Post(asking));
        Assert.Same(asking, q.Post(hintA));
        Assert.Same(asking, q.Post(hintB));
        Assert.Same(asking, q.Post(library));
        Assert.Equal(2, q.Waiting);
        Assert.Same(library, q.Close());
        Assert.Same(hintB, q.Close());
        Assert.Null(q.Close());
    }

    [Fact]
    public void A_notice_updates_itself_by_title_and_comes_back_after_a_long_action()
    {
        var q = new PendingNotifications();
        var two = new EditorNotification(NotificationSeverity.Warning, "Protoboard llena", "2 piezas sin sitio", new NotificationAction("Colocar U2", () => { }));
        var one = two with { Message = "1 pieza sin sitio", Action = new NotificationAction("Colocar U3", () => { }) };
        q.Post(two);
        Assert.Same(one, q.Post(one));
        Assert.Same(one, q.Resume());
        Assert.Null(q.Close());
        var hint = new EditorNotification(NotificationSeverity.Informational, "Guardado", "");
        Assert.Same(hint, q.Post(hint));
        Assert.Null(q.Resume());
    }

    [Fact]
    public void A_failing_continuation_is_reported_and_the_next_one_still_runs()
    {
        var reported = new List<Exception>();
        var context = new GuardedSynchronizationContext(new ImmediateContext(), ex => { reported.Add(ex); return true; });
        var error = new InvalidOperationException("fallo forzado");
        bool ran = false;

        context.Post(_ => throw error, null);
        context.Post(_ => ran = true, null);

        Assert.Same(error, Assert.Single(reported));
        Assert.True(ran);
    }

    [Fact]
    public void A_continuation_the_handler_declines_keeps_throwing()
    {
        var context = new GuardedSynchronizationContext(new ImmediateContext(), _ => false);
        Assert.Throws<InvalidOperationException>(() => context.Post(_ => throw new InvalidOperationException(), null));
    }

    [Fact]
    public void The_window_has_the_only_InfoBar()
    {
        string app = NoLooseColorsTest.AppDirectory();
        var bars = Directory.EnumerateFiles(app, "*.xaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => (Name: Path.GetRelativePath(app, f), Count: XElement.Load(f).Descendants().Count(e => e.Name.LocalName == "InfoBar")))
            .Where(x => x.Count > 0)
            .ToList();
        Assert.Equal((Path.Combine("Shell", "MainWindow.xaml"), 1), Assert.Single(bars));
    }

    // Corre cada callback en el acto, como la cola de la interfaz cuando está vacía.
    private sealed class ImmediateContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => d(state);

        public override void Send(SendOrPostCallback d, object? state) => d(state);
    }
}
