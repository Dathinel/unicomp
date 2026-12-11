// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

// F1.2: cuenta los flancos de bajada de G27 (como la ISR de la estación) y su sello en µs, con loop() sin dormir.
// Con un PIN_LEVEL por flanco, el número de flancos y su separación tienen que salir exactos.
volatile uint32_t n, t_ult, dt_min = 0xFFFFFFFF, dt_max;

void IRAM_ATTR isr() {
  uint32_t t = micros();
  if (n) { uint32_t dt = t - t_ult; if (dt < dt_min) dt_min = dt; if (dt > dt_max) dt_max = dt; }
  t_ult = t; n++;
}

void setup() {
  Serial.begin(115200);
  pinMode(27, INPUT);
  attachInterrupt(digitalPinToInterrupt(27), isr, FALLING);
  Serial.println("# flancos listo");
}

void loop() {
  static uint32_t prox = 500;
  if (millis() >= prox) {
    prox += 500;
    Serial.printf("%lu n=%lu dt_min=%lu dt_max=%lu G27=%d\n", (unsigned long)millis(), (unsigned long)n,
                  (unsigned long)dt_min, (unsigned long)dt_max, digitalRead(27));
  }
}
