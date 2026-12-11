// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

// Unicomp: lee la distancia de un VL53L0X (GY-VL53L0XV2) con la biblioteca VL53L0X de Pololu, sin cambios, y la escribe
// cada 100 ms como «D_mm=…». Montaje: VIN a 3V3, GND, SDA a G21 y SCL a G22 con 4,7 kΩ a 3V3.
#include <Wire.h>
#include <VL53L0X.h>

VL53L0X sensor;

void setup() {
  Serial.begin(115200);
  Wire.begin();
  sensor.setTimeout(500);
  if (!sensor.init()) {
    Serial.println("# no hay VL53L0X");
    while (true) delay(100);
  }
  Serial.println("# con VL53L0X de Pololu");
}

void loop() {
  uint16_t mm = sensor.readRangeSingleMillimeters();
  if (sensor.timeoutOccurred()) Serial.println("# tiempo agotado");
  else Serial.printf("D_mm=%u\n", mm);
  delay(100);
}
