// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Report;
using Unicomp.Core.Collab;
using Unicomp.Core.Serialization;
using System.IO.Compression;

namespace Unicomp.Core.Tests.Collab;

public sealed class TeamRoundsTests
{
    [Fact]
    public void Authorship_is_available_but_excluded_from_default_report()
    {
        Assert.True(Enum.TryParse<ReportSections>("Authorship", out var section));
        Assert.False(new ReportModel().Sections.HasFlag(section));
    }

    [Fact]
    public void Tasks_keep_the_anchor_and_count_done_by_person_and_part()
    {
        var tasks = new TaskFile();
        var anchor = new CommentAnchor(AnchorKind.Component) { Target = "stable-uid" };
        var task = tasks.Add("Hacer la tapa", "Ana", "Caja", anchor, new DateOnly(2026, 12, 1));
        tasks.SetState(task.Id, TeamTaskState.Done);
        Assert.Equal(anchor, task.Anchor);
        Assert.Equal(new TeamProgress("Caja", 1, 1), Assert.Single(tasks.ByPart()));
        Assert.Equal(new TeamProgress("Ana", 1, 1), Assert.Single(tasks.ByPerson()));
        Assert.Throws<ArgumentException>(() => tasks.Add(" ", "Ana", "Caja", anchor));
    }

    [Fact]
    public void Authorship_table_is_escaped_and_only_included_when_requested()
    {
        var model = new ReportModel { Authorship = new ReportTable(["Parte", "Responsable"], [["Caja", "Ana <A>"]]) };
        Assert.DoesNotContain("Ana", ReportWriter.ToHtml(model));
        model.Sections |= ReportSections.Authorship;
        string html = ReportWriter.ToHtml(model);
        Assert.Contains("Ana &lt;A&gt;", html);
        Assert.Contains("cambios, no esfuerzo", html);
    }

    [Fact]
    public void Station_report_has_declared_parts_and_computed_history_in_both_formats_only_when_opted_in()
    {
        string root = Path.Combine(Path.GetTempPath(), "unicomp-e4-" + Guid.NewGuid().ToString("N"));
        try
        {
            var a = new Assembly { Circuit = EstacionMeteoTests.Estacion() };
            UnicompFolder.Save(root, a, null);
            var ana = TeamIdentity.From("Ana", null, null)!;
            ProjectTeam.ChangeMembers(root, f => f.Set(ana, ["Electrónica", "Informe"]));
            using var zip = new MemoryStream(); UnicompFile.Save(zip, a, null);
            ProjectHistory.Create(root, zip.ToArray(), "Estación", "", ana, DateTimeOffset.UtcNow);
            var table = ProjectTeam.Authorship(root);
            Assert.Contains(table.Rows, r => r[0] == "Electrónica" && r[1] == "Ana");
            Assert.Contains(table.Rows, r => r[0] == "Circuito" && int.Parse(r[3], System.Globalization.CultureInfo.InvariantCulture) > 0);
            var model = new ReportModel { Title = "Estación", Authorship = table };
            static string Word(ReportModel report)
            {
                using var data = new MemoryStream(DocxReportWriter.ToDocx(report));
                using var package = new ZipArchive(data);
                using var reader = new StreamReader(package.GetEntry("word/document.xml")!.Open());
                return reader.ReadToEnd();
            }
            Assert.DoesNotContain("Historial disponible", ReportWriter.ToHtml(model));
            Assert.DoesNotContain("Historial disponible", Word(model));
            model.Sections |= ReportSections.Authorship;
            Assert.Contains("Historial disponible", ReportWriter.ToHtml(model));
            Assert.Contains("Historial disponible", Word(model));
            Assert.Contains("cambios, no esfuerzo", Word(model));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Member_and_task_files_round_trip_without_touching_assembly_or_comments()
    {
        string root = Path.Combine(Path.GetTempPath(), "unicomp-e4-" + Guid.NewGuid().ToString("N"));
        try
        {
            UnicompFolder.Save(root, new Assembly(), null);
            byte[] before = File.ReadAllBytes(Path.Combine(root, "unicomp.json"));
            var who = TeamIdentity.From("Ana", "#2F6FDE", "AN")!;
            ProjectTeam.ChangeMembers(root, f => f.Set(who, ["Caja", "Caja", "Firmware"]));
            ProjectTeam.ChangeTasks(root, f => f.Add("Hacer tapa", "Ana", "Caja", new(AnchorKind.MechPart) { Target = "tapa" }));
            string id = Assert.Single(ProjectTeam.Tasks(root).Tasks).Id;
            ProjectTeam.ChangeTasks(root, f => f.SetState(id, TeamTaskState.InReview));
            Assert.Equal(2, Assert.Single(ProjectTeam.Members(root).Members).Parts.Count);
            Assert.Equal(TeamTaskState.InReview, Assert.Single(ProjectTeam.Tasks(root).Tasks).State);
            Assert.Equal("tapa", ProjectTeam.Tasks(root).Tasks[0].Anchor.Target);
            Assert.Equal(before, File.ReadAllBytes(Path.Combine(root, "unicomp.json")));
            Assert.False(File.Exists(Path.Combine(root, "equipo", "comentarios.json")));
            Assert.DoesNotContain('\r', File.ReadAllText(Path.Combine(root, "equipo", "tareas.json")));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }
}
