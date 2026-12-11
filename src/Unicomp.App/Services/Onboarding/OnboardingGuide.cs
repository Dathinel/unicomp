// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Services.Settings;

namespace Unicomp.App.Services.Onboarding;

/// <summary>Dónde se apoya un paso del recorrido.</summary>
public enum TourTarget
{
    Catalog,
    Canvas,
    Wire,
    Simulate,
    Guide,
    Report,
}

/// <summary>Un paso del recorrido inicial.</summary>
public sealed record TourStep(TourTarget Target, string Title, string Text);

/// <summary>Una pista que se muestra la primera vez que se usa algo.</summary>
public sealed record Hint(string Id, string Title, string Text);

/// <summary>
/// El recorrido del primer arranque (seis pasos: catálogo, lienzo, cable, simular, guía e informe) y las pistas
/// contextuales, cada una una sola vez. Se puede saltar y volver a ver desde Ayuda; lo visto queda en los ajustes
/// (<see cref="AppSettings.TutorialSeen"/>, <see cref="AppSettings.HintsShown"/>). Mismo patrón que el de Rodaje.
/// </summary>
public static class OnboardingGuide
{
    public const string FirstValue = "valor";
    public const string FirstOrbit = "orbitar";
    public const string FirstWire = "terminar-cable";
    public const string FirstSimulate = "espacio";

    public static IReadOnlyList<TourStep> Tour { get; } =
    [
        new(TourTarget.Catalog, "1 · El catálogo",
            "Todas las piezas de la biblioteca, con búsqueda (Ctrl+F) y favoritos. Arrastra una pieza al montaje o haz doble clic para ver su ficha."),
        new(TourTarget.Canvas, "2 · El lienzo",
            "Aquí se arma el montaje en 3D. Arrastra en el vacío para orbitar, la rueda acerca, Mayús+arrastrar desplaza. Ctrl+1/2/3 cambian entre Montaje, Esquema y Dividido."),
        new(TourTarget.Wire, "3 · Los cables",
            "Con la herramienta Cable (W), clic en un hueco o pin y clic en otro. Clic derecho termina el cable; el botón de color y las formas están al lado."),
        new(TourTarget.Simulate, "4 · Simular",
            "F5 o Espacio ponen corriente al montaje: los LED se encienden, los avisos avisan y el banco mide. Mayús+F5 pausa y F6 avanza un paso."),
        new(TourTarget.Guide, "5 · La guía",
            "Las guías paso a paso están en este panel: cada paso marca en magenta dónde va cada pieza y se cumple solo al montarla bien."),
        new(TourTarget.Report, "6 · El informe",
            "Con el montaje terminado, Archivo › Informe (Ctrl+I) genera la entrega con fotos, esquema, materiales y medidas, lista para imprimir."),
    ];

    public static IReadOnlyList<Hint> Hints { get; } =
    [
        new(FirstValue, "Cambiar el valor", "Con la pieza seleccionada teclea un valor (por ejemplo 220) y se abre el campo Valor del inspector."),
        new(FirstOrbit, "Mover la cámara", "Arrastra en el vacío para orbitar; Mayús+arrastrar desplaza y la rueda acerca. F encuadra todo el montaje."),
        new(FirstWire, "Terminar un cable", "Clic derecho (o Esc) suelta el cable a medias; el último punto también se puede arrastrar luego."),
        new(FirstSimulate, "Ponerle corriente", "Espacio simula el montaje: los LED se encienden y el banco (Ctrl+B) mide tensiones y corrientes."),
    ];

    /// <summary>El primer arranque ofrece el recorrido hasta que se ve (o se salta) una vez.</summary>
    public static bool ShouldOfferTour(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return !settings.TutorialSeen;
    }

    /// <summary>El recorrido terminó o se saltó: no se vuelve a ofrecer solo.</summary>
    public static void MarkTourDone(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.TutorialSeen = true;
    }

    /// <summary>La pista <paramref name="id"/> si todavía no se mostró (y la anota como mostrada); nula si no toca.</summary>
    public static Hint? TakeHint(AppSettings settings, string id)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.HintsEnabled || settings.HintsShown.Contains(id) || Hints.FirstOrDefault(h => h.Id == id) is not { } hint)
        {
            return null;
        }

        settings.HintsShown.Add(id);
        return hint;
    }

    /// <summary>Igual, pero a lo sumo una pista por <paramref name="turn"/>: la siguiente del mismo refresco queda sin anotar y sale después.</summary>
    public static Hint? TakeHint(AppSettings settings, string id, HintTurn turn)
    {
        ArgumentNullException.ThrowIfNull(turn);
        if (turn.Taken || TakeHint(settings, id) is not { } hint)
        {
            return null;
        }

        turn.Taken = true;
        return hint;
    }

    /// <summary>«Volver a mostrar las pistas».</summary>
    public static void ResetHints(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.HintsShown.Clear();
        settings.HintsEnabled = true;
    }

    /// <summary>Un refresco de la ventana: la primera pista que sale lo reclama y ninguna otra sale hasta el siguiente.</summary>
    public sealed class HintTurn
    {
        internal bool Taken { get; set; }
    }
}
