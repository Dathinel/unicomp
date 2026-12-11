// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

// F0.2: lo que la estación no usa pero el inventario pide (ledcWrite, pull-ups internos) y una medida de delayMicroseconds.
#include <soc/io_mux_reg.h>

void setup() {
  Serial.begin(115200);
  pinMode(4, INPUT_PULLUP);
  pinMode(5, INPUT_PULLDOWN);
  pinMode(13, INPUT);
  ledcAttach(25, 5000, 8);
  ledcWrite(25, 64);       // 25 %
  ledcAttach(26, 1000, 10);
  ledcWrite(26, 768);      // 75 %
  Serial.printf("# IO_MUX G4=0x%08lX G5=0x%08lX G13=0x%08lX (FUN_WPU=bit%d, FUN_WPD=bit%d)\n",
                (unsigned long)REG_READ(IO_MUX_GPIO4_REG), (unsigned long)REG_READ(IO_MUX_GPIO5_REG),
                (unsigned long)REG_READ(IO_MUX_GPIO13_REG), FUN_PU_S, FUN_PD_S);
  uint32_t t0 = micros();
  delayMicroseconds(1000);
  uint32_t t1 = micros();
  uint32_t c0 = ESP.getCycleCount();
  delay(10);
  uint32_t c1 = ESP.getCycleCount();
  Serial.printf("# delayMicroseconds(1000) midio %lu us; delay(10) = %lu ciclos (CPU %lu MHz)\n",
                (unsigned long)(t1 - t0), (unsigned long)(c1 - c0), (unsigned long)getCpuFrequencyMhz());
}

void loop() {
  Serial.printf("%lu G4(pull-up)=%d G5(pull-down)=%d G13=%d\n", (unsigned long)millis(), digitalRead(4), digitalRead(5), digitalRead(13));
  delay(1000);
}
