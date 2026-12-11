// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

#include <OneWire.h>
#include <DallasTemperature.h>

// Blue Pill: DQ en PB12, resistencia de 4,7 kΩ entre DQ y 3V3.
OneWire bus(PB12);
DallasTemperature sensor(&bus);

void setup() {
  Serial.begin(115200);
  Serial.print("presencia: ");
  Serial.println(bus.reset());
  sensor.begin();
  Serial.print("sensores: ");
  Serial.println(sensor.getDeviceCount());
}

void loop() {
  sensor.requestTemperatures();
  Serial.println(sensor.getTempCByIndex(0), 4);
  delay(100);
}
