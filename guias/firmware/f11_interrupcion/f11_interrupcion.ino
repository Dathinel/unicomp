// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

// Interrupción externa en la Blue Pill (F11): el pulsador entre PA0 y GND (con el pull-up interno) cambia el LED de PC13 en cada
// pulsación por EXTI0, sin mirar el pin en loop(); cuenta las pulsaciones por Serial.
volatile unsigned pulsaciones = 0;
volatile bool cambio = false;

void pulsado() {
  pulsaciones++;
  cambio = true;
  digitalWrite(LED_BUILTIN, !digitalRead(LED_BUILTIN));
}

void setup() {
  Serial.begin(115200);
  pinMode(LED_BUILTIN, OUTPUT);
  digitalWrite(LED_BUILTIN, HIGH);
  pinMode(PA0, INPUT_PULLUP);
  attachInterrupt(digitalPinToInterrupt(PA0), pulsado, FALLING);
}

void loop() {
  if (cambio) {
    cambio = false;
    Serial.print("pulsaciones: ");
    Serial.println(pulsaciones);
  }
}
