// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Rodaje.App.Services;
using Rodaje.App.Services.Crashes;
using Unicomp.App.Services.Onboarding;
using Unicomp.Core.Editor;

namespace Unicomp.App.Shell;

/// <summary>
/// El recorrido del primer arranque (una burbuja que va del catálogo a Informe, con Siguiente y Saltar) y las pistas
/// discretas la primera vez que se usa algo. Ayuda › «Recorrido inicial» lo repite y «Volver a mostrar las pistas» las
/// reactiva. Nunca en la autoprueba ni en las mediciones: taparía las capturas.
/// </summary>
internal sealed partial class MainWindow
{
    private TeachingTip? _tourTip;
    private TeachingTip? _hintTip;
    private DispatcherQueueTimer? _hintTimer;
    private int _tourStep = -1;
    private int? _pendingTourStep;
    private bool _termsPending;

    internal bool CanSaveSettings => !_termsPending;

    private async Task<bool> AcceptMicrosoftTermsAsync()
    {
        if (!_termsPending) return true;

        var message = new TextBlock
        {
            Text = "Unicomp es software libre (GPLv3). Incluye componentes de Microsoft que no son libres: Windows App SDK, WinUI 3, WebView2 y el runtime de Visual C++.\n\n"
                + "Estos componentes se distribuyen con sus propios términos. Para usar Unicomp hay que aceptarlos.",
            TextWrapping = TextWrapping.Wrap,
        };
        var notice = new TextBlock { TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(notice, AutomationLiveSetting.Polite);
        var content = new StackPanel { Spacing = 12, MaxWidth = 460 };
        content.Children.Add(message);
        content.Children.Add(notice);
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = "Componentes de Microsoft",
            Content = content,
            PrimaryButtonText = "Acepto",
            SecondaryButtonText = "Ver los términos",
            CloseButtonText = "Salir",
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.SecondaryButtonClick += (_, args) =>
        {
            args.Cancel = true;
            try
            {
                string folder = Path.Combine(AppContext.BaseDirectory, "licenses");
                string fallback = Path.Combine(AppContext.BaseDirectory, "LICENCIAS.md");
                if (Directory.Exists(folder)) SystemAccess.OpenFolder(folder);
                else if (File.Exists(fallback)) SystemAccess.Open(fallback);
                else notice.Text = "Esta compilación no incluye la carpeta licenses. Consulta LICENCIAS.md en el código fuente.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                notice.Text = "No se pudieron abrir los términos. " + Services.Notifications.ErrorText.Of(ex);
            }

            if (notice.Text.Length > 0)
                FrameworkElementAutomationPeer.CreatePeerForElement(notice)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        };

        ContentDialogResult? result = await DialogGate.ShowWhenAvailableAsync(dialog, () => !_closed);
        if (_closed) return false;
        if (result != ContentDialogResult.Primary)
        {
            _allowClose = true;
            Close();
            return false;
        }

        string? warning = MicrosoftTerms.Accept(_settings);
        _termsPending = false;
        InteractionHost.IsEnabled = true;
        if (warning is not null) Notify(NotificationSeverity.Warning, "Componentes de Microsoft", warning);
        return true;
    }

    /// <summary>Al primer arranque, cuando la ventana ya se ve y no hay otra pregunta abierta (800 ms, diseno.md §3.9).</summary>
    private async Task OfferTourAsync()
    {
        if (_automated || Program.Background || _termsPending || !OnboardingGuide.ShouldOfferTour(_settings.Current))
        {
            return;
        }

        await Task.Delay(800).ConfigureAwait(true);
        while (!_closed && (DialogGate.IsOpen || ModalLayer.Visibility == Visibility.Visible))
        {
            await Task.Delay(500).ConfigureAwait(true);
        }

        if (!_closed)
        {
            StartTour();
        }
    }

    private void StartTour()
    {
        ClosePage();
        ShowTourStep(0);
    }

    private void ShowTourStep(int index)
    {
        if (index >= OnboardingGuide.Tour.Count)
        {
            EndTour();
            return;
        }

        if (_tourTip is not null)
        {
            _pendingTourStep = index;
            _tourTip.IsOpen = false;
            return;
        }

        _tourStep = index;
        TourStep step = OnboardingGuide.Tour[index];
        FrameworkElement target = step.Target switch
        {
            TourTarget.Catalog => Catalog,
            TourTarget.Canvas => Canvas,
            TourTarget.Wire => WireButton,
            TourTarget.Simulate => TitleBar.SimulateAnchor,
            TourTarget.Guide => GuideTab,
            _ => TitleBar.ReportAnchor,
        };
        var tip = new TeachingTip
        {
            Target = target,
            Title = step.Title,
            Subtitle = step.Text,
            ActionButtonContent = index == OnboardingGuide.Tour.Count - 1 ? "Empezar" : "Siguiente",
            CloseButtonContent = "Saltar el recorrido",
            IsLightDismissEnabled = false,
            PreferredPlacement = TeachingTipPlacementMode.Auto,
        };
        tip.ActionButtonClick += (_, _) => ShowTourStep(_tourStep + 1);
        tip.CloseButtonClick += (_, _) => EndTour();
        // Closed llega tras la animación: el nuevo globo nace con su destino y sin la posición del anterior.
        tip.Closed += (_, _) =>
        {
            Root.Children.Remove(tip);
            if (_tourTip != tip) return;
            _tourTip = null;
            if (_pendingTourStep is { } next && !_closed)
            {
                _pendingTourStep = null;
                ShowTourStep(next);
            }
        };
        _tourTip = tip;
        Root.Children.Add(tip);
        tip.IsOpen = true;
    }

    private void EndTour()
    {
        _tourStep = -1;
        _pendingTourStep = null;
        if (_tourTip is not null)
        {
            _tourTip.IsOpen = false;
        }

        OnboardingGuide.MarkTourDone(_settings.Current);
    }

    /// <summary>Una pista en la esquina, una sola vez por cosa y a lo sumo una a la vez; se cierra sola a los 8 s y nunca tapa el recorrido ni la autoprueba.</summary>
    public void ShowHint(string id) => ShowHint(id, null);

    private void ShowHint(string id, OnboardingGuide.HintTurn? turn)
    {
        if (_automated || Program.Background || _termsPending || _tourStep >= 0 || _closed || _hintTip?.IsOpen == true ||
            (turn is null
                ? OnboardingGuide.TakeHint(_settings.Current, id)
                : OnboardingGuide.TakeHint(_settings.Current, id, turn)) is not { } hint)
        {
            return;
        }

        if (_hintTip is null)
        {
            _hintTip = new TeachingTip
            {
                PreferredPlacement = TeachingTipPlacementMode.BottomRight,
                IsLightDismissEnabled = true,
                CloseButtonContent = "Entendido",
            };
            Root.Children.Add(_hintTip);
            _hintTimer = UiTimers.Create(DispatcherQueue);
            _hintTimer.Interval = TimeSpan.FromSeconds(8);
            _hintTimer.IsRepeating = false;
            _hintTimer.Tick += UiTimers.Guarded(() => _hintTip.IsOpen = false);
        }

        _hintTip.Title = hint.Title;
        _hintTip.Subtitle = hint.Text;
        _hintTip.IsOpen = true;
        _hintTimer!.Stop();
        _hintTimer.Start();
    }

    /// <summary>Las pistas contextuales que tocan tras este refresco: la primera pieza invita a simular; la primera selección, a teclear su valor.</summary>
    private void MaybeShowHints(EditorSession session)
    {
        var turn = new OnboardingGuide.HintTurn();
        if (session.Views.Circuit.Components.Count > 0)
        {
            ShowHint(OnboardingGuide.FirstSimulate, turn);
        }

        if (session.Selected is not null)
        {
            ShowHint(OnboardingGuide.FirstValue, turn);
        }
    }
}
