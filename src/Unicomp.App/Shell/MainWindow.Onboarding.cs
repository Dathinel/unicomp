using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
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

    /// <summary>Al primer arranque, cuando la ventana ya se ve y no hay otra pregunta abierta (800 ms, diseno.md §3.9).</summary>
    private async Task OfferTourAsync()
    {
        if (_automated || !OnboardingGuide.ShouldOfferTour(_settings.Current))
        {
            return;
        }

        await Task.Delay(800).ConfigureAwait(true);
        while ((DialogGate.IsOpen || ModalLayer.Visibility == Visibility.Visible) && !_closed)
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
        if (_tourTip is null)
        {
            _tourTip = new TeachingTip
            {
                ActionButtonContent = "Siguiente",
                CloseButtonContent = "Saltar el recorrido",
                IsLightDismissEnabled = false,
                PreferredPlacement = TeachingTipPlacementMode.Auto,
            };
            _tourTip.ActionButtonClick += (_, _) => ShowTourStep(_tourStep + 1);
            _tourTip.CloseButtonClick += (_, _) => EndTour();
            Root.Children.Add(_tourTip);
        }

        ShowTourStep(0);
    }

    private void ShowTourStep(int index)
    {
        if (_tourTip is null)
        {
            return;
        }

        if (index >= OnboardingGuide.Tour.Count)
        {
            EndTour();
            return;
        }

        _tourStep = index;
        TourStep step = OnboardingGuide.Tour[index];
        _tourTip.IsOpen = false;
        _tourTip.Target = step.Target switch
        {
            TourTarget.Catalog => Catalog,
            TourTarget.Canvas => Canvas,
            TourTarget.Wire => WireButton,
            TourTarget.Simulate => TitleBar.SimulateAnchor,
            TourTarget.Guide => GuideTab,
            _ => TitleBar.ReportAnchor,
        };
        _tourTip.Title = step.Title;
        _tourTip.Subtitle = step.Text;
        _tourTip.ActionButtonContent = index == OnboardingGuide.Tour.Count - 1 ? "Empezar" : "Siguiente";
        _tourTip.IsOpen = true;
    }

    private void EndTour()
    {
        _tourStep = -1;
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
        if (_automated || _tourStep >= 0 || _closed || _hintTip?.IsOpen == true ||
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
            _hintTimer = DispatcherQueue.CreateTimer();
            _hintTimer.Interval = TimeSpan.FromSeconds(8);
            _hintTimer.IsRepeating = false;
            _hintTimer.Tick += (_, _) => _hintTip.IsOpen = false;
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
