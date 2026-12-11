// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.App.Services.Updates;
using Unicomp.App.Services.Settings;
using Unicomp.App.Services.Updates;

namespace Unicomp.App.Tests.Updates;

/// <summary>El aviso de versión nueva (diseno.md §3.9): 24 h entre consultas, etiqueta <c>vX.Y.Z</c> y «Más tarde».</summary>
public sealed class UpdateCheckerTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    private sealed class FakeSource(string json) : IReleaseSource
    {
        public int Calls { get; private set; }
        public Task<string> GetLatestReleaseJsonAsync(CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(json);
        }
    }

    private sealed class FailingSource : IReleaseSource
    {
        public Task<string> GetLatestReleaseJsonAsync(CancellationToken cancellationToken) =>
            Task.FromException<string>(new HttpRequestException("sin red"));
    }

    private static AppSettings Settings() => new();

    [Fact]
    public void IsDue_respeta_el_interruptor_y_las_24_horas()
    {
        Assert.True(UpdateChecker.IsDue(Settings(), Now));
        Assert.False(UpdateChecker.IsDue(new AppSettings { CheckForUpdates = false }, Now));
        Assert.False(UpdateChecker.IsDue(new AppSettings { LastUpdateCheck = Now.AddHours(-23) }, Now));
        Assert.True(UpdateChecker.IsDue(new AppSettings { LastUpdateCheck = Now.AddHours(-25) }, Now));
        // La última consulta en el futuro (reloj atrasado) no bloquea para siempre.
        Assert.True(UpdateChecker.IsDue(new AppSettings { LastUpdateCheck = Now.AddHours(1) }, Now));
    }

    [Theory]
    [InlineData("v1.0.1", 1, 0, 1)]
    [InlineData("v0.3.12", 0, 3, 12)]
    public void ParseTag_acepta_vX_Y_Z(string tag, int major, int minor, int build)
    {
        Assert.Equal(new Version(major, minor, build), UpdateChecker.ParseTag(tag));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1.0.1")]
    [InlineData("v1.0")]
    [InlineData("v1.0.0.1")]
    [InlineData("v1.0.0-beta")]
    [InlineData("v1.0.0+build5")]
    [InlineData("v1.x.0")]
    [InlineData("release-2026")]
    public void ParseTag_rechaza_otras_formas(string? tag) => Assert.Null(UpdateChecker.ParseTag(tag));

    [Fact]
    public void Evaluate_avisa_con_version_nueva()
    {
        var checker = new UpdateChecker(new FakeSource("{}"), new Version(1, 0, 0));
        UpdateCheckResult result = checker.Evaluate("{\"tag_name\":\"v1.1.0\"}", Settings());

        Assert.Equal(UpdateCheckStatus.Available, result.Status);
        Assert.Equal("v1.1.0", result.Release?.Tag);
        Assert.Equal("https://github.com/Dathinel/unicomp/releases/tag/v1.1.0", result.Release?.Url.AbsoluteUri);
    }

    [Fact]
    public void Evaluate_con_la_misma_o_menor_da_al_dia()
    {
        var checker = new UpdateChecker(new FakeSource("{}"), new Version(1, 0, 0));

        Assert.Equal(UpdateCheckStatus.UpToDate, checker.Evaluate("{\"tag_name\":\"v1.0.0\"}", Settings()).Status);
        Assert.Equal(UpdateCheckStatus.UpToDate, checker.Evaluate("{\"tag_name\":\"v0.9.9\"}", Settings()).Status);
    }

    [Fact]
    public void Evaluate_respeta_la_version_descartada()
    {
        var settings = Settings();
        var checker = new UpdateChecker(new FakeSource("{}"), new Version(1, 0, 0));
        var release = new PublishedRelease("v1.1.0", new Version(1, 1, 0));
        UpdateChecker.Dismiss(settings, release);

        Assert.Equal(UpdateCheckStatus.Dismissed, checker.Evaluate("{\"tag_name\":\"v1.1.0\"}", settings).Status);
        Assert.Equal(UpdateCheckStatus.Available, checker.Evaluate("{\"tag_name\":\"v1.1.0\"}", settings, ignoreDismissed: true).Status);
        Assert.Equal(UpdateCheckStatus.Available, checker.Evaluate("{\"tag_name\":\"v1.2.0\"}", settings).Status);
    }

    [Fact]
    public void Evaluate_con_json_roto_o_raro_da_no_disponible()
    {
        var checker = new UpdateChecker(new FakeSource("{}"), new Version(1, 0, 0));

        Assert.Equal(UpdateCheckStatus.Unavailable, checker.Evaluate("no-json", Settings()).Status);
        Assert.Equal(UpdateCheckStatus.Unavailable, checker.Evaluate("{}", Settings()).Status);
        Assert.Equal(UpdateCheckStatus.Unavailable, checker.Evaluate("{\"tag_name\":\"beta\"}", Settings()).Status);
    }

    [Fact]
    public async Task CheckAsync_al_arrancar_solo_consulta_cuando_toca_y_anota_la_hora()
    {
        var source = new FakeSource("{\"tag_name\":\"v9.9.9\"}");
        var checker = new UpdateChecker(source, new Version(1, 0, 0));
        var recent = Settings();
        recent.LastUpdateCheck = DateTimeOffset.UtcNow;

        Assert.Equal(UpdateCheckStatus.Skipped, (await checker.CheckAsync(recent, manual: false)).Status);
        Assert.Equal(0, source.Calls);

        var settings = Settings();
        UpdateCheckResult result = await checker.CheckAsync(settings, manual: false);
        Assert.Equal(UpdateCheckStatus.Available, result.Status);
        Assert.NotNull(settings.LastUpdateCheck);
    }

    [Fact]
    public async Task CheckAsync_a_mano_consulta_siempre_e_ignora_la_descartada()
    {
        var source = new FakeSource("{\"tag_name\":\"v9.9.9\"}");
        var checker = new UpdateChecker(source, new Version(1, 0, 0));
        var settings = Settings();
        UpdateChecker.Dismiss(settings, new PublishedRelease("v9.9.9", new Version(9, 9, 9)));

        Assert.Equal(UpdateCheckStatus.Available, (await checker.CheckAsync(settings, manual: true)).Status);
    }

    [Fact]
    public async Task CheckAsync_con_fuente_rota_o_sin_remoto_da_no_disponible()
    {
        var settings = Settings();

        Assert.Equal(UpdateCheckStatus.Unavailable, (await new UpdateChecker(new FailingSource(), new Version(1, 0, 0)).CheckAsync(settings, manual: true)).Status);
        Assert.Equal(UpdateCheckStatus.Unavailable, (await new UpdateChecker(new UnavailableReleaseSource(), new Version(1, 0, 0)).CheckAsync(settings, manual: true)).Status);
        Assert.NotNull(settings.LastUpdateCheck);
    }
}
