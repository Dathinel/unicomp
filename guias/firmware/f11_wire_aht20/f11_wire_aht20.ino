// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

// El AHT20 por I2C en la Blue Pill (F11): Wire va por PB7 (SDA) y PB6 (SCL), el I2C1; humedad y temperatura por Serial (la USART1,
// PA9 y PA10) cada medio segundo.
#include <Wire.h>

void setup() {
  Serial.begin(115200);
  Wire.begin();
  delay(40);
  // Calibración (0xBE 0x08 0x00), como pide la hoja del AHT20 tras encenderlo.
  Wire.beginTransmission(0x38); Wire.write(0xBE); Wire.write(0x08); Wire.write(0x00); Wire.endTransmission();
  delay(10);
}

void loop() {
  // Orden de medida y 80 ms de espera.
  Wire.beginTransmission(0x38); Wire.write(0xAC); Wire.write(0x33); Wire.write(0x00); Wire.endTransmission();
  delay(80);
  Wire.requestFrom(0x38, 7);
  uint8_t d[7];
  for (int i = 0; i < 7; i++) d[i] = Wire.read();
  uint32_t h = ((uint32_t)d[1] << 12) | ((uint32_t)d[2] << 4) | (d[3] >> 4);
  uint32_t t = ((uint32_t)(d[3] & 0x0F) << 16) | ((uint32_t)d[4] << 8) | d[5];
  Serial.print(h * 100.0 / 1048576.0, 2);
  Serial.print(" ");
  Serial.println(t * 200.0 / 1048576.0 - 50, 2);
  delay(400);
}
