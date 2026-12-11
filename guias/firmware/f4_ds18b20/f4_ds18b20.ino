// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

// Unicomp F4: lee un DS18B20 en G4 (DQ con 4,7 kΩ a 3V3; VDD a 3V3; GND) y escribe «T_C=…» cada segundo, con OneWire y
// DallasTemperature del bloc, sin cambios. Cada conversación empieza tras un segundo de bus quieto: el ESP32 emulado la
// atiende por llamadas (layout 1.2), así que ya la primera vale.
#include <OneWire.h>
#include <DallasTemperature.h>

#define PIN_DQ 4

OneWire oneWire(PIN_DQ);
DallasTemperature sensors(&oneWire);

void setup() {
  Serial.begin(115200);
  Serial.println("# con DallasTemperature");
  sensors.begin();
}

void loop() {
  sensors.requestTemperatures();
  float t = sensors.getTempCByIndex(0);
  Serial.printf("T_C=%.4f\n", t);
  delay(1000);
}
