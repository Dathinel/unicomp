// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Circuit;
using Unicomp.Core.Guides;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;

namespace Unicomp.Core.Editor;

/// <summary>Los pasos de la guía versión 2 en la sesión: «Colocar» con la referencia, el valor y las patas de la guía, «Ajustar» un estímulo, cursor, interruptor o señal y «Medir» con las puntas donde dice el paso.</summary>
public sealed partial class EditorSession
{
    /// <summary>Lo que se simula antes de leer cuando la simulación está parada (pruebas, captura): asienta la continua y deja ver varios periodos de una señal de 15 Hz.</summary>
    public const double GuideSettleSeconds = 0.4;

    /// <summary>Paso Place cuyo fantasma está en marcha: el clic que lo clava le pone la referencia, el valor y la separación de patas.</summary>
    private GuideStep? _guidePlacing;
    private readonly Dictionary<int, double> _guideReadings = [];
    private (int A, int B)? _guideScope;
    private int _guideElectrical = -1;

    /// <summary>Medida anotada en cada paso Measure (en la unidad de su Function); se pierde al cerrar la guía o volver a empezar.</summary>
    public IReadOnlyDictionary<int, double> GuideReadings => _guideReadings;

    /// <summary>La pieza de «Colocar»: con el paso de la guía en marcha, en un solo paso de deshacer y con su referencia (si está libre), su valor y su separación de patas.</summary>
    private string AddGuided(string id, Placement? at)
    {
        var guided = _guidePlacing is { } g && g.DefinitionId == id ? g : null;
        int? span = GuidedSpan(id, at);
        _guidePlacing = null;
        string reference = "";
        void Add() => reference = Views.AddComponent(id, anchor3D: at?.Anchor, value: guided?.Value, rotation3D: at?.RotationDegrees ?? 0, free3D: at is { Anchor: null } ? at.Position : null, legSpan: span);
        if (guided is null)
        {
            Add();
            return reference;
        }
        Views.Group($"colocar {guided.Reference}", () =>
        {
            Add();
            if (guided.Reference is { } name && name != reference && Views.Circuit.Components.TrueForAll(c => c.Reference != name) && Views.SetReference(reference, name)) reference = name;
        });
        return reference;
    }

    /// <summary>Separación de patas que pide el paso en marcha si el fantasma sigue en su hueco; null si no (la de la huella).</summary>
    private int? GuidedSpan(string id, Placement? at) =>
        _guidePlacing is { DefinitionId: { } wanted, SuggestedHole: { } text } g && wanted == id && at?.Anchor is { } anchor && Guides.GuideStep.ParseHole(text) == anchor
            ? g.Fit(Board, _catalog.Get(id), anchor)?.Span
            : null;

    /// <summary>Extremos del paso actual (Connect o Measure) en el montaje del alumno: un pin con su referencia, un hueco tal cual; falta el de una pieza sin colocar.</summary>
    private IEnumerable<Terminal> GuideEnds()
    {
        if (Guide is not { } g || GuideStep >= g.Steps.Count || g.Steps[GuideStep] is not { Kind: GuideStepKind.Connect or GuideStepKind.Measure } step) yield break;
        foreach (var text in new[] { step.From, step.To })
            if (text is not null && GuideEnd(text) is { } t) yield return t;
    }

    private Terminal? GuideEnd(string text)
    {
        var t = Guides.GuideStep.ParseEnd(text);
        if (t.Pin is not { } pin) return t;
        return GuideProgress is { } p && p.Mapping.TryGetValue(pin.Component, out var r) ? Terminal.Of(pin with { Component = r }) : null;
    }

    /// <summary>«Ajustar» del paso Set: lleva el sensor a su estímulo, el cursor a su posición, el interruptor a su estado o la fuente a su señal, en caliente y con un paso de deshacer. False si el paso no es Set o la pieza no está (Notice dice cuál).</summary>
    public bool GuideSet()
    {
        if (Guide is not { } g || GuideStep >= g.Steps.Count || g.Steps[GuideStep] is not { Kind: GuideStepKind.Set } step) return false;
        if (GuideProgress is not { } p || !p.Mapping.TryGetValue(step.Reference!, out var reference))
        {
            Notice = $"Falta {step.Reference}: colócalo antes de ajustarlo.";
            Revision++;
            return false;
        }
        if (step.Stimulus is { } stimulus) return SetStimulus(reference, stimulus);
        if (step.Signal is { } signal)
        {
            SetSignal(reference, signal);
            return true;
        }
        if (step.Position is { } position)
        {
            _turn = null;
            Live.SetPosition(reference, position);
            Views.SetPosition(reference, position);
            KeepSimulation();
        }
        else if (step.Closed is { } closed) ToggleSwitch(reference, closed);
        Changed();
        return true;
    }

    /// <summary>
    /// «Medir» del paso Measure: pone las puntas (roja en From, negra en To) y lee con el multímetro en su función o con el
    /// osciloscopio (canal 1 en la roja, 2 en la negra); con la simulación parada, la avanza <see cref="GuideSettleSeconds"/> antes de leer.
    /// La lectura queda anotada en <see cref="GuideReadings"/> y el paso se cumple si cae en lo esperado ± la tolerancia. Null si el paso
    /// no es de medir o una punta no tiene dónde ir.
    /// </summary>
    public MeterReading? GuideMeasure()
    {
        if (Guide is not { } g || GuideStep >= g.Steps.Count || g.Steps[GuideStep] is not { Kind: GuideStepKind.Measure, Function: { } function } step) return null;
        if (GuideEnd(step.From!) is not { } a || GuideEnd(step.To!) is not { } b) return null;
        if (Mode != EditorMode.Measure) BeginMeasure();
        (ProbeA, ProbeB) = (a, b);
        Revision++;
        if (NodeOf(a) is not int na || NodeOf(b) is not int nb) return null;
        MeterReading reading;
        if (step.Instrument == GuideInstrument.Scope)
        {
            if (_guideScope != (na, nb) || !Live.Running)
            {
                _guideScope = (na, nb);
                Live.SetScopeNodes(na, nb);
            }
            if (!Live.Running) Live.Advance(GuideSettleSeconds);
            var probe = ScopeTrace.Measure(Live.Scope, 0, Live.Step);
            double? value = function == MeterFunction.Frequency ? probe?.FrequencyHz : probe?.Vmean - (ScopeTrace.Measure(Live.Scope, 1, Live.Step)?.Vmean ?? 0);
            reading = MeterReading.Of(function, value, function == MeterFunction.Frequency ? "Hz" : "V");
        }
        else
        {
            reading = Live.Read(function, na, nb);
            if (!Live.Running)
            {
                Live.Advance(GuideSettleSeconds);
                reading = Live.Read(function, na, nb);
            }
        }
        if (reading.Value is double v && double.IsFinite(v))
        {
            bool before = _guideReadings.TryGetValue(GuideStep, out double old) && GuideRunner.InRange(step, old);
            bool first = !_guideReadings.ContainsKey(GuideStep);
            _guideReadings[GuideStep] = v;
            // El progreso solo cambia si el paso entra o sale de la tolerancia: la App vuelve a medir en cada refresco.
            if (first || before != GuideRunner.InRange(step, v)) AnalyzeWarnings();
        }
        return reading;
    }
}
