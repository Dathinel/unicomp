// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

// AnalogReadSerial en la Nucleo F401RE (F11): lee A0 (PA0) y lo escribe por Serial (la USART2 de PA2/PA3, que va al USB del
// ST-LINK de la placa). Con 3,3 V de referencia y 10 bits por omisión.
void setup() {
  Serial.begin(115200);
}

void loop() {
  int sensorValue = analogRead(A0);
  Serial.println(sensorValue);
  delay(100);
}
